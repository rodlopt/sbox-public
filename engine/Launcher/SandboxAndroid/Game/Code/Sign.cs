/// <summary>
/// Writes how the game runs on a sign.
/// </summary>
public sealed class Sign : Component
{
	[RequireComponent] public TextRenderer Text { get; set; }

	TimeSince written;
	int frames;

	protected override void OnUpdate()
	{
		frames++;
		if ( written < 0.5f ) return;
		Text.Text = $"s&box scene\n{frames / written:0} fps\n{Scene.GetAllComponents<Rigidbody>().Count( x => !x.Sleeping )} bodies awake\n{Scene.GetAllComponents<Dropper>().Sum( x => x.Drops )} drops\n{Multiplayer.Status}";
		(written, frames) = (0, 0);
	}
}
