namespace Sandbox.Portable.Animation;

/// <summary>
/// An animation graph as one character plays it.
/// </summary>
internal sealed class GraphInstance
{
	readonly GraphNode[] nodes;
	readonly ClipFile[] clips;
	readonly Stack<Pose> poses = [];
	readonly Stack<float[]> masks = [];
	readonly List<ParameterNode<bool>> triggers = [];
	readonly Rotation[] under, over;
	Random random = new();
	Transform world = Transform.Zero;
	bool started;

	public GraphFile File { get; }
	public SkeletonFile Skeleton { get; }
	public uint Frame { get; private set; } = 1;
	public float Delta { get; set; }

	/// <summary>
	/// How much faster clips play. Everything else goes by the frame's time.
	/// </summary>
	public float Speed { get; set; } = 1;

	/// <summary>
	/// The frame's time while a state that's just been entered is held at its start, for the transitions that start inside it.
	/// </summary>
	public float HeldDelta { get; set; }

	/// <summary>
	/// Whether what's playing now stays, or is on its way out.
	/// </summary>
	public bool IsActive { get; set; } = true;

	/// <summary>
	/// Whether events in clips aren't to be told to the game.
	/// </summary>
	public bool IsQuiet { get; set; }

	/// <summary>
	/// What the state machine being played says of itself as a layer, or null when it isn't one.
	/// </summary>
	public LayerShow Layer { get; set; }

	public List<GraphEvent> Events { get; } = [];
	public List<ClipFile.Event> Happened { get; } = [];
	public Transform Motion { get; private set; } = Transform.Zero;

	/// <param name="clip">Finds a clip by path, null when there's none.</param>
	public GraphInstance( GraphFile file, SkeletonFile skeleton, Func<string, ClipFile> clip )
	{
		(File, Skeleton) = (file, skeleton);
		clips = file.Loaded ??= Array.ConvertAll( file.Clips, x => string.IsNullOrEmpty( x ) ? null : clip( x ) );
		nodes = new GraphNode[file.Nodes.Length];
		(under, over) = (new Rotation[skeleton.Bones.Length], new Rotation[skeleton.Bones.Length]);
	}

	public T Find<T>( int index ) where T : GraphNode => index < 0 ? null : (nodes[index] ??= File.Nodes[index]?.Copy()) as T;
	public GraphNode Node( int index ) => (uint)index < (uint)nodes.Length ? Find<GraphNode>( index ) : null;
	public ClipFile Clip( int slot ) => (uint)slot < (uint)clips.Length ? clips[slot] : null;
	public float Random( float least, float most ) => least + random.NextSingle() * (most - least);
	public void Seed( int seed ) => random = new Random( seed );

	public int Parameter( uint name ) => Array.IndexOf( File.Controls, name );
	public ParameterNode<T> Parameter<T>( uint name ) => Parameter( name ) is var index and >= 0 ? Find<ParameterNode<T>>( index ) : null;

	/// <summary>
	/// Set a parameter for one frame.
	/// </summary>
	public bool Trigger( uint name )
	{
		if ( Parameter<bool>( name ) is not { } parameter ) return false;
		parameter.Value = true;
		if ( !triggers.Contains( parameter ) ) triggers.Add( parameter );
		return true;
	}

	public bool IsTriggered( uint name ) => Parameter<bool>( name ) is { } parameter && triggers.Contains( parameter );

	public void ResetParameters()
	{
		for ( var i = 0; i < File.Controls.Length; i++ ) (Find<GraphNode>( i ) as IParameter)?.Reset();
		triggers.Clear();
	}

	/// <summary>
	/// Go on by some seconds, and give the pose it's then in.
	/// </summary>
	public void Update( float delta, Transform place, Span<Transform> bones )
	{
		(Delta, world, IsActive, IsQuiet, Layer) = (delta, place, true, false, null);
		if ( ++Frame == 0 ) Frame = 1;
		Events.Clear();

		var root = Find<PoseNode>( File.Root );
		if ( !started )
		{
			started = true;
			foreach ( var index in File.Kept )
			{
				if ( Find<GraphNode>( index ) is ValueNode value ) value.Initialize( this );
				else Find<PoseNode>( index )?.Initialize( this );
			}

			root?.Initialize( this );
		}

		var played = root?.Update( this ) ?? Played.Nothing;
		Motion = played.Motion;
		(played.Pose?.Bones ?? Skeleton.Reference).CopyTo( bones );
		Give( ref played.Pose );

		foreach ( var trigger in triggers ) trigger.Value = false;
		triggers.Clear();
	}

	/// <summary>
	/// Note the events of a clip between two times.
	/// </summary>
	public void Happens( ClipFile clip, float from, float to )
	{
		if ( IsQuiet || !IsActive || from == to || Happened.Count > 64 ) return;
		foreach ( var happens in clip.Events )
			if ( !happens.IsFoot && (to >= from ? happens.Start > from && happens.Start <= to : happens.Start > from || happens.Start <= to) ) Happened.Add( happens );
	}

	public Pose Take() => poses.TryPop( out var pose ) ? pose : new Pose( Skeleton.Bones.Length );

	public void Give( ref Pose pose )
	{
		if ( pose is not null ) poses.Push( pose );
		pose = null;
	}

	public float[] TakeMask() => masks.TryPop( out var mask ) ? mask : new float[Skeleton.Bones.Length];

	public void Give( ref float[] mask )
	{
		if ( mask is not null ) masks.Push( mask );
		mask = null;
	}

	public Played Mix( Played from, Played to, float amount )
	{
		from.Motion = Pose.Mix( from.Motion, to.Motion, amount );
		if ( from.Pose is null ) (from.Pose, to.Pose) = (to.Pose, null);
		else if ( to.Pose is not null ) from.Pose.Mix( to.Pose, amount );
		Give( ref to.Pose );
		return from;
	}

	public Transform Place( Transform inWorld ) => world.ToLocal( inWorld );

	/// <summary>
	/// Where a target is, relative to the character. False when it isn't anywhere.
	/// </summary>
	public bool Place( ValueNode<Target> node, Pose pose, bool inWorld, out Transform place )
	{
		var target = node.Get( this );
		place = target.Place;
		if ( !target.IsSet ) return false;
		if ( !target.IsBone )
		{
			if ( inWorld ) place = Place( place );
			return true;
		}

		var bone = Skeleton.Find( target.Bone );
		if ( bone < 0 ) return false;
		place = pose.Place( Skeleton, bone );
		if ( node is TargetOffsetNode offset ) place = offset.Apply( place );
		return true;
	}

	/// <summary>
	/// Put a layer's pose over another.
	/// </summary>
	public void Lay( Pose onto, Pose layer, int mode, float amount, float[] mask )
	{
		if ( mode == 0 ) onto.Mix( layer, amount, mask );
		else if ( mode == 1 ) onto.Add( layer, amount, mask );
		else if ( mode == 4 ) LayTurns( onto, layer, amount, mask, adds: true );
		else LayTurns( onto, layer, amount, mask, adds: false, turnsOnly: mode == 3, fromRoot: mode is 3 or 5 );
	}

	// The rotations relative to the character are what's mixed, so a layer's bones face where they do in it whatever is under them
	// From the root, a bone is mixed from where its parent has been turned to, not from where it was.
	void LayTurns( Pose onto, Pose layer, float amount, float[] mask, bool adds, bool turnsOnly = false, bool fromRoot = false )
	{
		var parents = Skeleton.Parents;
		for ( var i = 0; i < parents.Length; i++ )
		{
			var parent = parents[i];
			under[i] = parent < 0 ? onto.Bones[i].Rotation : under[parent] * onto.Bones[i].Rotation;
			over[i] = parent < 0 || adds ? layer.Bones[i].Rotation : over[parent] * layer.Bones[i].Rotation;
		}

		for ( var i = 0; i < parents.Length; i++ )
		{
			var parent = parents[i];
			var weight = mask is null ? amount : amount * mask[i];
			var bone = onto.Bones[i];
			var goal = adds ? layer.Bones[i].Rotation * under[i] : over[i];
			var from = fromRoot && parent >= 0 ? over[parent] * bone.Rotation : under[i];
			var turned = weight > 0 ? Pose.Turn( from, goal, weight ) : from;
			over[i] = turned;
			bone.Rotation = parent < 0 ? turned : over[parent].Inverse * turned;
			if ( weight > 0 && adds )
			{
				bone.Position += layer.Bones[i].Position * weight;
				bone.Scale += layer.Bones[i].Scale * weight;
			}
			else if ( weight > 0 && !turnsOnly )
			{
				bone.Position = Vector3.Lerp( bone.Position, layer.Bones[i].Position, weight );
				bone.Scale = Vector3.Lerp( bone.Scale, layer.Bones[i].Scale, weight );
			}

			onto.Bones[i] = bone;
		}
	}

}
