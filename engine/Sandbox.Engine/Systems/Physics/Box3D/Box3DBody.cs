using static Sandbox.Box3D;

namespace Sandbox;

/// <summary>
/// A body in a <see cref="Box3DWorld"/>.
/// </summary>
internal sealed unsafe partial class Box3DBody : PhysicsBodyInternal
{
	readonly Box3DWorld _world;

	internal readonly List<Physics.Box3DJoint> OwnJoints = [];

	/// <summary>
	/// Who we are in Box3D, empty once we've been removed.
	/// </summary>
	internal BodyId Id { get; private set; }

	/// <summary>
	/// Box3D doesn't check ids it's given, using a body that's gone would crash.
	/// </summary>
	BodyId Live => IsValid ? Id : throw new InvalidOperationException( "The physics body has been removed" );

	public override bool IsValid => Id.Index1 != 0;

	internal Box3DBody( Box3DWorld world, in PhysicsBodySettings settings )
	{
		_world = world;
		World = world;

		_type = settings.BodyType;
		_gravityScale = settings.GravityScale;
		_gravityEnabled = settings.Flags.HasFlag( PhysicsBodyCreationFlags.Gravity );
		_massOverride = settings.Mass;
		_inertiaScale = settings.InertiaScale;
		_centerOverride = settings.MassCenter;
		_overrideCenter = settings.Flags.HasFlag( PhysicsBodyCreationFlags.OverrideMassCenter );

		var def = b3DefaultBodyDef();
		def.Type = ToBox3D( _type );
		def.Position = settings.Position;
		def.Rotation = settings.Rotation;
		def.LinearVelocity = settings.Velocity;
		def.AngularVelocity = settings.AngularVelocity;
		def.LinearDamping = settings.LinearDamping;
		def.AngularDamping = settings.AngularDamping;
		def.GravityScale = _gravityEnabled ? _gravityScale : 0;
		def.SleepThreshold = settings.SleepThreshold;
		def.EnableSleep = settings.Flags.HasFlag( PhysicsBodyCreationFlags.AutoSleep ) ? (byte)1 : (byte)0;
		def.IsAwake = settings.Flags.HasFlag( PhysicsBodyCreationFlags.Awake ) ? (byte)1 : (byte)0;
		def.IsBullet = settings.Flags.HasFlag( PhysicsBodyCreationFlags.Bullet ) ? (byte)1 : (byte)0;
		def.AllowFastRotation = 0;
		Id = b3CreateBody( world.Id, &def );

		if ( settings.MotionLocks != 0 )
			SetLocks( (AxisLocks)settings.MotionLocks );
	}

	static BodyType ToBox3D( PhysicsBodyType type ) => type switch
	{
		PhysicsBodyType.Dynamic => Box3D.BodyType.Dynamic,
		PhysicsBodyType.Keyframed => Box3D.BodyType.Kinematic,
		_ => Box3D.BodyType.Static
	};

	/// <summary>
	/// Read from Box3D's threads while it steps, when nothing can change it.
	/// </summary>
	internal bool IsStatic => _type == PhysicsBodyType.Static;

	internal bool IsAwake => IsValid && b3Body_IsAwake( Id ) != 0;

	public override void Remove()
	{
		if ( !IsValid ) return;

		var world = _world;
		var id = Id;

		foreach ( var joint in OwnJoints.ToArray() )
			joint.Released();

		base.Remove();

		// Box3D reads meshes and height fields in place, so they go after everything that used them
		var shapes = _shapes.ToArray();
		foreach ( var shape in shapes )
			world.UnregisterShape( shape );

		world.ReleaseBody( this );
		Released();
		b3DestroyBody( id );

		foreach ( var shape in shapes )
			shape.Released();
	}

	/// <summary>
	/// Forget about Box3D, our body there is gone or about to be.
	/// </summary>
	internal void Released()
	{
		_world.PersistBodies.Remove( this );
		_shapes.Clear();
		Id = default;
	}

	public override Vector3 Position
	{
		get => b3Body_GetPosition( Live );
		set
		{
			if ( !value.IsFinite ) return;

			SetTransform( new Transform( value, Rotation ) );
			Dirty();
		}
	}

	public override Rotation Rotation
	{
		get => b3Body_GetRotation( Live );
		set
		{
			if ( !value.IsFinite ) return;

			SetTransform( new Transform( Position, value ) );
			Dirty();
		}
	}

	public override Transform Transform
	{
		get => b3Body_GetTransform( Live );
		set
		{
			var tx = value.WithScale( 1 );
			if ( !tx.IsValid || tx.AlmostEqual( Transform ) )
				return;

			SetTransform( tx );
			Dirty();
		}
	}

	void SetTransform( in Transform tx )
	{
		b3Body_SetTransform( Live, tx.Position, tx.Rotation );
	}

	public override void Move( Transform tx, float delta )
	{
		if ( !tx.IsValid || !float.IsFinite( delta ) ) return;

		if ( UseController )
		{
			b3Body_SetTargetTransform( Live, tx, delta, 1 );
			return;
		}

		var changed = !tx.AlmostEqual( Transform );
		SetTransform( tx );
		if ( changed ) Dirty();
	}

	public override Vector3 Velocity
	{
		get => b3Body_GetLinearVelocity( Live );
		set
		{
			if ( !value.IsFinite ) return;

			b3Body_SetLinearVelocity( Live, value );
			Dirty();
		}
	}

	public override Vector3 AngularVelocity
	{
		get => b3Body_GetAngularVelocity( Live );
		set
		{
			if ( !value.IsFinite ) return;

			b3Body_SetAngularVelocity( Live, value );
			Dirty();
		}
	}

	public override Vector3 GetVelocityAtPoint( Vector3 point ) => b3Body_GetWorldPointVelocity( Live, point );

	bool _gravityEnabled;
	float _gravityScale;

	public override bool GravityEnabled
	{
		get => _gravityEnabled;
		set
		{
			if ( _gravityEnabled == value ) return;
			_gravityEnabled = value;
			ApplyGravityScale();
		}
	}

	public override float GravityScale
	{
		get => _gravityScale;
		set
		{
			if ( !float.IsFinite( value ) ) return;
			_gravityScale = value * DefaultGravityScale;
			ApplyGravityScale();
		}
	}

	internal float EffectiveGravityScale => _gravityEnabled ? _gravityScale : 0;

	void ApplyGravityScale() => b3Body_SetGravityScale( Live, EffectiveGravityScale );

	PhysicsBodyType _type;

	public override PhysicsBodyType BodyType
	{
		get => _type;
		set
		{
			if ( _type == value ) return;

			// Box3D can't move height fields, and locks up its world when it's asked to
			if ( value != PhysicsBodyType.Static && _shapes.Any( x => x.IsHeightfieldShape ) )
			{
				Log.Warning( "A physics body with a heightfield has to stay static" );
				return;
			}

			b3Body_SetType( Live, ToBox3D( value ) );
			_type = value;

			UpdateMass();
			Dirty();
		}
	}

	public override bool AutoSleep { set => b3Body_EnableSleep( Live, value ? (byte)1 : (byte)0 ); }

	public override float SleepThreshold
	{
		get => b3Body_GetSleepThreshold( Live );
		set { if ( float.IsFinite( value ) ) b3Body_SetSleepThreshold( Live, value ); }
	}

	public override bool Sleeping
	{
		get => b3Body_IsAwake( Live ) == 0;
		set => b3Body_SetAwake( Live, value ? (byte)0 : (byte)1 );
	}

	public override bool Enabled
	{
		get => b3Body_IsEnabled( Live ) != 0;
		set
		{
			if ( !IsValid ) return;

			if ( value ) b3Body_Enable( Id );
			else b3Body_Disable( Id );

			Dirty();
		}
	}

	public override float LinearDamping
	{
		get => b3Body_GetLinearDamping( Live );
		set { if ( float.IsFinite( value ) ) b3Body_SetLinearDamping( Live, MathF.Max( value, 0 ) ); }
	}

	public override float AngularDamping
	{
		get => b3Body_GetAngularDamping( Live );
		set { if ( float.IsFinite( value ) ) b3Body_SetAngularDamping( Live, MathF.Max( value, 0 ) ); }
	}

	internal override bool ContactRecycling { set => b3Body_EnableContactRecycling( Live, value ? (byte)1 : (byte)0 ); }

	public override bool EnhancedCcd { set => b3Body_SetBullet( Live, value ? (byte)1 : (byte)0 ); }

	// Box3D adds forces up until the next step and has no way to take them back, so we keep count
	Vector3 _force, _torque;
	int _forceStep = -1;

	void AddForce( Vector3 force, Vector3 torque )
	{
		if ( _forceStep != _world.StepCount )
		{
			_forceStep = _world.StepCount;
			_force = _torque = default;
		}

		_force += force;
		_torque += torque;
	}

	public override void ApplyForce( Vector3 force )
	{
		if ( !force.IsFinite ) return;

		b3Body_ApplyForceToCenter( Live, force, 1 );
		AddForce( force, default );
	}

	public override void ApplyForceAt( Vector3 position, Vector3 force )
	{
		if ( !force.IsFinite || !position.IsFinite ) return;

		b3Body_ApplyForce( Live, force, position, 1 );
		AddForce( force, Vector3.Cross( position - MassCenter, force ) );
	}

	public override void ApplyTorque( Vector3 force )
	{
		if ( !force.IsFinite ) return;

		b3Body_ApplyTorque( Live, force, 1 );
		AddForce( default, force );
	}

	public override void ClearForces()
	{
		if ( _forceStep != _world.StepCount || !IsAwake ) return;

		b3Body_ApplyForceToCenter( Live, -_force, 0 );
		_force = default;
	}

	public override void ClearTorque()
	{
		if ( _forceStep != _world.StepCount || !IsAwake ) return;

		b3Body_ApplyTorque( Live, -_torque, 0 );
		_torque = default;
	}

	public override void ApplyImpulse( Vector3 impulse )
	{
		if ( !impulse.IsFinite ) return;

		b3Body_ApplyLinearImpulseToCenter( Live, impulse, 1 );
	}

	public override void ApplyImpulseAt( Vector3 position, Vector3 velocity )
	{
		if ( !velocity.IsFinite || !position.IsFinite ) return;

		b3Body_ApplyLinearImpulse( Live, velocity, position, 1 );
	}

	public override void ApplyAngularImpulse( Vector3 impulse )
	{
		if ( !impulse.IsFinite ) return;

		b3Body_ApplyAngularImpulse( Live, impulse, 1 );
	}
}
