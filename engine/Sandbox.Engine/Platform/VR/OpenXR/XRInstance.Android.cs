using static Facepunch.XR.OpenXR;

namespace Facepunch.XR;

/// <summary>
/// Android's loader finds the headset's runtime through the app, so it's handed over before anything else is asked of it.
/// </summary>
internal sealed unsafe partial class XRInstance
{
	/// <summary>
	/// The JavaVM and a global reference to the activity in the headset. Both are needed before <see cref="Create"/> on
	/// Android, and the activity until the instance is disposed.
	/// </summary>
	public static nint AndroidVirtualMachine { get; set; }
	public static nint AndroidActivity { get; set; }

	static bool InitializeLoader()
	{
		nint function = 0;
		if ( !Check( xrGetInstanceProcAddr( 0, "xrInitializeLoaderKHR", &function ), "The OpenXR loader can't be set up" ) || function == 0 )
			return false;

		var info = new XrLoaderInitInfoAndroidKHR { applicationVM = AndroidVirtualMachine, applicationContext = AndroidActivity };
		return Check( ((delegate* unmanaged< XrLoaderInitInfoAndroidKHR*, XrResult >)function)( &info ), "Failed to set up the OpenXR loader" );
	}
}
