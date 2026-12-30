using NativeEngine;
using Sandbox.Engine;
using Sandbox.VR;

namespace Sandbox.Portable;

/// <summary>
/// The interface of a game that wasn't made for VR, which it draws on the screen: here on one that floats in front of the player.
/// When something on it wants the mouse, that's where the right controller points, and its trigger is the left button.
/// </summary>
internal sealed class HeadsetScreen
{
	static readonly Vector2 pixels = new( 1920, 1080 );

	/// <summary>
	/// How far away it is, and how much of the view it takes, in degrees. Eyes don't rest well on much closer things.
	/// </summary>
	const float Distance = 80, Width = 62;

	// It stays where it is until the head has turned this far, then comes along until it's nearly in the middle
	const float Loose = 18, Settled = 2;

	Angles? facing;
	bool comes, pressed;
	SceneObject dot;

	/// <summary>
	/// Put the screens of <paramref name="scene"/> in front of <paramref name="head"/>, or back on the real one without it. Returns
	/// whether the player points at something on them.
	/// </summary>
	public bool Update( Scene scene, CameraComponent camera, Transform? head )
	{
		if ( head is not { } eyes )
		{
			foreach ( var panel in scene.GetAllComponents<ScreenPanel>() ) panel.DrawInWorld( null );
			Point( scene, null, default );
			facing = null;
			return false;
		}

		Screen.Size = pixels;

		var scale = 2 * Distance * MathF.Tan( (Width / 2).DegreeToRadian() ) / (pixels.x * Sandbox.UI.WorldPanel.ScreenToWorldScale);
		var rotation = Follow( eyes.Rotation );
		var middle = eyes.Position + rotation.Forward * Distance;

		// Its left is on the player's right, as it faces them, and it's drawn from its top left corner
		var facingPlayer = Rotation.LookAt( -rotation.Forward, rotation.Up );
		var half = pixels * Sandbox.UI.WorldPanel.ScreenToWorldScale * scale / 2;
		var corner = new Transform( middle - facingPlayer.Left * half.x + facingPlayer.Up * half.y, facingPlayer, scale );

		var any = false;
		foreach ( var panel in scene.GetAllComponents<ScreenPanel>() )
		{
			var shown = panel.TargetCamera is null || panel.TargetCamera == camera;
			panel.DrawInWorld( shown ? corner : null );
			any |= shown;
		}

		var ui = GlobalContext.Current.UISystem;
		var points = any && ui.DoAnyPanelsWantMouseVisible();
		Point( scene, points ? VRInput.Current?.RightHand : null, corner );
		return points;
	}

	/// <summary>
	/// Where something in front of a head that turns like this is by now.
	/// </summary>
	public Rotation Follow( Rotation head )
	{
		// Never tilted
		var wanted = new Angles( head.Pitch().Clamp( -50, 50 ), head.Yaw(), 0 );
		var from = facing ?? wanted;
		var off = wanted.ToRotation().Distance( from.ToRotation() );
		if ( off > Loose ) comes = true;
		if ( off < Settled ) comes = false;
		if ( comes ) from = Rotation.Slerp( from.ToRotation(), wanted.ToRotation(), 1 - MathF.Exp( -RealTime.Delta * 5 ) ).Angles().WithRoll( 0 );
		facing = from;
		return from.ToRotation();
	}

	void Point( Scene scene, VRController hand, Transform corner )
	{
		var context = GlobalContext.Current.InputContext;
		var hit = hand is null ? null : new Plane( corner.Position, corner.Rotation.Forward ).Trace( new Ray( hand.AimTransform.Position, hand.AimTransform.Forward ), true );
		if ( hit is { } at )
		{
			var local = corner.PointToLocal( at ) / Sandbox.UI.WorldPanel.ScreenToWorldScale;
			InputRouter.OnPointer( context, new Vector2( local.y, -local.z ) );
			if ( !dot.IsValid() || dot.World != scene.SceneWorld ) dot = new SceneObject( scene.SceneWorld, Model.Load( "models/dev/sphere.vmdl" ), new Transform( at ) ) { RenderLayer = SceneRenderLayer.OverlayWithoutDepth };
			dot.Transform = new Transform( at, Rotation.Identity, 0.012f );
			var scroll = hand.Joystick.Value.y;
			if ( MathF.Abs( scroll ) > 0.3f ) context.IN_MouseWheel( new Vector2( 0, scroll * RealTime.Delta * 12 ), default );
		}
		else
		{
			dot?.Delete();
			dot = null;
		}

		var down = hit is not null && hand.Trigger.Value > (pressed ? 0.4f : 0.6f);
		if ( down == pressed ) return;
		pressed = down;
		context.IN_Button( down, ButtonCode.MouseLeft, ButtonCode.MouseLeft, false, default );
	}
}
