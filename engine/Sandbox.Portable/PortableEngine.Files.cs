using System.Runtime.InteropServices;
using System.Text;
using Borealis.Source2.Resources;
using Sandbox.Engine;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	static void InstallFiles()
	{
		NativeEngine.EngineGlue.__N.EngineGlue_ReadCompiledResourceFileJson = &ReadResourceJson;
		NativeEngine.EngineGlue.__N.EngineGlue_ReadCompiledResourceFileJsonFromFilesystem = &ReadResourceFileJson;
		NativeEngine.EngineGlue.__N.EngineGlue_ReadCompiledResourceFileBlock = (delegate* unmanaged< IntPtr, IntPtr, int, out int, IntPtr >)(delegate* unmanaged< IntPtr, IntPtr, int, int*, IntPtr >)&ReadResourceBlock;
		NativeEngine.EngineGlue.__N.EngineGlue_KeyValues3ToJson = &KeyValuesToJson;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_ResolvePackagePath = &ResolvePackagePath;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_LoadResourceInManifest = &NoManifest;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_DestroyResourceManifest = &HandleRelease;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_IsManifestLoaded = &Yes;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_HasPendingWork = &No;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_GetNumPendingStreamingRequests = &No;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_IsShuttingDown = &No;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_HandlesResource = &HandlesResource;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_UpdateSimple = &Nothing;
		NativeEngine.g_pResourceSystem.__N.g_pRsrcSystm_ResolvePathToGuid = (delegate* unmanaged< IntPtr, out Guid, int >)(delegate* unmanaged< IntPtr, Guid*, int >)&ResolvePathToGuid;
	}

	/// <summary>
	/// Read a compiled file of the content, or null.
	/// </summary>
	static byte[] ReadFile( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( !path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) path += "_c";
		var files = GlobalContext.Current.FileMount;
		if ( files is not null && files.FileExists( path ) ) return files.ReadAllBytes( path ).ToArray();
		return Graphics.BorealisVulkanContent?.TryRead( path[..^2] );
	}

	/// <summary>
	/// Paths are the same resource whatever their case, slashes and extension.
	/// </summary>
	static string Key( string path )
	{
		path = path.Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
		return path.EndsWith( "_c", StringComparison.Ordinal ) ? path[..^2] : path;
	}

	/// <summary>
	/// A game resource is its JSON in the DATA block.
	/// </summary>
	static string JsonOf( byte[] file )
	{
		var text = Encoding.UTF8.GetString( ResourceFile.Read( file ).Block( "DATA" ) ).TrimEnd( '\0' );
		return text.TrimStart().StartsWith( '{' ) ? text : null;
	}

	[UnmanagedCallersOnly]
	static InteropData ReadResourceJson( InteropData data )
	{
		var bytes = data.TakeArray<byte>();
		return Text.To( Try( () => JsonOf( bytes ), null, "Reading a resource" ) );
	}

	[UnmanagedCallersOnly]
	static InteropData ReadResourceFileJson( IntPtr path )
	{
		var name = Text.From( path );
		return Text.To( Try( () => ReadFile( name ) is { } file ? JsonOf( file ) : null, null, $"Reading {name}" ) );
	}

	[UnmanagedCallersOnly]
	static IntPtr ReadResourceBlock( IntPtr block, IntPtr data, int size, int* length )
	{
		*length = 0;
		var name = Text.From( block );
		var (start, count) = Try( () =>
		{
			// Names have four letters in files. The engine can ask with more, like DBLOB
			var found = FindBlock( new ReadOnlySpan<byte>( (void*)data, size ), Encoding.ASCII.GetBytes( name )[..Math.Min( name.Length, 4 )] );
			return (found.Offset, found.Size);
		}, (0, 0), $"Reading block {name}" );
		if ( count <= 0 ) return IntPtr.Zero;
		*length = count;
		return data + start;
	}

	// ResourceFile's own throws when there's no such block, and most files the engine asks about have none
	static (int Offset, int Size) FindBlock( ReadOnlySpan<byte> data, ReadOnlySpan<byte> block )
	{
		var header = ResourceFile.ReadHeader( data );
		for ( var i = 0; i < header.Count; i++ )
		{
			var (entry, offset, size) = ResourceFile.ReadEntry( data, header.Table, i );
			if ( data.Slice( entry, 4 ).SequenceEqual( block ) ) return (offset, size);
		}

		return default;
	}

	/// <summary>
	/// Whether it's one of Source 2's own formats, which all start with a v, not a game resource.
	/// </summary>
	[UnmanagedCallersOnly]
	static int HandlesResource( IntPtr path )
	{
		var extension = Path.GetExtension( Key( Text.From( path ) ?? "" ) );
		return extension.StartsWith( ".v", StringComparison.Ordinal ) ? 1 : 0;
	}

	[UnmanagedCallersOnly] static InteropData ResolvePackagePath( Guid guid, IntPtr path ) => Text.To( Text.From( path ) );
	[UnmanagedCallersOnly] static IntPtr NoManifest( IntPtr path ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static int Yes( IntPtr self ) => 1;

	/// <summary>
	/// The GUID a compiled file carries.
	/// </summary>
	[UnmanagedCallersOnly]
	static int ResolvePathToGuid( IntPtr path, Guid* guid )
	{
		var name = Text.From( path );
		*guid = Try( () => ReadFile( name ) is { } file ? ResourceSystem.ReadEmbeddedGuid( file ) : null, null, $"Reading {name}" ) ?? Guid.Empty;
		return *guid == Guid.Empty ? 0 : 1;
	}
	[UnmanagedCallersOnly] static InteropData KeyValuesToJson( IntPtr self ) => Text.To( Handle.Get<string>( self ) );
}
