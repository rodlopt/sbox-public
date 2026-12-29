namespace Sandbox;

partial class Box3DBody
{
	/// <summary>
	/// Fluids are measured with 40 units to a metre, bodies with <see cref="DensityScale"/>.
	/// </summary>
	const float FluidUnitsPerMeter = 40;

	// The same model as PhysicsBody2d.ApplyBuoyancy, so what floats in one world does in the other
	public override void ApplyBuoyancy( Plane plane, float fluidDensity, float linearDrag, float angularDrag, Vector3 fluidVelocity, Vector3 gravity, float dt )
	{
		const float LinearDragScale = 30;
		const float AngularDragScale = 15;
		const float RiseDragPerMeter = 0.5f;
		const float MinSubmerged = 0.4f;

		if ( !IsValid || _type != PhysicsBodyType.Dynamic || !(_mass > 0) || !(fluidDensity > 0) || !(dt > 0) ) return;
		if ( !plane.Normal.IsFinite || plane.Normal.LengthSquared < 0.000001f || !fluidVelocity.IsFinite || !gravity.IsFinite ) return;

		var transform = Transform;
		var surface = new Plane( transform.PointToLocal( plane.Position ), transform.Rotation.Inverse * plane.Normal.Normal );
		float volume = 0, submerged = 0;
		var center = Vector3.Zero;

		foreach ( var shape in _shapes )
		{
			if ( shape.IsTrigger ) continue;

			var (all, below, middle) = shape.GetVolume( surface );
			volume += all;
			submerged += below;
			center += middle * below;
		}

		if ( !(submerged > 0) ) return;

		center = transform.PointToWorld( center / submerged );
		var fraction = MathF.Min( submerged / volume, 1 );

		var linear = Math.Clamp( linearDrag * LinearDragScale * fraction * dt, 0, 1 );
		var angular = Math.Clamp( angularDrag * AngularDragScale * fraction * dt, 0, 1 );
		Velocity -= (Velocity - fluidVelocity) * linear;
		AngularVelocity -= AngularVelocity * angular;

		var displaced = MathF.Min( volume * fluidDensity / (FluidUnitsPerMeter * FluidUnitsPerMeter * FluidUnitsPerMeter), _mass / MinSubmerged );
		ApplyImpulseAt( center, gravity * (-displaced * fraction * EffectiveGravityScale * dt) );

		// Coming up is held back more the faster it goes, so it doesn't shoot out
		var up = -gravity.Normal;
		var rise = (Velocity - fluidVelocity).Dot( up );
		if ( rise > 0 )
			Velocity += up * (rise / (1 + RiseDragPerMeter / FluidUnitsPerMeter * fraction * rise * dt) - rise);
	}
}
