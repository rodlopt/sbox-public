using System.Runtime.InteropServices;
using Borealis.Source2.Models;

namespace Sandbox.Portable;

/// <summary>
/// A model the engine is putting together.
/// </summary>
internal sealed class PortableBuilder : IDisposable
{
	public List<string> Groups { get; } = [];
	public ulong DefaultGroups { get; set; } = ulong.MaxValue;
	public List<(IntPtr Mesh, ulong Groups, int Lods)> Meshes { get; } = [];
	public List<PortableBone> Bones { get; } = [];
	public List<PortableAttachment> Attachments { get; } = [];
	public List<PortableMaterialGroup> MaterialGroups { get; } = [];
	public List<IntPtr> MaterialGroupHandles { get; } = [];
	public float[] LodDistances { get; } = new float[8];
	public BBox? ViewBounds { get; set; }
	public string KeyValues { get; set; } = "";
	public IntPtr Physics { get; set; }

	public void Dispose()
	{
		foreach ( var (mesh, _, _) in Meshes ) Handle.Release( mesh );
		foreach ( var group in MaterialGroupHandles ) Handle.Release( group );
		foreach ( var slot in MaterialGroups.SelectMany( x => x.Materials ) ) slot.Dispose();
		Handle.Release( Physics );
	}
}

internal sealed class PortableMaterialGroup
{
	public string Name { get; set; }
	public List<MaterialSlot> Materials { get; } = [];
}

static unsafe partial class PortableEngine
{
	static void InstallModelBuilder()
	{
		NativeEngine.ModelBuilder.__N.CModelBuilder_Create = &BuilderCreate;
		NativeEngine.ModelBuilder.__N.CModelBuilder_DeleteThis = &HandleRelease;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetMass = &BuilderFloat;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetMaxEyeDeflection = &BuilderFloat;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetEyePosition = &BuilderVector;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetHullBounds = &BuilderHullBounds;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetViewBounds = &BuilderViewBounds;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetModelKeyValueText = &BuilderKeyValues;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetLODSwitchDistance = &BuilderLodDistance;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AddMeshGroup = &BuilderAddGroup;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetDefaultMeshGroupMask = &BuilderDefaultGroups;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AddRunTimeMesh = &BuilderAddMesh;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AddRunTimeBone = &BuilderAddBone;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AddRunTimeAttachment = &BuilderAddAttachment;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AddMaterialGroup = &BuilderAddMaterialGroup;
		NativeEngine.ModelBuilder.__N.CModelBuilder_SetPhysics_Runtime = &BuilderPhysics;
		NativeEngine.ModelBuilder.__N.CModelBuilder_AppendSkeletonsFromChildResources = &BuilderChildSkeletons;
		NativeEngine.ModelBuilder.__N.CModelBuilder_CreateRuntimeModel = &BuilderFinish;
		CBuilderMaterialGroup.__N.CBldrMtrlGrp_SetName = &MaterialGroupName;
		CBuilderMaterialGroup.__N.CBldrMtrlGrp_AddMaterial = &MaterialGroupAdd;

		RuntimeModels.Maker = RenderModel;
	}

	static PortableBuilder Builder( IntPtr self ) => Handle.Get<PortableBuilder>( self );

	[UnmanagedCallersOnly] static IntPtr BuilderCreate() => Handle.Make( new PortableBuilder() );
	[UnmanagedCallersOnly] static void BuilderFloat( IntPtr self, float value ) { }
	[UnmanagedCallersOnly] static void BuilderVector( IntPtr self, Vector3* value ) { }
	[UnmanagedCallersOnly] static void BuilderHullBounds( IntPtr self, Vector3* mins, Vector3* maxs ) { }
	[UnmanagedCallersOnly] static void BuilderViewBounds( IntPtr self, Vector3* mins, Vector3* maxs ) => Builder( self ).ViewBounds = *mins == *maxs ? null : new BBox( *mins, *maxs );
	[UnmanagedCallersOnly] static void BuilderKeyValues( IntPtr self, IntPtr text ) => Builder( self ).KeyValues = Text.From( text );
	[UnmanagedCallersOnly] static void BuilderDefaultGroups( IntPtr self, ulong mask ) => Builder( self ).DefaultGroups = mask;
	[UnmanagedCallersOnly] static void BuilderChildSkeletons( IntPtr self, int value ) { }
	[UnmanagedCallersOnly] static void BuilderAddMesh( IntPtr self, IntPtr mesh, ulong groups, int lods ) => Builder( self ).Meshes.Add( (Handle.Copy( mesh ), groups, lods) );

	[UnmanagedCallersOnly]
	static void BuilderLodDistance( IntPtr self, int lod, float distance )
	{
		if ( (uint)lod < 8 ) Builder( self ).LodDistances[lod] = distance;
	}

	[UnmanagedCallersOnly]
	static int BuilderAddGroup( IntPtr self, IntPtr name )
	{
		var groups = Builder( self ).Groups;
		groups.Add( Text.From( name ) );
		return groups.Count - 1;
	}

	[UnmanagedCallersOnly]
	static void BuilderAddBone( IntPtr self, IntPtr name, IntPtr parent, Vector3* position, Rotation* rotation, BBox* bounds )
	{
		var builder = Builder( self );
		var parentName = Text.From( parent );
		var parentIndex = string.IsNullOrEmpty( parentName ) ? -1 : builder.Bones.FindIndex( x => string.Equals( x.Name, parentName, StringComparison.OrdinalIgnoreCase ) );
		builder.Bones.Add( new PortableBone( Text.From( name ), parentIndex, new Transform( *position, *rotation ), bounds->Size.Length * 0.5f ) { Bounds = *bounds } );
	}

	[UnmanagedCallersOnly]
	static void BuilderAddAttachment( IntPtr self, IntPtr name, IntPtr bone, Vector3* position, Rotation* rotation, float weight, int ignoreRotation )
	{
		var attachments = Builder( self ).Attachments;
		var added = new PortableAttachment( Text.From( name ), Text.From( bone ), new Transform( *position, *rotation ) );
		if ( !attachments.Any( x => string.Equals( x.Name, added.Name, StringComparison.OrdinalIgnoreCase ) ) ) attachments.Add( added );
	}

	[UnmanagedCallersOnly]
	static IntPtr BuilderAddMaterialGroup( IntPtr self )
	{
		var group = new PortableMaterialGroup();
		var handle = Handle.Make( group );
		Builder( self ).MaterialGroups.Add( group );
		Builder( self ).MaterialGroupHandles.Add( handle );
		return handle;
	}

	[UnmanagedCallersOnly] static void MaterialGroupName( IntPtr self, IntPtr name ) => Handle.Get<PortableMaterialGroup>( self ).Name = Text.From( name );
	[UnmanagedCallersOnly] static void MaterialGroupAdd( IntPtr self, IntPtr material ) => Handle.Get<PortableMaterialGroup>( self ).Materials.Add( new MaterialSlot( material ) );

	[UnmanagedCallersOnly]
	static void BuilderPhysics( IntPtr self, IntPtr bodies )
	{
		var builder = Builder( self );
		Handle.Release( builder.Physics );
		builder.Physics = Try( () => FinishPhysics( Handle.Get<PortableBodies>( bodies ), "" ), IntPtr.Zero, "Making physics" );
	}

	[UnmanagedCallersOnly]
	static IntPtr BuilderFinish( IntPtr self, IntPtr name, int procedural )
	{
		var builder = Builder( self );
		var path = Text.From( name );
		return Try( () => FinishModel( builder, path ), IntPtr.Zero, $"Making {path}" );
	}

	static IntPtr FinishModel( PortableBuilder builder, string name )
	{
		var meshes = builder.Meshes.Select( x => (Mesh( x.Mesh ), x.Groups, (byte)x.Lods) ).ToList();
		var stand = meshes.Select( x => new ModelMesh { Name = x.Item1.Name, MeshGroupMask = x.Groups } ).ToArray();
		var last = Array.FindLastIndex( builder.LodDistances, x => x > 0 );

		return Finish( new PortableModel
		{
			Name = name,
			IsProcedural = true,
			Meshes = meshes,
			MeshHandles = [.. builder.Meshes.Select( x => Handle.Copy( x.Mesh ) )],
			MeshGroups = [.. builder.Groups],
			DefaultMeshGroups = builder.DefaultGroups,
			BodyGroups = ModelFile.MakeBodyGroups( builder.Groups, stand ),
			MaterialGroups = [.. builder.MaterialGroups.Select( x => (x.Name, x.Materials.Select( m => m.Copy() ).ToList()) )],
			LodDistances = builder.LodDistances[..(last + 1)],
			LodCount = last + 1,
			Bones = [.. builder.Bones],
			Attachments = [.. builder.Attachments],
			ViewBounds = builder.ViewBounds,
			KeyValues = builder.KeyValues ?? "",
			Physics = Handle.Copy( builder.Physics ),
		} );
	}

	/// <summary>
	/// The renderer's model of one made in code: its draws from here, its vertices from the engine's meshes.
	/// </summary>
	static ModelFile RenderModel( Model model )
	{
		var made = Model( model.native );
		var buffers = model.BuilderMeshes;
		var meshes = new List<ModelMesh>();
		var bones = new List<int[]>();
		for ( var i = 0; i < made.Meshes.Count && i < buffers.Length; i++ )
		{
			var (mesh, groups, lods) = made.Meshes[i];
			var snapshot = buffers[i].SnapshotRenderBuffers();
			var streams = snapshot.Vertices.Select( ( _, slot ) => (slot, 0) ).ToArray();
			var packed = snapshot.Vertices.Select( x => x.Find( "NORMAL" ) ).FirstOrDefault( x => x is not null )?.PacksTangentFrame == true;
			var draws = mesh.Draws.Select( ( x, number ) => new MeshDrawCall
			{
				Primitive = x.Primitive,
				BaseVertex = x.BaseVertex,
				VertexCount = x.VertexCount,
				StartIndex = x.StartIndex,
				IndexCount = x.IndexCount,
				UvDensity = x.UvDensity,
				Tint = System.Numerics.Vector3.One,
				Material = x.Material?.Name ?? "",
				VertexBuffers = streams,
				IndexBuffer = (0, 0),
				Flags = x.Flags,
				CompressedTangentFrame = packed,
				CullDataIndex = -1,
			} ).ToList();

			// Imported meshes name the bones they use. The rest have them all
			var palette = made.Bones.Count == 0 ? [] : buffers[i].BonePalette ?? [.. Enumerable.Range( 0, made.Bones.Count )];
			var skin = palette.Select( x => made.Bones[Math.Max( x, 0 )] ).Select( x =>
			{
				System.Numerics.Matrix4x4.Invert( Pose( x.Model ), out var inverse );
				return new MeshBone( x.Name, x.Parent < 0 ? "" : made.Bones[x.Parent].Name, inverse );
			} ).ToArray();

			bones.Add( palette );
			meshes.Add( ModelMesh.Make( mesh.Name, i, groups, lods, mesh.Mins, mesh.Maxs, draws, snapshot, skin, buffers[i].BoneWeightCount ?? 4, buffers[i].RenderMorphs() ) );
		}

		var skeleton = new ModelSkeleton
		{
			Names = [.. made.Bones.Select( x => x.Name )],
			Parents = [.. made.Bones.Select( x => x.Parent )],
			Flags = new uint[made.Bones.Count],
			Spheres = [.. made.Bones.Select( x => x.Radius )],
			Positions = [.. made.Bones.Select( ( _, i ) => (System.Numerics.Vector3)made.ParentSpace( i ).Position )],
			Rotations = [.. made.Bones.Select( ( _, i ) => (System.Numerics.Quaternion)made.ParentSpace( i ).Rotation )],
		};

		return ModelFile.Make( made.Name, meshes, bones, made.MeshGroups, made.DefaultMeshGroups,
			[.. made.MaterialGroups.Select( x => new MaterialGroup( x.Name, [.. x.Materials.Select( m => m.Name ?? "" )] ) )], made.LodDistances, skeleton );
	}

	static System.Numerics.Matrix4x4 Pose( Transform place )
		=> System.Numerics.Matrix4x4.CreateFromQuaternion( place.Rotation ) * System.Numerics.Matrix4x4.CreateTranslation( place.Position );
}
