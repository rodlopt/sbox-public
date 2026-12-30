namespace Sandbox.Portable.Animation;

internal interface IParameter
{
	void Reset();
}

internal sealed class ParameterNode<T>( T initial ) : ValueNode<T>, IParameter
{
	readonly T initial = initial;
	public T Value { get; set; } = initial;
	public void Reset() => Value = initial;
	protected override T Work( GraphInstance graph ) => Value;
}

internal sealed class ConstantNode<T>( T constant ) : ValueNode<T>
{
	protected override T Work( GraphInstance graph ) => constant;
}

/// <summary>
/// A value made from one other.
/// </summary>
internal abstract class FromNode<TIn, TOut>( int from ) : ValueNode<TOut>
{
	protected ValueNode<TIn> input;
	public override void Bind( GraphInstance graph ) => input = graph.Find<ValueNode<TIn>>( from );
	protected override void Use( GraphInstance graph, bool use ) => Use( input, graph, use );
}

internal sealed class NotNode( Data data ) : FromNode<bool, bool>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	protected override bool Work( GraphInstance graph ) => !input.Get( graph );
}

internal sealed class AllNode( Data data, bool any ) : ValueNode<bool>
{
	readonly int[] from = data.Ints( "m_conditionNodeIndices" );
	ValueNode<bool>[] inputs;

	public override void Bind( GraphInstance graph ) => inputs = Array.ConvertAll( from, graph.Find<ValueNode<bool>> );

	protected override void Use( GraphInstance graph, bool use )
	{
		foreach ( var input in inputs ) Use( input, graph, use );
	}

	protected override bool Work( GraphInstance graph )
	{
		foreach ( var input in inputs )
			if ( input.Get( graph ) == any ) return any;
		return !any;
	}
}

internal sealed class NameIsNode( Data data ) : FromNode<uint, bool>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly uint[] names = data.Tokens( "m_comparisionIDs" );
	readonly bool not = data.Int( "m_comparison" ) != 0;
	protected override bool Work( GraphInstance graph ) => names.Contains( input.Get( graph ) ) != not;
}

internal sealed class CompareNode( Data data ) : FromNode<float, bool>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly int withNode = data.Int( "m_comparandValueNodeIdx", -1 );
	readonly int comparison = data.Int( "m_comparison" );
	readonly float epsilon = data.Float( "m_epsilon" ), with = data.Float( "m_comparisonValue" );
	ValueNode<float> other;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		other = graph.Find<ValueNode<float>>( withNode );
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		base.Use( graph, use );
		Use( other, graph, use );
	}

	protected override bool Work( GraphInstance graph )
	{
		var (a, b) = (input.Get( graph ), other?.Get( graph ) ?? with);
		return comparison switch
		{
			0 => a >= b,
			1 => a <= b,
			2 => MathF.Abs( a - b ) <= epsilon,
			3 => a > b,
			_ => a < b,
		};
	}
}

internal sealed class InRangeNode( Data data ) : FromNode<float, bool>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly float least = data.Has( "m_range" ) ? data.Table( "m_range" ).Float( "m_begin" ) : data.Float( "m_rangeMin" );
	readonly float most = data.Has( "m_range" ) ? data.Table( "m_range" ).Float( "m_end" ) : data.Float( "m_rangeMax" );
	readonly bool inclusive = data.Bool( "m_isInclusiveCheck", true );
	protected override bool Work( GraphInstance graph ) => input.Get( graph ) is var x && (inclusive ? x >= least && x <= most : x > least && x < most);
}

internal sealed class MathNode( Data data ) : FromNode<float, float>( data.Int( "m_inputValueNodeIdxA", -1 ) )
{
	readonly int withNode = data.Int( "m_inputValueNodeIdxB", -1 ), operation = data.Int( "m_operator" );
	readonly float with = data.Float( "m_valueB" );
	readonly bool absolute = data.Bool( "m_returnAbsoluteResult" ), negated = data.Bool( "m_returnNegatedResult" );
	ValueNode<float> other;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		other = graph.Find<ValueNode<float>>( withNode );
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		base.Use( graph, use );
		Use( other, graph, use );
	}

	protected override float Work( GraphInstance graph )
	{
		var (a, b) = (input.Get( graph ), other?.Get( graph ) ?? with);
		var x = operation switch
		{
			0 => a + b,
			1 => a - b,
			2 => a * b,
			3 => MathF.Abs( b ) < 1e-6f ? 0 : a / b,
			4 => MathF.Abs( b ) < 1e-6f ? 0 : a % b,
			5 => MathF.Abs( a ),
			6 => -a,
			7 => MathF.Floor( a ),
			8 => MathF.Ceiling( a ),
			9 => MathF.Truncate( a ),
			10 => a - MathF.Truncate( a ),
			_ => 1 - (a - MathF.Truncate( a )),
		};
		if ( absolute ) x = MathF.Abs( x );
		return negated ? -x : x;
	}
}

internal sealed class ClampNode( Data data ) : FromNode<float, float>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly float least = data.Has( "m_clampRange" ) ? data.Table( "m_clampRange" ).Float( "m_begin" ) : data.Float( "m_clampMin" );
	readonly float most = data.Has( "m_clampRange" ) ? data.Table( "m_clampRange" ).Float( "m_end" ) : data.Float( "m_clampMax" );
	protected override float Work( GraphInstance graph ) => MathF.Min( MathF.Max( input.Get( graph ), least ), most );
}

internal sealed class RemapNode( Data data ) : FromNode<float, float>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly float fromLeast = data.Float( "m_inputRangeMin" ), fromMost = data.Float( "m_inputRangeMax", 1 );
	readonly float toLeast = data.Float( "m_outputRangeMin" ), toMost = data.Float( "m_outputRangeMax", 1 );

	protected override float Work( GraphInstance graph )
		=> toLeast + (toMost - toLeast) * (fromMost == fromLeast ? 0 : Math.Clamp( (input.Get( graph ) - fromLeast) / (fromMost - fromLeast), 0, 1 ));
}

internal sealed class SwitchNode( Data data ) : FromNode<bool, float>( data.Int( "m_switchValueNodeIdx", -1 ) )
{
	readonly int yesNode = data.Int( "m_trueValueNodeIdx", -1 ), noNode = data.Int( "m_falseValueNodeIdx", -1 );
	readonly float yes = data.Float( "m_trueValue" ), no = data.Float( "m_falseValue" );
	ValueNode<float> whenYes, whenNo;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(whenYes, whenNo) = (graph.Find<ValueNode<float>>( yesNode ), graph.Find<ValueNode<float>>( noNode ));
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		base.Use( graph, use );
		Use( whenYes, graph, use );
		Use( whenNo, graph, use );
	}

	protected override float Work( GraphInstance graph ) => input.Get( graph ) ? whenYes?.Get( graph ) ?? yes : whenNo?.Get( graph ) ?? no;
}

/// <summary>
/// Picked when it starts, and kept.
/// </summary>
internal sealed class RandomNode( Data data ) : ValueNode<float>
{
	readonly float least = data.Float( "m_min" ), most = data.Float( "m_max", 1 );
	float picked;
	protected override void Begin( GraphInstance graph ) => picked = graph.Random( least, most );
	protected override float Work( GraphInstance graph ) => picked;
}

/// <summary>
/// Goes over to a new value in a fixed time.
/// </summary>
internal sealed class EaseNode( Data data ) : FromNode<float, float>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly float time = data.Float( "m_easeTime" ), start = data.Float( "m_startValue" );
	readonly int easing = data.Int( "m_easingOp" );
	readonly bool hasStart = data.Bool( "m_useStartValue" );
	float from, to, now, passed;

	protected override void Begin( GraphInstance graph )
	{
		from = to = now = hasStart ? start : input.Get( graph );
		passed = 0;
	}

	protected override float Work( GraphInstance graph )
	{
		var goal = input.Get( graph );
		if ( MathF.Abs( now - goal ) < 0.01f )
		{
			passed = 0;
			return from = to = now = goal;
		}

		if ( goal != to ) (from, to, passed) = (now, goal, 0);
		passed += graph.Delta;
		return now = from + (to - from) * Easing.At( easing, time > 0 ? Math.Clamp( passed / time, 0, 1 ) : 1 );
	}
}

internal sealed class SpringNode( Data data ) : FromNode<float, float>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly float start = data.Float( "m_startValue" ), speed = 2 * MathF.PI * data.Float( "m_hertz" ), damping = data.Float( "m_dampingRatio", 1 );
	readonly bool hasStart = data.Bool( "m_useStartValue" );
	float now, velocity;

	protected override void Begin( GraphInstance graph ) => (now, velocity) = (hasStart ? start : input.Get( graph ), 0);

	protected override float Work( GraphInstance graph )
	{
		var (goal, step) = (input.Get( graph ), graph.Delta);
		velocity = (velocity - speed * speed * step * (now - goal)) / (1 + 2 * damping * speed * step + speed * speed * step * step);
		return now += velocity * step;
	}
}

internal sealed class VectorNode( Data data ) : FromNode<Vector3, Vector3>( data.Int( "m_inputVectorValueNodeIdx", -1 ) )
{
	readonly int[] parts = [data.Int( "m_inputValueXNodeIdx", -1 ), data.Int( "m_inputValueYNodeIdx", -1 ), data.Int( "m_inputValueZNodeIdx", -1 )];
	ValueNode<float> x, y, z;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(x, y, z) = (graph.Find<ValueNode<float>>( parts[0] ), graph.Find<ValueNode<float>>( parts[1] ), graph.Find<ValueNode<float>>( parts[2] ));
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		base.Use( graph, use );
		Use( x, graph, use );
		Use( y, graph, use );
		Use( z, graph, use );
	}

	protected override Vector3 Work( GraphInstance graph )
	{
		var from = input?.Get( graph ) ?? Vector3.Zero;
		return new Vector3( x?.Get( graph ) ?? from.x, y?.Get( graph ) ?? from.y, z?.Get( graph ) ?? from.z );
	}
}

internal sealed class VectorPartNode( Data data ) : FromNode<Vector3, float>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly int part = data.Int( "m_desiredInfo" );

	protected override float Work( GraphInstance graph )
	{
		var x = input.Get( graph );
		return part switch
		{
			0 => x.x,
			1 => x.y,
			2 => x.z,
			3 => x.Length,
			4 => MathF.Atan2( x.y, x.x ).RadianToDegree(),
			_ => MathF.Atan2( x.z, MathF.Sqrt( x.x * x.x + x.y * x.y ) ).RadianToDegree(),
		};
	}
}

internal sealed class TargetOffsetNode( Data data ) : FromNode<Target, Target>( data.Int( "m_inputValueNodeIdx", -1 ) )
{
	readonly int moveNode = data.Int( "m_translationOffsetNodeIdx", -1 );
	readonly Vector3 move = data.Vector( "m_translationOffset" );
	readonly Rotation turn = data.Rotation( "m_rotationOffset" );
	readonly bool follows = data.Bool( "m_followTargetRotation" ) || data.Bool( "m_isBoneSpaceOffset" );
	ValueNode<Vector3> moveFrom;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		moveFrom = graph.Find<ValueNode<Vector3>>( moveNode );
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		base.Use( graph, use );
		Use( moveFrom, graph, use );
	}

	// A bone's place isn't known until it's used, so its offset is kept beside it
	public Transform Offset { get; private set; }
	public bool Follows => follows;

	protected override Target Work( GraphInstance graph )
	{
		var target = input.Get( graph );
		Offset = new Transform( moveFrom?.Get( graph ) ?? move, turn );
		return target.IsSet && !target.IsBone ? target with { Place = Apply( target.Place ) } : target;
	}

	public Transform Apply( Transform place )
		=> new( place.Position + (follows ? place.Rotation * Offset.Position : Offset.Position), place.Rotation * Offset.Rotation, place.Scale );
}

/// <summary>
/// A state's time.
/// </summary>
internal sealed class TimeNode( Data data ) : ValueNode<bool>
{
	readonly int stateNode = data.Int( "m_sourceStateNodeIdx", -1 ), withNode = data.Int( "m_inputValueNodeIdx", -1 );
	readonly int type = data.Int( "m_type" ), comparison = data.Int( "m_operator" );
	readonly float with = data.Float( "m_comparand" );
	StateNode state;
	ValueNode<float> other;

	public override void Bind( GraphInstance graph ) => (state, other) = (graph.Find<StateNode>( stateNode ), graph.Find<ValueNode<float>>( withNode ));
	protected override void Use( GraphInstance graph, bool use ) => Use( other, graph, use );

	protected override bool Work( GraphInstance graph )
	{
		var b = other?.Get( graph ) ?? with;
		var a = type switch
		{
			0 => state.Time,
			1 => state.Sync.TimeAt( state.Time ).Part,
			2 => state.Time * state.Duration,
			_ => state.Elapsed,
		};
		return comparison switch
		{
			0 => a < b,
			1 => a <= b,
			2 => a > b,
			_ => a >= b,
		};
	}
}

internal sealed class StateDoneNode( Data data ) : ValueNode<bool>
{
	readonly int stateNode = data.Int( "m_sourceStateNodeIdx", -1 ), timeNode = data.Int( "m_transitionDurationOverrideNodeIdx", -1 );
	readonly float time = data.Float( "m_transitionDuration" );
	readonly bool fully = data.Bool( "m_requireFullyInState" );
	StateNode state;
	ValueNode<float> other;

	public override void Bind( GraphInstance graph ) => (state, other) = (graph.Find<StateNode>( stateNode ), graph.Find<ValueNode<float>>( timeNode ));
	protected override void Use( GraphInstance graph, bool use ) => Use( other, graph, use );

	protected override bool Work( GraphInstance graph )
	{
		if ( fully && state.Phase == StatePhase.In ) return false;
		if ( state.Duration <= 0 ) return true;
		return state.Time >= 1 - Math.Clamp( (other?.Get( graph ) ?? time) / state.Duration, 0, 1 );
	}
}

/// <summary>
/// Whether states said something this frame.
/// </summary>
internal sealed class GraphEventNode( Data data ) : ValueNode<bool>
{
	readonly int stateNode = data.Int( "m_sourceStateNodeIdx", -1 ), rules = data.Table( "m_rules" ).Int( "m_flags" );
	readonly (uint Name, int Type)[] wanted = Array.ConvertAll( data.Tables( "m_conditions" ), x => (x.Token( "m_eventID" ), x.Int( "m_eventTypeCondition" )) );
	StateNode state;

	public override void Bind( GraphInstance graph ) => state = graph.Find<StateNode>( stateNode );

	protected override bool Work( GraphInstance graph )
	{
		var (from, to) = (rules & 1) != 0 && state is not null ? state.EventRange : (0, graph.Events.Count);
		var all = (rules & 0x20) != 0;
		foreach ( var (name, type) in wanted )
		{
			var found = false;
			for ( var i = from; i < Math.Min( to, graph.Events.Count ) && !found; i++ )
			{
				var said = graph.Events[i];
				found = said.Name == name && (type == 5 || type == (int)said.Type) && (said.Active || (rules & 2) == 0);
			}

			if ( found != all ) return found;
		}

		return all;
	}
}

internal enum GraphEventType
{
	Entry,
	FullyIn,
	Exit,
	Timed,
	Generic,
}

internal readonly record struct GraphEvent( uint Name, GraphEventType Type, bool Active );

internal static class Easing
{
	public static float At( int easing, float x ) => easing switch
	{
		1 => x * x,
		2 => 1 - (1 - x) * (1 - x),
		3 => InOut( x, 2 ),
		4 => x * x * x,
		5 => 1 - MathF.Pow( 1 - x, 3 ),
		6 => InOut( x, 3 ),
		7 => MathF.Pow( x, 4 ),
		8 => 1 - MathF.Pow( 1 - x, 4 ),
		9 => InOut( x, 4 ),
		10 => MathF.Pow( x, 5 ),
		11 => 1 - MathF.Pow( 1 - x, 5 ),
		12 => InOut( x, 5 ),
		13 => 1 - MathF.Cos( x * MathF.PI / 2 ),
		14 => MathF.Sin( x * MathF.PI / 2 ),
		15 => (1 - MathF.Cos( x * MathF.PI )) / 2,
		16 => x <= 0 ? 0 : MathF.Pow( 2, 10 * (x - 1) ),
		17 => x >= 1 ? 1 : 1 - MathF.Pow( 2, -10 * x ),
		18 => x <= 0 ? 0 : x >= 1 ? 1 : x < 0.5f ? MathF.Pow( 2, 20 * x - 10 ) / 2 : 1 - MathF.Pow( 2, 10 - 20 * x ) / 2,
		19 => 1 - MathF.Sqrt( 1 - x * x ),
		20 => MathF.Sqrt( 1 - (1 - x) * (1 - x) ),
		21 => x < 0.5f ? (1 - MathF.Sqrt( 1 - 4 * x * x )) / 2 : (1 + MathF.Sqrt( 1 - 4 * (1 - x) * (1 - x) )) / 2,
		_ => x,
	};

	static float InOut( float x, int power ) => x < 0.5f ? MathF.Pow( 2 * x, power ) / 2 : 1 - MathF.Pow( 2 - 2 * x, power ) / 2;
}

/// <summary>
/// A mask by its name in the skeleton.
/// </summary>
internal sealed class MaskNode( Data data ) : ValueNode<float[]>
{
	readonly uint name = data.Token( "m_boneMaskID" );
	float[] weights;
	public override void Bind( GraphInstance graph ) => weights = graph.Skeleton.Mask( name ) ?? Enumerable.Repeat( 1f, graph.Skeleton.Bones.Length ).ToArray();
	protected override float[] Work( GraphInstance graph ) => weights;
}

internal sealed class SameMaskNode( Data data ) : ValueNode<float[]>
{
	readonly float weight = data.Float( "m_boneWeight" );
	float[] weights;

	protected override float[] Work( GraphInstance graph )
	{
		if ( weights is null ) Array.Fill( weights = new float[graph.Skeleton.Bones.Length], weight );
		return weights;
	}
}

internal sealed class MixMaskNode( Data data, bool isSwitch ) : ValueNode<float[]>
{
	readonly int fromNode = data.Int( isSwitch ? "m_falseMaskNodeIdx" : "m_sourceMaskNodeIdx", -1 );
	readonly int toNode = data.Int( isSwitch ? "m_trueMaskNodeIdx" : "m_targetMaskNodeIdx", -1 );
	readonly int byNode = data.Int( isSwitch ? "m_switchValueNodeIdx" : "m_blendWeightValueNodeIdx", -1 );
	readonly float time = data.Float( "m_blendTime" );
	readonly bool dynamic = data.Bool( "m_switchDynamically", true );
	ValueNode<float[]> from, to;
	ValueNode by;
	float[] mixed;
	float at;
	bool started;

	public override void Bind( GraphInstance graph )
	{
		(from, to, by) = (graph.Find<ValueNode<float[]>>( fromNode ), graph.Find<ValueNode<float[]>>( toNode ), graph.Find<ValueNode>( byNode ));
	}

	protected override void Use( GraphInstance graph, bool use )
	{
		Use( from, graph, use );
		Use( to, graph, use );
		Use( by, graph, use );
	}

	protected override void Begin( GraphInstance graph ) => started = false;

	float Amount( GraphInstance graph )
	{
		if ( by is ValueNode<float> weight ) return Math.Clamp( weight.Get( graph ), 0, 1 );
		if ( started && !dynamic ) return at;
		var goal = ((ValueNode<bool>)by).Get( graph ) ? 1f : 0f;
		at = started && time > 0 ? at + Math.Clamp( goal - at, -graph.Delta / time, graph.Delta / time ) : goal;
		started = true;
		return at;
	}

	protected override float[] Work( GraphInstance graph )
	{
		var amount = Amount( graph );
		if ( amount <= 0 ) return from.Get( graph );
		if ( amount >= 1 ) return to.Get( graph );
		var (a, b) = (from.Get( graph ), to.Get( graph ));
		mixed ??= new float[a.Length];
		for ( var i = 0; i < mixed.Length; i++ ) mixed[i] = MathX.Lerp( a[i], b[i], amount );
		return mixed;
	}
}
