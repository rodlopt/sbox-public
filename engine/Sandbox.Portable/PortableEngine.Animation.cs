using System.Runtime.InteropServices;
using NativeEngine;
using Sandbox.Portable.Animation;

namespace Sandbox.Portable;

/// <summary>
/// A model's pose. It matches Animation in portable.c, which hands it out.
/// </summary>
[StructLayout( LayoutKind.Sequential )]
internal unsafe struct AnimationBlock
{
	public AnimationPose Pose;
	public uint* Hashes;
	public Transform* World, Previous, Animated, Parent, Physics;
	public byte* HasPhysics;
	public Transform Place;
	public float Delta;
	public int PhysicsBones;
	public IntPtr Target;
}

internal sealed unsafe class PortableAnimation( AnimationBlock* place ) : IDisposable
{
	readonly AnimationBlock* block = place;
	IntPtr modelHandle;
	PortableModel model;
	void* memory;
	int[] merge, mergeFlexes;
	PortableModel mergedWith;
	IntPtr graphHandle, controller;
	GraphInstance graph;
	Transform[] pose;
	int[] posed;
	BoneConstraints constraints;
	Flex[] flexes = [];

	/// <summary>
	/// A weight the game gives a flex controller, and how much of it shows: it eases in when it's set and out when it's cleared.
	/// </summary>
	struct Flex
	{
		public float Weight, Shown, Fade;
		public bool IsSet;
	}

	public float PlaybackRate { get; set; } = 1;
	public bool LowDetail { get; set; }
	public bool UsesGraph { get; set; } = true;

	/// <summary>
	/// Called when the graph starts, before its first frame, for its parameters to be set.
	/// </summary>
	public delegate* unmanaged[Stdcall]< void > Started { get; set; }

	/// <summary>
	/// What the engine holds to set parameters of the graph: a handle of the <see cref="GraphInstance"/>, or null. The graph
	/// starts when it's first asked for, as games set parameters before the first frame.
	/// </summary>
	public IntPtr Controller
	{
		get
		{
			Start();
			return controller;
		}
	}

	public Transform Motion => graph?.Motion ?? Transform.Zero;
	public List<ClipFile.Event> Happened => graph?.Happened;

	/// <summary>
	/// How long the graph took in the last frame, in milliseconds.
	/// </summary>
	public float GraphTime { get; private set; }

	public static PortableAnimation Get( IntPtr self ) => (PortableAnimation)GCHandle.FromIntPtr( ((AnimationBlock*)self)->Target ).Target;

	public void SetModel( IntPtr handle, Transform place )
	{
		Handle.Copy( handle );
		var next = Handle.Get<PortableModel>( handle );
		Free();
		(modelHandle, model, mergedWith, posed) = (handle, next, null, null);
		constraints = next.MakeConstraints();
		block->Place = place;

		// One piece of memory for all of it: matrices, then transforms, then hashes, weights and flags
		var count = model.Bones.Count;
		var flexCount = model.Flexes.Names.Length;
		var size = count * (2 * sizeof( Matrix3x4 ) + 5 * sizeof( Transform ) + sizeof( uint ) + 1) + flexCount * sizeof( float );
		memory = NativeMemory.AlignedAlloc( (nuint)Math.Max( size, 16 ), 16 );
		NativeMemory.Clear( memory, (nuint)Math.Max( size, 16 ) );
		block->Pose.Bones = (Matrix3x4*)memory;
		block->Pose.PreviousBones = block->Pose.Bones + count;
		block->World = (Transform*)(block->Pose.PreviousBones + count);
		block->Previous = block->World + count;
		block->Animated = block->Previous + count;
		block->Parent = block->Animated + count;
		block->Physics = block->Parent + count;
		block->Hashes = (uint*)(block->Physics + count);
		block->Pose.FlexWeights = (float*)(block->Hashes + count);
		block->HasPhysics = (byte*)(block->Pose.FlexWeights + flexCount);
		for ( var i = 0; i < count; i++ ) block->Hashes[i] = StringToken.FindOrCreate( model.Bones[i].Name );
		block->Pose.BoneCount = count;
		block->Pose.FlexWeightCount = flexCount;
		block->Pose.Version++;
		block->PhysicsBones = 0;

		// What the game set stays by number when the model changes, as engine2 has it
		if ( flexes.Length < flexCount ) Array.Resize( ref flexes, flexCount );
		UpdateFlexes( 0 );
		BindPose();
		CalculateWorld();
		Span( block->World ).CopyTo( Span( block->Previous ) );
		new Span<Matrix3x4>( block->Pose.Bones, count ).CopyTo( new Span<Matrix3x4>( block->Pose.PreviousBones, count ) );
	}

	Span<Transform> Span( Transform* transforms ) => new( transforms, block->Pose.BoneCount );

	public void BindPose()
	{
		for ( var i = 0; i < block->Pose.BoneCount; i++ ) block->Parent[i] = model.ParentSpace( i );
	}

	public void SetGraph( IntPtr handle )
	{
		Handle.Copy( handle );
		StopGraph();
		graphHandle = handle;
	}

	void StopGraph()
	{
		Handle.Release( controller );
		Handle.Release( graphHandle );
		(controller, graphHandle, graph, posed) = (IntPtr.Zero, IntPtr.Zero, null, null);
	}

	bool Start()
	{
		if ( graphHandle == IntPtr.Zero || !UsesGraph || model is null ) return false;
		if ( graph is not null ) return true;
		if ( Handle.Get<GraphFile>( graphHandle ) is not { } file || PortableEngine.MakeGraph( file ) is not { } made ) return false;
		graph = made;
		controller = Handle.Make( graph );
		pose = new Transform[graph.Skeleton.Bones.Length];
		if ( Started is not null ) Started();
		return true;
	}

	public int FindFlex( StringToken name ) => model is null ? -1 : Array.IndexOf( model.Flexes.Hashes, name.Value );
	public float FlexWeight( int flex ) => (uint)flex < (uint)block->Pose.FlexWeightCount ? flexes[flex].Weight : 0;

	/// <summary>
	/// Give a flex controller a weight until the next, or null to clear it.
	/// </summary>
	public void SetFlex( int flex, float? weight, float fade )
	{
		if ( (uint)flex >= (uint)block->Pose.FlexWeightCount ) return;
		ref var set = ref flexes[flex];
		(set.Weight, set.IsSet, set.Fade) = (weight ?? set.Weight, weight is not null, fade);
		if ( fade <= 0 ) set.Shown = set.IsSet ? 1 : 0;
		block->Pose.FlexWeights[flex] = set.Weight * set.Shown;
	}

	public void ClearFlexes( float fade )
	{
		for ( var i = 0; i < block->Pose.FlexWeightCount; i++ ) SetFlex( i, null, fade );
	}

	void UpdateFlexes( float delta )
	{
		for ( var i = 0; i < block->Pose.FlexWeightCount; i++ )
		{
			ref var flex = ref flexes[i];
			var to = flex.IsSet ? 1 : 0;
			if ( flex.Shown != to )
			{
				flex.Shown += (to - flex.Shown) * (flex.Fade > 0 ? Math.Min( delta / flex.Fade, 1 ) : 1);
				if ( Math.Abs( to - flex.Shown ) < 0.001f ) flex.Shown = to;
			}

			block->Pose.FlexWeights[i] = flex.Weight * flex.Shown;
		}
	}

	public void Update( float delta )
	{
		block->Delta = delta;
		UpdateFlexes( delta );
		BindPose();
		if ( !Start() ) return;

		var start = System.Diagnostics.Stopwatch.GetTimestamp();
		graph.Update( delta * PlaybackRate, block->Place, pose );
		GraphTime = (float)System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds;

		// The model's bones have the names of the skeleton's, or aren't animated
		posed ??= [.. Enumerable.Range( 0, block->Pose.BoneCount ).Select( i => graph.Skeleton.Find( block->Hashes[i] ) )];
		for ( var i = 0; i < posed.Length; i++ )
			if ( posed[i] >= 0 ) block->Parent[i] = pose[posed[i]];
		constraints?.Apply( Span( block->Parent ) );
	}

	/// <summary>
	/// Every bone's place in the world, each from its parent (parents come first), or where physics has it.
	/// </summary>
	public void CalculateWorld()
	{
		KeepPrevious();
		for ( var i = 0; i < block->Pose.BoneCount; i++ )
		{
			var parent = model.Bones[i].Parent;
			var from = parent < 0 || parent >= i;
			block->Animated[i] = (from ? block->Place : block->Animated[parent]).ToWorld( block->Parent[i] );
			Set( i, block->HasPhysics[i] != 0 ? block->Place.ToWorld( block->Physics[i] )
				: block->PhysicsBones == 0 ? block->Animated[i]
				: (from ? block->Place : block->World[parent]).ToWorld( block->Parent[i] ) );
		}
	}

	void KeepPrevious()
	{
		var count = block->Pose.BoneCount;
		Span( block->World ).CopyTo( Span( block->Previous ) );
		new Span<Matrix3x4>( block->Pose.Bones, count ).CopyTo( new Span<Matrix3x4>( block->Pose.PreviousBones, count ) );
	}

	void Set( int bone, in Transform place )
	{
		block->World[bone] = place;
		block->Pose.Bones[bone] = Matrix3x4.From( place );
	}

	/// <summary>
	/// Take the places of the other's bones that have the same names (clothes on a body). The rest follow their parents.
	/// </summary>
	public void MergeFrom( PortableAnimation other )
	{
		if ( mergedWith != other.model )
		{
			mergedWith = other.model;
			var theirs = new Dictionary<uint, int>();
			for ( var i = other.block->Pose.BoneCount - 1; i >= 0; i-- ) theirs[other.block->Hashes[i]] = i;
			merge = new int[block->Pose.BoneCount];
			for ( var i = 0; i < merge.Length; i++ ) merge[i] = theirs.GetValueOrDefault( block->Hashes[i], -1 );
			mergeFlexes = [.. model.Flexes.Hashes.Select( x => Array.IndexOf( mergedWith.Flexes.Hashes, x ) )];
		}

		// A beard moves with the face it's on
		for ( var i = 0; i < mergeFlexes.Length; i++ )
			if ( mergeFlexes[i] >= 0 ) block->Pose.FlexWeights[i] = other.block->Pose.FlexWeights[mergeFlexes[i]];

		KeepPrevious();
		for ( var i = 0; i < merge.Length; i++ )
		{
			var parent = model.Bones[i].Parent;
			var place = merge[i] >= 0 ? other.block->World[merge[i]] : (parent < 0 || parent >= i ? block->Place : block->World[parent]).ToWorld( block->Parent[i] );
			block->Animated[i] = place;
			Set( i, place );
		}
	}

	public int FindBone( string name )
	{
		var hash = StringToken.FindOrCreate( name );
		return new ReadOnlySpan<uint>( block->Hashes, block->Pose.BoneCount ).IndexOf( hash );
	}

	public Transform? Attachment( StringToken name, bool worldSpace )
	{
		foreach ( var attachment in model.Attachments )
		{
			if ( new StringToken( attachment.Name ) != name ) continue;
			var place = attachment.Place( block->Place, bone => FindBone( bone ) is >= 0 and var found ? block->World[found] : null );
			return worldSpace ? place : block->Place.ToLocal( place );
		}

		return null;
	}

	void Free()
	{
		NativeMemory.AlignedFree( memory );
		memory = null;
		Handle.Release( modelHandle );
		modelHandle = IntPtr.Zero;
	}

	public void Dispose()
	{
		StopGraph();
		Free();
	}
}

static unsafe partial class PortableEngine
{
	static void InstallAnimation()
	{
		// Models stand in their bind pose without them
		NativeGlue.Resources.__N.Glue_Resources_GetAnimationGraph = &NoAnimation;
		InstallGraphs();
		KeyValues3.__N.KeyValues3_GetMemberString = &EventText;
		KeyValues3.__N.KeyValues3_GetMemberInt = &EventInt;
		KeyValues3.__N.KeyValues3_GetMemberFloat = &EventFloat;
		KeyValues3.__N.KeyValues3_GetMemberVector = &EventVector;
		g_pAnimationSystemUtils.__N.g_pnmtnSystmtls_MaintainDecodeCaches = &Nothing;

		ModelAnimationInstance.__N.CMdlnmtnnstnc_Create = &AnimationCreate;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_Destroy = &AnimationDestroy;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetModel = &AnimationSetModel;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetRenderBoneBoxes = &AnimationBoxes;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_InitAnimation = &AnimationBindPose;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetBindPose = &AnimationBindPose;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_Update = &AnimationUpdate;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_MergeFrom = &AnimationMerge;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_CalculateWorldSpaceBones = &AnimationWorld;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_FinishUpdate = &MeshNothing;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_ResetGraphParameters = &MeshNothing;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_CancelSequence = &MeshNothing;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetWorldSpaceRenderBoneTransform_1 = &AnimationNamedWorld;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetWorldSpaceRenderBonePreviousTransform_1 = &AnimationNamedPrevious;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetLocalSpaceRenderBoneTransform_1 = &AnimationNamedLocal;

		// There are no graphs of the first kind, nor sequences, yet
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetAnimGraphChangedCallback = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetAnimGraph2ControllerCreatedCallback = &AnimationSetStarted;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetAnimGraph = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetAnimGraph_1 = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetAnimGraph2 = &AnimationSetGraph;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetSequence = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_PlaySequence = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_RunAnimationEvents = &AnimationTellEvents;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DispatchTagEvents = &AnimationIgnore;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetAnimGraph = &ModelNothing;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetAnimGraph2Controller = &AnimationController;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetAnimParameter = &AnimationNoParameter;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetAnimParameter_1 = &AnimationNoParameterAt;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_PendingAnimationEvents = &AnimationEvents;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_IsSequenceFinished = &ModelZero;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetSequence = &ModelNoName;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_GetSequence = &ModelNoName;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetSequenceDuration = &AnimationZero;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetSequenceCycle = &AnimationZero;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_GetSequenceCycle = &AnimationZero;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_GetSequenceDuration = &AnimationZero;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetAnimGraph2UpdateTimeMs = &AnimationGraphTime;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetSequenceCycle = &BuilderFloat;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_DirectPlayback_SetSequenceStartTime = &BuilderFloat;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetSequenceLooping = &AnimationIgnoreFlag;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetSequenceBlending = &AnimationIgnoreFlag;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetRootMotion = &AnimationMotion;

		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_SetFlexOverride = &FlexSet;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_SetFlexOverride_1 = &FlexSetAt;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_GetFlexOverride = &FlexGetAt;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_GetFlexOverride_1 = &FlexGet;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_ClearFlexOverride = &FlexClearAll;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_ClearFlexOverride_1 = &FlexClear;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_ClearFlexOverride_2 = &FlexClearAt;

		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetLowDetailAnimation = &AnimationSetLowDetail;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_IsLowDetailAnimation = &AnimationLowDetail;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetShouldUseAnimGraph = &AnimationSetUsesGraph;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetShouldUseAnimGraph = &AnimationUsesGraph;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetPlaybackRate = &AnimationRate;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SetPlaybackRate = &AnimationSetRate;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_SBox_GetAttachment = (delegate* unmanaged< IntPtr, StringToken, int, out Transform, int >)(delegate* unmanaged< IntPtr, StringToken, int, Transform*, int >)&AnimationAttachment;
		ModelAnimationInstance.__N.CMdlnmtnnstnc_GetLocalAttachments = &AnimationAttachments;
	}

	[UnmanagedCallersOnly] static IntPtr NoAnimation( IntPtr path, Guid guid ) => IntPtr.Zero;

	[UnmanagedCallersOnly]
	static IntPtr AnimationCreate()
	{
		var block = (AnimationBlock*)NativeMemory.AllocZeroed( (nuint)sizeof( AnimationBlock ) );
		block->Target = GCHandle.ToIntPtr( GCHandle.Alloc( new PortableAnimation( block ) ) );
		return (IntPtr)block;
	}

	[UnmanagedCallersOnly]
	static void AnimationDestroy( IntPtr self )
	{
		PortableAnimation.Get( self ).Dispose();
		GCHandle.FromIntPtr( ((AnimationBlock*)self)->Target ).Free();
		NativeMemory.Free( (void*)self );
	}

	[UnmanagedCallersOnly] static void AnimationSetModel( IntPtr self, IntPtr model, Transform* place ) => PortableAnimation.Get( self ).SetModel( model, *place );
	[UnmanagedCallersOnly] static void AnimationBindPose( IntPtr self ) => PortableAnimation.Get( self ).BindPose();
	[UnmanagedCallersOnly] static void AnimationUpdate( IntPtr self, float delta ) => PortableAnimation.Get( self ).Update( delta );
	[UnmanagedCallersOnly] static void AnimationWorld( IntPtr self ) => PortableAnimation.Get( self ).CalculateWorld();
	[UnmanagedCallersOnly] static void AnimationMerge( IntPtr self, IntPtr other, int advance ) => PortableAnimation.Get( self ).MergeFrom( PortableAnimation.Get( other ) );

	/// <summary>
	/// The boxes a model's bounds follow: one for each bone something is skinned to, or its meshes', or its view bounds.
	/// </summary>
	[UnmanagedCallersOnly]
	static int AnimationBoxes( IntPtr handle, IntPtr to, int most )
	{
		var model = Model( handle );
		var boxes = new List<AnimationBoneBox>();
		if ( model.Meshes.Any( x => x.Mesh.BoneCount > 0 ) || (model.IsProcedural && model.Bones.Count > 0) )
		{
			for ( var i = 0; i < model.Bones.Count; i++ )
				if ( model.Bones[i].Radius > 0 ) boxes.Add( new AnimationBoneBox { Bone = i, Mins = model.Bones[i].Bounds.Mins, Maxs = model.Bones[i].Bounds.Maxs } );
		}

		foreach ( var (mesh, _, _) in model.Meshes )
			if ( mesh.BoneCount == 0 && (boxes.Count == 0 || !model.IsProcedural) ) boxes.Add( new AnimationBoneBox { Bone = -1, Mins = mesh.Mins, Maxs = mesh.Maxs } );

		if ( boxes.Count == 0 ) boxes.Add( new AnimationBoneBox { Bone = -2, Mins = model.Bounds.Mins, Maxs = model.Bounds.Maxs } );
		for ( var i = 0; i < Math.Min( most, boxes.Count ); i++ ) ((AnimationBoneBox*)to)[i] = boxes[i];
		return boxes.Count;
	}

	static Transform NamedBone( IntPtr self, IntPtr name, Transform* from )
	{
		var bone = PortableAnimation.Get( self ).FindBone( Text.From( name ) );
		return bone < 0 ? ((AnimationBlock*)self)->Place : from[bone];
	}

	[UnmanagedCallersOnly] static Transform AnimationNamedWorld( IntPtr self, IntPtr name ) => NamedBone( self, name, ((AnimationBlock*)self)->World );
	[UnmanagedCallersOnly] static Transform AnimationNamedPrevious( IntPtr self, IntPtr name ) => NamedBone( self, name, ((AnimationBlock*)self)->Previous );
	[UnmanagedCallersOnly] static Transform AnimationNamedLocal( IntPtr self, IntPtr name ) => ((AnimationBlock*)self)->Place.ToLocal( NamedBone( self, name, ((AnimationBlock*)self)->World ) );

	[UnmanagedCallersOnly] static void AnimationIgnore( IntPtr self, IntPtr value ) { }
	[UnmanagedCallersOnly] static void AnimationIgnoreFlag( IntPtr self, int value ) { }
	[UnmanagedCallersOnly] static float AnimationZero( IntPtr self ) => 0;
	[UnmanagedCallersOnly] static IntPtr AnimationNoParameter( IntPtr self, IntPtr name ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static IntPtr AnimationNoParameterAt( IntPtr self, int index ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static Transform AnimationMotion( IntPtr self ) => PortableAnimation.Get( self ).Motion;
	[UnmanagedCallersOnly] static float AnimationGraphTime( IntPtr self ) => PortableAnimation.Get( self ).GraphTime;
	[UnmanagedCallersOnly] static IntPtr AnimationController( IntPtr self ) => PortableAnimation.Get( self ).Controller;
	[UnmanagedCallersOnly] static void AnimationSetGraph( IntPtr self, IntPtr graph ) => PortableAnimation.Get( self ).SetGraph( graph );
	[UnmanagedCallersOnly] static void AnimationSetStarted( IntPtr self, IntPtr callback ) => PortableAnimation.Get( self ).Started = (delegate* unmanaged[Stdcall]< void >)callback;
	[UnmanagedCallersOnly] static int AnimationEvents( IntPtr self ) => PortableAnimation.Get( self ).Happened?.Count ?? 0;

	// The engine remembers names by where they are
	static readonly Dictionary<string, IntPtr> eventNames = [];

	[UnmanagedCallersOnly]
	static void AnimationTellEvents( IntPtr self, IntPtr callback )
	{
		if ( PortableAnimation.Get( self ).Happened is not { Count: > 0 } happened ) return;
		var events = happened.ToArray();
		happened.Clear();
		foreach ( var happens in events )
		{
			IntPtr name;
			lock ( eventNames )
			{
				if ( !eventNames.TryGetValue( happens.Name, out name ) ) eventNames[happens.Name] = name = Marshal.StringToCoTaskMemUTF8( happens.Name );
			}

			var values = Handle.Make( happens );
			((delegate* unmanaged[Stdcall]< IntPtr, float, float, IntPtr, void >)callback)( name, happens.Start, 0, values );
			Handle.Release( values );
		}
	}

	static Data EventData( IntPtr self ) => Handle.Get<ClipFile.Event>( self )?.Values ?? default;
	[UnmanagedCallersOnly] static InteropData EventText( IntPtr self, IntPtr key ) => Text.To( EventData( self ).Text( Text.From( key ) ) );
	[UnmanagedCallersOnly] static int EventInt( IntPtr self, IntPtr key, int otherwise ) => EventData( self ).Int( Text.From( key ), otherwise );
	[UnmanagedCallersOnly] static float EventFloat( IntPtr self, IntPtr key, float otherwise ) => EventData( self ).Float( Text.From( key ), otherwise );
	[UnmanagedCallersOnly] static Vector3 EventVector( IntPtr self, IntPtr key, Vector3* otherwise ) => EventData( self ) is var data && Text.From( key ) is var name && data.Has( name ) ? data.Vector( name ) : *otherwise;
	[UnmanagedCallersOnly] static void FlexSet( IntPtr self, StringToken name, float weight, float fade ) => FlexChange( self, name, weight, fade );
	[UnmanagedCallersOnly] static void FlexSetAt( IntPtr self, int flex, float weight, float fade ) => PortableAnimation.Get( self ).SetFlex( flex, weight, fade );
	[UnmanagedCallersOnly] static float FlexGet( IntPtr self, StringToken name ) => PortableAnimation.Get( self ) is var animation ? animation.FlexWeight( animation.FindFlex( name ) ) : 0;
	[UnmanagedCallersOnly] static float FlexGetAt( IntPtr self, int flex ) => PortableAnimation.Get( self ).FlexWeight( flex );
	[UnmanagedCallersOnly] static void FlexClear( IntPtr self, StringToken name, float fade ) => FlexChange( self, name, null, fade );
	[UnmanagedCallersOnly] static void FlexClearAt( IntPtr self, int flex, float fade ) => PortableAnimation.Get( self ).SetFlex( flex, null, fade );
	[UnmanagedCallersOnly] static void FlexClearAll( IntPtr self, float fade ) => PortableAnimation.Get( self ).ClearFlexes( fade );

	static void FlexChange( IntPtr self, StringToken name, float? weight, float fade )
	{
		var animation = PortableAnimation.Get( self );
		animation.SetFlex( animation.FindFlex( name ), weight, fade );
	}

	[UnmanagedCallersOnly] static void AnimationSetLowDetail( IntPtr self, int low ) => PortableAnimation.Get( self ).LowDetail = low != 0;
	[UnmanagedCallersOnly] static int AnimationLowDetail( IntPtr self ) => PortableAnimation.Get( self ).LowDetail ? 1 : 0;
	[UnmanagedCallersOnly] static void AnimationSetUsesGraph( IntPtr self, int uses ) => PortableAnimation.Get( self ).UsesGraph = uses != 0;
	[UnmanagedCallersOnly] static int AnimationUsesGraph( IntPtr self ) => PortableAnimation.Get( self ).UsesGraph ? 1 : 0;
	[UnmanagedCallersOnly] static float AnimationRate( IntPtr self ) => PortableAnimation.Get( self ).PlaybackRate;
	[UnmanagedCallersOnly] static void AnimationSetRate( IntPtr self, float rate ) => PortableAnimation.Get( self ).PlaybackRate = rate;

	[UnmanagedCallersOnly]
	static int AnimationAttachment( IntPtr self, StringToken name, int worldSpace, Transform* place )
	{
		var found = PortableAnimation.Get( self ).Attachment( name, worldSpace != 0 );
		*place = found ?? Transform.Zero;
		return found is null ? 0 : 1;
	}

	[UnmanagedCallersOnly]
	static int AnimationAttachments( IntPtr self, int count, IntPtr names, IntPtr places )
	{
		var animation = PortableAnimation.Get( self );
		for ( var i = 0; i < count; i++ )
			((Transform*)places)[i] = animation.Attachment( ((StringToken*)names)[i], false ) ?? Transform.Zero;
		return 1;
	}
}
