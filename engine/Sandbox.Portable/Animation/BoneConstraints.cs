using System.Numerics;

namespace Sandbox.Portable.Animation;

/// <summary>
/// The rules of a model that place its helper bones (twists, elbows, knees) from the ones that are animated.
/// </summary>
internal sealed class BoneConstraints
{
	enum Kind { Parent, Orient, Point, TiltTwist }

	/// <summary>
	/// A bone something is taken from, and how much of it.
	/// </summary>
	readonly record struct Source( int Bone, float Weight, Transform Offset );

	readonly record struct Rule( Kind Kind, int Bone, float Weight, Rotation Base, Source[] Sources, int SourceAxis, int Axis );

	readonly Rule[] rules;
	readonly int[] parents;
	readonly bool[] hasChildren;
	Transform[] places;

	BoneConstraints( Rule[] rules, PortableModel model )
	{
		this.rules = rules;
		parents = [.. model.Bones.Select( x => x.Parent )];
		hasChildren = [.. parents.Select( ( _, i ) => parents.Contains( i ) )];
		places = new Transform[parents.Length];
	}

	/// <summary>
	/// The same for another character.
	/// </summary>
	public BoneConstraints Copy()
	{
		var copy = (BoneConstraints)MemberwiseClone();
		copy.places = new Transform[places.Length];
		return copy;
	}

	/// <summary>
	/// A model's, or null when it has none.
	/// </summary>
	public static BoneConstraints For( PortableModel model )
	{
		if ( !model.KeyValues.Contains( "BoneConstraintList" ) ) return null;
		var bones = new Dictionary<uint, int>();
		for ( var i = model.Bones.Count - 1; i >= 0; i-- ) bones[Data.TokenOf( model.Bones[i].Name )] = i;
		var attachments = model.Attachments.ToLookup( x => Data.TokenOf( x.Name ) );

		var rules = new List<Rule>();
		foreach ( var entry in TextValues.Read( model.KeyValues ).Tables( "BoneConstraintList" ) )
		{
			Kind? kind = entry.Text( "_class" ) switch
			{
				"CParentConstraint" => Kind.Parent,
				"COrientConstraint" => Kind.Orient,
				"CPointConstraint" => Kind.Point,
				"CTiltTwistConstraint" => Kind.TiltTwist,
				_ => null,
			};
			if ( kind is null ) continue;

			var sources = new List<Source>();
			foreach ( var target in entry.Tables( "m_targets" ) )
			{
				var hash = Hash( target );
				var weight = target.Float( "m_flWeight" );
				var offset = new Transform( target.Vector( "m_vOffset" ), target.Rotation( "m_qOffset" ) );
				if ( !target.Bool( "m_bIsAttachment" ) )
				{
					if ( bones.TryGetValue( hash, out var bone ) ) sources.Add( new( bone, weight, offset ) );
					continue;
				}

				foreach ( var (name, local, part) in attachments[hash].FirstOrDefault().Influences ?? [] )
					if ( part > 0 && bones.TryGetValue( Data.TokenOf( name ), out var bone ) ) sources.Add( new( bone, weight * part, local ) );
			}

			if ( sources.Count == 0 ) continue;
			foreach ( var slave in entry.Tables( "m_slaves" ) )
				if ( bones.TryGetValue( Hash( slave ), out var bone ) )
					rules.Add( new( kind.Value, bone, slave.Float( "m_flWeight" ), slave.Rotation( "m_qBaseOrientation" ), [.. sources], entry.Int( "m_nTargetAxis" ), entry.Int( "m_nSlaveAxis" ) ) );
		}

		return rules.Count == 0 ? null : new BoneConstraints( [.. rules], model );
	}

	static uint Hash( Data entry ) => entry.Has( "m_nBoneHash" ) ? unchecked((uint)Convert.ToInt64( entry.Number( "m_nBoneHash" ) )) : 0;

	/// <summary>
	/// Place them in a pose, whose bones are each in their parent's space.
	/// </summary>
	public void Apply( Span<Transform> pose )
	{
		for ( var i = 0; i < places.Length; i++ ) Place( i, pose );
		foreach ( ref readonly var rule in rules.AsSpan() )
		{
			var bone = rule.Bone;
			if ( rule.Kind == Kind.TiltTwist )
			{
				var source = rule.Sources[0];
				var turn = Twist( source.Offset.Rotation.Inverse * pose[source.Bone].Rotation, rule.SourceAxis ) * rule.Weight * source.Weight;
				pose[bone].Rotation = rule.Base * About( rule.Axis, turn );
			}
			else
			{
				var position = Vector3.Zero;
				var rotation = default( Quaternion );
				var total = 0f;
				foreach ( var source in rule.Sources )
				{
					var place = places[source.Bone].ToWorld( source.Offset );
					Quaternion turned = place.Rotation;
					var weight = MathF.Abs( source.Weight );
					position += place.Position * weight;
					rotation += turned * (Quaternion.Dot( rotation, turned ) < 0 ? -weight : weight);
					total += weight;
				}

				if ( total <= 0 ) continue;
				// More than all of it goes past
				var part = MathF.Abs( rule.Weight ) * total;
				var to = places[bone];
				if ( rule.Kind is Kind.Parent or Kind.Point ) to.Position = Vector3.Lerp( to.Position, position / total, part, false );
				if ( rule.Kind is Kind.Parent or Kind.Orient ) to.Rotation = Rotation.Slerp( to.Rotation, Quaternion.Normalize( rotation ), Math.Min( part, 1 ) );
				pose[bone] = parents[bone] < 0 ? to : places[parents[bone]].ToLocal( to );
			}

			Place( bone, pose );
			if ( !hasChildren[bone] ) continue;
			for ( var i = bone + 1; i < places.Length; i++ ) Place( i, pose );
		}
	}

	void Place( int bone, ReadOnlySpan<Transform> pose ) => places[bone] = parents[bone] is >= 0 and var parent && parent < bone ? places[parent].ToWorld( pose[bone] ) : pose[bone];

	static float Twist( Rotation rotation, int axis )
	{
		var along = axis switch { 0 => rotation.x, 1 => rotation.y, _ => rotation.z };
		return 2 * (rotation.w < 0 ? MathF.Atan2( -along, -rotation.w ) : MathF.Atan2( along, rotation.w ));
	}

	static Rotation About( int axis, float turn )
	{
		var (sin, cos) = MathF.SinCos( turn / 2 );
		return axis switch { 0 => new( sin, 0, 0, cos ), 1 => new( 0, sin, 0, cos ), _ => new( 0, 0, sin, cos ) };
	}
}
