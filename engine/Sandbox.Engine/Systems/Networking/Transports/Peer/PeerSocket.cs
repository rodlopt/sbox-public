using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace Sandbox.Network;

/// <summary>
/// The UDP socket all of a player's sessions, lobbies and questions to a lobby server go through: a router opens a way to a
/// socket, not to a player. Everything happens with <see cref="Sync"/> held, on whichever thread calls <see cref="Pump"/>.
/// </summary>
internal sealed class PeerSocket : IDisposable
{
	readonly Socket udp;
	readonly Thread thread;
	volatile bool closing;

	public Lock Sync { get; } = new();
	public PeerIdentity Identity { get; }
	public int Port { get; }
	public PeerLobbies Lobbies { get; }
	public PeerMeeting Meeting { get; }

	/// <summary>
	/// The time in microseconds of the current <see cref="Pump"/>.
	/// </summary>
	public long Now { get; private set; } = PeerSession.Clock;

	readonly Dictionary<ulong, PeerSession> sessions = new();
	readonly Dictionary<ulong, PeerSession> replacements = new();
	readonly Dictionary<uint, PeerSession> byIndex = new();
	readonly List<PeerSession> ended = new();

	// What other threads want sent
	readonly ConcurrentQueue<(ulong Player, byte Purpose, ulong Lobby, NetPacket Packet, NetFlags Flags)> queued = new();

	/// <param name="identity">Who the player is.</param>
	/// <param name="server">A lobby server's address, or null for none.</param>
	/// <param name="game">The game to find players of on the internet, see <see cref="PeerMeeting"/>. Null for only the local network.</param>
	/// <param name="nodes">The file <see cref="PeerMeeting"/> keeps something in.</param>
	/// <param name="starts">Who <see cref="PeerMeeting"/> asks first, or null for the usual ones.</param>
	public PeerSocket( PeerIdentity identity, string server = null, string game = null, string nodes = null, string[] starts = null )
	{
		Identity = identity;
		udp = new( AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp ) { EnableBroadcast = true, Blocking = false, ReceiveBufferSize = 2 * 1024 * 1024, SendBufferSize = 1024 * 1024 };

		if ( OperatingSystem.IsWindows() )
		{
			// Otherwise one address where nobody listens makes the next receive fail
			const int connectionReset = unchecked((int)0x9800000C);
			udp.IOControl( connectionReset, [0], null );
		}

		// Another copy on the same computer can have the first ones, which finds the rest there too
		for ( var i = 0; i <= PeerProtocol.Ports; i++ )
		{
			try
			{
				udp.Bind( new IPEndPoint( IPAddress.Any, i < PeerProtocol.Ports ? PeerProtocol.FirstPort + i : 0 ) );
				break;
			}
			catch ( SocketException ) when ( i < PeerProtocol.Ports )
			{
			}
		}

		Port = ((IPEndPoint)udp.LocalEndPoint).Port;
		Lobbies = new( this );
		if ( game is not null ) Meeting = new( this, game, nodes, starts );
		serverName = string.IsNullOrWhiteSpace( server ) ? null : server.Trim();
		thread = new( Run ) { Name = "Players", IsBackground = true };
		thread.Start();
	}

	void Run()
	{
		var failed = false;
		while ( !closing )
		{
			try
			{
				bool busy, idle;
				lock ( Sync )
				{
					busy = sessions.Values.Any( x => x.IsBusy );
					idle = sessions.Count == 0;
				}

				udp.Poll( busy ? 1000 : idle ? 50000 : 5000, SelectMode.SelectRead );
				Pump();
				failed = false;
			}
			catch ( Exception e )
			{
				if ( closing ) return;
				if ( !failed ) Log.Error( e, "Networking with other players" );
				failed = true;
				Thread.Sleep( 100 );
			}
		}
	}

	readonly byte[] buffer = new byte[2048];
	readonly List<PeerSession> updating = new();

	/// <summary>
	/// Take in what arrived and send what's due.
	/// </summary>
	public void Pump()
	{
		lock ( Sync )
		{
			if ( closing ) return;
			Now = PeerSession.Clock;
			while ( queued.TryDequeue( out var message ) )
			{
				Find( message.Player )?.Send( message.Purpose, message.Lobby, message.Packet.Span, (message.Flags & NetFlags.Reliable) != 0, (message.Flags & NetFlags.DiscardOnDelay) != 0 );
				message.Packet.Release();
			}

			SendDelayed();
			Receive();
			UpdateServer();
			Lobbies.Update();
			Meeting?.Update();

			updating.Clear();
			updating.AddRange( sessions.Values );
			updating.AddRange( replacements.Values );
			foreach ( var session in updating ) session.Update();

			foreach ( var session in ended ) session.Dispose();
			ended.Clear();
		}
	}

	void Receive()
	{
		EndPoint from = new IPEndPoint( IPAddress.Any, 0 );
		for ( var i = 0; i < 2000 && udp.Poll( 0, SelectMode.SelectRead ); i++ )
		{
			int size;
			try
			{
				size = udp.ReceiveFrom( buffer, SocketFlags.None, ref from );
			}
			catch ( SocketException e ) when ( e.SocketErrorCode is SocketError.WouldBlock or SocketError.ConnectionReset or SocketError.MessageSize or SocketError.NetworkReset )
			{
				continue;
			}

			// How long things take says when they arrived, not when this began
			if ( i % 16 == 15 ) Now = PeerSession.Clock;
			OnDatagram( buffer.AsSpan( 0, size ), new( (IPEndPoint)from, false ) );
		}
	}

	void OnDatagram( ReadOnlySpan<byte> datagram, PeerRoute from )
	{
		if ( datagram.Length < PeerProtocol.HeaderSize ) return;
		if ( Behind is not null && !from.Relayed && !(Behind.TryGetValue( from.Address, out var wrote ) && Now - wrote < 30_000_000) ) return;

		if ( !from.Relayed && PeerMeeting.IsFor( datagram ) )
		{
			Meeting?.OnDatagram( datagram, from.Address );
			return;
		}

		if ( datagram[0] == (byte)PeerDatagram.Data )
		{
			var index = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian( datagram[1..] );
			if ( byIndex.TryGetValue( index, out var session ) ) session.OnData( datagram, from );
			return;
		}

		if ( !PeerProtocol.HasHeader( datagram ) ) return;
		if ( !from.Relayed ) Meeting?.OnHeard( from.Address, datagram.Length );

		try
		{
			switch ( (PeerDatagram)datagram[0] )
			{
				case PeerDatagram.Hello:
					OnHello( datagram, from );
					break;
				case PeerDatagram.Find when !from.Relayed:
					Lobbies.OnFind( PeerProtocol.Read( datagram ), datagram.Length, from.Address );
					break;
				case PeerDatagram.Lobby when !from.Relayed:
					Lobbies.OnInfo( PeerProtocol.Read( datagram ), from.Address, IsServer( from ) );
					break;
				case PeerDatagram.Withdraw when !from.Relayed:
					Lobbies.OnWithdrawn( PeerProtocol.Read( datagram ).ReadUInt64(), from.Address );
					break;
				default:
					if ( IsServer( from ) ) OnServer( (PeerDatagram)datagram[0], datagram );
					break;
			}
		}
		catch ( Exception e ) when ( PeerProtocol.IsBadData( e ) )
		{
			Log.Trace( $"What {from} sent can't be read: {e.Message}" );
		}
	}

	// Sessions

	/// <summary>
	/// Keys take a while to work out, so only so many new players are listened to at once.
	/// </summary>
	const int NewPlayersPerSecond = 20;
	double newPlayers = NewPlayersPerSecond;
	long newPlayersTime;

	void OnHello( ReadOnlySpan<byte> datagram, PeerRoute from )
	{
		if ( PeerSession.Hello.Read( datagram, Identity.Id ) is not { } hello || hello.From == Identity.Id ) return;
		var session = sessions.GetValueOrDefault( hello.From );

		if ( session is null )
		{
			// Whoever is in a lobby with us can start one, and whoever wants into ours
			if ( !Lobbies.Accepts( hello.From ) || !TakeNewPlayer() ) return;
			session = Add( new( this, hello.From ) { Received = Lobbies.OnMessage } );
		}
		else if ( session.HasKeys && !session.IsWith( hello ) )
		{
			// They started again, or someone says they're them. Who it is shows when the keys work, and until then nothing changes
			if ( !replacements.TryGetValue( hello.From, out var other ) || !other.IsWith( hello ) )
			{
				if ( !TakeNewPlayer() ) return;
				if ( other is not null ) byIndex.Remove( other.Index );
				replacements[hello.From] = other = new( this, hello.From ) { IsReplacement = true, Received = Lobbies.OnMessage };
				byIndex[other.Index] = other;
			}

			session = other;
		}

		session.OnHello( hello, from );
	}

	bool TakeNewPlayer()
	{
		newPlayers = Math.Min( newPlayers + (Now - newPlayersTime) / 1e6 * NewPlayersPerSecond, NewPlayersPerSecond );
		newPlayersTime = Now;
		if ( newPlayers < 1 ) return false;
		newPlayers--;
		return true;
	}

	PeerSession Add( PeerSession session )
	{
		sessions[session.Peer] = session;
		byIndex[session.Index] = session;
		return session;
	}

	/// <summary>
	/// The session with a player, started if there's none.
	/// </summary>
	public PeerSession Connect( ulong player, IEnumerable<IPEndPoint> addresses )
	{
		if ( !sessions.TryGetValue( player, out var session ) || session.State is PeerSession.Stage.Leaving )
		{
			session?.Close( "Connecting again" );
			session = Add( new( this, player ) { Received = Lobbies.OnMessage } );
		}

		foreach ( var address in addresses ) session.AddAddress( address );
		return session;
	}

	/// <summary>
	/// How many players answered in the last while, in a lobby or not.
	/// </summary>
	public int PlayersThere
	{
		get
		{
			lock ( Sync ) return Meeting?.There ?? 0;
		}
	}

	public PeerSession Find( ulong player ) => sessions.GetValueOrDefault( player );

	public void OnConnected( PeerSession session )
	{
		if ( session.IsReplacement && replacements.GetValueOrDefault( session.Peer ) == session )
		{
			replacements.Remove( session.Peer );
			if ( sessions.TryGetValue( session.Peer, out var old ) ) old.Close( "They connected again" );
			sessions[session.Peer] = session;
		}

		Log.Info( $"Connected to player {session.Peer} {session.Route?.Describe()}" );
		Lobbies.OnConnected( session );
	}

	public void OnEnded( PeerSession session )
	{
		byIndex.Remove( session.Index );
		ended.Add( session );
		if ( replacements.GetValueOrDefault( session.Peer ) == session ) replacements.Remove( session.Peer );
		if ( sessions.GetValueOrDefault( session.Peer ) != session ) return;

		sessions.Remove( session.Peer );
		Log.Info( $"The connection to player {session.Peer} is over: {session.EndReason}" );
		Lobbies.OnEnded( session );
	}

	/// <summary>
	/// Send a player a message from any thread, without waiting for others.
	/// </summary>
	public void Queue( ulong player, byte purpose, ulong lobby, NetPacket packet, NetFlags flags )
	{
		packet.AddReference();
		queued.Enqueue( (player, purpose, lobby, packet, flags) );
	}

	// Sending

	readonly Queue<(long Due, byte[] Datagram, IPEndPoint To)> delayed = new();

	/// <summary>
	/// Make a network that's worse than this one: ms everything takes longer, and percent that doesn't arrive.
	/// </summary>
	public (int Delay, int Loss) Simulated { get; set; }

	/// <summary>
	/// Act as if no router lets players through to each other, so that only the lobby server is left.
	/// </summary>
	public bool Blocked { get; init; }

	/// <summary>
	/// Act as if behind a home's router: only who we wrote to in the last while gets through, and there's nobody on the local
	/// network. When that was, for each address. Null for no router.
	/// </summary>
	public Dictionary<IPEndPoint, long> Behind { get; init; }

	public void Send( ReadOnlySpan<byte> datagram, IPEndPoint to )
	{
		if ( Blocked && !to.Equals( server ) ) return;
		if ( Behind is not null ) Behind[to] = Now;
		if ( Simulated != (0, 0) )
		{
			if ( Random.Shared.Next( 100 ) < Simulated.Loss ) return;
			if ( Simulated.Delay > 0 )
			{
				delayed.Enqueue( (Now + Simulated.Delay * 1000, datagram.ToArray(), to) );
				return;
			}
		}

		SendNow( datagram, to );
	}

	void SendDelayed()
	{
		while ( delayed.TryPeek( out var next ) && next.Due <= Now )
		{
			delayed.Dequeue();
			SendNow( next.Datagram, next.To );
		}
	}

	void SendNow( ReadOnlySpan<byte> datagram, IPEndPoint to )
	{
		try
		{
			udp.SendTo( datagram, SocketFlags.None, to );
		}
		catch ( SocketException )
		{
			// No way there right now, or no room. It counts as lost, as anywhere on the way
		}
	}

	/// <summary>
	/// Ask everyone on the local network, and other copies on this computer.
	/// </summary>
	public void SendToAll( ReadOnlySpan<byte> datagram )
	{
		if ( Behind is not null ) return;
		foreach ( var address in Broadcasts() )
		{
			for ( var i = 0; i < PeerProtocol.Ports; i++ )
			{
				if ( PeerProtocol.FirstPort + i != Port || !IPAddress.IsLoopback( address ) ) Send( datagram, new( address, PeerProtocol.FirstPort + i ) );
			}
		}
	}

	static HashSet<IPAddress> Broadcasts()
	{
		var found = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
		foreach ( var (address, mask) in LocalNetworks() )
		{
			var (a, m) = (address.GetAddressBytes(), mask.GetAddressBytes());
			found.Add( new( a.Zip( m, ( x, y ) => (byte)(x | ~y) ).ToArray() ) );
		}

		return found;
	}

	static List<(IPAddress Address, IPAddress Mask)> LocalNetworks()
	{
		try
		{
			return NetworkInterface.GetAllNetworkInterfaces()
				.Where( x => x.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown && x.NetworkInterfaceType is not NetworkInterfaceType.Loopback )
				.SelectMany( x => x.GetIPProperties().UnicastAddresses )
				.Where( x => x.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback( x.Address ) && x.IPv4Mask is { } mask && !mask.Equals( IPAddress.Any ) )
				.Select( x => (x.Address, x.IPv4Mask) ).Take( 8 ).ToList();
		}
		catch ( Exception e ) when ( e is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException )
		{
			return new();
		}
	}

	/// <summary>
	/// Where others may reach this player: on the local network, and from outside as the lobby server sees it.
	/// </summary>
	public List<IPEndPoint> OwnAddresses()
	{
		var found = LocalNetworks().Select( x => new IPEndPoint( x.Address, Port ) ).ToList();
		if ( found.Count == 0 )
		{
			try
			{
				// Sends nothing, only finds out which address it would be from
				using var probe = new Socket( AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp );
				probe.Connect( new IPEndPoint( new IPAddress( [192, 0, 2, 1] ), 9 ) );
				if ( probe.LocalEndPoint is IPEndPoint { } local ) found.Add( new( local.Address, Port ) );
			}
			catch ( SocketException )
			{
			}
		}

		if ( Behind is not null ) found.Clear();
		if ( (outside ?? Meeting?.Outside) is { } seen ) found.Insert( 0, seen );
		return found.Distinct().Take( PeerProtocol.MaxAddresses ).ToList();
	}

	// The lobby server

	readonly string serverName;
	IPEndPoint server;
	IPEndPoint outside;
	long nextEnter, entered, nextLookup;
	Task<IPAddress[]> lookup;

	/// <summary>
	/// How often a player tells the server that they're there, which also keeps their router open for it.
	/// </summary>
	const long EnterEvery = 10_000_000;

	public bool HasServer => serverName is not null;

	/// <summary>
	/// Whether the server knows us.
	/// </summary>
	public bool Entered => server is not null && entered > 0 && Now - entered < EnterEvery * 3;

	bool IsServer( PeerRoute from ) => server is not null && !from.Relayed && from.Address.Equals( server );

	void UpdateServer()
	{
		if ( serverName is null ) return;
		if ( server is null )
		{
			if ( lookup is null )
			{
				if ( Now < nextLookup ) return;
				nextLookup = Now + 15_000_000;
				lookup = Dns.GetHostAddressesAsync( ServerHost( out _ ), AddressFamily.InterNetwork );
			}

			if ( !lookup.IsCompleted ) return;
			if ( lookup.IsCompletedSuccessfully && lookup.Result.FirstOrDefault() is { } address )
			{
				ServerHost( out var port );
				server = new( address, port );
			}
			else
			{
				Log.Warning( $"The lobby server {serverName} can't be found: {lookup.Exception?.InnerException?.Message ?? "it has no address"}" );
			}

			lookup = null;
			if ( server is null ) return;
		}

		if ( Now < nextEnter ) return;
		nextEnter = Now + (Entered ? EnterEvery : 1_000_000);
		var writer = PeerProtocol.Write( PeerDatagram.Enter );
		writer.Write( Identity.Id );
		writer.Write( OwnAddresses() );
		Send( writer.Done( PeerProtocol.QuestionSize / 4 ), server );
	}

	string ServerHost( out int port )
	{
		port = PeerProtocol.ServerPort;
		var colon = serverName.LastIndexOf( ':' );
		return colon > 0 && int.TryParse( serverName[(colon + 1)..], out port ) ? serverName[..colon] : serverName;
	}

	public void SendToServer( byte[] datagram )
	{
		if ( Entered ) Send( datagram, server );
	}

	/// <summary>
	/// Have the server tell a player and us how to reach each other.
	/// </summary>
	public void Introduce( ulong player )
	{
		if ( !Entered ) return;
		var writer = PeerProtocol.Write( PeerDatagram.Introduce );
		writer.Write( player );
		Send( writer.Done(), server );
	}

	/// <summary>
	/// Have the server pass a datagram on.
	/// </summary>
	public void Relay( ulong player, ReadOnlySpan<byte> datagram )
	{
		if ( !Entered ) return;
		Span<byte> relayed = stackalloc byte[PeerProtocol.RelayHeader + datagram.Length];
		relayed[0] = (byte)PeerDatagram.Relay;
		System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian( relayed[1..], PeerProtocol.Magic );
		System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian( relayed[PeerProtocol.HeaderSize..], player );
		datagram.CopyTo( relayed[PeerProtocol.RelayHeader..] );
		Send( relayed, server );
	}

	void OnServer( PeerDatagram kind, ReadOnlySpan<byte> datagram )
	{
		switch ( kind )
		{
			case PeerDatagram.Challenge:
				var writer = PeerProtocol.Write( PeerDatagram.Prove );
				writer.Write( Identity.PublicKey );
				var signature = Identity.Sign( PeerProtocol.ToSign( datagram[PeerProtocol.HeaderSize..] ) );
				writer.Write( (byte)signature.Length );
				writer.Write( signature );
				writer.Write( OwnAddresses() );
				Send( writer.Done(), server );
				break;

			case PeerDatagram.Entered:
				outside = PeerProtocol.Read( datagram ).ReadAddress();
				if ( !Entered )
				{
					Log.Info( $"The lobby server {serverName} knows this player now" );
					nextEnter = Now + EnterEvery;
				}

				entered = Now;
				Lobbies.OnEnteredServer();
				break;

			case PeerDatagram.Meet:
				using ( var reader = PeerProtocol.Read( datagram ) )
				{
					var player = reader.ReadUInt64();
					var addresses = reader.ReadAddresses();
					if ( player == Identity.Id ) break;
					if ( sessions.TryGetValue( player, out var session ) )
					{
						foreach ( var address in addresses ) session.AddAddress( address );
					}
					else if ( Lobbies.Accepts( player ) && TakeNewPlayer() )
					{
						// They want to join, and our router only lets them in once we wrote to them
						session = Add( new( this, player ) { Received = Lobbies.OnMessage } );
						foreach ( var address in addresses ) session.AddAddress( address );
					}
				}

				break;

			case PeerDatagram.Relayed when datagram.Length > PeerProtocol.RelayHeader && datagram[PeerProtocol.RelayHeader] is (byte)PeerDatagram.Data or (byte)PeerDatagram.Hello:
				OnDatagram( datagram[PeerProtocol.RelayHeader..], new( null, true ) );
				break;
		}
	}

	public void Dispose()
	{
		if ( closing ) return;

		// Say goodbye, but not for long
		lock ( Sync )
		{
			Lobbies.LeaveAll();
			foreach ( var session in sessions.Values.ToArray() ) session.Leave( "They left" );
		}

		var until = PeerSession.Clock + 1_000_000;
		while ( PeerSession.Clock < until )
		{
			Pump();
			lock ( Sync ) if ( sessions.Count == 0 && delayed.Count == 0 ) break;
			Thread.Sleep( 1 );
		}

		closing = true;
		thread.Join( 1000 );
		udp.Dispose();
		Identity.Dispose();
	}
}
