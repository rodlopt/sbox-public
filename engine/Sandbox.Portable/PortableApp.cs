using System.Diagnostics;
using System.Globalization;
using Sandbox.Diagnostics;
using Sandbox.Engine;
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
	/// Folders with a game's content, in <see cref="Folder"/>.
	/// </summary>
	public string[] Content { get; init; } = [];

	/// <summary>
	/// The game's code. It has to have been through the engine's code generator.
	/// </summary>
	public System.Reflection.Assembly[] Code { get; init; } = [];

	/// <summary>
	/// Draw as the tiled GPU of a phone or a standalone headset likes it.
	/// </summary>
	public bool Mobile { get; init; }

	/// <summary>
	/// How many samples a pixel of an eye has.
	/// </summary>
	public int Samples { get; init; } = 2;

	/// <summary>
	/// <see cref="Borealis.Vulkan.DeviceOptions.SpecializeShader"/>
	/// </summary>
	public Func<byte[], Borealis.Vulkan.SpecializationConstant[], int, byte[]> SpecializeShader { get; init; }

	public Action<string> Log { get; init; } = Console.WriteLine;

	/// <summary>
	/// How long each line of numbers in the log is about, in seconds.
	/// </summary>
	public double ReportTime { get; init; } = 2;

	/// <summary>
	/// Frames the headset was given a picture for.
	/// </summary>
	public long Drawn { get; private set; }

	public Scene Scene { get; private set; }

	/// <summary>
	/// What it was doing last, for another thread to look at.
	/// </summary>
	public string Step { get; private set; } = "nothing yet";

	readonly List<CameraComponent> drawn = new();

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
			Sandbox.Rendering.EngineHooks.Install();
			VRSystem.Required = true;
			(MobileRendering.Enabled, MobileRendering.SpecializeShader) = (Mobile, SpecializeShader);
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
			context.UISystem ??= new();
			context.InputContext ??= new() { Name = "Game", TargetUISystem = context.UISystem };
		} );

		Do( "Reading the engine's types", () =>
		{
			Game.TypeLibrary = new Internal.TypeLibrary();
			Game.TypeLibrary.AddIntrinsicTypes();
			foreach ( var type in new[] { typeof( Vector3 ), typeof( Internal.TypeLibrary ), typeof( UI.Panel ), typeof( GameObject ) } ) Game.TypeLibrary.AddAssembly( type.Assembly, false );
			foreach ( var assembly in Code ) Game.TypeLibrary.AddAssembly( assembly, true );
		} );

		Do( "Starting the renderer", () => Graphics.Initialize( draw: true, scenes: true ) );
		Do( "Loading fonts", () => FontManager.Instance.LoadAll( EngineFileSystem.CoreContent ) );
		Do( "Loading the engine's materials", () =>
		{
			MaterialServices.ManagedOnly = static () => false;
			EngineMaterialServices.Preload();
			Sandbox.Rendering.SceneRenderer.WarmUp();
		} );
		Do( "Loading the game's resources", () => ResourceLoader.LoadAllGameResource( FileSystem.Mounted ) );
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
	public void Load( string name, Action<Scene> make ) => Do( $"Loading {name}", () =>
	{
		Scene?.Destroy();
		Game.ActiveScene = Scene = new Scene();
		using var scope = Scene.Push();
		make( Scene );
		(gameCamera, follows, origin) = (null, null, null);
	} );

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
		var loading = true;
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

			if ( loading && !Scene.IsLoading )
			{
				loading = false;
				Step = "Running";
				Log( $"The scene was ready after {end / 1000:0.0} s: {Scene.GetAllObjects( true ).Count()} objects{(Scene.LoadingFailure is { } failure ? $", with {failure}" : "")}" );
			}

			if ( VRSystem.Session is not { ShownTime: > 0 } session )
			{
				// The headset is off, or shows something else
				Thread.Sleep( 10 );
				last = 0;
				continue;
			}

			if ( last > 0 && session.DisplayPeriod > 0 ) missed += Math.Max( 0, (int)Math.Round( (session.ShownTime - last) / (double)session.DisplayPeriod ) - 1 );
			last = session.ShownTime;
			frames++;
			tick += ticked - start;
			draw += end - ticked - waited;
			slowest = Math.Max( slowest, end - start - waited );

			var seconds = end / 1000 - reported;
			if ( seconds < ReportTime ) continue;
			var backend = (BorealisVulkanRenderBackend)RenderBackend.Default;
			if ( reports++ < 15 || reports % 10 == 0 )
				Log( $"{(Drawn - pictures) / seconds:0} fps in the headset, {missed} missed. Scene {tick / frames:0.0} ms, drawing {draw / frames:0.0} ms, slowest {slowest:0.0}, GPU {backend.GpuBusyMs ?? 0:0.0} of {session.DisplayPeriod / 1e6:0.0} ms, {session.EyeWidth * MobileRendering.EyeScale:0}x{session.EyeHeight * MobileRendering.EyeScale:0} an eye{(backend.Device.DeferredPipelines.Pending is > 0 and var left ? $", {left} shaders still compiling" : "")}{(loading ? ", loading" : "")}" );
			(reported, frames, pictures, missed, tick, draw, slowest) = (end / 1000, 0, Drawn, 0, 0, 0, 0);
			TimePasses( reports );
		}
	}

	readonly Dictionary<string, float> passes = new();
	int timedFrames;

	/// <summary>
	/// Between two of the reports, when everything has been made, how long the GPU takes over each pass. Not always: asking it
	/// takes time too.
	/// </summary>
	void TimePasses( int reports )
	{
		const int at = 7;
		if ( reports == at + 1 && timedFrames > 0 )
			Log( $"GPU passes in ms: {string.Join( ", ", passes.OrderByDescending( x => x.Value ).Take( 24 ).Select( x => $"{x.Key} {x.Value / timedFrames:0.00}" ) )}" );
		GpuProfilerStats.Enabled = reports == at;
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
		RealTime.Update( RealTime.NowDouble );
		Time.Update( RealTime.Now, RealTime.Delta );
		UI.PanelRealTime.Update();
		VRSystem.FrameStart();

		FrameStartWaiters.Complete();
		using var scope = Scene.Push();
		RunTasks();
		TextRendering.Tick();
		TextureLoader.VideoTextureLoader.TickVideoPlayers();

		if ( follows is { IsValid: true } ) follows.LocalTransform = gameCamera.Value;

		// A frame that took long (the headset was off) isn't a long jump for the scene
		Scene.GameTick( Scene.IsLoading ? 0 : Math.Min( RealTime.Delta, 0.1f ) );
		PlaceCamera();
		RunTasks();
		GlobalContext.Current.UISystem.Simulate( false );
		Scene.PreCameraRender();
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
		using ( Scene.Push() )
		{
			Sandbox.Rendering.SceneRenderer.Current.DrawCaptures();
			Scene.ExtractRender( drawn );

			var start = Stopwatch.GetTimestamp();
			VRSystem.BeginRenderFrame();
			waited = Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
			try
			{
				Scene.DrawRender( drawn, default, null );
				if ( VRSystem.Session is { ShouldRender: true } ) Drawn++;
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
	void PlaceCamera()
	{
		if ( Scene.Camera is not { } camera ) return;
		if ( camera != follows )
		{
			follows = null;
			if ( Scene.GetAllComponents<CameraComponent>().Any( x => x.TargetEye != StereoTargetEye.None ) ) return;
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
