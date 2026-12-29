using Borealis.Backend;
using Borealis.Vulkan;
using BorealisVulkanSample;
using System.Diagnostics;
using System.Text;

namespace BorealisAndroid;

/// <summary>
/// Finds the fastest way for this GPU to draw the physics scene. It starts from how the renderer is and tries one change after
/// another, drawing offscreen as fast as it can, and keeps those that are faster and still draw it. Changes that look the same
/// come first; ones that look worse are only kept until it's fast enough.
/// </summary>
internal sealed class SpeedTest
{
	/// <summary>
	/// Noise is less than this.
	/// </summary>
	const double Gain = 0.97;

	enum Keep
	{
		/// <summary>Kept whenever it's faster.</summary>
		SameLook,

		/// <summary>Kept if it's faster and what there is isn't fast enough.</summary>
		WorseLook,

		/// <summary>Never kept. How long it takes says where the time goes.</summary>
		OnlyMeasure
	}

	sealed record Step( string Name, Keep Keep, Func<RenderChoices, RenderChoices> Change );

	static readonly Step[] steps =
	[
		new( "Depth prepass", Keep.SameLook, x => x with { Prepass = true, DiscardDepth = false } ),
		new( "Textures sampled twice at a slant, not four times", Keep.WorseLook, x => x with { Anisotropy = 2 } ),
		new( "One shadow cascade", Keep.WorseLook, x => x with { Cascades = 1 } ),
		new( "1024 pixels wide", Keep.WorseLook, x => x with { MaxWidth = 1024 } ),
		new( "One shader for every material", Keep.OnlyMeasure, x => x with { ShaderPerMaterial = false } ),
		new( "Depth written to memory", Keep.OnlyMeasure, x => x with { DiscardDepth = false } ),
		new( "Textures sampled 16 times at a slant", Keep.OnlyMeasure, x => x with { Anisotropy = 16 } ),
		new( "A quarter of the pixels", Keep.OnlyMeasure, x => x with { MaxWidth = x.MaxWidth / 2 } ),
		new( "No shadows", Keep.OnlyMeasure, x => x with { Shadows = false } ),
		new( "Six local lights", Keep.OnlyMeasure, x => x with { Lights = 6 } ),
		new( "No lighting in shaders", Keep.OnlyMeasure, x => x with { LeaveOut = 31 } ),
	];

	/// <summary>
	/// <paramref name="Frame"/> is from one frame to the next. <paramref name="Gpu"/> is from the start of a frame's work on the
	/// GPU to its end.
	/// </summary>
	readonly record struct Speed( double Frame, double Gpu, double Cpu, double Simulation, double Drawn )
	{
		public override string ToString() => $"{Frame:0.00} ms ({1000 / Frame:0} fps), GPU {Gpu:0.00}, CPU {Cpu:0.00}, physics {Simulation:0.00}";
	}

	readonly Func<Action<DeviceMessage>, uint, Device> createDevice;
	readonly Action<BackendDevice, Borealis.RenderSystem> prepare;
	readonly string stateFile, pictures, version;
	readonly int width, height;
	readonly Action<string> log;
	readonly Func<bool> stopped;

	// A step's name, whether it was kept, and what it measured. A step the app ended in has nothing measured
	readonly Dictionary<string, (bool Kept, string Detail)> results = new();
	string start, passes;

	/// <summary>
	/// Milliseconds a frame to get to: 400 frames a second. The screen shows a fraction of them. The rest is for a game to use.
	/// </summary>
	public double Goal { get; init; } = 2.5;

	/// <summary>
	/// How many times a change and what it's compared to take turns. A GPU changes its clocks and gets warm, and the headset's
	/// own drawing takes some of it, so the middle one counts.
	/// </summary>
	const int Turns = 5;

	/// <summary>
	/// How long each part of a measurement draws for.
	/// </summary>
	public TimeSpan Part { get; init; } = TimeSpan.FromSeconds( 0.4 );

	/// <summary>
	/// How long a change gets to compile its pipelines.
	/// </summary>
	public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds( 90 );

	/// <summary>
	/// What it chose, once <see cref="Run"/> has.
	/// </summary>
	public RenderChoices Choices { get; private set; } = new RenderChoices().ForMobile();

	/// <summary>
	/// <paramref name="createDevice"/> takes <see cref="RenderChoices.LeaveOut"/> and collects shader statistics, and <paramref name="prepare"/> sets a renderer
	/// up as the self-test found it draws. <paramref name="width"/> and <paramref name="height"/> are the screen's. Results are
	/// kept in <paramref name="files"/> until <paramref name="version"/> changes, and pictures of the first and the last are saved
	/// to <paramref name="pictures"/>.
	/// </summary>
	public SpeedTest( Func<Action<DeviceMessage>, uint, Device> createDevice, Action<BackendDevice, Borealis.RenderSystem> prepare, string files, string pictures, string version, int width, int height, Action<string> log, Func<bool> stopped )
	{
		(this.createDevice, this.prepare, this.version, this.log, this.stopped) = (createDevice, prepare, version, log, stopped);
		(this.width, this.height, this.pictures) = (width, height, pictures);
		stateFile = Path.Combine( files, "speedtest.txt" );
		Load();
	}

	/// <summary>
	/// The first measurement and the last that was kept, in a line.
	/// </summary>
	public string Short
	{
		get
		{
			var kept = steps.Where( x => results.TryGetValue( x.Name, out var r ) && r.Kept ).ToArray();
			return $"Speed test: {start?.Split( ',' )[0]} at first{(kept.Length == 0 ? ", nothing was faster" : $", {results[kept[^1].Name].Detail.Split( ',' )[0]} with: {string.Join( ", ", kept.Select( x => x.Name ) )}")}";
		}
	}

	/// <summary>
	/// A line for each change tried.
	/// </summary>
	public string Summary
	{
		get
		{
			var text = new StringBuilder( $"At first: {start}\n" );
			foreach ( var step in steps )
				if ( results.TryGetValue( step.Name, out var r ) ) text.AppendLine( $"{(r.Kept ? "KEPT" : "    ")} {step.Name}: {r.Detail}" );
			return text.Append( passes ).ToString();
		}
	}

	/// <summary>
	/// Try them all, or those there wasn't time for in the last run.
	/// </summary>
	public void Run( Action<string> progress )
	{
		var done = steps.All( x => results.ContainsKey( x.Name ) ) && start is not null;
		if ( done )
		{
			// What the renderer starts from isn't kept in the file
			using var device = createDevice( _ => { }, 0 );
			using var scene = new PhysicsScene( device );
			prepare( scene.Backend, scene.Renderer );
			Choices = Kept( RenderChoices.Of( scene.Backend, scene.Renderer, scene.Shadows ).ForMobile() );
			return;
		}

		Bench bench = null;
		try
		{
			bench = new Bench( this, new RenderChoices() );
			Choices = Kept( RenderChoices.Of( bench.Scene.Backend, bench.Scene.Renderer, bench.Scene.Shadows ).ForMobile() );
			Use( ref bench, Choices );

			progress( "Measuring speed" );
			if ( !bench.Settle( Choices, progress, "Measuring speed" ) )
			{
				if ( !stopped() ) log( "Speed test: the scene's pipelines didn't compile in time, so nothing was tried" );
				return;
			}

			var best = Middle( [.. Enumerable.Range( 0, Turns ).Select( _ => bench.Measure( Choices ) )] );
			start ??= best.ToString();
			if ( passes is null ) bench.Save( Choices, "Speed before" );
			passes ??= bench.Passes( Choices, "Before" );
			log( $"Speed test, at first: {best}" );
			Save();

			for ( int i = 0; i < steps.Length && !stopped(); i++ )
			{
				var step = steps[i];
				var title = $"Measuring speed, {i + 1} of {steps.Length}: {step.Name}\nBest so far {1000 / best.Frame:0} fps, it was {start}";
				if ( results.ContainsKey( step.Name ) ) continue;

				var next = step.Change( Choices );
				if ( next == Choices || step.Keep == Keep.WorseLook && best.Frame <= Goal )
				{
					results[step.Name] = (false, "not needed");
					Save();
					continue;
				}

				// Read by the next run if the app ends here
				results[step.Name] = (false, "the app ended while it ran");
				Save();
				progress( title );

				(bool Kept, string Detail)? result;
				try
				{
					result = Try( ref bench, step, next, ref best, progress, title );
				}
				catch ( Exception e )
				{
					log( $"Speed test, {step.Name}: {e}" );
					result = (false, $"failed, {e.Message.ReplaceLineEndings( " " )}");

					// Whatever failed can have left the device unusable
					bench.Dispose();
					bench = null;
					bench = new Bench( this, Choices );
					if ( !bench.Settle( Choices, progress, title ) ) return;
				}

				if ( result is not { } r )
				{
					results.Remove( step.Name );
					Save();
					break;
				}

				results[step.Name] = r;
				log( $"Speed test, {step.Name}: {r.Detail}{(r.Kept ? ", KEPT" : "")}" );
				Save();
			}

			if ( !stopped() )
			{
				Use( ref bench, Choices );
				if ( bench.Settle( Choices, progress, "Measuring speed" ) )
				{
					bench.Save( Choices, "Speed after" );
					passes += bench.Passes( Choices, "After" );
				}

				Save();
			}
		}
		finally
		{
			bench?.Dispose();
		}
	}

	/// <summary>
	/// Null when it was stopped.
	/// </summary>
	(bool, string)? Try( ref Bench bench, Step step, RenderChoices next, ref Speed best, Action<string> progress, string title )
	{
		// Shaders of its own take a device of its own, so they can't take turns
		var ownDevice = !next.SharesDevice( Choices );
		if ( Use( ref bench, next ) && !ownDevice && !bench.Settle( Choices, progress, title ) ) return null;
		var settled = bench.Settle( next, progress, title );
		if ( stopped() ) return null;

		Speed then = best, now = default;
		if ( settled )
		{
			var (nows, thens) = (new Speed[Turns], new Speed[Turns]);
			for ( int i = 0; i < Turns; i++ )
			{
				nows[i] = bench.Measure( next );
				if ( !ownDevice ) thens[i] = bench.Measure( Choices );
			}

			now = Middle( nows );
			if ( !ownDevice ) then = Middle( thens );
		}

		if ( stopped() ) return null;

		var drew = settled && now.Drawn > then.Drawn * 0.8;
		var kept = drew && step.Keep != Keep.OnlyMeasure && now.Frame < then.Frame * Gain;
		if ( kept ) (Choices, best) = (next, now);
		else best = then;

		return (kept, !settled ? "its pipelines didn't compile" : $"{now}, against {then.Frame:0.00} ms, GPU {then.Gpu:0.00}{(drew ? "" : $", but it only draws {now.Drawn:0%} of the picture")}");
	}

	static Speed Middle( Speed[] speeds )
	{
		double Of( Func<Speed, double> value ) => speeds.Select( value ).Order().ElementAt( speeds.Length / 2 );
		return new( Of( x => x.Frame ), Of( x => x.Gpu ), Of( x => x.Cpu ), Of( x => x.Simulation ), speeds.Min( x => x.Drawn ) );
	}

	/// <summary>
	/// True when it takes another device than the last one.
	/// </summary>
	bool Use( ref Bench bench, RenderChoices choices )
	{
		if ( bench is not null && bench.For.SharesDevice( choices ) ) return false;
		bench?.Dispose();
		bench = null;
		bench = new Bench( this, choices );
		return true;
	}

	RenderChoices Kept( RenderChoices choices )
	{
		foreach ( var step in steps )
			if ( results.TryGetValue( step.Name, out var r ) && r.Kept ) choices = step.Change( choices );
		return choices;
	}

	void Load()
	{
		if ( !File.Exists( stateFile ) ) return;

		var lines = File.ReadAllLines( stateFile );
		if ( lines.Length < 2 || lines[0] != version ) return;
		start = lines[1].Length > 0 ? lines[1] : null;
		foreach ( var line in lines.Skip( 2 ) )
		{
			var parts = line.Split( '\t', 3 );
			if ( parts.Length == 3 && parts[0] == "passes" ) passes = parts[2].Replace( '|', '\n' );
			else if ( parts.Length == 3 ) results[parts[0]] = (parts[1] == "kept", parts[2]);
		}
	}

	void Save() => File.WriteAllLines( stateFile, [version, start ?? "", .. results.Select( x => $"{x.Key}\t{(x.Value.Kept ? "kept" : "")}\t{x.Value.Detail.Replace( '\t', ' ' )}" ), $"passes\t\t{passes?.Replace( '\n', '|' )}"] );

	/// <summary>
	/// The scene on a device of its own, drawn offscreen.
	/// </summary>
	sealed class Bench : IDisposable
	{
		readonly SpeedTest test;
		readonly Device device;
		readonly TimestampQueries timestamps;
		readonly bool[] timed;
		int frame, logged;

		public PhysicsScene Scene { get; }
		public RenderChoices For { get; }

		public Bench( SpeedTest test, RenderChoices choices )
		{
			(this.test, For) = (test, choices);
			device = test.createDevice( m =>
			{
				if ( m.Severity >= MessageSeverity.Warning ) test.log( $"[{m.Severity}] {m.Id}: {m.Text}" );
			}, choices.LeaveOut );
			try
			{
				timestamps = device.CreateTimestamps( device.FramesInFlight * 2 );
				timed = new bool[device.FramesInFlight];
				Scene = new PhysicsScene( device );
				test.prepare( Scene.Backend, Scene.Renderer );
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		TextureHandle Draw( RenderChoices choices ) => Draw( choices, out _, out _ );

		/// <summary>
		/// How long the CPU took over it, in milliseconds, and the GPU over the last frame it finished, or 0 before there's one.
		/// </summary>
		TextureHandle Draw( RenderChoices choices, out double cpu, out double gpu )
		{
			var (width, height) = choices.SizeFor( test.width, test.height );
			device.BeginFrame();
			var began = Stopwatch.GetTimestamp();
			var slot = device.FrameSlot * 2;
			Span<ulong> ticks = stackalloc ulong[2];
			gpu = timed[device.FrameSlot] && timestamps.TryRead( slot, ticks ) ? (ticks[1] - ticks[0]) * device.Capabilities.TimestampPeriod / 1e6 : 0;

			var first = device.BeginCommandList( QueueType.Graphics, "Start" );
			first.ResetTimestamps( timestamps, slot, 2 );
			first.WriteTimestamp( timestamps, slot );
			device.Submit( first );

			var drawn = SelfTest.MakeReadable( device, Scene.Render( width, height, frame++ / 72f ) );
			BackendDevice.SetLayout( drawn.Color, ImageLayout.CopySource );

			var last = device.BeginCommandList( QueueType.Graphics, "End" );
			last.WriteTimestamp( timestamps, slot + 1 );
			device.Submit( last );
			timed[device.FrameSlot] = true;
			cpu = Stopwatch.GetElapsedTime( began ).TotalMilliseconds;
			return drawn.Texture;
		}

		/// <summary>
		/// Draw until there's nothing left to compile. False when that takes too long or fails.
		/// </summary>
		public bool Settle( RenderChoices choices, Action<string> progress, string title )
		{
			choices.Apply( Scene );
			var clock = Stopwatch.StartNew();
			var failed = device.DeferredPipelines.Failed;
			for ( int settled = 0; settled < 10; )
			{
				if ( test.stopped() || clock.Elapsed > test.Limit ) return false;

				Draw( choices );
				var pipelines = device.DeferredPipelines;
				if ( pipelines.Failed > failed ) return false;
				settled = pipelines.Pending == 0 ? settled + 1 : 0;
				if ( pipelines.Pending == 0 ) continue;

				progress( $"{title}\n{pipelines.Pending} pipelines to compile, {clock.Elapsed.TotalSeconds:0} s" );
				Thread.Sleep( 10 );
			}

			LogShaders();
			return true;
		}

		/// <summary>
		/// What the driver says of the pixel shaders it compiled since the last time, such as the registers they take.
		/// </summary>
		void LogShaders()
		{
			const uint fragment = 0x10;
			var all = device.ShaderStatistics;
			foreach ( var shader in all.Skip( logged ).Where( x => (x.Stages & fragment) != 0 ) )
				test.log( $"  {shader.Pipeline}, {shader.Executable}, {shader.WaveSize} wide, left out {For.LeaveOut}, {For.Lights} lights: {string.Join( ", ", shader.Values.Select( x => $"{x.Key} {x.Value:0.##}" ) )}" );
			logged = all.Count;
		}

		/// <summary>
		/// Draw as fast as it goes. Frames wait for the GPU when it's behind, so the time between them is the slower one's.
		/// </summary>
		public Speed Measure( RenderChoices choices )
		{
			choices.Apply( Scene );
			TextureHandle texture = default;
			for ( int i = 0; i < 8; i++ ) texture = Draw( choices );

			var (frames, simulation, cpu) = (0, 0.0, 0.0);
			var gpus = new List<double>();
			var clock = Stopwatch.StartNew();
			while ( !test.stopped() && (clock.Elapsed < test.Part || frames < 10) )
			{
				texture = Draw( choices, out var took, out var gpu );
				cpu += took - Scene.SimulationTime;
				simulation += Scene.SimulationTime;
				if ( gpu > 0 ) gpus.Add( gpu );
				frames++;
			}

			var time = clock.Elapsed.TotalMilliseconds;
			frames = Math.Max( frames, 1 );
			gpus.Sort();
			return new Speed( time / frames, gpus.Count > 0 ? gpus[gpus.Count / 2] : 0, cpu / frames, simulation / frames, test.stopped() ? 0 : SelfTest.Share( device, texture ) );
		}

		/// <summary>
		/// How long the GPU takes over each pass. Each ends its rendering to be timed alone, which makes the whole frame slower.
		/// </summary>
		public string Passes( RenderChoices choices, string title )
		{
			choices.Apply( Scene );
			using var timer = new PassTimer( device ) { SplitRendering = true };
			var totals = new Dictionary<string, (double Time, int Draws)>();
			var order = new List<string>();
			var timings = new List<PassTimer.Timing>();
			var read = 0;
			Scene.Backend.PassTimer = timer;
			try
			{
				for ( long i = 0; i < 40 && !test.stopped(); i++ )
				{
					timer.BeginFrame( i );
					Draw( choices );
					if ( i < 10 || !timer.TryRead( i - 3, timings ) ) continue;

					read++;
					foreach ( var timing in timings )
					{
						if ( timing.Kind != PassTimer.ScopeKind.Pass || timing.Nested ) continue;
						if ( !totals.ContainsKey( timing.Name ) ) order.Add( timing.Name );
						var (time, draws) = totals.GetValueOrDefault( timing.Name );
						totals[timing.Name] = (time + timing.Ms, draws + timing.Recorded.Draws);
					}
				}
			}
			finally
			{
				Scene.Backend.PassTimer = null;
				device.WaitIdle();
			}

			if ( read == 0 ) return $"{title}: no GPU times\n";
			var (width, height) = choices.SizeFor( test.width, test.height );
			var text = new StringBuilder( $"{title}, {width}x{height}, each pass alone on the GPU: {totals.Values.Sum( x => x.Time ) / read:0.00} ms\n" );
			foreach ( var name in order ) text.Append( $"  {name}: {totals[name].Time / read:0.00} ms, {totals[name].Draws / (double)read:0.#} draws\n" );
			return text.ToString();
		}

		public void Save( RenderChoices choices, string name )
		{
			if ( test.pictures is null ) return;

			choices.Apply( Scene );
			try
			{
				Capture.Save( device, Draw( choices ), ImageLayout.CopySource, Path.Combine( test.pictures, $"{name}.png" ) );
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
				test.log( $"Couldn't save a picture: {e.Message}" );
			}
		}

		public void Dispose()
		{
			device.WaitIdle();
			Scene?.Dispose();
			timestamps?.Dispose();
			device.Dispose();
		}
	}
}
