using Borealis.Source2.Resources;

namespace Sandbox.Portable.Animation;

/// <summary>
/// A table of a compiled file's DATA block. What isn't there reads as its default.
/// </summary>
internal readonly struct Data( Dictionary<string, object> values )
{
	public static Data Read( byte[] file ) => new( (Dictionary<string, object>)Kv3.Read( ResourceFile.Read( file ).Block( "DATA" ) ) );

	object this[string key] => values is not null && values.TryGetValue( key, out var value ) ? value : null;

	public IEnumerable<KeyValuePair<string, object>> Values => values ?? [];
	public bool Has( string key ) => this[key] is not null;
	public float Float( string key, float otherwise = 0 ) => this[key] is IConvertible value and not string ? Convert.ToSingle( value ) : otherwise;
	public int Int( string key, int otherwise = 0 ) => this[key] is IConvertible value and not string ? Convert.ToInt32( value ) : otherwise;
	public object Number( string key ) => this[key] is IConvertible value and not string ? value : 0;
	public bool Bool( string key, bool otherwise = false ) => this[key] is bool value ? value : otherwise;
	public string Text( string key ) => this[key] as string;
	public Data Table( string key ) => new( this[key] as Dictionary<string, object> );
	public object[] List( string key ) => this[key] as object[] ?? [];
	public Data[] Tables( string key ) => Array.ConvertAll( List( key ), x => new Data( x as Dictionary<string, object> ) );
	public float[] Floats( string key ) => Array.ConvertAll( List( key ), Convert.ToSingle );
	public int[] Ints( string key ) => Array.ConvertAll( List( key ), Convert.ToInt32 );
	public string[] Texts( string key ) => Array.ConvertAll( List( key ), x => x as string );

	/// <summary>
	/// A resource it refers to, by path.
	/// </summary>
	public string Resource( string key ) => ResourceOf( this[key] );

	public static string ResourceOf( object value ) => value is Dictionary<string, object> reference ? new Data( reference ).Text( "Path" ) : value as string;

	/// <summary>
	/// A name as graphs compare them, 0 for none.
	/// </summary>
	public uint Token( string key ) => TokenOf( Text( key ) );

	public uint[] Tokens( string key ) => Array.ConvertAll( Texts( key ), TokenOf );

	public static uint TokenOf( string name ) => string.IsNullOrEmpty( name ) ? 0 : StringToken.FindOrCreate( name );

	public Vector3 Vector( string key ) => Floats( key ) is { Length: >= 3 } x ? new Vector3( x[0], x[1], x[2] ) : Vector3.Zero;
	public Rotation Rotation( string key ) => Floats( key ) is { Length: >= 4 } x ? new Rotation( x[0], x[1], x[2], x[3] ) : global::Rotation.Identity;

	/// <summary>
	/// Position, scale, then rotation.
	/// </summary>
	public static Transform TransformOf( object value )
	{
		var x = Array.ConvertAll( (object[])value, Convert.ToSingle );
		return new Transform( new Vector3( x[0], x[1], x[2] ), new Rotation( x[4], x[5], x[6], x[7] ), x[3] );
	}
}
