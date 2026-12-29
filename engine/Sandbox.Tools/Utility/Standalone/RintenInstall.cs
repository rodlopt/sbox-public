using System;
using System.IO;

namespace Editor;

/// <summary>
/// A Rinten editor on this machine that can port an s&amp;box project and build an apk from it.
/// </summary>
/// <param name="Executable">The editor, which does both from its command line.</param>
/// <param name="EngineFolder">The folder it runs in, with <c>bin</c> and <c>logs</c>.</param>
internal sealed record RintenInstall( string Executable, string EngineFolder )
{
	public const string Download = "https://github.com/somethink000/Rinten-Engine/releases";

	static string ExecutableName => OperatingSystem.IsWindows() ? "Rinten.exe" : "Rinten";

	/// <summary>
	/// What this run of the editor logs. It starts a new file each time.
	/// </summary>
	public string LogFile => Path.Combine( EngineFolder, "logs", "Rinten.log" );

	/// <summary>
	/// The app a game is packaged into. A release has it compiled, a checkout compiles it.
	/// </summary>
	public string AndroidProject => Path.GetFullPath( Path.Combine( EngineFolder, "..", "engine", "Launcher", "RintenAndroid", "Rinten-Android.csproj" ) );

	/// <summary>
	/// Its native libraries for a phone.
	/// </summary>
	public string AndroidBinaries => Path.Combine( EngineFolder, "bin", "android-arm64" );

	/// <summary>
	/// The install at <paramref name="folder"/>: an unpacked release, or a built checkout. Throws with what's wrong if it
	/// can't make an apk, because Rinten only finds out once it has spent minutes porting the project.
	/// </summary>
	public static RintenInstall Open( string folder )
	{
		if ( string.IsNullOrWhiteSpace( folder ) )
			throw new InvalidOperationException( $"Exporting to Android needs Rinten. Download it from {Download} and choose its folder in the export settings" );

		var root = Path.GetFullPath( folder.Trim() );

		// In a checkout the editor is in game/
		if ( !File.Exists( Path.Combine( root, ExecutableName ) ) && File.Exists( Path.Combine( root, "game", ExecutableName ) ) )
			root = Path.Combine( root, "game" );

		var executable = Path.Combine( root, ExecutableName );
		if ( !File.Exists( executable ) )
			throw new FileNotFoundException( $"No {ExecutableName} in {folder}. Choose a Rinten release from {Download}, or a checkout that has been built" );

		// A release keeps everything but the executables in engine/, a checkout has it beside them
		var packaged = Path.Combine( root, "engine" );
		var engine = Directory.Exists( Path.Combine( packaged, "bin" ) ) ? packaged : root;

		var install = new RintenInstall( executable, engine );

		Require( Path.Combine( engine, "bin", "managed", "Rinten.Porting.SBox.dll" ), "s&box project porter" );
		Require( Path.Combine( install.AndroidBinaries, "rintencore.so" ), "Android engine" );
		Require( install.AndroidProject, "Android launcher" );

		return install;
	}

	static void Require( string path, string what )
	{
		path = Path.GetFullPath( path );
		if ( !File.Exists( path ) )
			throw new FileNotFoundException( $"This Rinten has no {what} ({path}). Use a release from {Download}, which has all of it" );
	}
}
