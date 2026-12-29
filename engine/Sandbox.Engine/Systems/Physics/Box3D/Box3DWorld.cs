using Sandbox.Physics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Sandbox.Box3D;

namespace Sandbox;

/// <summary>
/// A 3D physics world simulated by the public Box3D.
/// </summary>
internal sealed unsafe partial class Box3DWorld : PhysicsWorld3dBase
{
	static readonly ProfileScope CpuStep = new( "Box3D.Step" );
	static readonly ProfileScope CpuEvents = new( "Box3D.Events" );

	/// <summary>
	/// Box3D is tuned in meters, this is how many of our units it takes for one.
	/// </summary>
	internal const float UnitsPerMeter = 40;

	const int MinSubSteps = 4;

	static readonly System.Threading.Lock WorldLock = new();

	internal WorldId Id { get; private set; }
	GCHandle _handle;

	// By the index in Box3D's ids, so its threads can go from an id to our object without a lock
	Box3DBody[] _bodies = new Box3DBody[64];
	Box3DShape[] _shapes = new Box3DShape[64];
	Box3DJoint[] _joints = new Box3DJoint[16];

	/// <summary>
	/// Bodies with shapes that want to hear about contacts for as long as they last.
	/// </summary>
	internal readonly HashSet<Box3DBody> PersistBodies = [];

	readonly Box3DBody _worldBody;

	/// <summary>
	/// How many times this world has stepped.
	/// </summary>
	internal int StepCount { get; private set; }

	public Box3DWorld( bool useThreads = true )
	{
		IsTransient = true;

		b3SetLengthUnitsPerMeter( UnitsPerMeter );

		gravity = Vector3.Down * 850;

		var def = b3DefaultWorldDef();
		def.Gravity = gravity;
		def.EnableContinuous = 1;
		def.EnableSleep = 1;
		def.ContactHertz = 120;
		def.ContactDampingRatio = 10;
		def.ContactSpeed = 120;
		def.RestitutionThreshold = 40;
		def.HitEventThreshold = 40;
		def.MaximumLinearSpeed = 1000 * UnitsPerMeter;
		def.WorkerCount = useThreads ? (uint)Math.Clamp( Environment.ProcessorCount / 2, 1, 8 ) : 1;

		// They can be made on any thread, Box3D looks for a free one without a lock
		lock ( WorldLock )
			Id = b3CreateWorld( &def );

		if ( b3World_IsValid( Id ) == 0 )
			throw new InvalidOperationException( "Couldn't create a physics world, there are too many" );

		_handle = GCHandle.Alloc( this, GCHandleType.Weak );
		b3World_SetCustomFilterCallback( Id, (nint)(delegate* unmanaged[Cdecl]< ShapeId, ShapeId, nint, byte >)&FilterCallback, GCHandle.ToIntPtr( _handle ) );

		All.Add( this );

		_worldBody = (Box3DBody)CreateBodyInternal();
	}

	public override bool IsValid => Id.Index1 != 0;

	public override PhysicsBody Body => _worldBody.Owner;

	internal override PhysicsBodyInternal CreateBodyInternal() => CreateBodyInternal( new PhysicsBodySettings() );

	internal override PhysicsBodyInternal CreateBodyInternal( in PhysicsBodySettings settings )
	{
		if ( !IsValid )
			throw new InvalidOperationException( "The physics world has been deleted" );

		var body = new Box3DBody( this, settings );
		Register( ref _bodies, body.Id.Index1, body );
		RegisterBody( body );
		return body;
	}

	public override void Delete()
	{
		if ( !IsValid ) return;

		foreach ( var joint in _joints )
			joint?.Released();

		foreach ( var body in _bodies )
			body?.Released();

		lock ( WorldLock )
			b3DestroyWorld( Id );

		Id = default;

		// Box3D reads meshes and height fields in place, so they go after everything that used them
		foreach ( var shape in _shapes )
			shape?.Released();

		_bodies = [];
		_shapes = [];
		_joints = [];
		PersistBodies.Clear();
		_handle.Free();

		All.Remove( this );
	}

	static void Register<T>( ref T[] table, int index, T value )
	{
		if ( index >= table.Length )
			Array.Resize( ref table, Math.Max( table.Length * 2, index + 1 ) );

		table[index] = value;
	}

	internal void RegisterShape( Box3DShape shape ) => Register( ref _shapes, shape.Id.Index1, shape );
	internal void UnregisterShape( Box3DShape shape ) => _shapes[shape.Id.Index1] = null;
	internal void RegisterJoint( Box3DJoint joint ) => Register( ref _joints, joint.Id.Index1, joint );
	internal void UnregisterJoint( Box3DJoint joint ) => _joints[joint.Id.Index1] = null;
	internal void ReleaseBody( Box3DBody body ) => _bodies[body.Id.Index1] = null;

	/// <summary>
	/// The body an id belongs to, null when it has been removed.
	/// </summary>
	internal Box3DBody Find( BodyId id )
	{
		var body = (uint)id.Index1 < (uint)_bodies.Length ? _bodies[id.Index1] : null;
		return body is not null && body.Id.Generation == id.Generation ? body : null;
	}

	internal Box3DBody FindBody( int index ) => (uint)index < (uint)_bodies.Length ? _bodies[index] : null;

	/// <summary>
	/// The shape an id belongs to, null when it has been removed.
	/// </summary>
	internal Box3DShape Find( ShapeId id )
	{
		var shape = (uint)id.Index1 < (uint)_shapes.Length ? _shapes[id.Index1] : null;
		return shape is not null && shape.Id.Generation == id.Generation ? shape : null;
	}

	Box3DJoint Find( JointId id )
	{
		var joint = (uint)id.Index1 < (uint)_joints.Length ? _joints[id.Index1] : null;
		return joint is not null && joint.Id.Generation == id.Generation ? joint : null;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static byte FilterCallback( ShapeId a, ShapeId b, nint context )
	{
		try
		{
			if ( GCHandle.FromIntPtr( context ).Target is not Box3DWorld world ) return 1;
			if ( world.Find( a ) is not { } shapeA || world.Find( b ) is not { } shapeB ) return 1;

			return world.ShouldTouch( shapeA, shapeB ) ? (byte)1 : (byte)0;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Error in collision filter: {e.Message}" );
			return 1;
		}
	}

	// Called on Box3D's threads in the middle of a step
	bool ShouldTouch( Box3DShape a, Box3DShape b )
	{
		var rule = CollisionRules?.GetCollisionRule( a.Tokens, b.Tokens ) ?? CollisionRules.Result.Collide;

		if ( a.IsTrigger || b.IsTrigger )
		{
			// Things that can't move don't touch each other
			if ( a.Parent.IsStatic && b.Parent.IsStatic ) return false;

			return rule != CollisionRules.Result.Ignore;
		}

		return a.EnableSolidCollisions && b.EnableSolidCollisions && rule == CollisionRules.Result.Collide;
	}

	int _collisionRulesHash;
	CollisionTagBits _tagBits;

	internal override CollisionTagBits RuleTagBits => _tagBits;

	internal override void OnCollisionRulesChanged() => UpdateCollisionRules();

	void UpdateCollisionRules()
	{
		if ( CollisionRules is null || !IsValid ) return;

		var hash = CollisionRules.GetHashCode();
		var tagBits = CollisionRules.RuntimeTagBits;
		if ( _collisionRulesHash == hash && _tagBits == tagBits ) return;

		_collisionRulesHash = hash;
		_tagBits = tagBits;

		// Pairs are only judged when they first come near each other
		foreach ( var shape in _shapes )
			shape?.Refilter();
	}

	public override void Step( float delta, int subSteps )
	{
		CurrentTime += delta;
		Step( CurrentTime, delta, subSteps );
	}

	public override void Step( double worldTime, float delta, int subSteps )
	{
		using var cpu = CpuStep.Start();
		Assert.False( QueryOnly, "This physics world can't be stepped" );
		if ( !IsValid ) return;

		UpdateCollisionRules();

		base.Step( worldTime, delta, subSteps );
		StepCount++;

		b3World_Step( Id, delta, Math.Max( subSteps * SubSteps, MinSubSteps ) );

		using var cpuEvents = CpuEvents.Start();
		ProcessBodyEvents();
		ProcessJointEvents();
		ProcessContactEvents();
	}

	public override Vector3 Gravity
	{
		get => gravity;
		set
		{
			if ( !value.IsFinite || gravity == value ) return;

			gravity = value;
			if ( IsValid ) b3World_SetGravity( Id, gravity );
		}
	}

	public override bool SleepingEnabled
	{
		get => IsValid && b3World_IsSleepingEnabled( Id ) != 0;
		set { if ( IsValid ) b3World_EnableSleeping( Id, value ? (byte)1 : (byte)0 ); }
	}

	internal override float MaximumLinearSpeed
	{
		set { if ( IsValid ) b3World_SetMaximumLinearSpeed( Id, value ); }
	}

	public override PhysicsSimulationMode SimulationMode
	{
		get => IsValid && b3World_IsContinuousEnabled( Id ) != 0 ? PhysicsSimulationMode.Continuous : PhysicsSimulationMode.Discrete;
		set { if ( IsValid ) b3World_EnableContinuous( Id, value == PhysicsSimulationMode.Continuous ? (byte)1 : (byte)0 ); }
	}
}
