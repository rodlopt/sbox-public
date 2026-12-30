namespace Facepunch.XR;

/// <summary>
/// How fast the headset's display and chip run.
/// </summary>
internal sealed unsafe partial class XRSession
{
	const int DomainCpu = 1, DomainGpu = 2;
	const int SustainedHigh = 50;
	const int ApplicationMain = 1, RendererMain = 3;

	/// <summary>
	/// The rates the display can be asked to run at, slowest first; none if it can't be asked.
	/// </summary>
	public float[] RefreshRates { get; private set; } = [];

	void ReadRefreshRates()
	{
		var enumerate = (delegate* unmanaged< nint, uint, uint*, float*, XrResult >)instance.GetProc( "xrEnumerateDisplayRefreshRatesFB" );
		uint count = 0;
		if ( enumerate == null || enumerate( handle, 0, &count, null ) < 0 || count == 0 ) return;

		var rates = new float[count];
		fixed ( float* p = rates )
		{
			if ( enumerate( handle, count, &count, p ) < 0 ) return;
		}

		RefreshRates = rates.Order().ToArray();
	}

	/// <summary>
	/// Ask for one of <see cref="RefreshRates"/>.
	/// </summary>
	public bool RequestRefreshRate( float rate )
	{
		var request = (delegate* unmanaged< nint, float, XrResult >)instance.GetProc( "xrRequestDisplayRefreshRateFB" );
		return request != null && RefreshRates.Contains( rate ) && request( handle, rate ) >= 0;
	}

	/// <summary>
	/// Ask for a display rate if the headset has it, and for clocks it can hold. Returns what came of it.
	/// </summary>
	public string RequestSpeed( float refreshRate )
	{
		ReadRefreshRates();
		var text = RefreshRates.Length == 0 ? "the display's rate can't be chosen"
			: $"display rates {string.Join( ", ", RefreshRates )}, {refreshRate} {(RequestRefreshRate( refreshRate ) ? "asked for" : "refused")}";

		var setLevel = (delegate* unmanaged< nint, int, int, XrResult >)instance.GetProc( "xrPerfSettingsSetPerformanceLevelEXT" );
		if ( setLevel == null ) return $"{text}; clocks can't be asked for";
		return $"{text}; high clocks: CPU {setLevel( handle, DomainCpu, SustainedHigh )}, GPU {setLevel( handle, DomainGpu, SustainedHigh )}";
	}

	/// <summary>
	/// Tell Android's scheduler that this thread is the one that draws, or the one that runs the game, and shouldn't wait for others
	/// or for a slow core. Returns what came of it.
	/// </summary>
	public string RequestThread( bool draws )
	{
		if ( !OperatingSystem.IsAndroid() ) return "not on Android";
		var set = (delegate* unmanaged< nint, int, uint, XrResult >)instance.GetProc( "xrSetAndroidApplicationThreadKHR" );
		return set == null ? "can't be asked for" : $"{set( handle, draws ? RendererMain : ApplicationMain, (uint)gettid() )}";
	}

	[System.Runtime.InteropServices.DllImport( "libc" )]
	static extern int gettid();

	/// <summary>
	/// The rate the display runs at now, or 0 if it doesn't say.
	/// </summary>
	public float RefreshRate
	{
		get
		{
			var get = (delegate* unmanaged< nint, float*, XrResult >)instance.GetProc( "xrGetDisplayRefreshRateFB" );
			float rate = 0;
			return get != null && get( handle, &rate ) >= 0 ? rate : 0;
		}
	}
}
