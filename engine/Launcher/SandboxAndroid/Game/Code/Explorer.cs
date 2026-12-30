/// <summary>
/// Walks the player through a map with the thumbsticks: the left one moves where they look, the right one turns. Before that it
/// shows them each of <see cref="Views"/> for a while, so that a log says how the map runs from all of them.
/// </summary>
public sealed class Explorer : Component
{
	[RequireComponent] public CharacterController Controller { get; set; }

	/// <summary>
	/// Its children are the places to look from first.
	/// </summary>
	[Property] public GameObject Views { get; set; }

	/// <summary>
	/// Where to walk from: players stand around it and see each other. A spawn point of the map if it's not set.
	/// </summary>
	[Property] public GameObject Start { get; set; }
	[Property] public float ViewTime { get; set; } = 6;
	[Property] public float Speed { get; set; } = 160;
	[Property] public float RunSpeed { get; set; } = 320;

	/// <summary>
	/// Whether it still shows the views, which it does once: not again when the scene is another player's.
	/// </summary>
	public bool IsTouring => view > 0;

	static bool toured;
	int view;
	TimeUntil next;
	bool turned;
	Transform spawn;
	SoundHandle wind;
	float walked;
	bool left;

	protected override void OnStart()
	{
		var point = Start.IsValid() ? Start : SpawnPoint.GetAllByPriority( Scene ).OrderBy( x => x.WorldPosition.LengthSquared ).FirstOrDefault()?.GameObject;
		spawn = point is null ? WorldTransform : new Transform( point.WorldPosition + Vector3.Up * 4, Rotation.FromYaw( point.WorldRotation.Yaw() ) );

		if ( Start.IsValid() )
		{
			var turn = Rotation.FromYaw( Game.SteamId.ValueUnsigned % 360 );
			spawn = new Transform( spawn.Position - turn.Forward * 60, turn );
		}

		Look();
	}

	protected override void OnEnabled()
	{
		if ( Sound.PlayFile( SoundFile.Load( "sounds/ambience/plains-wind-loop.vsnd" ), 0.9f ) is not { } sound ) return;
		wind = sound;
		(wind.SpacialBlend, wind.DistanceAttenuation, wind.OcclusionEnabled) = (0, false, false);
	}

	protected override void OnDisabled() => wind?.Stop();

	protected override void OnUpdate()
	{
		if ( view > 0 )
		{
			if ( next || Input.VR is { } vr && (vr.LeftHand.ButtonA.IsPressed && !vr.LeftHand.ButtonA.WasPressed || vr.RightHand.ButtonA.IsPressed && !vr.RightHand.ButtonA.WasPressed) ) Look();
			return;
		}

		if ( Input.VR is not { } input ) return;

		// Only in steps, as a view that turns by itself makes people ill
		var turn = input.RightHand.Joystick.Value.x;
		if ( MathF.Abs( turn ) < 0.3f ) turned = false;
		else if ( !turned && MathF.Abs( turn ) > 0.7f ) (WorldRotation, turned) = (WorldRotation * Rotation.FromYaw( -45 * MathF.Sign( turn ) ), true);

		var stick = input.LeftHand.Joystick.Value;
		var wish = Rotation.FromYaw( input.Head.Rotation.Yaw() ) * new Vector3( stick.y, -stick.x, 0 ) * (input.LeftHand.JoystickPress.IsPressed ? RunSpeed : Speed);
		if ( Controller.IsOnGround )
		{
			Controller.Velocity = wish;
			if ( input.RightHand.ButtonA.IsPressed ) Controller.Punch( Vector3.Up * 300 );
		}
		else
		{
			Controller.Velocity = wish.WithZ( Controller.Velocity.z - 800 * Time.Delta );
		}

		Controller.Move();
		if ( Controller.IsOnGround && (walked += Controller.Velocity.WithZ( 0 ).Length * Time.Delta) > 60 )
		{
			(walked, left) = (0, !left);
			Steps.Play( GameObject, WorldPosition, left, 0.5f, own: true );
		}

		if ( WorldPosition.z < -5000 ) WorldTransform = spawn;
	}

	void Look()
	{
		var places = Views.IsValid() ? Views.Children : [];
		if ( !toured && view < places.Count )
		{
			var place = places[view++];
			WorldTransform = place.WorldTransform.WithScale( 1 );
			next = ViewTime;
			Log.Info( $"View {view} of {places.Count}: {place.Name}" );
			return;
		}

		(view, toured) = (0, true);
		WorldTransform = spawn;
		Controller.Velocity = 0;
		Log.Info( "The player can walk now" );
	}
}
