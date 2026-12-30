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
	/// An apk for VR headsets that run Android, like the Meta Quest 2 and 3. Runs on s&amp;box's own renderer and physics.
	/// </summary>
	[Title( "Android (Meta Quest)" ), Icon( "android" )]
	Android
}
