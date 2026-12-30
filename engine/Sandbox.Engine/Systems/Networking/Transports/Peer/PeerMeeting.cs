using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Sandbox.Network;

/// <summary>
/// How players who aren't on the same network find each other without a server of ours: they leave their address in BitTorrent's
/// distributed hash table (BEP 5), under a key made from the game, and look there for the others'. Millions of computers keep it
/// together, and it takes any address. Both then write to each other, which is what opens their routers. Uses the same socket
/// as the sessions, so that the address is the one that's open. Only with <see cref="PeerSocket.Sync"/> held.
/// </summary>
internal sealed class PeerMeeting
{
	/// <summary>
	/// Where to start for one who knows nobody in it.
	/// </summary>
	static readonly string[] publicStarts = ["router.bittorrent.com:6881", "dht.transmissionbt.com:6881", "router.utorrent.com:6881", "dht.libtorrent.org:25401"];

	const long Second = 1_000_000;
	const int IdSize = 20;

	/// <summary>
	/// How many keep an address, the ones whose ids are closest to the key.
	/// </summary>
	const int Closest = 8;
	const int AtOnce = 8;
	const int MaxNodes = 200;
	const int MaxPlayers = 60;
	const long AnswerTime = 2 * Second;
	const long LookupTime = 10 * Second;

	/// <summary>
	/// How often to look again, which is how long it can take until one who waits writes to one who came.
	/// </summary>
	const long LookEvery = 6 * Second;
	const long LeaveEvery = 60 * Second;

	/// <summary>
	/// The table keeps those who left for half an hour or more, so silence says nothing until a while has passed.
	/// </summary>
	const long Quiet = 60 * Second;

	/// <summary>
	/// How often to write to someone who isn't in the table and doesn't write back.
	/// </summary>
	const int MaxTries = 3;

	sealed class Node
	{
		public byte[] Id;
		public IPEndPoint Address;
		public byte[] Token;
		public long Asked;
		public bool Answered, Failed;
		public uint Question;
	}

	sealed class Player
	{
		public long Found, NextTry, Asked;

		/// <summary>
		/// When the table last had them, or 0.
		/// </summary>
		public long Seen;

		/// <summary>
		/// When they last wrote, or 0.
		/// </summary>
		public long Heard;

		/// <summary>
		/// How often we wrote since.
		/// </summary>
		public int Tries;
	}

	readonly PeerSocket socket;
	readonly byte[] key;
	readonly byte[] self = RandomNumberGenerator.GetBytes( IdSize );
	readonly string file;
	readonly string[] starts;
	readonly List<Node> nodes = new();
	readonly Dictionary<IPEndPoint, Player> players = new();
	readonly Dictionary<IPEndPoint, int> saidOutside = new();
	HashSet<IPEndPoint> own = new();
	List<IPEndPoint> known = new();
	Task<IPEndPoint[]> resolving;
	bool looking, saved, complained, fromFile;
	long started, nextLook, nextLeave, wantedUntil, firstLook;
	uint nextQuestion = BinaryPrimitives.ReadUInt32LittleEndian( RandomNumberGenerator.GetBytes( 4 ) );

	/// <summary>
	/// This player's address as others outside see it.
	/// </summary>
	public IPEndPoint Outside { get; private set; }

	/// <summary>
	/// Whether to leave this player's address for others, and not only look for theirs.
	/// </summary>
	public bool LeavesAddress { get; set; } = true;

	/// <summary>
	/// Whether the table was found at all.
	/// </summary>
	public bool Works => known.Count > 0 && nextLeave > 0;

	/// <summary>
	/// Those found there.
	/// </summary>
	public IReadOnlyCollection<IPEndPoint> Players => players.Keys;

	/// <param name="socket">Whose address it is.</param>
	/// <param name="game">What players have to have in common.</param>
	/// <param name="file">Where to keep who was in the table, to start with them the next time. Can be null.</param>
	/// <param name="starts">Who to start with instead of the public ones.</param>
	public PeerMeeting( PeerSocket socket, string game, string file, string[] starts = null )
	{
		(this.socket, this.file, this.starts) = (socket, file, starts ?? publicStarts);
		key = SHA256.HashData( Encoding.UTF8.GetBytes( $"sbox players 1 {game}" ) )[..IdSize];
		try
		{
			if ( file is null || !File.Exists( file ) ) return;
			using var reader = new BinaryReader( File.OpenRead( file ) );
			for ( var i = 0; i < 50 && reader.BaseStream.Position < reader.BaseStream.Length; i++ ) known.Add( reader.ReadAddress() );
			fromFile = known.Count > 0;
		}
		catch ( IOException )
		{
			// Then the public ones
		}
	}

	/// <summary>
	/// Someone looks for lobbies or has one, for now.
	/// </summary>
	public void Want( long time )
	{
		if ( wantedUntil < socket.Now )
		{
			// Our router may have forgotten us meanwhile, and then we have another address
			(firstLook, nextLook) = (socket.Now, 0);
			LeaveSoon();
		}

		wantedUntil = Math.Max( wantedUntil, socket.Now + time );
	}

	void LeaveSoon()
	{
		if ( nextLeave != 0 ) nextLeave = 1;
	}

	bool IsThere( Player player ) => player.Heard != 0 && socket.Now - player.Heard < Quiet;

	/// <summary>
	/// A search goes on, or there's news: those who are there are written to at once, and not only when it's their turn.
	/// </summary>
	public void AskAgain()
	{
		foreach ( var player in players.Values )
			if ( IsThere( player ) ) player.NextTry = 0;
	}

	/// <summary>
	/// Tell everyone something small once, as those who didn't write yet may have heard from us.
	/// </summary>
	public void Tell( byte[] datagram )
	{
		foreach ( var address in players.Keys ) socket.Send( datagram, address );
	}

	/// <summary>
	/// How many wrote in the last while.
	/// </summary>
	public int There => players.Values.Count( IsThere );

	/// <summary>
	/// Whether waiting a little longer may bring one that hasn't answered yet.
	/// </summary>
	public bool MayFindMore => socket.Now - firstLook < 15 * Second && (nextLeave == 0 || players.Values.Any( x => x.Heard == 0 || socket.Now - x.Asked < Second ));

	public void Update()
	{
		var now = socket.Now;
		if ( now > wantedUntil ) return;

		if ( !looking && now >= nextLook ) Start( now );
		if ( looking ) Look( now );

		foreach ( var (address, player) in players )
		{
			if ( now < player.NextTry || now - player.Asked < Second / 4 ) continue;
			var inTable = player.Seen != 0;
			if ( !inTable && player.Tries >= MaxTries ) continue;
			player.Tries++;
			player.Asked = now;
			player.NextTry = now + (IsThere( player ) ? 4 : !inTable || now - player.Found < 30 * Second ? 2 : 10) * Second;
			socket.Lobbies.Ask( address );
		}
	}

	/// <summary>
	/// A player wrote from this address. It may not be the one in the table: some routers use another one for everyone who's
	/// written to, and a new one after a while.
	/// </summary>
	/// <param name="address">Where from.</param>
	/// <param name="size">How much. Who's new has to write as much as they get, so nobody can have us flood someone else.</param>
	public void OnHeard( IPEndPoint address, int size )
	{
		var now = socket.Now;
		if ( !players.TryGetValue( address, out var player ) )
		{
			if ( size < PeerProtocol.QuestionSize || now > wantedUntil || own.Contains( address ) || address.Equals( Outside ) ) return;
			if ( Add( address ) is not { } added ) return;
			player = added;
		}

		if ( !IsThere( player ) )
		{
			Log.Info( $"A player {new PeerRoute( address, false ).Describe()} answers" );

			// Now that they can hear us, what we asked before has to be asked again
			player.NextTry = 0;
		}

		(player.Heard, player.Tries) = (now, 0);
	}

	/// <summary>
	/// Someone new, in place of who was silent for longest if there are too many. Null when all of them are there.
	/// </summary>
	Player Add( IPEndPoint address )
	{
		if ( players.Count >= MaxPlayers )
		{
			var silent = players.Where( x => !IsThere( x.Value ) ).OrderBy( x => Math.Max( x.Value.Found, x.Value.Heard ) ).FirstOrDefault();
			if ( silent.Key is null ) return null;
			players.Remove( silent.Key );
		}

		return players[address] = new() { Found = socket.Now };
	}

	void Start( long now )
	{
		if ( known.Count == 0 )
		{
			// Names take a while
			resolving ??= Resolve( starts );
			if ( !resolving.IsCompleted ) return;
			known = [.. resolving.Result];
			resolving = null;
			if ( known.Count == 0 )
			{
				nextLook = now + LookEvery;
				if ( !complained ) Log.Warning( "Players on the internet can't be found: there's no internet, or it blocks that" );
				complained = true;
				return;
			}
		}

		(looking, started) = (true, now);
		nodes.Clear();
		saidOutside.Clear();
		own = [.. socket.OwnAddresses()];
		foreach ( var address in known ) nodes.Add( new() { Address = address } );
	}

	static async Task<IPEndPoint[]> Resolve( string[] names )
	{
		var found = await Task.WhenAll( names.Select( async name =>
		{
			var colon = name.LastIndexOf( ':' );
			try
			{
				var addresses = await Dns.GetHostAddressesAsync( name[..colon], AddressFamily.InterNetwork ).WaitAsync( TimeSpan.FromSeconds( 5 ) );
				return addresses.Take( 2 ).Select( x => new IPEndPoint( x, int.Parse( name[(colon + 1)..] ) ) ).ToArray();
			}
			catch ( Exception e ) when ( e is SocketException or TimeoutException )
			{
				return [];
			}
		} ) );
		return found.SelectMany( x => x ).Distinct().ToArray();
	}

	int Compare( byte[] a, byte[] b )
	{
		// Those that haven't said who they are come first, as they're only where it starts
		if ( a is null || b is null ) return (a is null ? 0 : 1) - (b is null ? 0 : 1);
		for ( var i = 0; i < IdSize; i++ )
			if ( a[i] != b[i] ) return (a[i] ^ key[i]) - (b[i] ^ key[i]);
		return 0;
	}

	/// <summary>
	/// Ask the closest ones there are about ones that are closer, until there are none.
	/// </summary>
	void Look( long now )
	{
		var waiting = 0;
		foreach ( var node in nodes )
		{
			if ( node.Asked == 0 || node.Answered || node.Failed ) continue;
			if ( now - node.Asked > AnswerTime ) node.Failed = true;
			else waiting++;
		}

		var good = 0;
		foreach ( var node in nodes )
		{
			if ( node.Failed || node.Answered && node.Id is null ) continue;
			if ( good >= Closest || waiting >= AtOnce ) break;
			if ( node.Asked != 0 )
			{
				if ( node.Answered ) good++;
				continue;
			}

			(node.Asked, node.Question) = (now, nextQuestion++);
			waiting++;
			Ask( node, "get_peers", writer =>
			{
				Write( writer, "info_hash" );
				Write( writer, key );
			} );
		}

		if ( good < Closest && waiting > 0 && now - started < LookupTime ) return;
		Finish( now );
	}

	void Finish( long now )
	{
		looking = false;
		nextLook = now + LookEvery;
		var closest = nodes.Where( x => x.Answered && x.Id is not null ).Take( Closest ).ToArray();
		if ( closest.Length == 0 )
		{
			// Those we knew are gone, which only means something when they weren't from another day
			if ( !fromFile && !complained ) Log.Warning( "Players on the internet can't be found: nobody who keeps their addresses answers" );
			complained |= !fromFile;
			fromFile = false;
			known.Clear();
			return;
		}

		fromFile = false;
		known = nodes.Where( x => x.Answered && x.Id is not null ).Take( 50 ).Select( x => x.Address ).ToList();
		if ( now >= nextLeave )
		{
			if ( nextLeave == 0 ) Log.Info( $"Looking for players on the internet: {closest.Length} computers keep the addresses, and have {players.Count}" );
			nextLeave = now + LeaveEvery;
			foreach ( var node in closest.Where( x => LeavesAddress && x.Token is not null ) )
			{
				// What it's stored under is where it came from, as only they know that. The port is for those who can't
				node.Question = nextQuestion++;
				Ask( node, "announce_peer", writer =>
				{
					Write( writer, "implied_port" );
					writer.Write( "i1e"u8 );
					Write( writer, "info_hash" );
					Write( writer, key );
					Write( writer, "port" );
					writer.Write( Encoding.ASCII.GetBytes( $"i{socket.Port}e" ) );
					Write( writer, "token" );
					Write( writer, node.Token );
				} );
			}
		}

		foreach ( var (address, player) in players.ToArray() )
		{
			if ( now - player.Seen > Quiet ) player.Seen = 0;
			if ( player.Seen == 0 && now - Math.Max( player.Found, player.Heard ) > Quiet ) players.Remove( address );
		}

		if ( !saved ) Save();
	}

	void Save()
	{
		saved = true;
		if ( file is null ) return;
		var bytes = new MemoryStream();
		using var writer = new BinaryWriter( bytes );
		foreach ( var address in known ) writer.Write( address );
		writer.Flush();
		var made = bytes.ToArray();
		_ = Task.Run( () =>
		{
			try
			{
				File.WriteAllBytes( file, made );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				// It only saves time
			}
		} );
	}

	void OnPlayer( IPEndPoint address )
	{
		if ( address.Equals( Outside ) ) return;
		if ( (players.GetValueOrDefault( address ) ?? Add( address )) is { } player ) player.Seen = socket.Now;
	}

	void OnNode( byte[] id, IPEndPoint address )
	{
		if ( nodes.Any( x => x.Address.Equals( address ) || x.Id is not null && x.Id.AsSpan().SequenceEqual( id ) ) ) return;
		Insert( new() { Id = id, Address = address } );
		if ( nodes.Count > MaxNodes ) nodes.RemoveAt( nodes.Count - 1 );
	}

	void Insert( Node node )
	{
		var at = nodes.FindIndex( x => Compare( node.Id, x.Id ) < 0 );
		nodes.Insert( at < 0 ? nodes.Count : at, node );
	}

	// Messages, which are dictionaries in BitTorrent's own notation with their keys in order

	void Ask( Node node, string what, Action<BinaryWriter> arguments )
	{
		using var writer = new BinaryWriter( new MemoryStream( 256 ) );
		writer.Write( "d1:ad"u8 );
		Write( writer, "id" );
		Write( writer, self );
		arguments( writer );
		writer.Write( "e1:q"u8 );
		Write( writer, what );

		// We only ask and don't answer, so they shouldn't send others to us
		writer.Write( "2:roi1e1:t"u8 );
		var question = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian( question, node.Question );
		Write( writer, question );
		writer.Write( "1:y1:qe"u8 );
		socket.Send( writer.Done(), node.Address );
	}

	static void Write( BinaryWriter writer, string text ) => Write( writer, Encoding.ASCII.GetBytes( text ) );

	static void Write( BinaryWriter writer, byte[] bytes )
	{
		writer.Write( Encoding.ASCII.GetBytes( $"{bytes.Length}:" ) );
		writer.Write( bytes );
	}

	/// <summary>
	/// Whether a datagram is for this and not from a player.
	/// </summary>
	public static bool IsFor( ReadOnlySpan<byte> datagram ) => datagram[0] == (byte)'d';

	public void OnDatagram( ReadOnlySpan<byte> datagram, IPEndPoint from )
	{
		if ( Parse( ref datagram, 0 ) is not Dictionary<string, object> message ) return;
		if ( message.GetValueOrDefault( "t" ) is not byte[] { Length: 4 } number ) return;
		var question = BinaryPrimitives.ReadUInt32LittleEndian( number );
		var node = nodes.FirstOrDefault( x => x.Asked != 0 && x.Question == question && x.Address.Equals( from ) );
		if ( node is null || node.Answered ) return;

		node.Answered = true;
		if ( message.GetValueOrDefault( "r" ) is not Dictionary<string, object> answer || answer.GetValueOrDefault( "id" ) is not byte[] { Length: IdSize } id )
		{
			node.Failed = true;
			return;
		}

		if ( node.Id is null )
		{
			nodes.Remove( node );
			node.Id = id;
			Insert( node );
		}

		node.Token = answer.GetValueOrDefault( "token" ) as byte[];
		if ( message.GetValueOrDefault( "ip" ) is byte[] { Length: 6 } outside && ReadAddress( outside ) is { } said )
		{
			// Any of them can lie. Two who say the same are enough to believe that it changed, which routers do after a pause
			var times = saidOutside[said] = saidOutside.GetValueOrDefault( said ) + 1;
			if ( Outside is null || times > 1 && times > saidOutside.GetValueOrDefault( Outside ) )
			{
				if ( Outside is not null )
				{
					Log.Info( "The router gave this player another address, which others are told" );
					LeaveSoon();
				}

				Outside = said;
				players.Remove( said );
			}
		}

		if ( answer.GetValueOrDefault( "values" ) is List<object> values )
			foreach ( var value in values.Take( 50 ) )
				if ( value is byte[] { Length: 6 } bytes && ReadAddress( bytes ) is { } address ) OnPlayer( address );

		if ( !looking || answer.GetValueOrDefault( "nodes" ) is not byte[] closer ) return;
		for ( var i = 0; i + IdSize + 6 <= closer.Length && i < 16 * (IdSize + 6); i += IdSize + 6 )
			if ( ReadAddress( closer.AsSpan( i + IdSize, 6 ) ) is { } address ) OnNode( closer[i..(i + IdSize)], address );
	}

	static IPEndPoint ReadAddress( ReadOnlySpan<byte> bytes )
	{
		var address = new IPEndPoint( new IPAddress( bytes[..4] ), BinaryPrimitives.ReadUInt16BigEndian( bytes[4..] ) );
		return PeerProtocol.IsAddress( address ) ? address : null;
	}

	/// <summary>
	/// A dictionary, list, number or bytes. Null for what isn't one of them, and then nothing after it can be read either.
	/// </summary>
	static object Parse( ref ReadOnlySpan<byte> from, int depth )
	{
		if ( from.IsEmpty || depth > 8 ) return null;
		var kind = from[0];
		if ( kind is (byte)'d' or (byte)'l' )
		{
			from = from[1..];
			var (all, list) = (new Dictionary<string, object>(), new List<object>());
			while ( !from.IsEmpty && from[0] != (byte)'e' )
			{
				string name = null;
				if ( kind == 'd' )
				{
					if ( Parse( ref from, depth + 1 ) is not byte[] bytes ) return null;
					name = Encoding.Latin1.GetString( bytes );
				}

				if ( Parse( ref from, depth + 1 ) is not { } value ) return null;
				if ( name is null ) list.Add( value );
				else all[name] = value;
			}

			if ( from.IsEmpty ) return null;
			from = from[1..];
			return kind == 'd' ? all : list;
		}

		var end = from.IndexOf( kind == 'i' ? (byte)'e' : (byte)':' );
		if ( end < 1 || !long.TryParse( from[(kind == 'i' ? 1 : 0)..end], out var number ) ) return null;
		from = from[(end + 1)..];
		if ( kind == 'i' ) return number;
		if ( number < 0 || number > from.Length ) return null;
		var text = from[..(int)number].ToArray();
		from = from[(int)number..];
		return text;
	}
}
