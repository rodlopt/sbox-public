namespace Sandbox.Portable.Animation;

internal enum StatePhase
{
	Fully,
	In,
	Out,
}

/// <summary>
/// How much of a state machine shows when it's a layer over something else, which its states say.
/// </summary>
internal sealed class LayerShow
{
	public float Weight = 1;
	public float MotionWeight = 1;
	public float[] Mask;

	public void Reset( GraphInstance graph )
	{
		graph.Give( ref Mask );
		(Weight, MotionWeight) = (1, 1);
	}

	public void Limit( GraphInstance graph, float[] mask )
	{
		if ( Mask is null )
		{
			Mask = graph.TakeMask();
			mask.CopyTo( Mask, 0 );
			return;
		}

		for ( var i = 0; i < Mask.Length; i++ ) Mask[i] *= mask[i];
	}

	/// <summary>
	/// Go over to another. One that doesn't show at all has no say in which bones do.
	/// </summary>
	public void Mix( GraphInstance graph, LayerShow to, float amount )
	{
		if ( to.Mask is not null || Mask is not null )
		{
			if ( Weight <= 0 || amount >= 1 ) (Mask, to.Mask) = (to.Mask, Mask);
			else if ( to.Weight > 0 )
			{
				if ( Mask is null ) Array.Fill( Mask = graph.TakeMask(), 1f );
				for ( var i = 0; i < Mask.Length; i++ ) Mask[i] = MathX.Lerp( Mask[i], to.Mask?[i] ?? 1, amount );
			}
		}

		Weight = MathX.Lerp( Weight, to.Weight, amount );
		MotionWeight = MathX.Lerp( MotionWeight, to.MotionWeight, amount );
	}
}

internal sealed class StateNode( Data data ) : PoseNode
{
	readonly int childNode = data.Int( "m_childNodeIdx", -1 ), weightNode = data.Int( "m_layerWeightNodeIdx", -1 );
	readonly int motionNode = data.Int( "m_layerRootMotionWeightNodeIdx", -1 ), maskNode = data.Int( "m_layerBoneMaskNodeIdx", -1 );
	readonly uint[] entry = data.Tokens( "m_entryEvents" ), fully = data.Tokens( "m_fullyInStateEvents" ), exit = data.Tokens( "m_exitEvents" );
	readonly (uint Name, float Time, bool AtLeast)[] elapsed = Timed( data, "m_timedElapsedEvents" ), remaining = Timed( data, "m_timedRemainingEvents" );
	readonly bool off = data.Bool( "m_isOffState" ), byElapsed = data.Bool( "m_useActualElapsedTimeInStateForTimedEvents" );
	PoseNode child;
	ValueNode<float> weight, motion;
	ValueNode<float[]> mask;
	bool first;

	/// <summary>
	/// How long it has been playing, in seconds.
	/// </summary>
	public float Elapsed { get; private set; }

	public StatePhase Phase { get; set; }
	public (int From, int To) EventRange { get; private set; }
	public bool IsOff => off;

	static (uint, float, bool)[] Timed( Data data, string key )
		=> Array.ConvertAll( data.Tables( key ), x => (x.Token( "m_ID" ), x.Float( "m_timeValue" ), x.Int( "m_comparisonOperator" ) != 0) );

	public override SyncTrack Sync => child?.Sync ?? SyncTrack.None;

	public override void Bind( GraphInstance graph )
	{
		child = graph.Find<PoseNode>( childNode );
		(weight, motion, mask) = (graph.Find<ValueNode<float>>( weightNode ), graph.Find<ValueNode<float>>( motionNode ), graph.Find<ValueNode<float[]>>( maskNode ));
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		(Phase, Elapsed, first, EventRange) = (StatePhase.Fully, 0, true, default);
		(Duration, Time, Before) = (0, 0, 0);
		weight?.Initialize( graph );
		motion?.Initialize( graph );
		mask?.Initialize( graph );
		if ( child is null ) return;
		child.Initialize( graph, at );
		CopyTime( child );
	}

	protected override void End( GraphInstance graph )
	{
		child?.Shutdown( graph );
		weight?.Shutdown( graph );
		motion?.Shutdown( graph );
		mask?.Shutdown( graph );
		Phase = StatePhase.Fully;
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		var from = graph.Events.Count;
		var played = Played.Nothing;
		if ( child is not null )
		{
			played = child.Update( graph, range );
			CopyTime( child );
		}

		Elapsed += graph.Delta;
		Say( graph );
		EventRange = (from, graph.Events.Count);
		first = false;

		if ( graph.Layer is { } layer )
		{
			if ( off ) (layer.Weight, layer.MotionWeight) = (0, 0);
			else
			{
				if ( weight is not null ) layer.Weight *= Math.Clamp( weight.Get( graph ), 0, 1 );
				if ( motion is not null ) layer.MotionWeight *= Math.Clamp( motion.Get( graph ), 0, 1 );
				if ( mask is not null ) layer.Limit( graph, mask.Get( graph ) );
			}
		}

		return played;
	}

	void Say( GraphInstance graph )
	{
		void Each( uint[] names, GraphEventType type )
		{
			foreach ( var name in names ) graph.Events.Add( new GraphEvent( name, type, graph.IsActive ) );
		}

		if ( first || Phase == StatePhase.In ) Each( entry, GraphEventType.Entry );
		if ( Phase == StatePhase.Fully ) Each( fully, GraphEventType.FullyIn );
		if ( Phase == StatePhase.Out ) Each( exit, GraphEventType.Exit );

		var now = byElapsed ? Elapsed : Time * Duration;
		foreach ( var (name, time, atLeast) in elapsed )
			if ( atLeast ? now >= time : now <= time ) graph.Events.Add( new GraphEvent( name, GraphEventType.Timed, graph.IsActive ) );

		var left = (1 - Time) * Duration;
		foreach ( var (name, time, atLeast) in remaining )
			if ( atLeast ? left >= time : left <= time ) graph.Events.Add( new GraphEvent( name, GraphEventType.Timed, graph.IsActive ) );
	}
}

/// <summary>
/// Goes from what's playing, which can be another of these, to a state.
/// </summary>
internal sealed class TransitionNode( Data data ) : PoseNode
{
	const int Shortens = 1, InStep = 2, Matches = 4, MatchesEvent = 8, MatchesPart = 32, MatchesSeconds = 128, OffsetInSeconds = 256;

	readonly int targetNode = data.Int( "m_targetStateNodeIdx", -1 ), lengthNode = data.Int( "m_durationOverrideNodeIdx", -1 ), offsetNode = data.Int( "m_timeOffsetOverrideNodeIdx", -1 );
	readonly int maskNode = data.Int( "m_startBoneMaskNodeIdx", -1 );
	readonly float length = data.Float( "m_duration" ), offset = data.Float( "m_timeOffset" ), maskPart = data.Float( "m_boneMaskBlendInTimePercentage" );
	readonly int options = data.Int( "m_transitionOptions" ), easing = data.Int( "m_blendWeightEasingOp" ), motions = data.Int( "m_rootMotionBlend" );
	LayerShow targetShow;
	StateNode target;
	PoseNode source;
	ValueNode<float> lengthFrom, offsetFrom;
	ValueNode<float[]> mask;
	float seconds, progress;
	SyncTrack sync = SyncTrack.None, two;

	public StateNode Target => target;
	public PoseNode Source => source;
	public bool IsDone => progress >= 1;
	public float Progress => progress;
	public override SyncTrack Sync => sync;

	public override void Bind( GraphInstance graph )
	{
		targetShow = new();
		target = graph.Find<StateNode>( targetNode );
		(lengthFrom, offsetFrom, mask) = (graph.Find<ValueNode<float>>( lengthNode ), graph.Find<ValueNode<float>>( offsetNode ), graph.Find<ValueNode<float[]>>( maskNode ));
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		lengthFrom?.Initialize( graph );
		offsetFrom?.Initialize( graph );
		mask?.Initialize( graph );
		progress = 0;
	}

	protected override void End( GraphInstance graph )
	{
		// The target plays on: the state machine shuts it down
		source?.Shutdown( graph );
		source = null;
		lengthFrom?.Shutdown( graph );
		offsetFrom?.Shutdown( graph );
		mask?.Shutdown( graph );
	}

	/// <summary>
	/// Take over from something that has played this frame.
	/// </summary>
	public Played Start( GraphInstance graph, PoseNode from, Played played )
	{
		source = from;
		if ( from is StateNode state ) state.Phase = StatePhase.Out;
		if ( from is TransitionNode transition ) transition.Target.Phase = StatePhase.Out;

		seconds = Math.Max( lengthFrom?.Get( graph ) ?? length, 0 );
		if ( (options & Shortens) != 0 && from.Duration > 0 ) seconds = Math.Min( seconds, (1 - from.Time) * from.Duration );
		// The frame it starts in counts
		progress = seconds > 0 ? Math.Min( Math.Max( graph.Delta, graph.HeldDelta ) / seconds, 1 ) : 1;

		var ahead = offsetFrom?.Get( graph ) ?? offset;
		SyncTime at;
		if ( (options & InStep) != 0 ) at = from.Sync.TimeAt( from.Time );
		else if ( (options & Matches) != 0 )
		{
			var there = from.Sync.TimeAt( from.Time );
			at = new SyncTime( (options & MatchesEvent) != 0 ? there.Event : 0, (options & MatchesPart) != 0 ? there.Part : 0 );
			if ( (options & OffsetInSeconds) == 0 ) at = After( at, ahead );
		}
		else at = (options & OffsetInSeconds) != 0 ? default : After( default, ahead );

		target.Initialize( graph, at );
		target.Phase = StatePhase.In;

		if ( (options & (OffsetInSeconds | MatchesSeconds)) != 0 && target.Duration > 0 )
		{
			var part = (options & OffsetInSeconds) != 0 ? ahead / target.Duration : 0;
			if ( (options & MatchesSeconds) != 0 ) part += from.Time * from.Duration / target.Duration;
			target.Shutdown( graph );
			target.Initialize( graph, target.Sync.TimeAt( part - MathF.Floor( part ) ) );
			target.Phase = StatePhase.In;
		}

		return Mix( graph, played, Enter( graph, null, true ), true );
	}

	static SyncTime After( SyncTime at, float events )
	{
		var part = at.Part + events;
		return new SyncTime( at.Event + (int)MathF.Floor( part ), part - MathF.Floor( part ) );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		progress = seconds > 0 ? Math.Min( progress + graph.Delta / seconds, 1 ) : 1;

		// A transition that ended leaves its state
		if ( source is TransitionNode { IsDone: true } done ) source = done.Leave( graph );

		// What's left keeps step with what's entered when that began in step with it
		var follows = (options & (InStep | MatchesEvent | MatchesPart)) is MatchesEvent or MatchesPart or (MatchesEvent | MatchesPart) && target.Duration > 0 && source.Duration > 0;
		var next = follows ? Enter( graph, range, false ) : default;
		if ( follows ) range = new SyncRange( target.Sync.TimeAt( target.Before ), target.Sync.TimeAt( target.Time ) );

		var active = graph.IsActive;
		graph.IsActive = false;
		var inStep = (options & InStep) != 0;
		if ( inStep )
		{
			Together();
			Advance( graph, range, true );
			range = new SyncRange( sync.TimeAt( Before ), sync.TimeAt( Time ) );
		}

		var played = source.Update( graph, inStep || follows ? range : null );
		graph.IsActive = active;
		return Mix( graph, played, follows ? next : Enter( graph, inStep ? range : null, false ), false );
	}

	/// <summary>
	/// Shut down but for the target, which its user goes on with.
	/// </summary>
	public StateNode Leave( GraphInstance graph )
	{
		var state = target;
		Shutdown( graph );
		return state;
	}

	void Together()
	{
		var amount = Easing.At( easing, progress );
		sync = SyncTrack.Mix( source.Sync, target.Sync, amount, ref two );
		Duration = SyncTrack.Length( source.Duration, target.Duration, source.Sync, target.Sync, sync, amount );
	}

	/// <summary>
	/// Play the target. How much of it shows is kept for the mixing.
	/// </summary>
	Played Enter( GraphInstance graph, SyncRange? range, bool starts )
	{
		var show = graph.Layer;
		if ( show is not null )
		{
			targetShow.Reset( graph );
			graph.Layer = targetShow;
		}

		var (delta, held) = (graph.Delta, graph.HeldDelta);
		// One that takes its time from what it leaves is already where that got to this frame
		if ( starts && (options & (InStep | Matches | MatchesSeconds)) != 0 ) (graph.Delta, graph.HeldDelta) = (0, Math.Max( delta, held ));
		var next = target.Update( graph, range );
		(graph.Delta, graph.HeldDelta) = (delta, held);
		graph.Layer = show;
		return next;
	}

	Played Mix( GraphInstance graph, Played played, Played next, bool starts )
	{
		var amount = progress >= 1 ? 1 : Easing.At( easing, progress );
		if ( graph.Layer is { } show )
		{
			show.Mix( graph, targetShow, amount );
			targetShow.Reset( graph );
		}

		if ( (options & InStep) != 0 )
		{
			Together();
			if ( starts ) Time = Before = sync.PartAt( target.Sync.TimeAt( target.Time ) );
		}
		else
		{
			CopyTime( target );
			sync = target.Sync;
		}

		var (from, to) = (played.Motion, next.Motion);
		Played mixed;
		if ( mask is not null && progress < maskPart && played.Pose is not null && next.Pose is not null )
		{
			// The bones of the mask go first, and the rest catch up
			var start = maskPart > 0 ? progress / maskPart : 1;
			var weights = graph.TakeMask();
			var first = mask.Get( graph );
			for ( var i = 0; i < weights.Length; i++ ) weights[i] = MathX.Lerp( first[i], 1, start );
			played.Pose.Mix( next.Pose, amount, weights );
			graph.Give( ref weights );
			graph.Give( ref next.Pose );
			mixed = played;
		}
		else mixed = graph.Mix( played, next, amount );

		mixed.Motion = motions switch
		{
			1 => from.ToWorld( to ),
			2 => to,
			3 => from,
			_ => Pose.Mix( from, to, amount ),
		};
		return mixed;
	}
}

internal sealed class StateMachineNode( Data data ) : PoseNode
{
	readonly record struct Way( int To, int Transition, int Condition, bool Forced );
	readonly record struct Definition( int State, int Entry, Way[] Ways );

	readonly int start = data.Int( "m_defaultStateIndex" );
	readonly Definition[] definitions = Array.ConvertAll( data.Tables( "m_stateDefinition" ), x => new Definition( x.Int( "m_stateNodeIdx", -1 ), x.Int( "m_entryConditionNodeIdx", -1 ),
		Array.ConvertAll( x.Tables( "m_transitionDefinition" ), y => new Way( y.Int( "m_targetStateIdx", -1 ), y.Int( "m_transitionNodeIdx", -1 ), y.Int( "m_conditionNodeIdx", -1 ), y.Bool( "m_canBeForced" ) ) ) ) );

	StateNode[] states;
	ValueNode<bool>[] entries;
	(TransitionNode Transition, ValueNode<bool> Condition)[][] ways;
	int current;
	TransitionNode transition;

	public override SyncTrack Sync => transition?.Sync ?? states[current].Sync;
	public int Current => current;

	public override void Bind( GraphInstance graph )
	{
		states = Array.ConvertAll( definitions, x => graph.Find<StateNode>( x.State ) );
		entries = Array.ConvertAll( definitions, x => graph.Find<ValueNode<bool>>( x.Entry ) );
		ways = Array.ConvertAll( definitions, x => Array.ConvertAll( x.Ways, y => (graph.Find<TransitionNode>( y.Transition ), graph.Find<ValueNode<bool>>( y.Condition )) ) );
	}

	void UseConditions( GraphInstance graph, bool use )
	{
		foreach ( var way in ways[current] )
		{
			if ( use ) way.Condition?.Initialize( graph );
			else way.Condition?.Shutdown( graph );
		}
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		current = start;
		foreach ( var entry in entries ) entry?.Initialize( graph );
		for ( var i = 0; i < entries.Length; i++ )
		{
			if ( entries[i]?.Get( graph ) != true ) continue;
			current = i;
			break;
		}

		foreach ( var entry in entries ) entry?.Shutdown( graph );
		transition = null;
		states[current].Initialize( graph, at );
		UseConditions( graph, true );
		CopyTime( states[current] );
	}

	protected override void End( GraphInstance graph )
	{
		UseConditions( graph, false );
		transition?.Shutdown( graph );
		transition = null;
		states[current].Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		if ( transition is { IsDone: true } )
		{
			transition.Leave( graph );
			transition = null;
			states[current].Phase = StatePhase.Fully;
		}

		PoseNode playing = transition is null ? states[current] : transition;
		var played = playing.Update( graph, range );
		if ( graph.IsActive ) played = Change( graph, playing, played );
		CopyTime( transition is null ? states[current] : transition );
		return played;
	}

	Played Change( GraphInstance graph, PoseNode playing, Played played )
	{
		for ( var i = 0; i < ways[current].Length; i++ )
		{
			var (next, condition) = ways[current][i];
			var to = definitions[current].Ways[i].To;

			// A state that's still being left can't be gone back to until it's over
			if ( condition is null || !condition.Get( graph ) || IsPlaying( playing, states[to] ) || IsPlaying( playing, next ) ) continue;

			UseConditions( graph, false );
			next.Initialize( graph );
			played = next.Start( graph, playing, played );
			(transition, current) = (next, to);
			UseConditions( graph, true );
			break;
		}

		return played;
	}

	static bool IsPlaying( PoseNode playing, PoseNode node )
	{
		for ( ; playing is TransitionNode x; playing = x.Source )
			if ( x == node || x.Target == node ) return true;
		return playing == node;
	}
}

/// <summary>
/// Poses over a pose.
/// </summary>
internal sealed class LayersNode( Data data ) : PoseNode
{
	readonly record struct Definition( int Input, int Weight, int Mask, int Motion, int Mode, bool InStep, bool Quiet, bool IsMachine );

	readonly int baseNode = data.Int( "m_baseNodeIdx", -1 );
	readonly bool baseMotion = data.Bool( "m_onlySampleBaseRootMotion", true );
	readonly Definition[] definitions = Array.ConvertAll( data.Tables( "m_layerDefinitions" ), x => new Definition( x.Int( "m_inputNodeIdx", -1 ), x.Int( "m_weightValueNodeIdx", -1 ), x.Int( "m_boneMaskValueNodeIdx", -1 ),
		x.Int( "m_rootMotionWeightValueNodeIdx", -1 ), x.Int( "m_blendMode" ), x.Bool( "m_isSynchronized" ), x.Bool( "m_ignoreEvents" ), x.Bool( "m_isStateMachineLayer" ) ) );

	LayerShow show;
	PoseNode under;
	(PoseNode Input, ValueNode<float> Weight, ValueNode<float[]> Mask, ValueNode<float> Motion)[] layers;

	public override SyncTrack Sync => under.Sync;

	public override void Bind( GraphInstance graph )
	{
		show = new();
		under = graph.Find<PoseNode>( baseNode );
		layers = Array.ConvertAll( definitions, x => (graph.Find<PoseNode>( x.Input ), graph.Find<ValueNode<float>>( x.Weight ), graph.Find<ValueNode<float[]>>( x.Mask ), graph.Find<ValueNode<float>>( x.Motion )) );
	}

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		under.Initialize( graph, at );
		CopyTime( under );
		for ( var i = 0; i < layers.Length; i++ )
		{
			var layer = layers[i];
			layer.Input.Initialize( graph, definitions[i].InStep ? at : default );
			layer.Weight?.Initialize( graph );
			layer.Mask?.Initialize( graph );
			layer.Motion?.Initialize( graph );
		}
	}

	protected override void End( GraphInstance graph )
	{
		foreach ( var layer in layers )
		{
			layer.Input.Shutdown( graph );
			layer.Weight?.Shutdown( graph );
			layer.Mask?.Shutdown( graph );
			layer.Motion?.Shutdown( graph );
		}

		under.Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		// What this is itself a layer of has nothing to do with its own layers
		var outer = graph.Layer;
		var result = under.Update( graph, range );
		CopyTime( under );
		var step = range ?? new SyncRange( under.Sync.TimeAt( Before ), under.Sync.TimeAt( Time ) );

		for ( var i = 0; i < layers.Length; i++ )
		{
			var definition = definitions[i];
			var layer = layers[i];
			show.Reset( graph );
			graph.Layer = null;
			if ( definition.IsMachine ) graph.Layer = show;
			else
			{
				show.Weight = Math.Clamp( layer.Weight?.Get( graph ) ?? 1, 0, 1 );
				if ( show.Weight <= 0 ) continue;
			}

			var quiet = graph.IsQuiet;
			graph.IsQuiet |= definition.Quiet;
			var played = layer.Input.Update( graph, definition.InStep ? step : null );
			graph.IsQuiet = quiet;
			if ( !definition.IsMachine && layer.Mask is not null ) show.Limit( graph, layer.Mask.Get( graph ) );
			if ( layer.Motion is not null ) show.MotionWeight = Math.Clamp( layer.Motion.Get( graph ), 0, 1 );

			if ( !baseMotion )
			{
				var weight = show.Weight * show.MotionWeight;
				result.Motion = definition.Mode is 1 or 4 ? result.Motion.ToWorld( Pose.Mix( Transform.Zero, played.Motion, weight ) ) : Pose.Mix( result.Motion, played.Motion, weight );
			}

			if ( played.Pose is null ) continue;
			if ( result.Pose is null ) (result.Pose, played.Pose) = (played.Pose, null);
			else if ( show.Weight > 0 ) graph.Lay( result.Pose, played.Pose, definition.Mode, show.Weight, show.Mask );
			graph.Give( ref played.Pose );
		}

		show.Reset( graph );
		graph.Layer = outer;
		return result;
	}
}
