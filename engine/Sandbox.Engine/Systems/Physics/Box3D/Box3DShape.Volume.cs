namespace Sandbox;

unsafe partial class Box3DShape
{
	Vector3[] _volumePoints;
	uint[] _volumeTriangles;

	/// <summary>
	/// How big we are, how much of that is below a surface and where the middle of that part is, in the body's space.
	/// Nothing for a shape with no inside.
	/// </summary>
	internal (float Volume, float Below, Vector3 Center) GetVolume( in Plane surface )
	{
		if ( IsSphereShape ) return GetSphereVolume( surface, _geometry.Sphere.Center, _geometry.Sphere.Radius );
		if ( !IsHullShape && !IsCapsuleShape ) return default;

		if ( _volumePoints is null )
			Triangulate( out _volumePoints, out _volumeTriangles );

		// Add up what's between every triangle and a point, inside out ones take away. With that point on the surface
		// there's nothing between it and the cut, so nobody needs to know what that looks like.
		var origin = surface.Position;
		var normal = surface.Normal;
		float volume = 0, below = 0;
		var center = Vector3.Zero;

		Span<Vector3> corners = stackalloc Vector3[3];
		Span<Vector3> clipped = stackalloc Vector3[4];

		for ( var i = 0; i < _volumeTriangles.Length; i += 3 )
		{
			for ( var j = 0; j < 3; j++ )
				corners[j] = _volumePoints[_volumeTriangles[i + j]] - origin;

			volume += corners[0].Dot( corners[1].Cross( corners[2] ) );

			var count = 0;
			for ( var j = 0; j < 3; j++ )
			{
				var from = corners[j];
				var to = corners[(j + 1) % 3];
				float a = from.Dot( normal ), b = to.Dot( normal );

				if ( a <= 0 ) clipped[count++] = from;
				if ( (a < 0 && b > 0) || (a > 0 && b < 0) ) clipped[count++] = from + (to - from) * (a / (a - b));
			}

			for ( var j = 2; j < count; j++ )
			{
				var part = clipped[0].Dot( clipped[j - 1].Cross( clipped[j] ) );
				below += part;
				center += (clipped[0] + clipped[j - 1] + clipped[j]) * (part * 0.25f);
			}
		}

		if ( !(MathF.Abs( volume ) > 0) ) return default;

		center = below != 0 ? origin + center / below : default;
		return (MathF.Abs( volume ) / 6, Math.Clamp( below / volume, 0, 1 ) * MathF.Abs( volume ) / 6, center);
	}

	static (float, float, Vector3) GetSphereVolume( in Plane surface, Vector3 center, float radius )
	{
		var volume = 4f / 3f * MathF.PI * radius * radius * radius;
		var depth = Math.Clamp( radius - (center - surface.Position).Dot( surface.Normal ), 0, radius * 2 );
		if ( !(depth > 0) ) return (volume, 0, default);

		var below = MathF.PI * depth * depth * (3 * radius - depth) / 3;
		var offset = 3 * (2 * radius - depth) * (2 * radius - depth) / (4 * (3 * radius - depth));
		return (volume, below, center - surface.Normal * offset);
	}
}
