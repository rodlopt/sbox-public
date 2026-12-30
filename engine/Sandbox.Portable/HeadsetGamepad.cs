using Sandbox.Engine;
using Sandbox.VR;

namespace Sandbox.Portable;

/// <summary>
/// Hands a headset's controllers to a game that wasn't made for VR as a gamepad: the sticks, triggers and buttons are where they'd
/// be on one, with the grips for its shoulder buttons.
/// </summary>
internal static class HeadsetGamepad
{
	static Controller gamepad;
	static readonly HashSet<GameControllerCode> down = new();

	/// <summary>
	/// Read the controllers, before the frame's input is worked out. Lets go of everything when <paramref name="wanted"/> is false,
	/// and of what <see cref="HeadsetScreen"/> uses while it <paramref name="points"/>.
	/// </summary>
	public static void Update( bool wanted, bool points )
	{
		if ( gamepad is null )
		{
			if ( !wanted ) return;
			gamepad = new Controller( Controller.Headset );
			Controller.All.Add( gamepad );
		}

		var input = wanted ? VRInput.Current : null;
		var (left, right) = (input?.LeftHand, input?.RightHand);

		// A gamepad's sticks go down as they grow
		Axis( GameControllerAxis.LeftX, left?.Joystick.Value.x ?? 0 );
		Axis( GameControllerAxis.LeftY, -left?.Joystick.Value.y ?? 0 );
		Axis( GameControllerAxis.RightX, points ? 0 : right?.Joystick.Value.x ?? 0 );
		Axis( GameControllerAxis.RightY, points ? 0 : -right?.Joystick.Value.y ?? 0 );
		Axis( GameControllerAxis.TriggerLeft, left?.Trigger.Value ?? 0 );
		Axis( GameControllerAxis.TriggerRight, points ? 0 : right?.Trigger.Value ?? 0 );

		Button( GameControllerCode.A, right?.ButtonA.IsPressed ?? false );
		Button( GameControllerCode.B, right?.ButtonB.IsPressed ?? false );
		Button( GameControllerCode.X, left?.ButtonA.IsPressed ?? false );
		Button( GameControllerCode.Y, left?.ButtonB.IsPressed ?? false );
		Button( GameControllerCode.LeftAnalogStick, left?.JoystickPress.IsPressed ?? false );
		Button( GameControllerCode.RightAnalogStick, right?.JoystickPress.IsPressed ?? false );
		Button( GameControllerCode.LeftShoulder, left?.Grip.Value > 0.6f );
		Button( GameControllerCode.RightShoulder, right?.Grip.Value > 0.6f );
	}

	// Only what changed: a button's press counts each time it's told of
	static readonly int[] axes = new int[(int)GameControllerAxis.MAX];

	static void Axis( GameControllerAxis axis, float value )
	{
		var raw = (int)(value.Clamp( -1, 1 ) * Controller.AXIS_RANGE.y);
		if ( axes[(int)axis] == raw ) return;
		axes[(int)axis] = raw;
		InputRouter.OnGameControllerAxis( Controller.Headset, axis, raw );
	}

	static void Button( GameControllerCode button, bool pressed )
	{
		if ( pressed ? down.Add( button ) : down.Remove( button ) ) InputRouter.OnGameControllerButton( Controller.Headset, button, pressed );
	}
}
