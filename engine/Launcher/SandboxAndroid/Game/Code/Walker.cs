/// <summary>
/// Walks a person in a circle, whose legs the animation graph moves to go as fast.
/// </summary>
public sealed class Walker : Component
{
	[RequireComponent] public SkinnedModelRenderer Body { get; set; }

	[Property] public float Speed { get; set; } = 80;
	[Property] public float Radius { get; set; } = 120;
	[Property, Range( 0, 1 )] public float Duck { get; set; }

	/// <summary>
	/// Seconds between jumps, zero for none.
	/// </summary>
	[Property] public float JumpEvery { get; set; }

	Vector3 middle;
	float angle, height, rising, untilJump;

	protected override void OnStart()
	{
		middle = WorldPosition;
		angle = WorldRotation.Yaw().DegreeToRadian();
		untilJump = JumpEvery;
		Body.OnFootstepEvent += step => Steps.Play( GameObject, step.Transform.Position, step.FootId == 0, step.Volume );
	}

	protected override void OnUpdate()
	{
		if ( Radius > 0 )
		{
			angle += Speed / Radius * Time.Delta;
			WorldRotation = Rotation.FromYaw( angle.RadianToDegree() + 90 );
		}

		if ( JumpEvery > 0 && height <= 0 && (untilJump -= Time.Delta) <= 0 )
		{
			(rising, untilJump) = (260, JumpEvery);
			Body.Animation.Parameters.Trigger( "b_jump" );
		}

		rising -= 800 * Time.Delta;
		height += rising * Time.Delta;
		if ( height <= 0 ) (height, rising) = (0, 0);
		WorldPosition = middle + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * Radius + Vector3.Up * height;

		var parameters = Body.Animation.Parameters;
		parameters.Set( "b_grounded", height <= 0 );
		parameters.Set( "move_x", Speed );
		parameters.Set( "wish_x", Speed );
		parameters.Set( "wish_groundspeed", Speed );
		parameters.Set( "move_z", rising );
		parameters.Set( "duck", Duck );
	}
}
