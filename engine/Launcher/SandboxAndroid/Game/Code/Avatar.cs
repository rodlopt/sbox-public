/// <summary>
/// A player as the others see them.
/// </summary>
public sealed class Avatar : Component
{
	[Property] public SkinnedModelRenderer Body { get; set; }
	[Property] public TextRenderer Name { get; set; }
	[Property] public Voice Voice { get; set; }

	// From where the player stands
	[Sync( SyncFlags.Interpolate )] public Vector3 HeadAt { get; set; } = Vector3.Up * 64;
	[Sync( SyncFlags.Interpolate )] public Rotation HeadTurn { get; set; } = Rotation.Identity;
	[Sync( SyncFlags.Interpolate )] public Vector3 LeftAt { get; set; }
	[Sync( SyncFlags.Interpolate )] public Rotation LeftTurn { get; set; } = Rotation.Identity;
	[Sync( SyncFlags.Interpolate )] public Vector3 RightAt { get; set; }
	[Sync( SyncFlags.Interpolate )] public Rotation RightTurn { get; set; } = Rotation.Identity;
	[Sync] public bool HasHands { get; set; }
	[Sync] public Vector3 Velocity { get; set; }
	[Sync] public bool OnGround { get; set; } = true;

	Explorer player;
	TimeSince? following;

	public static Avatar Spawn( GameObject look, Explorer player )
	{
		var body = look.Clone( new Transform( player.WorldPosition, Rotation.FromYaw( player.WorldRotation.Yaw() ) ), name: $"Player {Connection.Local.DisplayName}" );
		body.GetComponent<Walker>()?.Destroy();

		var avatar = body.AddComponent<Avatar>();
		avatar.player = player;
		avatar.Body = body.GetComponent<SkinnedModelRenderer>();

		// Each player's clothes have their own color, which goes by who they are
		var clothes = body.Children.Select( x => x.GetComponent<SkinnedModelRenderer>() ).FirstOrDefault( x => x.IsValid() );
		if ( clothes.IsValid() ) clothes.Tint = new ColorHsv( Connection.Local.SteamId.ValueUnsigned % 360, 0.6f, 1 ).ToColor();

		avatar.Name = new GameObject( body, true, "Name" ).AddComponent<TextRenderer>();
		avatar.Name.TextScope = new TextRendering.Scope( Connection.Local.DisplayName, Color.White, 48 );
		avatar.Name.Scale = 0.12f;

		// Heard from where the head is
		avatar.Voice = new GameObject( body, true, "Voice" ).AddComponent<Voice>();

		body.NetworkSpawn();
		return avatar;
	}

	protected override void OnUpdate()
	{
		if ( IsProxy ) Follow();
		else Lead();
	}

	/// <summary>
	/// This player's own, which only tells the others.
	/// </summary>
	void Lead()
	{
		if ( !player.IsValid() )
		{
			// The scene was loaded again
			GameObject.Destroy();
			return;
		}

		foreach ( var part in GetComponentsInChildren<Renderer>() ) part.Enabled = false;

		var head = Input.VR is { } vr ? vr.Head : Scene.Camera.WorldTransform;
		var stand = new Transform( head.Position.WithZ( player.WorldPosition.z ), Rotation.FromYaw( head.Rotation.Yaw() ) );
		WorldTransform = stand;
		(HeadAt, HeadTurn) = (stand.PointToLocal( head.Position ), stand.RotationToLocal( head.Rotation ));
		(Velocity, OnGround) = (player.Controller.Velocity, player.Controller.IsOnGround);

		if ( Voice.IsValid() ) Voice.LocalPosition = HeadAt;

		HasHands = Input.VR is not null;
		if ( Input.VR is not { } hands ) return;
		(LeftAt, LeftTurn) = (stand.PointToLocal( hands.LeftHand.Transform.Position ), stand.RotationToLocal( hands.LeftHand.Transform.Rotation ));
		(RightAt, RightTurn) = (stand.PointToLocal( hands.RightHand.Transform.Position ), stand.RotationToLocal( hands.RightHand.Transform.Rotation ));
	}

	void Follow()
	{
		// There's no graph yet in the first frame
		if ( !Body.IsValid() || !Body.SceneModel.IsValid() || (following ??= 0) < 0.1f ) return;
		var parameters = Body.Animation.Parameters;
		var velocity = WorldRotation.Inverse * Velocity;
		foreach ( var name in new[] { "move", "wish" } )
		{
			parameters.Set( $"{name}_x", velocity.x );
			parameters.Set( $"{name}_y", velocity.y );
		}

		parameters.Set( "wish_groundspeed", velocity.WithZ( 0 ).Length );
		parameters.Set( "move_z", velocity.z );
		parameters.Set( "b_grounded", OnGround );
		parameters.Set( "duck", HeadAt.z.Remap( 60, 32, 0, 1 ) );
		parameters.Set( "aim_head_pitch", HeadTurn.Pitch().Clamp( -80, 80 ) );
		SetHand( "left", "L", LeftAt, LeftTurn );
		SetHand( "right", "R", RightAt, RightTurn );

		if ( Voice.IsValid() ) Voice.LocalPosition = HeadAt;

		if ( !Name.IsValid() ) return;
		var color = Voice.IsValid() && Voice.Amplitude > 0.01f ? Color.Yellow : Color.White;
		if ( Name.Color != color ) Name.Color = color;
		Name.WorldPosition = WorldPosition + Vector3.Up * (HeadAt.z + 16);
		if ( Scene.Camera is { } camera ) Name.WorldRotation = Rotation.LookAt( (Name.WorldPosition - camera.WorldPosition).WithZ( 0 ) );
	}

	/// <summary>
	/// Reach where a controller is. It's held with the thumb up, and in the palm rather than at the wrist.
	/// </summary>
	void SetHand( string name, string side, Vector3 at, Rotation turn )
	{
		// One far from the head is one the headset doesn't see
		var reaches = HasHands && at.Distance( HeadAt ) < 50;
		var parameters = Body.Animation.Parameters;
		parameters.Set( $"ik.hand_{name}.enabled", reaches );
		if ( !reaches ) return;

		var bones = Body.Model.Bones;
		if ( bones.GetBone( $"finger_middle_0_{side}" ) is not { } finger || bones.GetBone( $"finger_thumb_0_{side}" ) is not { } thumb || bones.GetBone( $"hand_{side}" ) is not { } hand ) return;

		// Where they are in the model
		var wrist = hand.LocalTransform;
		var held = Rotation.LookAt( wrist.PointToLocal( finger.LocalTransform.Position ), wrist.PointToLocal( thumb.LocalTransform.Position ) );
		parameters.Set( $"ik.hand_{name}", new Transform( at - turn.Forward * 3, turn * held.Inverse ) );
	}
}
