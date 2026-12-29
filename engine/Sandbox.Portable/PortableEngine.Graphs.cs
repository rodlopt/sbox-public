using System.Runtime.InteropServices;
using NativeEngine;
using Sandbox.Portable.Animation;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	static readonly Dictionary<string, IntPtr> animations = [];

	static void InstallGraphs()
	{
		NativeGlue.Resources.__N.Glue_Resources_GetAnimGraph2 = &GetGraph;
		NativeGlue.Resources.__N.Glue_Resources_GetAnimClip = &GetClip;
		NativeGlue.Resources.__N.Glue_Resources_GetAnimSkeleton = &GetSkeleton;
		NativeGlue.Resources.__N.Glue_Resources_IsAnonymousResource = &ModelZero;

		HAnimGraph2.__N.CnmGrph2Rsrc_GetNumAnimationSlots = &GraphClipCount;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetAnimationSlotName = &GraphClipName;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetVariationID = &GraphVariation;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetModelName = &GraphModel;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetNumParameters = &GraphParameterCount;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterName = &GraphParameterName;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterType = &GraphParameterType;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterMin = &GraphParameterLeast;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterMax = &GraphParameterMost;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterOptionCount = &GraphOptionCount;
		HAnimGraph2.__N.CnmGrph2Rsrc_GetParameterOption = &GraphOption;

		HAnimClip.__N.CnmClpRsrc_GetNumFrames = &ClipFrames;
		HAnimClip.__N.CnmClpRsrc_GetDuration = &ClipDuration;
		HAnimClip.__N.CnmClpRsrc_GetFPS = &ClipRate;
		HAnimClip.__N.CnmClpRsrc_IsAdditive = &ClipIsAdditive;
		HAnimClip.__N.CnmClpRsrc_GetNumTracks = &ClipTracks;
		HAnimClip.__N.CnmClpRsrc_GetNumSyncEvents = &ClipSyncEvents;
		HAnimClip.__N.CnmClpRsrc_GetNumEvents = &ClipEvents;
		HAnimClip.__N.CnmClpRsrc_GetEventName = &ClipEventName;
		HAnimClip.__N.CnmClpRsrc_GetSkeletonName = &ClipSkeletonName;
		HAnimClip.__N.CnmClpRsrc_GetSkeleton = &ClipSkeleton;
		HAnimClip.__N.CnmClpRsrc_IsBound = &Yes;
		HAnimClip.__N.CnmClpRsrc_GetBoneParentSpaceTransformS2 = &ClipBone;
		HAnimClip.__N.CnmClpRsrc_GetRootMotionTransformS2 = &ClipMotion;
		HAnimClip.__N.CnmClpRsrc_GetAverageLinearVelocity = &ClipSpeed;

		HAnimSkeleton.__N.CnmSkltnRsrc_GetNumBones = &SkeletonBones;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetLowLODBoneCount = &SkeletonLowBones;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetBoneName = &SkeletonBoneName;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetParentBoneIndex = &SkeletonParent;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetBoneParentSpaceTransformS2 = &SkeletonBone;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetBoneModelSpaceTransformS2 = &SkeletonBonePlace;
		HAnimSkeleton.__N.CnmSkltnRsrc_IsPropSkeleton = &SkeletonIsProp;
		HAnimSkeleton.__N.CnmSkltnRsrc_HasSyntheticRootBone = &SkeletonAddedRoot;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetNumSecondarySkeletons = &ModelZero;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetNumMaskDefinitions = &SkeletonMasks;
		HAnimSkeleton.__N.CnmSkltnRsrc_GetMaskDefinitionName = &SkeletonMaskName;

		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetControlParameterIndex = &ControlIndex;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetControlParameterType = &ControlType;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetControlParameterIDHash = &ControlName;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_SetParamFloat = &ControlSetFloat;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_SetParamBool = &ControlSetBool;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_SetParamID = &ControlSetName;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_SetParamVector = &ControlSetVector;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_SetParamTarget = &ControlSetTarget;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetParamFloat = &ControlFloat;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetParamBool = &ControlBool;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetParamVector = &ControlVector;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_GetParamTarget = (delegate* unmanaged< IntPtr, StringToken, out Transform, int >)(delegate* unmanaged< IntPtr, StringToken, Transform*, int >)&ControlTarget;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_ResetControlParameters = &ControlResetAll;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_ResetControlParameter = &ControlReset;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_TriggerParamBool = &ControlTrigger;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_IsParamBoolTriggerPending = &ControlIsTriggered;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_IsTagActive = &ControlTag;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_HasExternalGraphSlot = &ControlNo;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_IsExternalGraphSlotConnected = &ControlNo;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_IsRecording = &ModelZero;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_HasRecordedData = &ModelZero;
		AnimationGraph2Controller.__N.CnmGrph2Cntrllr_IsRecordingPlaybackActive = &ModelZero;
	}

	/// <summary>
	/// Something clips and graphs share, read when it's first asked for and kept.
	/// </summary>
	static IntPtr LoadAnimation<T>( string path, Func<string, byte[], Guid, T> read ) where T : class
	{
		if ( string.IsNullOrEmpty( path ) ) return IntPtr.Zero;
		var key = Key( path );
		lock ( animations )
		{
			if ( animations.TryGetValue( key, out var known ) ) return Handle.Copy( known );
			var made = Try( () => ReadFile( key ) is { } file ? read( key, file, ResourceSystem.ReadEmbeddedGuid( file ) ?? Guid.Empty ) : null, null, $"Reading {key}" );
			if ( made is null ) Warn( $"There's no animation {key}" );
			var handle = Handle.Make( made ?? (object)key, error: made is null, guid: made is GraphFile graph ? graph.Guid : made is ClipFile clip ? clip.Guid : (made as SkeletonFile)?.Guid ?? Guid.Empty );
			animations[key] = handle;
			return Handle.Copy( handle );
		}
	}

	static IntPtr LoadGraph( string path ) => LoadAnimation( path, GraphFile.Read );
	static IntPtr LoadClip( string path ) => LoadAnimation( path, ClipFile.Read );
	static IntPtr LoadSkeleton( string path ) => LoadAnimation( path, SkeletonFile.Read );

	static T Take<T>( IntPtr handle ) where T : class
	{
		var found = Handle.Get<T>( handle );
		Handle.Release( handle );
		return found;
	}

	/// <summary>
	/// A graph for one character to play, or null when it can't be.
	/// </summary>
	public static GraphInstance MakeGraph( GraphFile file ) => Try( () =>
	{
		if ( Take<SkeletonFile>( LoadSkeleton( file.SkeletonName ) ) is not { } skeleton ) return null;
		if ( file.Unknown.Length > 0 ) Warn( $"{file.Name} has nodes that play nothing: {string.Join( ", ", file.Unknown )}" );
		return new GraphInstance( file, skeleton, x => Take<ClipFile>( LoadClip( x ) ) );
	}, null, $"Starting {file.Name}" );

	static GraphFile Graph( IntPtr self ) => Handle.Get<GraphFile>( self );
	static ClipFile Clip( IntPtr self ) => Handle.Get<ClipFile>( self );
	static SkeletonFile Skeleton( IntPtr self ) => Handle.Get<SkeletonFile>( self );
	static GraphInstance Control( IntPtr self ) => Handle.Get<GraphInstance>( self );

	[UnmanagedCallersOnly] static IntPtr GetGraph( IntPtr path, Guid guid ) => LoadGraph( Text.From( path ) );
	[UnmanagedCallersOnly] static IntPtr GetClip( IntPtr path, Guid guid ) => LoadClip( Text.From( path ) );
	[UnmanagedCallersOnly] static IntPtr GetSkeleton( IntPtr path, Guid guid ) => LoadSkeleton( Text.From( path ) );

	[UnmanagedCallersOnly] static int GraphClipCount( IntPtr self ) => Graph( self )?.Clips.Length ?? 0;
	[UnmanagedCallersOnly] static InteropData GraphClipName( IntPtr self, int i ) => Text.To( Graph( self )?.Clips.ElementAtOrDefault( i ) );
	[UnmanagedCallersOnly] static InteropData GraphVariation( IntPtr self ) => Text.To( Graph( self )?.Variation );
	[UnmanagedCallersOnly] static InteropData GraphModel( IntPtr self ) => Text.To( Graph( self )?.Model );
	[UnmanagedCallersOnly] static int GraphParameterCount( IntPtr self ) => Graph( self )?.Parameters.Length ?? 0;
	[UnmanagedCallersOnly] static InteropData GraphParameterName( IntPtr self, int i ) => Text.To( Graph( self ).Parameters[i].Name );
	[UnmanagedCallersOnly] static int GraphParameterType( IntPtr self, int i ) => Graph( self ).Parameters[i].Type;
	[UnmanagedCallersOnly] static float GraphParameterLeast( IntPtr self, int i ) => Graph( self ).Parameters[i].Least;
	[UnmanagedCallersOnly] static float GraphParameterMost( IntPtr self, int i ) => Graph( self ).Parameters[i].Most;
	[UnmanagedCallersOnly] static int GraphOptionCount( IntPtr self, int i ) => Graph( self ).Parameters[i].Options.Length;
	[UnmanagedCallersOnly] static InteropData GraphOption( IntPtr self, int i, int option ) => Text.To( Graph( self ).Parameters[i].Options[option] );

	[UnmanagedCallersOnly] static int ClipFrames( IntPtr self ) => Clip( self )?.Frames ?? 0;
	[UnmanagedCallersOnly] static float ClipDuration( IntPtr self ) => Clip( self )?.Duration ?? 0;
	[UnmanagedCallersOnly] static float ClipRate( IntPtr self ) => Clip( self ) is { Duration: > 0 } clip ? (clip.Frames - 1) / clip.Duration : 0;
	[UnmanagedCallersOnly] static int ClipIsAdditive( IntPtr self ) => Clip( self )?.Additive == true ? 1 : 0;
	[UnmanagedCallersOnly] static int ClipTracks( IntPtr self ) => Clip( self )?.Bones ?? 0;
	[UnmanagedCallersOnly] static int ClipSyncEvents( IntPtr self ) => Clip( self )?.Sync.Count ?? 0;
	[UnmanagedCallersOnly] static int ClipEvents( IntPtr self ) => Clip( self )?.Events.Length ?? 0;
	[UnmanagedCallersOnly] static InteropData ClipEventName( IntPtr self, int i ) => Text.To( Clip( self ).Events[i].Name );
	[UnmanagedCallersOnly] static InteropData ClipSkeletonName( IntPtr self ) => Text.To( Clip( self )?.Skeleton );
	[UnmanagedCallersOnly] static IntPtr ClipSkeleton( IntPtr self ) => LoadSkeleton( Clip( self )?.Skeleton );
	[UnmanagedCallersOnly] static float ClipSpeed( IntPtr self ) => Clip( self )?.AverageSpeed ?? 0;
	[UnmanagedCallersOnly] static Transform ClipMotion( IntPtr self, float cycle ) => Clip( self )?.MotionAt( cycle ) ?? Transform.Zero;

	[UnmanagedCallersOnly]
	static Transform ClipBone( IntPtr self, float cycle, int bone )
	{
		if ( Clip( self ) is not { } clip || (uint)bone >= (uint)clip.Bones ) return Transform.Zero;
		var pose = new Transform[clip.Bones];
		clip.Sample( cycle, pose );
		return pose[bone];
	}

	[UnmanagedCallersOnly] static int SkeletonBones( IntPtr self ) => Skeleton( self )?.Bones.Length ?? 0;
	[UnmanagedCallersOnly] static int SkeletonLowBones( IntPtr self ) => Skeleton( self )?.LowDetail ?? 0;
	[UnmanagedCallersOnly] static InteropData SkeletonBoneName( IntPtr self, int i ) => Text.To( Skeleton( self ).Bones[i] );
	[UnmanagedCallersOnly] static int SkeletonParent( IntPtr self, int i ) => Skeleton( self ).Parents[i];
	[UnmanagedCallersOnly] static Transform SkeletonBone( IntPtr self, int i ) => Skeleton( self ).Reference[i];
	[UnmanagedCallersOnly] static int SkeletonIsProp( IntPtr self ) => Skeleton( self )?.IsProp == true ? 1 : 0;
	[UnmanagedCallersOnly] static int SkeletonAddedRoot( IntPtr self ) => Skeleton( self )?.AddedRoot == true ? 1 : 0;
	[UnmanagedCallersOnly] static int SkeletonMasks( IntPtr self ) => Skeleton( self )?.MaskNames.Length ?? 0;
	[UnmanagedCallersOnly] static InteropData SkeletonMaskName( IntPtr self, int i ) => Text.To( Skeleton( self ).MaskNames[i] );

	[UnmanagedCallersOnly]
	static Transform SkeletonBonePlace( IntPtr self, int bone )
	{
		var skeleton = Skeleton( self );
		var place = skeleton.Reference[bone];
		for ( var i = skeleton.Parents[bone]; i >= 0; i = skeleton.Parents[i] ) place = skeleton.Reference[i].ToWorld( place );
		return place;
	}

	static int Set<T>( IntPtr self, StringToken name, T value )
	{
		if ( Control( self )?.Parameter<T>( name.Value ) is not { } parameter ) return 0;
		parameter.Value = value;
		return 1;
	}

	static T Value<T>( IntPtr self, StringToken name ) => Control( self )?.Parameter<T>( name.Value ) is { } parameter ? parameter.Value : default;

	[UnmanagedCallersOnly] static int ControlIndex( IntPtr self, StringToken name ) => Control( self )?.Parameter( name.Value ) ?? -1;

	[UnmanagedCallersOnly]
	static long ControlType( IntPtr self, int index ) => (long)(Control( self )?.Node( index ) switch
	{
		ValueNode<bool> => Sandbox.Animation.GraphValueKind.Bool,
		ValueNode<uint> => Sandbox.Animation.GraphValueKind.Id,
		ValueNode<float> => Sandbox.Animation.GraphValueKind.Float,
		ValueNode<Vector3> => Sandbox.Animation.GraphValueKind.Vector,
		ValueNode<Target> => Sandbox.Animation.GraphValueKind.Target,
		_ => Sandbox.Animation.GraphValueKind.Unknown,
	});

	[UnmanagedCallersOnly] static uint ControlName( IntPtr self, int index ) => Control( self )?.Node( index ) is ParameterNode<uint> parameter ? parameter.Value : 0;
	[UnmanagedCallersOnly] static int ControlSetFloat( IntPtr self, StringToken name, float value ) => Set( self, name, value );
	[UnmanagedCallersOnly] static int ControlSetBool( IntPtr self, StringToken name, int value ) => Set( self, name, value != 0 );
	[UnmanagedCallersOnly] static int ControlSetName( IntPtr self, StringToken name, StringToken value ) => Set( self, name, value.Value );
	[UnmanagedCallersOnly] static int ControlSetVector( IntPtr self, StringToken name, Vector3* value ) => Set( self, name, *value );
	[UnmanagedCallersOnly] static int ControlSetTarget( IntPtr self, StringToken name, Transform* place, int set, int isBone, StringToken bone ) => Set( self, name, new Target( set != 0, isBone != 0, bone.Value, *place ) );
	[UnmanagedCallersOnly] static float ControlFloat( IntPtr self, StringToken name ) => Value<float>( self, name );
	[UnmanagedCallersOnly] static int ControlBool( IntPtr self, StringToken name ) => Value<bool>( self, name ) ? 1 : 0;
	[UnmanagedCallersOnly] static Vector3 ControlVector( IntPtr self, StringToken name ) => Value<Vector3>( self, name );

	[UnmanagedCallersOnly]
	static int ControlTarget( IntPtr self, StringToken name, Transform* place )
	{
		var target = Value<Target>( self, name );
		*place = target.IsSet && !target.IsBone ? target.Place : Transform.Zero;
		return target.IsSet && !target.IsBone ? 1 : 0;
	}

	[UnmanagedCallersOnly] static void ControlResetAll( IntPtr self ) => Control( self )?.ResetParameters();

	[UnmanagedCallersOnly]
	static int ControlReset( IntPtr self, StringToken name )
	{
		var graph = Control( self );
		if ( graph?.Node( graph.Parameter( name.Value ) ) is not IParameter parameter ) return 0;
		parameter.Reset();
		return 1;
	}

	[UnmanagedCallersOnly] static int ControlTrigger( IntPtr self, StringToken name ) => Control( self )?.Trigger( name.Value ) == true ? 1 : 0;
	[UnmanagedCallersOnly] static int ControlIsTriggered( IntPtr self, StringToken name ) => Control( self )?.IsTriggered( name.Value ) == true ? 1 : 0;
	[UnmanagedCallersOnly] static int ControlTag( IntPtr self, StringToken name ) => Control( self )?.Events.Exists( x => x.Name == name.Value ) == true ? 1 : 0;
	[UnmanagedCallersOnly] static int ControlNo( IntPtr self, StringToken name ) => 0;
}
