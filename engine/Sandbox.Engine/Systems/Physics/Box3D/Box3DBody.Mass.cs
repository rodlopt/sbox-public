using static Sandbox.Box3D;

namespace Sandbox;

partial class Box3DBody
{
	/// <summary>
	/// Densities are kg/m³, and here a unit is an inch.
	/// </summary>
	internal const float DensityScale = 0.0254f * 0.0254f * 0.0254f;

	const float EmptyDensity = 1100;

	// What the shapes come to by themselves
	float _autoMass;
	Vector3 _autoCenter;
	Matrix3 _autoInertia;

	// What we were told instead
	float _massOverride;
	bool _overrideCenter;
	Vector3 _centerOverride;
	(Vector3 Inertia, Rotation Rotation)? _inertiaOverride;
	float _inertiaScale = 1;

	// What we have
	float _mass;
	Vector3 _center;
	Matrix3 _inertia;

	bool _deferMass;
	bool _massChanged;

	public override float Mass
	{
		get => _mass;
		set
		{
			if ( !float.IsFinite( value ) || value < 0 || _massOverride == value ) return;

			_massOverride = value;
			ApplyMass();
		}
	}

	public override Vector3 MassCenter => b3Body_GetWorldCenter( Live );

	public override Vector3 LocalMassCenter
	{
		get => _center;
		set
		{
			if ( !value.IsFinite || _centerOverride == value ) return;

			_centerOverride = value;
			if ( _overrideCenter ) CenterChanged();
		}
	}

	public override bool OverrideMassCenter
	{
		get => _overrideCenter;
		set
		{
			if ( _overrideCenter == value ) return;

			_overrideCenter = value;
			CenterChanged();
		}
	}

	void CenterChanged()
	{
		ApplyMass();
	}

	public override float Density
	{
		get
		{
			_ = Live;
			return _shapes.Count == 0 ? EmptyDensity : _shapes.Average( x => x.Density );
		}
	}

	internal override bool SetMassUpdatesDeferred( bool defer )
	{
		var was = _deferMass;
		_deferMass = defer;

		if ( !defer && _massChanged && IsValid )
			RebuildMass();

		return was;
	}

	public override void RebuildMass()
	{
		_ = Live;

		if ( _deferMass )
		{
			_massChanged = true;
			return;
		}

		UpdateMass();
	}

	void UpdateMass()
	{
		_massChanged = false;
		_autoMass = 0;
		_autoCenter = default;
		_autoInertia = default;

		if ( _type == PhysicsBodyType.Dynamic )
		{
			var center = Vector3.Zero;
			foreach ( var shape in _shapes )
			{
				var data = b3Shape_ComputeMassData( shape.Id );
				_autoMass += data.Mass;
				center += (Vector3)data.Center * data.Mass;
			}

			if ( _autoMass > 0 )
				_autoCenter = center / _autoMass;

			foreach ( var shape in _shapes )
			{
				var data = b3Shape_ComputeMassData( shape.Id );
				if ( data.Mass > 0 )
					_autoInertia = Add( _autoInertia, AddOffset( data.Inertia, data.Mass, _autoCenter - data.Center ) );
			}
		}

		ApplyMass();
	}

	void ApplyMass()
	{
		var id = Live;

		if ( _type != PhysicsBodyType.Dynamic )
		{
			_mass = 0;
			_center = default;
			_inertia = default;
			b3Body_ApplyMassFromShapes( id );
			return;
		}

		// With nothing to weigh there's nothing to scale
		_mass = _autoMass > 0 && _massOverride > 0 ? _massOverride : _autoMass;
		_center = _overrideCenter && _autoMass > 0 ? _centerOverride : _autoCenter;
		_inertia = _inertiaOverride is { } o
			? FromDiagonal( o.Inertia, o.Rotation )
			: Multiply( _autoInertia, _autoMass > 0 ? _mass / _autoMass * _inertiaScale : 0 );

		var data = new MassData { Mass = _mass, Center = _center, Inertia = _inertia };

		b3Body_SetMassData( id, data );
	}

	public override Vector3 Inertia => _inertiaOverride?.Inertia ?? ToDiagonal( _inertia ).Inertia;
	public override Rotation InertiaRotation => _inertiaOverride?.Rotation ?? ToDiagonal( _inertia ).Rotation;

	internal override void ScaleInertia( float scale )
	{
		if ( !float.IsFinite( scale ) || scale <= 0 )
			throw new ArgumentOutOfRangeException( nameof( scale ), scale, "The inertia scale has to be more than zero" );

		_inertiaScale = scale;
		ApplyMass();
	}

	public override void SetInertiaTensor( Vector3 inertia, Rotation rotation )
	{
		if ( !inertia.IsFinite || !rotation.IsFinite ) return;

		_inertiaOverride = (inertia, rotation);
		ApplyMass();
	}

	public override void ResetInertiaTensor()
	{
		_inertiaOverride = null;
		ApplyMass();
	}

	static Matrix3 Add( Matrix3 a, Matrix3 b ) => new()
	{
		Cx = (Vector3)a.Cx + b.Cx,
		Cy = (Vector3)a.Cy + b.Cy,
		Cz = (Vector3)a.Cz + b.Cz
	};

	static Matrix3 Multiply( Matrix3 m, float scale ) => new()
	{
		Cx = (Vector3)m.Cx * scale,
		Cy = (Vector3)m.Cy * scale,
		Cz = (Vector3)m.Cz * scale
	};

	/// <summary>
	/// The inertia about a point that's this far from the center of mass.
	/// </summary>
	static Matrix3 AddOffset( Matrix3 inertia, float mass, Vector3 offset )
	{
		var length = offset.LengthSquared;
		return Add( inertia, new Matrix3
		{
			Cx = (new Vector3( length, 0, 0 ) - offset * offset.x) * mass,
			Cy = (new Vector3( 0, length, 0 ) - offset * offset.y) * mass,
			Cz = (new Vector3( 0, 0, length ) - offset * offset.z) * mass
		} );
	}

	static Matrix3 FromDiagonal( Vector3 d, Rotation rotation )
	{
		Vector3 x = rotation * Vector3.Forward, y = rotation * Vector3.Left, z = rotation * Vector3.Up;
		Vector3 Column( int i ) => x * (d.x * x[i]) + y * (d.y * y[i]) + z * (d.z * z[i]);
		return new Matrix3 { Cx = Column( 0 ), Cy = Column( 1 ), Cz = Column( 2 ) };
	}

	/// <summary>
	/// Jacobi's method: turn until only the diagonal is left.
	/// </summary>
	static (Vector3 Inertia, Rotation Rotation) ToDiagonal( Matrix3 inertia )
	{
		var rotation = Rotation.Identity;
		var m = inertia;

		for ( var i = 0; i < 24; i++ )
		{
			float xy = m.Cy.X, xz = m.Cz.X, yz = m.Cz.Y;
			float axy = MathF.Abs( xy ), axz = MathF.Abs( xz ), ayz = MathF.Abs( yz );
			var most = MathF.Max( axy, MathF.Max( axz, ayz ) );
			if ( most <= (m.Cx.X + m.Cy.Y + m.Cz.Z) * 1e-6f ) break;

			Vector3 axis;
			float angle;
			if ( most == axy ) (axis, angle) = (Vector3.Up, Angle( m.Cx.X, m.Cy.Y, xy ));
			else if ( most == axz ) (axis, angle) = (Vector3.Left, -Angle( m.Cx.X, m.Cz.Z, xz ));
			else (axis, angle) = (Vector3.Forward, Angle( m.Cy.Y, m.Cz.Z, yz ));

			rotation = (rotation * Rotation.FromAxis( axis, angle.RadianToDegree() )).Normal;
			m = Turn( inertia, rotation );
		}

		return (new Vector3( m.Cx.X, m.Cy.Y, m.Cz.Z ), rotation);

		// The smaller of the two turns that zero it, which keeps the axes in the order they were
		static float Angle( float a, float b, float off )
		{
			var angle = 0.5f * MathF.Atan2( 2 * off, a - b );
			if ( angle > MathF.PI / 4 ) angle -= MathF.PI / 2;
			else if ( angle < -MathF.PI / 4 ) angle += MathF.PI / 2;
			return angle;
		}

		static Matrix3 Turn( Matrix3 m, Rotation r )
		{
			Vector3 x = r * Vector3.Forward, y = r * Vector3.Left, z = r * Vector3.Up;
			Vector3 Times( Vector3 v ) => (Vector3)m.Cx * v.x + (Vector3)m.Cy * v.y + (Vector3)m.Cz * v.z;
			Vector3 Column( Vector3 v ) => new( x.Dot( v ), y.Dot( v ), z.Dot( v ) );
			return new Matrix3 { Cx = Column( Times( x ) ), Cy = Column( Times( y ) ), Cz = Column( Times( z ) ) };
		}
	}
}
