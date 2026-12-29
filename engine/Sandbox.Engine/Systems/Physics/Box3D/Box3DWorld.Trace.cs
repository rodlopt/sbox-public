using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Sandbox.Box3D;

namespace Sandbox;

unsafe partial class Box3DWorld
{
	// 3D shapes carry this tag even when their GameObject has no tags
	static readonly uint SolidTag = StringToken.FindOrCreate( "solid" );

	const float LinearSlop = 0.005f * UnitsPerMeter;

	sealed class CastContext
	{
		public Box3DWorld World;
		public PhysicsTrace.Request Request;
		public Box3DBody Ignore;
		public Func<PhysicsShape, bool> Filter;
		public CollisionTagBits TagBits;

		public Vector3 Direction;
		public float Length;

		/// <summary>
		/// What we're casting, nothing for a ray.
		/// </summary>
		public Box3DSweep Sweep;
		public bool IsRay;

		public PhysicsTraceResult Best;
		public List<PhysicsTraceResult> All;

		public void Clear()
		{
			World = null;
			Ignore = null;
			Filter = null;
			TagBits = null;
			All = null;
			Best = default;
			Request = default;
			Sweep = default;
			IsRay = false;
		}
	}

	// A filter can trace too, which then makes one of its own
	[ThreadStatic] static CastContext _freeContext;

	static CastContext TakeContext()
	{
		var context = _freeContext ?? new CastContext();
		_freeContext = null;
		return context;
	}

	static void ReturnContext( CastContext context )
	{
		context.Clear();
		_freeContext = context;
	}

	internal override PhysicsTraceResult TraceSingle( in PhysicsTrace.Request request, PhysicsBody targetBody, Func<PhysicsShape, bool> filterCallback )
	{
		var miss = base.TraceSingle( request, targetBody, filterCallback );
		miss.HitPosition = default;
		miss.Triangle = -1;
		miss.Surface = Surface.FindByIndex( 0 );

		var context = TakeContext();
		try
		{
			context.Best = miss;
			RunTrace( context, request, targetBody, filterCallback );
			return context.Best;
		}
		finally
		{
			ReturnContext( context );
		}
	}

	internal override PhysicsTraceResult[] TraceMultiple( in PhysicsTrace.Request request, PhysicsBody targetBody, Func<PhysicsShape, bool> filterCallback )
	{
		var results = new List<PhysicsTraceResult>();
		TraceMultiple( request, targetBody, filterCallback, results );
		return [.. results];
	}

	internal override int TraceMultiple( in PhysicsTrace.Request request, PhysicsBody targetBody, Func<PhysicsShape, bool> filterCallback, List<PhysicsTraceResult> results )
	{
		var start = results.Count;
		var context = TakeContext();
		try
		{
			context.All = results;
			RunTrace( context, request, targetBody, filterCallback );
		}
		finally
		{
			ReturnContext( context );
		}

		// A body can hit the same thing with more than one of its shapes
		if ( targetBody is not null )
			KeepNearest( results, start );

		return results.Count - start;
	}

	static void KeepNearest( List<PhysicsTraceResult> results, int start )
	{
		for ( var i = start; i < results.Count; i++ )
		{
			for ( var j = results.Count - 1; j > i; j-- )
			{
				if ( results[j].Shape != results[i].Shape ) continue;
				if ( results[j].Fraction < results[i].Fraction ) results[i] = results[j];
				results.RemoveAt( j );
			}
		}
	}

	void RunTrace( CastContext context, in PhysicsTrace.Request request, PhysicsBody targetBody, Func<PhysicsShape, bool> filterCallback )
	{
		if ( !IsValid ) return;

		if ( targetBody is not null && !targetBody.IsValid() )
			throw new InvalidOperationException( "The physics body has been released" );

		if ( !request.StartPos.IsFinite || !request.EndPos.IsFinite ) return;

		var delta = request.EndPos - request.StartPos;
		context.World = this;
		context.Request = request;
		context.Filter = filterCallback;
		context.TagBits = RuleTagBits;
		context.Length = delta.Length;
		context.Direction = context.Length > 0 ? delta / context.Length : default;

		var handle = GCHandle.Alloc( context );
		try
		{
			if ( targetBody is not null )
				CastBody( context, handle, (Box3DBody)targetBody._body );
			else
				CastShape( context, handle, request.StartShape );
		}
		finally
		{
			handle.Free();
		}
	}

	void CastBody( CastContext context, GCHandle handle, Box3DBody body )
	{
		context.Ignore = body;

		Span<Vector3> points = stackalloc Vector3[Box3DBody.MaxHullPoints];
		var rotation = context.Request.StartShape.StartRot;

		foreach ( var shape in body.OwnShapes )
		{
			if ( shape.IsTrigger || !shape.TryGetPoints( points, out var count, out var radius ) ) continue;

			for ( var i = 0; i < count; i++ )
				points[i] = rotation * points[i];

			Cast( context, handle, points[..count], radius );
		}
	}

	void CastShape( CastContext context, GCHandle handle, in PhysicsTrace.Request.Shape shape )
	{
		const int CylinderSides = 16;

		var rotation = shape.StartRot;
		var radius = MathF.Abs( shape.Radius.x );
		Span<Vector3> points = stackalloc Vector3[CylinderSides * 2];

		switch ( shape.Type )
		{
			case PhysicsTrace.Request.ShapeType.Sphere when radius <= 0:
				CastRay( context, handle );
				return;

			case PhysicsTrace.Request.ShapeType.Sphere:
				points[0] = default;
				Cast( context, handle, points[..1], radius );
				return;

			case PhysicsTrace.Request.ShapeType.Capsule:
				points[0] = rotation * shape.Mins;
				points[1] = rotation * shape.Maxs;
				Cast( context, handle, points[..2], radius );
				return;

			case PhysicsTrace.Request.ShapeType.Box:
				{
					var mins = Vector3.Min( shape.Mins, shape.Maxs );
					var maxs = Vector3.Max( shape.Mins, shape.Maxs );
					var size = maxs - mins;

					// Nothing left of it but a point
					if ( size.LengthSquared <= 0 && mins.LengthSquared <= 0 )
					{
						CastRay( context, handle );
						return;
					}

					for ( var i = 0; i < 8; i++ )
						points[i] = rotation * new Vector3( (i & 1) != 0 ? maxs.x : mins.x, (i & 2) != 0 ? maxs.y : mins.y, (i & 4) != 0 ? maxs.z : mins.z );

					Cast( context, handle, points[..8], 0 );
					return;
				}

			default:
				{
					var top = MathF.Abs( shape.Radius.y );
					for ( var i = 0; i < CylinderSides; i++ )
					{
						var angle = i * MathF.PI * 2 / CylinderSides;
						var side = new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 );
						points[i] = rotation * (shape.Mins + side * radius);
						points[i + CylinderSides] = rotation * (shape.Maxs + side * top);
					}

					Cast( context, handle, points, 0 );
					return;
				}
		}
	}

	static readonly nint CastCallback = (nint)(delegate* unmanaged[Cdecl]< ShapeId, Vec3, Vec3, float, ulong, int, int, nint, float >)&OnCast;
	static readonly nint TouchCallback = (nint)(delegate* unmanaged[Cdecl]< ShapeId, nint, byte >)&OnTouch;
	static readonly nint OverlapCallback = (nint)(delegate* unmanaged[Cdecl]< ShapeId, nint, byte >)&OnOverlap;

	void CastRay( CastContext context, GCHandle handle )
	{
		context.IsRay = true;

		var start = context.Request.StartPos;
		if ( context.Length > 0 )
		{
			b3World_CastRay( Id, start, context.Request.EndPos - start, b3DefaultQueryFilter(), CastCallback, GCHandle.ToIntPtr( handle ) );
			return;
		}

		var point = Vector3.Zero;
		var proxy = new ShapeProxy { Points = (Vec3*)&point, Count = 1 };
		b3World_OverlapShape( Id, start, &proxy, b3DefaultQueryFilter(), TouchCallback, GCHandle.ToIntPtr( handle ) );
	}

	void Cast( CastContext context, GCHandle handle, ReadOnlySpan<Vector3> points, float radius )
	{
		if ( context.All is null && context.Best.StartedSolid ) return;

		fixed ( Vector3* ptr = points )
		{
			context.Sweep = new Box3DSweep
			{
				Points = ptr,
				Count = points.Length,
				Radius = radius,
				Start = context.Request.StartPos,
				Direction = context.Direction,
				Length = context.Length
			};

			// Box3D stops its slop too deep in something round, and its slop away from something with corners.
			// We only need to know what's on the way, so always have it stop too soon and find out the rest ourselves.
			var proxy = new ShapeProxy { Points = (Vec3*)ptr, Count = points.Length, Radius = radius + 2 * LinearSlop };
			b3World_CastShape( Id, context.Request.StartPos, &proxy, context.Direction * context.Length, b3DefaultQueryFilter(), CastCallback, GCHandle.ToIntPtr( handle ) );
		}
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static byte OnTouch( ShapeId id, nint handle )
	{
		try
		{
			var context = (CastContext)GCHandle.FromIntPtr( handle ).Target;
			if ( context.World.Find( id ) is { } shape && PassesFilter( context, shape ) )
				AddHit( context, shape, new() { Hit = true, StartedSolid = true, Point = context.Request.StartPos } );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Error in trace filter: {e.Message}" );
		}

		return 1;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static float OnCast( ShapeId id, Vec3 point, Vec3 normal, float fraction, ulong material, int triangle, int child, nint handle )
	{
		const float Skip = -1;

		try
		{
			var context = (CastContext)GCHandle.FromIntPtr( handle ).Target;
			if ( context.World.Find( id ) is not { } shape || !PassesFilter( context, shape ) ) return Skip;

			var hit = new Box3DSweepHit
			{
				Hit = true,
				Distance = fraction * context.Length,
				StartedSolid = fraction <= 0 && ((Vector3)normal).LengthSquared <= 0,
				Point = point,
				Normal = normal,
				Triangle = triangle,
				Material = material
			};

			if ( !context.IsRay )
			{
				var from = hit.Distance;
				hit = new Box3DSweepHit { Distance = context.All is null && context.Best.Hit ? context.Best.Fraction * context.Length : context.Length };
				if ( !shape.Sweep( context.Sweep, from, ref hit ) ) return Skip;
				if ( hit.Triangle < 0 ) hit.Material = material;
			}

			AddHit( context, shape, hit );
			if ( context.All is not null ) return 1;

			// Something else can still have been overlapping from the start
			return hit.StartedSolid || context.Length <= 0 ? 0 : MathF.Max( context.Best.Fraction, 0.000001f );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Error in trace filter: {e.Message}" );
			return Skip;
		}
	}

	static void AddHit( CastContext context, Box3DShape shape, in Box3DSweepHit hit )
	{
		var fraction = context.Length > 0 ? MathF.Min( hit.Distance / context.Length, 1 ) : 0;
		if ( context.All is null && context.Best.Hit && context.Best.Fraction <= fraction && (context.Best.StartedSolid || !hit.StartedSolid) ) return;

		ref var request = ref context.Request;
		var end = Vector3.Lerp( request.StartPos, request.EndPos, fraction );

		var result = new PhysicsTraceResult
		{
			Hit = true,
			StartedSolid = hit.StartedSolid,
			StartPosition = request.StartPos,
			EndPosition = end,
			HitPosition = hit.Point,
			Normal = hit.Normal,
			Fraction = fraction,
			Direction = (end - request.StartPos).Normal,
			Triangle = shape.GetTriangle( hit.Triangle ),
			Body = shape.Parent.SelfOrParent,
			Shape = shape.Owner,
			Surface = shape.GetSurface( hit.Material ),
			StartShape = request.StartShape
		};

		result._rawTags.AddUnique( SolidTag );
		foreach ( var tag in shape.Tokens )
			result._rawTags.AddUnique( tag );

		if ( context.All is not null ) context.All.Add( result );
		else context.Best = result;
	}

	static bool PassesFilter( CastContext context, Box3DShape shape )
	{
		if ( shape.IgnoresTraces || shape.Parent == context.Ignore ) return false;

		ref var request = ref context.Request;

		if ( request.TriggerFilter switch
		{
			0 => shape.IsTrigger,
			2 => !shape.IsTrigger,
			_ => false
		} ) return false;

		var kind = shape.Parent.BodyType switch
		{
			PhysicsBodyType.Static => 1 << 0,
			PhysicsBodyType.Dynamic => 1 << 1,
			_ => 1 << 2
		};

		if ( (request.ObjectSetMask & kind) != 0 ) return false;
		if ( !PassesTagFilter( shape.Tokens, request, context.TagBits ) ) return false;

		try
		{
			return context.Filter is null || context.Filter( shape.Owner );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Error in trace filter: {e.Message}" );
			return true;
		}
	}

	static bool PassesTagFilter( FrozenSet<uint> tokens, in PhysicsTrace.Request request, CollisionTagBits tagBits )
	{
		const int Count = PhysicsTrace.Request.NumTagFields;

		if ( request.TagRequire[0] == 0 && request.TagAny[0] == 0 && request.TagExclude[0] == 0 && request.RuleAnyMask == 0 && request.RuleExcludeMask == 0 )
			return true;

		bool HasTag( uint tag ) => tag == SolidTag || tokens.Contains( tag );

		var rules = tagBits is not null && (request.RuleAnyMask | request.RuleExcludeMask) != 0 ? tagBits.GetMask( tokens ) | tagBits.GetMask( SolidTag ) : 0;
		if ( (rules & request.RuleExcludeMask) != 0 ) return false;

		for ( var i = 0; i < Count && request.TagExclude[i] != 0; i++ )
		{
			if ( HasTag( request.TagExclude[i] ) ) return false;
		}

		for ( var i = 0; i < Count && request.TagRequire[i] != 0; i++ )
		{
			if ( !HasTag( request.TagRequire[i] ) ) return false;
		}

		// The mask and the list are one set: a match in either passes
		if ( request.TagAny[0] == 0 && request.RuleAnyMask == 0 ) return true;
		if ( (rules & request.RuleAnyMask) != 0 ) return true;

		for ( var i = 0; i < Count && request.TagAny[i] != 0; i++ )
		{
			if ( HasTag( request.TagAny[i] ) ) return true;
		}

		return false;
	}

	sealed class FindContext
	{
		public Box3DWorld World;
		public readonly HashSet<Box3DBody> Bodies = [];
	}

	[ThreadStatic] static FindContext _freeFind;

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static byte OnOverlap( ShapeId id, nint handle )
	{
		var context = (FindContext)GCHandle.FromIntPtr( handle ).Target;
		if ( context.World.Find( id ) is { } shape ) context.Bodies.Add( shape.Parent );
		return 1;
	}

	/// <summary>
	/// Find the bodies that touch something convex. Give what this returns to <see cref="Return"/>.
	/// </summary>
	FindContext FindBodies( ReadOnlySpan<Vector3> points, float radius )
	{
		var context = _freeFind ?? new FindContext();
		_freeFind = null;
		context.World = this;

		if ( !IsValid || !float.IsFinite( radius ) ) return context;

		foreach ( ref readonly var point in points )
		{
			if ( !point.IsFinite ) return context;
		}

		var origin = points[0];
		Span<Vector3> local = stackalloc Vector3[points.Length];
		for ( var i = 0; i < points.Length; i++ )
			local[i] = points[i] - origin;

		var handle = GCHandle.Alloc( context );
		try
		{
			fixed ( Vector3* ptr = local )
			{
				var proxy = new ShapeProxy { Points = (Vec3*)ptr, Count = local.Length, Radius = MathF.Max( radius, 0 ) };
				b3World_OverlapShape( Id, origin, &proxy, b3DefaultQueryFilter(), OverlapCallback, GCHandle.ToIntPtr( handle ) );
			}
		}
		finally
		{
			handle.Free();
		}

		return context;
	}

	static void Return( FindContext context )
	{
		context.World = null;
		context.Bodies.Clear();
		_freeFind = context;
	}

	void FindGameObjects( ReadOnlySpan<Vector3> points, float radius, HashSet<GameObject> results )
	{
		var found = FindBodies( points, radius );
		foreach ( var body in found.Bodies )
		{
			if ( body.GameObject is { IsValid: true } go ) results.Add( go );
		}

		Return( found );
	}

	HashSet<GameObject> FindGameObjects( ReadOnlySpan<Vector3> points, float radius )
	{
		var results = new HashSet<GameObject>();
		FindGameObjects( points, radius, results );
		return results;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static byte OnFindShape( ShapeId id, nint handle )
	{
		var (world, shapes) = ((Box3DWorld, List<Box3DShape>))GCHandle.FromIntPtr( handle ).Target;
		if ( world.Find( id ) is { } shape ) shapes.Add( shape );
		return 1;
	}

	/// <summary>
	/// Every shape with bounds that touch a box.
	/// </summary>
	internal List<Box3DShape> FindShapes( BBox box )
	{
		var shapes = new List<Box3DShape>();
		if ( !IsValid ) return shapes;

		var handle = GCHandle.Alloc( (this, shapes) );
		try
		{
			b3World_OverlapAABB( Id, box, b3DefaultQueryFilter(), (nint)(delegate* unmanaged[Cdecl]< ShapeId, nint, byte >)&OnFindShape, GCHandle.ToIntPtr( handle ) );
		}
		finally
		{
			handle.Free();
		}

		return shapes;
	}

	public override IEnumerable<GameObject> FindInPhysics( Sphere sphere ) => FindGameObjects( [sphere.Center], sphere.Radius );
	internal override void FindInPhysics( Sphere sphere, HashSet<GameObject> results ) => FindGameObjects( [sphere.Center], sphere.Radius, results );
	public override IEnumerable<GameObject> FindInPhysics( BBox box ) => FindGameObjects( [.. box.Corners], 0 );

	public override IEnumerable<GameObject> FindInPhysics( Frustum frustum )
	{
		var corners = stackalloc Vector3[8];
		return frustum.TryGetCorners( corners ) ? FindGameObjects( new( corners, 8 ), 0 ) : [];
	}

	public override int FindBodiesInPhysics( Vector3 center, float radius, Span<PhysicsBody> result )
	{
		var written = 0;
		var found = FindBodies( [center], radius );
		foreach ( var body in found.Bodies )
		{
			if ( written == result.Length ) break;
			result[written++] = body.Owner;
		}

		Return( found );
		return written;
	}
}
