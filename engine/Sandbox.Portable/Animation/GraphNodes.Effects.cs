namespace Sandbox.Portable.Animation;

/// <summary>
/// Changes a pose after it's played.
/// </summary>
internal abstract class EffectNode( Data data ) : PoseNode
{
	readonly int childNode = data.Int( "m_childNodeIdx", -1 );
	protected PoseNode child;

	public override SyncTrack Sync => child.Sync;
	public override void Bind( GraphInstance graph ) => child = graph.Find<PoseNode>( childNode );
	protected abstract void UseValues( GraphInstance graph, bool use );
	protected abstract void Change( GraphInstance graph, ref Played played );

	protected override void Begin( GraphInstance graph, SyncTime at )
	{
		child.Initialize( graph, at );
		UseValues( graph, true );
		CopyTime( child );
	}

	protected override void End( GraphInstance graph )
	{
		UseValues( graph, false );
		child.Shutdown( graph );
	}

	protected override Played Play( GraphInstance graph, SyncRange? range )
	{
		var played = child.Update( graph, range );
		CopyTime( child );
		Change( graph, ref played );
		return played;
	}

	protected static void Use( GraphInstance graph, bool use, params ReadOnlySpan<ValueNode> values )
	{
		foreach ( var value in values )
		{
			if ( use ) value?.Initialize( graph );
			else value?.Shutdown( graph );
		}
	}
}

/// <summary>
/// Turns a chain of bones so that one of them looks somewhere, the bones further from it less.
/// </summary>
internal sealed class LookNode( Data data ) : EffectNode( data )
{
	readonly int pitchNode = data.Int( "m_pitchNodeIdx", -1 ), yawNode = data.Int( "m_yawNodeIdx", -1 ), weightNode = data.Int( "m_weightNodeIdx", -1 );
	readonly int targetNode = data.Int( "m_targetNodeIdx", -1 ), positionNode = data.Int( "m_positionNodeIdx", -1 );
	readonly uint reference = data.Token( "m_referenceBoneID" );
	readonly uint[] names = data.Tokens( "m_boneIDs" );
	readonly float[] weights = data.Floats( "m_weights" );
	readonly Rotation facing = data.Rotation( "m_referenceRotation" );
	readonly float yawLimit = data.Float( "m_yawLimit" ), pitchLimit = data.Float( "m_pitchLimit" );
	readonly bool inWorld = data.Bool( "m_isWorldSpaceTarget" );
	ValueNode<float> pitch, yaw, weight;
	ValueNode<Target> target;
	ValueNode<Vector3> position;
	int eye;
	int[] bones;
	Transform[] places;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(pitch, yaw, weight) = (graph.Find<ValueNode<float>>( pitchNode ), graph.Find<ValueNode<float>>( yawNode ), graph.Find<ValueNode<float>>( weightNode ));
		(target, position) = (graph.Find<ValueNode<Target>>( targetNode ), graph.Find<ValueNode<Vector3>>( positionNode ));
		eye = graph.Skeleton.Find( reference );
		bones = Array.ConvertAll( names, graph.Skeleton.Find );
		places = new Transform[bones.Length];
	}

	protected override void UseValues( GraphInstance graph, bool use ) => Use( graph, use, pitch, yaw, weight, target, position );

	protected override void Change( GraphInstance graph, ref Played played )
	{
		var amount = Math.Clamp( weight?.Get( graph ) ?? 1, 0, 1 );
		var (up, side) = (pitch?.Get( graph ) ?? 0, yaw?.Get( graph ) ?? 0);
		if ( played.Pose is not { } pose || eye < 0 || amount <= 0 ) return;

		var skeleton = graph.Skeleton;
		if ( target is not null || position is not null )
		{
			Vector3 at;
			if ( target is not null )
			{
				if ( !graph.Place( target, pose, inWorld, out var place ) ) return;
				at = place.Position;
			}
			else at = inWorld ? graph.Place( new Transform( position.Get( graph ) ) ).Position : position.Get( graph );

			var angles = Rotation.LookAt( at - pose.Place( skeleton, eye ).Position ).Angles();
			(up, side) = (angles.pitch, angles.yaw);
		}

		up = Math.Clamp( up, -pitchLimit, pitchLimit );
		side = Math.Clamp( side, -yawLimit, yawLimit );
		var forward = pose.Facing( skeleton, eye ) * facing;

		// The shortest way there, which doesn't level what's tilted
		var turn = Rotation.FromToRotation( forward.Forward, Rotation.From( up, side, 0 ).Forward );

		// From the root out: where each bone's turned to is worked out from the pose as it was
		for ( var i = 0; i < bones.Length; i++ )
			if ( bones[i] >= 0 ) places[i] = pose.Place( skeleton, bones[i] );
		for ( var i = bones.Length - 1; i >= 0; i-- )
		{
			if ( bones[i] < 0 || weights[i] <= 0 ) continue;
			var turned = Pose.Turn( Rotation.Identity, turn, weights[i] * amount ) * places[i].Rotation;
			pose.Bones[bones[i]].Rotation = pose.Facing( skeleton, skeleton.Parents[bones[i]] ).Inverse * turned;
		}
	}
}

/// <summary>
/// Bends a limb so that its end gets somewhere.
/// </summary>
internal sealed class ReachNode( Data data ) : EffectNode( data )
{
	readonly int targetNode = data.Int( "m_effectorTargetNodeIdx", -1 ), enableNode = data.Int( "m_enableNodeIdx", -1 ), weightNode = data.Int( "m_weightNodeIdx", -1 );
	readonly uint name = data.Token( "m_effectorBoneID" );
	readonly float time = data.Float( "m_blendTime" ), turnsChain = data.Float( "m_chainRotationWeight" );
	readonly bool inWorld = data.Bool( "m_isTargetInWorldSpace" ), mixesPoses = data.Int( "m_blendMode" ) == 1;
	ValueNode<Target> target;
	ValueNode<bool> enable;
	ValueNode<float> weight;
	int end;
	float shown;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(target, enable, weight) = (graph.Find<ValueNode<Target>>( targetNode ), graph.Find<ValueNode<bool>>( enableNode ), graph.Find<ValueNode<float>>( weightNode ));
		end = graph.Skeleton.Find( name );
	}

	protected override void UseValues( GraphInstance graph, bool use )
	{
		Use( graph, use, target, enable, weight );
		if ( use ) shown = enable?.Get( graph ) == false ? 0 : 1;
	}

	protected override void Change( GraphInstance graph, ref Played played )
	{
		var goal = enable?.Get( graph ) == false ? 0f : 1f;
		shown = time > 0 ? shown + Math.Clamp( goal - shown, -graph.Delta / time, graph.Delta / time ) : goal;
		var amount = shown * Math.Clamp( weight?.Get( graph ) ?? 1, 0, 1 );
		var skeleton = graph.Skeleton;
		if ( amount <= 0 || end < 0 || played.Pose is not { } pose || !graph.Place( target, pose, inWorld, out var place ) ) return;

		var middle = skeleton.Parents[end];
		var top = middle < 0 ? -1 : skeleton.Parents[middle];
		if ( top < 0 ) return;

		var above = skeleton.Parents[top] < 0 ? Transform.Zero : pose.Place( skeleton, skeleton.Parents[top] );
		var a = above.ToWorld( pose.Bones[top] );
		var b = a.ToWorld( pose.Bones[middle] );
		var c = b.ToWorld( pose.Bones[end] );
		var to = mixesPoses ? place.Position : Vector3.Lerp( c.Position, place.Position, amount );
		var facing = mixesPoses ? place.Rotation : Pose.Turn( c.Rotation, place.Rotation, amount );

		var (upper, lower) = ((b.Position - a.Position).Length, (c.Position - b.Position).Length);
		var reach = to - a.Position;
		var distance = Math.Clamp( reach.Length, MathF.Abs( upper - lower ) + 1e-3f, upper + lower - 1e-3f );
		if ( upper < 1e-4f || lower < 1e-4f || reach.Length < 1e-4f ) return;

		// Bend the middle to the right distance in the plane it's already in, then point the limb at it
		var (ab, cb) = ((a.Position - b.Position).Normal, (c.Position - b.Position).Normal);
		var axis = Vector3.Cross( ab, cb );

		// A straight limb bends about its hinge
		if ( axis.LengthSquared < 1e-8f ) axis = b.Rotation.Up;
		axis = axis.Normal;
		var now = MathF.Acos( Math.Clamp( Vector3.Dot( ab, cb ), -1, 1 ) );
		var wanted = MathF.Acos( Math.Clamp( (upper * upper + lower * lower - distance * distance) / (2 * upper * lower), -1, 1 ) );
		var bend = Rotation.FromAxis( axis, (wanted - now).RadianToDegree() );
		var reached = b.Position + bend * (c.Position - b.Position);
		var point = Between( (reached - a.Position).Normal, reach.Normal );

		var turnedA = point * a.Rotation;
		var turnedB = point * bend * b.Rotation;
		var (bones, was) = (pose.Bones, (pose.Bones[top].Rotation, pose.Bones[middle].Rotation, pose.Bones[end].Rotation));
		bones[top].Rotation = above.Rotation.Inverse * turnedA;
		bones[middle].Rotation = turnedA.Inverse * turnedB;
		bones[end].Rotation = turnedB.Inverse * facing;
		if ( !mixesPoses || amount >= 1 ) return;
		bones[top].Rotation = Pose.Turn( was.Item1, bones[top].Rotation, amount );
		bones[middle].Rotation = Pose.Turn( was.Item2, bones[middle].Rotation, amount );
		bones[end].Rotation = Pose.Turn( was.Item3, bones[end].Rotation, amount );
	}

	/// <summary>
	/// The shortest turn from one direction to another.
	/// </summary>
	static Rotation Between( Vector3 from, Vector3 to )
	{
		var cos = Math.Clamp( Vector3.Dot( from, to ), -1, 1 );
		if ( cos > 0.999999f ) return Rotation.Identity;
		var axis = Vector3.Cross( from, to );
		if ( axis.LengthSquared < 1e-10f ) axis = Vector3.Cross( from, MathF.Abs( from.z ) < 0.9f ? Vector3.Up : Vector3.Forward );
		return Rotation.FromAxis( axis.Normal, MathF.Acos( cos ).RadianToDegree() );
	}
}

/// <summary>
/// Moves the character as told, not as the animation does.
/// </summary>
internal sealed class MotionNode( Data data ) : EffectNode( data )
{
	readonly int moveNode = data.Int( "m_desiredMovingVelocityNodeIdx", -1 ), faceNode = data.Int( "m_desiredFacingDirectionNodeIdx", -1 );
	readonly int moveMostNode = data.Int( "m_linearVelocityLimitNodeIdx", -1 );
	readonly float moveMost = data.Float( "m_maxLinearVelocity", -1 );
	readonly int flags = data.Int( "m_overrideFlags", 7 );
	ValueNode<Vector3> move, face;
	ValueNode<float> most;

	public override void Bind( GraphInstance graph )
	{
		base.Bind( graph );
		(move, face, most) = (graph.Find<ValueNode<Vector3>>( moveNode ), graph.Find<ValueNode<Vector3>>( faceNode ), graph.Find<ValueNode<float>>( moveMostNode ));
	}

	protected override void UseValues( GraphInstance graph, bool use ) => Use( graph, use, move, face, most );

	protected override void Change( GraphInstance graph, ref Played played )
	{
		if ( move is not null )
		{
			var velocity = move.Get( graph );
			var limit = most?.Get( graph ) ?? moveMost;
			if ( limit >= 0 && velocity.Length > limit ) velocity = velocity.Normal * limit;
			var by = velocity * graph.Delta;
			var was = played.Motion.Position;
			played.Motion.Position = new Vector3( (flags & 1) != 0 ? by.x : was.x, (flags & 2) != 0 ? by.y : was.y, (flags & 4) != 0 ? by.z : was.z );
		}

		if ( face?.Get( graph ) is { LengthSquared: > 1e-6f } direction ) played.Motion.Rotation = Rotation.LookAt( direction.WithZ( 0 ) );
	}
}
