using System.Globalization;

namespace Sandbox.Portable.Animation;

/// <summary>
/// Reads KeyValues3 text, which models have some of their settings in, into the same tables compiled files read as.
/// </summary>
internal ref struct TextValues
{
	readonly ReadOnlySpan<char> text;
	int at;

	TextValues( string text ) => this.text = text;

	public static Data Read( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return default;
		var reader = new TextValues( text );
		return new Data( reader.Value() as Dictionary<string, object> );
	}

	/// <summary>
	/// To the next character that isn't space, a comma or a comment. 0 at the end.
	/// </summary>
	char Next()
	{
		while ( at < text.Length )
		{
			var rest = text[at..];
			var skip = rest.StartsWith( "<!--" ) ? After( rest, "-->" ) : rest.StartsWith( "/*" ) ? After( rest, "*/" ) : rest.StartsWith( "//" ) ? After( rest, "\n" )
				: char.IsWhiteSpace( rest[0] ) || rest[0] is ',' or '=' ? 1 : 0;
			if ( skip == 0 ) return rest[0];
			at += skip;
		}

		return '\0';
	}

	static int After( ReadOnlySpan<char> rest, string end ) => rest.IndexOf( end ) is >= 0 and var found ? found + end.Length : rest.Length;

	object Value()
	{
		switch ( Next() )
		{
			case '\0':
				return null;
			case '{':
				at++;
				var table = new Dictionary<string, object>();
				while ( Next() is not ('}' or '\0') )
				{
					var key = Word();
					table[key] = Value();
				}

				at++;
				return table;
			case '[':
				at++;
				var list = new List<object>();
				while ( Next() is not (']' or '\0') ) list.Add( Value() );
				at++;
				return list.ToArray();
			case '"':
				return Word();
			default:
				var word = Word();
				return word switch
				{
					"true" => true,
					"false" => false,
					"null" => null,
					_ when long.TryParse( word, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole ) => whole,
					_ when double.TryParse( word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number ) => number,
					// resource:"path" and the like
					_ when word.EndsWith( ':' ) => Value(),
					_ => word,
				};
		}
	}

	/// <summary>
	/// A name, a number, or what's between quotes.
	/// </summary>
	string Word()
	{
		if ( Next() == '"' )
		{
			if ( text[at..].StartsWith( "\"\"\"" ) )
			{
				var start = at + 3;
				at = start + After( text[start..], "\"\"\"" );
				return text[start..Math.Max( start, at - 3 )].Trim( "\r\n" ).ToString();
			}

			var word = new System.Text.StringBuilder();
			for ( at++; at < text.Length && text[at] != '"'; at++ )
			{
				if ( text[at] == '\\' && at + 1 < text.Length ) at++;
				word.Append( text[at] );
			}

			at++;
			return word.ToString();
		}

		var from = at;
		while ( at < text.Length && !char.IsWhiteSpace( text[at] ) && text[at] is not (',' or '=' or '{' or '}' or '[' or ']' or '"') ) at++;

		// Something that can't be read is skipped, for it to end
		if ( at == from ) at++;
		return text[from..Math.Min( at, text.Length )].ToString();
	}
}
