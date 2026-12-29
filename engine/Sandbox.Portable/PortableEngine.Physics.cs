using System.Runtime.InteropServices;

namespace Sandbox.Portable;

/// <summary>
/// Bodies and joints the engine describes one by one, before they're a model's physics.
/// </summary>
internal sealed class PortableBodies : IDisposable
{
	public IntPtr[] Bodies { get; init; }
	public IntPtr[] Joints { get; init; }
	public List<int> Surfaces { get; } = [];

	public void Dispose()
	{
		foreach ( var handle in Bodies.Concat( Joints ) ) Handle.Release( handle );
	}
}

internal sealed class PortableBody : IDisposable
{
	public string Bone { get; set; } = "";
	public Transform BindPose { get; set; } = Transform.Zero;
	public uint Surface { get; set; }
	public List<IntPtr> Spheres { get; } = [];
	public List<IntPtr> Capsules { get; } = [];
	public List<IntPtr> Hulls { get; } = [];
	public List<IntPtr> Meshes { get; } = [];
	public IEnumerable<IntPtr> Shapes => Spheres.Concat( Capsules ).Concat( Hulls ).Concat( Meshes );

	public void Dispose()
	{
		foreach ( var shape in Shapes ) Handle.Release( shape );
	}
}

internal sealed class PortableShape
{
	public Vector3[] Points { get; init; } = [];
	public int[] Indices { get; init; } = [];
	public byte[] Materials { get; init; } = [];
	public BBox Bounds { get; init; }
}

internal sealed class PortablePhysics : IDisposable
{
	public string Name { get; init; }
	public IntPtr[] Bodies { get; init; }
	public IntPtr[] Joints { get; init; }
	public IntPtr[] Surfaces { get; init; }
	public BBox Bounds { get; init; }

	public void Dispose()
	{
		foreach ( var handle in Bodies.Concat( Joints ) ) Handle.Release( handle );
	}
}

static unsafe partial class PortableEngine
{
	static readonly List<IntPtr> surfaces = [];
	static readonly Dictionary<uint, int> surfaceIndices = [];

	sealed record SurfaceBlock( NativeText Name, uint Hash );

	static void InstallPhysics()
	{
		NativeEngine.g_pPhysicsSystem.__N.g_pPhysicsSystem_GetSurfacePropertyController = &SurfaceController;
		NativeEngine.g_pPhysicsSystem.__N.g_pPhysicsSystem_UpdateSurfaceProperties = &MeshNothing;
		NativeEngine.IPhysSurfacePropertyController.__N.PhysSrfcPrprtyCn_AddProperty = &SurfaceAdd;
		NativeEngine.IPhysSurfacePropertyController.__N.PhysSrfcPrprtyCn_GetSurfacePropCount = &SurfaceCount;
		NativeEngine.IPhysSurfacePropertyController.__N.PhysSrfcPrprtyCn_GetSurfaceProperty = &SurfaceAt;
		NativeEngine.CPhysSurfaceProperties.__N.CPhysSrfcPrprts_UpdatePhysics = &SurfaceUpdate;

		CPhysBodyDescArray.__N.CPhysBdyDscrry_Create = &BodiesCreate;
		CPhysBodyDescArray.__N.CPhysBdyDscrry_DeleteThis = &HandleRelease;
		CPhysBodyDescArray.__N.CPhysBdyDscrry_Get = &BodiesGet;
		CPhysBodyDescArray.__N.CPhysBdyDscrry_GetJoint = &BodiesJoint;
		CPhysBodyDescArray.__N.CPhysBdyDscrry_AddSurface = &BodiesSurface;
		CPhysBodyDesc.__N.CPhysBodyDesc_SetBoneName = &BodyBone;
		CPhysBodyDesc.__N.CPhysBodyDesc_SetSurface = &BodySurface;
		CPhysBodyDesc.__N.CPhysBodyDesc_SetBindPose = &BodyPose;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddSphere = &BodySphere;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddCapsule = &BodyCapsule;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddBox = &BodyBox;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddHull = &BodyHull;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddHull_1 = &BodySimpleHull;
		CPhysBodyDesc.__N.CPhysBodyDesc_AddMesh = &BodyMesh;

		NativeGlue.Resources.__N.Glue_Resources_GetPhysics = &GetPhysics;
		CPhysicsData.__N.CPhysicsData_GetResourceName = &PhysicsName;
		CPhysicsData.__N.CPhysicsData_GetChecksum = &PhysicsChecksum;
		CPhysicsData.__N.CPhysicsData_GetBoneCount = &PhysicsBodyCount;
		CPhysicsData.__N.CPhysicsData_GetPartCount = &PhysicsBodyCount;
		CPhysicsData.__N.CPhysicsData_GetBoneName = &PhysicsBone;
		CPhysicsData.__N.CPhysicsData_GetBoneHash = &PhysicsBoneHash;
		CPhysicsData.__N.CPhysicsData_GetBindPose = &PhysicsPose;
		CPhysicsData.__N.CPhysicsData_GetPart = &PhysicsBody;
		CPhysicsData.__N.CPhysicsData_GetSurfaceProperties = &PhysicsSurface;
		CPhysicsData.__N.CPhysicsData_GetSurfacePropertiesCount = &PhysicsSurfaceCount;
		CPhysicsData.__N.CPhysicsData_GetCollisionAttributeCount = &ModelZero;
		CPhysicsData.__N.CPhysicsData_GetJointCount = &PhysicsJointCount;
		CPhysicsData.__N.CPhysicsData_GetJoint = &PhysicsJoint;

		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetSphereCount = &PartSpheres;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetSphere = &PartSphere;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetCapsuleCount = &PartCapsules;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetCapsule = &PartCapsule;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetHullCount = &PartHulls;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetHull = &PartHull;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetMeshCount = &PartMeshes;
		VPhysXBodyPart_t.__N.VPhysXBodyPart_t_GetMesh = &PartMesh;

		RnHullDesc_t.__N.RnHullDesc_t_GetHull = &Same;
		RnHull_t.__N.RnHull_t_GetVertexCount = &ShapePointCount;
		RnHull_t.__N.RnHull_t_GetVertex = &ShapePoint;
		RnHull_t.__N.RnHull_t_GetEdgeCount = &ShapeEdgeCount;
		RnHull_t.__N.RnHull_t_GetEdgeVertex = (delegate* unmanaged< IntPtr, int, out Vector3, out Vector3, void >)(delegate* unmanaged< IntPtr, int, Vector3*, Vector3*, void >)&ShapeEdge;
		RnHull_t.__N.RnHull_t_GetBbox = &ShapeBounds;
		RnMeshDesc_t.__N.RnMeshDesc_t_GetMesh = &Same;
		RnMesh_t.__N.RnMesh_t_GetVertexCount = &ShapePointCount;
		RnMesh_t.__N.RnMesh_t_GetVertex = &ShapePoint;
		RnMesh_t.__N.RnMesh_t_GetTriangleCount = &ShapeTriangleCount;
		RnMesh_t.__N.RnMesh_t_GetTriangleIndices = (delegate* unmanaged< IntPtr, int, out int, out int, out int, void >)(delegate* unmanaged< IntPtr, int, int*, int*, int*, void >)&ShapeIndices;
		RnMesh_t.__N.RnMesh_t_GetTriangle = (delegate* unmanaged< IntPtr, int, out Vector3, out Vector3, out Vector3, void >)(delegate* unmanaged< IntPtr, int, Vector3*, Vector3*, Vector3*, void >)&ShapeTriangle;
		RnMesh_t.__N.RnMesh_t_GetTriangleMaterial = &ShapeMaterial;
		RnMesh_t.__N.RnMesh_t_GetMaterialCount = &ShapeMaterialCount;
		RnMesh_t.__N.RnMesh_t_GetBbox = &ShapeBounds;
	}

	[UnmanagedCallersOnly] static IntPtr Same( IntPtr self ) => self;

	// The engine only keeps the controller to add surfaces with. There's one
	[UnmanagedCallersOnly] static IntPtr SurfaceController() => 1;
	[UnmanagedCallersOnly] static int SurfaceCount( IntPtr self ) => surfaces.Count;
	[UnmanagedCallersOnly] static IntPtr SurfaceAt( IntPtr self, int index ) => surfaces.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static void SurfaceUpdate( IntPtr self, float friction, float elasticity, float density, float rolling, float bounce ) { }

	[UnmanagedCallersOnly]
	static IntPtr SurfaceAdd( IntPtr self, IntPtr name, IntPtr baseName, IntPtr description )
	{
		var hash = StringToken.FindOrCreate( Text.From( name ) );
		lock ( surfaces )
		{
			if ( surfaceIndices.TryGetValue( hash, out var known ) ) return surfaces[known];

			var text = new NativeText( Text.From( name ) );
			var handle = Handle.Make( new SurfaceBlock( text, hash ), block: Block.Surface );
			((delegate* unmanaged< IntPtr, byte*, int, uint, int, void >)Native( "SurfaceDescribe" ))( handle, text.Pointer, text.Length, hash, surfaces.Count );
			surfaceIndices[hash] = surfaces.Count;
			surfaces.Add( handle );
			return handle;
		}
	}

	[UnmanagedCallersOnly]
	static IntPtr BodiesCreate( int bodies, int joints ) => Handle.Make( new PortableBodies
	{
		Bodies = [.. Enumerable.Range( 0, bodies ).Select( _ => MakeBody() )],
		Joints = [.. Enumerable.Range( 0, joints ).Select( _ => Handle.Make( null, block: Block.Joint ) )],
	} );

	static IntPtr MakeBody()
	{
		var handle = Handle.Make( new PortableBody(), block: Block.Body );
		new VPhysXBodyPart_t( handle ).m_flGravityScale = 1;
		return handle;
	}

	[UnmanagedCallersOnly] static IntPtr BodiesGet( IntPtr self, int index ) => Handle.Get<PortableBodies>( self ).Bodies.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static IntPtr BodiesJoint( IntPtr self, int index ) => Handle.Get<PortableBodies>( self ).Joints.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static void BodiesSurface( IntPtr self, int surface ) => Handle.Get<PortableBodies>( self ).Surfaces.Add( surface );

	static PortableBody Body( IntPtr self ) => Handle.Get<PortableBody>( self );

	[UnmanagedCallersOnly] static void BodyBone( IntPtr self, IntPtr name ) => Body( self ).Bone = Text.From( name ) ?? "";
	[UnmanagedCallersOnly] static void BodySurface( IntPtr self, StringToken surface ) => Body( self ).Surface = surface.Value;
	[UnmanagedCallersOnly] static void BodyPose( IntPtr self, Transform* pose ) => Body( self ).BindPose = *pose;

	static IntPtr MakeShape( PortableShape shape ) => Handle.Make( shape, block: Block.Shape );

	[UnmanagedCallersOnly]
	static void BodySphere( IntPtr self, Sphere* sphere )
	{
		var shape = MakeShape( new PortableShape { Bounds = new BBox( sphere->Center - sphere->Radius, sphere->Center + sphere->Radius ) } );
		new RnSphereDesc_t( shape ).m_Sphere = *sphere;
		Body( self ).Spheres.Add( shape );
	}

	[UnmanagedCallersOnly]
	static void BodyCapsule( IntPtr self, Capsule* capsule )
	{
		var bounds = new BBox( Vector3.Min( capsule->CenterA, capsule->CenterB ) - capsule->Radius, Vector3.Max( capsule->CenterA, capsule->CenterB ) + capsule->Radius );
		var shape = MakeShape( new PortableShape { Bounds = bounds } );
		new RnCapsuleDesc_t( shape ).m_Capsule = *capsule;
		Body( self ).Capsules.Add( shape );
	}

	static void AddHull( IntPtr self, ReadOnlySpan<Vector3> points, Transform place )
	{
		var moved = new Vector3[points.Length];
		for ( var i = 0; i < moved.Length; i++ ) moved[i] = place.PointToWorld( points[i] );
		Body( self ).Hulls.Add( MakeShape( new PortableShape { Points = moved, Bounds = BBox.FromPoints( moved ) } ) );
	}

	[UnmanagedCallersOnly]
	static void BodyBox( IntPtr self, Vector3* extents, Transform* place )
	{
		Span<Vector3> corners = stackalloc Vector3[8];
		for ( var i = 0; i < 8; i++ )
			corners[i] = new Vector3( (i & 1) == 0 ? -extents->x : extents->x, (i & 2) == 0 ? -extents->y : extents->y, (i & 4) == 0 ? -extents->z : extents->z );
		AddHull( self, corners, *place );
	}

	[UnmanagedCallersOnly] static void BodyHull( IntPtr self, IntPtr points, int count, Transform* place ) => AddHull( self, new( (void*)points, count ), *place );

	// Box3D simplifies a hull to what it can take when it makes one
	[UnmanagedCallersOnly]
	static void BodySimpleHull( IntPtr self, IntPtr points, int count, Transform* place, float angle, float distance, int faces, int edges, int vertices, int method )
		=> AddHull( self, new( (void*)points, count ), *place );

	[UnmanagedCallersOnly]
	static void BodyMesh( IntPtr self, IntPtr vertices, uint vertexCount, IntPtr indices, uint indexCount, IntPtr materials )
	{
		var points = new ReadOnlySpan<Vector3>( (void*)vertices, (int)vertexCount ).ToArray();
		Body( self ).Meshes.Add( MakeShape( new PortableShape
		{
			Points = points,
			Indices = new ReadOnlySpan<int>( (void*)indices, (int)indexCount ).ToArray(),
			Materials = materials == IntPtr.Zero ? [] : new ReadOnlySpan<byte>( (void*)materials, (int)indexCount / 3 ).ToArray(),
			Bounds = BBox.FromPoints( points ),
		} ) );
	}

	[UnmanagedCallersOnly]
	static IntPtr BuildPhysics( IntPtr bodies ) => Try( () => FinishPhysics( Handle.Get<PortableBodies>( bodies ), "" ), IntPtr.Zero, "Making physics" );

	/// <summary>
	/// The bodies and joints as physics, which keeps them.
	/// </summary>
	static IntPtr FinishPhysics( PortableBodies made, string name )
	{
		// The surfaces its triangles use come first, in their order. Then each body's own
		var table = made.Surfaces.Select( x => surfaces.ElementAtOrDefault( x ) ).ToList();
		BBox? bounds = null;
		foreach ( var handle in made.Bodies )
		{
			var body = Body( handle );
			var surface = surfaceIndices.TryGetValue( body.Surface, out var index ) ? surfaces[index]
				: surfaceIndices.TryGetValue( StringToken.FindOrCreate( "default" ), out index ) ? surfaces[index] : IntPtr.Zero;
			var slot = table.IndexOf( surface );
			if ( slot < 0 )
			{
				slot = table.Count;
				table.Add( surface );
			}

			foreach ( var shape in body.Shapes )
			{
				new RnHullDesc_t( shape ).m_nSurfacePropertyIndex = (uint)slot;
				var box = Handle.Get<PortableShape>( shape ).Bounds.Transform( body.BindPose );
				bounds = bounds?.AddBBox( box ) ?? box;
			}
		}

		return Handle.Make( new PortablePhysics
		{
			Name = name,
			Bodies = [.. made.Bodies.Select( Handle.Copy )],
			Joints = [.. made.Joints.Select( Handle.Copy )],
			Surfaces = [.. table],
			Bounds = bounds ?? default,
		} );
	}

	/// <summary>
	/// The physics of a file, read as the engine reads that of a model from another game. Null for none.
	/// </summary>
	static IntPtr MakePhysics( string name, List<Dictionary<string, object>> groups )
	{
		if ( groups.Count == 0 ) return IntPtr.Zero;

		var builder = Sandbox.Model.Builder;
		var (count, offset) = (0, 0);
		Dictionary<int, Vector3> centers = null;
		foreach ( var group in groups ) count += VmdlImporter.AddPhysics( builder, group, count, ref centers, null, ref offset );

		var bodies = builder.CreatePhysicsBodies();
		if ( bodies.IsNull ) return IntPtr.Zero;

		foreach ( var (index, center) in centers ?? [] )
		{
			var body = new VPhysXBodyPart_t( Handle.Get<PortableBodies>( bodies ).Bodies[index] );
			body.m_bOverrideMassCenter = true;
			body.m_vMassCenterOverride = center;
		}

		var physics = FinishPhysics( Handle.Get<PortableBodies>( bodies ), name );
		bodies.DeleteThis();
		return physics;
	}

	[UnmanagedCallersOnly]
	static IntPtr GetPhysics( IntPtr path, Guid guid )
	{
		var name = Key( Text.From( path ) ?? "" );
		return Try( () => ReadFile( name ) is { } file ? MakePhysics( name, [Borealis.Source2.Resources.ResourceFile.Read( file ).ReadData()] ) : IntPtr.Zero, IntPtr.Zero, $"Reading {name}" );
	}

	static PortablePhysics Physics( IntPtr self ) => Handle.Get<PortablePhysics>( self );

	[UnmanagedCallersOnly] static InteropData PhysicsName( IntPtr self ) => Text.To( Physics( self ).Name );
	[UnmanagedCallersOnly] static uint PhysicsChecksum( IntPtr self ) => 0;
	[UnmanagedCallersOnly] static int PhysicsBodyCount( IntPtr self ) => Physics( self ).Bodies.Length;
	[UnmanagedCallersOnly] static IntPtr PhysicsBody( IntPtr self, int index ) => Physics( self ).Bodies.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static InteropData PhysicsBone( IntPtr self, int index ) => Text.To( Body( Physics( self ).Bodies.ElementAtOrDefault( index ) )?.Bone );
	[UnmanagedCallersOnly] static uint PhysicsBoneHash( IntPtr self, int index ) => StringToken.FindOrCreate( Body( Physics( self ).Bodies.ElementAtOrDefault( index ) )?.Bone );
	[UnmanagedCallersOnly] static Transform PhysicsPose( IntPtr self, int index ) => Body( Physics( self ).Bodies.ElementAtOrDefault( index ) )?.BindPose ?? Transform.Zero;
	[UnmanagedCallersOnly] static int PhysicsSurfaceCount( IntPtr self ) => Physics( self ).Surfaces.Length;
	[UnmanagedCallersOnly] static IntPtr PhysicsSurface( IntPtr self, int index ) => Physics( self ).Surfaces.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static int PhysicsJointCount( IntPtr self ) => Physics( self ).Joints.Length;
	[UnmanagedCallersOnly] static IntPtr PhysicsJoint( IntPtr self, int index ) => Physics( self ).Joints.ElementAtOrDefault( index );

	[UnmanagedCallersOnly] static int PartSpheres( IntPtr self ) => Body( self ).Spheres.Count;
	[UnmanagedCallersOnly] static IntPtr PartSphere( IntPtr self, int index ) => Body( self ).Spheres.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static int PartCapsules( IntPtr self ) => Body( self ).Capsules.Count;
	[UnmanagedCallersOnly] static IntPtr PartCapsule( IntPtr self, int index ) => Body( self ).Capsules.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static int PartHulls( IntPtr self ) => Body( self ).Hulls.Count;
	[UnmanagedCallersOnly] static IntPtr PartHull( IntPtr self, int index ) => Body( self ).Hulls.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static int PartMeshes( IntPtr self ) => Body( self ).Meshes.Count;
	[UnmanagedCallersOnly] static IntPtr PartMesh( IntPtr self, int index ) => Body( self ).Meshes.ElementAtOrDefault( index );

	static PortableShape Shape( IntPtr self ) => Handle.Get<PortableShape>( self );

	[UnmanagedCallersOnly] static int ShapePointCount( IntPtr self ) => Shape( self ).Points.Length;
	[UnmanagedCallersOnly] static Vector3 ShapePoint( IntPtr self, int index ) => Shape( self ).Points.ElementAtOrDefault( index );
	[UnmanagedCallersOnly] static BBox ShapeBounds( IntPtr self ) => Shape( self ).Bounds;

	// Only the editor draws a hull's edges
	[UnmanagedCallersOnly] static int ShapeEdgeCount( IntPtr self ) => 0;
	[UnmanagedCallersOnly] static void ShapeEdge( IntPtr self, int index, Vector3* a, Vector3* b ) => (*a, *b) = (default, default);
	[UnmanagedCallersOnly] static int ShapeTriangleCount( IntPtr self ) => Shape( self ).Indices.Length / 3;
	[UnmanagedCallersOnly] static int ShapeMaterialCount( IntPtr self ) => Shape( self ).Materials is { Length: > 0 } used ? used.Max() + 1 : 0;
	[UnmanagedCallersOnly] static int ShapeMaterial( IntPtr self, int triangle ) => Shape( self ).Materials.ElementAtOrDefault( triangle );

	[UnmanagedCallersOnly]
	static void ShapeIndices( IntPtr self, int triangle, int* a, int* b, int* c )
	{
		var indices = Shape( self ).Indices;
		(*a, *b, *c) = (indices[triangle * 3], indices[triangle * 3 + 1], indices[triangle * 3 + 2]);
	}

	[UnmanagedCallersOnly]
	static void ShapeTriangle( IntPtr self, int triangle, Vector3* a, Vector3* b, Vector3* c )
	{
		var shape = Shape( self );
		(*a, *b, *c) = (shape.Points[shape.Indices[triangle * 3]], shape.Points[shape.Indices[triangle * 3 + 1]], shape.Points[shape.Indices[triangle * 3 + 2]]);
	}
}
