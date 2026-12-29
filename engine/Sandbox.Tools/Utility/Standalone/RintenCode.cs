using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Editor;

/// <summary>
/// Carries a game's code into its Rinten port. Rinten's own porter converts scenes and assets, and leaves the code behind to
/// be rewritten by hand.
/// </summary>
internal static class RintenCode
{
	/// <summary>
	/// Folders that aren't the game: caches, build output and earlier exports. Anything starting with a dot is too.
	/// </summary>
	static readonly string[] SkippedFolders = ["obj", "bin", "node_modules", "Exports"];

	/// <summary>
	/// Code that only the editor or the tests run.
	/// </summary>
	static readonly string[] UnshippedFolders = ["Editor", "UnitTests"];

	/// <summary>
	/// The Sandbox namespace, where a name starts with it or it's all of a using or namespace. Not MySandbox.Thing,
	/// Thing.Sandbox.Other or a string that says Sandbox.
	/// </summary>
	static readonly Regex Namespace = new( @"(?<![\w.])Sandbox(?=\s*\.\s*[A-Za-z_])|(?<=\b(?:using|namespace)\s+)Sandbox(?=\s*(?:[;{]|$))", RegexOptions.Compiled | RegexOptions.Multiline );

	/// <summary>
	/// Copy a project for Rinten to read, because opening one makes folders of Rinten's own in it.
	/// </summary>
	public static void CopyProject( string source, string target )
	{
		Directory.CreateDirectory( target );

		foreach ( var file in Directory.EnumerateFiles( source ) )
			File.Copy( file, Path.Combine( target, Path.GetFileName( file ) ), true );

		foreach ( var folder in Directory.EnumerateDirectories( source ) )
		{
			var name = Path.GetFileName( folder );
			if ( name.StartsWith( '.' ) || SkippedFolders.Contains( name, StringComparer.OrdinalIgnoreCase ) ) continue;

			CopyProject( folder, Path.Combine( target, name ) );
		}
	}

	/// <summary>
	/// Copy the code of <paramref name="source"/> and its libraries to the same places in <paramref name="ported"/>, using
	/// Rinten's namespaces. Returns how many files of it there were.
	/// </summary>
	public static int Port( string source, string ported )
	{
		var count = 0;

		foreach ( var file in Directory.EnumerateFiles( source, "*", SearchOption.AllDirectories ) )
		{
			var relative = Path.GetRelativePath( source, file );
			var folders = relative.Split( Path.DirectorySeparatorChar )[..^1];

			// Styles and the rest are beside the code that uses them
			if ( !folders.Contains( "Code", StringComparer.OrdinalIgnoreCase ) ) continue;
			if ( folders.Intersect( UnshippedFolders, StringComparer.OrdinalIgnoreCase ).Any() ) continue;

			var extension = Path.GetExtension( file ).ToLowerInvariant();
			if ( extension is ".csproj" or ".sln" or ".slnx" or ".user" ) continue;

			var target = Path.Combine( ported, relative );
			Directory.CreateDirectory( Path.GetDirectoryName( target ) );

			if ( extension is not (".cs" or ".razor") )
			{
				File.Copy( file, target, true );
				continue;
			}

			File.WriteAllText( target, Rename( File.ReadAllText( file ) ) );
			count++;
		}

		return count;
	}

	internal static string Rename( string code ) => Namespace.Replace( code, "Rinten" );
}
