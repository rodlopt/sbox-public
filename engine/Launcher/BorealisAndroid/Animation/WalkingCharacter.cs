using Borealis;
using Borealis.Backend;
using Sandbox;
using System.Diagnostics;

namespace BorealisAndroid;

/// <summary>
/// s&amp;box's human, dressed, standing, walking and running in a circle. The clips move the legs in place, so this moves the rest as fast
/// as the feet go.
/// </summary>
internal sealed class WalkingCharacter
{
	const string Clips = "models/citizen_human/animations/clips/", Clothes = "models/citizen_clothes/";

	/// <summary>
	/// The body's first head and its hands, and of the chest, legs and feet what clothes leave to see.
	/// </summary>
	const ulong Dressed = 1ul | 1ul << 13 | 1ul << 16 | 1ul << 18 | 1ul << 22;

	/// <summary>
	/// The body's material group with the skin of that head.
	/// </summary>
	const int Skin = 1;

	const float Radius = 80;
	static readonly Vector3 Middle = new( -400, -330, 0 );

	/// <summary>
	/// What it does in turn: a clip, how fast it goes and for how long.
	/// </summary>
	static readonly (int Clip, float Speed, float Seconds)[] Acts = [(0, 0, 4), (1, 67, 8), (2, 103, 6), (1, 67, 4)];

	readonly AnimatedModel model;
	int act = -1;
	float actEnds, last, speed, angle;

	public IEnumerable<MeshObject> Objects => model.Objects;

	public Transform Place { get; private set; }

	/// <summary>
	/// How long the last pose took, in milliseconds.
	/// </summary>
	public double Took { get; private set; }

	public WalkingCharacter( BackendDevice device )
	{
		model = new AnimatedModel( device, Clips + "idle.anim", Clips + "walk_forward.anim", Clips + "run_forward.anim" );
		model.Add( device, "models/citizen_human/human.vmdl", Dressed, Skin );
		model.Add( device, Clothes + "jacket/hoodie/models/hoodie_m_human.vmdl" );
		model.Add( device, Clothes + "trousers/jeans/models/jeans_m_human.vmdl" );
		model.Add( device, Clothes + "shoes/sneakers/models/sneakers_m_human.vmdl" );
	}

	public void Update( float time )
	{
		var start = Stopwatch.GetTimestamp();
		if ( act < 0 || time >= actEnds )
		{
			act = (act + 1) % Acts.Length;
			actEnds = time + Acts[act].Seconds;
			model.Play( Acts[act].Clip, time );
		}

		var delta = Math.Clamp( time - last, 0, 0.1f );
		last = time;
		speed += (Acts[act].Speed - speed) * Math.Min( delta * 8, 1 );
		angle += speed / Radius * delta;

		// Ahead is a quarter turn on from the way out
		Place = new Transform( Middle + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * Radius, Rotation.FromYaw( angle.RadianToDegree() + 90 ) );
		model.Update( Place, time );
		Took = Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
	}
}
