using Sandbox.Engine;
using Sandbox.Internal;
using Sandbox.Network;

namespace Sandbox.Portable;

/// <summary>
/// The game that runs, as the engine's networking sees it. Everyone has the same app with the same content and code, so none of
/// it is sent to a player who joins, only the scene and the settings the host decides.
/// </summary>
internal sealed class PortableGame( PortableApp app ) : IGameInstanceDll
{
	readonly ReplicatedConvars convars = new( "ReplicatedConvars" );

	/// <summary>
	/// Set when the session ended and the game starts from the beginning, on its own.
	/// </summary>
	public bool StartsAgain { get; set; }

	public TypeLibrary TypeLibrary => Game.TypeLibrary;
	public InputContext InputContext => GlobalContext.Current.InputContext;
	public ScenePushScope PushScope() => app.Scene is { } scene ? scene.PushScope() : default;

	public Task<bool> LoadGamePackageAsync( string ident, GameLoadingFlags flags, CancellationToken token, bool solo = false )
	{
		if ( ident == Application.GameIdent ) return Task.FromResult( true );
		Disconnect( $"They play {ident}, and this is {Application.GameIdent}." );
		return Task.FromResult( false );
	}

	public GameNetworkSystem CreateGameNetworking( NetworkSystem system )
	{
		var scenes = new SceneNetworkSystem( TypeLibrary, system );
		Platform.Chat.NetworkInitialize( scenes );
		Platform.VoiceChat.NetworkInitialize( scenes );
		if ( Networking.IsHost ) convars.OnAssembliesLoaded();
		return scenes;
	}

	public Task<GameNetworkSystem> CreateGameNetworkingAsync( NetworkSystem system ) => Task.FromResult( CreateGameNetworking( system ) );

	public void InstallNetworkTables( NetworkSystem system )
	{
		convars.Reset();
		system.InstallTable( convars.StringTable );
	}

	public Task<bool> LoadNetworkTables( NetworkSystem system ) => Task.FromResult( true );
	public void OnBecameHost() => convars.OnBecameHost();

	public bool TryGetReplicatedVarValue( string name, out string value )
	{
		value = null;
		return Networking.IsActive && !Networking.IsHost && convars.TryGetValue( name, out value );
	}

	public void Disconnect( string message = null )
	{
		if ( !string.IsNullOrEmpty( message ) )
		{
			if ( Networking.System is { } system ) system.FailureReason ??= message;
			Internal.GlobalSystemNamespace.Log.Warning( $"Disconnected: {message}" );
		}

		// It tries the next one
		if ( Networking.IsMatchmaking ) return;
		LoadingScreen.IsVisible = false;
		StartsAgain = true;
	}

	public void CloseGame() => StartsAgain = true;

	public void Bootstrap() { }
	public Task Initialize() => Task.CompletedTask;
	public void Tick() { }
	public void Exiting() { }
	public void OnRender( SwapChainHandle_t swapChain ) { }
	public void FinishLoadingAssemblies() { }
	public void OnProjectConfigChanged( Package package ) { }
	public void ClosePopups( object panelClickedOn ) { }
	public void SimulateUI() { }
	public bool EditorPlay() => false;
	public void ResetSceneListenerMetrics() { }
	public object GetSceneListenerMetrics() => null;
}
