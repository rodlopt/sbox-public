using Borealis;
using Borealis.Backend;
using Borealis.Vulkan;
using BorealisVulkanSample;
using System.Diagnostics;
using System.Threading.Tasks;

namespace BorealisAndroid;

/// <summary>
/// Finds out whether this GPU draws anything, by reading the picture back. If it doesn't, it tries again with parts of the
/// renderer off, one at a time, so a single run on a headset says which part it is and carries on with one that works.
/// </summary>
internal sealed class SelfTest
{
	const int Width = 640, Height = 360;

	/// <summary>
	/// A way to render: what to change on the renderer, or null for <see cref="SampleScene"/>, which has none, and whether to
	/// have the driver compile pipelines quickly rather than well.
	/// </summary>
	public sealed record Variant( string Name, Action<BackendDevice, RenderSystem> Apply, bool Quick = false );

	static readonly Variant basic = new( "Basic scene", null );

	/// <summary>
	/// The first is how it's meant to run. The rest are in the order they're worth settling for.
	/// </summary>
	public static readonly Variant[] Variants =
	[
		new( "Everything on", ( _, _ ) => { } ),
		new( "Quick compiles", ( _, _ ) => { }, Quick: true ),
		new( "No indirect draw count", ( b, _ ) => b.GpuDrivenCompaction = false ),
		new( "No triangle visibility", ( b, _ ) => b.GpuDrivenVisibility = false ),
		new( "No occlusion culling", ( b, _ ) => b.HiZOcclusion = false ),
		new( "No GPU culling", ( b, _ ) => b.GpuDrivenCulling = false ),
		new( "No shadows", ( _, s ) => s.Shadows = false ),
		new( "No GPU-driven", ( b, _ ) => b.GpuDriven = false ),
		new( "No depth prepass", ( _, s ) => s.DepthPrepass = false ),
		new( "Least of everything", ( b, s ) => (b.GpuDriven, b.HiZOcclusion, s.DepthPrepass, s.Shadows) = (false, false, false, false) ),
	];

	enum Outcome
	{
		/// <summary>Started and never finished: the app ended while it ran.</summary>
		Ended,
		Drew,
		Blank,

		/// <summary>Blank with pipelines still compiling, so it could draw yet.</summary>
		Slow,
		Failed
	}

	readonly record struct Result( Outcome Outcome, string Detail );

	readonly Func<Action<DeviceMessage>, bool, Device> createDevice;
	readonly string stateFile, pictures, version;
	readonly Action<string> log;
	readonly Func<bool> stopped;
	readonly Func<string> driverLog;
	readonly Dictionary<string, Result> results = new();

	/// <summary>
	/// How long pipelines get to compile before the picture is judged without them. Half as long after the first tries, which
	/// leave most of them in the pipeline cache.
	/// </summary>
	public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds( 90 );

	/// <summary>
	/// <paramref name="createDevice"/> takes <see cref="Variant.Quick"/>. Results are kept in <paramref name="files"/> until
	/// <paramref name="version"/> changes, so a driver that takes the app down with it is only tried once. Pictures are saved to
	/// <paramref name="pictures"/>, and <paramref name="driverLog"/> is asked for what the driver said when one doesn't draw.
	/// </summary>
	public SelfTest( Func<Action<DeviceMessage>, bool, Device> createDevice, string files, string pictures, string version, Action<string> log, Func<bool> stopped, Func<string> driverLog = null )
	{
		this.driverLog = driverLog;
		(this.createDevice, this.pictures, this.version, this.log, this.stopped) = (createDevice, pictures, version, log, stopped);
		stateFile = Path.Combine( files, "selftest.txt" );
		Load();
	}

	/// <summary>
	/// A line for each one tried.
	/// </summary>
	public string Summary => string.Join( "\n", Variants.Prepend( basic ).Where( x => results.ContainsKey( x.Name ) ).Select( x => $"{Word( results[x.Name].Outcome )}  {x.Name}: {results[x.Name].Detail}" ) );

	static string Word( Outcome outcome ) => outcome switch
	{
		Outcome.Drew => "OK",
		Outcome.Blank => "BLANK",
		Outcome.Slow => "SLOW",
		Outcome.Failed => "FAILED",
		_ => "APP ENDED"
	};

	/// <summary>
	/// Try them until the full renderer works, or all of them if it doesn't. Returns the one to use: null when none draw, or
	/// it was stopped. When it's only that compiling takes too long, that's the full renderer, which goes on compiling.
	/// </summary>
	public Variant Run( Action<string> progress )
	{
		Try( basic, progress );
		Try( Variants[0], progress );
		if ( Drew( Variants[0] ) ) return Variants[0];

		Try( Variants[1], progress );
		if ( Drew( Variants[1] ) ) return Variants[1];
		if ( Was( Variants[0], Outcome.Slow ) && Was( Variants[1], Outcome.Slow ) ) return Variants[1];

		// The driver can't make a pipeline: only drawing with others can help
		if ( Was( Variants[0], Outcome.Failed ) && Was( Variants[1], Outcome.Failed ) )
		{
			var last = Variants[^1];
			Try( last, progress );
			return Drew( last ) ? last : null;
		}

		for ( int i = 2; i < Variants.Length; i++ ) Try( Variants[i], progress );
		return Variants.FirstOrDefault( Drew );
	}

	bool Drew( Variant variant ) => Was( variant, Outcome.Drew );

	bool Was( Variant variant, Outcome outcome ) => results.TryGetValue( variant.Name, out var result ) && result.Outcome == outcome;

	void Try( Variant variant, Action<string> progress )
	{
		if ( stopped() || results.ContainsKey( variant.Name ) ) return;

		results[variant.Name] = new Result( Outcome.Ended, "it was running when the app ended" );
		Save();

		var messages = new List<(MessageSeverity Severity, string Text)>();
		Result? result;
		try
		{
			result = Measure( variant, messages, progress );
		}
		catch ( Exception e )
		{
			log( $"Self-test, {variant.Name}: {e}" );
			result = new Result( Outcome.Failed, OneLine( e.Message ) );
		}

		if ( result is { } finished )
		{
			// The first error Borealis or the driver reported is most often the reason
			string[] said;
			lock ( messages ) said = messages.OrderByDescending( x => x.Severity ).Select( x => x.Text ).Distinct().ToArray();
			if ( finished.Outcome != Outcome.Drew && said.Length > 0 ) finished = finished with { Detail = $"{finished.Detail}; {OneLine( said[0] )}" };
			results[variant.Name] = finished;
			log( $"Self-test, {variant.Name}: {Word( finished.Outcome )}, {finished.Detail}{string.Concat( said.Take( 20 ).Select( x => $"\n  {x}" ) )}" );
		}
		else
		{
			results.Remove( variant.Name );
		}

		Save();
	}

	Result? Measure( Variant variant, List<(MessageSeverity Severity, string Text)> messages, Action<string> progress )
	{
		var device = createDevice( m =>
		{
			if ( m.Severity < MessageSeverity.Warning ) return;
			lock ( messages ) if ( messages.Count < 200 ) messages.Add( (m.Severity, $"{m.Id}: {m.Text}") );
		}, variant.Quick );

		PhysicsScene scene = null;
		try
		{
			if ( variant.Apply is null ) return MeasureBasic( device, variant );

			scene = new PhysicsScene( device );
			variant.Apply( scene.Backend, scene.Renderer );
			return MeasureScene( device, scene, variant, progress );
		}
		finally
		{
			// A device waits for the pipelines it's compiling, and a driver can take minutes over one
			var disposed = Task.Run( () =>
			{
				scene?.Dispose();
				device.Dispose();
			} );
			try
			{
				if ( !disposed.Wait( TimeSpan.FromSeconds( 10 ) ) ) log( $"Self-test, {variant.Name}: left behind, still compiling" );
			}
			catch ( AggregateException e )
			{
				// A surface whose pipelines failed says so again as it goes
				log( $"Self-test, {variant.Name}: {e.Flatten().InnerException?.Message}" );
			}
		}
	}

	Result? MeasureScene( Device device, PhysicsScene scene, Variant variant, Action<string> progress )
	{
		// Draws are skipped until their pipelines are compiled, and what's drawn asks for more of them
		var limit = variant == Variants[0] || variant.Quick ? Limit : Limit / 2;
		var clock = Stopwatch.StartNew();
		var settled = 0;
		var nextLog = 10.0;
		TextureHandle texture = default;
		for ( int frame = 0; settled < 10; frame++ )
		{
			if ( stopped() )
			{
				device.WaitIdle();
				return null;
			}

			device.BeginFrame();
			(texture, _, var color) = MakeReadable( device, scene.Render( Width, Height, frame / 60f ) );
			BackendDevice.SetLayout( color, ImageLayout.CopySource );

			var pipelines = device.DeferredPipelines;
			settled = pipelines.Pending == 0 && frame >= 10 ? settled + 1 : 0;
			if ( clock.Elapsed > limit ) break;
			if ( clock.Elapsed.TotalSeconds > nextLog )
			{
				log( $"Self-test, {variant.Name}, {nextLog:0} s: {pipelines.Made} pipelines, {pipelines.Pending} pending, {device.DescribePipelineWork()}" );
				nextLog += 10;
			}

			if ( frame % 10 == 0 ) progress( $"Testing: {variant.Name}, {clock.Elapsed.TotalSeconds:0} s\n{pipelines.Made} pipelines compiled, {pipelines.Pending} to go" );
			if ( pipelines.Pending > 0 ) Thread.Sleep( 10 );
		}

		var share = Look( device, texture, variant );
		var stats = scene.Renderer.Stats;
		var made = device.DeferredPipelines;
		var detail = $"{share:0%} drawn, {stats.ObjectsVisible} of {stats.Objects} objects, {stats.Draws} draws, {made.Made} pipelines, {made.Pending} pending, {made.Failed} failed, {clock.Elapsed.TotalSeconds:0} s";
		log( $"Self-test, {variant.Name}: {stats}\n  {scene.Backend.GpuDrivenReport}" );
		var outcome = share > 0.2 ? Outcome.Drew : made.Failed > 0 ? Outcome.Failed : made.Pending > 0 ? Outcome.Slow : Outcome.Blank;
		if ( outcome != Outcome.Drew && driverLog?.Invoke() is { } text ) log( $"What the driver logged:\n{text}" );
		return new Result( outcome, detail );
	}

	/// <summary>
	/// Leave a rendered frame ready to be read back, as the app's copy to the screen does.
	/// </summary>
	public static (TextureHandle Texture, ImageLayout Layout, GpuTexture Color) MakeReadable( Device device, (TextureHandle Texture, ImageLayout Layout, GpuTexture Color) frame )
	{
		var list = device.BeginCommandList( QueueType.Graphics, "Self-test" );
		list.Barrier( TextureBarrier.Transition( frame.Texture, frame.Layout, ImageLayout.CopySource, PipelineStage.AllCommands, MemoryAccess.MemoryWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
		device.Submit( list );
		return frame;
	}

	Result MeasureBasic( Device device, Variant variant )
	{
		using var scene = new SampleScene( device, Format.RGBA8Unorm );
		var target = device.CreateTexture( new TextureInfo { Width = Width, Height = Height, Format = Format.RGBA8Unorm, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, Name = "Self-test" } );

		device.BeginFrame();
		var list = device.BeginCommandList( QueueType.Graphics, "Frame" );
		scene.Render( list, target, ImageLayout.Undefined, ImageLayout.CopySource, 1 );
		device.Submit( list );

		var share = Look( device, target, variant );
		device.WaitIdle();
		device.Destroy( target );
		return new Result( share > 0.02 ? Outcome.Drew : Outcome.Blank, $"{share:0%} drawn" );
	}

	/// <summary>
	/// The share of the picture that isn't its most common colour, which is all of it when nothing is drawn. Leaves a copy
	/// where it can be looked at.
	/// </summary>
	double Look( Device device, TextureHandle texture, Variant variant )
	{
		try
		{
			if ( pictures is not null ) Capture.Save( device, texture, ImageLayout.CopySource, Path.Combine( pictures, $"{variant.Name}.png" ) );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			log( $"Couldn't save a picture: {e.Message}" );
		}

		return Share( device, texture );
	}

	/// <summary>
	/// The share of a texture that can be copied from that isn't its most common colour.
	/// </summary>
	public static double Share( Device device, TextureHandle texture )
	{
		var info = device.InfoOf( texture );
		var data = Capture.Read( device, texture, ImageLayout.CopySource );
		var floats = info.Format == Format.RGBA16Float;
		var small = info.Format == Format.RG11B10Float;
		var counts = new Dictionary<int, int>();
		for ( int i = 0; i < info.Width * info.Height; i++ )
		{
			var key = 0;
			for ( int c = 0; c < 3; c++ )
			{
				var value = small ? Capture.Unpack( BitConverter.ToUInt32( data, i * 4 ), c ) : floats ? (float)BitConverter.ToHalf( data, (i * 4 + c) * 2 ) : data[i * 4 + c] / 255f;
				key = key << 8 | (int)(MathF.Sqrt( Math.Clamp( value, 0, 1 ) ) * 32);
			}

			counts[key] = counts.GetValueOrDefault( key ) + 1;
		}

		return 1 - counts.Values.Max() / (double)(info.Width * info.Height);
	}

	static string OneLine( string text )
	{
		text = text.ReplaceLineEndings( " " );
		return text.Length > 160 ? $"{text[..160]}..." : text;
	}

	void Load()
	{
		if ( !File.Exists( stateFile ) ) return;

		var lines = File.ReadAllLines( stateFile );
		if ( lines.Length == 0 || lines[0] != version ) return;
		foreach ( var line in lines.Skip( 1 ) )
		{
			var parts = line.Split( '\t', 3 );
			if ( parts.Length == 3 && Enum.TryParse<Outcome>( parts[1], out var outcome ) ) results[parts[0]] = new Result( outcome, parts[2] );
		}
	}

	void Save() => File.WriteAllLines( stateFile, results.Select( x => $"{x.Key}\t{x.Value.Outcome}\t{x.Value.Detail.Replace( '\t', ' ' )}" ).Prepend( version ) );
}
