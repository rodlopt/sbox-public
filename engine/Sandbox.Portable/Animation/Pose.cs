namespace Sandbox.Portable.Animation;

/// <summary>
/// A pose of a skeleton, each bone relative to its parent. Graphs take these from a pool and give them back.
/// </summary>
internal sealed class Pose( int bones )
{
	public readonly Transform[] Bones = new Transform[bones];

	public static Rotation Turn( in Rotation from, in Rotation to, float amount ) => Rotation.Slerp( from, to, amount, true );

	public static Transform Mix( in Transform from, in Transform to, float amount )
		=> new( Vector3.Lerp( from.Position, to.Position, amount, false ), Turn( from.Rotation, to.Rotation, amount ), Vector3.Lerp( from.Scale, to.Scale, amount, false ) );

	/// <summary>
	/// Go over to another pose, each bone as far as its weight.
	/// </summary>
	public void Mix( Pose to, float amount, float[] mask = null )
	{
		if ( amount <= 0 ) return;
		for ( var i = 0; i < Bones.Length; i++ )
		{
			var weight = mask is null ? amount : amount * mask[i];
			if ( weight >= 1 ) Bones[i] = to.Bones[i];
			else if ( weight > 0 ) Bones[i] = Mix( Bones[i], to.Bones[i], weight );
		}
	}

	/// <summary>
	/// Add a pose that's the difference between two.
	/// </summary>
	public void Add( Pose difference, float amount, float[] mask = null )
	{
		if ( amount <= 0 ) return;
		for ( var i = 0; i < Bones.Length; i++ )
		{
			var weight = mask is null ? amount : amount * mask[i];
			if ( weight <= 0 ) continue;
			var (bone, add) = (Bones[i], difference.Bones[i]);
			Bones[i] = new Transform( bone.Position + add.Position * weight, Turn( bone.Rotation, bone.Rotation * add.Rotation, weight ), bone.Scale + add.Scale * weight );
		}
	}

	/// <summary>
	/// Where a bone is, relative to the character.
	/// </summary>
	public Transform Place( SkeletonFile skeleton, int bone )
	{
		var place = Bones[bone];
		for ( var i = skeleton.Parents[bone]; i >= 0; i = skeleton.Parents[i] ) place = Bones[i].ToWorld( place );
		return place;
	}

	public Rotation Facing( SkeletonFile skeleton, int bone )
	{
		if ( bone < 0 ) return Rotation.Identity;
		var facing = Bones[bone].Rotation;
		for ( var i = skeleton.Parents[bone]; i >= 0; i = skeleton.Parents[i] ) facing = Bones[i].Rotation * facing;
		return facing;
	}
}
