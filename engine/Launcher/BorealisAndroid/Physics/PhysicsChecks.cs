using System.Diagnostics;

namespace BorealisAndroid;

/// <summary>
/// Whether Box3D simulates what it should here, how long it takes, and hashes to compare with another device's.
/// </summary>
internal static class PhysicsChecks
{
	/// <summary>
	/// Log each check's result. Returns how many failed.
	/// </summary>
	public static int Run( Action<string> log )
	{
		var failed = 0;
		void Check( string name, bool passed, string found )
		{
			if ( !passed ) failed++;
			log( $"{(passed ? "ok  " : "FAIL")} {name}: {found}" );
		}

		static bool Near( float value, float expected, float tolerance ) => MathF.Abs( value - expected ) <= tolerance;

		using ( var world = new PhysicsSimulation() )
		{
			var ball = world.AddSphere( Vector3.Up * 5000, 20 );
			Step( world, 50 );
			var fallen = 5000 - ball.Current.Position.z;
			Check( "Free fall for a second", Near( fallen, 425, 5 ) && Near( ball.Velocity.z, -850, 1 ), $"{fallen:0.0} units at {-ball.Velocity.z:0.0}/s, 425 at 850 expected" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			Ground( world );
			var box = world.AddBox( new Vector3( 0, 0, 200 ), new Vector3( 40, 40, 40 ), Rotation.Identity );
			Step( world, 150 );
			Check( "A dropped box rests and sleeps", Near( box.Current.Position.z, 20, 0.3f ) && !box.Awake, $"height {box.Current.Position.z:0.00}, 20 expected, {(box.Awake ? "awake" : "asleep")}" );

			// sqrt( 2 g h ) for the 180 units it fell
			Check( "Contact events", world.Touches > 0 && Near( world.FastestHit, 553, 20 ), $"{world.Touches} touches, {world.Hits} hits, fastest {world.FastestHit:0} of 553 expected" );

			var (hit, point, normal) = world.Trace( new Vector3( 5, 5, 500 ), new Vector3( 5, 5, -500 ) );
			Check( "A ray hits its top", hit && Near( point.z, 40, 0.3f ) && normal.z > 0.99f, $"{point} facing {normal}" );
			(hit, point, _) = world.Trace( new Vector3( 100, 0, 500 ), new Vector3( 100, 0, -500 ) );
			Check( "A ray beside it hits the ground", hit && Near( point.z, 0, 0.1f ), $"{point}" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			Ground( world, restitution: 0.8f );
			var ball = world.AddSphere( new Vector3( 0, 0, 220 ), 20, restitution: 0.8f );
			var (highest, landed) = (0f, false);
			for ( int i = 0; i < 75; i++ )
			{
				world.Step();
				if ( ball.Velocity.z > 0 ) landed = true;
				if ( landed ) highest = MathF.Max( highest, ball.Current.Position.z - 20 );
			}

			// 0.8 of the speed is 0.64 of the height
			Check( "A ball bounces back", Near( highest, 128, 10 ), $"{highest:0.0} units after falling 200, 128 expected" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			Ground( world, friction: 0.5f );
			var box = world.AddBox( new Vector3( 0, 0, 20 ), new Vector3( 80, 80, 40 ), Rotation.Identity, friction: 0.5f );
			box.Velocity = new Vector3( 300, 0, 0 );
			Step( world, 100 );

			// v^2 / ( 2 friction g )
			Check( "Friction stops a slide", Near( box.Current.Position.x, 106, 8 ), $"{box.Current.Position.x:0.0} units, 106 expected" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			var post = world.AddBox( new Vector3( 0, 0, 400 ), new Vector3( 10, 10, 10 ), Rotation.Identity, isStatic: true );
			var arm = world.AddBox( new Vector3( 100, 0, 400 ), new Vector3( 160, 10, 10 ), Rotation.Identity );
			world.AddHinge( post, arm, post.Current.Position, Vector3.Left );
			var (worst, side, lowest) = (0f, 0f, 400f);
			for ( int i = 0; i < 200; i++ )
			{
				world.Step();
				var offset = arm.Current.Position - post.Current.Position;
				worst = MathF.Max( worst, MathF.Abs( offset.Length - 100 ) );
				side = MathF.Max( side, MathF.Abs( offset.y ) );
				lowest = MathF.Min( lowest, arm.Current.Position.z );
			}

			Check( "A hinge holds and swings", worst < 1 && side < 0.5f && lowest < 302, $"off by {worst:0.00} at most, {side:0.00} sideways, down to {lowest:0}" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			// Fast enough to pass the wall within a tick
			world.AddBox( new Vector3( 500, 0, 0 ), new Vector3( 4, 400, 400 ), Rotation.Identity, isStatic: true );
			var ball = world.AddSphere( Vector3.Zero, 5 );
			ball.Velocity = new Vector3( 10000, 0, 0 );
			Step( world, 10 );
			Check( "A fast ball doesn't pass a thin wall", ball.Current.Position.x < 500, $"stopped at {ball.Current.Position.x:0}" );
		}

		using ( var world = new PhysicsSimulation() )
		{
			Ground( world );
			Pyramid( world, 10, Vector3.Zero );
			var before = world.Bodies.Select( x => x.Current.Position ).ToArray();
			Step( world, 250 );
			var drift = world.Bodies.Select( ( x, i ) => (x.Current.Position - before[i]).Length ).Max();
			Check( "A pyramid of 55 boxes stands for 5 s", drift < 3, $"moved {drift:0.00} at most" );
		}

		// The same pile with one thread, again, and with four
		var hashes = new[] { 1, 1, 4 }.Select( workers => Pile( workers, 400, 300 ).Hash ).ToArray();
		Check( "The same result every time, threaded or not", hashes.All( x => x == hashes[0] ), string.Join( " ", hashes.Select( x => x.ToString( "x16" ) ) ) );

		foreach ( var (bodies, workers) in new[] { (400, 1), (400, 4), (1000, 1), (1000, 4) } )
		{
			var (_, average, slowest) = Pile( workers, bodies, 150 );
			log( $"     {bodies} bodies piling up, {workers} thread{(workers > 1 ? "s" : "")}: {average:0.0} ms a tick, {slowest:0.0} slowest" );
		}

		log( $"{(failed == 0 ? "All physics checks passed" : $"{failed} physics checks FAILED")}, hash {hashes[0]:x16}" );
		return failed;
	}

	static void Step( PhysicsSimulation world, int ticks )
	{
		for ( int i = 0; i < ticks; i++ ) world.Step();
	}

	static void Ground( PhysicsSimulation world, float restitution = 0, float friction = 0.6f )
		=> world.AddBox( new Vector3( 0, 0, -50 ), new Vector3( 4000, 4000, 100 ), Rotation.Identity, isStatic: true, restitution, friction );

	/// <summary>
	/// A wall of boxes along y, a box narrower each row.
	/// </summary>
	public static void Pyramid( PhysicsSimulation world, int rows, Vector3 position )
	{
		for ( int row = 0; row < rows; row++ )
		{
			for ( int i = 0; i < rows - row; i++ )
				world.AddBox( position + new Vector3( 0, (i - (rows - row - 1) / 2f) * 42, 20 + row * 40 ), new Vector3( 40, 40, 40 ), Rotation.Identity );
		}
	}

	/// <summary>
	/// Drop boxes and balls into a heap.
	/// </summary>
	static (ulong Hash, double Average, double Slowest) Pile( int workers, int count, int ticks )
	{
		using var world = new PhysicsSimulation( workers );
		Ground( world );
		for ( int i = 0; i < count; i++ )
		{
			var position = new Vector3( i % 6 * 45 - 112, i / 6 % 6 * 45 - 112, 40 + i / 36 * 45 );
			if ( i % 3 == 0 ) world.AddSphere( position + new Vector3( i % 7, i % 5, 0 ), 18 );
			else world.AddBox( position + new Vector3( i % 5, i % 7, 0 ), new Vector3( 36, 30, 24 + i % 4 * 4 ), Rotation.Identity );
		}

		var (total, slowest) = (0.0, 0.0);
		for ( int i = 0; i < ticks; i++ )
		{
			var start = Stopwatch.GetTimestamp();
			world.Step();
			var time = Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
			total += time;
			slowest = Math.Max( slowest, time );
		}

		return (world.Hash(), total / ticks, slowest);
	}
}
