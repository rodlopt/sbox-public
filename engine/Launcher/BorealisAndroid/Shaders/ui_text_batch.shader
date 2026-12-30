// ui_text_batch: texts in the world that were each drawn into a texture before, many in a draw (Sandbox.Rendering.TextBatch).
// ui_text goes over the outlines of the letters in every pixel, which a headset has no time for.
// HEADER: DevShader = true;
// HEADER: Version = 1;

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/ui/features.slangh"
#include "sbox/ui/common.slangh"

// In the world already, with which texture it is behind the place on it
struct TextVertex
{
	float3 vPositionWs	: POSITION < Semantic( PosXyz ); >;
	float4 vColor		: COLOR0 < Semantic( Color ); >;
	float4 vTexCoord	: TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

#if ( PROGRAM != VFX_PROGRAM_PS )

#include "sbox/view.slangh"
#include "sbox/shading.slangh"
#include "sbox/math.slangh"

[shader( "vertex" )] PS_INPUT MainVs( TextVertex i )
{
	PS_INPUT o;
	o.vPositionWs = i.vPositionWs;
	o.vPositionPs = Position3WsToPs( i.vPositionWs );
	o.vPositionSs = o.vPositionPs;
	o.vPositionPanelSpace = 0;
	o.vColor = i.vColor;
	o.vTexCoord = i.vTexCoord;
	return o;
}

#endif

#include "sbox/ui/pixel.slangh"
#include "sbox/classes/bindless.slangh"
#include "sbox/classes/fog.slangh"

float g_FogStrength < Attribute( "g_FogStrength" ); >;
SamplerState g_sText < Filter( ANISOTROPIC ); AddressU( CLAMP ); AddressV( CLAMP ); MaxAniso( 4 ); >;

RenderState( ColorWriteEnable0, RGBA );
RenderState( FillMode, SOLID );
RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );

#if ( D_BLENDMODE == 1 )
	RenderState( SrcBlendAlpha, ZERO );
	RenderState( DstBlendAlpha, ONE );
#endif

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	UI_CommonProcessing_Pre( i );

	Texture2D text = Bindless::GetTexture2D( int( i.vTexCoord.z + 0.5 ) );
	o.vColor = text.Sample( g_sText, i.vTexCoord.xy );
	o.vColor.rgb = SrgbGammaToLinear( o.vColor.rgb );
	o = UI_CommonProcessing_Post( i, o, o.vColor.a );

	// As in ui_text
	#if ( D_BLENDMODE == 1 )
		o.vColor.rgb = lerp( float3( 1, 1, 1 ), o.vColor.rgb, saturate( Fog::ModulationTransmittance( i.vPositionWs, i.vPositionPs.xy, g_FogStrength ) ) );
		o.vColor.rgb = lerp( float3( 1, 1, 1 ), o.vColor.rgb, o.vColor.a );
	#elif ( D_BLENDMODE == 2 )
		o.vColor.a *= Fog::Transmittance( i.vPositionWs, i.vPositionPs.xy, g_FogStrength );
	#else
		o.vColor.rgb = Fog::Apply( i.vPositionWs, i.vPositionPs.xy, o.vColor.rgb, g_FogStrength );
		#if ( D_BLENDMODE == 3 )
			o.vColor.rgb *= o.vColor.a;
		#endif
	#endif

	return o;
}
