namespace BorealisAndroid;

/// <summary>
/// What the graphics driver writes to Android's log, where it says why it failed. An app can read its own part of it.
/// </summary>
internal static class DriverLog
{
	/// <summary>
	/// The last lines that this app's own code didn't write, or null if there are none.
	/// </summary>
	public static string Read()
	{
		try
		{
			using var process = Java.Lang.Runtime.GetRuntime().Exec( ["logcat", "-d", "-v", "brief", "-t", "600"] );
			using var reader = new StreamReader( process.InputStream );
			var lines = reader.ReadToEnd().Split( '\n' ).Select( x => x.TrimEnd() ).Where( x => x.Length > 2 && x[1] == '/' && !x.Contains( "/Borealis" ) );
			var text = string.Join( "\n", lines.TakeLast( 80 ) );
			return text.Length > 0 ? text : null;
		}
		catch ( Exception e )
		{
			return $"Couldn't read the log: {e.Message}";
		}
	}
}
