using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Sandbox.Box3D;

namespace Sandbox;

/// <summary>
/// Something convex that moves in a straight line, in the world's space.
/// </summary>
unsafe struct Box3DSweep
{
	/// <summary>
	/// How far from what it hits a shape stops, so the next trace can start from there.
	/// </summary>
	public const float SurfaceGap = 0.03125f;

	/// <summary>
	/// Its points, from <see cref="Start"/>.
	/// </summary>
	public Vector3* Points;
	public int Count;
	public float Radius;

	public Vector3 Start;
	public Vector3 Direction;
	public float Length;
}

struct Box3DSweepHit
{
	/// <summary>
	/// How far it got, or how far it may go when nothing has been hit yet.
	/// </summary>
	public float Distance;
	public bool Hit;
	public bool StartedSolid;
	public Vector3 Point;
	public Vector3 Normal;
	public int Triangle;
	public ulong Material;
}

unsafe partial class Box3DShape
{
	/// <summary>
	/// Everything a sweep needs in our own space, where nothing is far from the origin.
	/// </summary>
	struct LocalSweep
	{
		public Box3DSweep Sweep;
		public Vector3 Start;
		public Vector3 Direction;
		public Rotation Rotation;
		public Vector3 Center;
		public Box3DSweepHit Best;

		/// <summary>
		/// Move as far as we can towards something convex, a bit further each time until we're <see cref="Box3DSweep.SurfaceGap"/> away.
		/// </summary>
		public void Against( ReadOnlySpan<Vector3> points, float radius, int triangle )
		{
			const int MaxSteps = 32;
			const float Tolerance = 0.0005f;

			// Sliding along a surface comes closer to it by about this much from rounding alone
			const float MinApproach = 0.0005f;

			// Something this much too close is inside the surface by the end, not just touching it
			const float MaxCorrection = 0.0035f;

			fixed ( Vector3* ptr = points )
			{
				var cache = default( SimplexCache );
				var input = new DistanceInput
				{
					ProxyA = new ShapeProxy { Points = (Vec3*)ptr, Count = points.Length },
					ProxyB = new ShapeProxy { Points = (Vec3*)Sweep.Points, Count = Sweep.Count }
				};

				var travelled = 0.0f;
				for ( var step = 0; ; step++ )
				{
					input.Transform = new Transform( Start + Direction * travelled, Rotation );
					var closest = b3ShapeDistance( &input, &cache, 0, 0 );

					Vector3 normal = closest.Normal;
					var separation = closest.Distance - radius - Sweep.Radius;
					var facing = -Direction.Dot( normal );
					var point = (Vector3)closest.PointA + normal * radius;

					if ( step == 0 && separation < Box3DSweep.SurfaceGap )
					{
						// Inside each other, there's only a surface to speak of when one is round
						if ( closest.Distance <= Tolerance )
						{
							Set( 0, point, Sweep.Length > 0 ? -Direction : Rotation * Vector3.Forward, triangle, true );
							return;
						}

						if ( separation <= 0 )
						{
							Set( 0, point, normal, triangle, true );
							return;
						}

						var approach = facing * Sweep.Length;
						if ( approach < MinApproach || !Touches( input, cache, radius, 0 ) ) return;

						Set( 0, point, normal, triangle, approach > separation && Box3DSweep.SurfaceGap - separation > MaxCorrection * facing );
						return;
					}

					if ( facing <= 0 ) return;

					var left = separation - Box3DSweep.SurfaceGap;
					travelled += left / facing;
					if ( travelled > Best.Distance || (travelled == Best.Distance && Best.Hit) ) return;

					if ( left <= Tolerance || step == MaxSteps )
					{
						if ( !Touches( input, cache, radius, travelled ) ) return;

						Set( MathF.Max( travelled, 0 ), point, normal, triangle, false );
						return;
					}
				}
			}
		}

		/// <summary>
		/// If going on would really touch it. Sliding closely past something isn't a hit, like the edge between two triangles of a floor.
		/// </summary>
		readonly bool Touches( DistanceInput input, SimplexCache cache, float radius, float travelled )
		{
			const int MaxSteps = 16;
			const float Contact = 0.002f;

			for ( var step = 0; step < MaxSteps; step++ )
			{
				input.Transform = new Transform( Start + Direction * travelled, Rotation );
				var closest = b3ShapeDistance( &input, &cache, 0, 0 );
				var separation = closest.Distance - radius - Sweep.Radius;
				if ( separation <= Contact ) return true;

				var facing = -Direction.Dot( closest.Normal );
				if ( facing <= 0 ) return false;

				travelled += separation / facing;
			}

			return true;
		}

		void Set( float distance, Vector3 point, Vector3 normal, int triangle, bool startedSolid )
		{
			if ( Best.Hit && Best.Distance <= distance && (Best.StartedSolid || !startedSolid) ) return;

			Best.Hit = true;
			Best.Distance = distance;
			Best.Point = point;
			Best.Normal = normal;
			Best.Triangle = triangle;
			Best.StartedSolid = startedSolid;
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static byte OnSweepTriangle( Vec3 a, Vec3 b, Vec3 c, int triangle, nint context )
	{
		ref var sweep = ref *(LocalSweep*)context;
		Vector3 origin = a, second = b, third = c;

		// Triangles are only solid from the front
		if ( (second - origin).Cross( third - origin ).Dot( sweep.Center - origin ) >= 0 )
			sweep.Against( [origin, second, third], 0, triangle );

		return 1;
	}

	/// <summary>
	/// Where a sweep hits us, exactly. Box3D's own casts stop <c>b3_linearSlop</c> away, and call anything closer an overlap.
	/// </summary>
	/// <param name="sweep">What's moving.</param>
	/// <param name="from">How far it can go for sure without hitting us.</param>
	/// <param name="hit">What it hit, its <see cref="Box3DSweepHit.Distance"/> has to be set to how far to look.</param>
	internal bool Sweep( in Box3DSweep sweep, float from, ref Box3DSweepHit hit )
	{
		var transform = Parent.Transform;
		var toLocal = transform.Rotation.Inverse;
		var local = new LocalSweep
		{
			Sweep = sweep,
			Start = transform.PointToLocal( sweep.Start ),
			Direction = toLocal * sweep.Direction,
			Rotation = toLocal,
			Best = new Box3DSweepHit { Distance = hit.Distance }
		};

		if ( HasTriangles )
		{
			SweepTriangles( &local, from );
		}
		else if ( IsHullShape )
		{
			local.Against( _geometry.HullPoints, 0, -1 );
		}
		else
		{
			Span<Vector3> points = stackalloc Vector3[2];
			if ( TryGetPoints( points, out var count, out var radius ) )
				local.Against( points[..count], radius, -1 );
		}

		if ( !local.Best.Hit ) return false;

		hit = local.Best;
		hit.Point = transform.PointToWorld( hit.Point );
		hit.Normal = transform.Rotation * hit.Normal;
		hit.Material = hit.Triangle >= 0 ? _geometry.GetTriangleMaterial( hit.Triangle ) : 0;
		return true;
	}

	void SweepTriangles( LocalSweep* sweep, float from )
	{
		// A long way is done in pieces, so we don't look at everything along it when the start is where we hit
		const float FirstPiece = 64;
		const float Margin = 1;

		var bounds = BBox.FromPositionAndSize( sweep->Rotation * sweep->Sweep.Points[0], 0 );
		for ( var i = 1; i < sweep->Sweep.Count; i++ )
			bounds = bounds.AddPoint( sweep->Rotation * sweep->Sweep.Points[i] );

		sweep->Center = sweep->Start + bounds.Center;
		bounds = bounds.Grow( sweep->Sweep.Radius + Margin ).Translate( sweep->Start );

		var callback = (nint)(delegate* unmanaged[Cdecl]< Vec3, Vec3, Vec3, int, nint, byte >)&OnSweepTriangle;
		var mesh = new Box3D.Mesh { Data = _geometry.Mesh, Scale = Vector3.One };

		var start = MathF.Max( from - Margin, 0 );
		for ( var piece = FirstPiece; ; piece *= 2 )
		{
			var end = MathF.Min( start + piece, sweep->Best.Distance );
			var area = bounds.Translate( sweep->Direction * start ).AddBBox( bounds.Translate( sweep->Direction * end ) );

			if ( _geometry.Mesh != null ) b3QueryMesh( &mesh, area, callback, (nint)sweep );
			else b3QueryHeightField( _geometry.HeightField, area, callback, (nint)sweep );

			if ( end >= sweep->Best.Distance ) return;
			start = end;
		}
	}
}
