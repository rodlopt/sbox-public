namespace Sandbox.Portable.Animation;

/// <summary>
/// What a node plays this frame: a pose from the graph's pool, or none, and how far it takes the character.
/// </summary>
internal struct Played
{
	public Pose Pose;
	public Transform Motion;

	public static readonly Played Nothing = new() { Motion = Transform.Zero };
}

/// <summary>
/// A node that plays. <see cref="Time"/> is the part of <see cref="Duration"/> it's at.
/// </summary>
internal abstract class PoseNode : GraphNode
{
	public float Duration { get; protected set; }
	public float Time { get; protected set; }
	public float Before { get; protected set; }

	public virtual SyncTrack Sync => SyncTrack.None;

	public void Initialize( GraphInstance graph, SyncTime at = default )
	{
		if ( Enter( graph ) ) Begin( graph, at );
	}

	public void Shutdown( GraphInstance graph )
	{
		if ( !Leave() ) return;
		End( graph );
		Forget();
	}

	public Played Update( GraphInstance graph, SyncRange? range = null )
	{
		IsNew( graph );
		return Play( graph, range );
	}

	protected abstract void Begin( GraphInstance graph, SyncTime at );
	protected virtual void End( GraphInstance graph ) { }
	protected abstract Played Play( GraphInstance graph, SyncRange? range );

	protected void CopyTime( PoseNode from ) => (Duration, Time, Before) = (from.Duration, from.Time, from.Before);

	/// <summary>
	/// Go on by this frame's time, or to where what it's synchronized with goes.
	/// </summary>
	protected void Advance( GraphInstance graph, SyncRange? range, bool loops, int extraOffset = 0 )
	{
		if ( range is { } to )
		{
			(Before, Time) = (Sync.PartAt( to.From, extraOffset ), Sync.PartAt( to.To, extraOffset ));
			return;
		}

		Before = Time;
		Time += Duration > 0 ? graph.Delta * graph.Speed / Duration : 0;
		if ( Time > 1 ) Time = loops ? Time - MathF.Floor( Time ) : 1;
	}
}

internal sealed class ClipNode( Data data ) : PoseNode
{
	readonly int slot = data.Int( "m_dataSlotIdx", -1 ), reverseNode = data.Int( "m_playInReverseValueNodeIdx", -1 ), resetNode = data.Int( "m_resetTimeValueNodeIdx", -1 );
	readonly int syncOffset = data.Int( "m_startSyncEventOffset" );
	readonly bool moves = data.Bool( "m_sampleRootMotion", true ), loops = data.Bool( "m_allowLooping" );
	readonly float speed = data.Float( "m_speedMultiplier", 1 );
	readonly uint[] says = data.Tokens( "m_graphEvents" );
	ClipFile clip;
	ValueNode<bool> reverse, reset;
	bool backwards;

	public override SyncTrack Sync => clip?.Sync ?? SyncTrack.None;

	public override void Bind( GraphInstance graph )
	{
		clip = graph.Clip( slot );
		(reverse, reset) = (graph.Find<ValueNode<bool>>( reverseNode ), graph.Find<ValueNode<bool>>( resetNode ));
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		reverse?.Initialize( graph );
		reset?.Initialize( graph );
		backwards = false;
		Duration = clip is null || speed == 0 ? 0 : clip.Duration / speed;
		Time = Before = Sync.PartAt( at, syncOffset );
	}

	protected override void End( GraphInstance graph )
	{
		reverse?.Shutdown( graph );
		reset?.Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		if ( clip is null ) return Played.Nothing;
		if ( reverse is not null && reverse.Get( graph ) != backwards ) (backwards, Time) = (!backwards, 1 - Time);
		if ( reset?.Get( graph ) == true ) Time = backwards ? 1 : 0;
		Advance( graph, range, loops, syncOffset );
		foreach ( var name in says ) graph.Events.Add( new GraphEvent( name, GraphEventType.Generic, graph.IsActive ) );

		var pose = graph.Take();
		var (from, to) = backwards ? (1 - Before, 1 - Time) : (Before, Time);
		clip.Sample( to, pose.Bones );
		if ( !backwards ) graph.Happens( clip, from, to );
		return new Played { Pose = pose, Motion = moves ? backwards ? clip.MotionAt( from ).ToLocal( clip.MotionAt( to ) ) : clip.Motion( from, to ) : Transform.Zero };
	}
}

/// <summary>
/// One moment of a clip.
/// </summary>
internal sealed class MomentNode( Data data ) : PoseNode
{
	readonly int slot = data.Int( "m_dataSlotIdx", -1 ), timeNode = data.Int( "m_poseTimeValueNodeIdx", -1 );
	readonly float least = data.Has( "m_inputTimeRemapRange" ) ? data.Table( "m_inputTimeRemapRange" ).Float( "m_begin" ) : 0;
	readonly float most = data.Has( "m_inputTimeRemapRange" ) ? data.Table( "m_inputTimeRemapRange" ).Float( "m_end" ) : 1;
	readonly float fixedTime = data.Float( "m_userSpecifiedTime" );
	readonly bool inFrames = data.Bool( "m_useFramesAsInput" );
	ClipFile clip;
	ValueNode<float> time;

	public override void Bind( GraphInstance graph ) => (clip, time) = (graph.Clip( slot ), graph.Find<ValueNode<float>>( timeNode ));

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		time?.Initialize( graph );
		(Duration, Time, Before) = (0, 0, 0);
	}

	protected override void End( GraphInstance graph ) => time?.Shutdown( graph );

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		if ( clip is null ) return Played.Nothing;
		var at = time is null ? fixedTime : time.Get( graph );
		if ( time is not null && most != least ) at = (at - least) / (most - least);
		if ( inFrames ) at /= Math.Max( clip.Frames - 1, 1 );
		var pose = graph.Take();
		clip.Sample( at, pose.Bones );
		return new Played { Pose = pose, Motion = Transform.Zero };
	}
}

/// <summary>
/// The skeleton's own pose, or no difference to any.
/// </summary>
internal sealed class StillNode( bool zero ) : PoseNode
{
	protected override void Begin( GraphInstance graph, SyncTime at ) { }

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		var pose = graph.Take();
		if ( zero ) Array.Fill( pose.Bones, new Transform( Vector3.Zero, Rotation.Identity, Vector3.Zero ) );
		else graph.Skeleton.Reference.CopyTo( pose.Bones, 0 );
		return new Played { Pose = pose, Motion = Transform.Zero };
	}
}

/// <summary>
/// Plays one of several, picked when it starts.
/// </summary>
internal sealed class PickNode( Data data, bool byNumber ) : PoseNode
{
	readonly int[] optionNodes = data.Ints( "m_optionNodeIndices" ), conditionNodes = data.Ints( "m_conditionNodeIndices" ), weights = data.Ints( "m_optionWeights" );
	readonly int numberNode = data.Int( "m_parameterNodeIdx", -1 );
	readonly bool weighted = data.Bool( "m_hasWeightsSet" );
	PoseNode[] options;
	ValueNode<bool>[] conditions;
	ValueNode<float> number;
	PoseNode picked;

	public override SyncTrack Sync => picked?.Sync ?? SyncTrack.None;

	public override void Bind( GraphInstance graph )
	{
		options = Array.ConvertAll( optionNodes, graph.Find<PoseNode> );
		conditions = Array.ConvertAll( conditionNodes, graph.Find<ValueNode<bool>> );
		number = graph.Find<ValueNode<float>>( numberNode );
	}

	int Pick( GraphInstance graph )
	{
		if ( !byNumber )
		{
			var first = Array.FindIndex( conditions, x => x.Get( graph ) );
			return first;
		}

		var value = number.Get( graph );
		if ( !weighted ) return (((int)MathF.Floor( value ) % options.Length) + options.Length) % options.Length;
		var left = (value - MathF.Floor( value )) * weights.Sum();
		for ( var i = 0; i < options.Length; i++ )
			if ( (left -= weights[i]) < 0 ) return i;
		return options.Length - 1;
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		number?.Initialize( graph );
		foreach ( var condition in conditions ) condition.Initialize( graph );
		picked = options.ElementAtOrDefault( Pick( graph ) );
		(Duration, Time, Before) = (0, 0, 0);
		if ( picked is null ) return;
		picked.Initialize( graph, at );
		CopyTime( picked );
	}

	protected override void End( GraphInstance graph )
	{
		picked?.Shutdown( graph );
		picked = null;
		number?.Shutdown( graph );
		foreach ( var condition in conditions ) condition.Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		if ( picked is null ) return Played.Nothing;
		var played = picked.Update( graph, range );
		CopyTime( picked );
		return played;
	}
}

/// <summary>
/// Changes how fast time goes for another.
/// </summary>
internal sealed class SpeedNode( Data data ) : PoseNode
{
	readonly int childNode = data.Int( "m_childNodeIdx", -1 ), speedNode = data.Int( "m_inputValueNodeIdx", -1 );
	readonly float otherwise = data.Float( "m_defaultInputValue", 1 );
	PoseNode child;
	ValueNode<float> speed;

	public override SyncTrack Sync => child.Sync;
	public override void Bind( GraphInstance graph ) => (child, speed) = (graph.Find<PoseNode>( childNode ), graph.Find<ValueNode<float>>( speedNode ));

	void Take( float by )
	{
		CopyTime( child );
		Duration = by > 0 ? child.Duration / by : child.Duration;
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		speed?.Initialize( graph );
		child.Initialize( graph, at );
		Take( Math.Max( speed?.Get( graph ) ?? otherwise, 0 ) );
	}

	protected override void End( GraphInstance graph )
	{
		child.Shutdown( graph );
		speed?.Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		var by = Math.Max( speed?.Get( graph ) ?? otherwise, 0 );
		var before = graph.Speed;
		graph.Speed *= by;
		var played = child.Update( graph, range );
		graph.Speed = before;
		Take( by );
		return played;
	}
}

/// <summary>
/// Plays up to three of several at once, in step, by where a value is among them.
/// </summary>
internal abstract class BlendNode( Data data ) : PoseNode
{
	readonly int[] sourceNodes = data.Ints( "m_sourceNodeIndices" );
	readonly bool loops = data.Bool( "m_allowLooping" );
	protected PoseNode[] sources;
	SyncTrack sync = SyncTrack.None, two, three;

	/// <summary>
	/// Which are played, -1 for none, how far from the first to the second, and from those to the third.
	/// </summary>
	protected record struct Mixture( int First, int Second, int Third, float ToSecond, float ToThird );

	Mixture mixture;

	public override SyncTrack Sync => sync;
	public override void Bind( GraphInstance graph ) => sources = Array.ConvertAll( sourceNodes, graph.Find<PoseNode> );

	protected abstract void UseValues( GraphInstance graph, bool use );
	protected abstract Mixture Choose( GraphInstance graph );

	void Work( GraphInstance graph )
	{
		mixture = Choose( graph );
		var first = sources[mixture.First];
		(sync, Duration) = (first.Sync, first.Duration);
		if ( mixture.Second >= 0 )
		{
			var second = sources[mixture.Second];
			var together = SyncTrack.Mix( sync, second.Sync, mixture.ToSecond, ref two );
			Duration = SyncTrack.Length( Duration, second.Duration, sync, second.Sync, together, mixture.ToSecond );
			sync = together;
		}

		if ( mixture.Third >= 0 )
		{
			var third = sources[mixture.Third];
			var together = SyncTrack.Mix( sync, third.Sync, mixture.ToThird, ref three );
			Duration = SyncTrack.Length( Duration, third.Duration, sync, third.Sync, together, mixture.ToThird );
			sync = together;
		}
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		foreach ( var source in sources ) source.Initialize( graph, at );
		UseValues( graph, true );
		Work( graph );
		Time = Before = sync.PartAt( at );
	}

	protected override void End( GraphInstance graph )
	{
		foreach ( var source in sources ) source.Shutdown( graph );
		UseValues( graph, false );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		Work( graph );
		Advance( graph, range, loops );
		var played = range ?? new SyncRange( sync.TimeAt( Before ), sync.TimeAt( Time ) );
		var result = sources[mixture.First].Update( graph, played );
		if ( mixture.Second >= 0 ) result = graph.Mix( result, sources[mixture.Second].Update( graph, played ), mixture.ToSecond );
		if ( mixture.Third >= 0 ) result = graph.Mix( result, sources[mixture.Third].Update( graph, played ), mixture.ToThird );
		return result;
	}
}

internal sealed class Blend1DNode( Data data ) : BlendNode( data )
{
	readonly int valueNode = data.Int( "m_parameterValueNodeIdx", -1 );
	readonly (int From, int To, float Start, float End)[] ranges = Array.ConvertAll( data.Tables( "m_blendRanges" ), x => (x.Int( "m_inputIdx0" ), x.Int( "m_inputIdx1" ), x.Float( "m_paramRangeStart" ), x.Float( "m_paramRangeEnd" )) );
	ValueNode<float> value;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		value = graph.Find<ValueNode<float>>( valueNode );
	}

	protected override void UseValues( GraphInstance graph, bool use )
	{
		if ( use ) value.Initialize( graph );
		else value.Shutdown( graph );
	}

	protected override Mixture Choose( GraphInstance graph )
	{
		if ( ranges.Length == 0 ) return new Mixture( 0, -1, -1, 0, 0 );
		var at = Math.Clamp( value.Get( graph ), ranges[0].Start, ranges[^1].End );
		var range = ranges[^1];
		foreach ( var x in ranges )
		{
			if ( at > x.End ) continue;
			range = x;
			break;
		}

		var part = range.End > range.Start ? Math.Clamp( (at - range.Start) / (range.End - range.Start), 0, 1 ) : 0;

		// Springs come close to their goal and stay there
		const float small = 1e-4f;
		return part <= small ? new Mixture( range.From, -1, -1, 0, 0 ) : part >= 1 - small ? new Mixture( range.To, -1, -1, 0, 0 ) : new Mixture( range.From, range.To, -1, part, 0 );
	}
}

internal sealed class Blend2DNode( Data data ) : BlendNode( data )
{
	readonly int xNode = data.Int( "m_inputParameterNodeIdx0", -1 ), yNode = data.Int( "m_inputParameterNodeIdx1", -1 );
	readonly Vector2[] points = Array.ConvertAll( data.List( "m_values" ), x => new Vector2( Convert.ToSingle( ((object[])x)[0] ), Convert.ToSingle( ((object[])x)[1] ) ) );
	readonly int[] corners = data.Ints( "m_indices" ), hull = data.Ints( "m_hullIndices" );
	ValueNode<float> x, y;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(x, y) = (graph.Find<ValueNode<float>>( xNode ), graph.Find<ValueNode<float>>( yNode ));
	}

	protected override void UseValues( GraphInstance graph, bool use )
	{
		foreach ( var value in (ReadOnlySpan<ValueNode<float>>)[x, y] )
		{
			if ( use ) value.Initialize( graph );
			else value.Shutdown( graph );
		}
	}

	static float Cross( Vector2 a, Vector2 b ) => a.x * b.y - a.y * b.x;

	protected override Mixture Choose( GraphInstance graph )
	{
		const float small = 1e-4f;
		var at = new Vector2( x.Get( graph ), y.Get( graph ) );
		for ( var i = 0; i + 2 < corners.Length; i += 3 )
		{
			var (a, b, c) = (points[corners[i]], points[corners[i + 1]], points[corners[i + 2]]);
			var area = Cross( b - a, c - a );
			if ( MathF.Abs( area ) < 1e-8f ) continue;
			var second = Cross( at - a, c - a ) / area;
			var third = Cross( b - a, at - a ) / area;
			var first = 1 - second - third;
			if ( first < -small || second < -small || third < -small ) continue;
			return Of( corners[i], corners[i + 1], corners[i + 2], first, second, third );
		}

		// Outside of them all: the nearest place on the edge
		var (best, near) = (new Mixture( 0, -1, -1, 0, 0 ), float.MaxValue);
		for ( var i = 0; i + 1 < hull.Length; i++ )
		{
			var (a, b) = (points[hull[i]], points[hull[i + 1]]);
			var along = b - a;
			var part = along.LengthSquared > 0 ? Math.Clamp( Vector2.Dot( at - a, along ) / along.LengthSquared, 0, 1 ) : 0;
			var distance = (at - (a + along * part)).LengthSquared;
			if ( distance >= near ) continue;
			(best, near) = (Of( hull[i], hull[i + 1], -1, 1 - part, part, 0 ), distance);
		}

		return best;
	}

	static Mixture Of( int a, int b, int c, float first, float second, float third )
	{
		const float small = 1e-4f;
		if ( first < small ) (a, b, c, first, second, third) = (b, c, -1, second, third, 0);
		if ( first < small ) (a, b, c, first, second, third) = (b, c, -1, second, third, 0);
		if ( second < small ) (b, c, second, third) = (c, -1, third, 0);
		if ( second < small ) return new Mixture( a, -1, -1, 0, 0 );
		return third < small ? new Mixture( a, b, -1, second / (first + second), 0 ) : new Mixture( a, b, c, second / (first + second), third );
	}
}
