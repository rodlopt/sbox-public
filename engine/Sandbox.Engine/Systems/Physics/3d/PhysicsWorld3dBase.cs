namespace Sandbox;

/// <summary>
/// What a scene needs from a 3D physics world, whichever library simulates it: engine2 in <see cref="PhysicsWorld3d"/>,
/// the public Box3D in <see cref="Box3DWorld"/>.
/// </summary>
internal abstract class PhysicsWorld3dBase : PhysicsWorldInternal
{
	/// <summary>
	/// Simulate with the public Box3D. There's no engine2 on Android, elsewhere SBOX_BOX3D=1 turns it on.
	/// </summary>
	internal static readonly bool UseBox3D = OperatingSystem.IsAndroid() || Environment.GetEnvironmentVariable( "SBOX_BOX3D" ) == "1";

	internal static PhysicsWorld3dBase Create( bool useThreadPool = true, bool anyThread = false, bool queryOnly = false )
	{
		if ( UseBox3D )
			return new Box3DWorld( useThreadPool && !queryOnly ) { AnyThread = anyThread, QueryOnly = queryOnly };

		return new PhysicsWorld3d( useThreadPool ) { AnyThread = anyThread, QueryOnly = queryOnly };
	}

	internal Action<Collision> OnIntersectionStart { get; set; }
	internal Action<Collision> OnIntersectionHit { get; set; }
	internal Action<CollisionStop> OnIntersectionEnd { get; set; }
	internal Action<Collision> OnIntersectionUpdate { get; set; }
	internal Action<PhysicsBody> OnBodyOutOfBounds { get; set; }
	internal Action<PhysicsBody> OnBodyFellAsleep { get; set; }
}
