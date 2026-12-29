using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Borealis.Vulkan;
using Facepunch.XR;

namespace BorealisAndroid;

/// <summary>
/// What the app starts with: the physics scene in a headset (<see cref="HeadsetRenderer"/>). When OpenXR finds none, or it
/// can't be drawn to, <see cref="MainActivity"/> shows the scenes flat instead.
/// </summary>
[Activity( Label = "Borealis test", Exported = true, LaunchMode = LaunchMode.SingleTask, Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
	ScreenOrientation = ScreenOrientation.Landscape, ResizeableActivity = false,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode )]
[IntentFilter( [Intent.ActionMain], Categories = [Intent.CategoryLauncher, "com.oculus.intent.category.VR", "org.khronos.openxr.intent.category.IMMERSIVE_HMD"] )]
[MetaData( "com.oculus.vr.focusaware", Value = "true" )]
public class HeadsetActivity : Activity
{
	// The one before can still be closing when the app is opened again
	static Thread running;

	Thread thread;
	volatile bool stop;
	Bitmap panel;
	byte[] panelPixels;

	protected override void OnCreate( Bundle state )
	{
		base.OnCreate( state );
		AppLog.Start( FilesDir.AbsolutePath, GetExternalFilesDir( null )?.AbsolutePath );

		AppLog.Write( $"Opening in the headset: {Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}, by {Intent?.Action} {string.Join( " ", Intent?.Categories ?? [] )}" );

		// Only OpenXR knows whether there's a headset: a Quest 2 doesn't say it has android.hardware.vr.headtracking
		AppLog.Write( $"It says it has: {string.Join( " ", PackageManager.GetSystemAvailableFeatures().Select( x => x.Name ).Where( x => x is not null && (x.Contains( "vr" ) || x.Contains( "xr" ) || x.Contains( "oculus" )) ) )}" );

		Window.AddFlags( WindowManagerFlags.KeepScreenOn );
		SetContentView( new View( this ) );
		var previous = running;
		running = thread = new Thread( () => Run( previous ), 16 * 1024 * 1024 ) { Name = "Borealis headset" };
		thread.Start();
	}

	void Run( Thread previous )
	{
		previous?.Join();
		var files = FilesDir.AbsolutePath;

		// The activity's own reference can change when .NET collects garbage
		var activity = JNIEnv.NewGlobalRef( Handle );
		var console = new ConsoleLog( AppLog.Write );
		Console.SetOut( console );
		Console.SetError( console );
		MemoryWatch.Start( AppLog.Write );
		Borealis.Features.LightBinnerFeature.CullLightsOnCpu = true;

		try
		{
			if ( LastExit.Describe() is { } exits ) AppLog.Write( $"How the app ended before:\n{exits}" );
			// Quests all have block compression
			Content.Unpack( files, true, AppLog.Write );

			XRInstance.AndroidVirtualMachine = Java.Interop.JniEnvironment.Runtime.InvocationPointer;
			XRInstance.AndroidActivity = activity;
			var specializer = new ShaderSpecializer( System.IO.Path.Combine( files, "shaders" ), AppLog.Write );
			var renderer = new HeadsetRenderer { Log = AppLog.Write, CreateDevice = x => CreateDevice( x, files, specializer ), DrawText = DrawText, CharacterMarker = System.IO.Path.Combine( files, "character.trying" ) };
			using var watch = new Timer( _ =>
			{
				if ( !renderer.Drawn ) AppLog.Write( $"Still no picture in the headset, its session is {renderer.State}. What the driver logged:\n{DriverLog.Read()}" );
			}, null, 20000, Timeout.Infinite );
			AppLog.Write( "Starting OpenXR" );
			renderer.Run( () => stop );
			AppLog.Write( "Left the headset" );
			if ( !stop ) RunOnUiThread( Finish );
		}
		catch ( Exception e )
		{
			var driver = DriverLog.Read();
			AppLog.Write( $"The headset FAILED: {e}{(driver is null ? "" : $"\nWhat the driver logged:\n{driver}")}" );
			if ( !stop ) RunOnUiThread( () => ShowFlat( e.Message ) );
		}
		finally
		{
			JNIEnv.DeleteGlobalRef( activity );
		}
	}

	static Device CreateDevice( XRInstance instance, string files, ShaderSpecializer specializer )
	{
		var device = Device.Create( new DeviceOptions
		{
			ApplicationName = "Borealis Android test",
			InstanceExtensions = instance.InstanceExtensions,
			DeviceExtensions = instance.DeviceExtensions,
			RequiredPhysicalDevice = instance.GetVulkanPhysicalDevice,
			Presentation = false,
			PipelineLibraries = false,
			PipelineCacheFolder = System.IO.Path.Combine( files, "pipelines" ),
			SpecializeShader = specializer.Specialize,
			Message = x =>
			{
				if ( x.Severity >= MessageSeverity.Warning ) AppLog.Write( $"[{x.Severity}] {x.Id}: {x.Text}" );
			},
		} );
		AppLog.Write( $"{device.Adapter}, driver {device.Adapter.DriverVersion}{(device.Vulkan11 ? ", used as Vulkan 1.1" : "")}" );
		return device;
	}

	/// <summary>
	/// White on dark, wrapped to the panel's width.
	/// </summary>
	(byte[] Pixels, int Width, int Height) DrawText( string text )
	{
		const int width = 768, height = 320, margin = 24;

		// Kept, as Android takes its time to free them
		panel ??= Bitmap.CreateBitmap( width, height, Bitmap.Config.Argb8888 );
		panelPixels ??= new byte[width * height * 4];
		using var canvas = new Canvas( panel );
		canvas.DrawColor( Android.Graphics.Color.Rgb( 20, 24, 32 ) );
		using var paint = new TextPaint( PaintFlags.AntiAlias ) { Color = Android.Graphics.Color.White, TextSize = 32 };
		using var layout = StaticLayout.Builder.Obtain( text, 0, text.Length, paint, width - margin * 2 ).Build();
		canvas.Translate( margin, margin );
		layout.Draw( canvas );

		// Argb8888 is RGBA in memory
		System.Runtime.InteropServices.Marshal.Copy( panel.LockPixels(), panelPixels, 0, panelPixels.Length );
		panel.UnlockPixels();
		return (panelPixels, width, height);
	}

	void ShowFlat( string problem )
	{
		var intent = new Intent( this, typeof( MainActivity ) ).AddFlags( ActivityFlags.NewTask );
		if ( Intent?.Extras is { } extras ) intent.PutExtras( extras );
		intent.PutExtra( "flat", true );
		intent.PutExtra( "problem", problem );
		StartActivity( intent );
		Finish();
	}

	protected override void OnDestroy()
	{
		// The thread uses this activity until it ends, but Android ends apps that take long here
		stop = true;
		thread?.Join( 2000 );
		base.OnDestroy();
	}
}
