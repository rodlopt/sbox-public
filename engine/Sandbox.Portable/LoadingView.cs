using Sandbox.UI;
using Sandbox.VR;

namespace Sandbox.Portable;

using WorldPanel = Sandbox.UI.WorldPanel;

/// <summary>
/// What the headset shows while the game's scene loads: the project's own Loading Scene, or the game's name over a bar. It's a
/// scene beside the game's, as in <see cref="StandaloneLoadingScene"/>, which reads what's loading from <see cref="LoadingScreen"/>.
/// </summary>
internal sealed class LoadingView( string path, string title, Action<string> log )
{
	/// <summary>
	/// A picture of the game to show over its name, which an export has when it was given one.
	/// </summary>
	const string Picture = "ui/loading_screen.png";

	/// <summary>
	/// Inches from the head. Eyes don't rest well on much closer things.
	/// </summary>
	const float Distance = 80;

	/// <summary>
	/// Seconds until a loading scene has to have a camera.
	/// </summary>
	const float CameraTime = 2;

	readonly HeadsetCamera camera = new();
	readonly HeadsetScreen screen = new();
	readonly List<CameraComponent> drawn = new();
	Scene scene;
	WorldPanel panel;
	Panel bar;
	float progress;
	RealTimeSince opened;
	int pictures;

	/// <summary>
	/// Whether it can be seen: it has been drawn, and what it's drawn with is compiled. It stays so for the next load.
	/// </summary>
	public bool Ready { get; private set; }

	/// <summary>
	/// A frame of it, opening it first when it isn't. In the game's scope.
	/// </summary>
	public void Update()
	{
		if ( !scene.IsValid() ) Open();
		if ( panel is null && !scene.Camera.IsValid() && opened > CameraTime )
		{
			log( $"The loading scene {path} has no camera, so the game's name is shown instead" );
			path = null;
			Close();
			Open();
		}

		// The game's head stays where the game has it
		var anchor = VRInput.Current?.Anchor;
		using ( scene.PushScope() )
		{
			if ( panel is null ) camera.PutBack();
			scene.GameTick( Math.Min( RealTime.Delta, 0.1f ) );
			if ( panel is null )
			{
				camera.Place( scene );
				screen.Update( scene, camera.Follows, camera.Follows is { IsValid: true } follows ? follows.WorldTransform : null );
			}
			else Place();

			scene.ExtractRender( drawn );
		}

		if ( anchor is { } before ) VRInput.Current.Anchor = before;
	}

	/// <summary>
	/// Draw it in the headset's open frame, which only shows it once it's <see cref="Ready"/>.
	/// </summary>
	public void Draw( bool compiling )
	{
		if ( !scene.IsValid() || drawn.Count == 0 ) return;
		if ( VRSystem.Session is { ShouldRender: true } && ++pictures > 3 && !compiling && !Ready )
		{
			Ready = true;
			log( $"The loading {(panel is null ? "scene" : "screen")} is ready {(float)opened:0.0} s after it opened" );
		}

		VRSystem.HidesEyes = !Ready;
		try
		{
			using ( scene.PushScope() ) scene.DrawRender( drawn, default, null );
		}
		finally
		{
			VRSystem.HidesEyes = false;
		}
	}

	public void Close()
	{
		drawn.Clear();
		camera.Forget();
		if ( panel.IsValid() ) panel.Delete( true );
		(panel, bar) = (null, null);
		if ( scene.IsValid() ) scene.Destroy();
		scene = null;
	}

	void Open()
	{
		(opened, progress, pictures) = (0, 0, 0);

		// Not pushed: loading the active scene is how a game changes scene, and this one sits beside it
		scene = new Scene { WantsSystemScene = false, IsUnlisted = true };
		if ( path is not null )
		{
			try
			{
				var options = new SceneLoadOptions { ShowLoadingScreen = false };
				if ( options.SetScene( path ) && scene.Load( options ) ) return;
				log( $"The loading scene {path} can't be opened, so the game's name is shown instead" );
			}
			catch ( Exception e )
			{
				log( $"The loading scene {path} can't be opened, so the game's name is shown instead: {e}" );
			}

			path = null;
			scene.Destroy();
			scene = new Scene { WantsSystemScene = false, IsUnlisted = true };
		}

		using ( scene.PushScope() )
		{
			var eyes = new GameObject( true, "Loading" ).Components.Create<CameraComponent>();
			(eyes.BackgroundColor, eyes.TargetEye, eyes.EnablePostProcessing) = (Color.Black, StereoTargetEye.Both, false);
			panel = new Sheet( scene.SceneWorld ) { PanelBounds = new Rect( -Wide / 2, -High / 2, Wide, High ) };
			Build( panel );
		}
	}

	const float Wide = 1200, High = 900, Size = 1.8f;

	/// <summary>
	/// A pixel of its layout is one of its texts too, where a panel in a world has two.
	/// </summary>
	sealed class Sheet : WorldPanel
	{
		public Sheet( SceneWorld world ) : base( world ) => Scale = 1;
	}

	void Build( WorldPanel root )
	{
		static T Add<T>( Panel parent, T child, string style ) where T : Panel
		{
			parent.AddChild( child );
			child.Style.Set( style );
			return child;
		}

		root.Style.Set( "flex-direction: column; align-items: center; justify-content: center; pointer-events: none; font-family: Inter; color: white;" );
		if ( FileSystem.Mounted.FileExists( Picture ) && Texture.LoadFromFileSystem( Picture, FileSystem.Mounted ) is { IsValid: true } picture )
		{
			var image = Add( root, new Panel(), "width: 900px; height: 500px; margin-bottom: 40px; flex-shrink: 0; background-size: contain; background-position: center; background-repeat: no-repeat;" );
			image.Style.SetBackgroundImage( picture );
		}

		Add( root, new Label( title ), "font-size: 72px; font-weight: 700; text-align: center; margin-bottom: 36px; flex-shrink: 0;" );
		var track = Add( root, new Panel(), "width: 600px; height: 10px; border-radius: 5px; background-color: rgba( 255, 255, 255, 0.15 ); flex-shrink: 0;" );
		bar = Add( track, new Panel(), "height: 10px; border-radius: 5px; background-color: rgba( 255, 255, 255, 0.85 );" );
		Add( root, new Label( "Loading" ), "font-size: 34px; color: #9aa4b8; margin-top: 26px; flex-shrink: 0;" );
	}

	/// <summary>
	/// In front of the head, where it comes along when that turns away.
	/// </summary>
	void Place()
	{
		// Loads can rarely say how far along they are, so it slows down on its way to nearly done
		var to = LoadingScreen.LoadFraction is { } known ? (float)known : 1 - MathF.Exp( -opened / 6 );
		progress = Math.Max( progress, progress.LerpTo( to * 0.95f, 1 - MathF.Exp( -Math.Min( RealTime.Delta, 0.1f ) * 8 ) ) );
		bar.Style.Width = Length.Percent( progress * 100 );

		if ( VRInput.Current is not { } input || !VRSystem.EyesTracked ) return;
		var head = input.Head;
		scene.Camera.WorldTransform = head.WithScale( 1 );
		var facing = screen.Follow( head.Rotation );
		panel.Transform = new Transform( head.Position + facing.Forward * Distance * input.Scale, Rotation.LookAt( -facing.Forward, facing.Up ), Size * input.Scale );
	}
}
