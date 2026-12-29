using Android.App;
using System.Text;

namespace BorealisAndroid;

/// <summary>
/// Why the app ended the last times it did, which it can't write down itself when its driver crashes.
/// </summary>
internal static class LastExit
{
	/// <summary>
	/// Null on systems that don't keep it, before Android 11.
	/// </summary>
	public static string Describe()
	{
		if ( !OperatingSystem.IsAndroidVersionAtLeast( 30 ) ) return null;

		try
		{
			var context = Android.App.Application.Context;
			var manager = (ActivityManager)context.GetSystemService( Android.Content.Context.ActivityService );
			var text = new StringBuilder();
			foreach ( var exit in manager.GetHistoricalProcessExitReasons( context.PackageName, 0, 3 ) )
			{
				text.AppendLine( $"{DateTimeOffset.FromUnixTimeMilliseconds( exit.Timestamp ).LocalDateTime:HH:mm:ss}: {(ApplicationExitInfoReason)exit.Reason}, status {exit.Status}, {exit.Description}, {exit.Pss / 1024} MB" );
				if ( (ApplicationExitInfoReason)exit.Reason is not (ApplicationExitInfoReason.CrashNative or ApplicationExitInfoReason.Anr or ApplicationExitInfoReason.Signaled) ) continue;

				using var trace = exit.TraceInputStream;
				if ( trace is not null ) text.AppendLine( Readable( trace ) );
			}

			return text.Length > 0 ? text.ToString() : null;
		}
		catch ( Exception e )
		{
			return $"Couldn't read why the app ended last: {e.Message}";
		}
	}

	/// <summary>
	/// A crash's trace is a binary message with the names of libraries and functions in it.
	/// </summary>
	static string Readable( Stream trace )
	{
		using var copy = new MemoryStream();
		trace.CopyTo( copy );
		var words = new List<string>();
		var word = new StringBuilder();
		foreach ( var x in copy.ToArray() )
		{
			if ( x is >= 32 and < 127 )
			{
				word.Append( (char)x );
				continue;
			}

			if ( word.Length > 5 ) words.Add( word.ToString() );
			word.Clear();
		}

		return string.Join( " | ", words.Take( 160 ) );
	}
}
