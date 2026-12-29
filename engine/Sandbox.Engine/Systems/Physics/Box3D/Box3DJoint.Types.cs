using static Sandbox.Box3D;

namespace Sandbox.Physics;

// What only one kind of joint has
partial class Box3DJoint
{
	public override Vector3 Motor_LinearVelocity
	{
		get => IsValid ? b3MotorJoint_GetLinearVelocity( Id ) : default;
		set { if ( IsValid ) b3MotorJoint_SetLinearVelocity( Id, value ); }
	}

	public override Vector3 Motor_AngularVelocity
	{
		get => IsValid ? b3MotorJoint_GetAngularVelocity( Id ) : default;
		set { if ( IsValid ) b3MotorJoint_SetAngularVelocity( Id, value ); }
	}

	public override float Motor_MaxVelocityForce
	{
		get => IsValid ? b3MotorJoint_GetMaxVelocityForce( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetMaxVelocityForce( Id, value ); }
	}

	public override float Motor_MaxVelocityTorque
	{
		get => IsValid ? b3MotorJoint_GetMaxVelocityTorque( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetMaxVelocityTorque( Id, value ); }
	}

	public override float Motor_LinearHertz
	{
		get => IsValid ? b3MotorJoint_GetLinearHertz( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetLinearHertz( Id, value ); }
	}

	public override float Motor_LinearDampingRatio
	{
		get => IsValid ? b3MotorJoint_GetLinearDampingRatio( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetLinearDampingRatio( Id, value ); }
	}

	public override float Motor_AngularHertz
	{
		get => IsValid ? b3MotorJoint_GetAngularHertz( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetAngularHertz( Id, value ); }
	}

	public override float Motor_AngularDampingRatio
	{
		get => IsValid ? b3MotorJoint_GetAngularDampingRatio( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetAngularDampingRatio( Id, value ); }
	}

	public override float Motor_MaxSpringForce
	{
		get => IsValid ? b3MotorJoint_GetMaxSpringForce( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetMaxSpringForce( Id, value ); }
	}

	public override float Motor_MaxSpringTorque
	{
		get => IsValid ? b3MotorJoint_GetMaxSpringTorque( Id ) : 0;
		set { if ( IsValid ) b3MotorJoint_SetMaxSpringTorque( Id, value ); }
	}

	public override bool Wheel_EnableSuspension
	{
		get => IsValid && b3WheelJoint_IsSuspensionEnabled( Id ) != 0;
		set { if ( IsValid ) b3WheelJoint_EnableSuspension( Id, value ? (byte)1 : (byte)0 ); }
	}

	public override float Wheel_SuspensionHertz
	{
		get => IsValid ? b3WheelJoint_GetSuspensionHertz( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetSuspensionHertz( Id, value ); }
	}

	public override float Wheel_SuspensionDampingRatio
	{
		get => IsValid ? b3WheelJoint_GetSuspensionDampingRatio( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetSuspensionDampingRatio( Id, value ); }
	}

	public override bool Wheel_EnableSuspensionLimit
	{
		get => IsValid && b3WheelJoint_IsSuspensionLimitEnabled( Id ) != 0;
		set { if ( IsValid ) b3WheelJoint_EnableSuspensionLimit( Id, value ? (byte)1 : (byte)0 ); }
	}

	public override float Wheel_LowerSuspensionLimit => IsValid ? b3WheelJoint_GetLowerSuspensionLimit( Id ) : 0;
	public override float Wheel_UpperSuspensionLimit => IsValid ? b3WheelJoint_GetUpperSuspensionLimit( Id ) : 0;

	public override void Wheel_SetSuspensionLimits( float lower, float upper )
	{
		if ( IsValid ) b3WheelJoint_SetSuspensionLimits( Id, lower, upper );
	}

	public override bool Wheel_EnableSpinMotor
	{
		get => IsValid && b3WheelJoint_IsSpinMotorEnabled( Id ) != 0;
		set { if ( IsValid ) b3WheelJoint_EnableSpinMotor( Id, value ? (byte)1 : (byte)0 ); }
	}

	public override float Wheel_SpinMotorSpeed
	{
		get => IsValid ? b3WheelJoint_GetSpinMotorSpeed( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetSpinMotorSpeed( Id, value ); }
	}

	public override float Wheel_MaxSpinTorque
	{
		get => IsValid ? b3WheelJoint_GetMaxSpinTorque( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetMaxSpinTorque( Id, value ); }
	}

	public override bool Wheel_EnableSteering
	{
		get => IsValid && b3WheelJoint_IsSteeringEnabled( Id ) != 0;
		set { if ( IsValid ) b3WheelJoint_EnableSteering( Id, value ? (byte)1 : (byte)0 ); }
	}

	public override float Wheel_SteeringHertz
	{
		get => IsValid ? b3WheelJoint_GetSteeringHertz( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetSteeringHertz( Id, value ); }
	}

	public override float Wheel_SteeringDampingRatio
	{
		get => IsValid ? b3WheelJoint_GetSteeringDampingRatio( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetSteeringDampingRatio( Id, value ); }
	}

	public override float Wheel_MaxSteeringTorque
	{
		get => IsValid ? b3WheelJoint_GetMaxSteeringTorque( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetMaxSteeringTorque( Id, value ); }
	}

	public override bool Wheel_EnableSteeringLimit
	{
		get => IsValid && b3WheelJoint_IsSteeringLimitEnabled( Id ) != 0;
		set { if ( IsValid ) b3WheelJoint_EnableSteeringLimit( Id, value ? (byte)1 : (byte)0 ); }
	}

	public override float Wheel_LowerSteeringLimit => IsValid ? b3WheelJoint_GetLowerSteeringLimit( Id ) : 0;
	public override float Wheel_UpperSteeringLimit => IsValid ? b3WheelJoint_GetUpperSteeringLimit( Id ) : 0;

	public override void Wheel_SetSteeringLimits( float lower, float upper )
	{
		if ( IsValid ) b3WheelJoint_SetSteeringLimits( Id, lower, upper );
	}

	public override float Wheel_TargetSteeringAngle
	{
		get => IsValid ? b3WheelJoint_GetTargetSteeringAngle( Id ) : 0;
		set { if ( IsValid ) b3WheelJoint_SetTargetSteeringAngle( Id, value ); }
	}

	public override float Wheel_SpinSpeed => IsValid ? b3WheelJoint_GetSpinSpeed( Id ) : 0;
	public override float Wheel_SpinTorque => IsValid ? b3WheelJoint_GetSpinTorque( Id ) : 0;
	public override float Wheel_SteeringAngle => IsValid ? b3WheelJoint_GetSteeringAngle( Id ) : 0;
	public override float Wheel_SteeringTorque => IsValid ? b3WheelJoint_GetSteeringTorque( Id ) : 0;

	public override float Parallel_Hertz
	{
		get => IsValid ? b3ParallelJoint_GetSpringHertz( Id ) : 0;
		set { if ( IsValid ) b3ParallelJoint_SetSpringHertz( Id, value ); }
	}

	public override float Parallel_DampingRatio
	{
		get => IsValid ? b3ParallelJoint_GetSpringDampingRatio( Id ) : 0;
		set { if ( IsValid ) b3ParallelJoint_SetSpringDampingRatio( Id, value ); }
	}

	public override float Parallel_MaxTorque
	{
		get => IsValid ? b3ParallelJoint_GetMaxTorque( Id ) : 0;
		set { if ( IsValid ) b3ParallelJoint_SetMaxTorque( Id, value ); }
	}
}
