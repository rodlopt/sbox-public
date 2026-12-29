namespace BorealisAndroid;

/// <summary>
/// The compiled shaders and materials in the apk. Borealis reads files, so they're unpacked to the app's folder.
/// </summary>
internal static class Content
{
	/// <summary>
	/// Unpack them to <paramref name="files"/>/core, where Borealis finds them. Textures are block compressed, and decoded on
	/// the way for a GPU without <paramref name="blockCompression"/>.
	/// </summary>
	public static void Unpack( string files, bool blockCompression, Action<string> log )
	{
		// Where ContentFiles.FindGame starts looking
		AppContext.SetData( "APP_CONTEXT_BASE_DIRECTORY", files + "/" );

		var core = Path.Combine( files, "core" );
		var stamp = Path.Combine( files, "core.stamp" );
		var context = Android.App.Application.Context;
		var version = $"{context.PackageManager.GetPackageInfo( context.PackageName, 0 ).LastUpdateTime} {blockCompression}";
		if ( File.Exists( stamp ) && File.ReadAllText( stamp ) == version ) return;

		if ( Directory.Exists( core ) ) Directory.Delete( core, true );
		var count = Copy( context.Assets, "core", files, !blockCompression, log );
		File.WriteAllText( stamp, version );
		log( $"Unpacked {count} files" );
	}

	static int Copy( Android.Content.Res.AssetManager assets, string path, string files, bool decode, Action<string> log )
	{
		var children = assets.List( path );
		if ( children.Length > 0 ) return children.Sum( x => Copy( assets, $"{path}/{x}", files, decode, log ) );

		var target = Path.Combine( files, path );
		Directory.CreateDirectory( Path.GetDirectoryName( target ) );
		using var from = assets.Open( path );
		using var file = new MemoryStream();
		from.CopyTo( file );
		var bytes = file.ToArray();

		if ( decode && path.EndsWith( ".vtex_c" ) )
		{
			try
			{
				bytes = BlockTextures.Decode( bytes ) ?? bytes;
			}
			catch ( NotSupportedException e )
			{
				log( $"{path}: {e.Message} can't be decoded" );
			}
		}

		File.WriteAllBytes( target, bytes );
		return 1;
	}
}
