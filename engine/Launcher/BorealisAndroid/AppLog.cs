using System.Text;

namespace BorealisAndroid;

/// <summary>
/// What the app has to say since it started, in logcat (tag Borealis) and files/borealis.txt. The file is also saved where a
/// PC can read it over USB, and the one of the run before it is kept as borealis-previous.txt.
/// </summary>
internal static class AppLog
{
	static readonly StringBuilder messages = new();
	static string[] paths;

	public static void Start( string files, string shared )
	{
		lock ( messages )
		{
			if ( paths is not null ) return;

			paths = [.. new[] { files, shared }.Where( x => x is not null ).Select( x => Path.Combine( x, "borealis.txt" ) )];
			foreach ( var path in paths )
			{
				Try( () =>
				{
					if ( File.Exists( path ) ) File.Move( path, Path.Combine( Path.GetDirectoryName( path ), "borealis-previous.txt" ), true );
				} );
			}
		}
	}

	public static void Write( string text )
	{
		Android.Util.Log.Info( "Borealis", text );
		lock ( messages )
		{
			messages.AppendLine( text );
			foreach ( var path in paths ?? [] ) Try( () => File.AppendAllText( path, text + "\n" ) );
		}
	}

	/// <summary>
	/// Everything so far.
	/// </summary>
	public static string Text
	{
		get
		{
			lock ( messages ) return messages.ToString();
		}
	}

	static void Try( Action write )
	{
		try
		{
			write();
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			// Only a copy, and logcat has it
		}
	}
}
