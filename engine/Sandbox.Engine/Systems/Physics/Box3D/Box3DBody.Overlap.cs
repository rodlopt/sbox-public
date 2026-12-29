using static Sandbox.Box3D;

namespace Sandbox;

unsafe partial class Box3DBody
{
	internal const int MaxHullPoints = 128;

	public override Vector3 FindClosestPoint( Vector3 vec )
	{
		_ = Live;
		if ( _shapes.Count == 0 ) return Position;

		return _shapes.Select( x => x.GetClosestPoint( vec ) ).MinBy( x => x.DistanceSquared( vec ) );
	}

	public override BBox GetBounds()
	{
		_ = Live;

		var bounds = new BBox { Mins = new Vector3( float.MaxValue ), Maxs = new Vector3( -float.MaxValue ) };
		foreach ( var shape in _shapes )
		{
			var box = shape.BuildBounds();
			bounds.Mins = Vector3.Min( bounds.Mins, box.Mins );
			bounds.Maxs = Vector3.Max( bounds.Maxs, box.Maxs );
		}

		return bounds;
	}

	/// <summary>
	/// Everything we're touching, until the world next changes.
	/// </summary>
	internal ReadOnlySpan<ContactData> ReadContacts( ref ContactData[] buffer )
	{
		var capacity = b3Body_GetContactCapacity( Live );
		if ( capacity <= 0 ) return default;

		if ( buffer is null || buffer.Length < capacity )
			buffer = new ContactData[Math.Max( capacity, 16 )];

		fixed ( ContactData* ptr = buffer )
			return buffer.AsSpan( 0, b3Body_GetContactData( Id, ptr, capacity ) );
	}

	internal override bool IsTouching( PhysicsBody body, bool triggersOnly )
	{
		if ( !IsValid || body?._body is not Box3DBody { IsValid: true } other ) return false;

		foreach ( var a in _shapes )
		{
			foreach ( var b in other._shapes )
			{
				if ( a.IsTouching( b.Owner, triggersOnly ) ) return true;
			}
		}

		return false;
	}

	internal override bool IsTouching( PhysicsShape shape, bool triggersOnly )
	{
		if ( !IsValid ) return false;

		foreach ( var own in _shapes )
		{
			if ( own.IsTouching( shape, triggersOnly ) ) return true;
		}

		return false;
	}

	public override bool CheckOverlap( PhysicsBody body ) => body.IsValid() && CheckOverlap( body, body.Transform );

	public override bool CheckOverlap( PhysicsBody body, Transform transform )
	{
		if ( !IsValid || body?._body is not Box3DBody { IsValid: true } other || !transform.IsValid ) return false;

		var toOther = transform.ToLocal( Transform );
		Span<Vector3> points = stackalloc Vector3[MaxHullPoints];

		foreach ( var a in _shapes )
		{
			foreach ( var b in other._shapes )
			{
				// One of them has to be convex
				var (convex, against, from, to) = a.TryGetPoints( points, out var count, out var radius )
					? (a, b, toOther, Transform.Zero)
					: (b, a, Transform.Zero, toOther);

				if ( convex == b && !b.TryGetPoints( points, out count, out radius ) ) continue;

				for ( var i = 0; i < count; i++ )
					points[i] = from.PointToWorld( points[i] );

				fixed ( Vector3* ptr = points )
				{
					var proxy = new ShapeProxy { Points = (Vec3*)ptr, Count = count, Radius = radius };
					if ( against.Overlaps( to, &proxy ) ) return true;
				}
			}
		}

		return false;
	}

	public override bool ComputePenetration( PhysicsBody body, out Vector3 direction, out float distance )
	{
		direction = default;
		distance = default;
		return body.IsValid() && ComputePenetration( body, body.Transform, out direction, out distance );
	}

	public override bool ComputePenetration( PhysicsBody body, Transform transform, out Vector3 direction, out float distance )
	{
		direction = default;
		distance = default;

		if ( !IsValid || body?._body is not Box3DBody { IsValid: true } other || !transform.IsValid ) return false;

		var toOther = transform.ToLocal( Transform );
		foreach ( var a in _shapes )
		{
			foreach ( var b in other._shapes )
			{
				var (normal, depth) = b.GetPenetration( a, toOther );
				if ( depth <= distance ) continue;

				distance = depth;
				direction = transform.Rotation * normal;
			}
		}

		return distance > 0;
	}
}
