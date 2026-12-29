using static BorealisAndroid.Box3D;

namespace BorealisAndroid;

/// <summary>
/// A Box3D world in s&amp;box's units and gravity, and the bodies in it.
/// </summary>
internal sealed unsafe class PhysicsSimulation : IDisposable
{
	/// <summary>
	/// What s&amp;box's 2D physics tells Box2D a metre is. What its 3D physics tells Box3D is in engine2.
	/// </summary>
	const float UnitsPerMeter = 40;

	/// <summary>
	/// A scene's default gravity.
	/// </summary>
	public const float Gravity = 850;

	public const float TickDelta = 1 / 50f;
	const int SubSteps = 4;

	/// <summary>
	/// A box of this size, or a sphere of this radius when it has one.
	/// </summary>
	public sealed class Body
	{
		public Id Id;
		public Vector3 Size;
		public float Radius;
		public bool Static;
		public Transform Previous, Current;

		public Vector3 Velocity
		{
			get => b3Body_GetLinearVelocity( Id );
			set => b3Body_SetLinearVelocity( Id, value );
		}

		public bool Awake => b3Body_IsAwake( Id ) != 0;
	}

	readonly WorldId world;
	readonly List<Body> bodies = new();
	bool disposed;

	public IReadOnlyList<Body> Bodies => bodies;

	/// <summary>
	/// Contacts that began and hits reported since the start, and the fastest hit.
	/// </summary>
	public int Touches { get; private set; }
	public int Hits { get; private set; }
	public float FastestHit { get; private set; }

	public PhysicsSimulation( int workers = 1 )
	{
		b3SetLengthUnitsPerMeter( UnitsPerMeter );
		var def = b3DefaultWorldDef();
		def.Gravity = Vector3.Down * Gravity;
		def.WorkerCount = (uint)workers;
		world = b3CreateWorld( &def );
	}

	public Body AddBox( Vector3 position, Vector3 size, Rotation rotation, bool isStatic = false, float restitution = 0, float friction = 0.6f )
	{
		var body = AddBody( position, rotation, isStatic );
		body.Size = size;

		var corners = stackalloc Vec3[8];
		for ( int i = 0; i < 8; i++ )
			corners[i] = new Vector3( (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1 ) * size * 0.5f;

		var hull = b3CreateHull( corners, 8, 8 );
		if ( hull == 0 ) throw new InvalidOperationException( $"Box3D can't make a box of {size}" );
		var def = ShapeDefinition( restitution, friction );
		b3CreateHullShape( body.Id, &def, hull );
		b3DestroyHull( hull );
		return body;
	}

	public Body AddSphere( Vector3 position, float radius, float restitution = 0, float density = 1 )
	{
		var body = AddBody( position, Rotation.Identity, false );
		body.Radius = radius;

		var def = ShapeDefinition( restitution, 0.6f );
		def.Density *= density;
		var sphere = new Box3D.Sphere { Radius = radius };
		b3CreateSphereShape( body.Id, &def, &sphere );
		return body;
	}

	/// <summary>
	/// Hinge two bodies where they are, around <paramref name="axis"/> at <paramref name="point"/>.
	/// </summary>
	public void AddHinge( Body a, Body b, Vector3 point, Vector3 axis )
	{
		// It turns around its frames' z
		var frame = new Transform( point, Rotation.FromToRotation( Vector3.Up, axis ) );
		var def = b3DefaultRevoluteJointDef();
		(def.Base.BodyA, def.Base.BodyB) = (a.Id, b.Id);
		def.Base.FrameA = Local( a, frame );
		def.Base.FrameB = Local( b, frame );
		b3CreateRevoluteJoint( world, &def );
	}

	static Pose Local( Body body, Transform frame )
	{
		var local = body.Current.ToLocal( frame );
		return new Pose { Position = local.Position, Rotation = local.Rotation };
	}

	Body AddBody( Vector3 position, Rotation rotation, bool isStatic )
	{
		var def = b3DefaultBodyDef();
		def.Type = isStatic ? BodyType.Static : BodyType.Dynamic;
		def.Position = position;
		def.Rotation = rotation;

		// Its index + 1, which its move events come with
		def.UserData = bodies.Count + 1;
		var body = new Body { Id = b3CreateBody( world, &def ), Static = isStatic };
		body.Previous = body.Current = new Transform( position, rotation );
		bodies.Add( body );
		return body;
	}

	static ShapeDef ShapeDefinition( float restitution, float friction )
	{
		var def = b3DefaultShapeDef();
		def.Material.Restitution = restitution;
		def.Material.Friction = friction;
		def.EnableContactEvents = def.EnableHitEvents = 1;
		return def;
	}

	/// <summary>
	/// Put a body somewhere at rest.
	/// </summary>
	public void Move( Body body, Vector3 position, Vector3 velocity )
	{
		b3Body_SetTransform( body.Id, position, Rotation.Identity );
		b3Body_SetAwake( body.Id, 1 );
		body.Velocity = velocity;
		body.Previous = body.Current = new Transform( position );
	}

	/// <summary>
	/// Advance a tick, then take the bodies that moved and what they hit.
	/// </summary>
	public void Step()
	{
		foreach ( var body in bodies ) body.Previous = body.Current;
		b3World_Step( world, TickDelta, SubSteps );

		var moved = b3World_GetBodyEvents( world );
		for ( int i = 0; i < moved.Count; i++ )
		{
			ref var move = ref moved.Moves[i];
			bodies[(int)move.UserData - 1].Current = new Transform( move.Transform.Position, move.Transform.Rotation );
		}

		var contacts = b3World_GetContactEvents( world );
		Touches += contacts.BeginCount;
		Hits += contacts.HitCount;
		for ( int i = 0; i < contacts.HitCount; i++ ) FastestHit = MathF.Max( FastestHit, contacts.Hits[i].ApproachSpeed );
	}

	/// <summary>
	/// The first thing between two points.
	/// </summary>
	public (bool Hit, Vector3 Point, Vector3 Normal) Trace( Vector3 from, Vector3 to )
	{
		var result = b3World_CastRayClosest( world, from, to - from, b3DefaultQueryFilter() );
		return (result.Hit != 0, result.Point, result.Normal);
	}

	/// <summary>
	/// Every bit of where the bodies are, as Box3D has it: the same on two devices only if they simulated the same.
	/// </summary>
	public ulong Hash()
	{
		var hash = 14695981039346656037;
		foreach ( var body in bodies )
		{
			var pose = new Pose { Position = b3Body_GetPosition( body.Id ), Rotation = b3Body_GetRotation( body.Id ) };
			foreach ( var value in new ReadOnlySpan<uint>( &pose, sizeof( Pose ) / sizeof( uint ) ) )
				hash = (hash ^ value) * 1099511628211;
		}

		return hash;
	}

	public void Dispose()
	{
		if ( disposed ) return;
		disposed = true;
		b3DestroyWorld( world );
	}
}
