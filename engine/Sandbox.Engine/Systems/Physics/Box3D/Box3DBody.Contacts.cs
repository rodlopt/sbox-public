using static Sandbox.Box3D;

namespace Sandbox;

unsafe partial class Box3DBody
{
	static readonly ProfileScope CpuCollisionSounds = new( "Box3D.CollisionSounds" );

	internal override void OnActive( in Transform transform, in Vector3 linearVelocity, in Vector3 angularVelocity, bool fellAsleep, bool wentOutOfBounds )
	{
		base.OnActive( transform, linearVelocity, angularVelocity, fellAsleep, wentOutOfBounds );

		if ( fellAsleep || wentOutOfBounds || !IsValid || _type != PhysicsBodyType.Dynamic ) return;

		using var cpu = CpuCollisionSounds.Start();
		CollisionSoundSystem.Get( World.Scene )?.OnBodyActive( this, linearVelocity, angularVelocity );
	}

	internal override PhysicsBody GetScrapeBody( in PhysicsBody3d.ScrapeContact contact ) => _world.FindBody( contact.OtherBodyIndex )?.Owner;

	internal override int GetScrapeContacts( Span<PhysicsBody3d.ScrapeContact> buffer )
	{
		if ( !IsValid || buffer.IsEmpty || !(World.CurrentDelta > 0) ) return 0;

		var count = 0;
		var center = MassCenter;

		foreach ( ref readonly var contact in ReadContacts( ref _world.ContactBuffer ) )
		{
			if ( _world.Find( contact.ShapeIdA ) is not { } a || _world.Find( contact.ShapeIdB ) is not { } b ) continue;

			var isA = a.Parent == this;
			var (self, other) = isA ? (a, b) : (b, a);
			var origin = isA ? center : a.Parent.MassCenter;

			foreach ( ref readonly var manifold in new ReadOnlySpan<Manifold>( contact.Manifolds, contact.ManifoldCount ) )
			{
				if ( manifold.PointCount == 0 ) continue;
				if ( count == buffer.Length ) return count;

				buffer[count++] = new()
				{
					OtherBodyIndex = other.Parent.Id.Index1,
					Point = origin + (Vector3)manifold.Points[0].AnchorA,
					Normal = manifold.Normal,
					FrictionForce = ((Vector3)manifold.FrictionImpulse).Length / World.CurrentDelta,
					SelfSurfaceIndex = self.Surface?.Index ?? -1,
					OtherSurfaceIndex = other.Surface?.Index ?? -1,
					SurfaceVelocity = other.Parent.Rotation * other.SurfaceVelocity
				};
			}
		}

		return count;
	}
}
