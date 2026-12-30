using System.IO.Compression;

namespace SandboxAndroid;

/// <summary>
/// The content in the apk. The engine reads files, so it's unpacked to the app's folder when the app is new.
/// </summary>
internal static class Package
{
	const string Assets = "assets/";

	/// <summary>
	/// What the packer makes, the engine's content and the game's, and what a run of the game before left (<see cref="MakeReady"/>).
	/// </summary>
	static readonly string[] folders = ["core", "game", Ready];

	const string Ready = "ready";

	/// <summary>
	/// The game's project file, and the names of its assemblies.
	/// </summary>
	public const string Project = "game/project.sbproj", Code = "game/code.txt";

	/// <summary>
	/// Where shaders made for their pipelines are kept (<see cref="BorealisAndroid.ShaderSpecializer"/>).
	/// </summary>
	public const string Shaders = "shaders";

	/// <summary>
	/// Where the renderer keeps its pipelines from run to run.
	/// </summary>
	const string Pipelines = ".source2/borealispipelines";

	public static void Unpack( string files, Action<string> log )
	{
		var context = Android.App.Application.Context;
		var stamp = Path.Combine( files, "unpacked" );
		var version = $"{context.PackageManager.GetPackageInfo( context.PackageName, 0 ).LastUpdateTime}";
		if ( File.Exists( stamp ) && File.ReadAllText( stamp ) == version ) return;

		File.Delete( stamp );
		foreach ( var folder in folders.Select( x => Path.Combine( files, x ) ).Where( Directory.Exists ) ) Directory.Delete( folder, true );

		// The apk is a zip. Android's own way to list what's in it is slow, and an archive can only be read by one thread
		var apk = context.ApplicationInfo.SourceDir;
		string[] entries;
		using ( var zip = ZipFile.OpenRead( apk ) )
			entries = [.. zip.Entries.Select( x => x.FullName ).Where( x => folders.Any( f => x.StartsWith( $"{Assets}{f}/" ) ) )];

		var (next, bytes) = (-1, 0L);
		System.Threading.Tasks.Parallel.For( 0, 4, _ =>
		{
			using var zip = ZipFile.OpenRead( apk );
			for ( int i; (i = Interlocked.Increment( ref next )) < entries.Length; )
			{
				var target = Path.Combine( files, entries[i][Assets.Length..] );
				Directory.CreateDirectory( Path.GetDirectoryName( target ) );
				var entry = zip.GetEntry( entries[i] );
				entry.ExtractToFile( target, true );
				Interlocked.Add( ref bytes, entry.Length );
			}
		} );

		MakeReady( files );
		if ( entries.Length == 0 ) throw new InvalidDataException( "There's no content in the apk" );
		File.WriteAllText( stamp, version );
		log( $"Unpacked {entries.Length} files, {bytes >> 20} MB" );
	}

	/// <summary>
	/// Start from the shaders and the list of pipelines in the apk, if it has them. Those of the version before aren't what
	/// this one draws with, and each on the list would be compiled again.
	/// </summary>
	static void MakeReady( string files )
	{
		var (ready, shaders, pipelines) = (Path.Combine( files, Ready ), Path.Combine( files, Shaders ), Path.Combine( files, Pipelines ));
		foreach ( var old in new[] { shaders, pipelines }.Where( Directory.Exists ) ) Directory.Delete( old, true );
		if ( !Directory.Exists( ready ) ) return;

		if ( Directory.Exists( Path.Combine( ready, Shaders ) ) ) Directory.Move( Path.Combine( ready, Shaders ), shaders );

		// It names shaders by where they were when it was made, which pack.ps1 makes relative
		var list = Path.Combine( ready, "surface-pipelines.txt" );
		if ( File.Exists( list ) )
		{
			Directory.CreateDirectory( pipelines );
			File.WriteAllLines( Path.Combine( pipelines, "surface-pipelines.txt" ), File.ReadLines( list ).Select( x => x.Contains( '\t' ) ? $"{files}/{x}" : x ) );
		}

		Directory.Delete( ready, true );
	}
}
