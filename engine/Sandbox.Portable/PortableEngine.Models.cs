using System.Runtime.InteropServices;
using Borealis.Source2.Models;
using NativeEngine;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	static readonly Dictionary<string, IntPtr> models = [];

	static void InstallModels()
	{
		NativeGlue.Resources.__N.Glue_Resources_GetModel = &GetModel;
		NativeGlue.Resources.__N.Glue_Resources_GetModelResourceName = &ModelName;
		NativeGlue.Resources.__N.Glue_Resources_IsModelProcedural = &ModelIsProcedural;

		IModel.__N.CModel_GetModelName = &ModelName;
		IModel.__N.CModel_GetBaseModelName = &ModelNoName;
		IModel.__N.CModel_GetSkeletonName = &ModelNoName;
		IModel.__N.CModel_GetAnimationGraphName = &ModelNoName;
		IModel.__N.CModel_GetBaseModel = &ModelNothing;
		IModel.__N.CModel_GetAnimationGraph = &ModelNothing;
		IModel.__N.CModel_GetAnimationGraph2 = &ModelNothing;
		IModel.__N.CModel_IsTranslucent = &ModelZero;
		IModel.__N.CModel_IsTranslucentTwoPass = &ModelZero;
		IModel.__N.CModel_NumFlexControllers = &ModelFlexCount;
		IModel.__N.CModel_GetFlexControllerName = &ModelFlexName;
		IModel.__N.CModel_GetVisemeIndex = &ModelNoViseme;
		IModel.__N.CModel_GetNumWeightlists = &ModelZero;
		IModel.__N.CModel_HasAnimationDrivenFlexes = &ModelZero;
		IModel.__N.CModel_FindModelSubKey = &ModelKey;
		IModel.__N.CModel_HasPhysics = &ModelHasPhysics;
		IModel.__N.CModel_GetPhysicsContainer = &ModelPhysics;
		IModel.__N.CModel_GetPhysicsBounds = &ModelPhysicsBounds;
		IModel.__N.CModel_GetMeshBounds = &ModelBounds;
		IModel.__N.CModel_GetModelRenderBounds = &ModelRenderBounds;

		IModel.__N.CModel_NumBones = &ModelBoneCount;
		IModel.__N.CModel_FindBoneIndex = &ModelFindBone;
		IModel.__N.CModel_boneName = &ModelBoneName;
		IModel.__N.CModel_boneParent = &ModelBoneParent;
		IModel.__N.CModel_boneFlags = &ModelBoneFlags;
		IModel.__N.CModel_GetBoneTransform = &ModelBoneTransform;
		IModel.__N.CModel_bonePosParentSpace = &ModelBonePosition;
		IModel.__N.CModel_boneRotParentSpace = &ModelBoneRotation;
		IModel.__N.CModel_GetBoneRenderBounds = (delegate* unmanaged< IntPtr, IntPtr, out Vector3, out Vector3, int >)(delegate* unmanaged< IntPtr, IntPtr, Vector3*, Vector3*, int >)&ModelBoneBounds;
		IModel.__N.CModel_HasSkinnedMeshes = &ModelIsSkinned;

		IModel.__N.CModel_GetNumAttachments = &ModelAttachmentCount;
		IModel.__N.CModel_GetAttachment = &ModelAttachment;
		IModel.__N.CModel_GetAttachmentNameFromIndex = &ModelAttachmentName;
		IModel.__N.CModel_GetAttachmentTransform = (delegate* unmanaged< IntPtr, StringToken, out Transform, int >)(delegate* unmanaged< IntPtr, StringToken, Transform*, int >)&ModelAttachmentTransform;
		CAttachment.__N.CAttachment_GetInfluenceName = &AttachmentBone;
		CAttachment.__N.CAttachment_GetInfluenceOffset = &AttachmentOffset;
		CAttachment.__N.CAttachment_GetInfluenceRotation = &AttachmentRotation;

		IModel.__N.CModel_GetNumBodyParts = &ModelPartCount;
		IModel.__N.CModel_GetBodyPartForName = &ModelFindPart;
		IModel.__N.CModel_GetBodyPartName = &ModelPartName;
		IModel.__N.CModel_GetNumBodyPartMeshes = &ModelPartChoices;
		IModel.__N.CModel_GetBodyPartMask = &ModelPartMask;
		IModel.__N.CModel_GetBodyPartMeshMask = &ModelChoiceMask;
		IModel.__N.CModel_GetBodyPartMeshName = &ModelChoiceName;
		IModel.__N.CModel_FindMeshIndexForMask = &ModelFindChoice;
		IModel.__N.CModel_GetNumMeshGroups = &ModelGroupCount;
		IModel.__N.CModel_GetDefaultMeshGroupMask = &ModelDefaultGroups;
		IModel.__N.CModel_GetMeshGroupMaskForMesh = &ModelMeshGroups;

		IModel.__N.CModel_GetNumMaterialGroups = &ModelMaterialGroupCount;
		IModel.__N.CModel_GetMaterialGroupName = &ModelMaterialGroupName;
		IModel.__N.CModel_GetMaterialGroupIndex = &ModelFindMaterialGroup;
		IModel.__N.CModel_GetNumMaterialsInGroup = &ModelMaterialsInGroup;
		IModel.__N.CModel_GetMaterialInGroup = &ModelMaterialInGroup;
		IModel.__N.CModel_GetMaterialIndexCount = &ModelMaterialCount;
		IModel.__N.CModel_GetMaterialByIndex = &ModelMaterialByIndex;

		IModel.__N.CModel_GetNumMeshes = &ModelMeshCount;
		IModel.__N.CModel_GetMeshName = &ModelMeshName;
		IModel.__N.CModel_GetNumSceneObjects = &ModelSceneObjects;
		IModel.__N.CModel_GetSceneObjectBounds = (delegate* unmanaged< IntPtr, int, int, out Vector3, out Vector3, void >)(delegate* unmanaged< IntPtr, int, int, Vector3*, Vector3*, void >)&ModelSceneObjectBounds;
		IModel.__N.CModel_GetNumDrawCalls = &ModelDrawCount;
		IModel.__N.CModel_GetMaterial = &ModelDrawMaterial;
		IModel.__N.CModel_GetDrawCallFlags = &ModelDrawFlags;
		IModel.__N.CModel_GetDrawCallMaterial = &ModelMeshDrawMaterial;
		IModel.__N.CModel_GetTotalMeshCounts = (delegate* unmanaged< IntPtr, out int, out int, out int, void >)(delegate* unmanaged< IntPtr, int*, int*, int*, void >)&ModelCounts;
		IModel.__N.CModel_GetMeshInfo = (delegate* unmanaged< IntPtr, int, out int, out int, out int, out int, out int, out Vector3, out Vector3, void >)(delegate* unmanaged< IntPtr, int, int*, int*, int*, int*, int*, Vector3*, Vector3*, void >)&ModelMeshInfo;
		IModel.__N.CModel_GetDrawCallInfo = (delegate* unmanaged< IntPtr, int, int, out int, out int, out int, out float, out int, out int, out int, out int, void >)(delegate* unmanaged< IntPtr, int, int, int*, int*, int*, float*, int*, int*, int*, int*, void >)&ModelDrawInfo;
		IModel.__N.CModel_ComputeMaxLODLevelUsedByModel = &ModelMaxLod;
		IModel.__N.CModel_LODLevelForScreenSize = &ModelLod;
		IModel.__N.CModel_GetLODSwitchDistanceCount = &ModelLodDistances;
		IModel.__N.CModel_GetLODSwitchDistance = &ModelLodDistance;

		IModel.__N.CModel_GetNumAnim = &ModelSequenceCount;
		IModel.__N.CModel_GetAnimationName = &ModelSequenceName;
		IModel.__N.CModel_GetHitboxSetCount = &ModelHitboxSets;
		IModel.__N.CModel_GetHitboxSetByIndex = &ModelHitboxSet;
		IModel.__N.CModel_FindHitboxSetByName = &ModelFindHitboxSet;
	}

	/// <summary>
	/// The model's handle, with a reference for whoever asked. A model that isn't there is an error, as engine2's is.
	/// </summary>
	static IntPtr LoadModel( string path )
	{
		var key = Key( path );
		lock ( models )
		{
			if ( models.TryGetValue( key, out var known ) && Handle.TryCopy( known ) ) return known;

			var model = Try( () => ReadModel( key ), null, $"Reading {key}" );
			if ( model is null ) Warn( $"There's no model {key}" );
			return models[key] = Finish( model ?? new PortableModel { Name = key }, error: model is null );
		}
	}

	static IntPtr Finish( PortableModel model, bool error = false )
	{
		var handle = Handle.Make( model, error );
		Handle.DescribeModel( handle, [.. model.Bones.Select( x => x.Name )], model.Meshes.Any( x => x.Mesh.Draws.Count > 0 ) );
		return handle;
	}

	static PortableModel ReadModel( string path )
	{
		if ( ReadFile( path ) is not { } data ) return null;

		var physics = new List<Dictionary<string, object>>();
		var import = new ModelFile.ImportData( physics.Add );
		var file = import.Read( data, ReadFile );
		var pose = file.Skeleton.BindPose();

		return new PortableModel
		{
			Name = path,
			Meshes = [.. file.Meshes.Select( x => (Describe( x ), x.MeshGroupMask, x.LodMask) )],
			MeshGroups = file.MeshGroups,
			DefaultMeshGroups = file.DefaultMeshGroupMask,
			BodyGroups = file.BodyGroups,
			MaterialGroups = [.. file.MaterialGroups.Select( x => (x.Name, x.Materials.Select( m => new MaterialSlot( m ) ).ToList()) )],
			LodDistances = file.LodSwitchDistances,
			LodCount = file.LodCount,
			Bones = [.. pose.Select( ( x, i ) => Bone( file.Skeleton, i, x ) )],
			// Every mesh lists the ones of the whole model
			Attachments = [.. import.Attachments.Select( ReadAttachment ).Where( x => x.Name is not null ).DistinctBy( x => x.Name, StringComparer.OrdinalIgnoreCase )],
			ViewBounds = import.ViewBounds.Mins == import.ViewBounds.Maxs ? null : new BBox( import.ViewBounds.Mins, import.ViewBounds.Maxs ),
			KeyValues = file.KeyValues,
			Physics = Try( () => MakePhysics( path, physics ), IntPtr.Zero, $"Reading the physics of {path}" ),
		};
	}

	static PortableBone Bone( ModelSkeleton skeleton, int index, System.Numerics.Matrix4x4 pose )
	{
		var radius = skeleton.Spheres.ElementAtOrDefault( index );
		var place = new Transform( pose.Translation, System.Numerics.Quaternion.CreateFromRotationMatrix( pose ) );
		return new PortableBone( skeleton.Names[index], skeleton.Parents[index], place, radius ) { Bounds = BBox.FromPositionAndSize( 0, radius * 2 ) };
	}

	static PortableMesh Describe( ModelMesh mesh ) => new()
	{
		Name = mesh.Name,
		Mins = mesh.Mins,
		Maxs = mesh.Maxs,
		BoneCount = mesh.Bones.Count,
		Flexes = [.. mesh.Morphs?.Controllers.Select( x => x.Name ) ?? []],
		Draws = [.. mesh.DrawCalls.Select( x => new PortableDraw
		{
			Material = new MaterialSlot( x.Material ),
			Primitive = x.Primitive,
			SceneObject = x.SceneObject,
			StartIndex = x.StartIndex,
			IndexCount = x.IndexCount,
			BaseVertex = x.BaseVertex,
			VertexCount = x.VertexCount,
			UvDensity = x.UvDensity,
			Flags = x.Flags,
		} )],
	};

	static PortableAttachment ReadAttachment( Dictionary<string, object> entry )
	{
		if ( entry.GetValueOrDefault( "value" ) is Dictionary<string, object> value ) entry = value;
		object At( string key, int index ) => (entry.GetValueOrDefault( key ) as object[])?.ElementAtOrDefault( index );
		(string Bone, Transform Local, float Weight) Influence( int index )
		{
			var bone = At( "m_bInfluenceRootTransform", index ) is true ? "" : At( "m_influenceNames", index ) as string;
			var rotation = At( "m_vInfluenceRotations", index );
			var local = new Transform( Kv.Vector3( At( "m_vInfluenceOffsets", index ) ), rotation is null ? Rotation.Identity : Kv.Quaternion( rotation ) );
			return (bone, local, At( "m_influenceWeights", index ) is { } weight ? Convert.ToSingle( weight ) : index == 0 ? 1 : 0);
		}

		var count = entry.GetValueOrDefault( "m_nInfluences" ) is { } influences ? Math.Max( 1, Convert.ToInt32( influences ) ) : 1;
		var first = Influence( 0 );
		return new PortableAttachment( entry.GetValueOrDefault( "m_name" ) as string, first.Bone, first.Local ) { Influences = [.. Enumerable.Range( 0, count ).Select( Influence )] };
	}

	static PortableModel Model( IntPtr self ) => Handle.Get<PortableModel>( self );

	[UnmanagedCallersOnly] static IntPtr GetModel( IntPtr name, Guid guid ) => LoadModel( Text.From( name ) ?? "" );
	[UnmanagedCallersOnly] static InteropData ModelName( IntPtr self ) => Text.To( Model( self ).Name );
	[UnmanagedCallersOnly] static InteropData ModelNoName( IntPtr self ) => Text.To( "" );
	[UnmanagedCallersOnly] static int ModelIsProcedural( IntPtr self ) => Model( self ).IsProcedural ? 1 : 0;
	[UnmanagedCallersOnly] static IntPtr ModelNothing( IntPtr self ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static int ModelZero( IntPtr self ) => 0;
	[UnmanagedCallersOnly] static int ModelFlexCount( IntPtr self ) => Model( self ).Flexes.Names.Length;
	[UnmanagedCallersOnly] static InteropData ModelFlexName( IntPtr self, int flex ) => Text.To( Model( self ).Flexes.Names.ElementAtOrDefault( flex ) ?? "" );
	[UnmanagedCallersOnly] static int ModelNoViseme( IntPtr self, IntPtr name ) => -1;
	[UnmanagedCallersOnly] static IntPtr ModelKey( IntPtr self, IntPtr name ) => IntPtr.Zero;

	[UnmanagedCallersOnly] static int ModelHasPhysics( IntPtr self ) => Model( self ).Physics != IntPtr.Zero ? 1 : 0;
	[UnmanagedCallersOnly] static IntPtr ModelPhysics( IntPtr self ) => Handle.Copy( Model( self ).Physics );
	[UnmanagedCallersOnly] static BBox ModelPhysicsBounds( IntPtr self ) => Handle.Get<PortablePhysics>( Model( self ).Physics )?.Bounds ?? default;
	[UnmanagedCallersOnly] static BBox ModelBounds( IntPtr self ) => Model( self ).Bounds;
	[UnmanagedCallersOnly] static BBox ModelRenderBounds( IntPtr self ) => Model( self ) is var model && model.ViewBounds is { } view ? view : model.Bounds;

	[UnmanagedCallersOnly] static int ModelBoneCount( IntPtr self ) => Model( self ).Bones.Count;
	[UnmanagedCallersOnly] static int ModelFindBone( IntPtr self, IntPtr name ) => Model( self ).FindBone( Text.From( name ) );
	[UnmanagedCallersOnly] static InteropData ModelBoneName( IntPtr self, int bone ) => Text.To( Model( self ).Bones.ElementAtOrDefault( bone ).Name );
	[UnmanagedCallersOnly] static int ModelBoneParent( IntPtr self, int bone ) => bone >= 0 && bone < Model( self ).Bones.Count ? Model( self ).Bones[bone].Parent : -1;
	[UnmanagedCallersOnly] static long ModelBoneFlags( IntPtr self, int bone ) => 0;
	[UnmanagedCallersOnly] static Transform ModelBoneTransform( IntPtr self, int bone ) => bone >= 0 && bone < Model( self ).Bones.Count ? Model( self ).Bones[bone].Model : Transform.Zero;
	[UnmanagedCallersOnly] static Vector3 ModelBonePosition( IntPtr self, int bone ) => bone >= 0 && bone < Model( self ).Bones.Count ? Model( self ).ParentSpace( bone ).Position : default;
	[UnmanagedCallersOnly] static Rotation ModelBoneRotation( IntPtr self, int bone ) => bone >= 0 && bone < Model( self ).Bones.Count ? Model( self ).ParentSpace( bone ).Rotation : Rotation.Identity;
	[UnmanagedCallersOnly] static int ModelIsSkinned( IntPtr self ) => Model( self ).Meshes.Any( x => x.Mesh.BoneCount > 0 ) ? 1 : 0;

	[UnmanagedCallersOnly]
	static int ModelBoneBounds( IntPtr self, IntPtr name, Vector3* mins, Vector3* maxs )
	{
		var model = Model( self );
		var bone = model.FindBone( Text.From( name ) );
		(*mins, *maxs) = bone < 0 ? (default, default) : (model.Bones[bone].Bounds.Mins, model.Bones[bone].Bounds.Maxs);
		return bone < 0 ? 0 : 1;
	}

	[UnmanagedCallersOnly] static int ModelAttachmentCount( IntPtr self ) => Model( self ).Attachments.Count;
	[UnmanagedCallersOnly] static InteropData ModelAttachmentName( IntPtr self, int index ) => Text.To( Model( self ).Attachments.ElementAtOrDefault( index ).Name );
	[UnmanagedCallersOnly] static InteropData AttachmentBone( IntPtr self, int influence ) => Text.To( Handle.Get<AttachmentBlock>( self ).Attachment.Bone );
	[UnmanagedCallersOnly] static Vector3 AttachmentOffset( IntPtr self, int influence ) => Handle.Get<AttachmentBlock>( self ).Attachment.Local.Position;
	[UnmanagedCallersOnly] static Rotation AttachmentRotation( IntPtr self, int influence ) => Handle.Get<AttachmentBlock>( self ).Attachment.Local.Rotation;

	sealed record AttachmentBlock( PortableAttachment Attachment, NativeText Name ) : IDisposable
	{
		public void Dispose() => Name.Dispose();
	}

	[UnmanagedCallersOnly]
	static IntPtr ModelAttachment( IntPtr self, int index )
	{
		var model = Model( self );
		if ( index < 0 || index >= model.Attachments.Count ) return IntPtr.Zero;

		lock ( model )
		{
			var handles = model.AttachmentHandles ??= new IntPtr[model.Attachments.Count];
			if ( handles[index] != IntPtr.Zero ) return handles[index];

			var attachment = model.Attachments[index];
			var name = new NativeText( attachment.Name );
			handles[index] = Handle.Make( new AttachmentBlock( attachment, name ), block: Block.Attachment );
			((delegate* unmanaged< IntPtr, byte*, int, void >)Native( "AttachmentDescribe" ))( handles[index], name.Pointer, name.Length );
			return handles[index];
		}
	}

	/// <summary>
	/// An attachment in the model's space, in the bind pose.
	/// </summary>
	[UnmanagedCallersOnly]
	static int ModelAttachmentTransform( IntPtr self, StringToken name, Transform* place )
	{
		var model = Model( self );
		*place = Transform.Zero;
		foreach ( var attachment in model.Attachments )
		{
			if ( new StringToken( attachment.Name ) != name ) continue;
			*place = attachment.Place( Transform.Zero, name => model.FindBone( name ) is >= 0 and var bone ? model.Bones[bone].Model : null );
			return 1;
		}

		return 0;
	}

	static BodyGroup Part( IntPtr self, int part ) => Model( self ).BodyGroups.ElementAtOrDefault( part );

	[UnmanagedCallersOnly] static int ModelPartCount( IntPtr self ) => Model( self ).BodyGroups.Count;
	[UnmanagedCallersOnly] static InteropData ModelPartName( IntPtr self, int part ) => Text.To( Part( self, part )?.Name );
	[UnmanagedCallersOnly] static int ModelPartChoices( IntPtr self, int part ) => Part( self, part )?.Choices.Count ?? 0;
	[UnmanagedCallersOnly] static ulong ModelPartMask( IntPtr self, int part ) => Part( self, part )?.Mask ?? 0;
	[UnmanagedCallersOnly] static ulong ModelChoiceMask( IntPtr self, int part, int choice ) => Part( self, part )?.Choices.ElementAtOrDefault( choice ) ?? 0;
	[UnmanagedCallersOnly] static InteropData ModelChoiceName( IntPtr self, int part, int choice ) => Text.To( Part( self, part )?.ChoiceNames.ElementAtOrDefault( choice ) );

	[UnmanagedCallersOnly]
	static int ModelFindPart( IntPtr self, IntPtr name )
	{
		var wanted = Text.From( name );
		return Model( self ).BodyGroups.ToList().FindIndex( x => string.Equals( x.Name, wanted, StringComparison.OrdinalIgnoreCase ) );
	}

	[UnmanagedCallersOnly]
	static int ModelFindChoice( IntPtr self, int part, ulong mask )
	{
		var choices = Part( self, part )?.Choices ?? [];
		for ( var i = 0; i < choices.Count; i++ )
			if ( (choices[i] & mask) != 0 ) return i;
		return -1;
	}

	[UnmanagedCallersOnly] static int ModelGroupCount( IntPtr self ) => Model( self ).MeshGroups.Count;
	[UnmanagedCallersOnly] static ulong ModelDefaultGroups( IntPtr self ) => Model( self ).DefaultMeshGroups;
	[UnmanagedCallersOnly] static ulong ModelMeshGroups( IntPtr self, int mesh ) => mesh >= 0 && mesh < Model( self ).Meshes.Count ? Model( self ).Meshes[mesh].Groups : 0;

	[UnmanagedCallersOnly] static int ModelMaterialGroupCount( IntPtr self ) => Model( self ).MaterialGroups.Count;
	[UnmanagedCallersOnly] static InteropData ModelMaterialGroupName( IntPtr self, int group ) => Text.To( Model( self ).MaterialGroups.ElementAtOrDefault( group ).Name );
	[UnmanagedCallersOnly] static int ModelFindMaterialGroup( IntPtr self, StringToken name ) => Model( self ).MaterialGroups.ToList().FindIndex( x => new StringToken( x.Name ) == name );
	[UnmanagedCallersOnly] static int ModelMaterialsInGroup( IntPtr self, int group ) => Model( self ).MaterialGroups.ElementAtOrDefault( group ).Materials?.Count ?? 0;
	[UnmanagedCallersOnly] static IntPtr ModelMaterialInGroup( IntPtr self, int group, int index ) => Model( self ).MaterialGroups.ElementAtOrDefault( group ).Materials?.ElementAtOrDefault( index )?.Take() ?? IntPtr.Zero;
	[UnmanagedCallersOnly] static int ModelMaterialCount( IntPtr self ) => Model( self ).Materials().Length;
	[UnmanagedCallersOnly] static IntPtr ModelMaterialByIndex( IntPtr self, int index ) => Model( self ).Materials().ElementAtOrDefault( index )?.Take() ?? IntPtr.Zero;

	[UnmanagedCallersOnly] static int ModelMeshCount( IntPtr self ) => Model( self ).Meshes.Count;
	[UnmanagedCallersOnly] static InteropData ModelMeshName( IntPtr self, int mesh ) => Text.To( Model( self ).Mesh( mesh )?.Name );
	[UnmanagedCallersOnly] static int ModelSceneObjects( IntPtr self, int mesh ) => Model( self ).Mesh( mesh ) is { Draws.Count: > 0 } found ? found.Draws.Max( x => x.SceneObject ) + 1 : 0;
	[UnmanagedCallersOnly] static int ModelDrawCount( IntPtr self, int mesh, int sceneObject ) => Model( self ).Mesh( mesh )?.Draws.Count( x => x.SceneObject == sceneObject ) ?? 0;
	[UnmanagedCallersOnly] static IntPtr ModelDrawMaterial( IntPtr self, int mesh, int sceneObject, int draw ) => Model( self ).Draw( mesh, sceneObject, draw )?.Material?.Take() ?? IntPtr.Zero;
	[UnmanagedCallersOnly] static int ModelDrawFlags( IntPtr self, int mesh, int sceneObject, int draw ) => (int)(Model( self ).Draw( mesh, sceneObject, draw )?.Flags ?? 0);
	[UnmanagedCallersOnly] static IntPtr ModelMeshDrawMaterial( IntPtr self, int mesh, int draw ) => Model( self ).Draw( mesh, draw )?.Material?.Take() ?? IntPtr.Zero;

	[UnmanagedCallersOnly]
	static void ModelSceneObjectBounds( IntPtr self, int mesh, int sceneObject, Vector3* mins, Vector3* maxs )
	{
		var found = Model( self ).Mesh( mesh );
		(*mins, *maxs) = found is null ? (default, default) : (found.Mins, found.Maxs);
	}

	static int Triangles( PortableDraw draw ) => draw.Primitive == PrimitiveKind.Triangles ? draw.IndexCount / 3 : draw.Primitive == PrimitiveKind.TriangleStrip ? Math.Max( draw.IndexCount - 2, 0 ) : 0;

	/// <summary>
	/// The vertices a mesh's draws share are counted once.
	/// </summary>
	static int Vertices( PortableMesh mesh ) => mesh.Draws.Select( x => (x.BaseVertex, x.VertexCount) ).Distinct().Sum( x => x.VertexCount );

	[UnmanagedCallersOnly]
	static void ModelCounts( IntPtr self, int* vertices, int* triangles, int* draws )
	{
		var meshes = Model( self ).Meshes;
		*vertices = meshes.Sum( x => Vertices( x.Mesh ) );
		*triangles = meshes.Sum( x => x.Mesh.Draws.Sum( Triangles ) );
		*draws = meshes.Sum( x => x.Mesh.Draws.Count );
	}

	[UnmanagedCallersOnly]
	static void ModelMeshInfo( IntPtr self, int index, int* vertices, int* triangles, int* draws, int* lods, int* translucency, Vector3* mins, Vector3* maxs )
	{
		(*vertices, *triangles, *draws, *lods, *translucency, *mins, *maxs) = (0, 0, 0, 0, 0, default, default);
		var model = Model( self );
		if ( model.Mesh( index ) is not { } mesh ) return;
		(*vertices, *triangles, *draws, *lods, *mins, *maxs) = (Vertices( mesh ), mesh.Draws.Sum( Triangles ), mesh.Draws.Count, model.Meshes[index].Lods, mesh.Mins, mesh.Maxs);
	}

	[UnmanagedCallersOnly]
	static void ModelDrawInfo( IntPtr self, int mesh, int index, int* vertices, int* indices, int* primitive, float* uvDensity, int* instances, int* blended, int* startIndex, int* baseVertex )
	{
		var draw = Model( self ).Draw( mesh, index ) ?? new PortableDraw();
		(*vertices, *indices, *primitive, *uvDensity, *instances, *blended, *startIndex, *baseVertex) = (draw.VertexCount, draw.IndexCount, (int)draw.Primitive, draw.UvDensity, 0, 0, draw.StartIndex, draw.BaseVertex);
	}

	[UnmanagedCallersOnly] static int ModelMaxLod( IntPtr self ) => Math.Max( Model( self ).LodCount - 1, 0 );
	[UnmanagedCallersOnly] static int ModelLodDistances( IntPtr self ) => Model( self ).LodDistances.Count;
	[UnmanagedCallersOnly] static float ModelLodDistance( IntPtr self, int lod ) => Model( self ).LodDistances.ElementAtOrDefault( lod );

	// As ModelFile.LodForScreenSize
	[UnmanagedCallersOnly]
	static int ModelLod( IntPtr self, float screenWidth, float scale )
	{
		var distances = Model( self ).LodDistances;
		var metric = screenWidth > 0 ? 50 / screenWidth : 0;
		var lod = Math.Max( distances.Count - 1, 0 );
		for ( ; lod > 0; lod-- )
		{
			var distance = distances[lod] * scale;
			if ( distance > 0 && distance < metric ) break;
		}

		return lod;
	}

	[UnmanagedCallersOnly] static int ModelSequenceCount( IntPtr self ) => Model( self ).Sequences.Count;
	[UnmanagedCallersOnly] static InteropData ModelSequenceName( IntPtr self, int index ) => Text.To( Model( self ).Sequences.ElementAtOrDefault( index ) );
	[UnmanagedCallersOnly] static int ModelHitboxSets( IntPtr self, int mesh ) => 0;
	[UnmanagedCallersOnly] static IntPtr ModelHitboxSet( IntPtr self, int set, int mesh ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static IntPtr ModelFindHitboxSet( IntPtr self, IntPtr name, int mesh ) => IntPtr.Zero;
}

/// <summary>
/// UTF-8 text native code reads in place.
/// </summary>
internal sealed unsafe class NativeText : IDisposable
{
	public byte* Pointer { get; private set; }
	public int Length { get; }

	public NativeText( string text )
	{
		Pointer = (byte*)Marshal.StringToCoTaskMemUTF8( text ?? "" );
		Length = System.Text.Encoding.UTF8.GetByteCount( text ?? "" );
	}

	public void Dispose()
	{
		Marshal.FreeCoTaskMem( (IntPtr)Pointer );
		Pointer = null;
	}
}
