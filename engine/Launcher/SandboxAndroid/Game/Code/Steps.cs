/// <summary>
/// What feet sound like on what they're on.
/// </summary>
public static class Steps
{
	public static void Play( GameObject walker, Vector3 at, bool left, float volume, bool own = false )
	{
		var ground = walker.Scene.Trace.Ray( at + Vector3.Up * 16, at + Vector3.Down * 16 ).IgnoreGameObjectHierarchy( walker ).Run();
		if ( !ground.Hit || ground.Surface is null ) return;

		var sounds = ground.Surface.SoundCollection;
		if ( (left ? sounds.FootLeft : sounds.FootRight) is not { } step || Sound.Play( step, at ) is not { } sound ) return;
		sound.Volume *= volume;

		// The player's own aren't to the left or right of them
		if ( own ) sound.SpacialBlend = 0;
	}
}
