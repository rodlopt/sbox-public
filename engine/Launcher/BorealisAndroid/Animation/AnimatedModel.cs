using Borealis;
using Borealis.Backend;
using Borealis.Source2.Models;
using Sandbox;

namespace BorealisAndroid;

/// <summary>
/// Compiled models posed by compiled clips, like a body and its clothes. The clips move the bones of a skeleton of their own,
/// which the models have by the same names; Borealis skins them on the GPU.
/// </summary>
internal sealed class AnimatedModel
{
	const float BlendTime = 0.3f;

	/// <summary>
	/// One of the models. <see cref="From"/> is where each of its bones is in the skeleton, or -1 when only the model has it.
	/// </summary>
	sealed record Part( MeshObject Object, ModelSkeleton Bones, int[] From, Transform[] Bind, Transform[] World );

	readonly AnimationSkeleton skeleton;
	readonly AnimationClip[] clips;
	readonly List<Part> parts = new();
	readonly Transform[] pose, other, world;

	int current, previous;
	float started, previousStarted;

	public IEnumerable<MeshObject> Objects => parts.Select( x => x.Object );

	/// <summary>
	/// Load the clips to play. Throws when one isn't in the content, or they're for different skeletons.
	/// </summary>
	public AnimatedModel( BackendDevice device, params string[] clips )
	{
		this.clips = clips.Select( x => AnimationClip.Read( device.Content.Read( x ) ) ).ToArray();
		skeleton = AnimationSkeleton.Read( device.Content.Read( this.clips[0].Skeleton ) );
		if ( this.clips.Any( x => x.Skeleton != this.clips[0].Skeleton || x.Bones != skeleton.Bones.Length ) ) throw new InvalidDataException( "The clips move different skeletons" );

		(pose, other, world) = (new Transform[skeleton.Bones.Length], new Transform[skeleton.Bones.Length], new Transform[skeleton.Bones.Length]);
	}

	/// <summary>
	/// Add a model to pose, with the mesh groups in <paramref name="meshGroups"/> or its default ones.
	/// </summary>
	public void Add( BackendDevice device, string model, ulong? meshGroups = null, int materialGroup = 0 )
	{
		var file = ModelFile.Read( device.Content.Read( model ), device.Content.TryRead );
		var mesh = BackendModel.Create( device, file, meshGroups, materialGroup );
		var bones = file.Skeleton;
		parts.Add( new Part( new MeshObject( mesh, Transform.Zero ), bones,
			bones.Names.Select( x => Array.FindIndex( skeleton.Bones, y => string.Equals( x, y, StringComparison.OrdinalIgnoreCase ) ) ).ToArray(),
			Enumerable.Range( 0, bones.Count ).Select( i => new Transform( bones.Positions[i], bones.Rotations[i] ) ).ToArray(),
			new Transform[bones.Count] ) );
	}

	/// <summary>
	/// Go over to another clip, blending from the one before.
	/// </summary>
	public void Play( int clip, float time )
	{
		if ( clip == current ) return;
		(previous, previousStarted) = (current, started);
		(current, started) = (clip, time);
	}

	/// <summary>
	/// Pose it as it is at <paramref name="time"/>, standing at <paramref name="place"/>.
	/// </summary>
	public void Update( Transform place, float time )
	{
		clips[current].Sample( time - started, true, pose );
		var blend = previous == current ? 1 : Math.Clamp( (time - started) / BlendTime, 0, 1 );
		if ( blend < 1 )
		{
			clips[previous].Sample( time - previousStarted, true, other );
			for ( int i = 0; i < pose.Length; i++ ) pose[i] = Transform.Lerp( other[i], pose[i], blend, true );
		}

		// Parents come before their children, in the models too
		for ( int i = 0; i < pose.Length; i++ ) world[i] = (skeleton.Parents[i] >= 0 ? world[skeleton.Parents[i]] : place).ToWorld( pose[i] );
		foreach ( var part in parts )
		{
			for ( int i = 0; i < part.World.Length; i++ )
			{
				var parent = part.Bones.Parents[i];
				part.World[i] = part.From[i] >= 0 ? world[part.From[i]] : (parent >= 0 ? part.World[parent] : place).ToWorld( part.Bind[i] );
			}

			part.Object.Transform = place;
			part.Object.SetBones( part.World );
		}
	}
}
