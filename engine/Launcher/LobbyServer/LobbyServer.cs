using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Sandbox.Network;

/// <summary>
/// Knows which lobbies there are, tells players how to reach each other, and passes on what they send when they can't. It can't
/// read any of that: sessions are encrypted from player to player, and an id can't be anyone else's.
/// </summary>
internal sealed class LobbyServer : IDisposable
{
	sealed class Player
	{
		public ulong Id;
		public IPEndPoint Address;
		public List<IPEndPoint> Addresses;
		public long Heard;
		public double Bytes, Questions;
		public long Filled;
	}

	sealed class Lobby
	{
		public PeerLobbyInfo Info;
		public long Heard;
	}

	/// <summary>
	/// A little more than two of what players and owners send to stay known.
	/// </summary>
	const long PlayerLasts = 30_000;
	const long LobbyLasts = 15_000;

	const int MaxPlayers = 20_000;
	const int LobbiesEach = 4;
	const int MaxAnswers = 100;
	const int QuestionsPerSecond = 50;
	const int ProofsPerSecond = 500;
	const long ChallengeLasts = 10_000;

	readonly Socket udp;
	readonly double relayRate;
	readonly byte[] secret = RandomNumberGenerator.GetBytes( 32 );
	readonly Dictionary<ulong, Player> players = new();
	readonly Dictionary<IPEndPoint, Player> byAddress = new();
	readonly Dictionary<ulong, Lobby> lobbies = new();
	double proofs = ProofsPerSecond;
	long now = Environment.TickCount64, proofsFilled, cleaned, told, relayed;

	/// <param name="relayRate">Bytes per second.</param>
	public LobbyServer( int port, double relayRate )
	{
		this.relayRate = relayRate;
		udp = new( AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp ) { ReceiveBufferSize = 4 * 1024 * 1024, SendBufferSize = 4 * 1024 * 1024 };

		// Otherwise one player who's gone makes the next receive fail
		if ( OperatingSystem.IsWindows() ) udp.IOControl( unchecked((int)0x9800000C), [0], null );
		udp.Bind( new IPEndPoint( IPAddress.Any, port ) );
	}

	public void Run()
	{
		var buffer = new byte[2048];
		EndPoint from = new IPEndPoint( IPAddress.Any, 0 );
		while ( true )
		{
			var any = udp.Poll( 500_000, SelectMode.SelectRead );
			now = Environment.TickCount64;
			Clean();
			if ( !any ) continue;

			try
			{
				var size = udp.ReceiveFrom( buffer, SocketFlags.None, ref from );
				OnDatagram( buffer.AsSpan( 0, size ), (IPEndPoint)from );
			}
			catch ( SocketException )
			{
				// Too big, or a player who's gone
			}
			catch ( Exception e ) when ( PeerProtocol.IsBadData( e ) )
			{
			}
		}
	}

	void Clean()
	{
		if ( now - cleaned < 1000 ) return;
		cleaned = now;
		foreach ( var player in players.Values.Where( x => now - x.Heard > PlayerLasts ).ToArray() ) Forget( player );
		foreach ( var lobby in lobbies.Values.Where( x => now - x.Heard > LobbyLasts ).ToArray() ) lobbies.Remove( lobby.Info.Id );

		if ( now - told < 60_000 ) return;
		told = now;
		Console.WriteLine( $"{DateTime.Now:HH:mm} {players.Count} players, {lobbies.Count} lobbies, {relayed / 1024} KB passed on" );
		relayed = 0;
	}

	void Forget( Player player )
	{
		players.Remove( player.Id );
		if ( byAddress.GetValueOrDefault( player.Address ) == player ) byAddress.Remove( player.Address );
	}

	void OnDatagram( ReadOnlySpan<byte> datagram, IPEndPoint from )
	{
		if ( !PeerProtocol.HasHeader( datagram ) ) return;
		var kind = (PeerDatagram)datagram[0];

		if ( kind == PeerDatagram.Enter )
		{
			OnEnter( datagram, from );
			return;
		}

		if ( kind == PeerDatagram.Prove )
		{
			OnProve( datagram, from );
			return;
		}

		// The rest is for those who proved who they are, from where they did
		if ( !byAddress.TryGetValue( from, out var player ) ) return;
		var seconds = (now - player.Filled) / 1000.0;
		player.Filled = now;
		player.Bytes = Math.Min( player.Bytes + seconds * relayRate, relayRate / 2 );
		player.Questions = Math.Min( player.Questions + seconds * QuestionsPerSecond, QuestionsPerSecond );

		if ( kind == PeerDatagram.Relay )
		{
			OnRelay( datagram, player );
			return;
		}

		if ( player.Questions < 1 ) return;
		player.Questions--;
		using var reader = PeerProtocol.Read( datagram );
		switch ( kind )
		{
			case PeerDatagram.Lobby:
				OnLobby( reader, player );
				break;

			case PeerDatagram.Withdraw:
				var id = reader.ReadUInt64();
				if ( lobbies.TryGetValue( id, out var gone ) && gone.Info.Owner == player.Id ) lobbies.Remove( id );
				break;

			case PeerDatagram.Find when datagram.Length >= PeerProtocol.QuestionSize:
				OnFind( reader, player );
				break;

			case PeerDatagram.Introduce:
				if ( !players.TryGetValue( reader.ReadUInt64(), out var other ) || other == player ) break;
				Meet( player, other );
				Meet( other, player );
				break;
		}
	}

	/// <summary>
	/// What this address has to sign. It isn't kept, so that asking for many costs nothing.
	/// </summary>
	byte[] ChallengeFor( ulong id, IPEndPoint address, long time )
	{
		Span<byte> about = stackalloc byte[22];
		BinaryPrimitives.WriteUInt64LittleEndian( about, id );
		address.Address.TryWriteBytes( about[8..], out _ );
		BinaryPrimitives.WriteUInt16LittleEndian( about[12..], (ushort)address.Port );
		BinaryPrimitives.WriteInt64LittleEndian( about[14..], time );
		return HMACSHA256.HashData( secret, about );
	}

	void OnEnter( ReadOnlySpan<byte> datagram, IPEndPoint from )
	{
		// The answer is never bigger than the question
		if ( datagram.Length < PeerProtocol.QuestionSize / 4 ) return;
		using var reader = PeerProtocol.Read( datagram );
		var id = reader.ReadUInt64();
		if ( players.TryGetValue( id, out var player ) && player.Address.Equals( from ) )
		{
			player.Heard = now;
			player.Addresses = AddressesOf( reader.ReadAddresses(), from );
			Welcome( player );
			return;
		}

		var writer = PeerProtocol.Write( PeerDatagram.Challenge );
		writer.Write( ChallengeFor( id, from, now / ChallengeLasts ) );
		Send( writer.Done(), from );
	}

	void OnProve( ReadOnlySpan<byte> datagram, IPEndPoint from )
	{
		proofs = Math.Min( proofs + (now - proofsFilled) / 1000.0 * ProofsPerSecond, ProofsPerSecond );
		proofsFilled = now;
		if ( proofs < 1 ) return;
		proofs--;

		using var reader = PeerProtocol.Read( datagram );
		var key = reader.ReadBytes( PeerProtocol.KeySize );
		var signature = reader.ReadBytes( reader.ReadByte() );
		var addresses = reader.ReadAddresses();
		if ( key.Length < PeerProtocol.KeySize ) return;

		var id = PeerProtocol.IdOf( key );
		using var signer = ECDsa.Create( new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = key[..32], Y = key[32..] } } );
		var time = now / ChallengeLasts;
		if ( !Signed( time ) && !Signed( time - 1 ) ) return;

		// They may have another address now
		if ( players.TryGetValue( id, out var known ) ) Forget( known );
		if ( byAddress.TryGetValue( from, out var before ) ) Forget( before );
		if ( players.Count >= MaxPlayers ) return;

		var player = new Player { Id = id, Address = new( from.Address, from.Port ), Addresses = AddressesOf( addresses, from ), Heard = now, Filled = now, Bytes = relayRate / 2, Questions = QuestionsPerSecond };
		players[id] = byAddress[player.Address] = player;
		Welcome( player );

		bool Signed( long at ) => signer.VerifyData( PeerProtocol.ToSign( ChallengeFor( id, from, at ) ), signature, HashAlgorithmName.SHA256 );
	}

	/// <summary>
	/// Where we see them first, as that's what works from outside.
	/// </summary>
	static List<IPEndPoint> AddressesOf( List<IPEndPoint> said, IPEndPoint seen ) => said.Prepend( new( seen.Address, seen.Port ) ).Distinct().Take( PeerProtocol.MaxAddresses ).ToList();

	void Welcome( Player player )
	{
		var writer = PeerProtocol.Write( PeerDatagram.Entered );
		writer.Write( player.Address );
		Send( writer.Done(), player.Address );
	}

	void Meet( Player to, Player other )
	{
		var writer = PeerProtocol.Write( PeerDatagram.Meet );
		writer.Write( other.Id );
		writer.Write( other.Addresses );
		Send( writer.Done(), to.Address );
	}

	void OnLobby( BinaryReader reader, Player player )
	{
		reader.ReadUInt64();
		var info = PeerLobbyInfo.Read( reader );
		if ( info.Owner != player.Id ) return;

		// When the owner changes, the last one takes it back or it runs out
		if ( lobbies.TryGetValue( info.Id, out var lobby ) )
		{
			if ( lobby.Info.Owner != player.Id ) return;
		}
		else
		{
			if ( lobbies.Values.Count( x => x.Info.Owner == player.Id ) >= LobbiesEach ) return;
			lobbies[info.Id] = lobby = new();
		}

		(lobby.Info, lobby.Heard) = (info, now);
	}

	void OnFind( BinaryReader reader, Player player )
	{
		var (nonce, id, game) = (reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadString());
		var found = id != 0 ? lobbies.Values.Where( x => x.Info.Id == id )
			: lobbies.Values.Where( x => x.Info.IsListed && (game.Length == 0 || game == x.Info.Data.GetValueOrDefault( "game" )) ).OrderByDescending( x => x.Info.Members );

		foreach ( var lobby in found.Take( MaxAnswers ) )
		{
			var writer = PeerProtocol.Write( PeerDatagram.Lobby );
			writer.Write( nonce );
			lobby.Info.Write( writer );
			Send( writer.Done(), player.Address );
		}
	}

	void OnRelay( ReadOnlySpan<byte> datagram, Player player )
	{
		if ( datagram.Length <= PeerProtocol.RelayHeader || datagram.Length > PeerProtocol.MaxDatagram || player.Bytes < datagram.Length ) return;
		if ( !players.TryGetValue( BinaryPrimitives.ReadUInt64LittleEndian( datagram[PeerProtocol.HeaderSize..] ), out var to ) ) return;
		player.Bytes -= datagram.Length;
		relayed += datagram.Length;

		Span<byte> passed = stackalloc byte[datagram.Length];
		datagram.CopyTo( passed );
		passed[0] = (byte)PeerDatagram.Relayed;
		BinaryPrimitives.WriteUInt64LittleEndian( passed[PeerProtocol.HeaderSize..], player.Id );
		Send( passed, to.Address );
	}

	void Send( ReadOnlySpan<byte> datagram, IPEndPoint to )
	{
		try
		{
			udp.SendTo( datagram, SocketFlags.None, to );
		}
		catch ( SocketException )
		{
			// As lost as anywhere on the way
		}
	}

	public void Dispose() => udp.Dispose();
}
