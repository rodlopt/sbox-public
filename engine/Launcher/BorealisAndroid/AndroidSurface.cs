using Borealis.Vulkan;
using System.Runtime.InteropServices;

namespace BorealisAndroid;

/// <summary>
/// An Android surface as a window Borealis.Vulkan can present to.
/// </summary>
internal sealed unsafe partial class AndroidSurface : IDisposable
{
	/// <summary>
	/// The instance extensions it needs.
	/// </summary>
	public static readonly string[] InstanceExtensions = ["VK_KHR_surface", "VK_KHR_android_surface"];

	[StructLayout( LayoutKind.Sequential )]
	struct VkAndroidSurfaceCreateInfoKHR
	{
		public int sType;
		public void* pNext;
		public uint flags;
		public nint window;
	}

	[LibraryImport( "android" )]
	private static partial nint ANativeWindow_fromSurface( nint env, nint surface );

	[LibraryImport( "android" )]
	private static partial void ANativeWindow_release( nint window );

	[LibraryImport( "vulkan", StringMarshalling = StringMarshalling.Utf8 )]
	private static partial nint vkGetInstanceProcAddr( nint instance, string name );

	nint window;

	public AndroidSurface( Android.Views.Surface surface )
	{
		window = ANativeWindow_fromSurface( Android.Runtime.JNIEnv.Handle, surface.Handle );
		if ( window == 0 ) throw new InvalidOperationException( "The surface has no window" );
	}

	public SurfaceSource Source => SurfaceSource.Custom( Create );

	ulong Create( nint instance )
	{
		var create = (delegate* unmanaged< nint, VkAndroidSurfaceCreateInfoKHR*, void*, ulong*, int >)vkGetInstanceProcAddr( instance, "vkCreateAndroidSurfaceKHR" );
		if ( create == null ) return 0;

		var info = new VkAndroidSurfaceCreateInfoKHR { sType = 1000008000, window = window };
		ulong surface = 0;
		return create( instance, &info, null, &surface ) == 0 ? surface : 0;
	}

	public void Dispose()
	{
		if ( window != 0 ) ANativeWindow_release( window );
		window = 0;
	}
}
