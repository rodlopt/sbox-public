using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Borealis.Vulkan;
using BorealisVulkanSample;
using Sandbox;

namespace BorealisAndroid;

/// <summary>
/// Box3D simulating and Borealis drawing: a pyramid that heavy balls are thrown at, a heap falling beside it and a chain
/// swinging from a post. Starts over every <see cref="Duration"/> seconds.
/// </summary>
internal sealed class PhysicsScene : IDisposable
{
	const float Duration = 14;
	const int Balls = 3;

	readonly BackendDevice backend;
	readonly RenderHost previousHost, host;
	readonly RenderSystem system;
	readonly RenderWorld world = new();
	readonly RenderView view = new() { Name = "Physics", FieldOfView = 70, ZNear = 4, ZFar = 6000, ClearColor = new Color( 0.32f, 0.42f, 0.55f ) };
	readonly List<MeshObject> objects = new();
	readonly GpuMaterial ground, stone, red, blue;
	readonly Dictionary<(Vector3 Size, float Radius), RenderMesh> meshes = new();

	PhysicsSimulation simulation;
	PhysicsSimulation.Body[] balls;
	ViewTarget target;
	float started = float.MinValue;
	int ticks, thrown;

	public BackendDevice Backend => backend;

	public RenderSystem Renderer => system;

	public Borealis.Shadows.ShadowSettings Shadows => host.Shadows;

	public int BodyCount => simulation?.Bodies.Count ?? 0;

	/// <summary>
	/// How long the last frame's ticks took, in milliseconds.
	/// </summary>
	public double SimulationTime { get; private set; }

	/// <summary>
	/// What the picture is drawn in before it's copied to the screen.
	/// </summary>
	public TextureFormat ColorFormat { get; set; } = TextureFormat.RGBA16161616F;

	public TextureFormat DepthFormat { get; set; } = TextureFormat.D32FS8;

	/// <summary>
	/// Samples a pixel, to smooth edges: 1, 2 or 4. They're resolved while drawing.
	/// </summary>
	public int Samples { get; set; } = 1;

	/// <summary>
	/// False when something needed the samples themselves, so they go through memory.
	/// </summary>
	public bool ResolvesWhileDrawing => Samples <= 1 || target is null || BackendDevice.ResolvesWhileDrawing( target.Color );

	readonly List<LightObject> lights = new();

	WalkingCharacter character;

	/// <summary>
	/// Add s&amp;box's human walking around beside the player.
	/// </summary>
	public void AddCharacter()
	{
		character = new WalkingCharacter( backend );
		foreach ( var obj in character.Objects ) world.Add( obj );
	}

	public bool HasCharacter => character is not null;

	public void RemoveCharacter()
	{
		foreach ( var obj in character.Objects ) world.Remove( obj );
		character = null;
	}

	/// <summary>
	/// How long posing the character took, in milliseconds.
	/// </summary>
	public double AnimationTime => character?.Took ?? 0;

	/// <summary>
	/// Light the scene with this many coloured point lights in a ring, besides the sun.
	/// </summary>
	public void SetLights( int count )
	{
		if ( lights.Count == count ) return;

		foreach ( var light in lights ) world.Remove( light );
		lights.Clear();

		Color[] colors = [new Color( 1, 0.3f, 0.1f ), new Color( 0.1f, 0.6f, 1 ), new Color( 0.3f, 1, 0.3f )];
		for ( int i = 0; i < count; i++ )
		{
			var angle = (i + 0.5f) / count * MathF.Tau;
			var light = new LightObject( LightObject.LightKind.Point, new Transform( new Vector3( MathF.Cos( angle ) * 300, MathF.Sin( angle ) * 300, 60 ) ) )
			{
				Color = colors[i % colors.Length] * 4,
				Radius = 300,
				CastShadows = false,
			};
			lights.Add( light );
			world.Add( light );
		}
	}

	public PhysicsScene( Device gpu )
	{
		backend = new BackendDevice( gpu );
		previousHost = RenderHost.Current;
		RenderHost.Current = host = new BackendRenderHost( backend );
		system = new RenderSystem { ParallelRecording = false };

		world.Lighting.SunDirection = new Vector3( 0.5f, 0.35f, -0.8f ).Normal;
		world.Lighting.SunColor = new Color( 1.25f, 1.15f, 1.0f );
		world.Lighting.AmbientColor = new Color( 0.12f, 0.15f, 0.2f, 1 );
		world.Lighting.SunShadowCascades = 3;

		ground = backend.LoadMaterial( "materials/dev/gray_grid_8.vmat", null, "Ground" );
		stone = backend.LoadMaterial( "materials/dev/dev_measuregeneric01.vmat", null, "Stone" );
		red = backend.CreateMaterial( "Red", new Color( 0.85f, 0.2f, 0.15f ) );
		blue = backend.CreateMaterial( "Blue", new Color( 0.2f, 0.4f, 0.9f ) );
	}

	void Restart()
	{
		simulation?.Dispose();
		simulation = new PhysicsSimulation();
		(ticks, thrown) = (0, 0);

		simulation.AddBox( new Vector3( 0, 0, -50 ), new Vector3( 2400, 2400, 100 ), Rotation.Identity, isStatic: true );
		PhysicsChecks.Pyramid( simulation, 8, new Vector3( 0, 120, 0 ) );

		for ( int i = 0; i < 60; i++ )
		{
			var position = new Vector3( i % 3 * 50 - 50 + i % 7, i / 3 % 3 * 50 - 330 + i % 5, 150 + i / 9 * 60 );
			if ( i % 2 == 0 ) simulation.AddBox( position, new Vector3( 40, 40, 40 ), Rotation.From( i * 13, i * 29, i * 7 ) );
			else simulation.AddSphere( position, 24, restitution: 0.4f );
		}

		// A chain held out sideways, with a weight at its end
		const float link = 50;
		var post = simulation.AddBox( new Vector3( -260, -60, 380 ), new Vector3( 20, 20, 20 ), Rotation.Identity, isStatic: true );
		var previous = post;
		for ( int i = 0; i < 5; i++ )
		{
			var next = simulation.AddBox( post.Current.Position + new Vector3( 0, (i + 0.5f) * link, 0 ), new Vector3( 10, link - 8, 10 ), Rotation.Identity );
			simulation.AddHinge( previous, next, post.Current.Position + new Vector3( 0, i * link, 0 ), Vector3.Forward );
			previous = next;
		}

		var weight = simulation.AddSphere( post.Current.Position + new Vector3( 0, 5 * link + 24, 0 ), 24 );
		simulation.AddHinge( previous, weight, post.Current.Position + new Vector3( 0, 5 * link, 0 ), Vector3.Forward );

		// Waiting to be thrown
		balls = Enumerable.Range( 0, Balls ).Select( i => simulation.AddSphere( new Vector3( 800, i * 90, 32 ), 32, density: 4 ) ).ToArray();

		// The bodies are the same each time
		if ( objects.Count > 0 ) return;
		foreach ( var body in simulation.Bodies )
		{
			var obj = new MeshObject( MeshOf( body ), body.Current );
			objects.Add( obj );
			world.Add( obj );
		}
	}

	RenderMesh MeshOf( PhysicsSimulation.Body body )
	{
		if ( meshes.TryGetValue( (body.Size, body.Radius), out var mesh ) ) return mesh;

		if ( body.Radius > 0 ) mesh = BorealisScene.Sphere( backend, body.Radius, body.Radius > 24 ? blue : red, "Ball" );
		else if ( body.Size.x > 1000 ) mesh = BorealisScene.Box( backend, body.Size, ground, "Ground", uvScale: 1 / 64f );
		else mesh = BorealisScene.Box( backend, body.Size, body.Size.x < 40 ? blue : stone, "Box" );
		return meshes[(body.Size, body.Radius)] = mesh;
	}

	/// <summary>
	/// Simulate up to <paramref name="time"/> and render it, as <see cref="BorealisScene.Render"/> does.
	/// </summary>
	public (TextureHandle Texture, ImageLayout Layout, GpuTexture Color) Render( int width, int height, float time )
	{
		BeginFrame( time );

		var angle = MathF.Sin( time * 0.15f ) * 0.5f;
		view.Position = new Vector3( MathF.Cos( angle ) * 760, MathF.Sin( angle ) * 760, 360 );
		view.Rotation = Rotation.LookAt( new Vector3( 0, -40, 120 ) - view.Position );
		return Draw( view, width, height );
	}

	readonly RenderView[] eyes = [new() { Name = "Left eye", ZNear = 2, ZFar = 6000 }, new() { Name = "Right eye", ZNear = 2, ZFar = 6000 }];

	/// <summary>
	/// Render what <see cref="BeginFrame"/> simulated from an eye, which has an off-centre frustum: <paramref name="bounds"/>
	/// is the part it sees of one with <paramref name="fieldOfView"/>. The next eye is drawn over it.
	/// </summary>
	public (TextureHandle Texture, ImageLayout Layout, GpuTexture Color) RenderEye( int eye, Transform place, float fieldOfView, Vector4 bounds, int width, int height )
	{
		var view = eyes[eye];
		view.ClearColor = this.view.ClearColor;
		view.Position = place.Position;
		view.Rotation = place.Rotation;
		view.FieldOfView = fieldOfView;
		view.ClipSpaceBounds = bounds;
		return Draw( view, width, height );
	}

	readonly MeshObject[] hands = new MeshObject[2];

	/// <summary>
	/// Show a hand's controller, or nothing while it isn't tracked.
	/// </summary>
	public void SetHand( int hand, Transform? place )
	{
		if ( place is null )
		{
			if ( hands[hand] is { } lost ) world.Remove( lost );
			hands[hand] = null;
			return;
		}

		if ( hands[hand] is null )
		{
			handMesh ??= BorealisScene.Box( backend, new Vector3( 6, 1.6f, 1.6f ), blue, "Hand" );
			world.Add( hands[hand] = new MeshObject( handMesh, place.Value ) );
		}

		hands[hand].Transform = place.Value;
	}

	RenderMesh handMesh;

	/// <summary>
	/// Start over with the next frame.
	/// </summary>
	public void StartOver() => started = float.MinValue;

	/// <summary>
	/// Simulate up to <paramref name="time"/> and start a frame, which can be drawn from more than one place.
	/// </summary>
	public void BeginFrame( float time )
	{
		if ( time - started > Duration )
		{
			started = time;
			Restart();
		}

		// Behind by more than a few ticks, it slows down instead of never catching up
		var start = System.Diagnostics.Stopwatch.GetTimestamp();
		var elapsed = (time - started) / PhysicsSimulation.TickDelta;
		if ( elapsed - ticks > 4 )
		{
			started += (elapsed - ticks - 4) * PhysicsSimulation.TickDelta;
			elapsed = ticks + 4;
		}

		while ( ticks < elapsed )
		{
			if ( thrown < Balls && ticks == 200 + thrown * 100 )
			{
				simulation.Move( balls[thrown], new Vector3( 700, 120 + (thrown - 1) * 60, 120 ), new Vector3( -1500, 0, 160 ) );
				thrown++;
			}

			simulation.Step();
			ticks++;
		}

		SimulationTime = System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds;

		// Between the last two ticks
		var blend = 1 - (ticks - elapsed);
		for ( int i = 0; i < objects.Count; i++ )
		{
			var body = simulation.Bodies[i];
			if ( !body.Static ) objects[i].Transform = Transform.Lerp( body.Previous, body.Current, blend, true );
		}

		character?.Update( time );
		host.NextFrame();
	}

	(TextureHandle Texture, ImageLayout Layout, GpuTexture Color) Draw( RenderView view, int width, int height )
	{
		if ( target is null || target.Size.x != width || target.Size.y != height || target.Color.Format != ColorFormat || target.Depth.Format != DepthFormat || target.Samples != Samples )
		{
			DisposeTarget();
			target = CreateTarget( width, height );
		}

		view.Viewport = new Rect( 0, 0, width, height );
		system.Render( world, view, target );

		var (texture, layout) = BackendDevice.Unwrap( target.Resolved );
		return (texture, layout, target.Resolved);
	}

	/// <summary>
	/// Without the uses <see cref="ViewTarget.Create"/> gives multisampled textures, which can keep a GPU from compressing them.
	/// </summary>
	ViewTarget CreateTarget( int width, int height )
	{
		if ( Samples <= 1 ) return ViewTarget.Create( new Vector2Int( width, height ), 1, ColorFormat, DepthFormat, "Physics" );

		var color = backend.CreateTexture( TextureDesc.Target( width, height, ColorFormat, Samples ), "Physics color" );
		var depth = backend.CreateTexture( TextureDesc.Target( width, height, DepthFormat, Samples ), "Physics depth" );
		var resolved = backend.CreateTexture( TextureDesc.Target( width, height, ColorFormat ), "Physics resolved" );
		backend.ResolveWhileDrawing( color, resolved );
		return new ViewTarget( color, depth, resolved );
	}

	void DisposeTarget()
	{
		// It only disposes of what it made itself
		if ( target is { Samples: > 1 } made )
		{
			made.Color.Dispose();
			made.Depth.Dispose();
			made.Resolved.Dispose();
		}

		target?.Dispose();
		target = null;
	}

	public void Dispose()
	{
		backend.Gpu.WaitIdle();
		simulation?.Dispose();
		DisposeTarget();
		system.Dispose();
		backend.Dispose();
		RenderHost.Current = previousHost;
	}
}
