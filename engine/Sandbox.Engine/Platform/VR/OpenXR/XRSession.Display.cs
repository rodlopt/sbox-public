namespace Facepunch.XR;

/// <summary>
/// How fast the headset's display and chip run.
/// </summary>
internal sealed unsafe partial class XRSession
{
	const int DomainCpu = 1, DomainGpu = 2;
	const int SustainedHigh = 50;

	/// <summary>
	/// Ask for a display rate if the headset has it, and for clocks it can hold. Returns what came of it.
	/// </summary>
	public string RequestSpeed( float refreshRate )
	{
		var text = "";
		var enumerate = (delegate* unmanaged< nint, uint, uint*, float*, XrResult >)instance.GetProc( "xrEnumerateDisplayRefreshRatesFB" );
		var request = (delegate* unmanaged< nint, float, XrResult >)instance.GetProc( "xrRequestDisplayRefreshRateFB" );
		uint count = 0;
		if ( enumerate == null || request == null || enumerate( handle, 0, &count, null ) < 0 || count == 0 )
		{
			text += "the display's rate can't be chosen";
		}
		else
		{
			var rates = new float[count];
			fixed ( float* p = rates ) enumerate( handle, count, &count, p );
			text += $"display rates {string.Join( ", ", rates )}";
			if ( rates.Contains( refreshRate ) ) text += $", asked for {refreshRate}: {request( handle, refreshRate )}";
		}

		var setLevel = (delegate* unmanaged< nint, int, int, XrResult >)instance.GetProc( "xrPerfSettingsSetPerformanceLevelEXT" );
		if ( setLevel == null ) return $"{text}; clocks can't be asked for";
		return $"{text}; high clocks: CPU {setLevel( handle, DomainCpu, SustainedHigh )}, GPU {setLevel( handle, DomainGpu, SustainedHigh )}";
	}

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
