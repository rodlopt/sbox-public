using System.IO;

namespace Sandbox.Network;

/// <summary>
/// Networking for where there's no Steam, like a headset: lobbies, host changes and everything a game does with
/// <see cref="Networking"/> work the same, over <see cref="PeerSocket"/>.
/// </summary>
internal static class PeerNetwork
{
	/// <summary>
	/// Whether lobbies are these ones and not Steam's.
	/// </summary>
	public static bool Enabled { get; private set; }

	static string server, nodes;
	static int lastFound = -1;
	static bool online;
	static PeerIdentity identity;
	static PeerSocket socket;

	/// <summary>
	/// The one socket there is, opened the first time it's used.
	/// </summary>
	public static PeerSocket Socket
	{
		get
		{
			ThreadSafe.AssertIsMainThread();
			if ( socket is not null ) return socket;
			socket = new( identity, server, online ? Application.GameIdent : null, nodes );
			socket.Lobbies.Name = Utility.Steam.PersonaName;
			Log.Info( $"Networking without Steam on port {socket.Port}, {(server is not null ? $"with the lobby server {server}" : online ? "with players on the internet too" : "on this network only")}" );
			return socket;
		}
	}

	/// <param name="folder">Where the player's key is kept.</param>
	/// <param name="name">The name others see, or null for one that's made up.</param>
	/// <param name="internet">Whether to find players on the internet too, see <see cref="PeerMeeting"/>.</param>
	/// <param name="lobbyServer">The address of a lobby server, for players whose routers don't let anyone through. Null for none.</param>
	public static void Enable( string folder, string name, bool internet, string lobbyServer )
	{
		(online, nodes) = (internet, Path.Combine( folder, "players-nodes.bin" ));
		identity = PeerIdentity.Load( Path.Combine( folder, "player.key" ) );
		server = string.IsNullOrWhiteSpace( lobbyServer ) ? null : lobbyServer;
		Utility.Steam.SetPlayer( identity.Id, string.IsNullOrWhiteSpace( name ) ? $"Player {identity.Id % 10000:0000}" : name );
		Enabled = true;
	}

	public static void Shutdown()
	{
		socket?.Dispose();
		(socket, Enabled) = (null, false);
	}

	/// <summary>
	/// The lobbies <see cref="Networking.QueryLobbies(Dictionary{string, string}, bool, System.Threading.CancellationToken)"/> looks for.
	/// </summary>
	public static async Task<List<LobbyInformation>> QueryLobbies( Dictionary<string, string> filters, bool includeOutdated, System.Threading.CancellationToken token )
	{
		if ( !ThreadSafe.IsMainThread ) await MainThread.Wait();
		var found = await Socket.Lobbies.FindAsync( 0, filters.GetValueOrDefault( "game" ), 1000, token );
		var hidden = filters.TryGetValue( "hidden", out var value ) && value.ToBool();
		var lobbies = new List<LobbyInformation>();
		foreach ( var info in found )
		{
			if ( !hidden && info.Data.GetValueOrDefault( "hdn" ) == "1" ) continue;
			if ( filters.Any( x => x.Value is not null && x.Key is not ("hidden" or "hdn") && info.Data.GetValueOrDefault( x.Key ) != x.Value ) ) continue;

			var lobby = new LobbyInformation
			{
				LobbyId = info.Id,
				OwnerId = info.Owner,
				Members = info.Members,
				MaxMembers = info.MaxMembers,
				Ping = info.Ping,
				Data = new( info.Data, StringComparer.OrdinalIgnoreCase )
			};
			if ( !includeOutdated && (lobby.NetworkProtocol == 0 || lobby.IsOutdated) ) continue;
			lobby.Data.Remove( "name", out lobby.Name );
			lobby.Data.Remove( "map", out lobby.Map );
			lobby.Data.Remove( "game", out lobby.Game );
			if ( string.IsNullOrEmpty( lobby.Name ) ) lobby.Name = $"{lobby.LobbyId}";
			lobby.Map ??= "";
			lobby.Game ??= "";
			lobbies.Add( lobby );
		}

		if ( lobbies.Count != lastFound )
		{
			lastFound = lobbies.Count;
			Log.Info( $"Found {lobbies.Count} lobbies, {Socket.PlayersThere} other players are there" );
		}

		return lobbies;
	}
}
