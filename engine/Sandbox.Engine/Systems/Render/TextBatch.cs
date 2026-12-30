using TextObject = Sandbox.TextRenderer.TextSceneObject;

namespace Sandbox.Rendering;

/// <summary>
/// Draws the texts of <see cref="TextRenderer"/> for the GPU of a headset. Elsewhere each is a draw of its own that works out in
/// every pixel which letters' outlines it's in. Here a text that stays the same is drawn into a texture once, and those that
/// follow each other are one draw (Launcher/BorealisAndroid/Shaders/ui_text_batch.shader).
/// </summary>
internal static class TextBatch
{
	const string ShaderPath = "shaders/ui/ui_text_batch.shader";

	/// <summary>
	/// Pixels of a texture for each inch in the world: what a Quest 2 shows of something an arm and a half away.
	/// </summary>
	const float PixelsPerInch = 24;

	/// <summary>
	/// The longest side of a text's texture, and the most pixels it has.
	/// </summary>
	const float LargestSide = 2048, LargestArea = 1024 * 1024;

	/// <summary>
	/// Seconds a text that changed has to stay the same: a texture for each number a clock shows takes longer than its outlines.
	/// </summary>
	const double SettleTime = 0.5;

	/// <summary>
	/// How many a frame are drawn into textures while there's something to see.
	/// </summary>
	const int PerFrame = 4;

	static readonly float[] Details = [0.25f, 0.5f, 1, 1.5f, 2, 3, 4];

	/// <summary>
	/// A text object's texture, and what it's of. Only <see cref="Update"/> changes the texture, as nothing is drawn meanwhile.
	/// </summary>
	internal sealed class Prepared
	{
		public int Of;
		public bool Stale;
		public Texture Texture;
		public Vector2 TextureCoordinates;
		public Rect Rect;
		public bool Waits;
		public double ChangedAt = double.MinValue;
	}

	static readonly List<TextObject> waiting = new();
	static Vertex[] vertices = new Vertex[6 * 64];
	static Material material;
	static bool? available;

	/// <summary>
	/// Draw texts like this at all. Only with the shader, which is made for headsets.
	/// </summary>
	public static bool Enabled => MobileRendering.Enabled && (available ??= FileSystem.Mounted?.FileExists( $"{ShaderPath}_c" ) ?? false);

	/// <summary>
	/// The object's text, its look or its size may have changed. <paramref name="block"/> is null when there's nothing to see.
	/// </summary>
	public static void Changed( TextObject text, TextRendering.TextBlock block )
	{
		var prepared = text.Prepared ??= new();
		var of = block is null ? 0 : HashCode.Combine( text.TextScope, text.TextFlags, DetailOf( text, block ) );
		if ( prepared.Of == of ) return;

		if ( prepared.Of != 0 ) prepared.ChangedAt = RealTime.NowDouble;
		(prepared.Of, prepared.Stale) = (of, true);
		if ( prepared.Waits ) return;
		prepared.Waits = true;
		waiting.Add( text );
	}

	/// <summary>
	/// Draw what's new into textures, outside of a frame and while no other thread draws one. All of it at once when nothing is
	/// seen of the scene yet.
	/// </summary>
	public static void Update( bool all )
	{
		if ( waiting.Count == 0 ) return;

		// Can't be made while something is drawn
		material ??= Material.FromShader( ShaderPath );
		var left = all ? int.MaxValue : PerFrame;
		var kept = 0;
		for ( int i = 0; i < waiting.Count; i++ )
		{
			var text = waiting[i];
			if ( !text.IsValid() ) continue;

			var prepared = text.Prepared;
			if ( prepared.Stale ) (prepared.Texture, prepared.Stale) = (null, false);
			if ( left <= 0 || prepared.ChangedAt + SettleTime > RealTime.NowDouble )
			{
				waiting[kept++] = text;
				continue;
			}

			prepared.Waits = false;
			if ( string.IsNullOrWhiteSpace( text.TextScope.Text ) || text.TextScope.IsHdr ) continue;
			Prepare( text, prepared );
			left--;
		}

		waiting.RemoveRange( kept, waiting.Count - kept );
	}

	static void Prepare( TextObject text, Prepared prepared )
	{
		if ( TextRendering.GetOrCreateTextBlock( text.TextScope, text.TextFlags ) is not { IsEmpty: false } block ) return;

		var detail = DetailOf( text, block );
		var sharp = TextRendering.GetOrCreateTextBlock( Scaled( text.TextScope, detail ), text.TextFlags );
		sharp.MakeReady();
		if ( sharp.Texture is not { IsValid: true } texture ) return;

		// The place it has without a texture. Its size is of whole pixels, which the texture's are smaller than
		prepared.Rect = new Rect( 0 ).Align( block.Size, text.TextFlags ).Floor();
		prepared.TextureCoordinates = block.Size * detail / sharp.Size;
		prepared.Texture = texture;
	}

	static float DetailOf( TextObject text, TextRendering.TextBlock block )
	{
		var wanted = text.Transform.Scale.y * PixelsPerInch;
		var detail = Details[^1];
		foreach ( var other in Details )
		{
			if ( other < wanted ) continue;
			detail = other;
			break;
		}

		return MathF.Min( detail, MathF.Min( LargestSide / MathF.Max( block.Size.x, block.Size.y ), MathF.Sqrt( LargestArea / (block.Size.x * block.Size.y) ) ) );
	}

	static TextRendering.Scope Scaled( TextRendering.Scope scope, float by )
	{
		scope.FontSize *= by;
		scope.LetterSpacing *= by;
		scope.WordSpacing *= by;
		scope.Outline.Size *= by;
		scope.OutlineUnder.Size *= by;
		scope.Shadow.Size *= by;
		scope.Shadow.Offset *= by;
		scope.ShadowUnder.Size *= by;
		scope.ShadowUnder.Offset *= by;
		return scope;
	}

	/// <summary>
	/// Whether it has a texture of what it says now.
	/// </summary>
	public static bool Draws( SceneCustomObject source ) => source is TextObject { Prepared.Texture.IsValid: true, IsGameDrawn: false };

	/// <summary>
	/// Whether <paramref name="other"/> can be in the draw of <paramref name="first"/>.
	/// </summary>
	public static bool Together( SceneCustomObject first, SceneCustomObject other )
		=> Draws( other ) && first is TextObject a && other is TextObject b && a.BlendMode == b.BlendMode && a.FogStrength == b.FogStrength;

	static int count;

	/// <summary>
	/// Add a text to the next <see cref="Draw"/>, as the view that's being drawn sees it.
	/// </summary>
	public static void Add( SceneCustomObject source, in Transform transform )
	{
		var text = (TextObject)source;
		if ( !text.GetPanelMatrix( transform.Position, out var panel ) ) return;

		var (at, rect, uv) = (transform, text.Prepared.Rect, text.Prepared.TextureCoordinates);
		var index = text.Prepared.Texture.Index;
		if ( count + 6 > vertices.Length ) Array.Resize( ref vertices, vertices.Length * 2 );

		// A panel's y goes down
		Vertex At( float x, float y, float u, float v ) => new( at.PointToWorld( panel.Transform( new Vector3( x, -y, 0 ) ) ), new Vector4( u, v, index, 0 ), Color32.White );
		var (a, b, c, d) = (At( rect.Left, rect.Top, 0, 0 ), At( rect.Right, rect.Top, uv.x, 0 ), At( rect.Left, rect.Bottom, 0, uv.y ), At( rect.Right, rect.Bottom, uv.x, uv.y ));
		(vertices[count++], vertices[count++], vertices[count++]) = (a, b, c);
		(vertices[count++], vertices[count++], vertices[count++]) = (c, b, d);
	}

	/// <summary>
	/// Leave out what was added, when it can't be drawn.
	/// </summary>
	public static void Forget() => count = 0;

	/// <summary>
	/// Draw what was added, which is like <paramref name="first"/>.
	/// </summary>
	public static void Draw( SceneCustomObject first )
	{
		if ( count == 0 ) return;
		var text = (TextObject)first;
		Graphics.Attributes.SetComboEnum( "D_BLENDMODE", text.BlendMode );
		Graphics.Attributes.Set( "g_FogStrength", text.FogStrength );
		var drawn = count;
		count = 0;
		Graphics.Draw( vertices.AsSpan( 0, drawn ), drawn, material );
	}
}
