using Stopwatch = System.Diagnostics.Stopwatch;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Sandbox.Portable;

namespace SandboxAndroid;

/// <summary>
/// Runs the scene in the headset (<see cref="PortableApp"/>). When that fails, <see cref="ProblemActivity"/> says why.
/// </summary>
[Activity( Label = "s&box scene test", Exported = true, LaunchMode = LaunchMode.SingleTask, Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
	ScreenOrientation = ScreenOrientation.Landscape, ResizeableActivity = false,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode )]
[IntentFilter( [Intent.ActionMain], Categories = [Intent.CategoryLauncher, "com.oculus.intent.category.VR", "org.khronos.openxr.intent.category.IMMERSIVE_HMD"] )]
[MetaData( "com.oculus.vr.focusaware", Value = "true" )]
public class GameActivity : Activity
{
	const string Scene = "scenes/quest.scene";

	Thread thread;
	volatile bool stop;

	protected override void OnCreate( Bundle state )
	{
		base.OnCreate( state );
		AppLog.Start( FilesDir.AbsolutePath, GetExternalFilesDir( null )?.AbsolutePath );
		AppLog.Write( $"Opening in the headset: {Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}, by {Intent?.Action} {string.Join( " ", Intent?.Categories ?? [] )}" );

		Window.AddFlags( WindowManagerFlags.KeepScreenOn );
		SetContentView( new View( this ) );

		// The engine's main thread, whose stack Android makes small
		thread = new Thread( Run, 16 * 1024 * 1024 ) { Name = "s&box" };
		thread.Start();
	}

	void Run()
	{
		var files = FilesDir.AbsolutePath;

		// The activity's own reference can change when .NET collects garbage
		var activity = JNIEnv.NewGlobalRef( Handle );
		var console = new ConsoleLog( AppLog.Write );
		Console.SetOut( console );
		Console.SetError( console );
		MemoryWatch.Start( AppLog.Write );

		PortableApp app = null;
		try
		{
			if ( LastExit.Describe() is { } exits ) AppLog.Write( $"How the app ended before:\n{exits}" );
			var start = Stopwatch.GetTimestamp();
			Package.Unpack( files, AppLog.Write );
			AppLog.Write( $"The content took {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.0} s" );

			// Where the renderer starts looking for the engine's content
			AppContext.SetData( "APP_CONTEXT_BASE_DIRECTORY", files + "/" );
			System.Environment.SetEnvironmentVariable( "FACEPUNCH_ENGINE", files );

			PortableApp.SetAndroidActivity( Java.Interop.JniEnvironment.Runtime.InvocationPointer, activity );
			var specializer = new ShaderSpecializer( Path.Combine( files, "shaders" ), AppLog.Write );
			app = new PortableApp
			{
				Folder = files,
				NativeLibrary = "sboxportable",
				Content = ["/game/"],
				Code = [typeof( Walker ).Assembly],
				Mobile = true,
				SpecializeShader = specializer.Specialize,
				Log = AppLog.Write,
			};

			using var watch = new Timer( _ =>
			{
				if ( app.Drawn > 0 ) return;
				AppLog.Write( $"No picture in the headset after {Stopwatch.GetElapsedTime( start ).TotalSeconds:0} s, it was busy with: {app.Step}. What the driver logged:\n{DriverLog.Read()}" );
			}, null, 30000, 60000 );

			app.Start();
			app.Load( Scene );
			app.Run( () => stop );
			AppLog.Write( "Left the headset" );
			if ( !stop ) RunOnUiThread( Finish );
		}
		catch ( Exception e )
		{
			AppLog.Write( $"FAILED at {app?.Step ?? "unpacking"}: {e}" );
			if ( DriverLog.Read() is { } driver ) AppLog.Write( $"What the driver logged:\n{driver}" );
			if ( !stop ) RunOnUiThread( () => ShowProblem( $"FAILED at {app?.Step ?? "unpacking"}:\n{e}" ) );
			Thread.Sleep( 2000 );
		}

		// The engine starts once in a process, and Android would keep this one for the next time the app is opened
		Java.Lang.JavaSystem.Exit( 0 );
	}

	void ShowProblem( string problem )
	{
		StartActivity( new Intent( this, typeof( ProblemActivity ) ).AddFlags( ActivityFlags.NewTask ).PutExtra( "problem", problem ) );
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
