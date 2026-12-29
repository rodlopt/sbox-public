namespace Sandbox.Portable.Animation;

/// <summary>
/// A compiled animation graph (.ag_c).
/// </summary>
internal sealed class GraphFile
{
	public sealed record Parameter( string Name, uint Token, int Type, float Least, float Most, string[] Options );

	public string Name { get; private init; }
	public Guid Guid { get; private init; }
	public string Variation { get; private init; }
	public string Model { get; private init; }
	public string SkeletonName { get; private init; }
	public Parameter[] Parameters { get; private init; }
	public string[] Clips { get; private init; }

	/// <summary>
	/// The clips themselves once a character has played it, which all of them share.
	/// </summary>
	public ClipFile[] Loaded { get; set; }
	public GraphNode[] Nodes { get; private init; }
	public int Root { get; private init; }

	/// <summary>
	/// The nodes that never forget: the parameters, and what's worked out from them.
	/// </summary>
	public int[] Kept { get; private init; }

	/// <summary>
	/// The names of the parameters, in the order of their nodes.
	/// </summary>
	public uint[] Controls { get; private init; }

	/// <summary>
	/// The kinds of node in it that aren't supported. They play nothing.
	/// </summary>
	public string[] Unknown { get; private init; }

	public static GraphFile Read( string name, byte[] file, Guid guid = default )
	{
		var data = Data.Read( file );
		var graph = data.Table( "m_graphDefinition" );
		var unknown = new HashSet<string>();
		var nodes = Array.ConvertAll( graph.Tables( "m_nodeDefinitions" ), x => Make( x, unknown ) );
		for ( var i = 0; i < nodes.Length; i++ )
			if ( nodes[i] is not null ) nodes[i].Index = i;

		return new GraphFile
		{
			Name = name,
			Guid = guid,
			Variation = data.Text( "m_variationID" ),
			Model = data.Resource( "m_model" ),
			SkeletonName = data.Resource( "m_skeleton" ),
			Parameters = Array.ConvertAll( data.Tables( "m_parameters" ), x => new Parameter( x.Text( "m_name" ), x.Token( "m_name" ), x.Int( "m_type" ), x.Float( "m_min" ), x.Float( "m_max" ), x.Texts( "m_options" ) ) ),
			Clips = Array.ConvertAll( data.List( "m_animationSlots" ), Data.ResourceOf ),
			Nodes = nodes,
			Root = graph.Int( "m_rootNodeIdx", -1 ),
			Kept = graph.Ints( "m_persistentNodeIndices" ),
			Controls = graph.Tokens( "m_controlParameterIDs" ),
			Unknown = [.. unknown],
		};
	}

	static GraphNode Make( Data x, HashSet<string> unknown )
	{
		var kind = x.Text( "_class" );
		switch ( kind )
		{
			case "CControlParameterFloatNode": return new ParameterNode<float>( x.Float( "m_defaultValue" ) );
			case "CControlParameterBoolNode": return new ParameterNode<bool>( x.Bool( "m_defaultValue" ) );
			case "CControlParameterIDNode": return new ParameterNode<uint>( x.Token( "m_defaultValue" ) );
			case "CControlParameterVectorNode": return new ParameterNode<Vector3>( x.Vector( "m_defaultValue" ) );
			case "CControlParameterTargetNode": return new ParameterNode<Target>( default );
			case "CConstFloatNode": return new ConstantNode<float>( x.Float( "m_value" ) );
			case "CConstBoolNode": return new ConstantNode<bool>( x.Bool( "m_value" ) );
			case "CConstIDNode": return new ConstantNode<uint>( x.Token( "m_value" ) );
			case "CConstVectorNode": return new ConstantNode<Vector3>( x.Vector( "m_value" ) );
			case "CConstTargetNode": return new ConstantNode<Target>( new Target( x.Bool( "m_isSet" ), x.Bool( "m_isBoneTarget" ), x.Token( "m_boneID" ), new Transform( x.Vector( "m_translation" ), x.Rotation( "m_rotation" ) ) ) );
			case "CNotNode": return new NotNode( x );
			case "CAndNode": return new AllNode( x, false );
			case "COrNode": return new AllNode( x, true );
			case "CIDComparisonNode": return new NameIsNode( x );
			case "CFloatComparisonNode": return new CompareNode( x );
			case "CFloatRangeComparisonNode": return new InRangeNode( x );
			case "CFloatMathNode": return new MathNode( x );
			case "CFloatClampNode": return new ClampNode( x );
			case "CFloatRemapNode": return new RemapNode( x );
			case "CFloatSwitchNode": return new SwitchNode( x );
			case "CFloatRandomNode": return new RandomNode( x );
			case "CFloatEaseNode": return new EaseNode( x );
			case "CFloatSpringNode": return new SpringNode( x );
			case "CVectorCreateNode": return new VectorNode( x );
			case "CVectorInfoNode": return new VectorPartNode( x );
			case "CTargetOffsetNode": return new TargetOffsetNode( x );
			case "CTimeConditionNode": return new TimeNode( x );
			case "CStateCompletedConditionNode": return new StateDoneNode( x );
			case "CGraphEventConditionNode": return new GraphEventNode( x );
			case "CBoneMaskNode": return new MaskNode( x );
			case "CFixedWeightBoneMaskNode": return new SameMaskNode( x );
			case "CBoneMaskBlendNode": return new MixMaskNode( x, false );
			case "CBoneMaskSwitchNode": return new MixMaskNode( x, true );
			case "CClipNode": return new ClipNode( x );
			case "CAnimationPoseNode": return new MomentNode( x );
			case "CZeroPoseNode": return new StillNode( true );
			case "CReferencePoseNode": return new StillNode( false );
			case "CSelectorNode" or "CClipSelectorNode": return new PickNode( x, false );
			case "CParameterizedSelectorNode" or "CParameterizedClipSelectorNode": return new PickNode( x, true );
			case "CSpeedScaleNode": return new SpeedNode( x );
			case "CBlend1DNode": return new Blend1DNode( x );
			case "CBlend2DNode": return new Blend2DNode( x );
			case "CStateNode": return new StateNode( x );
			case "CTransitionNode": return new TransitionNode( x );
			case "CStateMachineNode": return new StateMachineNode( x );
			case "CLayerBlendNode": return new LayersNode( x );
			case "CLookAtChainNode": return new LookNode( x );
			case "CTwoBoneIKNode": return new ReachNode( x );
			case "CRootMotionOverrideNode": return new MotionNode( x );
		}

		unknown.Add( kind );
		return null;
	}
}
