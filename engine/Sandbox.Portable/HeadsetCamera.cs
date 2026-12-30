using Sandbox.VR;

namespace Sandbox.Portable;

/// <summary>
/// The camera of a scene that wasn't made for VR, which the head moves and turns. The scene doesn't notice: before its next frame
/// the camera is where it left it (<see cref="PutBack"/>).
/// </summary>
internal sealed class HeadsetCamera
{
	// Where the scene last put the camera, and where the head was when it was first seen from
	Transform? left, origin;

	/// <summary>
	/// The camera, or null for a scene with one of its own for VR.
	/// </summary>
	public CameraComponent Follows { get; private set; }

	public void Forget() => (Follows, left, origin) = (null, null, null);

	public void PutBack()
	{
		if ( Follows is { IsValid: true } ) Follows.LocalTransform = left.Value;
	}

	public void Place( Scene scene )
	{
		if ( scene.Camera is not { } camera ) return;
		if ( camera != Follows )
		{
			Follows = null;
			if ( scene.GetAllComponents<CameraComponent>().Any( x => x.TargetEye != StereoTargetEye.None ) ) return;
			Follows = camera;
			Follows.TargetEye = StereoTargetEye.Both;
		}

		left = camera.LocalTransform;
		if ( VRInput.Current is not { } input || !VRSystem.EyesTracked ) return;

		var head = VRSystem.GetHeadTransform();
		origin ??= new Transform( head.Position, Rotation.FromYaw( head.Rotation.Yaw() ) );

		// Only turned around the vertical, as a tilted world makes people ill
		var place = camera.WorldTransform;
		var turn = Rotation.FromYaw( place.Rotation.Yaw() ) * origin.Value.Rotation.Inverse;
		input.Anchor = new Transform( place.Position - turn * origin.Value.Position, turn );
		camera.WorldTransform = input.Head.WithScale( place.Scale );
	}
}
