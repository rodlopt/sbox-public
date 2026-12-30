/// <summary>
/// Lifts its children now and then and lets them fall, and counts what they hit.
/// </summary>
public sealed class Dropper : Component
{
	[Property] public float Every { get; set; } = 8;
	[Property] public float Height { get; set; } = 90;

	public int Drops { get; private set; }

	TimeUntil next;

	protected override void OnStart() => next = Every;

	protected override void OnUpdate()
	{
		// The host's fall, and the others see where they are
		if ( !Networking.IsHost || !next ) return;
		next = Every;
		Drops++;

		var bodies = GetComponentsInChildren<Rigidbody>().ToArray();
		for ( var i = 0; i < bodies.Length; i++ )
		{
			bodies[i].WorldPosition = WorldPosition + new Vector3( Random.Shared.Float( -20, 20 ), Random.Shared.Float( -20, 20 ), Height + i * 34 );
			bodies[i].WorldRotation = Rotation.Random;
			(bodies[i].Velocity, bodies[i].AngularVelocity, bodies[i].Sleeping) = (0, 0, false);
		}
	}
}
