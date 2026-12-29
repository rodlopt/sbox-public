using NativeEngine;
using System.Collections.Frozen;
using static Sandbox.Box3D;

namespace Sandbox;

/// <summary>
/// A shape on a <see cref="Box3DBody"/>.
/// </summary>
internal sealed unsafe partial class Box3DShape : PhysicsShapeInternal
{
	const string DefaultMaterial = "default";
	const float DefaultDensity = 2000;

	Geometry _geometry;

	/// <summary>
	/// Who we are in Box3D, empty once we've been removed.
	/// </summary>
	internal ShapeId Id { get; private set; }

	ShapeId Live => IsValid ? Id : throw new InvalidOperationException( "The physics shape has been removed" );

	internal Box3DBody Parent { get; }

	public override bool IsValid => Id.Index1 != 0;
	public override PhysicsBody Body => Parent.Owner;

	internal Box3DShape( Box3DBody body, in Geometry geometry, in PhysicsShapeSettings settings, Surface[] surfaces )
	{
		Parent = body;
		_geometry = geometry;

		_isTrigger = settings.Flags.HasFlag( PhysicsShapeCreationFlags.Sensor );
		_hasNoMass = settings.Flags.HasFlag( PhysicsShapeCreationFlags.NoMass );
		IgnoresTraces = settings.Flags.HasFlag( PhysicsShapeCreationFlags.IgnoreTraces );
		_collision = (CollisionFunctionMask)settings.CollisionFunctionMask;
		_friction = settings.Friction;
		_elasticity = settings.Elasticity;
		_rollingResistance = settings.RollingResistance;
		_surfaceVelocity = settings.SurfaceVelocity;

		_surface = body.ResolvedCreationSurface;
		SetSurfaces( surfaces ?? body.CreationSurfaces, body.CreationCollider?.Surface.IsValid() == true ? body.CreationCollider.Surface : null );

		Collider = body.CreationCollider;
		_tags = new ShapeTags( this );
		if ( Collider is not null ) _tags.SetFrom( Collider.GameObject.Tags );
		Tags = _tags;

		Create();
	}

	void Create()
	{
		var def = b3DefaultShapeDef();
		def.BaseMaterial = GetMaterial( _surface );
		def.Density = ShapeDensity;
		def.IsSensor = _isTrigger ? (byte)1 : (byte)0;
		def.EnableCustomFiltering = 1;
		def.EnableSensorEvents = 1;
		def.EnableContactEvents = EnableTouch ? (byte)1 : (byte)0;
		def.EnableHitEvents = def.EnableContactEvents;
		def.InvokeContactCreation = 1;
		def.UpdateBodyMass = 0;

		Span<SurfaceMaterial> materials = stackalloc SurfaceMaterial[Math.Max( _surfaces.Length, 1 )];
		for ( var i = 0; i < _surfaces.Length; i++ )
			materials[i] = GetMaterial( _surfaces[i], i + 1 );

		fixed ( SurfaceMaterial* ptr = materials )
		{
			if ( _surfaces.Length > 0 && _geometry.HasMaterials )
			{
				def.Materials = ptr;
				def.MaterialCount = _surfaces.Length;
			}

			Id = _geometry.Create( Parent.Id, &def );
		}
	}

	/// <summary>
	/// Some things Box3D only takes when a shape is made.
	/// </summary>
	void Recreate()
	{
		if ( !IsValid ) return;

		var world = (Box3DWorld)Parent.World;
		world.UnregisterShape( this );
		b3DestroyShape( Id, 0 );
		Create();
		world.RegisterShape( this );
	}

	/// <summary>
	/// Take us out of the world. The body has already forgotten us.
	/// </summary>
	internal void Destroy()
	{
		b3DestroyShape( Live, 0 );
		Released();
	}

	/// <summary>
	/// Forget about Box3D, our shape there is gone.
	/// </summary>
	internal void Released()
	{
		Id = default;
		_geometry.Free();
	}

	public override void Remove()
	{
		if ( IsValid ) Parent.RemoveShape( Owner );
	}

	bool _isTrigger;
	bool _hasNoMass;
	CollisionFunctionMask _collision;

	internal bool IgnoresTraces { get; private set; }
	internal override bool IgnoreTraces { set => IgnoresTraces = value; }

	internal override bool HasNoMass
	{
		set
		{
			if ( _hasNoMass == value ) return;

			_hasNoMass = value;
			b3Shape_SetDensity( Live, ShapeDensity, 0 );
		}
	}

	public override bool IsTrigger
	{
		get => _isTrigger;
		set
		{
			if ( _isTrigger == value ) return;

			_isTrigger = value;
			Recreate();
		}
	}

	bool Has( CollisionFunctionMask flag ) => (_collision & flag) != 0;

	void SetCollision( CollisionFunctionMask flags, bool on )
	{
		var value = on ? _collision | flags : _collision & ~flags;
		if ( value == _collision ) return;

		_collision = value;
		var id = Live;
		b3Shape_EnableContactEvents( id, EnableTouch ? (byte)1 : (byte)0 );
		b3Shape_EnableHitEvents( id, EnableTouch ? (byte)1 : (byte)0 );
		Parent.PersistsChanged();

		// Contacts remember what they were made with
		if ( (flags & ~CollisionFunctionMask.EnableTouchPersists) != 0 ) Refilter();
	}

	public override void EnableAllCollision() => SetCollision( CollisionFunctionMask.EnableSolidContact | CollisionFunctionMask.EnableTouchEvent, true );
	public override void DisableAllCollision() => SetCollision( CollisionFunctionMask.EnableSolidContact | CollisionFunctionMask.EnableTouchEvent, false );

	public override bool EnableSolidCollisions
	{
		get => Has( CollisionFunctionMask.EnableSolidContact );
		set => SetCollision( CollisionFunctionMask.EnableSolidContact, value );
	}

	public override bool EnableTouch
	{
		get => Has( CollisionFunctionMask.EnableTouchEvent );
		set => SetCollision( CollisionFunctionMask.EnableTouchEvent, value );
	}

	public override bool EnableTouchPersists
	{
		get => Has( CollisionFunctionMask.EnableTouchPersists );
		set => SetCollision( CollisionFunctionMask.EnableTouchPersists, value );
	}

	/// <summary>
	/// Have Box3D ask again about everything we could be touching.
	/// </summary>
	internal void Refilter()
	{
		if ( !IsValid ) return;

		// It ignores a filter that's the same, and nothing uses the last bit
		var filter = b3Shape_GetFilter( Id );
		filter.MaskBits ^= 1ul << 63;
		b3Shape_SetFilter( Id, filter, 1 );
	}

	/// <summary>
	/// Our tags, safe to read while Box3D's threads step the world.
	/// </summary>
	internal FrozenSet<uint> Tokens => _tags.Tokens;

	/// <summary>
	/// Add a tag that stays when our tags are changed.
	/// </summary>
	internal void AddTag( uint token ) => _tags.AddFixed( token );

	sealed class ShapeTags( Box3DShape shape ) : ManagedTagAccessor
	{
		// Every shape is solid, whatever its GameObject says
		static readonly uint SolidTag = StringToken.FindOrCreate( "solid" );
		static readonly FrozenSet<uint> OnlySolid = [SolidTag];

		readonly HashSet<uint> _fixed = [SolidTag];

		// Also read by the solver's threads
		volatile FrozenSet<uint> _tokens = OnlySolid;

		public FrozenSet<uint> Tokens => _tokens;

		public void AddFixed( uint token )
		{
			if ( _fixed.Add( token ) ) Rebuild();
		}

		void Rebuild()
		{
			_tokens = _fixed.Union( GetTokens() ).ToFrozenSet();
			shape.Refilter();
		}

		public override void SetFrom( ITagSet set )
		{
			if ( set is null || set == this ) return;

			var before = GetTokens();
			base.SetFrom( set );
			Changed( before );
		}

		public override void Add( string tag )
		{
			var before = GetTokens();
			base.Add( tag );
			Changed( before );
		}

		public override void Remove( string tag )
		{
			var before = GetTokens();
			base.Remove( tag );
			Changed( before );
		}

		public override void RemoveAll()
		{
			var before = GetTokens();
			base.RemoveAll();
			Changed( before );
		}

		void Changed( IReadOnlySet<uint> before )
		{
			if ( !ReferenceEquals( before, GetTokens() ) ) Rebuild();
		}
	}

	readonly ShapeTags _tags;
	Surface _surface;
	Surface _fallbackSurface;

	// What the materials of a mesh or a height field are
	Surface[] _surfaces = [];

	float _friction;
	float _elasticity;
	float _rollingResistance;
	Vector3 _surfaceVelocity;

	SurfaceMaterial GetMaterial( Surface surface, int index = 0 ) => new()
	{
		Friction = MathF.Max( _friction < 0 ? surface?.Friction ?? 0.8f : _friction, 0 ),
		Restitution = MathF.Max( _elasticity < 0 ? surface?.Elasticity ?? 0.25f : _elasticity, 0 ),
		RollingResistance = MathF.Max( _rollingResistance < 0 ? surface?.RollingResistance ?? 0 : _rollingResistance, 0 ),
		TangentVelocity = _surfaceVelocity,
		UserMaterialId = (ulong)index
	};

	/// <summary>
	/// The surface behind the id we gave a material.
	/// </summary>
	internal Surface GetSurface( ulong materialId )
	{
		var index = (int)materialId - 1;
		var surface = index >= 0 && index < _surfaces.Length ? _surfaces[index] : null;
		if ( (surface ?? _surface) is { } known ) return known;

		// Looking up a missing one goes through all of them each time
		if ( _fallbackSurface?.IsValid() != true ) _fallbackSurface = Surface ?? Surface.FindByIndex( 0 );
		return _fallbackSurface;
	}

	void ApplyMaterial()
	{
		if ( !IsValid ) return;

		if ( _surfaces.Length == 0 || !_geometry.HasMaterials )
		{
			b3Shape_SetSurfaceMaterial( Id, GetMaterial( _surface ) );
			return;
		}

		for ( var i = 0; i < _surfaces.Length; i++ )
			b3Shape_SetMeshMaterial( Id, GetMaterial( _surfaces[i], i + 1 ), i );
	}

	/// <summary>
	/// In kg/m³.
	/// </summary>
	internal float Density => _hasNoMass ? 0 : _surface?.Density ?? DefaultDensity;

	float ShapeDensity => Density * Box3DBody.DensityScale;

	public override string SurfaceMaterial
	{
		get => _surface?.PhysicsName ?? DefaultMaterial;
		set
		{
			_surface = string.IsNullOrWhiteSpace( value ) ? null : Surface.FindByName( value );
			UpdateSurface();
		}
	}

	public override Surface Surface
	{
		get => _surface ??= Surface.FindByName( DefaultMaterial );
		set
		{
			if ( ReferenceEquals( _surface, value ) ) return;

			_surface = value;
			UpdateSurface();
		}
	}

	internal override void UpdateSurface()
	{
		if ( !IsValid ) return;

		ApplyMaterial();
		b3Shape_SetDensity( Id, ShapeDensity, 0 );
	}

	public override Surface[] Surfaces { set => SetSurfaces( value ); }

	internal void SetSurfaces( Surface[] surfaces, Surface surfaceOverride = null )
	{
		if ( surfaces is null ) return;

		var count = _surfaces.Length;
		_surfaces = surfaceOverride is null ? [.. surfaces] : [.. surfaces.Select( _ => surfaceOverride )];

		if ( !IsValid ) return;

		if ( _surfaces.Length == count ) ApplyMaterial();
		else if ( _geometry.HasMaterials ) Recreate();
	}

	public override float Friction
	{
		get => _friction;
		set
		{
			if ( !float.IsFinite( value ) || _friction == value ) return;
			_friction = value;
			ApplyMaterial();
		}
	}

	internal override float Elasticity
	{
		set
		{
			if ( !float.IsFinite( value ) || _elasticity == value ) return;
			_elasticity = value;
			ApplyMaterial();
		}
	}

	internal override float RollingResistance
	{
		set
		{
			if ( !float.IsFinite( value ) || _rollingResistance == value ) return;
			_rollingResistance = value;
			ApplyMaterial();
		}
	}

	public override Vector3 SurfaceVelocity
	{
		get => _surfaceVelocity;
		set
		{
			if ( !value.IsFinite || _surfaceVelocity == value ) return;
			_surfaceVelocity = value;
			ApplyMaterial();
		}
	}

	internal override bool IsTouching( PhysicsShape shape, bool triggersOnly )
	{
		if ( !IsValid || shape?._shape is not Box3DShape { IsValid: true } other ) return false;

		if ( _isTrigger || other._isTrigger )
			return Senses( this, other ) || Senses( other, this );

		if ( triggersOnly ) return false;

		ContactData[] buffer = null;
		foreach ( ref readonly var contact in Parent.ReadContacts( ref buffer ) )
		{
			if ( contact.ShapeIdA.Index1 == Id.Index1 && contact.ShapeIdB.Index1 == other.Id.Index1 ) return true;
			if ( contact.ShapeIdB.Index1 == Id.Index1 && contact.ShapeIdA.Index1 == other.Id.Index1 ) return true;
		}

		return false;
	}

	static bool Senses( Box3DShape trigger, Box3DShape other )
	{
		if ( !trigger._isTrigger ) return false;

		var capacity = b3Shape_GetSensorCapacity( trigger.Id );
		if ( capacity <= 0 ) return false;

		var visitors = capacity <= 64 ? stackalloc ShapeId[capacity] : new ShapeId[capacity];
		fixed ( ShapeId* ptr = visitors )
		{
			var count = b3Shape_GetSensorData( trigger.Id, ptr, capacity );
			for ( var i = 0; i < count; i++ )
			{
				if ( ptr[i].Index1 == other.Id.Index1 && ptr[i].Generation == other.Id.Generation ) return true;
			}
		}

		return false;
	}
}
