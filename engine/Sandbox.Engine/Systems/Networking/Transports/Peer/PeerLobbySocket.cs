using System.Threading;

namespace Sandbox.Network;

/// <summary>
/// A <see cref="PeerLobby"/> for the engine, as <see cref="SteamLobbySocket"/> is for Steam's: everyone has a connection to
/// everyone. The owner is only who a joiner handshakes with, and afterwards it follows the host.
/// </summary>
internal sealed class PeerLobbySocket : NetworkSocket
{
	readonly PeerSocket socket;
	readonly PeerLobby lobby;
	readonly Dictionary<ulong, PeerLobbyConnection> connections = new();
	NetworkSystem system;
	PeerLobbyState state;
	bool disposed;

	internal override bool SupportsHostMigration => true;

	public ulong Id => lobby.Id;

	PeerLobbySocket( PeerSocket socket, PeerLobby lobby )
	{
		(this.socket, this.lobby, state) = (socket, lobby, lobby.State);
	}

	public static PeerLobbySocket Create( LobbyConfig config )
	{
		var name = string.IsNullOrEmpty( config.Name ) ? Utility.Steam.PersonaName : config.Name;
		Networking.UpdateServerName( name );
		Networking.MaxPlayers = config.MaxPlayers;
		Networking.IsDedicatedServer = false;

		var data = new Dictionary<string, string>( Networking.ServerData, StringComparer.OrdinalIgnoreCase )
		{
			["lobby_type"] = "scene",
			["name"] = name,
			["hdn"] = config.Hidden ? "1" : "0",
			["dev"] = Application.IsEditor ? "1" : "0",
			["game"] = Application.GameIdent ?? "",
			["map"] = Application.Map?.Text ?? "",
			["api"] = Engine.Protocol.Api.ToString(),
			["protocol"] = Engine.Protocol.Network.ToString(),
			["access_level"] = $"{config.Privacy}",
			["pw"] = Networking.System?.Access.HasPassword == true ? "1" : "0",
		};
		var socket = PeerNetwork.Socket;
		var made = new PeerLobbySocket( socket, socket.Lobbies.Create( config.MaxPlayers, data ) );
		Log.Info( $"Made lobby {made.Id} for {config.MaxPlayers} players" );
		return made;
	}

	public static async Task<(PeerLobbies.Refusal Refusal, PeerLobbySocket Socket, string Error)> Join( ulong id, CancellationToken token )
	{
		var socket = PeerNetwork.Socket;
		var (refusal, lobby, error) = await socket.Lobbies.JoinAsync( id, token );
		return (refusal, lobby is null ? null : new( socket, lobby ), error);
	}

	internal override void Initialize( NetworkSystem networkSystem )
	{
		system = networkSystem;
		UpdateConnections( lobby.State );
	}

	void UpdateConnections( PeerLobbyState next )
	{
		state = next;
		foreach ( var member in next.Members )
		{
			if ( member.Id == socket.Identity.Id || connections.ContainsKey( member.Id ) ) continue;
			var connection = connections[member.Id] = new( this, member );
			OnClientConnect?.Invoke( connection );
		}

		foreach ( var gone in connections.Values.Where( x => !next.Has( x.Player ) ).ToArray() )
		{
			OnClientDisconnect?.Invoke( gone );
			connections.Remove( gone.Player );
			gone.Close( 0, "Left the lobby" );
		}

		// As in SteamLobbySocket: until we're in the game the owner is the host
		if ( system is null || system.IsHost || Connection.Local.State == Connection.ChannelState.Connected ) return;
		if ( !connections.TryGetValue( next.Owner, out var owner ) || system.HostConnection == owner ) return;
		var hadHost = system.HostConnection is not null;
		system.SetHostConnection( owner );
		if ( !hadHost ) return;

		Log.Info( "The lobby's owner changed while connecting - restarting handshake" );
		system.RestartHandshake();
	}

	internal override void GetIncomingMessages( NetworkSystem.MessageHandler handler )
	{
		while ( !disposed && lobby.Events.TryDequeue( out var next ) )
		{
			if ( next.State is not null ) UpdateConnections( next.State );
			else if ( connections.TryGetValue( next.From, out var connection ) ) connection.OnRawPacketReceived( next.Message.AsSpan( PeerLobbies.GameHeader ), handler );
		}
	}

	internal override void ProcessMessagesInThread()
	{
		socket.Simulated = (Networking.FakeLag, Networking.FakePacketLoss);
		socket.Pump();
	}

	public void Send( PeerLobbyConnection to, NetPacket packet, NetFlags flags )
	{
		if ( !disposed ) socket.Queue( to.Player, PeerLobbies.GameMessage, lobby.Id, packet, flags );
	}

	/// <summary>
	/// How the session with a player is.
	/// </summary>
	public (PeerSession.Stage? Stage, ConnectionStats Stats, string Route) Look( PeerLobbyConnection at )
	{
		lock ( socket.Sync )
		{
			return socket.Find( at.Player ) is { } session ? (session.State, session.GetStats( at.DisplayName ), $"{session.Route}") : default;
		}
	}

	void Edit( Action<PeerLobby> edit )
	{
		lock ( socket.Sync ) edit( lobby );
	}

	internal override void SetData( string key, string value ) => Edit( x => x.SetData( key, value ) );
	internal override void SetServerName( string name ) => SetData( "name", name );
	internal override void SetAddons( string ids ) => SetData( "addons", ids );

	internal override void OnHostChanged( Connection newHost )
	{
		if ( newHost is PeerLobbyConnection next ) SetOwner( next.Player );
	}

	void SetOwner( ulong player ) => Edit( x => x.Edit( state => state.Has( player ) && state.Owner != player ? state with { Owner = player } : state ) );

	internal override void Tick( NetworkSystem networkSystem )
	{
		if ( disposed || lobby.State.Owner != socket.Identity.Id ) return;

		if ( !networkSystem.IsHost )
		{
			// The last owner went without saying who's next, but the host is who joiners have to meet
			if ( networkSystem.HostConnection is PeerLobbyConnection host ) SetOwner( host.Player );
			return;
		}

		SetData( "map", Application.Map?.Text ?? "" );
		SetData( "pw", networkSystem.Access.HasPassword ? "1" : "0" );
	}

	internal override void OnConnectionInfoUpdated( NetworkSystem networkSystem )
	{
		foreach ( var info in networkSystem.ConnectionInfo.All )
			if ( connections.TryGetValue( info.Value.SteamId, out var connection ) ) connection.UpdateFromInfo( info.Value );
	}

	internal override void Dispose()
	{
		if ( disposed ) return;
		disposed = true;

		// What's queued goes first
		socket.Pump();
		socket.Lobbies.Leave( lobby );
		foreach ( var connection in connections.Values ) connection.Close( 0, "Left the lobby" );
		connections.Clear();
	}
}

/// <summary>
/// The connection to another player in a <see cref="PeerLobbySocket"/>.
/// </summary>
internal sealed class PeerLobbyConnection : Connection
{
	readonly PeerLobbySocket lobby;

	/// <summary>
	/// Their id, which only they can have.
	/// </summary>
	public ulong Player { get; }

	public PeerLobbyConnection( PeerLobbySocket lobby, PeerLobbyMember member )
	{
		(this.lobby, Player) = (lobby, member.Id);
		CloseDirectRoute();
	}

	internal override ulong VerifiedSteamId => Player;

	public override string Address => $"{Player}";
	public override float Latency => Stats.Ping / 1000f;

	bool closed;
	RealTimeUntil nextLook;
	ConnectionStats stats;

	public override ConnectionStats Stats
	{
		get
		{
			if ( nextLook )
			{
				nextLook = 0.5f;
				stats = lobby.Look( this ).Stats;
			}

			return stats;
		}
	}

	internal override string RelayRoute => lobby.Look( this ).Route;

	internal override void InternalSend( NetPacket packet, NetFlags flags )
	{
		if ( !closed ) lobby.Send( this, packet, flags );
	}

	internal override void InternalRecv( NetworkSystem.MessageHandler handler )
	{
	}

	internal override void InternalClose( int closeCode, string closeReason ) => closed = true;

	internal void UpdateFromInfo( ConnectionInfo info ) => Id = info.ConnectionId;

	/// <summary>
	/// Clients talk straight to each other once they have a session, and through the host until then.
	/// </summary>
	internal override void Tick( NetworkSystem parent )
	{
		if ( closed || parent.IsHost ) return;
		if ( lobby.Look( this ).Stage == PeerSession.Stage.Connected ) OpenDirectRoute();
		else CloseDirectRoute();
	}
}
