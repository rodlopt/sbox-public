namespace BorealisAndroid;

/// <summary>
/// How fast the CPU and GPU run at the moment, where the system lets apps read it. Headsets hold both back for apps that
/// aren't VR.
/// </summary>
internal static class DeviceClocks
{
	const string Gpu = "/sys/class/kgsl/kgsl-3d0", Cpu = "/sys/devices/system/cpu";

	public static string Describe()
	{
		var lines = new List<string>();
		Add( lines, "GPU clock", $"{Gpu}/gpuclk", 1e6, $"{Gpu}/max_gpuclk" );
		for ( int i = 0; i < Environment.ProcessorCount; i++ ) Add( lines, $"CPU {i}", $"{Cpu}/cpu{i}/cpufreq/scaling_cur_freq", 1e3, $"{Cpu}/cpu{i}/cpufreq/cpuinfo_max_freq" );
		return lines.Count == 0 ? "The clocks can't be read" : string.Join( "\n", lines );
	}

	static void Add( List<string> lines, string name, string now, double scale, string most )
	{
		if ( Read( now ) is not { } value ) return;
		lines.Add( $"{name}: {value / scale:0} MHz{(Read( most ) is { } max ? $" of {max / scale:0}" : "")}" );
	}

	static double? Read( string path )
	{
		try
		{
			return double.TryParse( File.ReadAllText( path ), out var value ) ? value : null;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return null;
		}
	}
}
