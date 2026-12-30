using Facepunch.XR;
using GpuDevice = Borealis.Vulkan.Device;
using GpuFormat = Borealis.Vulkan.Format;
using GpuTexture = Borealis.Vulkan.TextureHandle;

namespace Sandbox.VR;

/// <summary>
/// The headset's frame, which wraps the window's frame:
/// <list type="number">
/// <item><see cref="BeginRenderFrame"/> waits for the headset and finds where the eyes are.</item>
/// <item>A stereo camera renders each eye into a texture, and <see cref="Submit"/> copies them side by side into the swap
/// chain image.</item>
/// <item><see cref="EndRenderFrame"/> shows it, after the window's frame has been submitted.</item>
/// </list>
/// The eyes hold sRGB-encoded bytes, like the window, so they're copied straight into the sRGB swap chain.
/// </summary>
internal static partial class VRSystem
{
	// VkFormat values
	const long FormatRgba8Srgb = 43;
	const long FormatBgra8Srgb = 50;

	internal static XrView LeftEye = XrView.Untracked;
	internal static XrView RightEye = XrView.Untracked;

	/// <summary>
	/// Whether the headset has tracked the eyes this session, so <see cref="LeftEye"/> and <see cref="RightEye"/> are real.
	/// </summary>
	static bool eyesTracked;
	internal static bool EyesTracked => eyesTracked;

	/// <summary>
	/// The head the game placed this frame's cameras from (<see cref="VRInput.Head"/>), sampled at the frame's start from the
	/// last frame's eyes. Null until the eyes are tracked.
	/// </summary>
	static Transform? cameraHead;

	// The eyes as the game sees them, which can be a frame ahead of those that are drawn
	static XrView gameLeftEye = XrView.Untracked, gameRightEye = XrView.Untracked;

	// What the frame that's drawn was handed over with, when the game waits for the headset (WaitForFrame)
	static Transform? drawnHead;
	static Vector2 drawnSize;

	static GpuTexture[] swapchainImages = [];

	/// <summary>
	/// Where the GPU finishes the last headset frame. The next frame waits for it before it locates the eyes: otherwise the
	/// device lets the CPU record a frame while the GPU still draws the last (<see cref="GpuDevice.FramesInFlight"/>), and each
	/// image would reach the headset a frame later than the runtime predicted its eyes for, more noticeably at low frame rates.
	/// </summary>
	static Borealis.Vulkan.SyncPoint lastFrameDrawn;

	static GpuDevice Device => (RenderBackend.Default as BorealisVulkanRenderBackend)?.Device;

	/// <summary>
	/// An eye's view for a camera at the head: where it renders from, and its off-centre frustum.
	/// </summary>
	internal readonly record struct EyeView( Transform Transform, float FieldOfView, Vector4 ClipSpaceBounds );

	/// <summary>
	/// The eyes the headset draws this frame: the size and format to render them in, so they can be copied into the swap
	/// chain, and each eye's view. <paramref name="Both"/> is a view from between them that sees what either does.
	/// </summary>
	internal readonly record struct StereoEyes( Vector2 Size, ImageFormat Format, EyeView Left, EyeView Right, EyeView Both );

	/// <summary>
	/// The eyes to render this frame for a camera at <paramref name="head"/>; false when the headset isn't drawing it.
	/// </summary>
	internal static bool TryGetEyes( Transform head, out StereoEyes eyes )
	{
		eyes = default;

		if ( !ShouldRenderEyes )
			return false;

		var format = session.Format == FormatBgra8Srgb ? ImageFormat.BGRA8888 : ImageFormat.RGBA8888;
		var size = Required ? drawnSize : EyeSize;
		var aspect = size.x / size.y;
		var (left, right, both) = (GetEyeView( head, LeftEye, aspect ), GetEyeView( head, RightEye, aspect ), GetEyeView( head, BothEyes( LeftEye, RightEye ), aspect ));

		// Back until its sides are outside the eyes'
		var narrowest = MathF.Min( MathF.Min( -LeftEye.fov.angleLeft, LeftEye.fov.angleRight ), MathF.Min( -RightEye.fov.angleLeft, RightEye.fov.angleRight ) );
		var back = left.Transform.Position.Distance( right.Transform.Position ) / 2 / MathF.Tan( narrowest.Clamp( 0.3f, 1.2f ) );
		both = both with { Transform = both.Transform.WithPosition( both.Transform.Position + both.Transform.Rotation.Backward * back ) };

		// How far from the middle of its picture an eye looks straight ahead
		static float Center( in XrView eye )
		{
			var (l, r) = (MathF.Tan( -eye.fov.angleLeft ), MathF.Tan( eye.fov.angleRight ));
			return l + r > 0 ? MathF.Abs( l - r ) / (l + r) : 0;
		}

		if ( Device is { DrawsCoarserEdges: true } device )
			device.SetEye( (int)size.x, (int)size.y, MathF.Max( Center( LeftEye ), Center( RightEye ) ).Clamp( 0, 0.5f ) );

		eyes = new StereoEyes( size, format, left, right, both );
		return true;
	}

	/// <summary>
	/// The size to draw each eye at: the one the headset asks for, or what its GPU has time for (<see cref="MobileRendering.EyeScale"/>).
	/// </summary>
	internal static Vector2 EyeSize
	{
		get
		{
			var scale = MobileRendering.Enabled ? MobileRendering.EyeScale.Clamp( 0.25f, session.LargestScale ) : 1;
			return scale == 1 ? new Vector2( session.EyeWidth, session.EyeHeight ) : new Vector2( (int)(session.EyeWidth * scale) & ~7, (int)(session.EyeHeight * scale) & ~7 );
		}
	}

	static XrView BothEyes( in XrView left, in XrView right )
	{
		var both = left;
		both.pose.orientation = right.pose.orientation;
		both.pose.position = new() { x = (left.pose.position.x + right.pose.position.x) / 2, y = (left.pose.position.y + right.pose.position.y) / 2, z = (left.pose.position.z + right.pose.position.z) / 2 };
		both.fov.angleLeft = MathF.Min( left.fov.angleLeft, right.fov.angleLeft );
		both.fov.angleRight = MathF.Max( left.fov.angleRight, right.fov.angleRight );
		both.fov.angleDown = MathF.Min( left.fov.angleDown, right.fov.angleDown );
		both.fov.angleUp = MathF.Max( left.fov.angleUp, right.fov.angleUp );
		return both;
	}

	static bool ShouldRenderEyes => session is { ShouldRender: true };

	/// <summary>
	/// Make the swap chain's images known to the device, so the eyes can be copied into them.
	/// </summary>
	static void RegisterSwapchainImages( GpuDevice device )
	{
		var format = session.Format;

		var info = new Borealis.Vulkan.TextureInfo
		{
			Width = (int)session.ImageWidth * 2,
			Height = (int)session.ImageHeight,
			Depth = 1,
			Layers = 1,
			Mips = 1,
			Samples = 1,
			Dimension = Borealis.Vulkan.TextureDimension.Texture2D,
			Format = format == FormatBgra8Srgb ? GpuFormat.BGRA8Srgb : GpuFormat.RGBA8Srgb,
			Usage = Borealis.Vulkan.TextureUsage.ColorTarget,
			Name = "OpenXR swap chain",
		};

		swapchainImages = session.Images.Select( image => device.AddExternalImage( image, info, (int)format ) ).ToArray();
	}

	static void ForgetSwapchainImages( GpuDevice device )
	{
		foreach ( var image in swapchainImages )
			device.RemoveExternalImage( image );

		swapchainImages = [];
	}

	/// <summary>
	/// On a headset's own chip (<see cref="Required"/>): wait for the headset's turn before the game runs the frame, and say which
	/// thread that is. Its drawing can then be handed over (<see cref="HandOverFrame"/>) and go on while the next one runs.
	/// </summary>
	internal static void WaitForFrame()
	{
		if ( session is null )
			return;

		session.WaitFrame();
		RequestThread( ref gameThread, draws: false );
	}

	static XRSession gameThread, drawThread;

	static void RequestThread( ref XRSession asked, bool draws )
	{
		if ( asked == session ) return;
		asked = session;
		Log.Info( $"The headset: a core for {(draws ? "drawing" : "the game")}: {session.RequestThread( draws )}" );
	}

	/// <summary>
	/// The frame the game ran is drawn next, on whichever thread.
	/// </summary>
	internal static void HandOverFrame()
	{
		if ( session is null )
			return;

		(drawnHead, drawnSize) = (cameraHead, EyeSize);
		session.HandOverFrame();
	}

	/// <summary>
	/// Start the headset's frame, before the window's cameras render.
	/// </summary>
	internal static void BeginRenderFrame()
	{
		if ( session is not { FrameOpen: false } || Device is not { } device )
			return;

		if ( Required )
		{
			if ( !session.HasFrame )
				return;

			if ( ThreadSafe.IsRenderThread ) RequestThread( ref drawThread, draws: true );
		}

		// A headset's own GPU takes most of a frame, which leaves no time to record the next one after it
		if ( !Required ) device.Wait( lastFrameDrawn );

		// Waits for the headset. Fails while the session isn't running
		if ( !session.BeginFrame() )
			return;

		LeftEye = session.Views[0];
		RightEye = session.Views[1];
		if ( Required )
			return;

		(gameLeftEye, gameRightEye) = (LeftEye, RightEye);

		// A frame is only drawn with tracked eyes
		eyesTracked |= session.ShouldRender;
	}

	static void ForgetEyes()
	{
		LeftEye = XrView.Untracked;
		RightEye = XrView.Untracked;
		(gameLeftEye, gameRightEye) = (LeftEye, RightEye);
		eyesTracked = false;
		(cameraHead, drawnHead) = (null, null);
	}

	/// <summary>
	/// End the headset's frame, after the window's frame has been submitted. If no camera submitted anything, the headset
	/// shows nothing new.
	/// </summary>
	internal static void EndRenderFrame()
	{
		if ( session is not { FrameOpen: true } || Device is not { } device )
			return;

		// The copy into the swap chain image has to be on the queue before the image is released
		device.Flush();
		lastFrameDrawn = device.LastFlushed( Borealis.Vulkan.QueueType.Graphics );
		session.EndFrame();
	}

	/// <summary>
	/// Whether what cameras draw stays out of the headset: a scene behind a loading screen, drawn for its shaders to be compiled.
	/// </summary>
	internal static bool HidesEyes { get; set; }

	/// <summary>
	/// Copy the eyes into the swap chain image, side by side. Returns false if nothing was copied.
	/// </summary>
	internal static bool Submit( BorealisVulkanRenderBackend backend, Texture left, Texture right )
	{
		if ( HidesEyes || !ShouldRenderEyes || !session.TryAcquireImage( out var index ) )
			return false;

		using ( Graphics.Scope.CreateOn( backend ) )
		{
			backend.CopyEyesToExternal( left, right, swapchainImages[index] );
		}

		session.SetEyeSize( left.Width, left.Height );

		return true;
	}

	/// <summary>
	/// An eye's view for a camera placed at the head. The camera was placed from the head sampled at the frame's start, and
	/// the eyes have been located again since: the eye's offset is taken from that sample, so the eye renders from where the
	/// headset is told it is, the head's movement since included. Scaled with the player.
	/// </summary>
	static EyeView GetEyeView( Transform camera, XrView view, float aspect )
	{
		var head = (Required ? drawnHead : cameraHead) ?? HeadBetween( LeftEye, RightEye );
		var local = head.ToLocal( view.pose.GetTransform() );

		var transform = new Transform(
			camera.Position + camera.Rotation * (local.Position / WorldScale),
			camera.Rotation * local.Rotation );

		var (fieldOfView, bounds) = AsymmetricProjection(
			MathF.Tan( view.fov.angleLeft ),
			MathF.Tan( view.fov.angleRight ),
			MathF.Tan( view.fov.angleDown ),
			MathF.Tan( view.fov.angleUp ),
			aspect );

		return new EyeView( transform, fieldOfView, bounds );
	}

	/// <summary>
	/// Turn an off-centre frustum, given as the tangents of its edges (left and down negative), into a field of view and
	/// clip-space bounds. The field of view is a symmetric frustum that contains the off-centre one, and the bounds are the
	/// part of it the off-centre frustum covers.
	/// </summary>
	internal static (float FieldOfView, Vector4 ClipSpaceBounds) AsymmetricProjection( float left, float right, float down, float up, float aspect )
	{
		var halfWidth = MathF.Max( MathF.Max( -left, right ), MathF.Max( -down, up ) * aspect );
		var halfHeight = halfWidth / aspect;
		var fieldOfView = (2.0f * MathF.Atan( halfWidth )).RadianToDegree();
		var bounds = new Vector4( left / halfWidth, down / halfHeight, right / halfWidth, up / halfHeight );

		return (fieldOfView, bounds);
	}

	/// <summary>
	/// The head as the game sees it: halfway between the eyes.
	/// </summary>
	internal static Transform GetHeadTransform() => HeadBetween( gameLeftEye, gameRightEye );

	static Transform HeadBetween( in XrView leftEye, in XrView rightEye )
	{
		var left = leftEye.pose.GetTransform();
		var right = rightEye.pose.GetTransform();

		return new Transform(
			(left.Position + right.Position) / 2.0f,
			Rotation.Slerp( left.Rotation, right.Rotation, 0.5f ) );
	}
}
