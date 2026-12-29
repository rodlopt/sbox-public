using System.IO.Compression;

namespace SandboxAndroid;

/// <summary>
/// The content in the apk. The engine reads files, so it's unpacked to the app's folder when the app is new.
/// </summary>
internal static class Package
{
	const string Assets = "assets/";

	/// <summary>
	/// What the packer makes: the engine's content and the game's.
	/// </summary>
	static readonly string[] folders = ["core", "game"];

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

		if ( entries.Length == 0 ) throw new InvalidDataException( "There's no content in the apk" );
		File.WriteAllText( stamp, version );
		log( $"Unpacked {entries.Length} files, {bytes >> 20} MB" );
	}
}
