namespace Editor;

/// <summary>
/// What an exported game runs on.
/// </summary>
public enum ExportPlatform
{
	/// <summary>
	/// A folder with an executable in it, running on s&amp;box's own engine.
	/// </summary>
	[Title( "Windows" ), Icon( "desktop_windows" )]
	Windows,

	/// <summary>
	/// An apk for arm64 phones. There's no Android build of s&amp;box's native engine, so the game is ported to Rinten,
	/// a fork of s&amp;box that has one, and packaged with that.
	/// </summary>
	[Title( "Android" ), Icon( "android" )]
	Android
}

/// <summary>
/// Which way up a phone holds the game. The names are the ones Rinten's project settings use, in lower case.
/// </summary>
public enum AndroidOrientation
{
	Landscape,
	Portrait,

	/// <summary>
	/// Turns with the phone.
	/// </summary>
	Auto
}
