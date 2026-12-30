using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Sandbox.Network;

/// <summary>
/// What everyone in a lobby knows about it. Its owner makes a new one for every change and sends it to the rest.
/// </summary>
internal sealed record PeerLobbyState( int Version, ulong Owner, int MaxMembers, IReadOnlyList<PeerLobbyMember> Members, IReadOnlyDictionary<string, string> Data )
{
	public bool Has( ulong player ) => Members.Any( x => x.Id == player );
}

internal sealed record PeerLobbyMember( ulong Id, string Name, IReadOnlyList<IPEndPoint> Addresses );

/// <summary>
/// Something that happened in a lobby, for the game's thread: a message from a player, or that the lobby changed. In the order
/// they happened, as a message can be from someone who only just came.
/// </summary>
internal readonly record struct PeerLobbyEvent( ulong From, byte[] Message, PeerLobbyState State );

/// <summary>
/// A lobby this player is in. Every member has a session with every other one, and if the owner goes the member who has been in
/// it for longest is the next.
/// </summary>
internal sealed class PeerLobby( PeerLobbies lobbies, ulong id, PeerLobbyState state )
{
	public ulong Id => id;

	/// <summary>
	/// Can be read by any thread.
	/// </summary>
	public PeerLobbyState State
	{
		get => Volatile.Read( ref state );
		private set => Volatile.Write( ref state, value );
	}

	public System.Collections.Concurrent.ConcurrentQueue<PeerLobbyEvent> Events { get; } = new();

	public bool IsClosed { get; private set; }

	ulong Me => lobbies.Socket.Identity.Id;
	public bool IsOwner => State.Owner == Me;

	// From members who say they own it, which the owner hasn't said yet
	readonly Dictionary<ulong, PeerLobbyState> early = new();

	public void Take( ulong from, PeerLobbyState next )
	{
		if ( IsClosed || !State.Has( from ) ) return;
		if ( from != State.Owner )
		{
			early[from] = next;
			return;
		}

		if ( next.Version <= State.Version ) return;
		Change( next );
	}

	/// <summary>
	/// Something the owner does.
	/// </summary>
	public void Edit( Func<PeerLobbyState, PeerLobbyState> edit )
	{
		if ( IsClosed || !IsOwner ) return;
		var next = edit( State );
		if ( ReferenceEquals( next, State ) ) return;
		next = next with { Version = State.Version + 1 };

		// Before the change, which ends the sessions when it's us who leaves
		foreach ( var member in State.Members.Concat( next.Members ).Select( x => x.Id ).Distinct() )
			if ( member != Me ) lobbies.Send( member, this, next );
		Change( next );
		if ( !IsClosed ) lobbies.Announce( this );
	}

	public void SetData( string key, string value ) => Edit( x =>
	{
		if ( x.Data.GetValueOrDefault( key ) == value ) return x;
		var data = new Dictionary<string, string>( x.Data, StringComparer.OrdinalIgnoreCase );
		if ( value is null ) data.Remove( key );
		else data[key] = value;
		return x with { Data = data };
	} );

	void Change( PeerLobbyState next )
	{
		State = next;
		Events.Enqueue( new( 0, null, next ) );
		if ( !next.Has( Me ) )
		{
			Close();
			return;
		}

		foreach ( var member in next.Members )
			if ( member.Id != Me ) lobbies.Socket.Connect( member.Id, member.Addresses );

		if ( early.Remove( next.Owner, out var said ) ) Take( next.Owner, said );
	}

	/// <summary>
	/// A member can't be reached any more, or said they left.
	/// </summary>
	public void OnGone( ulong player )
	{
		if ( IsClosed || !State.Has( player ) ) return;
		var members = State.Members.Where( x => x.Id != player ).ToArray();
		if ( IsOwner )
		{
			Edit( x => x with { Members = members } );
			return;
		}

		// The owner says who's in it, except when it's the owner who went
		if ( player != State.Owner ) return;
		var next = State with { Owner = members[0].Id, Members = members };
		Change( next );
		if ( IsOwner ) Edit( x => x with { } );
	}

	public void Close()
	{
		if ( IsClosed ) return;
		IsClosed = true;
		lobbies.OnClosed( this );
	}
}

/// <summary>
/// The lobbies this player is in, and finding and joining those of others.
/// </summary>
internal sealed class PeerLobbies( PeerSocket socket )
{
	/// <summary>
	/// What a message in a session is for.
	/// </summary>
	enum Purpose : byte
	{
		/// <summary>For the game, with the lobby before it.</summary>
		Game = 0,
		Join,
		Refused,
		State,
		Left
	}

	public const byte GameMessage = (byte)Purpose.Game;

	/// <summary>
	/// Where a game's message starts, after the lobby.
	/// </summary>
	public const int GameHeader = sizeof( ulong );

	public enum Refusal : byte
	{
		None,
		NotFound,
		Full
	}

	public PeerSocket Socket => socket;

	/// <summary>
	/// The name others see.
	/// </summary>
	public string Name { get; set; } = "Player";

	readonly List<PeerLobby> lobbies = new();

	/// <summary>
	/// Whether to talk to this player: anyone may ask to join a lobby that's ours.
	/// </summary>
	public bool Accepts( ulong player ) => joining is { } join && join.Info?.Owner == player || lobbies.Any( x => x.IsOwner || x.State.Has( player ) );

	PeerLobbyMember Self() => new( socket.Identity.Id, Name, socket.OwnAddresses() );

	public PeerLobby Create( int maxMembers, IReadOnlyDictionary<string, string> data )
	{
		lock ( socket.Sync )
		{
			var lobby = new PeerLobby( this, PeerProtocol.NewLobbyId(), new( 1, socket.Identity.Id, Math.Clamp( maxMembers, 1, 250 ), [Self()], new Dictionary<string, string>( data, StringComparer.OrdinalIgnoreCase ) ) );
			lobbies.Add( lobby );

			// Those who look for one hear of it at once
			nextTry = 0;
			return lobby;
		}
	}

	/// <summary>
	/// Leave a lobby. What was sent before still arrives.
	/// </summary>
	public void Leave( PeerLobby lobby )
	{
		lock ( socket.Sync )
		{
			if ( lobby.IsClosed ) return;
			var state = lobby.State;
			if ( lobby.IsOwner && state.Members.Count > 1 )
			{
				// Who's next has to be sure
				var members = state.Members.Where( x => x.Id != socket.Identity.Id ).ToArray();
				lobby.Edit( x => x with { Owner = members[0].Id, Members = members } );
				return;
			}

			foreach ( var member in state.Members ) Send( member.Id, Purpose.Left, lobby.Id );
			lobby.Close();
		}
	}

	public void LeaveAll()
	{
		foreach ( var lobby in lobbies.ToArray() ) Leave( lobby );
	}

	public void OnClosed( PeerLobby lobby )
	{
		lobbies.Remove( lobby );

		// Players in none of our lobbies aren't of interest any more
		foreach ( var member in lobby.State.Members.Select( x => x.Id ) )
			if ( member != socket.Identity.Id && !lobbies.Any( x => x.State.Has( member ) ) ) socket.Find( member )?.Leave( "They left the lobby" );

		var gone = PeerProtocol.Write( PeerDatagram.Withdraw );
		gone.Write( lobby.Id );
		var datagram = gone.Done();
		socket.SendToServer( datagram );
		socket.SendToAll( datagram );
		socket.Meeting?.Tell( datagram );
	}

	public void OnEnded( PeerSession session )
	{
		foreach ( var lobby in lobbies.ToArray() )
		{
			var isLink = lobby.IsOwner || lobby.State.Owner == session.Peer;
			if ( isLink ) lobby.OnGone( session.Peer );
		}

		if ( joining is { } join && join.Session == session ) join.Session = null;
	}

	long nextTry;

	public void Update()
	{
		if ( socket.Now < nextTry ) return;
		nextTry = socket.Now + 5_000_000;

		foreach ( var lobby in lobbies.ToArray() )
		{
			// Members without a way to each other go through the host meanwhile
			foreach ( var member in lobby.State.Members )
				if ( member.Id != socket.Identity.Id ) socket.Connect( member.Id, member.Addresses );

			if ( !lobby.IsOwner ) continue;
			Announce( lobby );
			if ( lobby.State.Data.Count > 0 && InfoOf( lobby ) is { IsListed: true } info ) socket.SendToAll( WriteInfo( 0, info ) );
			if ( lobby.State.Members.Count < lobby.State.MaxMembers ) socket.Meeting?.Want( 15_000_000 );
		}
	}

	// Messages

	static BinaryWriter Write() => new( new MemoryStream(), Encoding.UTF8 );

	void Send( ulong player, Purpose purpose, ulong lobby, BinaryWriter message = null )
	{
		if ( player != socket.Identity.Id ) socket.Find( player )?.Send( (byte)purpose, lobby, message?.Done() ?? [], reliable: true );
	}

	public void Send( ulong player, PeerLobby lobby, PeerLobbyState state )
	{
		var writer = Write();
		writer.Write( state.Version );
		writer.Write( state.Owner );
		writer.Write( state.MaxMembers );
		writer.Write( state.Members.Count );
		foreach ( var member in state.Members )
		{
			writer.Write( member.Id );
			writer.Write( member.Name );
			writer.Write( member.Addresses );
		}

		writer.Write( state.Data.Count );
		foreach ( var (key, value) in state.Data )
		{
			writer.Write( key );
			writer.Write( value );
		}

		Send( player, Purpose.State, lobby.Id, writer );
	}

	static PeerLobbyState ReadState( BinaryReader reader )
	{
		var (version, owner, max) = (reader.ReadInt32(), reader.ReadUInt64(), reader.ReadInt32());
		var members = new List<PeerLobbyMember>();
		for ( var count = reader.ReadInt32(); count > 0; count-- ) members.Add( new( reader.ReadUInt64(), reader.ReadString(), reader.ReadAddresses() ) );
		var data = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		for ( var count = reader.ReadInt32(); count > 0; count-- ) data[reader.ReadString()] = reader.ReadString();
		return new( version, owner, max, members, data );
	}

	public void OnMessage( PeerSession session, byte purpose, byte[] message )
	{
		if ( message.Length < sizeof( ulong ) ) return;
		var id = BitConverter.ToUInt64( message );
		var lobby = lobbies.FirstOrDefault( x => x.Id == id );

		if ( purpose == GameMessage )
		{
			if ( lobby?.State.Has( session.Peer ) == true ) lobby.Events.Enqueue( new( session.Peer, message, null ) );
			return;
		}

		using var reader = new BinaryReader( new MemoryStream( message ), Encoding.UTF8 );
		reader.ReadUInt64();
		try
		{
			switch ( (Purpose)purpose )
			{
				case Purpose.Join:
					OnJoin( session, id, lobby, reader );
					break;

				case Purpose.Refused when joining is { } join && join.Session == session:
					join.Done.TrySetResult( ((Refusal)reader.ReadByte(), null) );
					break;

				case Purpose.State:
					var state = ReadState( reader );
					if ( lobby is not null ) lobby.Take( session.Peer, state );
					else if ( joining is { } join && join.Session == session && join.Id == id && state.Owner == session.Peer && state.Has( session.Peer ) && state.Has( socket.Identity.Id ) )
					{
						lobbies.Add( lobby = new( this, id, state with { Version = state.Version - 1 } ) );
						lobby.Take( session.Peer, state );
						join.Done.TrySetResult( (Refusal.None, lobby) );
					}

					break;

				case Purpose.Left:
					lobby?.OnGone( session.Peer );
					break;
			}
		}
		catch ( Exception e ) when ( PeerProtocol.IsBadData( e ) )
		{
			session.Close( "They sent what can't be read" );
		}
	}

	void OnJoin( PeerSession session, ulong id, PeerLobby lobby, BinaryReader reader )
	{
		var name = reader.ReadString();
		var addresses = reader.ReadAddresses();
		var refusal = lobby is not { IsOwner: true } ? Refusal.NotFound
			: lobby.State.Has( session.Peer ) ? Refusal.None
			: lobby.State.Members.Count >= lobby.State.MaxMembers ? Refusal.Full : Refusal.None;

		if ( refusal != Refusal.None )
		{
			var refused = Write();
			refused.Write( (byte)refusal );
			Send( session.Peer, Purpose.Refused, id, refused );
			return;
		}

		// Where we see them from is where others outside may too
		if ( session.Route is { Relayed: false, Address: { } seen } && !addresses.Contains( seen ) ) addresses.Insert( 0, seen );
		var member = new PeerLobbyMember( session.Peer, name.Length > 64 ? name[..64] : name, addresses.Take( PeerProtocol.MaxAddresses ).ToList() );
		lobby.Edit( x => x with { Members = [.. x.Members.Where( m => m.Id != member.Id ), member] } );
	}

	// Finding

	sealed class Search
	{
		public ulong Nonce, Lobby;
		public string Game;
		public long Started;
		public Dictionary<ulong, PeerLobbyInfo> Found = new();
	}

	readonly List<Search> searches = new();

	byte[] WriteFind( Search search, ulong lobby, string game )
	{
		var writer = PeerProtocol.Write( PeerDatagram.Find );
		writer.Write( search.Nonce );
		writer.Write( lobby );
		writer.Write( game?.Length > 200 ? "" : game ?? "" );
		return writer.Done( PeerProtocol.QuestionSize );
	}

	/// <summary>
	/// Ask a player about their lobbies, for whoever searches now, and tell them about ours. Without either it only lets them
	/// through our router.
	/// </summary>
	public void Ask( IPEndPoint address )
	{
		var search = searches.LastOrDefault();
		if ( search is not null ) socket.Send( WriteFind( search, search.Lobby, search.Game ), address );

		var told = false;
		foreach ( var lobby in lobbies )
		{
			if ( !lobby.IsOwner || InfoOf( lobby ) is not { IsListed: true } info ) continue;
			socket.Send( WriteInfo( 0, info, PeerProtocol.QuestionSize ), address );
			told = true;
		}

		if ( search is null && !told ) socket.Send( PeerProtocol.Write( PeerDatagram.Knock ).Done( PeerProtocol.QuestionSize ), address );
	}

	/// <summary>
	/// What owners said about their lobbies without being asked, and when. They say it every few seconds.
	/// </summary>
	readonly Dictionary<ulong, (PeerLobbyInfo Info, long Time)> told = new();
	const long ToldFor = 13_000_000;
	const int MaxTold = 200;

	void OnTold( PeerLobbyInfo info, IPEndPoint from )
	{
		foreach ( var old in told.Where( x => socket.Now - x.Value.Time > ToldFor ).Select( x => x.Key ).ToArray() ) told.Remove( old );
		var known = told.GetValueOrDefault( info.Id ).Info;
		if ( known is null && told.Count >= MaxTold || info.Owner == socket.Identity.Id ) return;

		info.Addresses.Add( from );
		if ( known?.Owner == info.Owner ) info.Addresses.AddRange( known.Addresses.Where( x => !x.Equals( from ) ).Take( PeerProtocol.MaxAddresses - 1 ) );
		told[info.Id] = (info, socket.Now);
	}

	/// <summary>
	/// The owner at this address closed a lobby or isn't its owner any more.
	/// </summary>
	public void OnWithdrawn( ulong lobby, IPEndPoint from )
	{
		if ( told.TryGetValue( lobby, out var known ) && known.Info.Addresses[0].Equals( from ) ) told.Remove( lobby );
	}

	void AddTold( Search search )
	{
		foreach ( var (id, (info, time)) in told )
		{
			if ( socket.Now - time > ToldFor ) continue;
			if ( search.Lobby != 0 ? id == search.Lobby : string.IsNullOrEmpty( search.Game ) || search.Game == info.Data.GetValueOrDefault( "game" ) )
				search.Found.TryAdd( id, info );
		}
	}

	/// <summary>
	/// Ask the local network, the lobby server and players found on the internet, and wait for answers: for
	/// <paramref name="wait"/> ms, longer when the internet was only just asked, or until the <paramref name="lobby"/> that's asked
	/// for answers itself.
	/// </summary>
	public async Task<List<PeerLobbyInfo>> FindAsync( ulong lobby, string game, int wait, CancellationToken token )
	{
		var search = new Search { Nonce = (ulong)Random.Shared.NextInt64(), Lobby = lobby, Game = game };
		lock ( socket.Sync ) searches.Add( search );
		try
		{
			for ( var waited = 0; !token.IsCancellationRequested; waited += 50 )
			{
				lock ( socket.Sync )
				{
					socket.Meeting?.Want( 30_000_000 );
					AddTold( search );
					if ( waited >= wait && (search.Found.Count > 0 || socket.Meeting?.MayFindMore != true) ) break;

					// Any of them can get lost
					if ( waited % 300 == 0 )
					{
						search.Started = PeerSession.Clock;
						var find = WriteFind( search, lobby, game );
						socket.SendToAll( find );
						socket.SendToServer( find );
						socket.Meeting?.AskAgain();
					}

					if ( lobby != 0 && search.Found.Count > 0 ) break;
				}

				await Task.Delay( 50, CancellationToken.None );
			}
		}
		finally
		{
			lock ( socket.Sync ) searches.Remove( search );
		}

		lock ( socket.Sync ) return search.Found.Values.Where( x => x.Owner != socket.Identity.Id ).ToList();
	}

	static PeerLobbyInfo InfoOf( PeerLobby lobby ) => new( lobby.Id, lobby.State.Owner, lobby.State.Members.Count, lobby.State.MaxMembers, new( lobby.State.Data, StringComparer.OrdinalIgnoreCase ) );

	static byte[] WriteInfo( ulong nonce, PeerLobbyInfo info, int atLeast = 0 )
	{
		var writer = PeerProtocol.Write( PeerDatagram.Lobby );
		writer.Write( nonce );
		info.Write( writer );
		return writer.Done( atLeast );
	}

	public void OnFind( BinaryReader question, int size, IPEndPoint from )
	{
		if ( size < PeerProtocol.QuestionSize ) return;
		var (nonce, id, game) = (question.ReadUInt64(), question.ReadUInt64(), question.ReadString());
		foreach ( var lobby in lobbies )
		{
			if ( !lobby.IsOwner ) continue;
			var info = InfoOf( lobby );

			// One that isn't public is only for those who were told its id
			var asked = id != 0 ? id == lobby.Id : info.IsListed && (game.Length == 0 || game == info.Data.GetValueOrDefault( "game" ));
			if ( asked ) socket.Send( WriteInfo( nonce, info ), from );
		}
	}

	public void OnInfo( BinaryReader answer, IPEndPoint from, bool isServer )
	{
		var nonce = answer.ReadUInt64();
		if ( nonce == 0 && !isServer )
		{
			OnTold( PeerLobbyInfo.Read( answer ), from );
			return;
		}

		var search = searches.FirstOrDefault( x => x.Nonce == nonce );
		if ( search is null || search.Found.Count > 2000 ) return;
		var info = PeerLobbyInfo.Read( answer );
		var known = search.Found.GetValueOrDefault( info.Id );

		if ( isServer )
		{
			search.Found.TryAdd( info.Id, info );
			return;
		}

		// Its owner's own answer says where they are
		info.Addresses.AddRange( known?.Addresses ?? [] );
		if ( !info.Addresses.Contains( from ) && info.Addresses.Count < PeerProtocol.MaxAddresses ) info.Addresses.Add( from );
		info.Ping = (int)((PeerSession.Clock - search.Started) / 1000);
		search.Found[info.Id] = info;
	}

	/// <summary>
	/// Tell the lobby server about a lobby of ours.
	/// </summary>
	public void Announce( PeerLobby lobby )
	{
		if ( socket.Entered ) socket.SendToServer( WriteInfo( 0, InfoOf( lobby ) ) );
		socket.Meeting?.AskAgain();
	}

	bool wasEntered;

	public void OnEnteredServer()
	{
		if ( wasEntered ) return;
		wasEntered = true;
		nextTry = 0;
	}

	// Joining

	sealed class Joining
	{
		public ulong Id;
		public PeerLobbyInfo Info;
		public PeerSession Session;
		public readonly TaskCompletionSource<(Refusal, PeerLobby)> Done = new( TaskCreationOptions.RunContinuationsAsynchronously );
	}

	Joining joining;

	/// <summary>
	/// Join a lobby. When there's none in the end, <c>Error</c> says why.
	/// </summary>
	public async Task<(Refusal Refusal, PeerLobby Lobby, string Error)> JoinAsync( ulong id, CancellationToken token )
	{
		var found = (await FindAsync( id, null, 3000, token )).FirstOrDefault( x => x.Id == id );
		if ( token.IsCancellationRequested ) return default;
		if ( found is null ) return (Refusal.NotFound, null, socket.HasServer && !socket.Entered ? "The lobby server doesn't answer, and the lobby isn't on this network." : "The lobby can't be found.");

		var join = new Joining { Id = id, Info = found };
		lock ( socket.Sync )
		{
			joining?.Done.TrySetCanceled();
			joining = join;
			join.Session = socket.Connect( found.Owner, found.Addresses );
			if ( join.Session.State == PeerSession.Stage.Connected ) SendJoin( join );
		}

		try
		{
			string ended = null;
			for ( var waited = 0; waited < 15000 && !token.IsCancellationRequested; waited += 50 )
			{
				if ( await Task.WhenAny( join.Done.Task, Task.Delay( 50, CancellationToken.None ) ) == join.Done.Task )
				{
					if ( join.Done.Task.IsCanceled ) return default;
					var (refusal, lobby) = await join.Done.Task;
					return (refusal, lobby, refusal switch { Refusal.Full => "The lobby is full.", Refusal.NotFound => "The lobby is gone.", _ => null });
				}

				lock ( socket.Sync ) if ( join.Session is null )
				{
					ended = "The lobby's owner can't be reached.";
					break;
				}
			}

			lock ( socket.Sync )
			{
				// It can have been too late by a moment
				if ( join.Done.Task is { IsCompletedSuccessfully: true, Result.Item2: { } late } )
				{
					if ( !token.IsCancellationRequested ) return (Refusal.None, late, null);
					Leave( late );
				}
			}

			return token.IsCancellationRequested ? default : (Refusal.None, null, ended ?? "The lobby's owner didn't answer.");
		}
		finally
		{
			lock ( socket.Sync )
			{
				if ( joining == join ) joining = null;
				if ( join.Session is { } session && !lobbies.Any( x => x.State.Has( session.Peer ) ) ) session.Leave( "They don't want to join any more" );
			}
		}
	}

	void SendJoin( Joining join )
	{
		var writer = Write();
		writer.Write( Name );
		writer.Write( socket.OwnAddresses() );
		Send( join.Info.Owner, Purpose.Join, join.Id, writer );
	}

	public void OnConnected( PeerSession session )
	{
		if ( joining is { } join && join.Info.Owner == session.Peer )
		{
			join.Session = session;
			SendJoin( join );
		}
	}
}
