/// <summary>
/// Turns its object, which hums if it's to.
/// </summary>
public sealed class Spinner : Component
{
	[Property] public float Speed { get; set; } = 90;
	[Property] public string Hum { get; set; } = "sounds/ambience/electric-buzz-loop.vsnd";

	SoundHandle sound;

	protected override void OnEnabled()
	{
		if ( string.IsNullOrEmpty( Hum ) || Sound.PlayFile( SoundFile.Load( Hum ) ) is not { } hum ) return;
		sound = hum;
		(sound.Distance, sound.Volume) = (900, 1);
	}

	protected override void OnDisabled() => sound?.Stop();

	protected override void OnUpdate()
	{
		LocalRotation *= Rotation.FromYaw( Speed * Time.Delta );
		if ( sound.IsValid() ) sound.Position = WorldPosition;
	}
}
