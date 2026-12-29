using System;
using System.Globalization;
using System.IO;

namespace Editor;

/// <summary>
/// Follows the log of a Rinten process, which has no console output to redirect.
/// </summary>
/// <param name="path">The log. A starting Rinten moves the previous run's aside and begins this one again.</param>
/// <param name="since">When the process started. Lines before it are the previous run's.</param>
internal sealed class RintenLog( string path, DateTime since )
{
	const string TimeFormat = "yyyy/MM/dd HH:mm:ss.ffff";

	long position;
	string firstLine;
	bool current;

	/// <summary>
	/// The messages written since the last read, without their time or logger.
	/// </summary>
	public List<string> Read()
	{
		var messages = new List<string>();

		try
		{
			using var stream = new FileStream( path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete );
			using var reader = new StreamReader( stream );

			// A different time on the first line is a new file, however long it has got since
			var first = reader.ReadLine();
			if ( first is null || first.Length < TimeFormat.Length ) return messages;

			first = first[..TimeFormat.Length];
			if ( first != firstLine || stream.Length < position )
			{
				firstLine = first;
				position = 0;
				current = false;
			}

			stream.Position = position;
			reader.DiscardBufferedData();

			// Leave a line that's still being written for next time
			var text = reader.ReadToEnd();
			var end = text.LastIndexOf( '\n' ) + 1;
			position += reader.CurrentEncoding.GetByteCount( text.AsSpan( 0, end ) );

			foreach ( var line in text[..end].Split( '\n', StringSplitOptions.RemoveEmptyEntries ) )
			{
				var message = Message( line.TrimEnd( '\r' ) );
				if ( current && !string.IsNullOrWhiteSpace( message ) ) messages.Add( message );
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			// Not written yet, or being moved aside
		}

		return messages;
	}

	/// <summary>
	/// "2026/12/28 19:15:00.0000	[Logger] message". A line without a time carries on the message before it.
	/// </summary>
	string Message( string line )
	{
		if ( line.Length <= TimeFormat.Length
			|| !DateTime.TryParseExact( line[..TimeFormat.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time ) )
			return line;

		current = time >= since;

		var message = line[TimeFormat.Length..].TrimStart();
		var logger = message.StartsWith( '[' ) ? message.IndexOf( "] ", StringComparison.Ordinal ) : -1;
		return logger < 0 ? message : message[(logger + 2)..].TrimEnd();
	}
}
