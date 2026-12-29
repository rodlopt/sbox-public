namespace BorealisAndroid;

/// <summary>
/// Logs the most memory the app has used and how many mappings it's in, which are limited too. Drivers can take a lot of
/// both for a moment while they compile.
/// </summary>
internal static class MemoryWatch
{
	static int started;

	public static void Start( Action<string> log )
	{
		if ( Interlocked.Exchange( ref started, 1 ) == 1 ) return;
		new Thread( () => Watch( log ) ) { IsBackground = true, Name = "Memory watch" }.Start();
	}

	static void Watch( Action<string> log )
	{
		var java = Java.Lang.Runtime.GetRuntime();
		var (most, mostMappings, logged) = (0, 0, 0);
		for ( int i = 1; ; i++ )
		{
			var resident = File.ReadLines( "/proc/self/status" ).First( x => x.StartsWith( "VmRSS" ) );
			var megabytes = int.Parse( new string( resident.Where( char.IsDigit ).ToArray() ) ) / 1024;
			most = Math.Max( most, megabytes );
			mostMappings = Math.Max( mostMappings, File.ReadLines( "/proc/self/maps" ).Count() );

			if ( i % 25 == 0 && most > logged )
			{
				logged = most;
				log( $"Memory: {most} MB in {mostMappings} mappings at most, {megabytes} MB now, {GC.GetTotalMemory( false ) >> 20} of it .NET's and {(java.TotalMemory() - java.FreeMemory()) >> 20} Java's" );
			}

			Thread.Sleep( 200 );
		}
	}
}
