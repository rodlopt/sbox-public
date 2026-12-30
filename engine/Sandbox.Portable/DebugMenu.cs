using Borealis.Backend;
using Facepunch.XR;
using Sandbox.Diagnostics;
using Sandbox.Rendering;
using Sandbox.UI;
using Sandbox.VR;

namespace Sandbox.Portable;

using WorldPanel = Sandbox.UI.WorldPanel;

/// <summary>
/// How fast the game runs and what its picture is made of, on a panel above the left controller, for whoever makes it. The left
/// controller's menu button opens it. What's changed there lasts until the app ends, and it says what each change did for the GPU.
/// The left hand still plays the game meanwhile, and the right one uses the menu. The frame rate and a graph of it are always in
/// view, until holding the same button leaves out the graph, and then both.
/// </summary>
internal sealed class DebugMenu( Action<string> log )
{
	/// <summary>
	/// What a while was like, in ms for each frame.
	/// </summary>
	sealed class Sample
	{
		public int Frames, Late, GpuFrames;
		public double Seconds, GpuSum, SceneSum, DrawSum, CpuSum;

		public double Fps => Frames / Math.Max( Seconds, 0.001 );
		public double Gpu => GpuSum / Math.Max( GpuFrames, 1 );
		public double Scene => SceneSum / Math.Max( Frames, 1 );
		public double Draw => DrawSum / Math.Max( Frames, 1 );
		public double Cpu => CpuSum / Math.Max( Frames, 1 );

		/// <summary>
		/// Whether it's long enough to compare with another.
		/// </summary>
		public bool Says => Seconds >= 1 && GpuFrames >= 10;
	}

	/// <summary>
	/// Something in the menu with a few values, or that just happens when it's pressed.
	/// </summary>
	abstract class Item( string name )
	{
		public string Name => name;
		public string Heading { get; init; }
		public string Effect { get; set; } = "";
		public Panel Row { get; set; }
		public Label Value { get; set; }
		public Label Told { get; set; }

		public abstract string Text { get; }
		public abstract bool Changes { get; }

		/// <summary>
		/// Whether what it does to the picture can be measured.
		/// </summary>
		public virtual bool Counts => false;
		public virtual bool CanBeCheaper => false;
		public abstract void Step( int by );
		public virtual void Cheapest() { }
		public virtual void Remember() { }
		public virtual void Restore() { }
		public virtual void Reset() { }
	}

	sealed class Press( string name, Func<string> text, Action press ) : Item( name )
	{
		public override string Text => text();
		public override bool Changes => false;
		public override void Step( int by ) => press();
	}

	sealed class Choice<T> : Item
	{
		readonly Func<T> get;
		readonly Action<T> set;
		readonly List<(string Text, T Value)> options;
		readonly int cheapest;
		readonly T normal;
		readonly bool counts;
		T remembered;

		/// <param name="cheapest">Which of <paramref name="options"/> costs the least, or -1 when that isn't worth knowing.</param>
		public Choice( string name, Func<T> get, Action<T> set, int cheapest, params (string Text, T Value)[] options ) : base( name )
		{
			(this.get, this.options, this.cheapest, normal) = (get, [.. options], cheapest, get());

			// The frame that's being drawn on another thread is drawn as it was
			this.set = x =>
			{
				BorealisVulkanRenderBackend.JoinRenderThread();
				set( x );
			};
			counts = cheapest >= 0;

			// What the game has itself can be anything
			if ( Index < 0 ) this.options.Add( ($"{normal}", normal) );
		}

		int Index => options.FindIndex( x => EqualityComparer<T>.Default.Equals( x.Value, get() ) );

		public override string Text => Index is >= 0 and var i ? options[i].Text : $"{get()}";
		public override bool Changes => true;
		public override bool Counts => counts;
		public override bool CanBeCheaper => counts && Index != cheapest;

		public override void Step( int by )
		{
			var to = Index + by;
			if ( to >= 0 && to < options.Count ) set( options[to].Value );
			else if ( options.Count == 2 ) set( options[1 - Index].Value );
		}

		public override void Cheapest() => set( options[cheapest].Value );
		public override void Remember() => remembered = get();
		public override void Restore() => set( remembered );
		public override void Reset()
		{
			if ( !EqualityComparer<T>.Default.Equals( normal, get() ) ) set( normal );
		}
	}

	const float Wide = 860, Timed = 460, High = 892;

	/// <summary>
	/// Inches across, a bit further away than the hand that holds it, for the other one to point at.
	/// </summary>
	const float Size = 20;

	/// <summary>
	/// How long the headset's frames of before a change are still on their way, and the renderer gets used to it.
	/// </summary>
	const double SettleTime = 0.5;

	/// <summary>
	/// A pixel of its layout is one of its texts too, where a panel in a world has two.
	/// </summary>
	sealed class Sheet : WorldPanel
	{
		public Sheet( SceneWorld world ) : base( world ) => Scale = 1;
	}

	/// <summary>
	/// What stays in view, whether the menu is open or not.
	/// </summary>
	enum Overlay { None, Fps, Graph }

	/// <summary>
	/// What the last frames took, as shares of the time one may take: the worst of every two, which draws in half the time.
	/// </summary>
	sealed class History
	{
		public const int Frames = 75;
		public const float Wide = 4;
		readonly (float Took, float Gpu, float Cpu)[] frames = new (float, float, float)[Frames];
		int next;
		bool half;

		/// <summary>
		/// The oldest is the first.
		/// </summary>
		public (float Took, float Gpu, float Cpu) this[int i] => frames[(next + i) % Frames];

		public void Add( float took, float gpu, float cpu )
		{
			if ( half = !half )
			{
				frames[next] = (took, gpu, cpu);
				next = (next + 1) % Frames;
				return;
			}

			ref var last = ref frames[(next + Frames - 1) % Frames];
			last = (Math.Max( last.Took, took ), Math.Max( last.Gpu, gpu ), Math.Max( last.Cpu, cpu ));
		}
	}

	/// <summary>
	/// The last few seconds, two frames every four pixels. As tall as a frame may take is a third of it: green where the headset had a new
	/// picture in time and red where it had to show the last one again. The lines are what the GPU and the CPU took.
	/// </summary>
	sealed class Graph( History history ) : Panel
	{
		const int Frames = History.Frames;
		public static readonly Color OnTime = new( 0.3f, 0.8f, 0.42f ), Late = new( 1, 0.3f, 0.25f ), OfGpu = new( 0.4f, 0.75f, 1 ), OfCpu = new( 1, 0.82f, 0.3f );

		public override void OnDraw( Painter painter )
		{
			using var scope = painter.Scope();
			var (bounds, wide) = (painter.Bounds, painter.Bounds.Width / Frames);
			var limit = bounds.Height / 3;
			painter.Stroke = Stroke.None;

			// Neighbours that took as long are one rectangle
			for ( var i = 0; i < Frames; )
			{
				var (from, took) = (i, history[i].Took);
				while ( ++i < Frames && history[i].Took == took ) { }
				if ( took <= 0 ) continue;

				var high = Math.Min( took * limit, bounds.Height );
				painter.Fill = took > 1 ? Late.WithAlpha( 0.85f ) : OnTime.WithAlpha( 0.4f );
				painter.Rect( new Rect( bounds.Left + from * wide, bounds.Bottom - high, (i - from) * wide, high ) );
			}

			painter.Fill = Color.White.WithAlpha( 0.6f );
			painter.Rect( new Rect( bounds.Left, bounds.Bottom - limit - 1, bounds.Width, 2 ) );

			// Rectangles again: a line of this many points takes a headset's GPU as long as the rest of the panel together
			foreach ( var ofGpu in (ReadOnlySpan<bool>)[false, true] )
			{
				float At( int i ) => bounds.Bottom - Math.Min( (ofGpu ? history[i].Gpu : history[i].Cpu) * limit, bounds.Height - 2 );
				painter.Fill = ofGpu ? OfGpu : OfCpu;
				var last = At( 0 );
				for ( var i = 0; i < Frames; i++ )
				{
					var now = At( i );
					painter.Rect( new Rect( bounds.Left + i * wide, Math.Min( last, now ) - 1, wide, Math.Abs( now - last ) + 2 ) );
					last = now;
				}
			}
		}
	}

	/// <summary>
	/// How long the menu button is held for the next <see cref="Overlay"/>, in seconds.
	/// </summary>
	const float HoldTime = 0.5f;

	readonly List<Item> items = new();
	readonly History history = new();
	Graph graph;
	WorldPanel panel, small;
	Panel cursor;
	readonly Label[] stats = new Label[3];
	Label limit, times, fps, rate, gpuText, cpuText;
	int selected;
	bool menuDown, menuHeld, triggerDown, buttonDown;
	RealTimeSince menuPressed;
	Vector2 pointed;
	bool points;
	RealTimeUntil repeat;
	int held;
	readonly List<ScenePanelObject> screens = new();
	RealTimeUntil looksForScreens;

	float? fixedScale, fixedRate;
	float autoScale;
	bool showsTimes;
	Overlay overlay = Overlay.Graph;
	float lastGpu;

	Sample shown = new(), steady = new();
	double settles = SettleTime;
	(Item Item, Sample Before)? changed;
	IEnumerator<Item> measuring;

	public bool Open { get; private set; }

	/// <summary>
	/// Whether the size of the eyes and the display's rate should stay as they are.
	/// </summary>
	public bool Holds => Open || fixedScale is not null || fixedRate is not null;

	/// <summary>
	/// Whether somebody chose if the edges of the eyes are coarser.
	/// </summary>
	public bool ChoseEdges { get; private set; }

	/// <summary>
	/// Whether it needs to know how long each of the GPU's passes takes.
	/// </summary>
	public bool TimesPasses => Open && showsTimes;

	static BackendDevice Renderer => ((BorealisVulkanRenderBackend)RenderBackend.Default).Services;
	static Borealis.Vulkan.Device Gpu => ((BorealisVulkanRenderBackend)RenderBackend.Default).Device;

	void AddItems()
	{
		static (string, bool)[] OnOff() => [("Off", false), ("On", true)];

		var session = VRSystem.Session;
		items.Add( new Choice<float?>( "Resolution", () => fixedScale, SetScale, 11,
			("Auto", null), ("130%", MobileRendering.LargestEyeScale), ("120%", 1.2f), ("110%", 1.1f), ("100%", 1), ("90%", 0.9f), ("80%", 0.8f), ("70%", 0.7f), ("60%", 0.6f), ("50%", 0.5f), ("45%", 0.45f), ("40%", 0.4f) )
		{ Heading = "Picture" } );
		if ( session?.RefreshRates is { Length: > 1 } rates )
			items.Add( new Choice<float?>( "Display rate", () => fixedRate, SetRate, -1, [("Auto", null), .. rates.Select( x => ($"{x:0} Hz", (float?)x) )] ) );
		items.Add( new Choice<int>( "Smooth edges (MSAA)", () => BorealisVulkanFrame.TextureRenderSamples, x => BorealisVulkanFrame.TextureRenderSamples = x, 0, ("Off", 1), ("2x", 2), ("4x", 4) ) );
		if ( Gpu.DrawsCoarserEdges )
			items.Add( new Choice<bool>( "Coarser at the view's edges", () => Gpu.CoarserEdges, x => (Gpu.CoarserEdges, ChoseEdges) = (x, true), 1, OnOff() ) );
		items.Add( new Choice<int>( "Texture filtering", () => MobileRendering.Anisotropy, x =>
		{
			MobileRendering.Anisotropy = x;
			Gpu.SetAnisotropyLimit( x );
		}, 0, ("1x", 1), ("2x", 2), ("4x", 4), ("8x", 8), ("16x", 16) ) );
		items.Add( new Choice<float>( "Texture sharpness", () => Gpu.GlobalMipBias, Gpu.SetGlobalMipBias, 0, ("Blurry", 1), ("Normal", 0), ("Sharp", -0.5f), ("Sharper", -1) ) );
		items.Add( new Choice<bool>( "Effects over the picture", () => PostProcessSystem.EnablePostProcess, x => PostProcessSystem.EnablePostProcess = x, 0, OnOff() ) );

		items.Add( new Choice<bool>( "Sun shadows", () => ShadowMapper.CSMEnabled, x => ShadowMapper.CSMEnabled = x, 0, OnOff() ) { Heading = "Shadows" } );
		items.Add( new Choice<int>( "Sun shadow resolution", () => ShadowMapper.MaxCascadeResolution, x => ShadowMapper.MaxCascadeResolution = x, 0, ("512", 512), ("1024", 1024), ("2048", 2048) ) );
		items.Add( new Choice<float>( "Sun shadow distance", () => ShadowMapper.CascadeDistance, x => ShadowMapper.CascadeDistance = x, 0, ("1000", 1000), ("2500", 2500), ("5000", 5000), ("10000", 10000) ) );
		items.Add( new Choice<int>( "Shadow softness", () => ShadowMapper.ShadowFilter, x => ShadowMapper.ShadowFilter = x, 0, ("Hard", 0), ("Low", 1), ("Medium", 2), ("High", 3) ) );
		items.Add( new Choice<bool>( "Lamp shadows", () => ShadowMapper.LocalShadowsEnabled, x => ShadowMapper.LocalShadowsEnabled = x, 0, OnOff() ) );

		items.Add( new Choice<float>( "Model detail", () => Renderer.LodPixels, x => Renderer.LodPixels = x, 0, ("Lowest", 6), ("Low", 3), ("Normal", 1.5f), ("High", 0.75f) ) { Heading = "Detail" } );
		items.Add( new Choice<bool>( "Light fur and leaves once", () => Borealis.Features.MeshRenderFeature.CutoutsDepthFirst, x => Borealis.Features.MeshRenderFeature.CutoutsDepthFirst = x, 1, OnOff() ) );
		items.Add( new Choice<float>( "Leave out small things", () => QualitySettings.SizeCullPercent, x => QualitySettings.SizeCullPercent = x, 3, ("No", 0), ("Tiny", 0.25f), ("Small", 1), ("Larger", 2.5f) ) );

		items.Add( new Choice<bool>( "Color models by detail", () => ManagedDebugViews.LodColors, x => ManagedDebugViews.LodColors = x, -1, OnOff() ) { Heading = "Debug" } );
		items.Add( new Choice<bool>( "GPU and CPU times", () => showsTimes, ShowTimes, -1, OnOff() ) );
		items.Add( new Choice<Overlay>( "Always in view", () => overlay, x => overlay = x, -1, ("Nothing", Overlay.None), ("FPS", Overlay.Fps), ("Graph", Overlay.Graph) ) );
		items.Add( new Press( "Measure every setting", () => measuring is null ? "Start" : "Stop", () =>
		{
			if ( measuring is not null )
			{
				StopMeasuring();
				return;
			}

			foreach ( var item in items ) item.Effect = "";
			changed = null;
			measuring = Measure().GetEnumerator();
		} ) );
		items.Add( new Press( "Everything back to normal", () => "Reset", () =>
		{
			StopMeasuring();
			foreach ( var item in items )
			{
				item.Reset();
				item.Effect = "";
			}

			changed = null;
			ChoseEdges = false;
			Unsettle();
			log( "Debug menu: everything back to normal" );
		} ) );
	}

	void SetScale( float? scale )
	{
		if ( fixedScale is null ) autoScale = MobileRendering.EyeScale;
		fixedScale = scale;
		MobileRendering.EyeScale = scale ?? autoScale;
	}

	void SetRate( float? rate )
	{
		fixedRate = rate;
		if ( rate is { } hz ) VRSystem.Session?.RequestRefreshRate( hz );
	}

	void ShowTimes( bool shows )
	{
		showsTimes = shows;
		GpuProfilerStats.Enabled = shows;
	}

	/// <summary>
	/// Read the controllers before the game does, and keep from it what's meant for the menu.
	/// </summary>
	public void Read()
	{
		var down = VRSystem.Session?.GetBool( InputSource.LeftHand, "/actions/default/in/menu" ).Value ?? false;
		if ( down && !menuDown ) (menuPressed, menuHeld) = (0, false);
		else if ( down && !menuHeld && menuPressed > HoldTime )
		{
			menuHeld = true;
			NextOverlay();
		}
		else if ( !down && menuDown && !menuHeld ) Toggle();
		menuDown = down;
		if ( !Open || VRInput.Current?.RightHand is not { } hand ) return;

		var stick = hand.Joystick.Value;
		var trigger = hand.Trigger.Value > (triggerDown ? 0.4f : 0.6f);
		var button = hand.ButtonA.IsPressed;
		(hand.Joystick, hand.Trigger, hand.ButtonA, hand.ButtonB, hand.JoystickPress) = (default, default, default, default, default);

		// One step for a push, and more while it's held
		var way = MathF.Abs( stick.y ) > 0.6f ? (stick.y > 0 ? -1 : 1) : MathF.Abs( stick.x ) > 0.6f ? (stick.x > 0 ? 2 : -2) : 0;
		if ( way != 0 && (way != held || repeat) )
		{
			repeat = way == held ? 0.12f : 0.4f;
			if ( Math.Abs( way ) == 1 ) selected = (selected + way + items.Count) % items.Count;
			else if ( items[selected].Changes ) Use( items[selected], way / 2 );
		}

		held = way;
		if ( points && items.FindIndex( x => x.Row.Box.Rect.IsInside( pointed ) ) is >= 0 and var at ) selected = at;
		if ( button && !buttonDown ) Use( items[selected], 1 );
		if ( trigger && !triggerDown && points && items[selected].Row.Box.Rect.IsInside( pointed ) )
			Use( items[selected], pointed.x < items[selected].Value.Box.Rect.Center.x ? -1 : 1 );
		(buttonDown, triggerDown) = (button, trigger);
	}

	void NextOverlay()
	{
		// What's there now is what everything goes back to
		if ( items.Count == 0 ) AddItems();
		overlay = overlay == Overlay.None ? Overlay.Graph : overlay - 1;
		VRSystem.Session?.Vibrate( InputSource.LeftHand, 0.02f, 0, 0.4f );
		log( $"Debug menu: always in view: {overlay}" );
	}

	void Toggle()
	{
		Open = !Open;
		if ( items.Count == 0 ) AddItems();
		if ( !Open )
		{
			StopMeasuring();
			GpuProfilerStats.Enabled = false;
		}
		else GpuProfilerStats.Enabled |= showsTimes;

		// What it takes to draw the menu itself
		changed = null;
		Unsettle();
		log( Open ? "The debug menu is open" : "The debug menu is closed" );
	}

	void Use( Item item, int by )
	{
		VRSystem.Session?.Vibrate( InputSource.RightHand, 0.02f, 0, 0.4f );
		if ( !item.Changes )
		{
			item.Step( by );
			return;
		}

		StopMeasuring();
		var before = item.Text;
		var sample = steady;
		item.Step( by );
		if ( item.Text == before ) return;
		if ( !item.Counts )
		{
			log( $"Debug menu: {item.Name}: {item.Text}" );
			changed = null;
		}
		else
		{
			// Past a few values at once is compared with the first
			changed = changed is { } last && last.Item == item ? last : sample.Says ? (item, sample) : null;
			item.Effect = changed is null ? "" : "...";
			if ( changed is null ) log( $"Debug menu: {item.Name}: {item.Text}" );
		}

		Unsettle();
	}

	void Unsettle() => (steady, settles) = (new(), SettleTime);

	/// <summary>
	/// A frame the headset showed. <paramref name="gpu"/> is what it took the GPU, when that's known by now,
	/// <paramref name="late"/> how many times the headset had to show the last one again before it and <paramref name="period"/> how
	/// many ms it has for each. <paramref name="cpu"/> is less than <paramref name="scene"/> and <paramref name="draw"/> together
	/// when those are done at the same time.
	/// </summary>
	public void Count( double seconds, int late, double period, double? gpu, double scene, double draw, double cpu, int compiling )
	{
		lastGpu = (float)(gpu ?? lastGpu);
		if ( period > 0 ) history.Add( 1 + late, (float)(lastGpu / period), (float)(cpu / period) );
		if ( !Open && overlay == Overlay.None ) return;

		// The headset can have been off
		seconds = Math.Min( seconds, 0.25 );
		Add( shown );
		if ( shown.Seconds >= 0.5 )
		{
			Tell( shown, compiling );
			shown = new();
		}

		if ( !Open ) return;

		// Without the shaders it needs, less is drawn
		if ( compiling > 0 ) Unsettle();
		else if ( settles > 0 ) settles -= seconds;
		else Add( steady );

		if ( !steady.Says ) return;
		if ( changed is { } change )
		{
			change.Item.Effect = Compare( change.Before, steady );
			log( $"Debug menu: {change.Item.Name}: {change.Item.Text}: {Numbers( change.Before )} before, {Numbers( steady )} now" );
			changed = null;
		}

		if ( measuring is not null && !measuring.MoveNext() ) measuring = null;

		void Add( Sample to )
		{
			to.Seconds += seconds;
			to.Frames++;
			to.Late += late;
			to.SceneSum += scene;
			to.DrawSum += draw;
			to.CpuSum += cpu;
			if ( gpu is not { } ms ) return;
			to.GpuSum += ms;
			to.GpuFrames++;
		}
	}

	static string Numbers( Sample of ) => $"GPU {of.Gpu:0.0} ms, {of.Fps:0} fps";

	static string Compare( Sample before, Sample after )
	{
		var (gpu, fps) = (after.Gpu - before.Gpu, after.Fps - before.Fps);
		var text = Math.Abs( gpu ) < 0.15 ? "no change" : $"{gpu:+0.0;-0.0} ms";

		// While it keeps up with the display, that says nothing
		return Math.Abs( fps ) >= 2 && before.Late + after.Late > (before.Frames + after.Frames) * 0.05 ? $"{text}, {fps:+0;-0} fps" : text;
	}

	/// <summary>
	/// Try the cheapest value of each setting, with what it's like without it before and after, as the view and the headset's
	/// clocks change meanwhile. Goes on each time there's a sample that says something.
	/// </summary>
	IEnumerable<Item> Measure()
	{
		log( $"Debug menu: measuring at {VRSystem.EyeSize.x:0}x{VRSystem.EyeSize.y:0} an eye" );
		var saved = new List<(string Name, double Ms)>();
		var unclear = new List<string>();
		foreach ( var item in items.Where( x => x.CanBeCheaper ).ToArray() )
		{
			var before = steady;
			item.Remember();
			item.Effect = "...";
			Sample cheap;
			try
			{
				item.Cheapest();
				Unsettle();
				yield return item;
				cheap = steady;
			}
			finally
			{
				item.Restore();
				if ( item.Effect == "..." ) item.Effect = "";
			}

			Unsettle();
			yield return item;
			var both = new Sample { Late = before.Late + steady.Late, Frames = before.Frames + steady.Frames, Seconds = before.Seconds + steady.Seconds, GpuSum = before.GpuSum + steady.GpuSum, GpuFrames = before.GpuFrames + steady.GpuFrames };

			// The headset's clocks and what moves in the view can matter more than the setting does
			var (less, wavers) = (both.Gpu - cheap.Gpu, Math.Abs( before.Gpu - steady.Gpu ));
			if ( Math.Abs( less ) < wavers )
			{
				item.Effect = "can't tell";
				unclear.Add( item.Name );
				continue;
			}

			var least = Compare( both, cheap );
			item.Effect = least == "no change" ? "costs nothing" : $"lowest: {least}";
			saved.Add( (item.Name, less) );
		}

		log( $"Debug menu: the lowest of each setting takes this much off the GPU's {steady.Gpu:0.0} ms: {string.Join( ", ", saved.OrderByDescending( x => x.Ms ).Select( x => $"{x.Name} {x.Ms:0.0}" ) )}{(unclear.Count > 0 ? $". Can't tell: {string.Join( ", ", unclear )}" : "")}" );
	}

	void StopMeasuring()
	{
		measuring?.Dispose();
		measuring = null;
	}

	/// <summary>
	/// Put the panels where the hand and the head are by now.
	/// </summary>
	public void Place( Scene scene )
	{
		if ( VRInput.Current is not { } input || !VRSystem.EyesTracked ) return;
		Keep( ref panel, Open, scene, Build );
		Keep( ref small, overlay != Overlay.None, scene, BuildSmall );
		if ( panel is not null || small is not null ) PutScreensBehind( scene );
		var head = input.Head;
		var inch = input.Scale;

		if ( small is not null )
		{
			var shows = overlay == Overlay.Graph;
			small.PanelBounds = new Rect( -SmallWide / 2, 0, SmallWide, shows ? 178 : 88 );
			graph.Style.Display = shows ? DisplayMode.Flex : DisplayMode.None;
			var ahead = head.Position + head.Rotation * new Vector3( 30, -7, 12 ) * inch;
			small.Transform = new Transform( ahead, Rotation.LookAt( head.Position - ahead, head.Rotation.Up ), SmallScale * inch );
		}

		points = false;
		if ( panel is null ) return;

		var width = Wide + (showsTimes ? Timed : 0);
		panel.PanelBounds = new Rect( -Wide / 2, -High, width, High );
		times.Parent.Style.Display = showsTimes ? DisplayMode.Flex : DisplayMode.None;

		// In front of the head where there's no hand
		var hand = input.LeftHand;
		var held = hand.Trigger.Active && hand.Transform.Position.Distance( head.Position ) < 45 * inch;
		var at = held ? hand.Transform.Position + (head.Rotation.Up * 1 + head.Rotation.Right * 5 + Rotation.FromYaw( head.Rotation.Yaw() ).Forward * 8) * inch : head.Position + Rotation.FromYaw( head.Rotation.Yaw() ) * new Vector3( 28, 0, -12 ) * inch;
		var scale = Size * inch / (Wide * WorldPanel.ScreenToWorldScale);
		var middle = at + Vector3.Up * Size * High / Wide / 2 * inch;
		panel.Transform = new Transform( at, Rotation.LookAt( head.Position - middle, Vector3.Up ), scale );

		// Beside the menu instead of behind it
		if ( small is not null )
		{
			var right = panel.PanelBounds.Right + 20 + SmallWide / 2 * SmallScale * inch / scale;
			small.Transform = new Transform( panel.Transform.PointToWorld( new Vector3( 0, right, High ) * WorldPanel.ScreenToWorldScale ), panel.Rotation, SmallScale * inch );
		}

		var aim = input.RightHand.AimTransform;
		if ( new Plane( panel.Position, panel.Rotation.Forward ).Trace( new Ray( aim.Position, aim.Forward ), true ) is { } hit )
		{
			var local = panel.Transform.PointToLocal( hit ) / WorldPanel.ScreenToWorldScale;
			pointed = new Vector2( local.y, -local.z );
			points = panel.PanelBounds.IsInside( pointed );
		}

		cursor.Style.Display = points ? DisplayMode.Flex : DisplayMode.None;
		cursor.Style.Left = pointed.x - panel.PanelBounds.Left - 7;
		cursor.Style.Top = pointed.y - panel.PanelBounds.Top - 7;

		for ( var i = 0; i < items.Count; i++ )
		{
			var item = items[i];
			item.Row.Style.BackgroundColor = i == selected ? new Color( 0.2f, 0.45f, 0.95f, 0.55f ) : Color.Transparent;
			Write( item.Value, item.Changes ? $"<  {item.Text}  >" : item.Text );
			Write( item.Told, item.Effect );
		}
	}

	/// <summary>
	/// The game's own screens say they're all around the player (<see cref="HeadsetScreen"/>), so they're drawn over what's closer.
	/// Say where they really are, each frame as they do.
	/// </summary>
	void PutScreensBehind( Scene scene )
	{
		if ( looksForScreens || screens.Any( x => !x.IsValid() ) )
		{
			looksForScreens = 0.5f;
			screens.Clear();
			lock ( scene.SceneWorld.InternalSceneObjects ) screens.AddRange( scene.SceneWorld.InternalSceneObjects.OfType<ScenePanelObject>().Where( x => x.Panel is { IsWorldPanel: false } ) );
		}

		foreach ( var screen in screens )
		{
			var (at, size) = (screen.Transform, screen.Panel.PanelBounds.Size * WorldPanel.ScreenToWorldScale);
			screen.Bounds = BBox.FromPoints( [at.Position, at.PointToWorld( new Vector3( 0, size.x, 0 ) ), at.PointToWorld( new Vector3( 0, 0, -size.y ) ), at.PointToWorld( new Vector3( 0, size.x, -size.y ) )] );
		}
	}

	static void Keep( ref WorldPanel panel, bool wanted, Scene scene, Action<WorldPanel> build )
	{
		// The game can load another scene
		if ( panel is not null && (!wanted || !panel.IsValid() || panel.SceneObject?.World != scene.SceneWorld) )
		{
			if ( panel.IsValid() ) panel.Delete( true );
			panel = null;
		}

		if ( !wanted || panel is not null ) return;
		panel = new Sheet( scene.SceneWorld );
		panel.SceneObject.RenderLayer = SceneRenderLayer.OverlayWithoutDepth;
		build( panel );
	}

	static void Write( Label label, string text )
	{
		if ( label.Text != text ) label.Text = text;
	}

	const string Font = "font-family: Inter; color: white; font-size: 24px;";

	static T Styled<T>( Panel parent, T child, string style ) where T : Panel
	{
		parent.AddChild( child );
		child.Style.Set( style );
		return child;
	}

	void Build( WorldPanel root )
	{
		root.Style.Set( $"flex-direction: row; align-items: stretch; background-color: rgba( 12, 14, 20, 0.93 ); border-radius: 18px; padding: 18px; pointer-events: none; {Font}" );
		var left = Styled( root, new Panel(), $"flex-direction: column; width: {Wide - 36}px; flex-shrink: 0;" );
		for ( var i = 0; i < stats.Length; i++ ) stats[i] = Styled( left, new Label( "" ), $"font-size: {(i == 0 ? 30 : 23)}px; height: {(i == 0 ? 40 : 30)}px; padding-left: 8px; flex-shrink: 0;" );
		limit = Styled( left, new Label( "" ), "color: #ffc94d; height: 30px; padding-left: 8px; flex-shrink: 0; font-size: 21px;" );
		foreach ( var item in items )
		{
			if ( item.Heading is { } heading ) Styled( left, new Label( heading ), "color: #8fa3c7; font-size: 18px; height: 26px; margin-top: 4px; padding-left: 8px; flex-shrink: 0;" );
			item.Row = Styled( left, new Panel(), "flex-direction: row; align-items: center; height: 32px; border-radius: 6px; padding-left: 8px; padding-right: 8px; flex-shrink: 0;" );
			Styled( item.Row, new Label( item.Name ), "width: 345px;" );
			item.Value = Styled( item.Row, new Label( "" ), "width: 170px; justify-content: center; text-align: center;" );
			item.Told = Styled( item.Row, new Label( "" ), "color: #7ee08a; font-size: 20px; white-space: nowrap; flex-grow: 1; justify-content: flex-end; text-align: right;" );
		}

		var right = Styled( root, new Panel(), $"flex-direction: column; width: {Timed - 18}px; padding-left: 24px; flex-shrink: 0;" );
		times = Styled( right, new Label( "" ), "font-family: Roboto Mono; font-size: 18px; white-space: pre; line-height: 23px;" );
		cursor = Styled( root, new Panel(), "position: absolute; width: 14px; height: 14px; border-radius: 7px; background-color: white;" );
	}

	/// <summary>
	/// Large enough to read at a glance: about 18 degrees across.
	/// </summary>
	const float SmallScale = 0.85f;
	const float SmallWide = History.Frames * History.Wide + 24;

	void BuildSmall( WorldPanel root )
	{
		root.Style.Set( $"flex-direction: column; background-color: rgba( 12, 14, 20, 0.93 ); border-radius: 12px; padding: 6px 12px; pointer-events: none; {Font}" );
		const string row = "flex-direction: row; align-items: center; justify-content: space-between; flex-shrink: 0; white-space: nowrap;";
		var top = Styled( root, new Panel(), $"{row} height: 44px;" );
		fps = Styled( top, new Label( "" ), "font-size: 38px; font-weight: 700;" );
		rate = Styled( top, new Label( "" ), "color: #b9c4d9;" );
		var below = Styled( root, new Panel(), $"{row} height: 32px;" );
		gpuText = Styled( below, new Label( "" ), "" );
		cpuText = Styled( below, new Label( "" ), "" );
		(gpuText.Style.FontColor, cpuText.Style.FontColor) = (Graph.OfGpu, Graph.OfCpu);
		graph = Styled( root, new Graph( history ), "height: 84px; margin-top: 6px; flex-shrink: 0;" );
	}

	void Tell( Sample now, int compiling )
	{
		var period = VRSystem.Session is { DisplayPeriod: > 0 } session ? session.DisplayPeriod / 1e6 : 0;
		var cpu = now.Cpu;
		if ( small is not null )
		{
			Write( fps, $"{now.Fps:0} fps" );
			fps.Style.FontColor = now.Late == 0 ? Color.White : now.Late * 20 < now.Frames ? Graph.OfCpu : Graph.Late;
			Write( rate, $"{(period > 0 ? 1000 / period : 0):0} Hz  {MobileRendering.EyeScale:0%}" );
			Write( gpuText, $"GPU {now.Gpu:0.0} ms" );
			Write( cpuText, $"CPU {cpu:0.0} ms" );
		}

		if ( panel is null || !Open ) return;

		var size = VRSystem.EyeSize;
		Write( stats[0], $"{now.Fps:0} fps on a {(period > 0 ? 1000 / period : 0):0} Hz display, {now.Late} late" );
		Write( stats[1], $"GPU {now.Gpu:0.0} ms, CPU {cpu:0.0} ms (game {now.Scene:0.0}, drawing {now.Draw:0.0}) of {period:0.0} ms a frame" );
		Write( stats[2], $"{size.x:0} x {size.y:0} an eye ({MobileRendering.EyeScale:0%} of the headset's), {Environment.WorkingSet >> 20} MB of memory" );
		Write( limit, compiling > 0 ? $"{compiling} shaders are still compiling"
			: measuring is not null ? "Measuring: stand still and look at the same thing"
			: now.Gpu > period * 0.9 ? "The GPU holds it back: a lower resolution or cheaper settings help"
			: cpu > period * 0.9 ? "The CPU holds it back: fewer objects or less code help, not these settings"
			: $"{Gpu.Adapter.Name} keeps up, with {Math.Max( period - Math.Max( now.Gpu, cpu ), 0 ):0.0} ms to spare" );
		if ( showsTimes ) Write( times, Times() );
	}

	static string Times()
	{
		static string Line( string name, double ms ) => $"{(name.Length > 27 ? name[..27] : name),-28}{ms,6:0.00}";

		var passes = new Dictionary<string, float>();
		foreach ( ref readonly var row in GpuProfilerStats.Rows )
		{
			if ( row.Measured ) passes[row.Name] = passes.GetValueOrDefault( row.Name ) + GpuProfilerStats.GetSmoothedDuration( row.StableId );
		}

		var draws = 0L;
		var backend = (BorealisVulkanRenderBackend)RenderBackend.Default;
		lock ( backend.GpuBusyLock )
		{
			foreach ( var pass in backend.GpuBusyTimings ) draws += pass.Recorded.Draws;
		}

		var gpu = passes.OrderByDescending( x => x.Value ).Take( 18 ).Where( x => x.Value >= 0.01f ).Select( x => Line( x.Key, x.Value ) );
		var cpu = PerformanceStats.Timings.All.Values.Select( x => (x.Name, Ms: x.AverageMs( 60 )) ).Where( x => x.Ms >= 0.02f ).OrderByDescending( x => x.Ms ).Take( 16 ).Select( x => Line( x.Name, x.Ms ) );
		return $"{draws} draws\n\nGPU, ms\n{string.Join( '\n', gpu )}\n\nCPU, ms\n{string.Join( '\n', cpu )}";
	}
}
