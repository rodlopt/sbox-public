using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace BorealisAndroid;

/// <summary>
/// A full screen surface Borealis draws to, with what it's doing written over it. A tap switches between the
/// scenes. A headset shows it as a window, when <see cref="HeadsetActivity"/> couldn't do better. Opened without the extra
/// "flat", it leaves it to that to try first.
/// </summary>
[Activity( Label = "Borealis test", Exported = true, TaskAffinity = "com.sbox.borealistest.flat", Theme = "@android:style/Theme.Material.NoActionBar.Fullscreen",
	ScreenOrientation = ScreenOrientation.SensorLandscape,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode )]
public class MainActivity : Activity, ISurfaceHolderCallback
{
	TextView text;
	Renderer renderer;
	string problem;

	protected override void OnCreate( Bundle state )
	{
		base.OnCreate( state );
		AppLog.Start( FilesDir.AbsolutePath, GetExternalFilesDir( null )?.AbsolutePath );
		if ( Intent?.GetBooleanExtra( "flat", false ) != true )
		{
			AppLog.Write( "The flat window was opened by itself: trying the headset first" );
			var headset = new Intent( this, typeof( HeadsetActivity ) ).AddFlags( ActivityFlags.NewTask );
			if ( Intent?.Extras is { } extras ) headset.PutExtras( extras );
			StartActivity( headset );
			Finish();
			return;
		}

		problem = Intent.GetStringExtra( "problem" ) is { } reason ? $"NOT IN VR: {reason}\n" : "";
		Window.AddFlags( WindowManagerFlags.KeepScreenOn );

		// As many frames a second as the screen has. The system has the last word
		if ( OperatingSystem.IsAndroidVersionAtLeast( 30 ) && Display?.GetSupportedModes()?.MaxBy( x => x.RefreshRate ) is { } fastest )
		{
			var attributes = Window.Attributes;
			attributes.PreferredDisplayModeId = fastest.ModeId;
			Window.Attributes = attributes;
		}

		// To compare how Borealis compiles pipelines: am start ... --ez flat true --es BOREALIS_BUILDERS 2 --ez keep false
		foreach ( var name in new[] { "BOREALIS_BUILDERS", "BOREALIS_PIPELINE_LIBRARY", "BOREALIS_VULKAN11", "BOREALIS_DYNAMIC_STATE", "BOREALIS_SPECIALIZE" } )
		{
			if ( Intent?.GetStringExtra( name ) is { } value ) System.Environment.SetEnvironmentVariable( name, value );
		}

		Renderer.KeepPipelines = Intent?.GetBooleanExtra( "keep", true ) ?? true;

		var view = new SurfaceView( this );
		view.Holder.AddCallback( this );
		view.Click += ( _, _ ) => Renderer.NextScene();

		text = new TextView( this ) { Text = $"{problem}Starting Borealis" };
		text.SetTextColor( Android.Graphics.Color.White );
		text.SetShadowLayer( 4, 0, 0, Android.Graphics.Color.Black );
		text.SetPadding( 48, 32, 48, 32 );

		var layout = new FrameLayout( this );
		layout.AddView( view );
		layout.AddView( text, new FrameLayout.LayoutParams( ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent ) );
		SetContentView( layout );
	}

	public void SurfaceCreated( ISurfaceHolder holder ) { }

	public void SurfaceChanged( ISurfaceHolder holder, Format format, int width, int height )
	{
		renderer?.Stop();

		if ( OperatingSystem.IsAndroidVersionAtLeast( 30 ) ) holder.Surface.SetFrameRate( 120, (int)SurfaceFrameRateCompatibility.Default );
		renderer = new Renderer( holder.Surface, width, height, FilesDir.AbsolutePath, GetExternalFilesDir( null )?.AbsolutePath, message => RunOnUiThread( () => text.Text = problem + message ) );
	}

	public void SurfaceDestroyed( ISurfaceHolder holder )
	{
		renderer?.Stop();
		renderer = null;
	}
}
