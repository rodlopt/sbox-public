using System.Threading.Tasks;

/// <summary>
/// Plays with whoever else plays this: joins them, or waits for them in a lobby of its own. Everyone's head and hands move a
/// person that the others see.
/// </summary>
public sealed class Multiplayer : Component
{
	[RequireComponent] public Explorer Explorer { get; set; }

	/// <summary>
	/// What others look like, which each player gets a copy of.
	/// </summary>
	[Property] public GameObject Look { get; set; }
	[Property] public int MaxPlayers { get; set; } = 8;

	/// <summary>
	/// How it's going, for the <see cref="Sign"/>.
	/// </summary>
	public static string Status { get; private set; } = "";

	Avatar avatar;
	bool busy;
	TimeUntil next;
	string told;

	protected override void OnUpdate()
	{
		// Players would only be in the way of measuring
		if ( Explorer.IsTouring ) return;

		if ( Networking.IsActive && !Networking.IsConnecting && !avatar.IsValid() ) avatar = Avatar.Spawn( Look, Explorer );
		Tell( busy && !Networking.IsActive ? "Looking for other players"
			: !Networking.IsActive ? "Not connected"
			: Networking.IsConnecting ? "Joining other players"
			: Connection.All.Count == 1 ? "Waiting for other players"
			: $"{Connection.All.Count} players, {(Networking.IsHost ? "this one hosts" : $"{Connection.Host?.Ping:0} ms to the host")}" );

		if ( busy || !next || Networking.IsActive && (Networking.IsConnecting || !Networking.IsHost || Connection.All.Count > 1) ) return;
		_ = FindOthers();
	}

	/// <summary>
	/// Two who look at the same time find nobody and both wait for the other. So whoever is alone looks again now and then, and
	/// one of the two, whose id is higher, goes to the other.
	/// </summary>
	async Task FindOthers()
	{
		busy = true;
		try
		{
			var lobbies = await Networking.QueryLobbies( Game.Ident );
			if ( !this.IsValid() || Networking.IsActive && Connection.All.Count > 1 ) return;

			var other = lobbies.Where( x => x.Members < x.MaxMembers && (!Networking.IsActive || x.Members > 1 || x.OwnerId < Game.SteamId.ValueUnsigned) )
				.OrderByDescending( x => x.Members ).ThenBy( x => x.OwnerId ).ToArray();
			if ( other.Length > 0 )
			{
				Log.Info( $"Joining {other[0].Name}, {other[0].Members} players" );
				if ( Networking.IsActive ) Networking.Disconnect();
				if ( await Networking.TryConnectSteamId( other[0].LobbyId ) ) return;
				Log.Info( "That didn't work" );
				if ( !this.IsValid() ) return;
			}

			if ( !Networking.IsActive ) Networking.CreateLobby( new() { MaxPlayers = MaxPlayers, DestroyWhenHostLeaves = false } );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Looking for other players didn't work: {e}" );
		}
		finally
		{
			(busy, next) = (false, 5);
		}
	}

	void Tell( string status )
	{
		Status = status;

		// Not each time the ping changes
		var kind = status.Split( ',' )[0];
		if ( told == kind ) return;
		told = kind;
		Log.Info( status );
	}
}
