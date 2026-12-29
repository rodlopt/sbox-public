using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Sandbox.PhysicsGroupDescription.BodyPart;

namespace Sandbox;

partial class Box3DBody
{
	static readonly ProfileScope CpuShape = new( "Box3D.AddShape" );

	readonly List<Box3DShape> _shapes = [];

	internal List<Box3DShape> OwnShapes => _shapes;

	public override int ShapeCount => _shapes.Count;
	public override IEnumerable<PhysicsShape> Shapes => _shapes.ToArray().Select( x => x.Owner );

	PhysicsShape AddShape( in Box3DShape.Geometry geometry, bool rebuildMass = true, Surface[] surfaces = null )
	{
		using var cpu = CpuShape.Start();
		_ = Live;

		var shape = new Box3DShape( this, geometry, GetShapeSettings( rebuildMass ), surfaces );
		_shapes.Add( shape );
		_world.RegisterShape( shape );

		if ( rebuildMass ) RebuildMass();
		else ApplyMass();

		PersistsChanged();
		Dirty();
		return shape.Owner;
	}

	public override PhysicsShape AddSphereShape( Vector3 center, float radius, bool rebuildMass = true )
	{
		if ( !center.IsFinite || !float.IsFinite( radius ) ) return null;

		return AddShape( Box3DShape.Geometry.FromSphere( center, radius ), rebuildMass );
	}

	public override PhysicsShape AddSphereShape( in Sphere sphere, bool rebuildMass = true ) => AddSphereShape( sphere.Center, sphere.Radius, rebuildMass );

	public override PhysicsShape AddCapsuleShape( Vector3 center, Vector3 center2, float radius, bool rebuildMass = true )
	{
		if ( !center.IsFinite || !center2.IsFinite || !float.IsFinite( radius ) ) return null;

		return AddShape( Box3DShape.Geometry.FromCapsule( center, center2, radius ), rebuildMass );
	}

	public override PhysicsShape AddBoxShape( Vector3 position, Rotation rotation, Vector3 extent, bool rebuildMass = true )
	{
		if ( !position.IsFinite || !rotation.IsFinite || !extent.IsFinite ) return null;

		return AddShape( Box3DShape.Geometry.FromBox( position, rotation, extent.Abs() ), rebuildMass );
	}

	public override PhysicsShape AddBoxShape( BBox box, Rotation rotation, bool rebuildMass = true ) => AddBoxShape( box.Center, rotation, box.Size * 0.5f, rebuildMass );

	public override PhysicsShape AddHullShape( Vector3 position, Rotation rotation, List<Vector3> points, bool rebuildMass = true ) => AddHullShape( position, rotation, CollectionsMarshal.AsSpan( points ), rebuildMass );

	public override PhysicsShape AddHullShape( Vector3 position, Rotation rotation, Span<Vector3> points, bool rebuildMass = true )
	{
		if ( !PhysicsShape3d.IsValidHull( position, rotation, points ) ) return null;

		return AddHull( points, new Transform( position, rotation ), rebuildMass );
	}

	PhysicsShape AddHull( ReadOnlySpan<Vector3> points, in Transform transform, bool rebuildMass )
	{
		var geometry = Box3DShape.Geometry.FromHull( points, transform );
		if ( geometry.IsFallback ) Log.Warning( "Unable to create hull shape" );
		return AddShape( geometry, rebuildMass );
	}

	public override PhysicsShape AddMeshShape( List<Vector3> vertices, List<int> indices ) => AddMeshShape( CollectionsMarshal.AsSpan( vertices ), CollectionsMarshal.AsSpan( indices ) );

	public override PhysicsShape AddMeshShape( Span<Vector3> vertices, Span<int> indices )
	{
		if ( !Box3DShape.IsValidMesh( vertices, indices ) ) return null;

		return AddMesh( vertices, indices );
	}

	PhysicsShape AddMesh( ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices, ReadOnlySpan<byte> materials = default, Surface[] surfaces = null, bool rebuildMass = true )
	{
		var geometry = Box3DShape.Geometry.FromMesh( vertices, indices, materials );
		if ( geometry.IsFallback ) Log.Warning( "Unable to create mesh shape" );
		return AddShape( geometry, rebuildMass, surfaces );
	}

	public override PhysicsShape AddPlaneShape( Vector3 center, Rotation rotation, Vector2 size, bool rebuildMass = true )
	{
		if ( !center.IsFinite || !rotation.IsFinite || !float.IsFinite( size.x ) || !float.IsFinite( size.y ) ) return null;

		Span<Vector3> vertices = stackalloc Vector3[4];
		Box3DShape.GetPlane( center, rotation, size, vertices );
		return AddMesh( vertices, Box3DShape.PlaneIndices, rebuildMass: rebuildMass );
	}

	public override PhysicsShape AddShape( HullPart part, Transform transform, bool rebuildMass = true )
	{
		if ( !transform.IsValid ) return null;

		return AddHull( part.GetPoints().ToArray(), transform, rebuildMass );
	}

	public override PhysicsShape AddShape( MeshPart part, Transform transform, bool convertToHull, bool rebuildMass = true )
	{
		if ( !transform.IsValid ) return null;

		var vertices = part.GetVertices().ToArray();
		if ( convertToHull ) return AddHull( vertices, transform, rebuildMass );

		for ( var i = 0; i < vertices.Length; i++ )
			vertices[i] = transform.PointToWorld( vertices[i] );

		var indices = part.GetIndices().Select( x => (int)x ).ToArray();
		if ( !Box3DShape.IsValidMesh( vertices, indices ) ) return null;

		var surfaces = CreationSurfaces is { Length: > 0 } ? CreationSurfaces : part.Surfaces;
		var materials = Array.Empty<byte>();
		if ( surfaces is { Length: > 1 } )
		{
			materials = new byte[indices.Length / 3];
			for ( var i = 0; i < materials.Length; i++ )
				materials[i] = (byte)part.mesh.GetTriangleMaterial( i );
		}

		return AddMesh( vertices, indices, materials, surfaces, rebuildMass );
	}

	internal override PhysicsShape AddHeightFieldShape( ushort[] heights, ReadOnlySpan<byte> materials, int sizeX, int sizeY, float sizeScale, float heightScale, int materialCount, ReadOnlySpan<int> surfaceIndices = default )
	{
		if ( !float.IsFinite( sizeScale ) || !float.IsFinite( heightScale ) ) return null;

		if ( heights == null )
			throw new ArgumentException( "Height data is null" );

		if ( sizeX <= 0 || sizeY <= 0 )
			throw new ArgumentOutOfRangeException( "Size needs to be non zero" );

		var count = (long)sizeX * sizeY;
		if ( heights.Length != count )
			throw new ArgumentOutOfRangeException( $"Height data length is {heights.Length}, should be {count}" );

		// A null backing reference means omitted materials; an explicitly supplied empty array is still invalid.
		var hasMaterials = !Unsafe.IsNullRef( ref MemoryMarshal.GetReference( materials ) );
		if ( hasMaterials && materials.Length != count )
			throw new ArgumentOutOfRangeException( $"Material data length is {materials.Length}, should be {count}" );

		if ( _type != PhysicsBodyType.Static )
		{
			Log.Warning( "Unable to create heightfield shape, heightfields need a static body" );
			return null;
		}

		var surfaces = new Surface[surfaceIndices.Length];
		for ( var i = 0; i < surfaces.Length; i++ )
			surfaces[i] = Surface.All.GetValueOrDefault( surfaceIndices[i] );

		var geometry = Box3DShape.Geometry.FromHeightField( heights, hasMaterials ? materials : default, sizeX, sizeY, sizeScale, heightScale );
		if ( geometry.IsFallback ) Log.Warning( "Unable to create heightfield shape" );
		return AddShape( geometry, true, surfaces );
	}

	public override void ClearShapes()
	{
		_ = Live;
		if ( _shapes.Count == 0 ) return;

		foreach ( var shape in _shapes.ToArray() )
			RemoveShape( shape );

		RebuildMass();
	}

	internal override void RemoveShape( PhysicsShape shape )
	{
		if ( !IsValid || shape?._shape is not Box3DShape { IsValid: true } own || own.Parent != this ) return;

		RemoveShape( own );
		RebuildMass();
	}

	void RemoveShape( Box3DShape shape )
	{
		_shapes.Remove( shape );
		_world.UnregisterShape( shape );
		shape.Destroy();
		PersistsChanged();
	}

	/// <summary>
	/// Whether any of our shapes want to hear about contacts for as long as they last.
	/// </summary>
	internal void PersistsChanged()
	{
		if ( _shapes.Any( x => x.EnableTouchPersists ) ) _world.PersistBodies.Add( this );
		else _world.PersistBodies.Remove( this );
	}

	public override bool EnableTouch
	{
		get => _shapes.Any( x => x.EnableTouch );
		set
		{
			foreach ( var shape in _shapes ) shape.EnableTouch = value;
		}
	}

	internal override void ResetProxy()
	{
		foreach ( var shape in _shapes ) shape.Refilter();
	}

	public override string SurfaceMaterial
	{
		get => base.SurfaceMaterial;
		set
		{
			foreach ( var shape in _shapes ) shape.SurfaceMaterial = value;
		}
	}

	public override Surface Surface
	{
		get => base.Surface;
		set
		{
			if ( _surface == value ) return;

			_surface = value;
			foreach ( var shape in _shapes ) shape.Surface = value;
		}
	}
}
