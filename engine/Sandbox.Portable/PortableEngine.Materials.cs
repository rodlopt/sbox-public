using System.Runtime.InteropServices;
using Borealis.Source2.Materials;

namespace Sandbox.Portable;

/// <summary>
/// A loaded material: its file, and what was set on it since.
/// </summary>
internal sealed class PortableMaterial
{
	public string Name { get; init; }
	public MaterialFile File { get; init; }
	public Dictionary<string, Vector4> Vectors { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, string> Strings { get; } = new( StringComparer.OrdinalIgnoreCase );

	public PortableMaterial Copy( string name )
	{
		var copy = new PortableMaterial { Name = name, File = File };
		foreach ( var (key, value) in Vectors ) copy.Vectors[key] = value;
		foreach ( var (key, value) in Strings ) copy.Strings[key] = value;
		return copy;
	}

	public Vector4? Vector( string name )
	{
		if ( Vectors.TryGetValue( name, out var set ) ) return set;
		if ( File is null ) return null;
		if ( File.Vectors.TryGetValue( name, out var v ) || File.VectorAttributes.TryGetValue( name, out v ) )
			return new Vector4( v.ElementAtOrDefault( 0 ), v.ElementAtOrDefault( 1 ), v.ElementAtOrDefault( 2 ), v.ElementAtOrDefault( 3 ) );
		return Number( name ) is { } number ? new Vector4( number, 0, 0, 0 ) : null;
	}

	public float? Number( string name )
	{
		if ( File is null ) return null;
		if ( File.Floats.TryGetValue( name, out var f ) || File.FloatAttributes.TryGetValue( name, out f ) ) return f;
		return File.Ints.TryGetValue( name, out var i ) || File.IntAttributes.TryGetValue( name, out i ) ? i : null;
	}

	public string String( string name ) => Strings.TryGetValue( name, out var set ) ? set
		: File is not null && File.StringAttributes.TryGetValue( name, out var value ) ? value : null;

	/// <summary>
	/// The file of a texture parameter, or of the first one for an empty name.
	/// </summary>
	public string Texture( string name )
	{
		if ( File is null ) return null;
		if ( string.IsNullOrEmpty( name ) ) return File.Textures.Values.FirstOrDefault();
		return File.Textures.TryGetValue( name, out var path ) || File.TextureAttributes.TryGetValue( name, out path )
			|| File.Textures.TryGetValue( $"g_t{name}", out path ) ? path : null;
	}
}

static unsafe partial class PortableEngine
{
	static readonly Dictionary<string, IntPtr> materials = new();
	static int copies;

	static void InstallMaterials()
	{
		NativeGlue.Resources.__N.Glue_Resources_GetMaterial = &GetMaterial;
		NativeEngine.MaterialSystem2.__N.g_pMtrlSystm2_CreateRawMaterial = &CreateMaterial;
		NativeEngine.MaterialSystem2.__N.g_pMtrlSystm2_CreateProceduralMaterialCopy = &CopyMaterial;

		NativeEngine.IMaterial.__N.IMaterial2_GetName = &MaterialName;
		NativeEngine.IMaterial.__N.IMaterial2_GetRenderAttributes = &MaterialAttributes;
		NativeEngine.IMaterial.__N.IMaterial2_GetBoolAttributeOrDefault = &MaterialInt;
		NativeEngine.IMaterial.__N.IMaterial2_GetIntAttributeOrDefault = &MaterialInt;
		NativeEngine.IMaterial.__N.IMaterial2_GetFloatAttributeOrDefault = &MaterialFloat;
		NativeEngine.IMaterial.__N.IMaterial2_GetStringAttribute = &MaterialStringAttribute;
		NativeEngine.IMaterial.__N.IMaterial2_HasParam = &MaterialHas;
		NativeEngine.IMaterial.__N.IMaterial2_Set = &MaterialSetString;
		NativeEngine.IMaterial.__N.IMaterial2_Set_1 = &MaterialSetVector;
		NativeEngine.IMaterial.__N.IMaterial2_GetString = &MaterialGetString;
		NativeEngine.IMaterial.__N.IMaterial2_GetVector4 = &MaterialGetVector;
		NativeEngine.IMaterial.__N.IMaterial2_SetEdited = &MaterialSetEdited;
		NativeEngine.IMaterial.__N.IMaterial2_ReloadStaticCombos = &MaterialReload;
		NativeEngine.IMaterial.__N.IMaterial2_GetPhysicsSurfaceProperties = &MaterialSurface;
	}

	/// <summary>
	/// The material's handle, with a reference for whoever asked.
	/// </summary>
	internal static IntPtr Material( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return IntPtr.Zero;

		var key = Key( path );
		lock ( materials )
		{
			if ( materials.TryGetValue( key, out var known ) && Handle.TryCopy( known ) ) return known;

			var file = Try( () => ReadFile( key ) is { } data ? MaterialFile.Read( data ) : null, null, $"Reading {key}" );
			if ( file is null ) Warn( $"There's no material {key}" );
			return materials[key] = Handle.Make( new PortableMaterial { Name = key, File = file }, file is null );
		}
	}

	[UnmanagedCallersOnly] static IntPtr GetMaterial( IntPtr name, Guid guid ) => Material( Text.From( name ) );
	[UnmanagedCallersOnly] static IntPtr CreateMaterial( IntPtr name, IntPtr shader, int anonymous ) => Handle.Make( new PortableMaterial { Name = Text.From( name ) } );

	[UnmanagedCallersOnly]
	static IntPtr CopyMaterial( IntPtr source, int crc, int clone )
	{
		var from = Handle.Get<PortableMaterial>( source );
		return from is null ? IntPtr.Zero : Handle.Make( from.Copy( $"{from.Name}_{Interlocked.Increment( ref copies )}" ) );
	}

	static string Spelling( StringToken token ) => StringToken.GetValue( token.Value ) ?? "";

	[UnmanagedCallersOnly] static InteropData MaterialName( IntPtr self ) => Text.To( Handle.Get<PortableMaterial>( self ).Name );
	[UnmanagedCallersOnly] static IntPtr MaterialAttributes( IntPtr self ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static int MaterialInt( IntPtr self, StringToken name, int otherwise ) => Handle.Get<PortableMaterial>( self ).Number( Spelling( name ) ) is { } value ? (int)value : otherwise;
	[UnmanagedCallersOnly] static float MaterialFloat( IntPtr self, StringToken name, float otherwise ) => Handle.Get<PortableMaterial>( self ).Number( Spelling( name ) ) ?? otherwise;
	[UnmanagedCallersOnly] static InteropData MaterialStringAttribute( IntPtr self, StringToken name ) => Text.To( Handle.Get<PortableMaterial>( self ).String( Spelling( name ) ) );
	[UnmanagedCallersOnly] static void MaterialSetString( IntPtr self, IntPtr name, IntPtr value ) => Handle.Get<PortableMaterial>( self ).Strings[Text.From( name )] = Text.From( value );
	[UnmanagedCallersOnly] static void MaterialSetVector( IntPtr self, IntPtr name, Vector4* value ) => Handle.Get<PortableMaterial>( self ).Vectors[Text.From( name )] = *value;
	[UnmanagedCallersOnly] static InteropData MaterialGetString( IntPtr self, IntPtr name, IntPtr otherwise ) => Text.To( Handle.Get<PortableMaterial>( self ).String( Text.From( name ) ) ?? Text.From( otherwise ) );
	[UnmanagedCallersOnly] static Vector4 MaterialGetVector( IntPtr self, IntPtr name ) => Handle.Get<PortableMaterial>( self ).Vector( Text.From( name ) ) ?? default;
	[UnmanagedCallersOnly] static void MaterialSetEdited( IntPtr self, int edited ) { }
	[UnmanagedCallersOnly] static void MaterialReload( IntPtr self ) { }
	[UnmanagedCallersOnly] static int MaterialSurface( IntPtr self ) => -1;

	[UnmanagedCallersOnly]
	static int MaterialHas( IntPtr self, IntPtr name )
	{
		var (material, param) = (Handle.Get<PortableMaterial>( self ), Text.From( name ));
		return material.Vector( param ) is not null || material.Texture( param ) is not null || material.String( param ) is not null ? 1 : 0;
	}
}
