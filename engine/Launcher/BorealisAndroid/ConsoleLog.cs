using System.Text;

namespace BorealisAndroid;

/// <summary>
/// Hands on what's written to the console a line at a time. Borealis says there which shaders and materials it couldn't load.
/// </summary>
internal sealed class ConsoleLog( Action<string> log ) : TextWriter
{
	readonly StringBuilder line = new();

	public override Encoding Encoding => Encoding.UTF8;

	public override void Write( char value )
	{
		string text;
		lock ( line )
		{
			if ( value != '\n' )
			{
				if ( value != '\r' ) line.Append( value );
				return;
			}

			text = line.ToString();
			line.Clear();
		}

		log( text );
	}
}
