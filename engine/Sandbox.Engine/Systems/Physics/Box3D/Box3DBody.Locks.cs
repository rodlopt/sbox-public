using static Sandbox.Box3D;

namespace Sandbox;

partial class Box3DBody
{
	/// <summary>
	/// The axes of the world a body can't move along or turn about. The same bits as <see cref="PhysicsBodySettings.MotionLocks"/>.
	/// </summary>
	[Flags]
	enum AxisLocks : uint
	{
		X = 1 << 0,
		Y = 1 << 1,
		Z = 1 << 2,
		Pitch = 1 << 3,
		Yaw = 1 << 4,
		Roll = 1 << 5,

		Linear = X | Y | Z,
		Angular = Pitch | Yaw | Roll
	}

	AxisLocks _locks;

	public override PhysicsLock Locking
	{
		get => base.Locking;
		set
		{
			base.Locking = value;

			var settings = new PhysicsBodySettings();
			settings.SetLocks( value );
			SetLocks( (AxisLocks)settings.MotionLocks );
		}
	}

	void SetLocks( AxisLocks locks )
	{
		if ( _locks == locks ) return;

		_locks = locks;

		// Box3D has them in the order of the axes, and we roll about x
		var bits = (uint)(locks & AxisLocks.Linear);
		if ( (locks & AxisLocks.Roll) != 0 ) bits |= 1 << 3;
		if ( (locks & AxisLocks.Pitch) != 0 ) bits |= 1 << 4;
		if ( (locks & AxisLocks.Yaw) != 0 ) bits |= 1 << 5;

		b3Body_SetMotionLocks( Live, bits );
		b3Body_SetFixedRotation( Live, (locks & AxisLocks.Angular) == AxisLocks.Angular ? (byte)1 : (byte)0 );
	}
}
