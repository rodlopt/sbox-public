using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Borealis.Source2.Resources;

// AndroidPacker game-folder output-folder [-content folder]... [-replace folder]... [-keep file]... root...
//
// Copies what the engine always needs, the roots (paths like scenes/minimal.scene) and everything they name, to
// output/core and output/game. Paths there are lower case, since Android's are case sensitive.
//   -content  a folder of a game's or an addon's compiled content
//   -replace  a folder like core, whose files go in the place of the engine's, for shaders made for phones
//   -keep     a list of roots, a line each. One with * is for all files like it, and with - before it for none of them,
//             even if something names them

if ( args.Length < 3 )
{
	Console.Error.WriteLine( "AndroidPacker game-folder output-folder [-content folder]... [-replace folder]... [-keep file]... root..." );
	return 1;
}

var (game, output) = (Path.GetFullPath( args[0] ), Path.GetFullPath( args[1] ));
var core = Path.Combine( game, "core" );
var files = new Dictionary<string, (string Source, string Target)>();
var roots = new List<string>();

void Mount( string folder, string target )
{
	foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
	{
		var path = Path.GetRelativePath( folder, file ).Replace( '\\', '/' ).ToLowerInvariant();
		files[path] = (file, $"{target}/{path}");
	}
}

Mount( core, "core" );
for ( var i = 2; i < args.Length; i++ )
{
	if ( args[i] == "-content" ) Mount( args[++i], "game" );
	else if ( args[i] == "-replace" ) Mount( args[++i], "core" );
	else if ( args[i] == "-keep" ) roots.AddRange( File.ReadLines( args[++i] ).Select( x => x.Trim() ).Where( x => x.Length > 0 && !x.StartsWith( '#' ) ) );
	else roots.Add( args[i] );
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

// Only what changed, so that packing again is quick
var kept = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
var bytes = 0L;
foreach ( var path in packed.Keys )
{
	var (source, target) = files[path];
	target = Path.GetFullPath( Path.Combine( output, target ) );
	kept.Add( target );
	var from = new FileInfo( source );
	var to = new FileInfo( target );
	bytes += from.Length;
	if ( to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc ) continue;
	Directory.CreateDirectory( to.DirectoryName );
	from.CopyTo( target, true );
}

foreach ( var folder in new[] { "core", "game" }.Select( x => Path.Combine( output, x ) ).Where( Directory.Exists ) )
	foreach ( var file in Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ) )
		if ( !kept.Contains( file ) ) File.Delete( file );

Console.WriteLine( $"Packed {packed.Count} files, {bytes >> 20} MB" );
foreach ( var kind in packed.Keys.GroupBy( Path.GetExtension ).Select( x => (x.Key, Count: x.Count(), Size: x.Sum( y => new FileInfo( files[y].Source ).Length )) ).OrderByDescending( x => x.Size ).Take( 12 ) )
	Console.WriteLine( $"  {kind.Count,5} {kind.Key,-12} {kind.Size / 1048576.0:0.0} MB" );
File.WriteAllLines( Path.Combine( output, "packed.txt" ), packed.OrderBy( x => x.Key ).Select( x => $"{x.Key}\t{x.Value}" ) );
return 0;

partial class Program
{
	[GeneratedRegex( @"[\w\-./\\@ ()+]+\.\w+" )]
	private static partial Regex Named();
}
