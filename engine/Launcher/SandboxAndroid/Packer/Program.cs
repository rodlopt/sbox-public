using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Borealis.Backend.Lods;
using Borealis.Backend.Meshlets;
using Borealis.Source2.Models;
using Borealis.Source2.Resources;

// AndroidPacker game-folder output-folder -project file -code folder [-icon file] [-splash file] [-content folder]... [-files list]... [-replace folder]... [-keep file]... root...
//
// Copies what the engine always needs, the roots (paths like scenes/minimal.scene) and everything they name, to
// output/core and output/game. Paths there are lower case, since Android's are case sensitive. Models get simpler levels to
// draw by distance, which a device can't make itself.
//   -project  the game's .sbproj, which goes with it, as do ProjectSettings and Localization beside it. Its scenes are roots
//   -code     a folder of the game's assemblies, which go to output/code
//   -icon     a square .png for the app, or none for s&box's
//   -splash   a .png to show while the app opens, or none for its icon
//   -content  a folder of a game's or an addon's compiled content
//   -files    a list of the game's files, all of which are packed: a line each, with its path, a tab and where it is
//   -replace  a folder like core, whose files go in the place of the engine's, for shaders made for phones
//   -keep     a list of roots, a line each. One with * is for all files like it, and with - before it for none of them,
//             even if something names them

if ( args.Length < 3 )
{
	Console.Error.WriteLine( "AndroidPacker game-folder output-folder -project file -code folder [-icon file] [-splash file] [-content folder]... [-files list]... [-replace folder]... [-keep file]... root..." );
	return 1;
}

var (game, output) = (Path.GetFullPath( args[0] ), Path.GetFullPath( args[1] ));
var core = Path.Combine( game, "core" );
var files = new Dictionary<string, (string Source, string Target)>();
var roots = new List<string>();

string project = null, code = null, icon = null, splash = null;
var all = new List<string>();

void Mount( string folder, string target, string prefix = "", bool every = false )
{
	foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
	{
		var path = prefix + Path.GetRelativePath( folder, file ).Replace( '\\', '/' ).ToLowerInvariant();
		files[path] = (file, $"{target}/{path}");
		if ( every ) all.Add( path );
	}
}

Mount( core, "core" );
for ( var i = 2; i < args.Length; i++ )
{
	if ( args[i] == "-content" ) Mount( args[++i], "game" );
	else if ( args[i] == "-files" )
	{
		foreach ( var line in File.ReadLines( args[++i] ).Select( x => x.Split( '\t' ) ) )
		{
			var path = line[0].Replace( '\\', '/' ).ToLowerInvariant();
			files[path] = (line[1], $"game/{path}");
			all.Add( path );
		}
	}
	else if ( args[i] == "-project" ) project = Path.GetFullPath( args[++i] );
	else if ( args[i] == "-code" ) code = Path.GetFullPath( args[++i] );
	else if ( args[i] == "-icon" ) icon = Path.GetFullPath( args[++i] );
	else if ( args[i] == "-splash" ) splash = Path.GetFullPath( args[++i] );
	else if ( args[i] == "-replace" ) Mount( args[++i], "core" );
	else if ( args[i] == "-keep" ) roots.AddRange( File.ReadLines( args[++i] ).Select( x => x.Trim() ).Where( x => x.Length > 0 && !x.StartsWith( '#' ) ) );
	else roots.Add( args[i] );
}

if ( project is null || code is null )
{
	Console.Error.WriteLine( "Which game? -project and -code say" );
	return 1;
}

var settings = JsonDocument.Parse( File.ReadAllText( project ), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } ).RootElement;
foreach ( var folder in new[] { "ProjectSettings", "Localization" } )
{
	var from = Path.Combine( Path.GetDirectoryName( project ), folder );
	if ( Directory.Exists( from ) ) Mount( from, "game", $"{folder.ToLowerInvariant()}/", true );
}

if ( settings.TryGetProperty( "Metadata", out var metadata ) )
{
	foreach ( var name in new[] { "StartupScene", "SystemScene", "LoadingScene" } )
		if ( metadata.TryGetProperty( name, out var scene ) && scene.GetString() is { Length: > 0 } path ) roots.Add( path );
}

// Not packed whatever names them
var blocked = roots.Where( x => x[0] == '-' ).Select( x => Pattern( x[1..] ) ).ToArray();
roots.RemoveAll( x => x[0] == '-' );

var packed = new Dictionary<string, string>();
var waiting = new Queue<string>();

// A path is in a file as its source's name, and compiled to the same with _c
bool Add( string path, string from )
{
	path = path.Replace( '\\', '/' ).TrimStart( '/', ' ' ).ToLowerInvariant();
	var found = files.ContainsKey( path + "_c" ) ? path + "_c" : files.ContainsKey( path ) && !IsSource( path ) ? path : null;
	if ( found is not null && !blocked.Any( x => x.IsMatch( found ) ) && packed.TryAdd( found, from ) ) waiting.Enqueue( found );
	return found is not null;
}

// The names of the other resources it uses: a relative offset and a count, then an id and a relative offset for each
static List<string> References( ReadOnlySpan<byte> block )
{
	var names = new List<string>();
	if ( block.Length < 8 ) return names;
	var (start, count) = (BinaryPrimitives.ReadInt32LittleEndian( block ), BinaryPrimitives.ReadInt32LittleEndian( block[4..] ));
	for ( var i = 0; i < count; i++ )
	{
		var at = start + i * 16 + 8;
		var name = block[(int)(at + BinaryPrimitives.ReadInt64LittleEndian( block[at..] ))..];
		names.Add( Encoding.UTF8.GetString( name[..name.IndexOf( (byte)0 )] ) );
	}

	return names;
}

// ** is any folders, and * anything in one
static Regex Pattern( string text ) => new( $"^{Regex.Escape( text.ToLowerInvariant() ).Replace( @"\*\*", ".*" ).Replace( @"\*", "[^/]*" )}$" );

// What's compiled to something else, except pictures of interfaces, which can be used as they are
static bool IsSource( string path ) => path.EndsWith( "_d" ) || Path.GetExtension( path ) is ".meta" or ".fbx" or ".psd" or ".tga" or ".pfm" or ".vmdl" or ".vmdl_prefab" or ".vmat" or ".vsubgrph" or ".shader" or ".h" or ".dmx" or ".blend"
	|| (Path.GetExtension( path ) is ".png" or ".jpg" && !path.StartsWith( "ui/" ));

foreach ( var path in all.Where( x => !blocked.Any( y => y.IsMatch( x ) ) ) )
	if ( packed.TryAdd( path, "the game's" ) ) waiting.Enqueue( path );

// What the game brings itself, compiled
var assets = Path.Combine( Path.GetDirectoryName( project ), "Assets" ) + Path.DirectorySeparatorChar;
var own = files.Where( x => x.Key.EndsWith( "_c" ) && Path.GetFullPath( x.Value.Source ).StartsWith( assets, StringComparison.OrdinalIgnoreCase ) ).Select( x => x.Key ).ToArray();

// Its code asks for files by name too. Strings are UTF-16 and start anywhere, and those of attributes are UTF-8
foreach ( var assembly in Directory.EnumerateFiles( code, "*.dll" ) )
{
	var data = File.ReadAllBytes( assembly );
	foreach ( var text in new[] { Encoding.Unicode.GetString( data ), Encoding.Unicode.GetString( data.AsSpan( 1 ) ), Encoding.Latin1.GetString( data ) } )
		foreach ( Match match in Named().Matches( text ) ) Add( match.Value, Path.GetFileName( assembly ) );

	// It can put a name together as well, as in $"materials/{color}.vmat": all that starts like that is packed
	foreach ( var text in new[] { Encoding.Unicode.GetString( data ), Encoding.Unicode.GetString( data.AsSpan( 1 ) ) } )
	{
		foreach ( Match match in Started().Matches( text ) )
		{
			var start = match.Value.Replace( '\\', '/' ).ToLowerInvariant();
			foreach ( var path in own.Where( x => x.StartsWith( start ) ) ) Add( path, $"{Path.GetFileName( assembly )}, which names {start}" );
		}
	}
}

var missing = false;
foreach ( var root in roots )
{
	if ( !root.Contains( '*' ) )
	{
		if ( Add( root, "asked for" ) ) continue;
		Console.Error.WriteLine( $"There's no {root}" );
		missing = true;
		continue;
	}

	var pattern = Pattern( root );
	foreach ( var path in files.Keys.Where( x => pattern.IsMatch( x ) && !IsSource( x ) && !blocked.Any( y => y.IsMatch( x ) ) ) )
		if ( packed.TryAdd( path, "always" ) ) waiting.Enqueue( path );
}

while ( waiting.TryDequeue( out var path ) )
{
	if ( Path.GetExtension( path ) is ".vtex_c" or ".shader_c" or ".ttf" or ".otf" or ".vsnd_c" ) continue;

	var data = File.ReadAllBytes( files[path].Source );
	foreach ( Match match in Named().Matches( Encoding.Latin1.GetString( data ) ) ) Add( match.Value, path );
	if ( !path.EndsWith( "_c" ) ) continue;

	try
	{
		foreach ( var name in References( ResourceFile.Read( data ).Block( "RERL" ) ) ) Add( name, path );
	}
	catch ( Exception e ) when ( e is InvalidDataException or ArgumentOutOfRangeException )
	{
		// Not all that's compiled is a resource
	}
}

if ( missing ) return 1;

Borealis.Source2.Compression.MeshoptLibrary.Directory = Path.Combine( game, "bin", OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linuxsteamrt64" );
if ( !MeshOptimizer.Available ) Console.Error.WriteLine( "The library that simplifies meshes isn't there, so models are packed without simpler levels" );
var config = LodConfig.Default with { Permissive = true, NormalWeight = 0.2f, MinRangeTriangles = 128 };
var (cooked, cut) = (LodStore.Cooked( config ), LodStore.Cut( config ));

byte[] Read( string path ) => files.TryGetValue( path.Replace( '\\', '/' ).ToLowerInvariant() + "_c", out var file ) ? File.ReadAllBytes( file.Source ) : null;

// A model with its levels, or null when it can't have any
byte[] WithLevels( string path )
{
	if ( !MeshOptimizer.Available || !path.EndsWith( ".vmdl_c" ) && !path.EndsWith( ".vmesh_c" ) ) return null;
	try
	{
		return MeshletCooker.CookLevels( File.ReadAllBytes( files[path].Source ), Read, cooked, cut );
	}
	catch ( Exception e ) when ( e is InvalidDataException or FileNotFoundException or ArgumentException or IndexOutOfRangeException )
	{
		Console.Error.WriteLine( $"{path} has no simpler levels: {e.Message}" );
		return null;
	}
}

// Only what changed, so that packing again is quick. A model's time says that it has been through WithLevels
var kept = new HashSet<string>( packed.Keys.Select( x => Path.GetFullPath( Path.Combine( output, files[x].Target ) ) ), StringComparer.OrdinalIgnoreCase );
var bytes = packed.Keys.Sum( x => new FileInfo( files[x].Source ).Length );
var simplified = 0;
Parallel.ForEach( packed.Keys, path =>
{
	var (source, target) = files[path];
	target = Path.GetFullPath( Path.Combine( output, target ) );
	var from = new FileInfo( source );
	var to = new FileInfo( target );
	var model = path.EndsWith( ".vmdl_c" ) || path.EndsWith( ".vmesh_c" );
	var time = from.LastWriteTimeUtc.AddSeconds( model ? LevelsVersion : 0 );
	if ( to.Exists && (model || to.Length == from.Length) && to.LastWriteTimeUtc == time ) return;

	Directory.CreateDirectory( to.DirectoryName );
	if ( WithLevels( path ) is { } made )
	{
		File.WriteAllBytes( target, made );
		Interlocked.Increment( ref simplified );
	}
	else
	{
		from.CopyTo( target, true );
	}

	File.SetLastWriteTimeUtc( target, time );
} );

foreach ( var folder in new[] { "core", "game" }.Select( x => Path.Combine( output, x ) ).Where( Directory.Exists ) )
	foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
		if ( !kept.Contains( file ) ) File.Delete( file );

WriteGame();
Console.WriteLine( $"Packed {packed.Count} files, {bytes >> 20} MB{(simplified > 0 ? $", and made simpler levels of {simplified} models" : "")}" );
foreach ( var kind in packed.Keys.GroupBy( Path.GetExtension ).Select( x => (x.Key, Count: x.Count(), Size: x.Sum( y => new FileInfo( files[y].Source ).Length )) ).OrderByDescending( x => x.Size ).Take( 12 ) )
	Console.WriteLine( $"  {kind.Count,5} {kind.Key,-12} {kind.Size / 1048576.0:0.0} MB" );
File.WriteAllLines( Path.Combine( output, "packed.txt" ), packed.OrderBy( x => x.Key ).Select( x => $"{x.Key}\t{x.Value}" ) );
return 0;

// What the app needs to know of the game, and Android of the app. A file that stays the same keeps its time, for the build to
// know that nothing changed
void WriteGame()
{
	static void Write( string file, byte[] data )
	{
		Directory.CreateDirectory( Path.GetDirectoryName( file ) );
		if ( !File.Exists( file ) || !File.ReadAllBytes( file ).AsSpan().SequenceEqual( data ) ) File.WriteAllBytes( file, data );
	}

	var assemblies = Directory.EnumerateFiles( code, "*.dll" ).ToDictionary( x => Path.GetFileNameWithoutExtension( x ), ReferencesOf );
	var to = Path.Combine( output, "code" );
	Directory.CreateDirectory( to );
	foreach ( var old in Directory.EnumerateFiles( to ).Where( x => !assemblies.ContainsKey( Path.GetFileNameWithoutExtension( x ) ) ).ToArray() ) File.Delete( old );
	foreach ( var name in assemblies.Keys ) Write( Path.Combine( to, $"{name}.dll" ), File.ReadAllBytes( Path.Combine( code, $"{name}.dll" ) ) );

	// Those that others need go first
	var ordered = new List<string>();
	void Order( string name )
	{
		if ( ordered.Contains( name ) || !assemblies.TryGetValue( name, out var needs ) ) return;
		foreach ( var need in needs ) Order( need );
		ordered.Add( name );
	}

	foreach ( var name in assemblies.Keys.Order() ) Order( name );
	Write( Path.Combine( output, "game", "code.txt" ), Encoding.UTF8.GetBytes( string.Join( '\n', ordered ) ) );
	Write( Path.Combine( output, "game", "project.sbproj" ), File.ReadAllBytes( project ) );

	var title = settings.TryGetProperty( "Title", out var named ) && named.GetString() is { Length: > 0 } text ? text : Path.GetFileNameWithoutExtension( project );

	// Android reads these as code of its own
	title = SecurityElement.Escape( title ).Replace( "\\", "\\\\" ).Replace( "&apos;", "\\'" ).Replace( "&quot;", "\\\"" );
	Write( Path.Combine( output, "res", "values", "strings.xml" ), Encoding.UTF8.GetBytes( $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<resources>\n\t<string name=\"app_name\" formatted=\"false\" translatable=\"false\">{title}</string>\n</resources>\n" ) );
	icon ??= Path.Combine( AppContext.BaseDirectory, "icon.png" );
	Write( Path.Combine( output, "res", "mipmap-xxxhdpi", "icon.png" ), File.ReadAllBytes( icon ) );
	Write( Path.Combine( output, "vr_splash.png" ), File.ReadAllBytes( splash ?? icon ) );
}

static string[] ReferencesOf( string assembly )
{
	using var file = new PEReader( File.OpenRead( assembly ) );
	var reader = file.GetMetadataReader();
	return [.. reader.AssemblyReferences.Select( x => reader.GetString( reader.GetAssemblyReference( x ).Name ) )];
}

partial class Program
{
	/// <summary>Seconds added to a packed model's time. Change it when its levels are made in another way, for them to be made again.</summary>
	const int LevelsVersion = 6;

	// Only plain letters: what's around a string in an assembly can look like any other
	[GeneratedRegex( @"[a-zA-Z0-9_\-./\\@ ()+]+\.[a-zA-Z0-9_]+" )]
	private static partial Regex Named();

	/// <summary>
	/// Text that a file's path can start with, down to one of its folders at the least.
	/// </summary>
	[GeneratedRegex( @"[a-zA-Z0-9_]{2}[a-zA-Z0-9_\-./\\@ ()+]*[/\\][a-zA-Z0-9_\-.@ ()+]*" )]
	private static partial Regex Started();
}
