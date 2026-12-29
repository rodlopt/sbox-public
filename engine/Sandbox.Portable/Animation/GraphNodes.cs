namespace Sandbox.Portable.Animation;

/// <summary>
/// A node of an animation graph. The graph's file has one of each, which every character that plays it copies: the copy has
/// what the node remembers. What it works in has to be made in Bind, or every character has the same one. Nodes are initialized by whatever uses them, and forget when nothing does.
/// </summary>
internal abstract class GraphNode
{
	int users;
	uint updated;
	bool bound;

	public int Index { get; set; }

	public GraphNode Copy() => (GraphNode)MemberwiseClone();

	/// <summary>
	/// Find the nodes it uses.
	/// </summary>
	public virtual void Bind( GraphInstance graph ) { }

	/// <summary>
	/// Most of a graph is never played, so nodes only find the ones they use when something first plays them.
	/// </summary>
	void Ready( GraphInstance graph )
	{
		if ( bound ) return;
		bound = true;
		Bind( graph );
	}

	protected bool Enter( GraphInstance graph )
	{
		Ready( graph );
		return users++ == 0;
	}

	protected bool Leave() => users > 0 && --users == 0;

	protected bool IsUsed => users > 0;

	protected void Forget() => updated = 0;

	/// <summary>
	/// Whether it's the first time it's asked this frame.
	/// </summary>
	protected bool IsNew( GraphInstance graph )
	{
		if ( updated == graph.Frame ) return false;
		updated = graph.Frame;
		Ready( graph );
		return true;
	}
}

/// <summary>
/// A node that isn't a pose: it's worked out at most once a frame.
/// </summary>
internal abstract class ValueNode : GraphNode
{
	public void Initialize( GraphInstance graph )
	{
		if ( !Enter( graph ) ) return;
		Forget();
		Use( graph, true );
		Begin( graph );
	}

	public void Shutdown( GraphInstance graph )
	{
		if ( !Leave() ) return;
		Use( graph, false );
		Forget();
	}

	/// <summary>
	/// Initialize or shut down the nodes it uses.
	/// </summary>
	protected virtual void Use( GraphInstance graph, bool use ) { }

	protected virtual void Begin( GraphInstance graph ) { }

	protected static void Use( ValueNode node, GraphInstance graph, bool use )
	{
		if ( use ) node?.Initialize( graph );
		else node?.Shutdown( graph );
	}
}

internal abstract class ValueNode<T> : ValueNode
{
	protected T value;

	public T Get( GraphInstance graph )
	{
		if ( IsNew( graph ) ) value = Work( graph );
		return value;
	}

	protected abstract T Work( GraphInstance graph );
}

/// <summary>
/// A target: a place, or a bone of the pose it's used on.
/// </summary>
internal readonly record struct Target( bool IsSet, bool IsBone, uint Bone, Transform Place );
