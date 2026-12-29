using NativeEngine;
using System.Runtime.InteropServices;
using static Sandbox.Box3D;

namespace Sandbox;

unsafe partial class Box3DShape
{
	/// <summary>
	/// How far around a shape Box3D already looks for contacts.
	/// </summary>
	internal const float SpeculativeDistance = 0.02f * Box3DWorld.UnitsPerMeter;

	/// <summary>
	/// What a shape looks like. Box3D reads meshes and height fields from here for as long as the shape exists.
	/// </summary>
	internal struct Geometry
	{
		const float MinRadius = 0.0625f;
		const int MaxHullPoints = 64;

		public ShapeType Type;
		public Box3D.Sphere Sphere;
		public Box3D.Capsule Capsule;
		public HullData* Hull;
		public MeshData* Mesh;
		public HeightFieldData* HeightField;

		/// <summary>
		/// What we were given can't be a shape, so there's a tiny sphere in its place.
		/// </summary>
		public bool IsFallback;

		// Box3D sorts the triangles of a mesh, this finds the one it was made from
		int[] _indices;
		int[] _triangles;

		public readonly bool HasMaterials => Mesh != null || HeightField != null;

		static Geometry Fallback => FromSphere( default, 0 ) with { IsFallback = true };

		public static Geometry FromSphere( Vector3 center, float radius ) => new()
		{
			Type = Box3D.ShapeType.Sphere,
			Sphere = new() { Center = center, Radius = MathF.Max( MathF.Abs( radius ), MinRadius ) }
		};

		public static Geometry FromCapsule( Vector3 a, Vector3 b, float radius )
		{
			if ( a.Distance( b ) < 0.01f * Box3DWorld.UnitsPerMeter )
				return FromSphere( (a + b) * 0.5f, radius );

			return new()
			{
				Type = Box3D.ShapeType.Capsule,
				Capsule = new() { Center1 = a, Center2 = b, Radius = MathF.Max( MathF.Abs( radius ), MinRadius ) }
			};
		}

		public static Geometry FromBox( Vector3 center, Rotation rotation, Vector3 extents )
		{
			Span<Vector3> points = stackalloc Vector3[8];
			for ( var i = 0; i < 8; i++ )
				points[i] = new Vector3( (i & 1) != 0 ? extents.x : -extents.x, (i & 2) != 0 ? extents.y : -extents.y, (i & 4) != 0 ? extents.z : -extents.z );

			return FromHull( points, new Transform( center, rotation ) );
		}

		public static Geometry FromHull( ReadOnlySpan<Vector3> points, in Transform transform )
		{
			// Too few or too flat
			if ( points.Length < 4 ) return Fallback;

			var moved = points.Length <= 128 ? stackalloc Vector3[points.Length] : new Vector3[points.Length];
			var first = transform.PointToWorld( points[0] );
			var bounds = new BBox( first, first );
			for ( var i = 0; i < points.Length; i++ )
			{
				moved[i] = transform.PointToWorld( points[i] );
				bounds = bounds.AddPoint( moved[i] );
			}

			if ( bounds.Size.Length < MinRadius ) return Fallback;

			fixed ( Vector3* ptr = moved )
			{
				var hull = b3CreateHull( (Vec3*)ptr, moved.Length, MaxHullPoints );
				if ( hull == null ) return Fallback;

				return new() { Type = Box3D.ShapeType.Hull, Hull = hull };
			}
		}

		public static Geometry FromMesh( ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices, ReadOnlySpan<byte> materials )
		{
			fixed ( Vector3* vertexPtr = vertices )
			fixed ( int* indexPtr = indices )
			fixed ( byte* materialPtr = materials )
			{
				var def = new MeshDef
				{
					Vertices = (Vec3*)vertexPtr,
					VertexCount = vertices.Length,
					Indices = indexPtr,
					TriangleCount = indices.Length / 3,
					MaterialIndices = materials.IsEmpty ? null : materialPtr,
					IdentifyEdges = 1
				};

				var mesh = b3CreateMesh( &def, null, 0 );
				if ( mesh == null || mesh->TriangleCount == 0 )
				{
					if ( mesh != null ) b3DestroyMesh( mesh );
					return Fallback;
				}

				return new() { Type = Box3D.ShapeType.Mesh, Mesh = mesh, _indices = indices.ToArray() };
			}
		}

		public static Geometry FromHeightField( ReadOnlySpan<ushort> heights, ReadOnlySpan<byte> materials, int sizeX, int sizeY, float sizeScale, float heightScale )
		{
			if ( sizeX < 2 || sizeY < 2 || sizeScale <= 0 || heightScale <= 0 ) return Fallback;

			// Ours go along y first, Box3D's along x
			var values = new float[sizeX * sizeY];
			for ( var x = 0; x < sizeX; x++ )
			{
				for ( var y = 0; y < sizeY; y++ )
					values[y * sizeX + x] = heights[x * sizeY + y];
			}

			// We have a material for every height, Box3D wants one for every square between them
			var cells = new byte[(sizeX - 1) * (sizeY - 1)];
			if ( !materials.IsEmpty )
			{
				for ( var x = 0; x < sizeX - 1; x++ )
				{
					for ( var y = 0; y < sizeY - 1; y++ )
						cells[y * (sizeX - 1) + x] = materials[x * sizeY + y];
				}
			}

			fixed ( float* heightPtr = values )
			fixed ( byte* materialPtr = cells )
			{
				var def = new HeightFieldDef
				{
					Heights = heightPtr,
					MaterialIndices = materialPtr,
					Scale = new Vector3( sizeScale, heightScale, sizeScale ),
					CountX = sizeX,
					CountZ = sizeY,
					GlobalMinimumHeight = 0,
					GlobalMaximumHeight = ushort.MaxValue
				};

				var field = b3CreateHeightField( &def );
				return field == null ? Fallback : new() { Type = Box3D.ShapeType.HeightField, HeightField = field };
			}
		}

		public readonly ShapeId Create( BodyId body, ShapeDef* def )
		{
			var sphere = Sphere;
			var capsule = Capsule;

			return Type switch
			{
				Box3D.ShapeType.Capsule => b3CreateCapsuleShape( body, def, &capsule ),
				Box3D.ShapeType.Hull => b3CreateHullShape( body, def, Hull ),
				Box3D.ShapeType.Mesh => b3CreateMeshShape( body, def, Mesh, Vector3.One ),
				Box3D.ShapeType.HeightField => b3CreateHeightFieldShape( body, def, HeightField ),
				_ => b3CreateSphereShape( body, def, &sphere )
			};
		}

		public void Free()
		{
			if ( Hull != null ) b3DestroyHull( Hull );
			if ( Mesh != null ) b3DestroyMesh( Mesh );
			if ( HeightField != null ) b3DestroyHeightField( HeightField );
			Hull = null;
			Mesh = null;
			HeightField = null;
		}

		public readonly Bounds GetBounds( Transform transform )
		{
			var sphere = Sphere;
			var capsule = Capsule;

			return Type switch
			{
				Box3D.ShapeType.Capsule => b3ComputeCapsuleAABB( &capsule, transform ),
				Box3D.ShapeType.Hull => b3ComputeHullAABB( Hull, transform ),
				Box3D.ShapeType.Mesh => b3ComputeMeshAABB( Mesh, transform, Vector3.One ),
				Box3D.ShapeType.HeightField => b3ComputeHeightFieldAABB( HeightField, transform ),
				_ => b3ComputeSphereAABB( &sphere, transform )
			};
		}

		static ReadOnlySpan<T> At<T>( void* data, int offset, int count ) where T : unmanaged => new( (byte*)data + offset, count );

		public readonly ReadOnlySpan<Vector3> HullPoints => At<Vector3>( Hull, Hull->PointOffset, Hull->VertexCount );
		public readonly ReadOnlySpan<HullHalfEdge> HullEdges => At<HullHalfEdge>( Hull, Hull->EdgeOffset, Hull->EdgeCount );

		/// <summary>
		/// The edge each face starts with.
		/// </summary>
		public readonly ReadOnlySpan<byte> HullFaces => At<byte>( Hull, Hull->FaceOffset, Hull->FaceCount );

		public readonly ReadOnlySpan<Vector3> MeshVertices => At<Vector3>( Mesh, Mesh->VertexOffset, Mesh->VertexCount );
		public readonly ReadOnlySpan<int> MeshIndices => At<int>( Mesh, Mesh->TriangleOffset, Mesh->TriangleCount * 3 );

		/// <summary>
		/// The points and radius of a shape that's convex, false when it isn't.
		/// </summary>
		public readonly bool TryGetPoints( Span<Vector3> buffer, out int count, out float radius )
		{
			count = 0;
			radius = 0;

			switch ( Type )
			{
				case Box3D.ShapeType.Sphere:
					buffer[0] = Sphere.Center;
					count = 1;
					radius = Sphere.Radius;
					return true;

				case Box3D.ShapeType.Capsule:
					buffer[0] = Capsule.Center1;
					buffer[1] = Capsule.Center2;
					count = 2;
					radius = Capsule.Radius;
					return true;

				case Box3D.ShapeType.Hull:
					HullPoints.CopyTo( buffer );
					count = Hull->VertexCount;
					return true;

				default:
					return false;
			}
		}

		public readonly bool Overlaps( in Transform transform, ShapeProxy* proxy )
		{
			var sphere = Sphere;
			var capsule = Capsule;
			var mesh = new Box3D.Mesh { Data = Mesh, Scale = Vector3.One };

			return 0 != Type switch
			{
				Box3D.ShapeType.Capsule => b3OverlapCapsule( &capsule, transform, proxy ),
				Box3D.ShapeType.Hull => b3OverlapHull( Hull, transform, proxy ),
				Box3D.ShapeType.Mesh => b3OverlapMesh( &mesh, transform, proxy ),
				Box3D.ShapeType.HeightField => b3OverlapHeightField( HeightField, transform, proxy ),
				_ => b3OverlapSphere( &sphere, transform, proxy )
			};
		}

		/// <summary>
		/// The material of a triangle, counted from one.
		/// </summary>
		public readonly ulong GetTriangleMaterial( int index )
		{
			if ( Mesh != null ) return index < Mesh->TriangleCount ? 1ul + At<byte>( Mesh, Mesh->MaterialOffset, Mesh->TriangleCount )[index] : 0;
			if ( HeightField == null ) return 0;

			var cells = (HeightField->ColumnCount - 1) * (HeightField->RowCount - 1);
			return index / 2 < cells ? 1ul + At<byte>( HeightField, HeightField->MaterialOffset, cells )[index / 2] : 0;
		}

		/// <summary>
		/// Which of the triangles we were made from one of Box3D's is.
		/// </summary>
		public int GetTriangle( int index )
		{
			if ( Type != Box3D.ShapeType.Mesh || index < 0 || index >= Mesh->TriangleCount ) return index;

			if ( _triangles is null )
			{
				var source = _indices;
				var places = new Dictionary<(int, int, int), Queue<int>>( source.Length / 3 );
				for ( var i = 0; i + 2 < source.Length; i += 3 )
				{
					var key = (source[i], source[i + 1], source[i + 2]);
					if ( !places.TryGetValue( key, out var list ) ) places[key] = list = new( 1 );
					list.Enqueue( i / 3 );
				}

				var sorted = MeshIndices;
				var triangles = new int[Mesh->TriangleCount];
				for ( var i = 0; i < triangles.Length; i++ )
				{
					var key = (sorted[i * 3], sorted[i * 3 + 1], sorted[i * 3 + 2]);
					triangles[i] = places.TryGetValue( key, out var list ) && list.TryDequeue( out var place ) ? place : i;
				}

				_triangles = triangles;
			}

			return _triangles[index];
		}
	}

	/// <summary>
	/// How round we are, nothing for a shape with corners.
	/// </summary>
	internal float Radius => _geometry.Type switch
	{
		Box3D.ShapeType.Sphere => _geometry.Sphere.Radius,
		Box3D.ShapeType.Capsule => _geometry.Capsule.Radius,
		_ => 0
	};

	internal int GetTriangle( int index ) => _geometry.GetTriangle( index );
	internal bool TryGetPoints( Span<Vector3> buffer, out int count, out float radius ) => _geometry.TryGetPoints( buffer, out count, out radius );
	internal bool Overlaps( in Transform transform, ShapeProxy* proxy ) => _geometry.Overlaps( transform, proxy );

	internal override PhysicsShapeType ShapeType => _geometry.Type switch
	{
		Box3D.ShapeType.Capsule => PhysicsShapeType.SHAPE_CAPSULE,
		Box3D.ShapeType.Hull => PhysicsShapeType.SHAPE_HULL,
		Box3D.ShapeType.Mesh => PhysicsShapeType.SHAPE_MESH,
		Box3D.ShapeType.HeightField => PhysicsShapeType.SHAPE_HEIGHTFIELD,
		_ => PhysicsShapeType.SHAPE_SPHERE
	};

	public override bool IsMeshShape => _geometry.Type == Box3D.ShapeType.Mesh;
	bool HasTriangles => _geometry.Mesh != null || _geometry.HeightField != null;
	public override bool IsHullShape => _geometry.Type == Box3D.ShapeType.Hull;
	public override bool IsSphereShape => _geometry.Type == Box3D.ShapeType.Sphere;
	public override bool IsCapsuleShape => _geometry.Type == Box3D.ShapeType.Capsule;
	public override bool IsHeightfieldShape => _geometry.Type == Box3D.ShapeType.HeightField;

	internal override BBox LocalBounds => IsValid ? _geometry.GetBounds( Transform.Zero ) : default;
	internal override BBox BuildBounds() => IsValid ? ((BBox)_geometry.GetBounds( Parent.Transform )).Grow( SpeculativeDistance ) : default;

	public override Sphere Sphere
	{
		get
		{
			if ( !IsSphereShape )
				throw new Exception( "PhysicsShape is not type Sphere" );

			return new Sphere( _geometry.Sphere.Center, _geometry.Sphere.Radius );
		}
	}

	public override Capsule Capsule
	{
		get
		{
			if ( !IsCapsuleShape )
				throw new Exception( "PhysicsShape is not type Capsule" );

			return new Capsule( _geometry.Capsule.Center1, _geometry.Capsule.Center2, _geometry.Capsule.Radius );
		}
	}

	void SetGeometry( Geometry geometry )
	{
		var id = Live;
		var old = _geometry;
		_geometry = geometry;
		_volumePoints = null;

		var sphere = geometry.Sphere;
		var capsule = geometry.Capsule;

		switch ( geometry.Type )
		{
			case Box3D.ShapeType.Sphere: b3Shape_SetSphere( id, &sphere ); break;
			case Box3D.ShapeType.Capsule: b3Shape_SetCapsule( id, &capsule ); break;
			case Box3D.ShapeType.Hull: b3Shape_SetHull( id, geometry.Hull ); break;
			case Box3D.ShapeType.Mesh: b3Shape_SetMesh( id, geometry.Mesh, Vector3.One ); break;
			default: Recreate(); break;
		}

		old.Free();
		Dirty();
		Parent.RebuildMass();
	}

	/// <summary>
	/// Keep what we have when something new can't be a shape.
	/// </summary>
	void TrySetGeometry( in Geometry geometry )
	{
		if ( !geometry.IsFallback ) SetGeometry( geometry );
	}

	internal override void UpdateSphereShape( Vector3 center, float radius )
	{
		if ( !IsSphereShape )
			throw new Exception( "PhysicsShape is not type Sphere" );

		if ( center.IsFinite && float.IsFinite( radius ) )
			SetGeometry( Geometry.FromSphere( center, radius ) );
	}

	internal override void UpdateCapsuleShape( Vector3 center1, Vector3 center2, float radius )
	{
		if ( !IsCapsuleShape && !IsSphereShape )
			throw new Exception( "PhysicsShape is not type Capsule" );

		if ( center1.IsFinite && center2.IsFinite && float.IsFinite( radius ) )
			SetGeometry( Geometry.FromCapsule( center1, center2, radius ) );
	}

	internal override void UpdateBoxShape( Vector3 center, Rotation rotation, Vector3 extents )
	{
		if ( !IsHullShape )
			throw new Exception( "PhysicsShape is not type hull" );

		if ( center.IsFinite && rotation.IsFinite && extents.IsFinite )
			TrySetGeometry( Geometry.FromBox( center, rotation, extents.Abs() ) );
	}

	public override void UpdateHull( Vector3 position, Rotation rotation, Span<Vector3> points )
	{
		if ( !IsHullShape )
			throw new Exception( "PhysicsShape is not type Hull" );

		if ( PhysicsShape3d.IsValidHull( position, rotation, points ) )
			TrySetGeometry( Geometry.FromHull( points, new Transform( position, rotation ) ) );
	}

	public override void UpdateMesh( List<Vector3> vertices, List<int> indices ) => UpdateMesh( CollectionsMarshal.AsSpan( vertices ), CollectionsMarshal.AsSpan( indices ) );

	public override void UpdateMesh( Span<Vector3> vertices, Span<int> indices )
	{
		if ( !IsMeshShape )
			throw new Exception( "PhysicsShape is not type Mesh" );

		if ( IsValidMesh( vertices, indices ) )
			TrySetGeometry( Geometry.FromMesh( vertices, indices, default ) );
	}

	public override void UpdatePlane( Vector3 center, Rotation rotation, Vector2 size )
	{
		Span<Vector3> vertices = stackalloc Vector3[4];
		GetPlane( center, rotation, size, vertices );
		UpdateMesh( vertices, PlaneIndices );
	}

	internal void UpdateHeightField( ReadOnlySpan<ushort> heights, ReadOnlySpan<byte> materials, int sizeX, int sizeY, float sizeScale, float heightScale )
	{
		if ( !IsHeightfieldShape )
			throw new Exception( "PhysicsShape is not type Heightfield" );

		TrySetGeometry( Geometry.FromHeightField( heights, materials, sizeX, sizeY, sizeScale, heightScale ) );
	}

	internal static readonly int[] PlaneIndices = [0, 1, 2, 2, 3, 0];

	internal static void GetPlane( Vector3 center, Rotation rotation, Vector2 size, Span<Vector3> vertices )
	{
		var x = rotation.Right * (size.x * 0.5f);
		var y = rotation.Down * (size.y * 0.5f);

		vertices[0] = center - x - y;
		vertices[1] = center + x - y;
		vertices[2] = center + x + y;
		vertices[3] = center - x + y;
	}

	internal static bool IsValidMesh( ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices )
	{
		if ( vertices.IsEmpty || indices.IsEmpty ) return false;

		foreach ( var i in indices )
		{
			if ( i < 0 || i >= vertices.Length )
				throw new ArgumentOutOfRangeException( $"Index ({i}) out of range ({vertices.Length - 1})" );
		}

		// Box3D can't cope with these
		foreach ( ref readonly var v in vertices )
		{
			if ( !v.IsFinite ) return false;
		}

		return true;
	}

	internal override IEnumerable<Line> GetOutline()
	{
		if ( !IsValid || !IsHullShape ) return [];

		var points = _geometry.HullPoints;
		var edges = _geometry.HullEdges;
		var lines = new List<Line>( edges.Length / 2 );

		for ( var i = 0; i < edges.Length; i++ )
		{
			if ( edges[i].Twin > i )
				lines.Add( new Line( points[edges[i].Origin], points[edges[edges[i].Twin].Origin] ) );
		}

		return lines;
	}

	public override void Triangulate( out Vector3[] positions, out uint[] indices )
	{
		_ = Live;

		var vertices = new List<Vector3>();
		var triangles = new List<uint>();

		switch ( _geometry.Type )
		{
			case Box3D.ShapeType.Sphere:
				TriangulateCapsule( vertices, triangles, _geometry.Sphere.Center, _geometry.Sphere.Center, _geometry.Sphere.Radius );
				break;

			case Box3D.ShapeType.Capsule:
				TriangulateCapsule( vertices, triangles, _geometry.Capsule.Center1, _geometry.Capsule.Center2, _geometry.Capsule.Radius );
				break;

			case Box3D.ShapeType.Hull:
				vertices.AddRange( _geometry.HullPoints );
				var edges = _geometry.HullEdges;
				foreach ( var first in _geometry.HullFaces )
				{
					for ( var edge = edges[first].Next; edges[edge].Next != first; edge = edges[edge].Next )
						triangles.AddRange( [edges[first].Origin, edges[edge].Origin, edges[edges[edge].Next].Origin] );
				}
				break;

			case Box3D.ShapeType.Mesh:
				vertices.AddRange( _geometry.MeshVertices );
				foreach ( var index in _geometry.MeshIndices )
					triangles.Add( (uint)index );
				break;

			default:
				TriangulateHeightField( vertices, triangles );
				break;
		}

		positions = [.. vertices];
		indices = [.. triangles];
	}

	/// <summary>
	/// Add our triangles that are in a box to a list, all in the world's space.
	/// A mesh that reaches out of the box only gives the ones inside it, which don't share their corners.
	/// </summary>
	internal void AddTriangles( BBox bounds, List<System.Numerics.Vector3> vertices, List<int> indices )
	{
		Triangulate( out var positions, out var triangles );

		var transform = Parent.Transform;
		for ( var i = 0; i < positions.Length; i++ )
			positions[i] = transform.PointToWorld( positions[i] );

		if ( !HasTriangles || positions.All( x => bounds.Contains( x ) ) )
		{
			var start = vertices.Count;
			foreach ( var position in positions ) vertices.Add( position );
			foreach ( var index in triangles ) indices.Add( start + (int)index );
			return;
		}

		for ( var i = 0; i < triangles.Length; i += 3 )
		{
			Vector3 a = positions[triangles[i]], b = positions[triangles[i + 1]], c = positions[triangles[i + 2]];
			if ( !bounds.Overlaps( new BBox( a, a ).AddPoint( b ).AddPoint( c ) ) ) continue;

			var first = vertices.Count;
			vertices.AddRange( [a, b, c] );
			indices.AddRange( [first, first + 1, first + 2] );
		}
	}

	static void TriangulateCapsule( List<Vector3> vertices, List<uint> triangles, Vector3 a, Vector3 b, float radius )
	{
		const int Sides = 20;

		var axis = a.AlmostEqual( b ) ? Vector3.Forward : (b - a).Normal;
		var rotation = Rotation.LookAt( axis );
		var rings = a.AlmostEqual( b ) ? 20 : 42;

		vertices.Add( b + axis * radius );
		for ( var ring = 0; ring < rings; ring++ )
		{
			// A capsule has its middle ring twice, one for each end
			var isCapsule = rings == 42;
			var angle = isCapsule ? (ring < 21 ? ring + 1 : ring) * MathF.PI / 42 : (ring + 1) * MathF.PI / 21;
			var center = isCapsule && ring >= 21 ? a : b;

			for ( var side = 0; side < Sides; side++ )
			{
				var turn = side * MathF.PI * 2 / Sides;
				vertices.Add( center + rotation * new Vector3( MathF.Cos( angle ), MathF.Sin( angle ) * MathF.Cos( turn ), MathF.Sin( angle ) * MathF.Sin( turn ) ) * radius );
			}
		}
		vertices.Add( a - axis * radius );

		static uint At( int ring, int side ) => (uint)(1 + ring * Sides + side % Sides);
		for ( var side = 0; side < Sides; side++ )
		{
			triangles.AddRange( [0, At( 0, side ), At( 0, side + 1 )] );
			for ( var ring = 0; ring < rings - 1; ring++ )
			{
				triangles.AddRange( [At( ring, side ), At( ring + 1, side ), At( ring + 1, side + 1 )] );
				triangles.AddRange( [At( ring, side ), At( ring + 1, side + 1 ), At( ring, side + 1 )] );
			}
			triangles.AddRange( [(uint)(vertices.Count - 1), At( rings - 1, side + 1 ), At( rings - 1, side )] );
		}
	}

	void TriangulateHeightField( List<Vector3> vertices, List<uint> triangles )
	{
		const byte Hole = 0xFF;

		var field = _geometry.HeightField;
		int columns = field->ColumnCount, rows = field->RowCount;
		Vector3 scale = field->Scale;
		var heights = new ReadOnlySpan<ushort>( (byte*)field + field->HeightsOffset, columns * rows );
		var cells = new ReadOnlySpan<byte>( (byte*)field + field->MaterialOffset, (columns - 1) * (rows - 1) );

		for ( var row = 0; row < rows; row++ )
		{
			for ( var column = 0; column < columns; column++ )
				vertices.Add( new Vector3( column, field->MinHeight + heights[row * columns + column] * field->HeightScale, row ) * scale );
		}

		for ( var row = 0; row < rows - 1; row++ )
		{
			for ( var column = 0; column < columns - 1; column++ )
			{
				if ( cells[row * (columns - 1) + column] == Hole ) continue;

				var corner = (uint)(row * columns + column);
				var next = corner + (uint)columns;
				triangles.AddRange( [corner, next, corner + 1, next + 1, corner + 1, next] );
			}
		}
	}

	/// <summary>
	/// How deep a shape is inside us, and which way it'd have to go to get out. Only between convex shapes.
	/// </summary>
	internal (Vector3 Direction, float Depth) GetPenetration( Box3DShape other, in Transform transform )
	{
		const int MaxPoints = 32;

		// Box3D only has these one way around
		if ( Order( this ) < Order( other ) )
		{
			var (direction, depth) = other.GetPenetration( this, transform.ToLocal( Transform.Zero ) );
			return (transform.Rotation * -direction, depth);
		}

		if ( Order( other ) < 0 ) return default;

		var points = stackalloc LocalManifoldPoint[MaxPoints];
		var manifold = new LocalManifold { Points = points };
		var cache = stackalloc ulong[4];
		new Span<ulong>( cache, 4 ).Clear();

		var a = _geometry;
		var b = other._geometry;

		switch (a.Type, b.Type)
		{
			case (Box3D.ShapeType.Sphere, _ ): b3CollideSpheres( &manifold, MaxPoints, &a.Sphere, &b.Sphere, transform ); break;
			case (Box3D.ShapeType.Capsule, Box3D.ShapeType.Sphere ): b3CollideCapsuleAndSphere( &manifold, MaxPoints, &a.Capsule, &b.Sphere, transform ); break;
			case (Box3D.ShapeType.Capsule, _ ): b3CollideCapsules( &manifold, MaxPoints, &a.Capsule, &b.Capsule, transform ); break;
			case (_, Box3D.ShapeType.Sphere ): b3CollideHullAndSphere( &manifold, MaxPoints, a.Hull, &b.Sphere, transform, (nint)cache ); break;
			case (_, Box3D.ShapeType.Capsule ): b3CollideHullAndCapsule( &manifold, MaxPoints, a.Hull, &b.Capsule, transform, (nint)cache ); break;
			default: b3CollideHulls( &manifold, MaxPoints, a.Hull, b.Hull, transform, (nint)cache ); break;
		}

		var deepest = 0f;
		for ( var i = 0; i < manifold.PointCount; i++ )
			deepest = MathF.Min( deepest, points[i].Separation );

		return (manifold.Normal, -deepest);

		static int Order( Box3DShape shape ) => shape._geometry.Type switch
		{
			Box3D.ShapeType.Sphere => 0,
			Box3D.ShapeType.Capsule => 1,
			Box3D.ShapeType.Hull => 2,
			_ => -1
		};
	}

	/// <summary>
	/// The point of our middle that's closest: a sphere's center, or a capsule's line.
	/// </summary>
	internal Vector3 GetClosestPoint( Vector3 position )
	{
		if ( IsMeshShape || IsHeightfieldShape ) return Parent.Transform.PointToWorld( GetClosestTriangle( Parent.Transform.PointToLocal( position ) ) );

		if ( IsSphereShape ) return Parent.Transform.PointToWorld( _geometry.Sphere.Center );

		if ( IsCapsuleShape )
		{
			var transform = Parent.Transform;
			return new Line( transform.PointToWorld( _geometry.Capsule.Center1 ), transform.PointToWorld( _geometry.Capsule.Center2 ) ).ClosestPoint( position );
		}

		return b3Shape_GetClosestPoint( Live, position );
	}

	Vector3 GetClosestTriangle( Vector3 position )
	{
		Triangulate( out var vertices, out var indices );

		var best = Vector3.Zero;
		var bestDistance = float.MaxValue;
		for ( var i = 0; i < indices.Length; i += 3 )
		{
			var point = new Triangle( vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] ).ClosestPoint( position );
			var distance = point.DistanceSquared( position );
			if ( distance >= bestDistance ) continue;

			bestDistance = distance;
			best = point;
		}

		return best;
	}
}
