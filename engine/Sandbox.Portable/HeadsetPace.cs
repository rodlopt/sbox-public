namespace Sandbox;

/// <summary>
/// Picks how fast the headset's display runs and how big the eyes are drawn, by what the last few seconds took: a steady rate
/// first, then a sharp picture, then a faster rate, then more pixels than the headset asks for. How long the GPU takes says too much rather than too little, since a
/// headset slows it down when it has time left, so only missed frames make it draw less.
/// </summary>
internal sealed class HeadsetPace
{
	/// <summary>
	/// What a couple of seconds were like, in ms for each frame.
	/// </summary>
	public readonly record struct Measured( int Frames, int Missed, double Gpu, double Cpu );

	/// <summary>
	/// How big to draw the eyes, of the size the headset asks for.
	/// </summary>
	static readonly float[] Scales = [MobileRendering.LargestEyeScale, 1.2f, 1.1f, 1, 0.9f, 0.8f, 0.7f, 0.6f, 0.5f, 0.42f];

	/// <summary>
	/// What it starts at when it doesn't know better: a picture that's too big for a while is worse than one that's too small.
	/// </summary>
	const int First = 6;

	/// <summary>
	/// The smallest it draws for a display this fast. What's far away is lost first, and a steady 80 Hz with it looks better
	/// than 120 without. Below it only a rate the display can't go under is worth it.
	/// </summary>
	static int SmallestFor( float rate ) => rate <= 81 ? 6 : 4;

	float[] rates;
	int rate, scale = First, slow, fast, patience = 3;

	public float Scale => Scales[scale];

	/// <summary>
	/// The rate to run the display at, or 0 when it can't be chosen.
	/// </summary>
	public float Rate => rates.Length > 0 ? rates[rate] : 0;

	/// <param name="rates">What the display can run at.</param>
	/// <param name="slowest">The least it should run at.</param>
	/// <param name="kept">What <see cref="Kept"/> was when the app last ran, or null.</param>
	public HeadsetPace( IEnumerable<float> rates, float slowest, string kept = null )
	{
		this.rates = rates.Where( x => x >= slowest ).Order().ToArray();
		if ( kept?.Split( ' ' ) is not [var lastRate, var lastScale] ) return;
		if ( !int.TryParse( lastRate, out var hz ) || !int.TryParse( lastScale, out var percent ) ) return;
		rate = Math.Max( Array.FindIndex( this.rates, x => (int)Math.Round( x ) == hz ), 0 );

		// What it had to shrink to in one place says nothing about the next start
		scale = Array.FindIndex( Scales, x => (int)Math.Round( x * 100 ) == percent );
		if ( scale is < 0 or > First ) scale = First;
		if ( Rate > 0 && scale > SmallestFor( Rate ) ) rate = 0;
	}

	/// <summary>
	/// What to start with the next time.
	/// </summary>
	public string Kept => $"{Rate:0} {Scale * 100:0}";

	/// <summary>
	/// Draw smaller at once when the GPU takes far longer than a frame has, without looking whether it stays like that: what
	/// was just walked up to is there the next second too. Returns why, or null.
	/// </summary>
	public string Urgent( in Measured measured, double period )
	{
		var least = Scales.Length - 1;
		if ( measured.Missed <= measured.Frames * 0.1 || measured.Gpu < period * 1.1 ) return null;

		// A slower display first, when it can't be fast enough without a picture that's too small for that
		var (oldRate, oldScale, held) = (rate, scale, period);
		while ( rate > 0 && GpuAt( measured, Math.Max( oldScale, SmallestFor( rates[rate] ) ) ) > held * 0.9 ) held = 1000 / rates[--rate];

		var gpu = measured.Gpu / (Scales[oldScale] * Scales[oldScale]);
		while ( scale < least && gpu * Scales[scale] * Scales[scale] > held * 0.9 ) scale++;
		(slow, fast) = (0, 0);
		if ( (rate, scale) == (oldRate, oldScale) ) return null;
		if ( rate != oldRate ) patience = Math.Min( patience * 2, 64 );
		return Why( measured, period );
	}

	/// <summary>
	/// The display doesn't take another rate than the one it has.
	/// </summary>
	public void KeepRate() => (rates, rate) = ([], 0);

	/// <summary>
	/// Look at the last few seconds, <paramref name="period"/> ms being what the display gives each frame. Returns why
	/// something changed, or null.
	/// </summary>
	public string Next( in Measured measured, double period )
	{
		var late = measured.Missed > (measured.Frames + measured.Missed) * 0.02f;
		if ( late )
		{
			fast = 0;
			return (slow += 3) < 4 ? null : Slower( measured, period );
		}

		// Now and then is too often as well
		slow = Math.Max( slow - 1, 0 );
		if ( measured.Missed > 0 || !CanDoMore( measured, period ) )
		{
			fast = 0;
			return null;
		}

		// A picture this small is for a moment, however often it had to be
		return ++fast < (scale > First ? Math.Min( patience, 4 ) : patience) ? null : Faster( measured, period );
	}

	string Slower( in Measured measured, double period )
	{
		var gpu = measured.Gpu > period * 0.7;
		var (oldRate, oldScale) = (rate, scale);

		// A smaller picture only helps the GPU. As much smaller as it takes, when it's far off
		if ( gpu && (rate == 0 || scale < SmallestFor( rates[rate] )) )
		{
			var least = rate == 0 ? Scales.Length - 1 : SmallestFor( rates[rate] );
			do scale = Math.Min( scale + 1, least );
			while ( scale < least && measured.Gpu * Scales[scale] * Scales[scale] / (Scales[oldScale] * Scales[oldScale]) > period * 0.9 );
		}
		else if ( rate > 0 ) rate--;

		slow = 0;
		if ( (rate, scale) == (oldRate, oldScale) ) return null;

		// Going faster didn't work out if it has to go back
		patience = Math.Min( patience * 2, 64 );
		return Why( measured, period );
	}

	bool CanDoMore( in Measured measured, double period ) => NextUp( measured, period ) is not null;

	string Faster( in Measured measured, double period )
	{
		(rate, scale) = NextUp( measured, period ).Value;
		fast = 0;
		return Why( measured, period );
	}

	(int Rate, int Scale)? NextUp( in Measured measured, double period )
	{
		if ( rate + 1 < rates.Length )
		{
			var faster = 1000 / rates[rate + 1];
			if ( measured.Cpu < faster * 0.7 )
			{
				var smallest = SmallestFor( rates[rate + 1] );
				for ( int i = Math.Min( scale, smallest ); i <= smallest; i++ )
				{
					if ( GpuAt( measured, i ) < faster * 0.75 ) return (rate + 1, i);
				}
			}
		}

		// Back up in one go
		for ( int i = First; i < scale - 1; i++ )
		{
			if ( GpuAt( measured, i ) < period * 0.75 ) return (rate, i);
		}

		// The GPU isn't at its fastest while it has time left, so it can do more than this says. If not, it goes back
		return scale > 0 && GpuAt( measured, scale - 1 ) < period * 0.85 ? (rate, scale - 1) : null;
	}

	double GpuAt( in Measured measured, int other ) => measured.Gpu * Scales[other] * Scales[other] / (Scale * Scale);

	string Why( in Measured measured, double period )
		=> $"{measured.Missed} frames missed, the GPU takes {measured.Gpu:0.0} and the CPU {measured.Cpu:0.0} of {period:0.0} ms: {(Rate > 0 ? $"now {Rate:0} Hz " : "now ")}at {Scale:0%} of the headset's size";
}
