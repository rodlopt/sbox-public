using Android.App;
using Android.OS;
using Android.Widget;

namespace SandboxAndroid;

/// <summary>
/// Why the scene couldn't run, in a window. In a process of its own, as the engine's ends.
/// </summary>
[Activity( Label = "s&box scene test", TaskAffinity = "com.sbox.scenetest.problem", Process = ":problem", Theme = "@android:style/Theme.Material.NoActionBar" )]
public class ProblemActivity : Activity
{
	protected override void OnCreate( Bundle state )
	{
		base.OnCreate( state );
		var text = new TextView( this ) { Text = $"The scene couldn't run. The whole story is in borealis.txt.\n\n{Intent?.GetStringExtra( "problem" )}" };
		text.SetPadding( 48, 32, 48, 32 );
		var scroll = new ScrollView( this );
		scroll.AddView( text );
		SetContentView( scroll );
	}
}
