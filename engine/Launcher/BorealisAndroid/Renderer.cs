using Borealis.Vulkan;
using BorealisVulkanSample;
using System.Diagnostics;

namespace BorealisAndroid;

/// <summary>
/// Draws the sample's scenes to a surface on a thread of its own, from when the surface is made until it's gone.
/// </summary>
internal sealed class Renderer
{
	/// <summary>
	/// VK_ERROR_SURFACE_LOST_KHR
	/// </summary>
	const int SurfaceLost = -1000000000;

	readonly Android.Views.Surface surface;
	readonly int width, height;
	readonly string files, shared;
	readonly Action<string> status;
	readonly Thread thread;
	volatile bool stop;

	// The thread before this one can still be compiling when its surface has gone, and writes the same files
	static Thread running;
	readonly Thread previous;
	readonly ManualResetEventSlim released = new();
	volatile bool usesSurface;

	// How the self-test found this GPU draws, and what it says about it if that isn't with everything on
	SelfTest.Variant variant;
	string testResults;
	ShaderSpecializer specializer;

	// How the speed test found it draws fastest, and what it measured, which is all shown for a while and then in a line
	RenderChoices choices = new RenderChoices().ForMobile();
	string speeds = "", speed = "";

	/// <summary>
	/// Box3D's bodies drawn by Borealis, the sample's world drawn by Borealis, or SampleScene, which only needs the device layer.
	/// </summary>
	public enum Scene
	{
		Physics,
		Borealis,
		Basic
	}

	static volatile Scene current;
	static bool checkedPhysics;

	/// <summary>
	/// Keep compiled pipelines for the next run.
	/// </summary>
	public static bool KeepPipelines { get; set; } = true;

	public static void NextScene() => current = (Scene)(((int)current + 1) % 3);

	/// <summary>
	/// The log and the self-test's pictures are also saved to <paramref name="shared"/>, which a PC can read over USB.
	/// </summary>
	public Renderer( Android.Views.Surface surface, int width, int height, string files, string shared, Action<string> status )
	{
		(this.surface, this.width, this.height, this.files, this.shared, this.status) = (surface, width, height, files, shared, status);
		thread = new Thread( Run, 16 * 1024 * 1024 ) { Name = "Borealis" };
		(previous, running) = (running, thread);
		thread.Start();
	}

	/// <summary>
	/// Stop drawing. The surface isn't used once this returns. The thread can take longer to end, as the tests draw to no
	/// surface and a pipeline can take a driver seconds: Android ends apps that wait for that here.
	/// </summary>
	public void Stop()
	{
		stop = true;
		lock ( released )
		{
			if ( !usesSurface ) return;
		}

		released.Wait();
	}

	/// <summary>
	/// False when it's gone already.
	/// </summary>
	bool TakeSurface()
	{
		lock ( released )
		{
			return usesSurface = !stop;
		}
	}

	void Run()
	{
		previous?.Join();
		var console = new ConsoleLog( Log );
		Console.SetOut( console );
		Console.SetError( console );
		MemoryWatch.Start( x => Log( x, show: false ) );

		// Lights get sorted by a compute shader otherwise, which a Quest 2's driver ends the app over
		Borealis.Features.LightBinnerFeature.CullLightsOnCpu = true;

		try
		{
			if ( LastExit.Describe() is { } exits ) Log( $"How the app ended before:\n{exits}", show: false );
			RunSelfTest();
			if ( !stop && variant is not null ) RunSpeedTest();
			if ( !TakeSurface() ) return;

			using var window = new AndroidSurface( surface );
			using var device = CreateDevice( LogMessage, variant?.Quick ?? false, choices.LeaveOut );
			Log( Describe( device ) );
			using var swapChain = device.CreateSwapChain( new SwapChainInfo { Surface = window.Source, Width = width, Height = height, PresentMode = PresentMode.Fifo } );
			Log( $"Swap chain {swapChain.Width}x{swapChain.Height} {swapChain.Format}, {swapChain.ImageCount} images" );

			while ( !stop )
			{
				var scene = current;
				try
				{
					Draw( device, swapChain, scene );
				}
				catch ( GpuException e ) when ( stop || e.Result == SurfaceLost )
				{
					// The activity starts another when it has a surface again
					Log( "The surface is gone" );
					break;
				}
				catch ( Exception e ) when ( scene != Scene.Basic )
				{
					Log( $"The {scene} scene failed, drawing the next one instead:\n{e}" );
					NextScene();
				}
			}

			device.WaitIdle();
		}
		catch ( GpuException e )
		{
			var problems = string.Concat( (e.Adapters ?? []).Select( x => $"\n{x.Name}, Vulkan {x.ApiVersion}, driver {x.DriverVersion}: {x.Missing}" ) );
			Log( $"FAILED at {e.Stage ?? "?"}: {e.Message}{problems}\n{e}" );
		}
		catch ( Exception e )
		{
			Log( $"FAILED: {e}" );
		}
		finally
		{
			released.Set();
		}
	}

	void LogDisplay()
	{
		var display = ((Android.Hardware.Display.DisplayManager)Android.App.Application.Context.GetSystemService( Android.Content.Context.DisplayService ))?.GetDisplay( Android.Views.Display.DefaultDisplay );
		Log( $"The display runs at {display?.RefreshRate:0} Hz, of {string.Join( ", ", (display?.GetSupportedModes() ?? []).Select( x => $"{x.RefreshRate:0}" ).Distinct() )}", show: false );
	}

	void RunSelfTest()
	{
		using ( var device = CreateDevice( LogMessage, false ) )
		{
			Log( Describe( device ) );
			LogDisplay();
			Content.Unpack( files, device.Capabilities.TextureCompressionBC, Log );
		}

		var test = new SelfTest( ( message, quick ) => CreateDevice( message, quick ), files, shared, Version, x => Log( x, show: false ), () => stop, DriverLog.Read );
		variant = test.Run( status );
		Log( $"Self-test:\n{test.Summary}", show: false );
		if ( variant == SelfTest.Variants[0] && DriverLog.Read() is { } driver ) Log( $"What the driver logged:\n{driver}", show: false );
		if ( variant != SelfTest.Variants[0] ) testResults = $"{(variant is null ? "Nothing but the basic scene can draw" : $"Drawing with: {variant.Name}")}\n{test.Summary}\n";
		if ( variant is null ) current = Scene.Basic;
	}

	void RunSpeedTest()
	{
		var test = new SpeedTest( ( message, leaveOut ) => CreateDevice( message, variant.Quick, leaveOut, statistics: true ), variant.Apply, files, shared, Version, width, height, x => Log( x, show: false ), () => stop );
		try
		{
			test.Run( status );
			(speeds, speed) = (test.Summary, $"{test.Short}\n");
			Log( $"Speed test:\n{speeds}\n{DeviceClocks.Describe()}", show: false );
		}
		catch ( Exception e )
		{
			Log( $"The speed test failed: {e}" );
		}

		// What it had found by then, if it failed
		choices = test.Choices;
		Log( $"Drawing with {choices}", show: false );
	}

	/// <summary>
	/// What the tests' results are good for: this build, run this way.
	/// </summary>
	static string Version
	{
		get
		{
			var context = Android.App.Application.Context;
			return $"{context.PackageManager.GetPackageInfo( context.PackageName, 0 ).LastUpdateTime} {Environment.GetEnvironmentVariable( "BOREALIS_VULKAN11" )} {Environment.GetEnvironmentVariable( "BOREALIS_DYNAMIC_STATE" )} {Environment.GetEnvironmentVariable( "BOREALIS_SPECIALIZE" )}";
		}
	}

	void LogMessage( DeviceMessage m )
	{
		if ( m.Severity >= MessageSeverity.Warning ) Log( $"[{m.Severity}] {m.Id}: {m.Text}" );
	}

	Device CreateDevice( Action<DeviceMessage> message, bool quick, uint leaveOut = 0, bool statistics = false )
	{
		specializer ??= new ShaderSpecializer( Path.Combine( files, "shaders" ), x => Log( x, show: false ) );
		specializer.LeaveOut = leaveOut;
		return Device.Create( new DeviceOptions
		{
			ApplicationName = "Borealis Android test",
			InstanceExtensions = AndroidSurface.InstanceExtensions,

			// Samsung's driver takes gigabytes for a moment compiling and linking pipelines in parts, in so many mappings that it
			// runs out of them and aborts. Whole ones take a tenth of it, and draw faster.
			PipelineLibraries = Environment.GetEnvironmentVariable( "BOREALIS_PIPELINE_LIBRARY" ) == "1",
			PipelineCacheFolder = KeepPipelines ? Path.Combine( files, "pipelines" ) : null,
			SpecializeShader = Environment.GetEnvironmentVariable( "BOREALIS_SPECIALIZE" ) == "0" ? null : specializer.Specialize,
			UnoptimisedPipelines = quick,
			ShaderStatistics = statistics,
			Message = message,
		} );
	}

	static string Describe( Device device )
	{
		var caps = device.Capabilities;
		var lines = caps.GetType().GetProperties().Where( x => x.GetIndexParameters().Length == 0 ).Select( x => $"  {x.Name} = {x.GetValue( caps )}" );
		return $"{device.Adapter}, driver {device.Adapter.DriverVersion}{(device.Vulkan11 ? ", used as Vulkan 1.1" : "")}\n{string.Join( "\n", lines )}";
	}

	void Draw( Device device, SwapChain swapChain, Scene scene )
	{
		var basic = scene == Scene.Basic;
		if ( scene == Scene.Physics && !checkedPhysics )
		{
			checkedPhysics = true;
			PhysicsChecks.Run( Log );
		}

		var start = Stopwatch.GetTimestamp();
		var blockCompression = device.Capabilities.TextureCompressionBC;
		if ( !basic && !blockCompression ) Log( "This GPU has no BC textures, so they're decoded" );
		if ( !basic ) Content.Unpack( files, blockCompression, Log );

		using var simple = basic ? new SampleScene( device, swapChain.Format ) : null;
		using var world = scene == Scene.Borealis ? new BorealisScene( device ) : null;
		using var physics = scene == Scene.Physics ? new PhysicsScene( device ) : null;
		if ( variant is not null )
		{
			if ( world is not null ) choices.Apply( world.Backend, world.System, Borealis.RenderHost.Current.Shadows );
			if ( physics is not null ) choices.Apply( physics );
		}

		var name = scene switch
		{
			Scene.Physics => "Box3D physics",
			Scene.Borealis => $"Borealis, {world.ObjectCount} objects",
			_ => "Basic scene"
		};
		Log( $"{name}: ready in {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.0} s" );

		// When each frame in flight starts and ends on the GPU
		using var timestamps = device.CreateTimestamps( device.FramesInFlight * 2 );
		Span<ulong> ticks = stackalloc ulong[2];
		var (cpu, gpu, gpuFrames) = (0.0, 0.0, 0);
		var (simulation, slowest) = (0.0, 0.0);
		var errors = device.ValidationErrors;

		var timed = new bool[device.FramesInFlight];
		var clock = Stopwatch.StartNew();
		var (frames, reported, reports) = (0, 0.0, 0);

		while ( !stop && current == scene )
		{
			device.BeginFrame();
			var slot = device.FrameSlot * 2;
			if ( !swapChain.Acquire( out var image ) )
			{
				Thread.Sleep( 16 );
				continue;
			}

			var time = (float)clock.Elapsed.TotalSeconds;
			if ( basic )
			{
				var list = device.BeginCommandList( QueueType.Graphics, "Frame" );
				simple.Render( list, image, ImageLayout.Undefined, ImageLayout.Present, time );
				device.Submit( list, swapChain: swapChain );
			}
			else
			{
				var (w, h) = choices.SizeFor( swapChain.Width, swapChain.Height );

				// The last frame in this slot has finished, so its times are there
				if ( timed[device.FrameSlot] && timestamps.TryRead( slot, ticks ) )
				{
					gpu += (ticks[1] - ticks[0]) * device.Capabilities.TimestampPeriod / 1e6;
					gpuFrames++;
				}

				var before = device.BeginCommandList( QueueType.Graphics, "Start" );
				before.ResetTimestamps( timestamps, slot, 2 );
				before.WriteTimestamp( timestamps, slot );
				device.Submit( before );

				var renderStart = Stopwatch.GetTimestamp();
				var (texture, layout, color) = physics?.Render( w, h, time ) ?? world.Render( w, h, time );
				cpu += Stopwatch.GetElapsedTime( renderStart ).TotalMilliseconds;
				if ( physics is not null )
				{
					cpu -= physics.SimulationTime;
					simulation += physics.SimulationTime;
					slowest = Math.Max( slowest, physics.SimulationTime );
				}

				var copy = device.BeginCommandList( QueueType.Graphics, "Copy to surface" );
				copy.Barrier( TextureBarrier.Transition( texture, layout, ImageLayout.CopySource, PipelineStage.AllCommands, MemoryAccess.MemoryWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
				copy.Barrier( TextureBarrier.Transition( image, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.Transfer, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
				copy.Blit( texture, (0, 0, w, h), image, (0, 0, swapChain.Width, swapChain.Height), Filter.Linear );
				copy.Barrier( TextureBarrier.Transition( image, ImageLayout.CopyDestination, ImageLayout.Present, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.BottomOfPipe, MemoryAccess.None ) );
				copy.WriteTimestamp( timestamps, slot + 1 );
				timed[device.FrameSlot] = true;
				Borealis.Backend.BackendDevice.SetLayout( color, ImageLayout.CopySource );
				device.Submit( copy, swapChain: swapChain );
			}

			swapChain.Present();
			frames++;

			var now = clock.Elapsed.TotalSeconds;
			if ( now - reported < 1 ) continue;
			var line = $"{name}: {frames / (now - reported):0} fps on screen{(basic ? "" : $", {1000 / Math.Max( (cpu + simulation) / frames, gpu / Math.Max( gpuFrames, 1 ) ):0} without waiting for it")}, {device.Adapter.Name}, {device.ValidationErrors - errors} errors{(basic ? "" : $", CPU {cpu / frames:0.00} ms, GPU {gpu / Math.Max( gpuFrames, 1 ):0.00} ms")}";
			if ( physics is not null ) line += $"\n{physics.BodyCount} bodies, simulated in {simulation / frames:0.00} ms a frame, {slowest:0.00} slowest";
			if ( !basic && device.DeferredPipelines is { Pending: > 0 } pipelines ) line += $"\n{pipelines.Pending} pipelines still compiling, what they draw is missing: {device.DescribePipelineWork()}";
			status( $"{line}\n{testResults}{(now < 60 && speeds.Length > 0 ? speeds : speed)}Tap to switch scene" );
			if ( reports == 10 )
			{
				device.SavePipelineCache();
				LogDisplay();
			}

			if ( reports++ % 5 == 0 ) Log( line, show: false );
			(frames, reported, cpu, gpu, gpuFrames) = (0, now, 0, 0, 0);
			(simulation, slowest) = (0, 0);
		}

		device.WaitIdle();

		// What's left is on this thread only: the scene waits for what it's compiling
		if ( stop ) released.Set();
	}

	/// <summary>
	/// To the screen and <see cref="AppLog"/>.
	/// </summary>
	void Log( string text ) => Log( text, show: true );

	void Log( string text, bool show )
	{
		AppLog.Write( text );
		if ( show ) status( text );
	}
}
