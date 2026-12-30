using Stopwatch = System.Diagnostics.Stopwatch;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Sandbox.Portable;

namespace SandboxAndroid;

/// <summary>
/// Runs the game in the headset (<see cref="PortableApp"/>). When that fails, <see cref="ProblemActivity"/> says why.
/// </summary>
[Activity( Label = "@string/app_name", Icon = "@mipmap/icon", Exported = true, LaunchMode = LaunchMode.SingleTask, Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
	ScreenOrientation = ScreenOrientation.Landscape, ResizeableActivity = false,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode )]
[IntentFilter( [Intent.ActionMain], Categories = [Intent.CategoryLauncher, "com.oculus.intent.category.VR", "org.khronos.openxr.intent.category.IMMERSIVE_HMD"] )]
[MetaData( "com.oculus.vr.focusaware", Value = "true" )]
public class GameActivity : Activity
{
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
		HoldWifi();
		thread.Start();
	}

	WifiManager.WifiLock wifi;
	WifiManager.MulticastLock everyone;

	/// <summary>
	/// Wi-Fi saves power by sending late, and leaves out what's sent to everyone on the network, unless an app says it needs them.
	/// </summary>
	void HoldWifi()
	{
		try
		{
			var manager = (WifiManager)ApplicationContext.GetSystemService( WifiService );
			everyone = manager.CreateMulticastLock( "players" );
			everyone.Acquire();
			wifi = manager.CreateWifiLock( Build.VERSION.SdkInt >= BuildVersionCodes.Q ? Android.Net.WifiMode.FullLowLatency : Android.Net.WifiMode.FullHighPerf, "players" );
			wifi.Acquire();
		}
		catch ( Exception e )
		{
			AppLog.Write( $"Wi-Fi stays as it is: {e.Message}" );
		}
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
			if ( Property( "debug.oculus.refreshRate" ) is { Length: > 0 } rate ) AppLog.Write( $"The headset is set to run every app at {rate} Hz (debug.oculus.refreshRate)" );
			var start = Stopwatch.GetTimestamp();
			Package.Unpack( files, AppLog.Write );
			AppLog.Write( $"The content took {Stopwatch.GetElapsedTime( start ).TotalSeconds:0.0} s" );

			// Where the renderer starts looking for the engine's content
			AppContext.SetData( "APP_CONTEXT_BASE_DIRECTORY", files + "/" );
			System.Environment.SetEnvironmentVariable( "FACEPUNCH_ENGINE", files );

			PortableApp.SetAndroidActivity( Java.Interop.JniEnvironment.Runtime.InvocationPointer, activity );
			var specializer = new ShaderSpecializer( Path.Combine( files, Package.Shaders ), AppLog.Write );
			app = new PortableApp
			{
				Folder = files,
				NativeLibrary = "sboxportable",
				AudioLibrary = "sboxaudio",
				MayListen = MayListen,
				Content = ["/game/"],
				Code = [.. File.ReadLines( Path.Combine( files, Package.Code ) ).Select( System.Reflection.Assembly.Load )],
				Project = Path.Combine( files, Package.Project ),
				Mobile = true,
				SpecializeShader = specializer.Specialize,
				CoarserEdges = TryEdges( files ),
				PlayerName = Build.Model,
				Log = AppLog.Write,
			};

			using var tried = new Timer( _ =>
			{
				if ( app.Drawn > 300 && EdgesAre( files, "tried" ) ) SetEdges( files, "work" );
			}, null, 5000, 5000 );
			using var watch = new Timer( _ =>
			{
				if ( app.Drawn > 0 ) return;
				AppLog.Write( $"No picture in the headset after {Stopwatch.GetElapsedTime( start ).TotalSeconds:0} s, it was busy with: {app.Step}. What the driver logged:\n{DriverLog.Read()}" );
			}, null, 30000, 60000 );

			app.Start();
			app.Load();
			app.Run( () => stop );
			app.Leave();
			AppLog.Write( "Left the headset" );
			if ( !stop ) RunOnUiThread( Finish );
		}
		catch ( Exception e )
		{
			AppLog.Write( $"FAILED at {app?.Step ?? "unpacking"}: {e}" );
			if ( EdgesAre( files, "tried" ) ) SetEdges( files, "fail" );
			if ( DriverLog.Read() is { } driver ) AppLog.Write( $"What the driver logged:\n{driver}" );
			if ( !stop ) RunOnUiThread( () => ShowProblem( $"FAILED at {app?.Step ?? "unpacking"}:\n{e}" ) );
			Thread.Sleep( 2000 );
		}

		// The engine starts once in a process, and Android would keep this one for the next time the app is opened
		Java.Lang.JavaSystem.Exit( 0 );
	}

	bool asked;

	/// <summary>
	/// Whether the player lets the app use the microphone. Asks them the first time the game wants to listen.
	/// </summary>
	bool MayListen()
	{
		if ( CheckSelfPermission( Android.Manifest.Permission.RecordAudio ) == Permission.Granted ) return true;
		if ( asked ) return false;
		asked = true;
		AppLog.Write( "Asking the player for the microphone" );
		RunOnUiThread( () => RequestPermissions( [Android.Manifest.Permission.RecordAudio], 1 ) );
		return false;
	}

	public override void OnRequestPermissionsResult( int code, string[] permissions, Permission[] results )
	{
		base.OnRequestPermissionsResult( code, permissions, results );
		AppLog.Write( $"The player {(results.Contains( Permission.Granted ) ? "lets the app use" : "doesn't let the app use")} the microphone" );
	}

	/// <summary>
	/// One of Android's settings that only tools change, null when it can't be read.
	/// </summary>
	static string Property( string name )
	{
		try
		{
			using var process = Java.Lang.Runtime.GetRuntime().Exec( ["getprop", name] );
			using var reader = new StreamReader( process.InputStream );
			return reader.ReadToEnd().Trim();
		}
		catch ( Exception e )
		{
			AppLog.Write( $"{name} can't be read: {e.Message}" );
			return null;
		}
	}

	const string Edges = "coarser-edges.txt";

	/// <summary>
	/// A driver can say it draws coarser edges and end the app when it does, and nothing in the app can be told that. If it
	/// ended before many pictures the last time they were tried, they're left out.
	/// </summary>
	bool TryEdges( string files )
	{
		if ( EdgesAre( files, "tried" ) )
		{
			AppLog.Write( "The app ended soon after it drew the edges of an eye coarser, so it doesn't now" );
			SetEdges( files, "fail" );
		}

		if ( EdgesAre( files, "fail" ) ) return false;
		SetEdges( files, "tried" );
		return true;
	}

	// With when it was installed, as another version may do better
	string Installed => $"{PackageManager.GetPackageInfo( PackageName, 0 ).LastUpdateTime}";
	void SetEdges( string files, string how ) => File.WriteAllText( Path.Combine( files, Edges ), $"{Installed} {how}" );
	bool EdgesAre( string files, string how ) => File.Exists( Path.Combine( files, Edges ) ) && File.ReadAllText( Path.Combine( files, Edges ) ) == $"{Installed} {how}";

	void ShowProblem( string problem )
	{
		StartActivity( new Intent( this, typeof( ProblemActivity ) ).AddFlags( ActivityFlags.NewTask ).PutExtra( "problem", problem ) );
		Finish();
	}

	protected override void OnDestroy()
	{
		// The thread uses this activity until it ends, but Android ends apps that take long here
		stop = true;
		if ( EdgesAre( FilesDir.AbsolutePath, "tried" ) ) SetEdges( FilesDir.AbsolutePath, "untried" );
		thread?.Join( 2000 );
		base.OnDestroy();
	}
}
