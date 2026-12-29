using Sandbox.Physics;
using static Sandbox.Box3D;

namespace Sandbox;

unsafe partial class Box3DWorld
{
	/// <summary>
	/// Fill in what every joint has.
	/// </summary>
	static void Connect( ref JointDef def, PhysicsBody a, PhysicsBody b, Transform frameA, Transform frameB )
	{
		def.BodyIdA = ((Box3DBody)a._body).Id;
		def.BodyIdB = ((Box3DBody)b._body).Id;
		def.LocalFrameA = frameA;
		def.LocalFrameB = frameB;
	}

	Box3DJoint Add( JointId id, PhysicsBody a, PhysicsBody b )
	{
		if ( id.Index1 == 0 ) throw new InvalidOperationException( "Couldn't create a physics joint" );
		return new Box3DJoint( this, id, (Box3DBody)a._body, (Box3DBody)b._body );
	}

	internal override Physics.FixedJoint CreateWeldJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultWeldJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateWeldJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.SpringJoint CreateSpringJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultDistanceJointDef();
		def.EnableSpring = 1;
		def.EnableLimit = 1;
		def.Hertz = 0;
		def.DampingRatio = 0;
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateDistanceJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.HingeJoint CreateRevoluteJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultRevoluteJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateRevoluteJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.SliderJoint CreatePrismaticJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultPrismaticJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreatePrismaticJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.BallSocketJoint CreateSphericalJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultSphericalJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateSphericalJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.ControlJoint CreateMotorJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultMotorJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateMotorJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.WheelJoint CreateWheelJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultWheelJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateWheelJoint( Id, &def ), body1, body2 ) );
	}

	internal override Physics.UprightJoint CreateParallelJoint( PhysicsBody body1, PhysicsBody body2, Transform localFrame1, Transform localFrame2 )
	{
		var def = b3DefaultParallelJointDef();
		Connect( ref def.Base, body1, body2, localFrame1, localFrame2 );
		return new( Add( b3CreateParallelJoint( Id, &def ), body1, body2 ) );
	}

	internal override PhysicsJoint CreateFilterJoint( PhysicsBody body1, PhysicsBody body2 )
	{
		var def = b3DefaultFilterJointDef();
		Connect( ref def.Base, body1, body2, Transform.Zero, Transform.Zero );
		return new( Add( b3CreateFilterJoint( Id, &def ), body1, body2 ) );
	}
}
