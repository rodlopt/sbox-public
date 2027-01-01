using Facepunch.XR;
using Sandbox.Utility;

namespace Sandbox.VR;

/// <summary>
/// VR through OpenXR (<see cref="XRInstance"/>, <see cref="XRSession"/>), rendering on the Borealis.Vulkan device.
/// <para>
/// In the editor, or with <c>-vr</c>, we look for a headset before the renderer makes its device, because the runtime decides which GPU and
/// Vulkan extensions to use (<see cref="CreateDevice"/>). The session starts once the game or menu is running.
/// Rendering is in VRSystem.Rendering.cs, controllers in VRSystem.Input.cs. OpenXR's errors are logged, and setup that fails
/// leaves VR off. <c>-vrdebug</c> logs OpenXR's own messages too.
/// </para>
/// </summary>
internal static partial class VRSystem
{
	public enum States
	{
		Inactive,
		Standby,
		Active
	}

	public static States State { get; private set; }
	public static bool IsActive => State == States.Active;
	public static bool HasHeadset => instance is not null;
	public static float WorldScale { get; set; } = 1.0f;

	/// <summary>
	/// Set by a host made for a headset, which draws nowhere else: VR is on without <c>-vr</c>, on any system.
	/// </summary>
	internal static bool Required { get; set; }

	internal static XRSession Session => session;

	static readonly Logger Log = OpenXR.XrLog;

	static bool initialized;
	static XRInstance instance;
	static XRSession session;

	/// <summary>
	/// Look for a headset, once. Called before the renderer makes its device.
	/// </summary>
	public static void Init()
	{
		if ( initialized )
			return;

		initialized = true;

		if ( !Required && !WantsHeadset() )
			return;

		instance = XRInstance.Create( "s&box", "cfg/fpxr/actions.json", CommandLine.HasSwitch( "-vrdebug" ) );
		if ( instance is null )
		{
			Log.Warning( "Couldn't start OpenXR, VR is off" );
			return;
		}

		State = States.Active;
		Reset();
	}

	static bool WantsHeadset()
	{
		if ( Application.IsManagedOnly || CommandLine.HasSwitch( "-novr" ) )
			return false;

		// The editor is always ready for VR, anything else has to ask for it
		var editor = Application.IsEditor && !Application.IsUnitTest;
		if ( !editor && !CommandLine.HasSwitch( "-vr" ) )
			return false;

		if ( Application.IsHeadless || !OperatingSystem.IsWindows() )
			return false;

		if ( Application.IsStandalone && Standalone.Manifest?.IsVRProject != true )
			return false;

		if ( !XRInstance.HasHeadset() )
		{
			Log.Info( "No headset found, VR is off" );
			return false;
		}

		return true;
	}

	/// <summary>
	/// Make the renderer's device with <paramref name="create"/>: with VR on, on the headset's GPU with what its runtime needs.
	/// A device the headset can't have turns VR off, and the game starts flat.
	/// </summary>
	internal static BorealisVulkanRenderBackend CreateDevice( Func<VulkanDeviceRequirements, BorealisVulkanRenderBackend> create )
	{
		Init();

		if ( !IsActive )
			return create( null );

		var requirements = new VulkanDeviceRequirements(
			instance.InstanceExtensions,
			instance.DeviceExtensions,
			instance.GetVulkanPhysicalDevice );

		try
		{
			return create( requirements );
		}
		catch ( Borealis.Vulkan.GpuException e ) when ( !Required )
		{
			Log.Warning( $"The headset's GPU can't be used ({e.Message}), so VR is off" );
			Shutdown();
			return create( null );
		}
	}

	/// <summary>
	/// Turn VR off for good: the renderer's device is going away, or it couldn't be made on the headset's GPU.
	/// </summary>
	internal static void Shutdown()
	{
		DestroySession();

		instance?.Dispose();
		instance = null;
		State = States.Inactive;
	}

	public static void Enable()
	{
		if ( HasHeadset )
			State = States.Active;
	}

	public static void Disable()
	{
		if ( !IsActive )
			return;

		DestroySession();
		State = States.Standby;
	}

	internal static void Reset()
	{
		WorldScale = 1.0f;
	}

	/// <summary>
	/// Called at the start of every engine frame. Keeps the session running while the game or menu is up, handles the
	/// runtime's events and reads the controllers.
	/// </summary>
	internal static void FrameStart()
	{
		if ( !IsActive )
			return;

		if ( !Game.IsPlaying && !Game.IsMainMenuVisible )
		{
			DestroySession();
			Reset();
			return;
		}

		if ( session is null && !CreateSession() )
			return;

		if ( !session.PollEvents() )
		{
			// The user quit the session, or the runtime is shutting down
			Log.Info( "The OpenXR runtime ended the session, VR is off" );
			Disable();
			return;
		}

		if ( Required && session.TryLocateGameEyes( out var left, out var right ) )
			(gameLeftEye, gameRightEye, eyesTracked) = (left, right, true);

		// The head the game places this frame's cameras from, before it reads VRInput.Head
		cameraHead = eyesTracked ? GetHeadTransform() : null;
		VRInput.Current ??= new VRInput( new TrackedDevice( InputSource.LeftHand ), new TrackedDevice( InputSource.RightHand ) );
		VRInput.Current.Update();
	}

	static bool CreateSession()
	{
		if ( Device is not { } device )
			return false;

		session = XRSession.Create( instance, device, [FormatRgba8Srgb, FormatBgra8Srgb], MobileRendering.Enabled ? MobileRendering.LargestEyeScale : 1 );

		if ( session is null )
		{
			Log.Warning( "Couldn't create the headset's session, VR is off" );
			State = States.Standby;
			return false;
		}

		RegisterSwapchainImages( device );

		// A standalone headset runs at the clocks it was asked for, and a new one can start at 90 Hz or more
		if ( MobileRendering.Enabled ) Log.Info( $"The headset: {session.RequestSpeed( MobileRendering.RefreshRate )}" );
		return true;
	}

	static void DestroySession()
	{
		if ( session is null )
			return;

		BorealisVulkanRenderBackend.JoinRenderThread();
		if ( Device is { } device )
		{
			EndRenderFrame();

			// The swap chain images are destroyed with the session, so the GPU must be done with them
			device.WaitIdle();
			ForgetSwapchainImages( device );
		}

		session.Dispose();
		session = null;
		VRInput.Current = null;
		ForgetEyes();
	}
}
