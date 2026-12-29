/// <summary>
/// Turns its object.
/// </summary>
public sealed class Spinner : Component
{
	[Property] public float Speed { get; set; } = 90;

	protected override void OnUpdate() => LocalRotation *= Rotation.FromYaw( Speed * Time.Delta );
}
