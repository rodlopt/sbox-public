using System.Diagnostics;
using System.Globalization;
using Sandbox.Diagnostics;
using Sandbox.Engine;
using Sandbox.Network;
using Sandbox.VR;

namespace Sandbox.Portable;

/// <summary>
/// Runs a scene in a headset where there's no engine2, window or editor: <see cref="Start"/> the engine once,
/// <see cref="Load"/> a scene and <see cref="Run"/> it. All on one thread, which becomes the engine's main thread.
/// </summary>
public sealed class PortableApp
{
	/// <summary>
	/// What the game folder is on a PC: it has the core folder.
	/// </summary>
	public required string Folder { get; init; }

	/// <summary>
	/// The path or name of the library portable.c makes.
	/// </summary>
	public required string NativeLibrary { get; init; }

	/// <summary>
	/// The path or name of the library audio.c makes. Null for a game without sound.
	/// </summary>
	public string AudioLibrary { get; init; }

	/// <summary>
	/// Whether the player lets the app use the microphone. It's asked when the game wants to listen, and again each second until it
	/// says yes, so it can ask the player and say no meanwhile. Null when nobody has to be asked.
	/// </summary>
	public Func<bool> MayListen { get; init; }

	/// <summary>
	/// Folders with a game's content, in <see cref="Folder"/>.
	/// </summary>
	public string[] Content { get; init; } = [];

	/// <summary>
	/// The game's code. It has to have been through the engine's code generator.
	/// </summary>
	public System.Reflection.Assembly[] Code { get; init; } = [];

	/// <summary>
	/// The game's project file, for its name, the scene it starts with and the rest of what it says. Null when there's none, and
	/// <see cref="Ident"/> is its name.
	/// </summary>
	public string Project { get; init; }

	/// <summary>
	/// Draw as the tiled GPU of a phone or a standalone headset likes it.
	/// </summary>
	public bool Mobile { get; init; }

	/// <summary>
	/// How many samples a pixel of an eye has.
	/// </summary>
	public int Samples { get; init; } = 2;

	/// <summary>
	/// Whether it changes the display's rate and the size of the eyes to what the headset can keep up with
	/// (<see cref="HeadsetPace"/>). Not for measuring.
	/// </summary>
	public bool Paced { get; init; } = true;

	/// <summary>
	/// Whether to draw the edges of an eye, which the headset's lenses blur, with fewer pixels, if its driver can and it's faster.
	/// </summary>
	public bool CoarserEdges { get; init; } = true;

	/// <summary>
	/// <see cref="Borealis.Vulkan.DeviceOptions.SpecializeShader"/>
	/// </summary>
	public Func<byte[], Borealis.Vulkan.SpecializationConstant[], int, byte[]> SpecializeShader { get; init; }

	/// <summary>
	/// What the game is called where players look for each other's lobbies.
	/// </summary>
	public string Ident { get; init; } = "sbox.portable";

	/// <summary>
	/// Whether the game can be played with others, by lobbies that don't need Steam.
	/// </summary>
	public bool Multiplayer { get; init; } = true;

	/// <summary>
	/// The name other players see. Null for one that's made up.
	/// </summary>
	public string PlayerName { get; init; }

	/// <summary>
	/// Where the player's key is kept, which others know them by. <see cref="Folder"/> when it's null.
	/// </summary>
	public string PlayerFolder { get; init; }

	/// <summary>
	/// Whether to find players on the internet too, and not only on the same network. No server is needed: their addresses are in
	/// BitTorrent's distributed hash table while they play, where anyone who knows the game's <see cref="Ident"/> can find them.
	/// </summary>
	public bool Internet { get; init; } = true;

	/// <summary>
	/// The address of a lobby server (Launcher/LobbyServer), which also gets players through who can't reach each other. Not
	/// needed otherwise.
	/// </summary>
	public string LobbyServer { get; init; }

	public Action<string> Log { get; init; } = Console.WriteLine;

	/// <summary>
	/// How long each line of numbers in the log is about, in seconds.
	/// </summary>
	public double ReportTime { get; init; } = 2;

	/// <summary>
	/// Frames the headset was given a picture for.
	/// </summary>
	public long Drawn { get; private set; }

	/// <summary>
	/// The scene that runs. Null for a moment when a player joins others or their host changes it.
	/// </summary>
	public Scene Scene => Game.ActiveScene is { IsValid: true } scene ? scene : null;

	/// <summary>
	/// What it was doing last, for another thread to look at.
	/// </summary>
	public string Step { get; private set; } = "nothing yet";

	readonly List<CameraComponent> drawn = new();
	readonly Input.Context input = Input.Context.Create( "Portable" );
	readonly HeadsetScreen screen = new();
	bool points;
	PortablePackage package;
	PortableGame game;
	Action startAgain;

	/// <summary>
	/// What the headset's runtime wants of an Android app: its Java virtual machine and a global reference to its activity.
	/// Before <see cref="Start"/>.
	/// </summary>
	public static void SetAndroidActivity( nint virtualMachine, nint activity ) => (Facepunch.XR.XRInstance.AndroidVirtualMachine, Facepunch.XR.XRInstance.AndroidActivity) = (virtualMachine, activity);

	/// <summary>
	/// Start the engine for the headset. Throws when there's none or its GPU can't be used.
	/// </summary>
	public void Start()
	{
		Do( "Starting the engine", () =>
		{
			Environment.CurrentDirectory = Folder;
			Application.SetManagedOnly( true );
			PortableEngine.Install( NativeLibrary );
			PortableEngine.MayListen = MayListen;
			PortableEngine.InstallAudio( AudioLibrary );
			Sandbox.Rendering.EngineHooks.Install();
			VRSystem.Required = true;
			(MobileRendering.Enabled, MobileRendering.SpecializeShader, MobileRendering.CoarserEdges) = (Mobile, SpecializeShader, CoarserEdges);
			BorealisVulkanFrame.TextureRenderSamples = Samples;

			Application.Initialize( dedicated: false, headless: false, toolsMode: false, testMode: false, isRetail: false );
			DLLImportResolver.SetupResolvers();
			Tasks.SyncContext.Init();
			ThreadSafe.MarkMainThread();

			// As the engine has it everywhere
			var culture = CultureInfo.ReadOnly( CultureInfo.CreateSpecificCulture( "en-US" ) );
			CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
			CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
			Logging.Enabled = true;

			// Android has no console with colours. Not without an end: something can go wrong in every frame
			if ( OperatingSystem.IsAndroid() )
			{
				var lines = 0;
				Logging.PrintToConsole = false;
				Logging.OnEmitted += x =>
				{
					if ( x.Level >= LogLevel.Info && Interlocked.Increment( ref lines ) <= 400 ) Log( $"{x.Logger}: {x.Message}" );
				};
			}
		} );

		Do( "Opening the content", () =>
		{
			// The engine mounts these whether a game was packed with them or not
			foreach ( var folder in EngineFileSystem.BaseContentPaths ) Directory.CreateDirectory( Path.Join( Folder, folder ) );
			EngineFileSystem.Initialize( Folder );
			EngineFileSystem.InitializeConfigFolder();
			EngineFileSystem.InitializeDataFolder();
			var context = GlobalContext.Current;
			context.FileMount = new AggregateFileSystem();
			foreach ( var folder in Content.Prepend( "/core/" ) ) FileSystem.Mounted.CreateAndMount( EngineFileSystem.Root, folder );
			EngineFileSystem.ProjectSettings = new AggregateFileSystem();
			Game.Language = new LanguageContainer();
			foreach ( var folder in Content )
			{
				if ( EngineFileSystem.Root.DirectoryExists( $"{folder}projectsettings" ) ) EngineFileSystem.ProjectSettings.CreateAndMount( EngineFileSystem.Root, $"{folder}projectsettings" );
				if ( EngineFileSystem.Root.DirectoryExists( $"{folder}localization" ) ) Game.Language.FileSystem.CreateAndMount( EngineFileSystem.Root, $"{folder}localization" );
			}

			Game.Language.Refresh();
			if ( Project is not null ) package = new PortablePackage( ProjectDocument.ReadConfig( Project ) );
			context.UISystem ??= new();
			context.InputContext ??= new() { Name = "Game", TargetUISystem = context.UISystem };
		} );

		Do( "Reading the engine's types", () =>
		{
			Game.TypeLibrary = new Internal.TypeLibrary { ShouldExposePrivateMember = x => x.HasAttribute( typeof( RpcAttribute ) ) };
			Game.TypeLibrary.AddIntrinsicTypes();
			foreach ( var type in new[] { typeof( Vector3 ), typeof( Internal.TypeLibrary ), typeof( UI.Panel ), typeof( GameObject ), typeof( Facepunch.ActionGraphs.ActionGraph ) } ) Game.TypeLibrary.AddAssembly( type.Assembly, false );
			foreach ( var assembly in Code ) Game.TypeLibrary.AddAssembly( assembly, true );
			foreach ( var assembly in Code.Prepend( typeof( GameObject ).Assembly ) ) ConVarSystem.AddAssembly( assembly, "game" );

			// Action graphs, as a scene can have them in any of its properties
			Game.NodeLibrary = new( new ActionGraphs.TypeLoader( () => Game.TypeLibrary ), new ActionGraphs.GraphLoader() );
			Game.NodeLibrary.VoidTaskFaulted += ( _, e ) => Internal.GlobalSystemNamespace.Log.Error( e );
			GlobalContext.Current.ResetNodeLibrary();
			foreach ( var type in new[] { typeof( Vector3 ), typeof( ActionGraphs.LogNodes ), typeof( GameObject ) } ) GlobalContext.Current.AddNodeAssemblyLater( type.Assembly );
			foreach ( var assembly in Code ) GlobalContext.Current.AddNodeAssemblyLater( assembly );
			Json.Initialize();
		} );

		Do( "Getting ready for other players", () =>
		{
			(Application.GameIdent, Application.GamePackage) = (package?.FullIdent ?? Ident, package);
			IGameInstanceDll.Current = game = new( this );
			if ( !Multiplayer ) return;
			try
			{
				PeerNetwork.Enable( PlayerFolder ?? Folder, PlayerName, Internet, LobbyServer );
				Networking.StartThread();
			}
			catch ( Exception e )
			{
				// It can still be played alone
				Log( $"There's no playing with others: {e}" );
			}
		} );

		Do( "Starting the renderer", () => Graphics.Initialize( draw: true, scenes: true ) );
		var gpu = ((BorealisVulkanRenderBackend)RenderBackend.Default).Device;
		Log( $"Drawing with {gpu.Adapter.Name}, driver {gpu.Adapter.DriverVersion}, Vulkan {gpu.Adapter.ApiVersion}{(gpu.Vulkan11 ? " used as 1.1" : "")}. The edges of an eye are drawn {(gpu.DrawsCoarserEdges ? "coarser" : CoarserEdges ? "as the rest, its driver can't do less" : "as the rest")}" );
		Do( "Loading fonts", () =>
		{
			FontManager.Instance.LoadAll( EngineFileSystem.CoreContent );
			FontManager.Instance.LoadAll( FileSystem.Mounted );
		} );
		ProjectSettings.ClearCache();
		Input.ReadConfig( ProjectSettings.Input );
		Do( "Starting sound", () =>
		{
			Audio.Mixer.LoadFromSettings( ProjectSettings.Mixer, Game.TypeLibrary );
			Audio.AudioOutput.Initialize();
		} );
		if ( !Audio.AudioOutput.IsOpen ) Log( PortableEngine.HasAudio ? "There's no sound: the device can't be opened" : $"There's no sound: {AudioLibrary ?? "its library"} isn't here" );
		Do( "Loading the engine's materials", () =>
		{
			MaterialServices.ManagedOnly = static () => false;
			EngineMaterialServices.Preload();
			Sandbox.Rendering.SceneRenderer.WarmUp();
		} );
		Do( "Loading the game's resources", () => ResourceLoader.LoadAllGameResource( FileSystem.Mounted ) );
	}

	/// <summary>
	/// Load the scene the game starts with.
	/// </summary>
	public void Load()
	{
		var scene = package?.GetMeta<string>( "StartupScene" );
		if ( string.IsNullOrWhiteSpace( scene ) ) throw new InvalidOperationException( $"{Project ?? "The game"} doesn't say which scene the game starts with (Startup Scene in its project settings)" );
		Load( scene );
	}

	/// <summary>
	/// Load the scene file <paramref name="path"/>.
	/// </summary>
	public void Load( string path ) => Load( path, scene =>
	{
		var options = new SceneLoadOptions();
		if ( !options.SetScene( path ) || !scene.Load( options ) ) throw new FileNotFoundException( $"{path} isn't a scene that can be loaded" );
	} );

	/// <summary>
	/// Make a scene with code.
	/// </summary>
	public void Load( string name, Action<Scene> make )
	{
		startAgain = () => Load( name, make );
		Do( $"Loading {name}", () =>
		{
			Game.ActiveScene?.Destroy();
			var scene = Game.ActiveScene = new Scene();
			using var scope = scene.Push();
			make( scene );
			(gameCamera, follows, origin) = (null, null, null);
		} );
	}

	/// <summary>
	/// Leave the other players. If this one is the host, another one gets the game first.
	/// </summary>
	public void Leave() => Do( "Leaving", () =>
	{
		Networking.Disconnect();
		Networking.StopThread();
		PeerNetwork.Shutdown();
		StopSound();
	} );

	static void StopSound()
	{
		Audio.AudioOutput.Stop();
		SoundHandle.Shutdown();
		Audio.MixingThread.DrainDisposals();
		SoundFile.Shutdown();
		Audio.AudioOutput.Shutdown();
	}

	/// <summary>
	/// The mixer runs in a thread of its own, with what the scene's sounds are like by now.
	/// </summary>
	void UpdateSound()
	{
		using var timing = PerformanceStats.Timings.Audio.Scope();
		Audio.AudioEngine.SetLoading( Scene is null or { IsLoading: true } );
		Audio.MixingThread.UpdateGlobals();
		Audio.AudioEngine.Tick();
	}

	float loudestVoice = VoiceManager.MinLevel;

	/// <summary>
	/// Listen to the player when the game's voice chat wants to, and send it to the others.
	/// </summary>
	void UpdateVoice()
	{
		// A headset has no key to hold to talk, unless the game has it on a gamepad and is played with one. It's open otherwise, and
		// only what's louder than a room is sent
		var button = follows is { IsValid: true } && Input.InputActions?.Any( x => x.GamepadCode != GamepadCode.None && string.Equals( x.Name, "voice", StringComparison.OrdinalIgnoreCase ) ) == true;
		var mode = button ? VoiceMode.PushToTalk : VoiceMode.OpenMicrophone;
		if ( Preferences.VoiceMode != mode ) Preferences.VoiceMode = mode;

		PortableEngine.RetryMicrophone();
		Platform.VoiceChat.Tick();
		loudestVoice = Math.Max( loudestVoice, VoiceManager.InputLevel );
	}

	bool listened;

	void ReportVoice( bool always )
	{
		var microphone = PortableEngine.MicrophoneReport();
		var listens = VoiceManager.IsListening;
		if ( listens != listened || listens && always )
			Log( listens ? $"Microphone: {(microphone.Open ? "open" : microphone.Error != 0 ? $"can't be opened ({microphone.Error})" : "not open yet")}, heard {microphone.Heard:0.0} s, loudest {loudestVoice:0} dB, sent from {Preferences.VoiceThreshold:0}{(VoiceManager.IsRecording ? ", sending" : "")}" : "Microphone: closed" );
		(listened, loudestVoice) = (listens, VoiceManager.MinLevel);
	}

	void Do( string step, Action work )
	{
		Step = step;
		var start = Stopwatch.GetTimestamp();
		work();
		Log( $"{step} took {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.00} s" );
	}

	/// <summary>
	/// Run the scene until <paramref name="stop"/>, or until the headset is done with the app.
	/// </summary>
	public void Run( Func<bool> stop )
	{
		var clock = Stopwatch.StartNew();
		var (reported, frames, pictures, missed, reports) = (0.0, 0, 0L, 0, 0);
		var (tick, draw, slowest, last) = (0.0, 0.0, 0.0, 0L);
		var (loading, running) = (true, 0);
		var (gpu, gpuFrames, gpuFrame, settled) = (0.0, 0, 0UL, 0);
		HeadsetPace pace = null;
		var (urgent, urgentFrames, urgentGpu, urgentMissed, seen) = (0.0, 0, 0.0, 0, 0UL);
		var (edgeTurns, coarser, even) = (0, 0.0, 0.0);
		var asked = 0;
		Step = "Loading what the scene draws";

		while ( !stop() )
		{
			var start = clock.Elapsed.TotalMilliseconds;
			Update();
			var ticked = clock.Elapsed.TotalMilliseconds;
			if ( !VRSystem.IsActive )
			{
				Log( "The headset is done with the app" );
				return;
			}

			var waited = Draw();
			if ( GpuProfilerStats.Enabled ) AddPasses();
			var end = clock.Elapsed.TotalMilliseconds;

			if ( loading && Scene is { IsLoading: false } )
			{
				loading = false;
				urgent = end + 1000;
				Step = "Running";
				Log( $"The scene was ready after {end / 1000:0.0} s: {Scene.GetAllObjects( true ).Count()} objects{(Scene.LoadingFailure is { } failure ? $", with {failure}" : "")}" );
			}

			if ( VRSystem.Session is not { ShownTime: > 0 } session )
			{
				// The headset is off, or shows something else
				PortableEngine.PauseAudio( true );
				Thread.Sleep( 10 );
				last = 0;
				continue;
			}

			PortableEngine.PauseAudio( false );
			if ( pace is null && Paced )
			{
				pace = new HeadsetPace( session.RefreshRates, MobileRendering.RefreshRate, ReadPace() );
				MobileRendering.EyeScale = pace.Scale;
				if ( pace.Rate > 0 ) session.RequestRefreshRate( pace.Rate );
				Log( $"Starts at {pace.Scale:0%} of the headset's size{(pace.Rate > 0 ? $" and {pace.Rate:0} Hz" : "")}" );
			}

			var late = last > 0 && session.DisplayPeriod > 0 ? Math.Max( 0, (int)Math.Round( (session.ShownTime - last) / (double)(session.DisplayPeriod * PeriodsPerFrame( session, asked )) ) - 1 ) : 0;
			missed += late;
			last = session.ShownTime;
			frames++;
			tick += ticked - start;
			draw += end - ticked - waited;
			slowest = Math.Max( slowest, end - start - waited );

			var backend = (BorealisVulkanRenderBackend)RenderBackend.Default;
			if ( backend.GpuBusyMs is { } busy && backend.GpuBusyFrame != gpuFrame )
			{
				(gpuFrame, gpu) = (backend.GpuBusyFrame, gpu + busy);
				gpuFrames++;
			}

			// Half a second is enough to see it can't keep up at all
			if ( pace is not null && !loading && end > urgent && backend.GpuBusyMs is { } now )
			{
				urgentMissed += late;
				if ( backend.GpuBusyFrame != seen ) (seen, urgentGpu, urgentFrames) = (backend.GpuBusyFrame, urgentGpu + now, urgentFrames + 1);
				if ( end > urgent + 500 )
				{
					var held = session.DisplayPeriod * PeriodsPerFrame( session, asked ) / 1e6;
					var before = pace.Rate;
					var soon = urgentFrames > 3 && backend.Device.DeferredPipelines.Pending == 0 ? pace.Urgent( new HeadsetPace.Measured( urgentFrames, urgentMissed, urgentGpu / urgentFrames, 0 ), held ) : null;
					(urgent, urgentFrames, urgentGpu, urgentMissed) = (end, 0, 0, 0);
					if ( soon is not null )
					{
						Log( $"Right away: {soon}" );
						MobileRendering.EyeScale = pace.Scale;
						WritePace( pace.Kept );
						if ( pace.Rate != before ) (asked, _) = (0, session.RequestRefreshRate( pace.Rate ));

						// What the edges take can't be compared across sizes
						if ( edgeTurns < EdgeTurns.Length ) (edgeTurns, coarser, even) = (0, 0, 0);

						// Frames of the old size are still on their way
						urgent += 250;
						settled = 0;
					}
				}
			}

			var seconds = end / 1000 - reported;
			if ( seconds < ReportTime ) continue;
			var measured = new HeadsetPace.Measured( frames, missed, gpu / Math.Max( gpuFrames, 1 ), (tick + draw) / frames );
			var period = session.DisplayPeriod * PeriodsPerFrame( session, asked ) / 1e6;
			var compiling = backend.Device.DeferredPipelines.Pending;
			if ( reports++ < 40 || reports % 10 == 0 )
				Log( $"{(Drawn - pictures) / seconds:0} fps in the headset, {missed} missed. Scene {tick / frames:0.0} ms, drawing {draw / frames:0.0} ms, slowest {slowest:0.0}, GPU {measured.Gpu:0.0} of {period:0.0} ms, {VRSystem.EyeSize.x:0}x{VRSystem.EyeSize.y:0} an eye{(compiling > 0 ? $", {compiling} shaders still compiling" : "")}{(loading ? ", loading" : "")}" );
			(reported, frames, pictures, missed, tick, draw, slowest) = (end / 1000, 0, Drawn, 0, 0, 0, 0);
			var sound = PortableEngine.AudioReport();

			// Heard as a crackle. Each block more is 12 ms later to the ear
			if ( sound.Gaps > 0 && !loading && Audio.AudioOutput.Lead < 10 ) Audio.AudioOutput.Lead++;
			if ( sound.Rate > 0 && (sound.Gaps > 0 || reports <= 3 || reports % 10 == 0) )
			{
				var playing = new List<SoundHandle>();
				SoundHandle.GetActive( playing );
				Log( $"Sound: {playing.Count} playing, loudest {sound.Peak:0.00}, {sound.Gaps} gaps, {Audio.AudioOutput.Lead} blocks ahead, {sound.Rate} Hz in bursts of {sound.Burst}" );
			}
			ReportVoice( reports < 40 || reports % 10 == 0 );
			(gpu, gpuFrames) = (0, 0);
			if ( loading ) continue;
			TimePasses( ++running );

			// Compiling takes time too, and so did what changed last
			settled = compiling == 0 ? settled + 1 : 0;
			if ( !Paced || settled < 2 || measured.Gpu <= 0 ) continue;

			// With and without, before anything else changes. Not once each, as what's seen changes meanwhile
			if ( edgeTurns < EdgeTurns.Length && backend.Device is { DrawsCoarserEdges: true } device )
			{
				if ( EdgeTurns[edgeTurns] ) coarser += measured.Gpu;
				else even += measured.Gpu;
				device.CoarserEdges = ++edgeTurns == EdgeTurns.Length ? coarser < even : EdgeTurns[edgeTurns];
				if ( edgeTurns == EdgeTurns.Length ) Log( $"The GPU takes {coarser * 2 / edgeTurns:0.0} ms with coarser edges and {even * 2 / edgeTurns:0.0} ms without: they're {(device.CoarserEdges ? "on" : "off")}" );
				continue;
			}

			var rate = pace.Rate;

			// The first time can be too soon, and the headset can have reasons of its own
			if ( rate > 0 && session.DisplayPeriod > 0 && Math.Abs( session.DisplayPeriod / 1e9 * rate - 1 ) > 0.04 )
			{
				var taken = session.RequestRefreshRate( rate );
				Log( $"The display runs at {1e9 / session.DisplayPeriod:0} Hz and says {session.RefreshRate:0}, {rate:0} {(taken ? "asked for again" : "refused")}" );
				if ( ++asked >= RateTries )
				{
					pace.KeepRate();
					Log( $"The display stays at {1e9 / session.DisplayPeriod:0} Hz, a picture for every {PeriodsPerFrame( session, asked )} of its frames" );
				}

				settled = 0;
				continue;
			}

			if ( pace.Next( measured, period ) is not { } why ) continue;
			Log( why );
			MobileRendering.EyeScale = pace.Scale;
			WritePace( pace.Kept );
			if ( pace.Rate != rate ) (asked, _) = (0, session.RequestRefreshRate( pace.Rate ));
			settled = 0;
		}
	}

	const int RateTries = 4;

	string PaceFile => Path.Combine( PlayerFolder ?? Folder, "pace.txt" );

	string ReadPace()
	{
		try
		{
			return File.Exists( PaceFile ) ? File.ReadAllText( PaceFile ) : null;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return null;
		}
	}

	void WritePace( string pace )
	{
		try
		{
			File.WriteAllText( PaceFile, pace );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			Log( $"The next run starts at the size this one did: {e.Message}" );
		}
	}

	/// <summary>
	/// Whether the edges are coarser in each of the reports that compare the two.
	/// </summary>
	static readonly bool[] EdgeTurns = [true, false, false, true, true, false, false, true];

	/// <summary>
	/// How many of the display's frames a picture is for: more than one when it's much faster than the app wants and can't be
	/// slowed down. Every second frame looks better than most of them.
	/// </summary>
	static int PeriodsPerFrame( Facepunch.XR.XRSession session, int asked )
		=> asked < RateTries ? 1 : Math.Max( 1, (int)Math.Round( 1e9 / MobileRendering.RefreshRate / session.DisplayPeriod ) );

	readonly Dictionary<string, float> passes = new();
	int timedFrames;

	/// <summary>
	/// How long the GPU takes over each pass and what it draws, between every third report and the next. Not always: asking it
	/// takes time too.
	/// </summary>
	void TimePasses( int reports )
	{
		if ( timedFrames > 0 )
		{
			Log( $"GPU passes in ms: {string.Join( ", ", passes.OrderByDescending( x => x.Value ).Take( 12 ).Where( x => x.Value / timedFrames >= 0.02f ).Select( x => $"{x.Key} {x.Value / timedFrames:0.00}" ) )}" );
			Log( $"The CPU in ms: {string.Join( ", ", PerformanceStats.Timings.All.Values.Select( x => (x.Name, Time: x.AverageMs( 100 )) ).Where( x => x.Time >= 0.05f ).OrderByDescending( x => x.Time ).Take( 16 ).Select( x => $"{x.Name} {x.Time:0.0}" ) )}" );
			passes.Clear();
			timedFrames = 0;
		}

		GpuProfilerStats.Enabled = reports < 40 && reports % 3 == 2;
	}

	void AddPasses()
	{
		var last = GpuProfilerStats.FrameId;
		GpuProfilerStats.Update();
		if ( GpuProfilerStats.FrameId == last ) return;
		timedFrames++;
		foreach ( ref readonly var row in GpuProfilerStats.Rows )
		{
			if ( row.Measured ) passes[row.Name] = passes.GetValueOrDefault( row.Name ) + row.Duration;
		}
	}

	/// <summary>
	/// A frame of the engine and the scene, up to drawing it.
	/// </summary>
	public void Update()
	{
		Application.FrameCount++;
		PerformanceStats.Timings.FlipAll();
		RealTime.Update( RealTime.NowDouble );
		Time.Update( RealTime.Now, RealTime.Delta );
		UI.PanelRealTime.Update();
		VRSystem.FrameStart();

		FrameStartWaiters.Complete();
		if ( game.StartsAgain )
		{
			game.StartsAgain = false;
			Networking.Disconnect();
			startAgain?.Invoke();
		}

		var scene = Scene;
		using ( scene?.Push() )
		{
			RunTasks();
			TextRendering.Tick();
			TextureLoader.VideoTextureLoader.TickVideoPlayers();

			if ( follows is { IsValid: true } ) follows.LocalTransform = gameCamera.Value;
			if ( scene is not null )
			{
				// A frame that took long (the headset was off) isn't a long jump for the scene
				scene.UpdateTime( scene.IsLoading ? 0 : Math.Min( RealTime.Delta, 0.1f ) );
				scene.SyncServerTime();
				Time.Update( scene.TimeNow, scene.TimeDelta );
			}

			// A game made for VR reads the controllers itself
			HeadsetGamepad.Update( follows is { IsValid: true }, points );
			input.Flip();
			input.Push();
			Input.Process();

			// The host can change the scene with a message
			Networking.PreFrameTick();
			if ( scene is { IsValid: true } ) scene.GameTick( 0 );
			Networking.PostFrameTick();
			Connection.ClearUpdateContextInput();
			if ( scene is { IsValid: true } )
			{
				PlaceCamera( scene );
				points = screen.Update( scene, follows, follows is { IsValid: true } ? follows.WorldTransform : null );

				// The ears are where the head is, not where the game left its camera
				if ( follows is { IsValid: true } && scene.Listener is { } ears ) ears.Transform = new( follows.WorldPosition, follows.WorldRotation );
			}

			RunTasks();
			UpdateVoice();
			GlobalContext.Current.UISystem.Simulate( points );
		}

		UpdateSound();

		// Another one by now, maybe
		if ( Scene is not { } drawing ) return;
		using var drawingScope = drawing.Push();
		drawing.PreCameraRender();
	}

	static void RunTasks()
	{
		MainThread.RunQueues();
		Tasks.SyncContext.MainThread?.ProcessQueue();
	}

	/// <summary>
	/// Draw the scene into the headset. Returns the milliseconds spent waiting for it.
	/// </summary>
	double Draw()
	{
		double waited;
		var scene = Scene;
		using ( scene?.Push() )
		{
			if ( scene is not null )
			{
				Sandbox.Rendering.SceneRenderer.Current.DrawCaptures();
				scene.ExtractRender( drawn );
			}

			var start = Stopwatch.GetTimestamp();
			VRSystem.BeginRenderFrame();
			waited = Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
			try
			{
				if ( scene is not null )
				{
					scene.DrawRender( drawn, default, null );
					if ( VRSystem.Session is { ShouldRender: true } ) Drawn++;
				}
			}
			finally
			{
				// The headset's frame has to end whatever happens to the picture
				VRSystem.EndRenderFrame();
			}
		}

		RenderTarget.EndOfFrame();
		EngineLoop.DrainFrameEndDisposables();
		return waited;
	}

	// The camera of a scene that wasn't made for VR, where the game last put it and where the head was then
	CameraComponent follows;
	Transform? gameCamera;
	Transform? origin;

	/// <summary>
	/// A scene without a camera for VR is seen from its own camera, which the head moves and turns. The game doesn't notice:
	/// before its next frame the camera is where it left it.
	/// </summary>
	void PlaceCamera( Scene scene )
	{
		if ( scene.Camera is not { } camera ) return;
		if ( camera != follows )
		{
			follows = null;
			if ( scene.GetAllComponents<CameraComponent>().Any( x => x.TargetEye != StereoTargetEye.None ) ) return;
			follows = camera;
			follows.TargetEye = StereoTargetEye.Both;
		}

		gameCamera = camera.LocalTransform;
		if ( VRInput.Current is not { } input || !VRSystem.EyesTracked ) return;

		var head = VRSystem.GetHeadTransform();
		origin ??= new Transform( head.Position, Rotation.FromYaw( head.Rotation.Yaw() ) );

		// Only turned around the vertical, as a tilted world makes people ill
		var place = camera.WorldTransform;
		var turn = Rotation.FromYaw( place.Rotation.Yaw() ) * origin.Value.Rotation.Inverse;
		input.Anchor = new Transform( place.Position - turn * origin.Value.Position, turn );
		camera.WorldTransform = input.Head.WithScale( place.Scale );
	}
}
