using static Sandbox.Box3D;

namespace Sandbox.Physics;

/// <summary>
/// A joint in a <see cref="Box3DWorld"/>.
/// </summary>
internal sealed unsafe partial class Box3DJoint : PhysicsJointInternal
{
	readonly Box3DBody _bodyA;
	readonly Box3DBody _bodyB;
	readonly JointType _type;

	/// <summary>
	/// Who we are in Box3D, empty once we've been removed.
	/// </summary>
	internal JointId Id { get; private set; }

	JointId Live => IsValid ? Id : throw new InvalidOperationException( "The physics joint has been removed" );

	public override bool IsValid => Id.Index1 != 0;

	internal Box3DJoint( Box3DWorld world, JointId id, Box3DBody a, Box3DBody b )
	{
		World = world;
		Id = id;
		_type = b3Joint_GetType( id );
		_bodyA = a;
		_bodyB = b;

		a.OwnJoints.Add( this );
		b.OwnJoints.Add( this );
		world.RegisterJoint( this );
	}

	internal override PhysicsJointType JointType => _type switch
	{
		Box3D.JointType.Weld => PhysicsJointType.WELD_JOINT,
		Box3D.JointType.Distance => PhysicsJointType.SPRING,
		Box3D.JointType.Revolute => PhysicsJointType.REVOLUTE_JOINT,
		Box3D.JointType.Prismatic => PhysicsJointType.PRISMATIC_JOINT,
		Box3D.JointType.Spherical => PhysicsJointType.SPHERICAL_JOINT,
		Box3D.JointType.Motor => PhysicsJointType.MOUSE_JOINT,
		Box3D.JointType.Wheel => PhysicsJointType.WHEEL_JOINT,
		Box3D.JointType.Parallel => PhysicsJointType.PARALLEL_JOINT,
		Box3D.JointType.Filter => PhysicsJointType.FILTER_JOINT,
		_ => PhysicsJointType.NULL_JOINT
	};

	public override PhysicsBody Body1 => IsValid ? _bodyA.Owner : null;
	public override PhysicsBody Body2 => IsValid ? _bodyB.Owner : null;

	public override void Remove()
	{
		if ( !IsValid ) return;

		var id = Id;
		Released();
		b3DestroyJoint( id, 1 );
	}

	/// <summary>
	/// Forget about Box3D, our joint there is gone or about to be.
	/// </summary>
	internal void Released()
	{
		if ( !IsValid ) return;

		((Box3DWorld)World).UnregisterJoint( this );
		_bodyA.OwnJoints.Remove( this );
		_bodyB.OwnJoints.Remove( this );
		World = null;
		Id = default;
	}

	static void Split( Transform frame, out Vector3 position, out Rotation rotation )
	{
		position = frame.Position;
		rotation = frame.Rotation;
	}

	public override void GetLocalFrameA( out Vector3 position, out Rotation rotation ) => Split( b3Joint_GetLocalFrameA( Live ), out position, out rotation );
	public override void GetLocalFrameB( out Vector3 position, out Rotation rotation ) => Split( b3Joint_GetLocalFrameB( Live ), out position, out rotation );

	public override void SetLocalFrameA( Vector3 position, Rotation rotation )
	{
		if ( position.IsFinite && rotation.IsFinite ) b3Joint_SetLocalFrameA( Live, new Transform( position, rotation ) );
	}

	public override void SetLocalFrameB( Vector3 position, Rotation rotation )
	{
		if ( position.IsFinite && rotation.IsFinite ) b3Joint_SetLocalFrameB( Live, new Transform( position, rotation ) );
	}

	public override bool Collisions
	{
		get => b3Joint_GetCollideConnected( Live ) != 0;
		set => b3Joint_SetCollideConnected( Live, value ? (byte)1 : (byte)0 );
	}

	public override float Strength
	{
		get => b3Joint_GetForceThreshold( Live );
		set => b3Joint_SetForceThreshold( Live, value > 0 ? MathF.Min( value, float.MaxValue ) : float.MaxValue );
	}

	public override float AngularStrength
	{
		get => b3Joint_GetTorqueThreshold( Live );
		set => b3Joint_SetTorqueThreshold( Live, value > 0 ? MathF.Min( value, float.MaxValue ) : float.MaxValue );
	}

	internal override float LinearImpulse => ((Vector3)b3Joint_GetConstraintForce( Live )).Length;
	internal override float AngularImpulse => ((Vector3)b3Joint_GetConstraintTorque( Live )).Length;

	internal override void WakeBodies()
	{
		if ( IsValid ) b3Joint_WakeBodies( Id );
	}

	public override PhysicsSpring SpringLinear
	{
		get => _type switch
		{
			Box3D.JointType.Weld => new PhysicsSpring( b3WeldJoint_GetLinearHertz( Live ), b3WeldJoint_GetLinearDampingRatio( Live ), 0 ),
			Box3D.JointType.Distance => new PhysicsSpring( b3DistanceJoint_GetSpringHertz( Live ), b3DistanceJoint_GetSpringDampingRatio( Live ), b3DistanceJoint_GetLength( Live ) ),
			_ => default
		};
		set
		{
			var id = Live;
			if ( _type == Box3D.JointType.Weld )
			{
				b3WeldJoint_SetLinearHertz( id, value.Frequency );
				b3WeldJoint_SetLinearDampingRatio( id, value.Damping );
			}
			else if ( _type == Box3D.JointType.Distance )
			{
				b3DistanceJoint_SetLength( id, value.Maximum );
				b3DistanceJoint_EnableSpring( id, 1 );
				b3DistanceJoint_SetSpringHertz( id, value.Frequency );
				b3DistanceJoint_SetSpringDampingRatio( id, value.Damping );
			}
		}
	}

	public override PhysicsSpring SpringAngular
	{
		get => _type == Box3D.JointType.Weld ? new PhysicsSpring( b3WeldJoint_GetAngularHertz( Live ), b3WeldJoint_GetAngularDampingRatio( Live ), 0 ) : default;
		set
		{
			var id = Live;
			if ( _type != Box3D.JointType.Weld ) return;

			b3WeldJoint_SetAngularHertz( id, value.Frequency );
			b3WeldJoint_SetAngularDampingRatio( id, value.Damping );
		}
	}

	public override float MinLength
	{
		get => _type switch
		{
			Box3D.JointType.Distance => b3DistanceJoint_GetMinLength( Live ),
			Box3D.JointType.Revolute => b3RevoluteJoint_GetLowerLimit( Live ),
			Box3D.JointType.Prismatic => b3PrismaticJoint_GetLowerLimit( Live ),
			_ => 0
		};
		set => SetLengths( value, MaxLength );
	}

	public override float MaxLength
	{
		get => _type switch
		{
			Box3D.JointType.Distance => b3DistanceJoint_GetMaxLength( Live ),
			Box3D.JointType.Revolute => b3RevoluteJoint_GetUpperLimit( Live ),
			Box3D.JointType.Prismatic => b3PrismaticJoint_GetUpperLimit( Live ),
			_ => 0
		};
		set => SetLengths( MinLength, value );
	}

	void SetLengths( float min, float max )
	{
		var id = Live;
		if ( !float.IsFinite( min ) || !float.IsFinite( max ) ) return;

		switch ( _type )
		{
			case Box3D.JointType.Distance:
				b3DistanceJoint_EnableLimit( id, 1 );
				b3DistanceJoint_SetLengthRange( id, min, max );
				break;

			case Box3D.JointType.Revolute:
				SetHingeLimits( min, max );
				b3RevoluteJoint_EnableLimit( id, max > min ? (byte)1 : (byte)0 );
				break;

			case Box3D.JointType.Prismatic:
				b3PrismaticJoint_EnableLimit( id, 1 );
				b3PrismaticJoint_SetLimits( id, MathF.Min( min, max ), MathF.Max( min, max ) );
				break;
		}
	}

	void SetHingeLimits( float min, float max ) => b3RevoluteJoint_SetLimits( Live, Math.Clamp( min, -MathF.PI, MathF.PI ), Math.Clamp( max, -MathF.PI, MathF.PI ) );

	(float Min, float Max) SpringForce
	{
		get
		{
			float min = 0, max = 0;
			if ( _type == Box3D.JointType.Distance ) b3DistanceJoint_GetSpringForceRange( Live, &min, &max );
			return (min, max);
		}
		set
		{
			if ( _type == Box3D.JointType.Distance ) b3DistanceJoint_SetSpringForceRange( Live, value.Min, value.Max );
		}
	}

	public override float MinForce { get => SpringForce.Min; set => SpringForce = (value, SpringForce.Max); }
	public override float MaxForce { get => SpringForce.Max; set => SpringForce = (SpringForce.Min, value); }

	public override float Friction
	{
		set
		{
			_ = Live;
			if ( !float.IsFinite( value ) ) return;

			// A motor that tries not to move, as strong as it takes to hold this much of the body's weight
			var force = MathF.Max( value, 0 ) * _bodyB.Mass * World.Gravity.Length * _bodyB.GravityScale;
			if ( _type == Box3D.JointType.Prismatic )
			{
				SetLinearMotor( 0, force );
				return;
			}

			GetLocalFrameB( out var position, out _ );
			var inertia = _bodyB.Inertia;
			var size = _bodyB.Mass > 0 ? MathF.Sqrt( MathF.Max( inertia.x, MathF.Max( inertia.y, inertia.z ) ) / _bodyB.Mass ) : 0;
			var torque = force * MathF.Max( size, position.Distance( _bodyB.LocalMassCenter ) );

			if ( _type == Box3D.JointType.Revolute ) SetAngularMotor( 0, torque );
			else SetMotorVelocity( default, torque );
		}
	}

	public override float Angle => _type == Box3D.JointType.Revolute && IsValid ? b3RevoluteJoint_GetAngle( Id ) : 0;

	public override void SetSwingLimit( float angleDegrees )
	{
		if ( _type == Box3D.JointType.Spherical ) b3SphericalJoint_SetConeLimit( Live, Math.Clamp( angleDegrees.DegreeToRadian(), 0, MathF.PI ) );
	}

	public override void SetSwingLimitEnabled( bool enabled )
	{
		if ( _type == Box3D.JointType.Spherical ) b3SphericalJoint_EnableConeLimit( Live, enabled ? (byte)1 : (byte)0 );
	}

	public override void SetTwistLimits( float minDegrees, float maxDegrees )
	{
		var min = MathF.Min( minDegrees, maxDegrees ).DegreeToRadian();
		var max = MathF.Max( minDegrees, maxDegrees ).DegreeToRadian();

		if ( _type == Box3D.JointType.Revolute ) SetHingeLimits( min, max );
		else if ( _type == Box3D.JointType.Spherical ) b3SphericalJoint_SetTwistLimits( Live, Math.Clamp( min, -MathF.PI, MathF.PI ), Math.Clamp( max, -MathF.PI, MathF.PI ) );
	}

	public override void SetTwistLimitEnabled( bool enabled )
	{
		if ( _type == Box3D.JointType.Revolute ) b3RevoluteJoint_EnableLimit( Live, enabled ? (byte)1 : (byte)0 );
		else if ( _type == Box3D.JointType.Spherical ) b3SphericalJoint_EnableTwistLimit( Live, enabled ? (byte)1 : (byte)0 );
	}

	public override void SetLinearLimits( float min, float max )
	{
		if ( _type == Box3D.JointType.Prismatic ) b3PrismaticJoint_SetLimits( Live, MathF.Min( min, max ), MathF.Max( min, max ) );
	}

	public override void SetLinearLimitEnabled( bool enabled )
	{
		if ( _type == Box3D.JointType.Prismatic ) b3PrismaticJoint_EnableLimit( Live, enabled ? (byte)1 : (byte)0 );
	}

	public override void SetAngularSpring( Vector3 parameters )
	{
		if ( _type != Box3D.JointType.Revolute ) return;

		var id = Live;
		b3RevoluteJoint_EnableMotor( id, 0 );
		b3RevoluteJoint_EnableSpring( id, 1 );
		b3RevoluteJoint_SetTargetAngle( id, parameters.x );
		b3RevoluteJoint_SetSpringHertz( id, parameters.y );
		b3RevoluteJoint_SetSpringDampingRatio( id, parameters.z );
	}

	public override void SetAngularMotor( float targetVelocity, float maxTorque )
	{
		if ( _type != Box3D.JointType.Revolute ) return;

		var id = Live;
		b3RevoluteJoint_EnableSpring( id, 0 );
		b3RevoluteJoint_EnableMotor( id, 1 );
		b3RevoluteJoint_SetMotorSpeed( id, targetVelocity );
		b3RevoluteJoint_SetMaxMotorTorque( id, maxTorque );
	}

	public override void SetLinearMotor( float targetVelocity, float maxForce )
	{
		if ( _type != Box3D.JointType.Prismatic ) return;

		var id = Live;
		b3PrismaticJoint_EnableSpring( id, 0 );
		b3PrismaticJoint_EnableMotor( id, 1 );
		b3PrismaticJoint_SetMotorSpeed( id, targetVelocity );
		b3PrismaticJoint_SetMaxMotorForce( id, maxForce );
	}

	public override void SetLinearSpring( Vector3 parameters )
	{
		if ( _type != Box3D.JointType.Prismatic ) return;

		var id = Live;
		b3PrismaticJoint_EnableMotor( id, 0 );
		b3PrismaticJoint_EnableSpring( id, 1 );
		b3PrismaticJoint_SetSpringHertz( id, parameters.x );
		b3PrismaticJoint_SetSpringDampingRatio( id, parameters.y );
		b3PrismaticJoint_SetTargetTranslation( id, parameters.z );
	}

	public override void SetTargetRotation( Rotation rotation, float hertz, float damping )
	{
		if ( _type != Box3D.JointType.Spherical || !rotation.IsFinite ) return;

		var id = Live;
		b3SphericalJoint_EnableMotor( id, 0 );
		b3SphericalJoint_EnableSpring( id, 1 );
		b3SphericalJoint_SetTargetRotation( id, rotation );
		b3SphericalJoint_SetSpringHertz( id, hertz );
		b3SphericalJoint_SetSpringDampingRatio( id, damping );
	}

	public override void SetMotorVelocity( Vector3 velocity, float maxTorque )
	{
		if ( _type != Box3D.JointType.Spherical || !velocity.IsFinite ) return;

		var id = Live;
		b3SphericalJoint_EnableSpring( id, 0 );
		b3SphericalJoint_EnableMotor( id, 1 );
		b3SphericalJoint_SetMotorVelocity( id, velocity );
		b3SphericalJoint_SetMaxMotorTorque( id, maxTorque );
	}
}
