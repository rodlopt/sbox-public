using Sandbox.Physics;
using static Sandbox.Box3D;

namespace Sandbox;

partial class Box3DWorld
{
	enum TouchKind
	{
		Begin,
		End,
		Persist,
		Hit,
		TriggerBegin,
		TriggerEnd
	}

	readonly record struct Touch( TouchKind Kind, Box3DShape A, Box3DShape B, PhysicsContact Contact );
	readonly record struct Moved( Box3DBody Body, Transform Transform, bool FellAsleep );

	// Box3D's events live in its own memory until the world changes, which any listener can do. So they're all read
	// before the first one is told.
	readonly List<Touch> _touches = [];
	readonly List<Moved> _moved = [];
	readonly List<Box3DJoint> _broken = [];
	readonly HashSet<(int, uint)> _seenContacts = [];

	/// <summary>
	/// For reading the contacts of one body at a time.
	/// </summary>
	internal ContactData[] ContactBuffer = new ContactData[32];

	/// <summary>
	/// Box3D's own idea of too far away.
	/// </summary>
	const float MaxDistance = 100000 * UnitsPerMeter;

	unsafe void ProcessBodyEvents()
	{
		var events = b3World_GetBodyEvents( Id );
		if ( events.MoveCount <= 0 ) return;

		_moved.Clear();
		foreach ( ref readonly var e in new ReadOnlySpan<BodyMoveEvent>( events.MoveEvents, events.MoveCount ) )
		{
			if ( Find( e.BodyId ) is { } body )
				_moved.Add( new Moved( body, e.Transform, e.FellAsleep != 0 ) );
		}

		foreach ( var e in _moved )
		{
			if ( !e.Body.IsValid ) continue;

			var isFar = MathF.Max( MathF.Abs( e.Transform.Position.x ), MathF.Max( MathF.Abs( e.Transform.Position.y ), MathF.Abs( e.Transform.Position.z ) ) ) > MaxDistance;
			e.Body.OnActive( e.Transform, e.Body.Velocity, e.Body.AngularVelocity, e.FellAsleep, isFar );
		}

		_moved.Clear();
	}

	unsafe void ProcessJointEvents()
	{
		if ( !IsValid ) return;

		var events = b3World_GetJointEvents( Id );
		if ( events.Count <= 0 ) return;

		_broken.Clear();
		foreach ( ref readonly var e in new ReadOnlySpan<JointEvent>( events.Events, events.Count ) )
		{
			if ( Find( e.JointId ) is { } joint )
				_broken.Add( joint );
		}

		foreach ( var joint in _broken )
		{
			if ( joint.IsValid ) joint.InternalJointBroken();
		}

		_broken.Clear();
	}

	void AddTouch( TouchKind kind, ShapeId a, ShapeId b, PhysicsContact contact = default )
	{
		if ( Find( a ) is { } shapeA && Find( b ) is { } shapeB )
			_touches.Add( new Touch( kind, shapeA, shapeB, contact ) );
	}

	unsafe void ProcessContactEvents()
	{
		if ( !IsValid ) return;

		_touches.Clear();
		_seenContacts.Clear();

		var events = b3World_GetContactEvents( Id );

		foreach ( ref readonly var e in new ReadOnlySpan<ContactTouchEvent>( events.BeginEvents, events.BeginCount ) )
		{
			AddTouch( TouchKind.Begin, e.ShapeIdA, e.ShapeIdB, b3Contact_IsValid( e.ContactId ) != 0 ? ReadContact( b3Contact_GetData( e.ContactId ) ) : default );
		}

		foreach ( ref readonly var e in new ReadOnlySpan<ContactTouchEvent>( events.EndEvents, events.EndCount ) )
			AddTouch( TouchKind.End, e.ShapeIdA, e.ShapeIdB );

		foreach ( ref readonly var e in new ReadOnlySpan<ContactHitEvent>( events.HitEvents, events.HitCount ) )
		{
			var impulse = b3Contact_IsValid( e.ContactId ) != 0 ? ReadContact( b3Contact_GetData( e.ContactId ) ).Impulse : 0;
			AddTouch( TouchKind.Hit, e.ShapeIdA, e.ShapeIdB, new PhysicsContact( e.Point, e.Normal, e.ApproachSpeed, impulse ) );
		}

		foreach ( var body in PersistBodies )
			AddPersistingContacts( body );

		var sensors = b3World_GetSensorEvents( Id );

		foreach ( ref readonly var e in new ReadOnlySpan<SensorTouchEvent>( sensors.BeginEvents, sensors.BeginCount ) )
			AddTouch( TouchKind.TriggerBegin, e.SensorShapeId, e.VisitorShapeId );

		foreach ( ref readonly var e in new ReadOnlySpan<SensorTouchEvent>( sensors.EndEvents, sensors.EndCount ) )
			AddTouch( TouchKind.TriggerEnd, e.SensorShapeId, e.VisitorShapeId );

		// By index, a listener that steps this world would change the list
		for ( var i = 0; i < _touches.Count; i++ )
		{
			try
			{
				Dispatch( _touches[i] );
			}
			catch ( Exception e )
			{
				Log.Error( e );
			}
		}

		_touches.Clear();
	}

	unsafe void AddPersistingContacts( Box3DBody body )
	{
		foreach ( ref readonly var data in body.ReadContacts( ref ContactBuffer ) )
		{
			if ( Find( data.ShapeIdA ) is not { } a || Find( data.ShapeIdB ) is not { } b ) continue;
			if ( !a.EnableTouchPersists && !b.EnableTouchPersists ) continue;
			if ( !a.Parent.IsAwake && !b.Parent.IsAwake ) continue;

			// Both bodies list it
			if ( !_seenContacts.Add( (data.ContactId.Index1, data.ContactId.Generation) ) ) continue;

			_touches.Add( new Touch( TouchKind.Persist, a, b, ReadContact( data ) ) );
		}
	}

	/// <summary>
	/// The deepest point of a contact, with the impulse of all of them.
	/// </summary>
	unsafe PhysicsContact ReadContact( in ContactData data )
	{
		if ( Find( data.ShapeIdA ) is not { } shape ) return default;

		var center = shape.Parent.MassCenter;
		var deepest = float.MaxValue;
		var impulse = 0f;
		var speed = 0f;
		Vector3 point = default, normal = default;

		foreach ( ref readonly var manifold in new ReadOnlySpan<Manifold>( data.Manifolds, data.ManifoldCount ) )
		{
			for ( var i = 0; i < manifold.PointCount; i++ )
			{
				ref readonly var p = ref manifold.Points[i];
				impulse += p.TotalNormalImpulse;

				if ( p.Separation >= deepest ) continue;

				deepest = p.Separation;
				speed = -p.NormalVelocity;
				point = center + (Vector3)p.AnchorA;
				normal = manifold.Normal;
			}
		}

		return new PhysicsContact( point, normal, speed, impulse );
	}

	void Dispatch( in Touch e )
	{
		// A listener before this one may have removed either of them
		if ( !e.A.IsValid || !e.B.IsValid ) return;

		var a = e.A.Parent.Owner;
		var b = e.B.Parent.Owner;
		var c = e.Contact;

		var sa = new CollisionSource( new PhysicsContact.Target( a, e.A.Owner, e.A.Surface ) );
		var sb = new CollisionSource( new PhysicsContact.Target( b, e.B.Owner, e.B.Surface ) );

		switch ( e.Kind )
		{
			case TouchKind.Begin:
				{
					var ab = new Collision( sa, sb, c );
					OnIntersectionStart?.InvokeWithWarning( ab );
					a.DispatchIntersectionStart( ab );
					b.DispatchIntersectionStart( new Collision( sb, sa, c ) { Normal = -c.Normal } );
					break;
				}

			case TouchKind.Hit:
				OnIntersectionHit?.InvokeWithWarning( new Collision( sa, sb, c ) );
				break;

			case TouchKind.End:
				{
					var ab = new CollisionStop( sa, sb );
					OnIntersectionEnd?.InvokeWithWarning( ab );
					a.DispatchIntersectionEnd( ab );
					b.DispatchIntersectionEnd( new CollisionStop( sb, sa ) );
					break;
				}

			case TouchKind.Persist:
				{
					var ab = new Collision( sa, sb, c );
					OnIntersectionUpdate?.InvokeWithWarning( ab );
					a.DispatchIntersectionUpdate( ab );
					b.DispatchIntersectionUpdate( new Collision( sb, sa, c ) { Normal = -c.Normal } );
					break;
				}

			case TouchKind.TriggerBegin:
				a.DispatchTriggerBegin( sa, sb );

				// Another trigger has its own event
				if ( !e.B.IsTrigger ) b.DispatchTriggerBegin( sb, sa );
				break;

			case TouchKind.TriggerEnd:
				a.DispatchTriggerEnd( sa, sb );
				if ( !e.B.IsTrigger ) b.DispatchTriggerEnd( sb, sa );
				break;
		}
	}
}
