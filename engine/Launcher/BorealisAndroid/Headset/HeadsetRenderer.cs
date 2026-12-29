using Borealis.Backend;
using Borealis.Vulkan;
using Facepunch.XR;
using Sandbox;
using System.Diagnostics;

namespace BorealisAndroid;

/// <summary>
/// The physics scene in a headset, around the player at its real size. s&amp;box's own OpenXR code runs the session; each eye is
/// drawn like the flat picture and copied into its half of the headset's image. Has nothing of Android in it, so it runs on
/// a PC too.
/// </summary>
internal sealed class HeadsetRenderer
{
	/// <summary>
	/// VK_FORMAT_R8G8B8A8_SRGB and VK_FORMAT_B8G8R8A8_SRGB
	/// </summary>
	const long Rgba8Srgb = 43, Bgra8Srgb = 50;

	const float RefreshRate = 72;

	/// <summary>
	/// How much of the headset's own size to draw at, from the best. It goes down when frames are missed because of the
	/// GPU. How long that takes says little by itself: a headset slows the GPU down when it has time left.
	/// </summary>
	static readonly float[] Scales = [1, 0.9f, 0.8f, 0.7f, 0.6f, 0.5f];

	/// <summary>
	/// Where the player starts: on the ground, on the sunny side and looking at the middle.
	/// </summary>
	static readonly Transform Start = new( new Vector3( -520, -480, 0 ), Rotation.FromYaw( 42 ) );

	public required Action<string> Log { get; init; }

	/// <summary>
	/// Make a device with what the headset's runtime needs.
	/// </summary>
	public required Func<XRInstance, Device> CreateDevice { get; init; }

	/// <summary>
	/// Draw text to RGBA pixels, to show it in the headset.
	/// </summary>
	public required Func<string, (byte[] Pixels, int Width, int Height)> DrawText { get; init; }

	/// <summary>
	/// A file that's there while the character is being drawn for the first time. When a run starts with it the last one
	/// didn't survive that, so this one goes without the character.
	/// </summary>
	public string CharacterMarker { get; init; }

	public RenderChoices Choices { get; init; } = new RenderChoices().ForMobile() with { Samples = 2 };

	/// <summary>
	/// How long each line of numbers in the log is about, in seconds.
	/// </summary>
	public double ReportTime { get; init; } = 2;

	/// <summary>
	/// Whether anything was drawn yet, and where the session is, for another thread to look at.
	/// </summary>
	public bool Drawn { get; private set; }
	public string State => session?.State.ToString() ?? "not made yet";

	XRSession session;
	Device device;
	PhysicsScene scene;
	TextureHandle[] images = [];

	TextureHandle panel;
	(int Width, int Height) panelSize;
	string panelText;
	bool showPanel = true;

	// From the headset's space to the scene's
	Transform? origin;
	readonly bool[] pressed = new bool[6];

	/// <summary>
	/// Draw until <paramref name="stop"/>, or until the headset is done with the app. Throws when there's no headset to
	/// draw to.
	/// </summary>
	public void Run( Func<bool> stop )
	{
		string last = null;
		Logger.Write = x =>
		{
			Log( x );
			last = x;
		};
		using var instance = XRInstance.Create( "Borealis test", "cfg/fpxr/actions.json", debug: false ) ?? throw new InvalidOperationException( $"OpenXR didn't start. {last}" );
		Log( $"The headset needs of Vulkan: {string.Join( " ", instance.InstanceExtensions )} | {string.Join( " ", instance.DeviceExtensions )}" );

		using var device = this.device = CreateDevice( instance );
		using var session = this.session = XRSession.Create( instance, device, [Rgba8Srgb, Bgra8Srgb] ) ?? throw new InvalidOperationException( $"The headset gave no session. {last}" );
		Log( $"In the headset: {session.EyeWidth}x{session.EyeHeight} for each eye, {session.Images.Length} images, hands {(instance.HandTracking ? "can be" : "aren't")} tracked; {session.RequestSpeed( RefreshRate )}" );

		var info = new TextureInfo
		{
			Width = (int)session.EyeWidth * 2,
			Height = (int)session.EyeHeight,
			Depth = 1,
			Layers = 1,
			Mips = 1,
			Samples = 1,
			Dimension = TextureDimension.Texture2D,
			Format = session.Format == Bgra8Srgb ? Format.BGRA8Srgb : Format.RGBA8Srgb,
			Usage = TextureUsage.ColorTarget,
			Name = "Headset",
		};
		images = session.Images.Select( x => device.AddExternalImage( x, info, (int)session.Format ) ).ToArray();

		try
		{
			using ( scene = new PhysicsScene( device ) )
			{
				Choices.Apply( scene );
				AddCharacter();
				Loop( stop );
			}
		}
		finally
		{
			device.WaitIdle();
			foreach ( var image in images ) device.RemoveExternalImage( image );
			if ( panelSize.Width > 0 ) device.Destroy( panel );
		}
	}

	void AddCharacter()
	{
		if ( CharacterMarker is not null && File.Exists( CharacterMarker ) )
		{
			File.Delete( CharacterMarker );
			Log( "No character this time: the app ended while it was first drawn. The next start tries again" );
			return;
		}

		try
		{
			var start = Stopwatch.GetTimestamp();
			if ( CharacterMarker is not null ) File.WriteAllText( CharacterMarker, "" );
			scene.AddCharacter();
			Log( $"Loaded the character in {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.0} s" );
		}
		catch ( Exception e )
		{
			Log( $"The character couldn't be loaded: {e}" );
			CharacterSettled();
		}
	}

	void CharacterSettled()
	{
		if ( CharacterMarker is not null ) File.Delete( CharacterMarker );
	}

	/// <summary>
	/// Draw the eyes. A headset may not be able to draw the character, and the rest goes on without it.
	/// </summary>
	bool TryDrawEyes( float scale, float time, TimestampQueries timestamps, int slot )
	{
		try
		{
			return DrawEyes( scale, time, timestamps, slot );
		}
		catch ( Exception e ) when ( scene.HasCharacter )
		{
			Log( $"The character couldn't be drawn, so it's gone: {e}" );
			scene.RemoveCharacter();
			CharacterSettled();
			return false;
		}
	}

	void Loop( Func<bool> stop )
	{
		using var timestamps = device.CreateTimestamps( device.FramesInFlight * 2 );
		Span<ulong> ticks = stackalloc ulong[2];
		var timed = new bool[device.FramesInFlight];
		var (frames, missed, cpu, gpu, gpuFrames, slowest) = (0, 0, 0.0, 0.0, 0, 0.0);
		var (scale, reports, drawn, settled) = (0, 0, 0L, 0);
		var (slow, fast, patience) = (0, 0, 2);
		var smoothing = scene.Samples;
		var (last, first) = (0L, 0L);
		var state = XrSessionState.Unknown;
		var clock = Stopwatch.StartNew();
		var reported = 0.0;

		while ( !stop() )
		{
			if ( !session.PollEvents() )
			{
				Log( $"The headset is done with the app ({session.State})" );
				return;
			}

			if ( session.State != state )
			{
				// What was measured before a break isn't about what comes after it
				state = session.State;
				(frames, missed, cpu, gpu, gpuFrames, slowest, last, reported) = (0, 0, 0, 0, 0, 0, 0, clock.Elapsed.TotalSeconds);
				(settled, slow, fast) = (0, 0, 0);
			}

			// Waits for the display. There's nothing to draw while the headset is off
			if ( !session.BeginFrame() )
			{
				Thread.Sleep( 10 );
				continue;
			}

			// Its frame has to end whatever happens to the picture
			try
			{
				if ( !session.ShouldRender ) continue;

				var start = Stopwatch.GetTimestamp();
				device.BeginFrame();
				var waited = Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
				var slot = device.FrameSlot * 2;
				if ( timed[device.FrameSlot] && timestamps.TryRead( slot, ticks ) )
				{
					gpu += (ticks[1] - ticks[0]) * device.Capabilities.TimestampPeriod / 1e6;
					gpuFrames++;
				}

				var period = session.DisplayPeriod;
				if ( last > 0 && period > 0 ) missed += Math.Max( 0, (int)Math.Round( (session.DisplayTime - last) / (double)period ) - 1 );
				last = session.DisplayTime;
				if ( first == 0 ) first = last;

				ReadControllers();
				if ( !TryDrawEyes( Scales[scale], (float)((last - first) / 1e9), timestamps, slot ) ) continue;
				timed[device.FrameSlot] = true;

				var took = Stopwatch.GetElapsedTime( start ).TotalMilliseconds - waited;
				cpu += took;
				slowest = Math.Max( slowest, took );
				frames++;
				Drawn = true;
				if ( drawn++ == 0 ) Log( $"The first picture is in the headset after {clock.Elapsed.TotalSeconds:0.0} s" );
			}
			finally
			{
				device.Flush();
				session.EndFrame();
			}

			var now = clock.Elapsed.TotalSeconds;
			if ( scene.Samples != smoothing )
			{
				// Nor is what was measured with other smoothing about this one
				smoothing = scene.Samples;
				Log( $"Edges are now {Smoothing}" );
				(frames, missed, cpu, gpu, gpuFrames, slowest, reported) = (0, 0, 0, 0, 0, 0, now);
				(settled, slow, fast, reports) = (0, 0, 0, Math.Min( reports, 5 ));
				continue;
			}

			if ( now - reported < ReportTime ) continue;

			var compiling = device.DeferredPipelines.Pending;
			var gpuTime = gpu / Math.Max( gpuFrames, 1 );
			var budget = session.DisplayPeriod / 1e6;
			var (width, height) = EyeSize( Scales[scale] );
			var rate = session.RefreshRate;
			var line = $"{frames / (now - reported):0} fps in the headset of {(rate > 0 ? rate : 1000 / budget):0} Hz, {missed} missed\nGPU {gpuTime:0.0} ms, CPU {cpu / frames:0.0} ms ({slowest:0.0} slowest) of {budget:0.0}\n{width}x{height} for each eye, edges {Smoothing}, {scene.BodyCount} bodies in {scene.SimulationTime:0.00} ms{(scene.HasCharacter ? $", character posed in {scene.AnimationTime:0.00} ms" : "")}{(compiling > 0 ? $"\n{compiling} pipelines still compiling" : "")}";
			SetPanel( $"{line}\nA or X: start over    B or Y: hide this\nClick a stick: smooth edges more or less" );
			if ( reports++ < 10 || reports % 10 == 0 ) Log( line.Replace( "\n", ", " ) );
			if ( reports == 10 ) device.SavePipelineCache();
			if ( compiling == 0 && reports > 1 ) CharacterSettled();

			// Compiling takes the GPU's time as well, so the size waits for it
			settled = compiling == 0 ? settled + 1 : 0;
			var next = scale;
			var lessSmooth = false;
			if ( settled > 1 && gpuFrames > 0 )
			{
				var late = missed > (frames + missed) * 0.02f && gpuTime > budget * 0.7;
				var spare = missed == 0 && gpuTime * Square( Scales[Math.Max( scale - 1, 0 )] / Scales[scale] ) < budget * 0.65;
				(slow, fast) = (late ? slow + 1 : 0, spare ? fast + 1 : 0);
				// 4x costs more than it shows next to a smaller picture (13 of 13.9 ms on a Quest 2), so that goes first
				lessSmooth = slow >= 2 && scene.Samples > 2;
				if ( slow >= 2 && !lessSmooth ) next = Math.Min( scale + 1, Scales.Length - 1 );
				else if ( scale > 0 && fast >= patience ) next = scale - 1;
			}

			if ( lessSmooth )
			{
				Log( $"{missed} frames missed and the GPU takes {gpuTime:0.0} of {budget:0.0} ms, so edges are smoothed less" );
				scene.Samples = 2;
			}

			if ( next != scale )
			{
				Log( $"{missed} frames missed and the GPU takes {gpuTime:0.0} of {budget:0.0} ms, so it draws at {Scales[next]:0%} of the headset's size" );

				// Going back up didn't work out if it has to come down again
				if ( next > scale ) patience = Math.Min( patience * 2, 64 );
				(scale, settled, slow, fast) = (next, 0, 0, 0);
			}

			(frames, missed, cpu, gpu, gpuFrames, slowest, reported) = (0, 0, 0, 0, 0, 0, now);
		}
	}

	static float Square( float x ) => x * x;

	string Smoothing => scene.Samples <= 1 ? "not smoothed" : $"{scene.Samples}x{(scene.ResolvesWhileDrawing ? "" : " through memory")}";

	(int Width, int Height) EyeSize( float scale ) => ((int)(session.EyeWidth * scale) & ~7, (int)(session.EyeHeight * scale) & ~7);

	/// <summary>
	/// The player starts in the same place whichever way they face in their room. The height stays theirs.
	/// </summary>
	Transform FindOrigin()
	{
		var (left, right) = (session.Views[0].pose.GetTransform(), session.Views[1].pose.GetTransform());
		var head = (left.Position + right.Position) / 2;
		var forward = left.Rotation.Forward.WithZ( 0 );
		var turn = Rotation.FromYaw( Start.Rotation.Yaw() - (forward.Length > 0.1f ? Rotation.LookAt( forward ).Yaw() : 0) );

		// Without a floor the headset's space starts at the head
		var height = head.z < 20 ? 63 : 0;
		Log( $"The player's head is {head.z:0} inches up{(height > 0 ? ", so there's no floor: raised" : "")}, {Vector3.DistanceBetween( left.Position, right.Position ):0.0} between the eyes" );
		return new Transform( Start.Position - turn * head.WithZ( 0 ) + Vector3.Up * height, turn );
	}

	void ReadControllers()
	{
		origin ??= FindOrigin();

		for ( int i = 0; i < 2; i++ )
		{
			var hand = (InputSource)i;
			scene.SetHand( i, session.LocatePose( hand, "/actions/default/in/aim_pose" ) is { } place ? origin.Value.ToWorld( place ) : null );
			if ( Pressed( hand, "button_a", i ) ) scene.StartOver();
			if ( Pressed( hand, "button_b", i + 2 ) ) showPanel = !showPanel;
			if ( Pressed( hand, "joystick_button", i + 4 ) ) scene.Samples = scene.Samples > 1 ? scene.Samples / 2 : 4;
		}
	}

	/// <summary>
	/// Whether a button went down since the last frame.
	/// </summary>
	bool Pressed( InputSource hand, string button, int index )
	{
		var before = pressed[index];
		pressed[index] = session.GetBool( hand, $"/actions/default/in/{button}" ).Value;
		return pressed[index] && !before;
	}

	bool DrawEyes( float scale, float time, TimestampQueries timestamps, int slot )
	{
		scene.BeginFrame( time );

		var before = device.BeginCommandList( QueueType.Graphics, "Start" );
		before.ResetTimestamps( timestamps, slot, 2 );
		before.WriteTimestamp( timestamps, slot );
		device.Submit( before );

		if ( !session.TryAcquireImage( out var index ) ) return false;
		var image = images[index];
		var (width, height) = EyeSize( scale );
		var (fullWidth, fullHeight) = ((int)session.EyeWidth, (int)session.EyeHeight);
		if ( showPanel ) UploadPanel();

		for ( int eye = 0; eye < 2; eye++ )
		{
			var fov = session.Views[eye].fov;
			var (left, right, down, up) = (MathF.Tan( fov.angleLeft ), MathF.Tan( fov.angleRight ), MathF.Tan( fov.angleDown ), MathF.Tan( fov.angleUp ));
			var (fieldOfView, bounds) = Projection( left, right, down, up, width / (float)height );
			var (texture, layout, color) = scene.RenderEye( eye, origin.Value.ToWorld( session.Views[eye].pose.GetTransform() ), fieldOfView, bounds, width, height );

			var copy = device.BeginCommandList( QueueType.Graphics, "Copy to headset" );
			copy.Barrier( TextureBarrier.Transition( texture, layout, ImageLayout.CopySource, PipelineStage.AllCommands, MemoryAccess.MemoryWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
			if ( eye == 0 ) copy.Barrier( TextureBarrier.Transition( image, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.AllCommands, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
			copy.Blit( texture, (0, 0, width, height), image, (eye * fullWidth, 0, fullWidth, fullHeight), Filter.Linear );
			if ( showPanel && panelSize.Width > 0 )
			{
				// The panel hangs in front of the head, 30 degrees wide and as far away as the pixels between the eyes make it
				copy.Barrier( PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.Transfer, MemoryAccess.TransferWrite );
				copy.Blit( panel, (0, 0, panelSize.Width, panelSize.Height), image, PanelPlace( eye, left, right, down, up ), Filter.Linear );
			}

			if ( eye == 1 )
			{
				copy.Barrier( TextureBarrier.Transition( image, ImageLayout.CopyDestination, ImageLayout.ColorTarget, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.AllCommands, MemoryAccess.None ) );
				copy.WriteTimestamp( timestamps, slot + 1 );
			}

			BackendDevice.SetLayout( color, ImageLayout.CopySource );
			device.Submit( copy );
		}

		return true;
	}

	/// <summary>
	/// The panel's pixels in an eye's half of the image: 60 inches ahead, a little under the middle.
	/// </summary>
	(int X, int Y, int Width, int Height) PanelPlace( int eye, float left, float right, float down, float up )
	{
		const float distance = 60, halfWidth = 0.27f, top = -0.22f;
		var apart = Vector3.DistanceBetween( session.Views[0].pose.GetTransform().Position, session.Views[1].pose.GetTransform().Position );
		var middle = (eye == 0 ? 0.5f : -0.5f) * apart / distance;
		var (w, h) = (session.EyeWidth, session.EyeHeight);
		var perX = w / (right - left);
		var perY = h / (up - down);
		var x = (int)((middle - halfWidth - left) * perX);
		var y = (int)((up - top) * perY);
		var width = (int)(2 * halfWidth * perX);
		var height = (int)(2 * halfWidth * panelSize.Height / panelSize.Width * perY);

		// It has to be all inside
		width = Math.Min( width, (int)w );
		height = Math.Min( height, (int)h );
		return ((eye * (int)w) + Math.Clamp( x, 0, (int)w - width ), Math.Clamp( y, 0, (int)h - height ), width, height);
	}

	void SetPanel( string text ) => panelText = text;

	/// <summary>
	/// Put the last text in the panel's texture, if it's new.
	/// </summary>
	void UploadPanel()
	{
		if ( panelText is null ) return;

		var (pixels, width, height) = DrawText( panelText );
		panelText = null;
		if ( panelSize != (width, height) )
		{
			if ( panelSize.Width > 0 ) device.Destroy( panel );
			panel = device.CreateTexture( new TextureInfo { Width = width, Height = height, Depth = 1, Layers = 1, Mips = 1, Samples = 1, Dimension = TextureDimension.Texture2D, Format = Format.RGBA8Srgb, Usage = TextureUsage.Sampled, Name = "Panel" } );
			panelSize = (width, height);
		}

		var list = device.BeginCommandList( QueueType.Graphics, "Panel" );
		var upload = list.AllocateUpload( pixels.Length );
		pixels.CopyTo( upload.Data );
		list.Barrier( TextureBarrier.Transition( panel, ImageLayout.Undefined, ImageLayout.CopyDestination, PipelineStage.Transfer, MemoryAccess.None, PipelineStage.Transfer, MemoryAccess.TransferWrite ) );
		list.CopyBufferToTexture( upload.Buffer, upload.Offset, panel, 0, 0, width, height );
		list.Barrier( TextureBarrier.Transition( panel, ImageLayout.CopyDestination, ImageLayout.CopySource, PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
		device.Submit( list );
	}

	/// <summary>
	/// An eye's off-centre frustum, from the tangents of its edges, as a field of view that holds it and the part of that it
	/// covers (VRSystem.AsymmetricProjection).
	/// </summary>
	static (float FieldOfView, Vector4 Bounds) Projection( float left, float right, float down, float up, float aspect )
	{
		var halfWidth = MathF.Max( MathF.Max( -left, right ), MathF.Max( -down, up ) * aspect );
		var halfHeight = halfWidth / aspect;
		return ((2 * MathF.Atan( halfWidth )).RadianToDegree(), new Vector4( left / halfWidth, down / halfHeight, right / halfWidth, up / halfHeight ));
	}
}
