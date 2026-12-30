using static Sandbox.Diagnostics.PerformanceStats;
using static Facepunch.XR.OpenXR;
using GpuDevice = Borealis.Vulkan.Device;

namespace Facepunch.XR;

/// <summary>
/// A session on the renderer's Vulkan device: its events and frame loop, and a swap chain that holds both eyes side by side.
/// Controllers are read through it too (XRSession.Input.cs).
/// <para>
/// OpenXR uses the device's graphics queue in the calls that begin and end the session and the frame, acquire and release a
/// swap chain image, and make and destroy the session and swap chain. Those hold the queue's lock
/// (<see cref="GpuDevice.WithGraphicsQueue"/>); the calls that block on the runtime, which don't use the queue, don't.
/// </para>
/// </summary>
internal sealed unsafe partial class XRSession : IDisposable
{
	readonly XRInstance instance;
	readonly GpuDevice device;

	nint handle;
	nint appSpace;
	nint swapchain;

	/// <summary>
	/// Where the runtime has taken the session. Its frames run while it's ready, up to focused.
	/// </summary>
	public XrSessionState State { get; private set; }
	bool IsRunning => State is >= XrSessionState.Ready and <= XrSessionState.Focused;

	public uint EyeWidth { get; private set; }
	public uint EyeHeight { get; private set; }

	/// <summary>
	/// How much larger than the headset asks for an eye can be drawn, and how much of a swap chain image that is.
	/// </summary>
	public float LargestScale { get; private set; } = 1;
	public uint ImageWidth { get; private set; }
	public uint ImageHeight { get; private set; }

	/// <summary>
	/// The swap chain image format (a VkFormat), and its images (VkImages): <see cref="ImageWidth"/> by two wide.
	/// </summary>
	public long Format { get; private set; }
	public ulong[] Images { get; private set; }

	/// <summary>
	/// Whether the frame has begun, until <see cref="EndFrame"/>.
	/// </summary>
	public bool FrameOpen { get; private set; }

	/// <summary>
	/// Whether the open frame is drawn: the runtime wants it and the eyes are tracked.
	/// </summary>
	public bool ShouldRender => FrameOpen && shouldRender;

	/// <summary>
	/// Where the eyes were the last time they were tracked: the left, then the right. Looking ahead from the origin until then.
	/// </summary>
	public XrView[] Views { get; } = [XrView.Untracked, XrView.Untracked];

	readonly XrView[] locatedViews = [new XrView(), new XrView()], gameViews = [new XrView(), new XrView()];
	readonly XrCompositionLayerProjectionView[] projectionViews = [new(), new()];

	/// <summary>
	/// When the open frame will be seen and how long the display shows each frame for, in nanoseconds.
	/// </summary>
	public long DisplayTime => displayTime;
	public long DisplayPeriod { get; private set; }

	/// <summary>
	/// A frame the runtime was waited for, which hasn't begun: when it will be seen and whether the runtime wants a picture.
	/// </summary>
	readonly record struct Turn( long DisplayTime, bool Wanted );

	Turn? waited, handedOver;

	/// <summary>
	/// When the frame the game runs will be seen: the one that was waited for, else the last one that began.
	/// </summary>
	long GameTime => waited?.DisplayTime ?? displayTime;

	/// <summary>
	/// <see cref="DisplayTime"/> of the last frame if it had a picture, else 0.
	/// </summary>
	public long ShownTime { get; private set; }

	/// <summary>
	/// Milliseconds the last frame waited for the headset to be done with an older picture, which its GPU can take a while for.
	/// </summary>
	public double ImageWait { get; private set; }

	bool shouldRender;
	long displayTime;
	int acquiredIndex;
	bool imageAcquired;
	bool imageReady;

	XRSession( XRInstance instance, GpuDevice device )
	{
		this.instance = instance;
		this.device = device;
	}

	/// <summary>
	/// Make a session on <paramref name="device"/>, with the first of <paramref name="formats"/> (VkFormats) the runtime has
	/// for its swap chain. <paramref name="largestScale"/> is how much larger than the headset asks for its eyes may be drawn.
	/// Null, with the reason logged, when that can't be done.
	/// </summary>
	public static XRSession Create( XRInstance instance, GpuDevice device, long[] formats, float largestScale = 1 )
	{
		var session = new XRSession( instance, device ) { LargestScale = largestScale };

		if ( !session.Initialize( formats ) )
		{
			session.Dispose();
			return null;
		}

		return session;
	}

	bool Initialize( long[] formats )
	{
		// OpenXR wants the graphics requirements asked for before a session
		if ( !instance.GetGraphicsRequirements( out _ ) )
			return false;

		// A view for each eye, both the same size
		uint count = 0;
		if ( !Check( xrEnumerateViewConfigurationViews( instance.Handle, instance.SystemId, XrConstants.ViewConfigurationTypePrimaryStereo, 0, &count, null ), "Failed to count the headset's views" ) )
			return false;

		if ( count != 2 )
		{
			XrLog.Warning( "The headset doesn't have a view for each eye" );
			return false;
		}

		var eyes = stackalloc XrViewConfigurationView[2];
		eyes[0] = new XrViewConfigurationView();
		eyes[1] = new XrViewConfigurationView();

		if ( !Check( xrEnumerateViewConfigurationViews( instance.Handle, instance.SystemId, XrConstants.ViewConfigurationTypePrimaryStereo, 2, &count, eyes ), "Failed to get the headset's views" ) )
			return false;

		EyeWidth = eyes[0].recommendedImageRectWidth;
		EyeHeight = eyes[0].recommendedImageRectHeight;

		// No larger than the headset takes
		LargestScale = MathF.Max( MathF.Min( LargestScale, MathF.Min( (float)eyes[0].maxImageRectWidth / EyeWidth, (float)eyes[0].maxImageRectHeight / EyeHeight ) ), 1 );
		ImageWidth = Math.Max( EyeWidth, (uint)(EyeWidth * LargestScale) & ~7u );
		ImageHeight = Math.Max( EyeHeight, (uint)(EyeHeight * LargestScale) & ~7u );

		var native = device.Native;
		var created = OnQueue( () =>
		{
			var binding = new XrGraphicsBindingVulkanKHR
			{
				instance = native.Instance,
				physicalDevice = native.PhysicalDevice,
				device = native.Device,
				queueFamilyIndex = native.GraphicsFamily,
				queueIndex = native.GraphicsQueueIndex,
			};

			var info = new XrSessionCreateInfo { next = &binding, systemId = instance.SystemId };
			nint session;
			var result = xrCreateSession( instance.Handle, &info, &session );
			handle = result >= 0 ? session : 0;
			return result;
		}, "Failed to create the session" );

		return created && CreateAppSpace() && CreateSwapchain( formats ) && InitializeInput();
	}

	/// <summary>
	/// The space everything is placed in: the stage if the headset has one, else its starting place.
	/// </summary>
	bool CreateAppSpace()
	{
		var info = new XrReferenceSpaceCreateInfo { referenceSpaceType = XrConstants.ReferenceSpaceTypeStage };
		nint space;

		if ( xrCreateReferenceSpace( handle, &info, &space ) < 0 )
		{
			info.referenceSpaceType = XrConstants.ReferenceSpaceTypeLocal;

			if ( !Check( xrCreateReferenceSpace( handle, &info, &space ), "Failed to create the reference space" ) )
				return false;
		}

		appSpace = space;
		return true;
	}

	bool CreateSwapchain( long[] formats )
	{
		uint count = 0;
		if ( !Check( xrEnumerateSwapchainFormats( handle, 0, &count, null ), "Failed to count the swap chain formats" ) )
			return false;

		var supported = new long[count];

		fixed ( long* p = supported )
		{
			if ( !Check( xrEnumerateSwapchainFormats( handle, count, &count, p ), "Failed to get the swap chain formats" ) )
				return false;
		}

		Format = formats.FirstOrDefault( f => supported.Contains( f ) );
		if ( Format == 0 )
		{
			XrLog.Warning( "The headset has no swap chain format the engine can use" );
			return false;
		}

		var created = OnQueue( () =>
		{
			var info = new XrSwapchainCreateInfo
			{
				usageFlags = XrConstants.SwapchainUsageColorAttachment | XrConstants.SwapchainUsageTransferDst,
				format = Format,
				sampleCount = 1,
				width = ImageWidth * 2,
				height = ImageHeight,
				faceCount = 1,
				arraySize = 1,
				mipCount = 1,
			};

			nint chain;
			var result = xrCreateSwapchain( handle, &info, &chain );
			swapchain = result >= 0 ? chain : 0;
			return result;
		}, "Failed to create the swap chain" );

		if ( !created )
			return false;

		if ( !Check( xrEnumerateSwapchainImages( swapchain, 0, &count, null ), "Failed to count the swap chain images" ) )
			return false;

		var images = new XrSwapchainImageVulkanKHR[count];
		Array.Fill( images, new XrSwapchainImageVulkanKHR() );

		fixed ( XrSwapchainImageVulkanKHR* p = images )
		{
			if ( !Check( xrEnumerateSwapchainImages( swapchain, count, &count, p ), "Failed to get the swap chain images" ) )
				return false;
		}

		Images = images.Select( i => i.image ).ToArray();

		SetEyeSize( (int)EyeWidth, (int)EyeHeight );
		return Images.Length > 0;
	}

	/// <summary>
	/// How much of the swap chain image each eye was drawn to: side by side, from its top left.
	/// </summary>
	public void SetEyeSize( int width, int height )
	{
		for ( int eye = 0; eye < 2; eye++ )
		{
			projectionViews[eye].subImage = new XrSwapchainSubImage
			{
				swapchain = swapchain,
				imageRect = new XrRect2Di { x = eye * width, width = width, height = height },
			};
		}
	}

	/// <summary>
	/// Run a call that uses the graphics queue, logging its failure. Returns whether it succeeded.
	/// </summary>
	bool OnQueue( Func<XrResult> call, string failure )
	{
		var result = XrResult.Success;
		device.WithGraphicsQueue( () => result = call() );
		return Check( result, failure );
	}

	/// <summary>
	/// Handle the runtime's events, beginning and ending the session as it asks. Returns false once the runtime is done with
	/// the session or the instance.
	/// </summary>
	public bool PollEvents()
	{
		while ( true )
		{
			var buffer = new XrEventDataBuffer();
			if ( xrPollEvent( instance.Handle, &buffer ) != XrResult.Success )
				return true;

			if ( buffer.type == XrStructureType.EventDataInstanceLossPending )
				return false;

			if ( buffer.type != XrStructureType.EventDataSessionStateChanged )
				continue;

			// The state decides whether a frame that's being drawn on the render thread begins and ends
			Sandbox.BorealisVulkanRenderBackend.JoinRenderThread();
			State = ((XrEventDataSessionStateChanged*)&buffer)->state;
			XrLog.Trace( $"Session state changed to {State}" );

			switch ( State )
			{
				case XrSessionState.Ready:
					(waited, handedOver) = (null, null);
					OnQueue( () =>
					{
						var info = new XrSessionBeginInfo { primaryViewConfigurationType = XrConstants.ViewConfigurationTypePrimaryStereo };
						return xrBeginSession( handle, &info );
					}, "Failed to begin the session" );
					break;

				case XrSessionState.Stopping:
					(waited, handedOver) = (null, null);
					OnQueue( () => xrEndSession( handle ), "Failed to end the session" );
					break;

				case XrSessionState.Exiting:
				case XrSessionState.LossPending:
					return false;
			}
		}
	}

	/// <summary>
	/// Wait for the headset's turn, so the game runs right before its frame is drawn and with the controllers as they'll be when
	/// it's seen. Another thread can still draw the frame before it, but has to have been given that one
	/// (<see cref="HandOverFrame"/>): this waits for it to begin. <see cref="BeginFrame"/> waits itself without this.
	/// </summary>
	public bool WaitFrame()
	{
		if ( waited is not null )
			return true;

		if ( !IsRunning )
			return false;

		var frameState = new XrFrameState();
		var waitInfo = new XrFrameWaitInfo();

		// Blocks for the runtime's frame pacing
		if ( !Check( xrWaitFrame( handle, &waitInfo, &frameState ), "Failed to wait for the frame" ) )
			return false;

		waited = new( frameState.predictedDisplayTime, frameState.shouldRender != 0 );
		DisplayPeriod = frameState.predictedDisplayPeriod;
		SyncActions();
		return true;
	}

	/// <summary>
	/// Whether the thread that draws has a frame to begin.
	/// </summary>
	public bool HasFrame => handedOver is not null;

	/// <summary>
	/// The frame that was waited for is the next one to begin, on whichever thread draws it, and the next can be waited for.
	/// </summary>
	public void HandOverFrame() => (handedOver, waited) = (waited, null);

	/// <summary>
	/// Where the eyes will be when the frame that was waited for is seen. It's found again when that begins, a bit better.
	/// </summary>
	public bool TryLocateGameEyes( out XrView left, out XrView right )
	{
		(left, right) = (default, default);
		if ( waited is not { } turn || !TryLocate( turn.DisplayTime, gameViews, out var tracked ) || !tracked )
			return false;

		(left, right) = (gameViews[0], gameViews[1]);
		return true;
	}

	bool TryLocate( long time, XrView[] views, out bool tracked )
	{
		var viewState = new XrViewState();
		var locateInfo = new XrViewLocateInfo { displayTime = time, space = appSpace };
		uint count = 0;
		XrResult located;

		fixed ( XrView* p = views )
			located = xrLocateViews( handle, &locateInfo, &viewState, 2, &count, p );

		const ulong trackedFlags = XrConstants.ViewStatePositionValid | XrConstants.ViewStateOrientationValid;
		tracked = (viewState.viewStateFlags & trackedFlags) == trackedFlags;
		return Check( located, "Failed to locate the eyes" ) && count == 2;
	}

	/// <summary>
	/// Begin the frame, after waiting for the headset's turn if that wasn't done yet, and find where the eyes are. False when
	/// there's no frame to draw: the session isn't running, or a call failed.
	/// </summary>
	public bool BeginFrame()
	{
		if ( FrameOpen || !IsRunning )
			return false;

		if ( handedOver is null )
		{
			if ( !WaitFrame() )
				return false;

			HandOverFrame();
		}

		var turn = handedOver.Value;
		handedOver = null;
		displayTime = turn.DisplayTime;
		ImageWait = 0;

		if ( !OnQueue( () =>
		{
			var info = new XrFrameBeginInfo();
			return xrBeginFrame( handle, &info );
		}, "Failed to begin the frame" ) )
			return false;

		if ( !TryLocate( displayTime, locatedViews, out var tracked ) )
		{
			// The frame has begun, so it has to end, with nothing shown
			Submit( false );
			return false;
		}

		// The poses are undefined while the eyes aren't tracked (the headset lost tracking): the last tracked views are kept,
		// and the frame isn't drawn
		if ( tracked )
		{
			for ( int eye = 0; eye < 2; eye++ )
			{
				Views[eye] = locatedViews[eye];
				projectionViews[eye].pose = locatedViews[eye].pose;
				projectionViews[eye].fov = locatedViews[eye].fov;
			}
		}

		shouldRender = turn.Wanted && tracked;
		FrameOpen = true;
		return true;
	}

	/// <summary>
	/// Take the swap chain image to draw the eyes in, and wait until the headset is done with it (<see cref="Images"/> at
	/// <paramref name="index"/>). False when the frame isn't drawn, or the image can't be had.
	/// </summary>
	public bool TryAcquireImage( out int index )
	{
		index = 0;

		if ( !ShouldRender || imageAcquired )
			return false;

		if ( !OnQueue( () =>
		{
			var info = new XrSwapchainImageAcquireInfo();
			uint acquired = 0;
			var result = xrAcquireSwapchainImage( swapchain, &info, &acquired );
			acquiredIndex = (int)acquired;
			return result;
		}, "Failed to acquire a swap chain image" ) )
			return false;

		// It's released at the frame's end even if waiting for it fails. Waiting can block on the runtime
		imageAcquired = true;

		var waitInfo = new XrSwapchainImageWaitInfo { timeout = XrConstants.InfiniteDuration };
		var start = System.Diagnostics.Stopwatch.GetTimestamp();
		var ready = Check( xrWaitSwapchainImage( swapchain, &waitInfo ), "Failed to wait for the swap chain image" );
		ImageWait = System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
		if ( !ready )
			return false;

		imageReady = true;
		index = acquiredIndex;
		return true;
	}

	/// <summary>
	/// End the frame, showing the swap chain image if it was taken and drawn in. The GPU work that draws in it has to be on
	/// the queue by now.
	/// </summary>
	public void EndFrame()
	{
		if ( !FrameOpen )
			return;

		var showImage = ShouldRender && imageReady;
		FrameOpen = false;
		ShownTime = showImage ? displayTime : 0;
		Submit( showImage );
	}

	void Submit( bool showImage )
	{
		device.WithGraphicsQueue( () =>
		{
			// An image that failed to release isn't shown
			if ( imageAcquired )
			{
				var releaseInfo = new XrSwapchainImageReleaseInfo();
				showImage &= Check( xrReleaseSwapchainImage( swapchain, &releaseInfo ), "Failed to release the swap chain image" );
			}

			fixed ( XrCompositionLayerProjectionView* p = projectionViews )
			{
				var layer = new XrCompositionLayerProjection { space = appSpace, viewCount = 2, views = p };
				var header = (void*)&layer;

				var info = new XrFrameEndInfo
				{
					displayTime = displayTime,
					layerCount = showImage ? 1u : 0u,
					layers = showImage ? &header : null,
				};

				Check( xrEndFrame( handle, &info ), "Failed to end the frame" );
			}
		} );

		imageAcquired = false;
		imageReady = false;
	}

	/// <summary>
	/// Destroy the session, and with it the swap chain and everything else made on it. The GPU must be done with the swap
	/// chain's images.
	/// </summary>
	public void Dispose()
	{
		if ( handle == 0 )
			return;

		device.WithGraphicsQueue( () => xrDestroySession( handle ) );
		handle = 0;
	}
}
