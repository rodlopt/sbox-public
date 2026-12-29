using System.Runtime.InteropServices;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	const int NoTexture = 0, Loaded = 1, Missing = 2;

	static void InstallTextures()
	{
		NativeGlue.Resources.__N.Glue_Resources_LoadTexture = (delegate* unmanaged< IntPtr, Guid, out Guid, out int, InteropData >)(delegate* unmanaged< IntPtr, Guid, Guid*, int*, InteropData >)&LoadTexture;
		NativeGlue.Resources.__N.Glue_Resources_GetMaterialTexture = (delegate* unmanaged< IntPtr, IntPtr, out Guid, out int, out long, InteropData >)(delegate* unmanaged< IntPtr, IntPtr, Guid*, int*, long*, InteropData >)&MaterialTexture;
		NativeGlue.Resources.__N.Glue_Resources_GetMaterialTextureName = &MaterialTextureName;
		NativeGlue.Resources.__N.Glue_Resources_IsTextureWebStreamingActive = &No;
		NativeGlue.Resources.__N.Glue_Resources_HasTextureWebStreamingRequests = &No;
		NativeGlue.Resources.__N.Glue_Resources_CancelTextureWebStreamingPrefetch = &No;
		NativeGlue.Resources.__N.Glue_Resources_SetTextureWebStreamingState = &IgnoreStreaming;

		NativeEngine.RenderTools.__N.RenderTools_GetWorldWind = &NoWind;
		NativeEngine.RenderTools.__N.RenderTools_GetTextureLodScale = &TextureLodScale;
	}

	[UnmanagedCallersOnly] static int No() => 0;
	// What engine2 answers with its convars as they come. Textures whose size on screen isn't known load twice as sharp
	[UnmanagedCallersOnly] static float TextureLodScale( int fallback ) => fallback != 0 ? 2 : 1;

	// engine2 reads it from its r_world_wind settings, which aren't here
	[UnmanagedCallersOnly] static void NoWind( IntPtr strengthAndFrequencies, IntPtr direction ) => (*(Vector4*)strengthAndFrequencies, *(Vector4*)direction) = (default, new Vector4( 1, 0, 0, 0 ));
	[UnmanagedCallersOnly] static void IgnoreStreaming( int paused, int bytesPerSecond ) { }

	// The renderer reads the file itself. The engine only wants to know that there is one.
	[UnmanagedCallersOnly]
	static InteropData LoadTexture( IntPtr path, Guid guid, Guid* found, int* state )
	{
		var name = Key( Text.From( path ) ?? "" );
		var exists = Try( () => ReadFile( name ) is not null, false, $"Reading {name}" );
		(*found, *state) = (guid, exists ? Loaded : Missing);
		return Text.To( name );
	}

	[UnmanagedCallersOnly]
	static InteropData MaterialTexture( IntPtr self, IntPtr param, Guid* guid, int* state, long* id )
	{
		var path = Handle.Get<PortableMaterial>( self )?.Texture( Text.From( param ) );
		(*guid, *state, *id) = (default, path is null ? NoTexture : Loaded, 0);
		return Text.To( path );
	}

	[UnmanagedCallersOnly]
	static int MaterialTextureName( IntPtr self, IntPtr param, IntPtr buffer, int capacity )
	{
		var path = Handle.Get<PortableMaterial>( self )?.Texture( Text.From( param ) );
		if ( path is null ) return -1;
		var name = System.Text.Encoding.UTF8.GetBytes( path );
		if ( name.Length <= capacity ) name.CopyTo( new Span<byte>( (void*)buffer, capacity ) );
		return name.Length;
	}
}
