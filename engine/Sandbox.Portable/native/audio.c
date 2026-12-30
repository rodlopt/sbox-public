// What engine2 has for sound: decoders for the formats sounds are compiled to, Steam Audio for where a sound is, and the
// device it all comes out of. The mixer that uses them is C#. See the README of Launcher/SandboxAndroid for how it's built.
#include <math.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#include "opus.h"
#include "phonon.h"

#define MINIMP3_IMPLEMENTATION
#include "minimp3.h"

#define STB_VORBIS_NO_STDIO
#define STB_VORBIS_NO_PUSHDATA_API
#define get_bits vorbis_get_bits
#include "stb_vorbis.c"
#undef get_bits
#undef L
#undef R
#undef C

#ifdef _WIN32
#define EXPORT __declspec( dllexport )
#else
#define EXPORT __attribute__( ( visibility( "default" ) ) )
#endif

// The mixer's: AudioEngine.SamplingRate and MixBufferSize
#define RATE 44100
#define FRAMES 512

#define MIN( a, b ) ( ( a ) < ( b ) ? ( a ) : ( b ) )
#define MAX( a, b ) ( ( a ) > ( b ) ? ( a ) : ( b ) )

static uint16_t Read16( const uint8_t* p ) { return (uint16_t)( p[0] | p[1] << 8 ); }

// ---- Decoders. The formats are SoundFormat's

enum { FormatMp3 = 2, FormatOpus = 4, FormatVorbis = 5 };

#define BLOCK 5760

typedef struct
{
	int format, rate, channels, frames;
	uint8_t* data;
	int bytes;

	// Opus and MP3: where each packet starts, how many frames all but the first few have, and how many at the start aren't sound
	uint32_t* packets;
	int count, packetFrames, skip, padding;
	int next;

	OpusDecoder* opus;
	stb_vorbis* vorbis;
	mp3dec_t mp3;

	int at;

	// What was decoded and not read yet
	int16_t block[BLOCK * 2];
	int blockAt, blockFrames;
} Decoder;

// Where the frames of an MP3 are, without the one that only describes the others
static int IndexMp3( Decoder* d )
{
	mp3dec_t scan;
	mp3dec_init( &scan );
	int at = 0, room = 0;
	d->skip = 0;
	while ( at < d->bytes )
	{
		mp3dec_frame_info_t info;
		int samples = mp3dec_decode_frame( &scan, d->data + at, d->bytes - at, NULL, &info );
		if ( info.frame_bytes <= 0 ) break;
		int start = at + info.frame_offset;
		at += info.frame_bytes;
		if ( samples <= 0 ) continue;
		if ( d->count == 0 && d->packetFrames == 0 )
		{
			const uint8_t* h = d->data + start;
			int side = ( h[1] & 8 ) ? ( ( h[3] >> 6 ) == 3 ? 17 : 32 ) : ( ( h[3] >> 6 ) == 3 ? 9 : 17 );
			const uint8_t* tag = h + 4 + ( ( h[1] & 1 ) ? 0 : 2 ) + side;
			d->packetFrames = samples;
			if ( d->rate <= 0 ) d->rate = info.hz;
			if ( d->channels <= 0 ) d->channels = info.channels;
			if ( tag + 160 < d->data + d->bytes && ( !memcmp( tag, "Xing", 4 ) || !memcmp( tag, "Info", 4 ) ) )
			{
				const uint8_t* lame = tag + 8;
				if ( tag[7] & 1 ) lame += 4;
				if ( tag[7] & 2 ) lame += 4;
				if ( tag[7] & 4 ) lame += 100;
				if ( tag[7] & 8 ) lame += 4;

				// The encoder's delay, and the 529 frames every decoder adds. What fills the last packet isn't sound either
				if ( lame[0] )
				{
					d->skip = ( lame[21] << 4 | lame[22] >> 4 ) + 529;
					d->padding = MAX( ( ( lame[22] & 15 ) << 8 | lame[23] ) - 529, 0 );
				}
				continue;
			}
		}

		if ( samples != d->packetFrames ) continue;
		if ( d->count + 1 >= room )
		{
			room = room ? room * 2 : 256;
			uint32_t* grown = (uint32_t*)realloc( d->packets, room * sizeof( uint32_t ) );
			if ( !grown ) return 0;
			d->packets = grown;
		}
		d->packets[d->count++] = (uint32_t)start;
		d->packets[d->count] = (uint32_t)at;
	}

	return d->count > 0;
}

EXPORT void DecoderDispose( Decoder* d )
{
	if ( !d ) return;
	if ( d->opus ) opus_decoder_destroy( d->opus );
	if ( d->vorbis ) stb_vorbis_close( d->vorbis );
	free( d->packets );
	free( d->data );
	free( d );
}

EXPORT Decoder* DecoderOpen( int format, int rate, int channels, int frames, const void* data, int bytes, const void* header, int headerSize, const uint32_t* seek, int count )
{
	if ( !data || bytes <= 0 || channels < 0 || channels > 2 ) return NULL;
	Decoder* d = (Decoder*)calloc( 1, sizeof( Decoder ) );
	if ( !d ) return NULL;
	d->format = format;
	d->rate = rate;
	d->channels = channels;
	d->frames = frames;
	d->bytes = bytes;
	d->data = (uint8_t*)malloc( bytes );
	int ok = d->data != NULL;
	if ( ok ) memcpy( d->data, data, bytes );

	if ( ok && format == FormatOpus )
	{
		// Pairs of a byte and the frame it's at. The last one is the end
		int error;
		ok = seek && count >= 4 && count % 2 == 0;
		d->count = ok ? count / 2 - 1 : 0;
		d->packetFrames = ok ? (int)( seek[3] - seek[1] ) : 0;
		d->packets = ok ? (uint32_t*)malloc( ( d->count + 1 ) * sizeof( uint32_t ) ) : NULL;
		ok = ok && d->packets && d->packetFrames > 0 && d->packetFrames <= BLOCK;
		for ( int i = 0; ok && i <= d->count; i++ )
		{
			d->packets[i] = seek[i * 2];
			ok = seek[i * 2] <= (uint32_t)bytes && ( i == 0 || seek[i * 2] >= seek[i * 2 - 2] ) && seek[i * 2 + 1] == (uint32_t)( i * d->packetFrames );
		}
		d->skip = header && headerSize >= 2 ? Read16( (const uint8_t*)header ) : 0;
		d->opus = ok ? opus_decoder_create( rate, channels, &error ) : NULL;
		ok = d->opus != NULL;
	}
	else if ( ok && format == FormatMp3 )
	{
		ok = IndexMp3( d );
		mp3dec_init( &d->mp3 );
	}
	else if ( ok && format == FormatVorbis )
	{
		int error;
		d->vorbis = stb_vorbis_open_memory( d->data, bytes, &error, NULL );
		ok = d->vorbis != NULL;
	}
	else ok = 0;

	if ( !ok )
	{
		DecoderDispose( d );
		return NULL;
	}
	return d;
}

// Decode the next packet into the block. Returns whether there was one
static int Next( Decoder* d )
{
	if ( d->next >= d->count ) return 0;
	const uint8_t* packet = d->data + d->packets[d->next];
	int size = (int)( d->packets[d->next + 1] - d->packets[d->next] );
	d->next++;
	d->blockAt = 0;
	if ( d->opus )
	{
		d->blockFrames = opus_decode( d->opus, packet, size, d->block, BLOCK, 0 );

		// A broken packet is a gap, not the end of the sound
		if ( d->blockFrames <= 0 )
		{
			d->blockFrames = d->packetFrames;
			memset( d->block, 0, sizeof( int16_t ) * d->channels * d->packetFrames );
		}
		return 1;
	}

	mp3dec_frame_info_t info;
	int samples = mp3dec_decode_frame( &d->mp3, packet, size, d->block, &info );
	d->blockFrames = d->packetFrames;
	if ( samples <= 0 || samples > d->packetFrames ) memset( d->block, 0, sizeof( int16_t ) * d->channels * d->packetFrames );
	else if ( info.channels == 1 && d->channels == 2 )
	{
		for ( int i = samples - 1; i >= 0; i-- ) d->block[2 * i] = d->block[2 * i + 1] = d->block[i];
	}
	else if ( info.channels == 2 && d->channels == 1 )
	{
		for ( int i = 0; i < samples; i++ ) d->block[i] = (int16_t)( ( d->block[2 * i] + d->block[2 * i + 1] ) / 2 );
	}
	return 1;
}

EXPORT int DecoderSeek( Decoder* d, int frame )
{
	if ( frame < 0 ) return 0;
	d->at = frame;
	if ( d->vorbis ) return stb_vorbis_seek( d->vorbis, (unsigned int)frame );

	int target = frame + d->skip;
	int packet = target / d->packetFrames;
	if ( packet >= d->count ) return 0;

	// A packet leans on the ones before it: 80 ms for Opus. For MP3 it's up to 511 bytes, and a frame to overlap with
	int start = packet;
	if ( d->opus )
	{
		start = MAX( 0, packet - ( d->rate * 80 / 1000 + d->packetFrames - 1 ) / d->packetFrames );
		opus_decoder_ctl( d->opus, OPUS_RESET_STATE );
	}
	else
	{
		start = MAX( 0, packet - 1 );
		while ( start > 0 && d->packets[MAX( 0, packet - 1 )] - d->packets[start] < 512 + 36 * (uint32_t)( packet - start ) ) start--;
		mp3dec_init( &d->mp3 );
	}

	d->next = start;
	while ( d->next <= packet )
	{
		if ( !Next( d ) ) return 0;
	}
	d->blockAt = MIN( target - packet * d->packetFrames, d->blockFrames );
	return 1;
}

EXPORT int DecoderRead( Decoder* d, int16_t* output, int frames )
{
	if ( frames <= 0 ) return 0;
	int done = 0;
	if ( d->vorbis )
	{
		while ( done < frames )
		{
			int read = stb_vorbis_get_samples_short_interleaved( d->vorbis, d->channels, output + done * d->channels, ( frames - done ) * d->channels );
			if ( read <= 0 ) break;
			done += read;
		}
	}
	else
	{
		if ( d->next == 0 && d->at == 0 && d->blockFrames == 0 && !DecoderSeek( d, 0 ) ) return 0;
		while ( done < frames )
		{
			if ( d->blockAt >= d->blockFrames && !Next( d ) ) break;
			int part = MIN( frames - done, d->blockFrames - d->blockAt );
			memcpy( output + done * d->channels, d->block + d->blockAt * d->channels, sizeof( int16_t ) * d->channels * part );
			d->blockAt += part;
			done += part;
		}
	}

	d->at += done;

	// The end of a sound can be short of what its header says
	if ( done < frames && d->at < d->frames )
	{
		int rest = MIN( frames - done, d->frames - d->at );
		memset( output + done * d->channels, 0, sizeof( int16_t ) * d->channels * rest );
		d->at += rest;
		done += rest;
	}
	return done;
}

// A whole MP3 or Ogg Vorbis file that a game loads itself. The caller frees the samples with AudioFree
EXPORT int16_t* DecodeFile( int format, const void* data, int bytes, int* rate, int* channels, int* frames )
{
	Decoder* d = DecoderOpen( format, 0, 0, 0, data, bytes, NULL, 0, NULL, 0 );
	if ( !d ) return NULL;
	if ( d->vorbis )
	{
		stb_vorbis_info info = stb_vorbis_get_info( d->vorbis );
		d->rate = (int)info.sample_rate;
		d->channels = MIN( info.channels, 2 );
		d->frames = (int)stb_vorbis_stream_length_in_samples( d->vorbis );
	}
	else d->frames = d->count * d->packetFrames - d->skip - d->padding;

	int16_t* samples = d->frames > 0 && d->channels > 0 ? (int16_t*)malloc( sizeof( int16_t ) * d->channels * (size_t)d->frames ) : NULL;
	if ( samples ) d->frames = DecoderRead( d, samples, d->frames );
	*rate = d->rate;
	*channels = d->channels;
	*frames = d->frames;
	DecoderDispose( d );
	return samples;
}

EXPORT void AudioFree( void* memory ) { free( memory ); }

// Packets a game gets in other ways
EXPORT OpusDecoder* OpusOpen( int rate, int channels ) { return opus_decoder_create( rate, channels, NULL ); }
EXPORT int OpusDecode( OpusDecoder* d, const void* packet, int bytes, int16_t* samples, int frames ) { return opus_decode( d, (const unsigned char*)packet, bytes, samples, frames, 0 ); }
EXPORT void OpusClose( OpusDecoder* d ) { opus_decoder_destroy( d ); }

// Voices, as engine2 packs them
EXPORT OpusDecoder* VoiceDecoderOpen( int rate ) { return OpusOpen( rate, 1 ); }
EXPORT OpusEncoder* VoiceEncoderOpen( int rate, int bitrate )
{
	OpusEncoder* e = opus_encoder_create( rate, 1, OPUS_APPLICATION_VOIP, NULL );
	if ( e ) opus_encoder_ctl( e, OPUS_SET_BITRATE( bitrate ) );
	return e;
}
EXPORT int VoiceEncode( OpusEncoder* e, const float* samples, int frames, void* packet, int bytes ) { return opus_encode_float( e, samples, frames, (unsigned char*)packet, bytes ); }
EXPORT void VoiceEncoderClose( OpusEncoder* e ) { opus_encoder_destroy( e ); }

// ---- Effects. The engine calls these without telling the garbage collector

typedef struct { float x, y, z; } Vector3;

// Sandbox.Audio.MixBufferView: the channels follow each other
typedef struct
{
	float* data;
	int channels;
} View;

#define EFFECT_CHANNELS 8

static IPLContext context;
static IPLHRTF hrtf;
static IPLAudioSettings settings = { RATE, FRAMES };

static IPLAudioBuffer Buffer( const View* view, IPLfloat32** rows )
{
	IPLAudioBuffer buffer = { MIN( view->channels, EFFECT_CHANNELS ), FRAMES, rows };
	for ( int i = 0; i < buffer.numChannels; i++ ) rows[i] = view->data + i * FRAMES;
	return buffer;
}

EXPORT int EffectsStart( void )
{
	if ( hrtf ) return 0;
	IPLContextSettings about = { 0 };
	about.version = STEAMAUDIO_VERSION;
#ifdef _WIN32
	about.simdLevel = IPL_SIMDLEVEL_AVX2;
#else
	about.simdLevel = IPL_SIMDLEVEL_NEON;
#endif
	int error = context ? 0 : (int)iplContextCreate( &about, &context );
	if ( error ) return error;
	IPLHRTFSettings head = { 0 };
	head.type = IPL_HRTFTYPE_DEFAULT;
	head.volume = 1;
	head.normType = IPL_HRTFNORMTYPE_RMS;
	return (int)iplHRTFCreate( context, &settings, &head, &hrtf );
}

typedef struct { IPLBinauralEffect effect; } Binaural;

EXPORT Binaural* BinauralCreate( void )
{
	Binaural* b = (Binaural*)calloc( 1, sizeof( Binaural ) );
	IPLBinauralEffectSettings about = { hrtf };
	if ( b && hrtf ) iplBinauralEffectCreate( context, &settings, &about, &b->effect );
	return b;
}

EXPORT void BinauralDispose( Binaural* b )
{
	if ( b->effect ) iplBinauralEffectRelease( &b->effect );
	free( b );
}

EXPORT void BinauralApply( Binaural* b, const Vector3* direction, float blend, int nearest, const View* input, View* output )
{
	IPLfloat32 *in[EFFECT_CHANNELS], *out[EFFECT_CHANNELS];
	IPLAudioBuffer from = Buffer( input, in ), to = Buffer( output, out );
	from.numChannels = MIN( from.numChannels, 2 );
	if ( !b->effect || to.numChannels < 2 || from.numChannels < 1 )
	{
		for ( int i = 0; i < to.numChannels && from.numChannels > 0; i++ ) memcpy( out[i], in[MIN( i, from.numChannels - 1 )], sizeof( float ) * FRAMES );
		return;
	}

	// The engine's x is ahead, y left and z up
	to.numChannels = 2;
	float length = sqrtf( direction->x * direction->x + direction->y * direction->y + direction->z * direction->z );
	float scale = length > 1e-6f ? 1 / length : 0;
	IPLBinauralEffectParams at = { 0 };
	at.direction.x = -direction->y * scale;
	at.direction.y = direction->z * scale;
	at.direction.z = scale > 0 ? -direction->x * scale : -1;
	at.interpolation = nearest ? IPL_HRTFINTERPOLATION_NEAREST : IPL_HRTFINTERPOLATION_BILINEAR;
	at.spatialBlend = MIN( MAX( blend, 0 ), 1 );
	at.hrtf = hrtf;
	iplBinauralEffectApply( b->effect, &at, &from, &to );
}

typedef struct
{
	IPLDirectEffect effect;
	int channels;
} Direct;

EXPORT Direct* DirectCreate( void ) { return (Direct*)calloc( 1, sizeof( Direct ) ); }

EXPORT void DirectDispose( Direct* d )
{
	if ( d->effect ) iplDirectEffectRelease( &d->effect );
	free( d );
}

EXPORT void DirectApply( Direct* d, float distance, float airLow, float airMid, float airHigh, float occlusion, float low, float mid, float high, const View* input, View* output )
{
	IPLfloat32 *in[EFFECT_CHANNELS], *out[EFFECT_CHANNELS];
	IPLAudioBuffer from = Buffer( input, in ), to = Buffer( output, out );
	int channels = MIN( from.numChannels, to.numChannels );
	from.numChannels = to.numChannels = channels;
	if ( channels < 1 || !context ) return;
	if ( d->channels != channels )
	{
		if ( d->effect ) iplDirectEffectRelease( &d->effect );
		IPLDirectEffectSettings about = { channels };
		d->effect = NULL;
		iplDirectEffectCreate( context, &settings, &about, &d->effect );
		d->channels = channels;
	}

	if ( !d->effect ) return;
	IPLDirectEffectParams at = { 0 };
	at.flags = (IPLDirectEffectFlags)( IPL_DIRECTEFFECTFLAGS_APPLYDISTANCEATTENUATION | IPL_DIRECTEFFECTFLAGS_APPLYAIRABSORPTION | IPL_DIRECTEFFECTFLAGS_APPLYOCCLUSION | IPL_DIRECTEFFECTFLAGS_APPLYTRANSMISSION );
	at.transmissionType = IPL_TRANSMISSIONTYPE_FREQDEPENDENT;
	at.distanceAttenuation = distance;
	at.airAbsorption[0] = airLow;
	at.airAbsorption[1] = airMid;
	at.airAbsorption[2] = airHigh;
	at.directivity = 1;
	at.occlusion = occlusion;
	at.transmission[0] = low;
	at.transmission[1] = mid;
	at.transmission[2] = high;
	iplDirectEffectApply( d->effect, &at, &from, &to );
}

// ---- Room reverb: 16 delays that feed each other, each losing what its length costs in low, middle and high tones

#define LINES 16
#define LINE_SIZE 4096
#define DIFFUSE_SIZE 1024

static const int lineLengths[LINES] = { 841, 961, 1066, 1181, 1283, 1399, 1523, 1621, 1733, 1847, 1951, 2063, 2179, 2293, 2399, 2503 };
static const int diffuseLengths[2] = { 113, 337 };

typedef struct
{
	float lines[LINES][LINE_SIZE];
	float diffuse[2][DIFFUSE_SIZE];
	float low[LINES], high[LINES];
	float gains[LINES][3];
	float inputLow, inputHigh, inputGains[3];
	float times[3];
	unsigned int at;
} Reverb;

EXPORT Reverb* ReverbCreate( void ) { return (Reverb*)calloc( 1, sizeof( Reverb ) ); }
EXPORT void ReverbDispose( Reverb* r ) { free( r ); }

// What's left of a sound's energy by how long it takes to fade, as engine2 has it: a room that short hardly rings
static float ReverbEnergy( float time )
{
	static const float energies[] = { 0, 0.05f, 0.2f, 0.438f, 0.698f, 0.86f, 0.95f };
	float at = MIN( MAX( time, 0 ) * 10, 5.999f );
	int i = (int)at;
	return energies[i] + ( energies[i + 1] - energies[i] ) * ( at - i );
}

static void ReverbSetTimes( Reverb* r, const float* times )
{
	if ( !memcmp( r->times, times, sizeof( r->times ) ) ) return;
	memcpy( r->times, times, sizeof( r->times ) );
	for ( int band = 0; band < 3; band++ )
	{
		float time = MIN( MAX( times[band], 0.05f ), 30 ), once = 0, rings = time * 1.065f;
		for ( int i = 0; i < LINES; i++ )
		{
			float gain = powf( 10, -3.0f * lineLengths[i] / ( rings * RATE ) );
			r->gains[i][band] = gain;
			once += gain * gain / LINES;
		}

		// Each time around the energy is this much less, and all of it together is to be what's wanted
		r->inputGains[band] = sqrtf( ReverbEnergy( time ) * ( 1 - once ) / once );
	}
}

EXPORT void ReverbApply( Reverb* r, float low, float mid, float high, const View* input, View* output )
{
	const float times[3] = { low, mid, high };
	ReverbSetTimes( r, times );
	const float *in = input->data;
	float *left = output->data, *right = output->channels > 1 ? output->data + FRAMES : NULL;
	const float a = 1 - expf( -6.2831853f * 800 / RATE ), b = 1 - expf( -6.2831853f * 6500 / RATE );
	unsigned int at = r->at;
	for ( int s = 0; s < FRAMES; s++, at++ )
	{
		float x = in[s] + 1e-18f;
		r->inputHigh += b * ( x - r->inputHigh );
		r->inputLow += a * ( r->inputHigh - r->inputLow );
		x = r->inputGains[0] * r->inputLow + r->inputGains[1] * ( r->inputHigh - r->inputLow ) + r->inputGains[2] * ( x - r->inputHigh );
		for ( int i = 0; i < 2; i++ )
		{
			float* line = r->diffuse[i];
			float was = line[( at - diffuseLengths[i] ) & ( DIFFUSE_SIZE - 1 )], sum = x + 0.6f * was;
			line[at & ( DIFFUSE_SIZE - 1 )] = sum;
			x = was - 0.6f * sum;
		}

		float v[LINES];
		for ( int i = 0; i < LINES; i++ ) v[i] = r->lines[i][( at - lineLengths[i] ) & ( LINE_SIZE - 1 )];
		for ( int i = 0; i < LINES; i++ )
		{
			r->high[i] += b * ( v[i] - r->high[i] );
			r->low[i] += a * ( r->high[i] - r->low[i] );
			v[i] = r->gains[i][0] * r->low[i] + r->gains[i][1] * ( r->high[i] - r->low[i] ) + r->gains[i][2] * ( v[i] - r->high[i] );
		}

		// Half of the lines are the other way around on the right, so the two sides have nothing to do with each other
		float even = 0, odd = 0;
		for ( int i = 0; i < LINES; i += 2 ) even += i & 4 ? -v[i] : v[i];
		for ( int i = 1; i < LINES; i += 2 ) odd += i & 4 ? -v[i] : v[i];
		left[s] = 0.25f * ( even + odd );
		if ( right ) right[s] = 0.25f * ( even - odd );

		// A Hadamard matrix loses no energy and brings everything everywhere
		for ( int half = 1; half < LINES; half *= 2 )
		{
			for ( int i = 0; i < LINES; i += half * 2 )
			{
				for ( int j = i; j < i + half; j++ )
				{
					float p = v[j], q = v[j + half];
					v[j] = p + q;
					v[j + half] = p - q;
				}
			}
		}

		for ( int i = 0; i < LINES; i++ ) r->lines[i][at & ( LINE_SIZE - 1 )] = 0.25f * v[i] + ( i & 2 ? -x : x );
	}
	r->at = at;
}

// ---- The room effects Half-Life had. Up to five of these follow each other

enum { DspDelay = 1, DspReverb = 2, DspFilter = 3, DspModDelay = 9, DspDiffusor = 10, DspAmplifier = 11 };
enum { DelayPlain, DelayAllPass, DelayLowPass, DelayLinear, DelayFilteredLinear, DelayLowPass4, DelayPlain4 };

#define DSP_PARAMETERS 16
#define DSP_STAGES 5
#define DSP_LINES 12

// First order sections after each other, more for a better quality
typedef struct
{
	int sections;
	float a[8], b[8], sign[8];
	float x[8], y[8];
} Filter;

// Half-Life counted in 4096ths, and its rooms fade a little faster for it
static float Fixed( float x ) { return floorf( x * 4096 ) / 4096; }

static void FilterAdd( Filter* f, int highPass, float cutoff )
{
	if ( f->sections >= 8 ) return;
	float t = tanf( 3.14159265f * MIN( cutoff, RATE * 0.45f ) / RATE ), a = ( 1 - t ) / ( 1 + t );
	int i = f->sections++;
	f->a[i] = Fixed( a );
	f->b[i] = Fixed( highPass ? ( 1 + a ) / 2 : ( 1 - a ) / 2 );
	f->sign[i] = highPass ? -1.0f : 1.0f;
}

static void FilterSet( Filter* f, int type, float cutoff, float width, int quality )
{
	if ( cutoff <= 0 ) return;
	for ( int i = 0; i <= MIN( quality, 3 ); i++ )
	{
		if ( type == 2 )
		{
			if ( i > 0 && i * 2 > quality ) break;
			FilterAdd( f, 0, cutoff + width );
			FilterAdd( f, 1, cutoff );
		}
		else FilterAdd( f, type == 1, cutoff );
	}
}

static float FilterRun( Filter* f, float x )
{
	for ( int i = 0; i < f->sections; i++ )
	{
		float y = f->b[i] * ( x + f->sign[i] * f->x[i] ) + f->a[i] * f->y[i];
		f->x[i] = x;
		f->y[i] = y;
		x = y;
	}
	return x;
}

typedef struct
{
	int type, size, at, length;
	float* samples;
	float feedback, gain;
	Filter filter;
	int taps[3];

	// The length moves to a new one now and then, and what's heard fades from one to the other
	int depth, period, wait, glide, fade, from;
	uint32_t random;
} Line;

static int LineSet( Line* l, int type, int length, float feedback, float gain )
{
	l->type = type;
	l->length = l->from = MAX( length, 1 );
	l->size = l->length + 1;
	l->feedback = feedback;
	l->gain = gain;
	l->samples = (float*)calloc( l->size, sizeof( float ) );
	return l->samples != NULL;
}

static void LineMove( Line* l, float depth, float rate, float glide, uint32_t seed )
{
	if ( depth < 1 || rate <= 0 ) return;
	l->depth = MIN( (int)depth, l->length - 1 );
	l->period = MAX( (int)( 0.63f * RATE / rate ), 1 );
	l->wait = l->period;
	l->glide = MAX( (int)( glide * RATE / 1000 ), 1 );
	l->random = seed;
}

static float LineBack( const Line* l, int back )
{
	int i = l->at - back;
	return l->samples[i < 0 ? i + l->size : i];
}

static float LineRun( Line* l, float x )
{
	float was = LineBack( l, l->length );
	if ( l->depth > 0 )
	{
		if ( l->fade > 0 )
		{
			float part = (float)l->fade-- / l->glide;
			was += ( LineBack( l, l->from ) - was ) * part;
		}
		else if ( --l->wait <= 0 )
		{
			l->random = l->random * 1664525u + 1013904223u;
			l->from = l->length;
			l->length = l->size - 1 - (int)( ( l->random >> 8 ) % (uint32_t)( l->depth + 1 ) );
			l->wait = l->period;
			l->fade = l->glide;
		}
	}

	float y;
	switch ( l->type )
	{
	case DelayAllPass:
		x += l->feedback * was;
		y = was - l->feedback * x;
		break;
	case DelayLinear:
		y = was;
		break;
	case DelayFilteredLinear:
		y = FilterRun( &l->filter, was );
		break;
	case DelayLowPass:
	case DelayLowPass4:
		was = FilterRun( &l->filter, was );
		// Falls through
	default:
		x += l->feedback * was;
		y = x;
		if ( l->type == DelayLowPass4 || l->type == DelayPlain4 )
		{
			for ( int i = 0; i < 3; i++ ) y += LineBack( l, l->taps[i] );
			y /= 4;
		}
		break;
	}

	l->samples[l->at] = x;
	if ( ++l->at == l->size ) l->at = 0;
	return y * l->gain;
}

typedef struct
{
	int type, lines;
	Line line[DSP_LINES];
	Filter filter;
	float mix;

	// The amplifier's
	float gain, level, target, step, depth, threshold, distortion;
	int period, wait, glide, random;
	uint32_t seed;
} Stage;

typedef struct
{
	int channels, count;
	Stage stages[];
} Dsp;

static int Ms( float ms ) { return (int)( (int)ms * ( RATE / 1000.0f ) ); }

static int StageSet( Stage* s, int type, const float* p, uint32_t seed )
{
	int ok = 1;
	s->type = type;
	s->mix = 1;
	if ( type == DspDelay || type == DspModDelay )
	{
		s->lines = 1;
		ok = LineSet( &s->line[0], (int)p[0], Ms( p[1] ), p[2], p[3] );
		FilterSet( &s->line[0].filter, (int)p[4], p[5], p[6], (int)p[7] );
		if ( type == DspModDelay )
		{
			LineMove( &s->line[0], p[9] * s->line[0].length, p[8], p[10], seed );
			s->mix = p[11];
		}
		else
		{
			for ( int i = 0; i < 3; i++ ) s->line[0].taps[i] = MIN( Ms( p[8 + i] ), s->line[0].length );
		}
	}
	else if ( type == DspReverb )
	{
		s->lines = MIN( MAX( (int)p[2], 1 ), DSP_LINES );
		int first = 0;
		for ( int i = 0; i < s->lines && ok; i++ )
		{
			// A longer delay goes around less often in the same time, so it keeps less each time
			float ms = p[1] + ( p[0] - p[1] ) / s->lines * i;
			int length = Ms( ms );
			if ( i == 0 ) first = MAX( (int)ms, 1 );
			float feedback = Fixed( powf( p[3], (float)(int)ms / first ) );
			float gain = p[4] * MIN( MAX( 4 * ( 1 - feedback ), 0.25f ), 1 ) / s->lines;
			ok = LineSet( &s->line[i], p[6] != 0 && p[5] > 0 ? DelayLowPass : DelayPlain, length, feedback, gain );
			if ( p[6] != 0 ) FilterSet( &s->line[i].filter, 0, p[5], 0, 0 );
			LineMove( &s->line[i], p[7] * RATE / 1000, p[8], 15, seed + i * 7919u );
		}
		if ( p[6] == 0 ) FilterSet( &s->filter, 0, p[5], 0, 1 );
	}
	else if ( type == DspDiffusor )
	{
		static const int lengths[] = { 13, 19, 26, 21, 32, 36, 38, 16, 24, 28, 41, 35 };
		s->lines = MIN( MAX( (int)p[1], 1 ), DSP_LINES );
		for ( int i = 0; i < s->lines && ok; i++ ) ok = LineSet( &s->line[i], DelayAllPass, Ms( lengths[i] * p[0] ), p[2], 1 );
	}
	else if ( type == DspFilter )
	{
		FilterSet( &s->filter, (int)p[0], p[1], p[2], (int)p[3] );
		s->gain = p[4];
	}
	else if ( type == DspAmplifier )
	{
		s->gain = p[0];
		s->threshold = p[1];
		s->distortion = p[2];
		s->depth = p[5];
		s->period = p[4] > 0 ? (int)( RATE / p[4] ) : 0;
		s->wait = s->period;
		s->glide = MAX( Ms( p[6] ), 1 );
		s->random = p[7] != 0;
		s->level = s->target = 1;
		s->seed = seed;
	}
	return ok;
}

static float StageRun( Stage* s, float x )
{
	float y;
	switch ( s->type )
	{
	case DspDelay: return LineRun( &s->line[0], x );
	case DspModDelay:
		y = LineRun( &s->line[0], x );
		return x + ( y - x ) * s->mix;
	case DspReverb:
		y = 0;
		for ( int i = 0; i < s->lines; i++ ) y += LineRun( &s->line[i], x );
		return FilterRun( &s->filter, y );
	case DspDiffusor:
		for ( int i = 0; i < s->lines; i++ ) x = LineRun( &s->line[i], x );
		return x;
	case DspFilter: return FilterRun( &s->filter, x ) * s->gain;
	case DspAmplifier:
		if ( s->period > 0 && s->depth > 0 && --s->wait <= 0 )
		{
			// Without chance in it, it goes down once and stays
			s->seed = s->seed * 1664525u + 1013904223u;
			s->target = 1 - s->depth * ( s->random ? ( s->seed >> 8 & 0xffff ) / 65535.0f : 1 );
			s->step = ( s->target - s->level ) / s->glide;
			s->wait = s->period;
		}
		if ( s->step != 0 )
		{
			s->level += s->step;
			if ( s->step < 0 ? s->level <= s->target : s->level >= s->target ) s->level = s->target, s->step = 0;
		}
		if ( s->threshold > 0 && s->distortion > 0 && fabsf( x ) > s->threshold ) x += ( copysignf( s->threshold, x ) - x ) * s->distortion;
		return x * s->gain * s->level;
	default: return x;
	}
}

EXPORT void DspDispose( Dsp* d )
{
	if ( !d ) return;
	for ( int i = 0; i < d->channels * d->count; i++ )
	{
		for ( int j = 0; j < DSP_LINES; j++ ) free( d->stages[i].line[j].samples );
	}
	free( d );
}

EXPORT Dsp* DspCreate( int channels, int count, const int* types, const float* parameters )
{
	if ( channels < 1 || channels > EFFECT_CHANNELS || count < 0 || count > DSP_STAGES ) return NULL;
	Dsp* d = (Dsp*)calloc( 1, sizeof( Dsp ) + sizeof( Stage ) * channels * count );
	if ( !d ) return NULL;
	d->channels = channels;
	d->count = count;
	for ( int i = 0; i < channels * count; i++ )
	{
		// The channels move alike, or a sound would wander between the ears
		if ( StageSet( &d->stages[i], types[i % count], parameters + i % count * DSP_PARAMETERS, 12345u + i % count * 104729u ) ) continue;
		DspDispose( d );
		return NULL;
	}
	return d;
}

EXPORT void DspProcess( Dsp* d, const float* input, float* output, int channel )
{
	if ( output != input ) memmove( output, input, sizeof( float ) * FRAMES );
	if ( channel < 0 || channel >= d->channels ) return;
	for ( int i = 0; i < d->count; i++ )
	{
		Stage* s = &d->stages[channel * d->count + i];
		for ( int j = 0; j < FRAMES; j++ ) output[j] = StageRun( s, output[j] );
	}
}

// ---- Pitch: a phase vocoder with frames of 4096 that overlap four times

#define FFT 4096
#define FFT_BITS 12
#define HOP ( FFT / 4 )

typedef struct
{
	float in[FFT], out[HOP], sum[FFT + HOP];
	float last[FFT / 2 + 1], phase[FFT / 2 + 1];
	int at;
} Pitch;

static float fftCos[FFT / 2], fftSin[FFT / 2], hann[FFT];

static void PitchTables( void )
{
	if ( hann[FFT / 2] > 0 ) return;
	for ( int i = 0; i < FFT / 2; i++ )
	{
		fftCos[i] = (float)cos( 6.283185307179586 * i / FFT );
		fftSin[i] = (float)sin( 6.283185307179586 * i / FFT );
	}
	for ( int i = 0; i < FFT; i++ ) hann[i] = (float)( 0.5 - 0.5 * cos( 6.283185307179586 * i / FFT ) );
}

static void Fft( float* re, float* im, float sign )
{
	for ( int i = 1, j = 0; i < FFT; i++ )
	{
		int bit = FFT >> 1;
		for ( ; j & bit; bit >>= 1 ) j ^= bit;
		j ^= bit;
		if ( i >= j ) continue;
		float t = re[i]; re[i] = re[j]; re[j] = t;
		t = im[i]; im[i] = im[j]; im[j] = t;
	}

	for ( int half = 1; half < FFT; half *= 2 )
	{
		int step = FFT / 2 / half;
		for ( int k = 0; k < half; k++ )
		{
			float c = fftCos[k * step], s = sign * fftSin[k * step];
			for ( int i = k; i < FFT; i += half * 2 )
			{
				float x = re[i + half] * c - im[i + half] * s, y = re[i + half] * s + im[i + half] * c;
				re[i + half] = re[i] - x;
				im[i + half] = im[i] - y;
				re[i] += x;
				im[i] += y;
			}
		}
	}
}

EXPORT Pitch* PitchCreate( void )
{
	PitchTables();
	Pitch* p = (Pitch*)calloc( 1, sizeof( Pitch ) );
	if ( p ) p->at = FFT - HOP;
	return p;
}

EXPORT void PitchDispose( Pitch* p ) { free( p ); }

static void PitchFrame( Pitch* p, float shift )
{
	const float pi = 3.14159265358979f, expected = 2 * pi * HOP / FFT, bin = (float)RATE / FFT;
	float re[FFT], im[FFT], magnitude[FFT / 2 + 1] = { 0 }, frequency[FFT / 2 + 1] = { 0 };
	for ( int i = 0; i < FFT; i++ ) re[i] = p->in[i] * hann[i], im[i] = 0;
	Fft( re, im, -1 );
	for ( int k = 0; k <= FFT / 2; k++ )
	{
		float phase = atan2f( im[k], re[k] ), moved = phase - p->last[k] - k * expected;
		p->last[k] = phase;

		// Into half a turn either way
		moved -= 2 * pi * floorf( moved / ( 2 * pi ) + 0.5f );
		int to = (int)( k * shift );
		if ( to > FFT / 2 ) continue;
		magnitude[to] += 2 * sqrtf( re[k] * re[k] + im[k] * im[k] );
		frequency[to] = ( k * bin + 4 * moved / ( 2 * pi ) * bin ) * shift;
	}

	memset( re, 0, sizeof( re ) );
	memset( im, 0, sizeof( im ) );
	for ( int k = 0; k <= FFT / 2; k++ )
	{
		p->phase[k] = fmodf( p->phase[k] + 2 * pi * ( frequency[k] / bin - k ) / 4 + k * expected, 2 * pi );
		re[k] = magnitude[k] * cosf( p->phase[k] );
		im[k] = magnitude[k] * sinf( p->phase[k] );
	}

	Fft( re, im, 1 );
	for ( int i = 0; i < FFT; i++ ) p->sum[i] += 2 * hann[i] * re[i] / ( FFT / 2 * 4 );
	memcpy( p->out, p->sum, sizeof( p->out ) );
	memmove( p->sum, p->sum + HOP, sizeof( float ) * FFT );
	memmove( p->in, p->in + HOP, sizeof( float ) * ( FFT - HOP ) );
}

EXPORT void PitchProcess( Pitch* p, const float* input, float* output, float pitch )
{
	pitch = MIN( MAX( pitch, 0.25f ), 4 );
	for ( int i = 0; i < FRAMES; i++ )
	{
		float x = input[i];
		output[i] = p->out[p->at - ( FFT - HOP )];
		p->in[p->at++] = x;
		if ( p->at < FFT ) continue;
		p->at = FFT - HOP;
		PitchFrame( p, pitch );
	}
}

// ---- Sounds a game reads itself: CSimplePCMWaveData

typedef struct
{
	int16_t* samples;
	int rate, channels, frames;
} Wave;

EXPORT Wave* WaveCreate( void ) { return (Wave*)calloc( 1, sizeof( Wave ) ); }

EXPORT void WaveDispose( Wave* w )
{
	free( w->samples );
	free( w );
}

static int WaveParse( Wave* w, int format, const void* data, int bytes )
{
	free( w->samples );
	w->samples = DecodeFile( format, data, bytes, &w->rate, &w->channels, &w->frames );
	if ( !w->samples ) w->rate = w->channels = w->frames = 0;
	return w->samples != NULL;
}

EXPORT void WaveParseMp3( Wave* w, const void* data, int bytes ) { WaveParse( w, FormatMp3, data, bytes ); }
EXPORT int WaveParseOgg( Wave* w, const void* data, int bytes ) { return WaveParse( w, FormatVorbis, data, bytes ); }
EXPORT const int16_t* WaveSamples( Wave* w, int* bytes ) { *bytes = w->frames * w->channels * 2; return w->samples; }
EXPORT uint32_t WaveFormat( Wave* w ) { return w->samples ? 1 : 0; }
EXPORT uint32_t WaveRate( Wave* w ) { return (uint32_t)w->rate; }
EXPORT uint32_t WaveChannels( Wave* w ) { return (uint32_t)w->channels; }
EXPORT uint32_t WaveFrames( Wave* w ) { return (uint32_t)w->frames; }
EXPORT uint32_t WaveBits( Wave* w ) { return w->samples ? 16 : 0; }
EXPORT float WaveDuration( Wave* w ) { return w->rate > 0 ? (float)w->frames / w->rate : 0; }

// ---- The device. The mixer's thread writes, the device's reads, and neither waits for the other

#ifdef _WIN32
#include <windows.h>
#include <stdio.h>
typedef volatile LONG64 Counter;
#define LOAD( x ) InterlockedCompareExchange64( &( x ), 0, 0 )
#define STORE( x, v ) InterlockedExchange64( &( x ), ( v ) )
#else
#include <aaudio/AAudio.h>
#include <sys/resource.h>
#include <unistd.h>
#include <pthread.h>
#include <stdatomic.h>
typedef _Atomic int64_t Counter;
#define LOAD( x ) atomic_load_explicit( &( x ), memory_order_acquire )
#define STORE( x, v ) atomic_store_explicit( &( x ), ( v ), memory_order_release )
#endif

// Three quarters of a second: while a game loads, the engine mixes half a second ahead
#define RING 32768
#define TAPS 32

typedef struct
{
	// Frames written and read since the start, and up to where a clear drops them
	Counter written, read, dropped, dead, gaps;

	// The first frames are at the end again, so that TAPS of them always follow each other
	float ring[( RING + TAPS ) * 2];

	// How the mixer's rate becomes the device's: a step of "down" at "up" positions between two frames
	int rate, up, down, phase;
	float* filter;

	int burst, started, missing;
	float last[2], peak;

#ifdef _WIN32
	HANDLE thread;
	FILE* file;
	volatile LONG stop;
#else
	AAudioStream* stream;
	int xruns;
#endif
} Output;

static Counter paused;
static Output* current;

static double Bessel( double x )
{
	double sum = 1, term = 1;
	for ( int i = 1; i < 40; i++ )
	{
		term *= x / ( 2 * i ) * ( x / ( 2 * i ) );
		sum += term;
	}
	return sum;
}

static int SetRate( Output* o, int from, int to )
{
	int a = from, b = to;
	while ( b ) { int t = a % b; a = b; b = t; }
	o->rate = to;
	o->up = to / a;
	o->down = from / a;
	if ( o->up == o->down ) return 1;
	if ( o->up > 1024 ) return 0;
	o->filter = (float*)malloc( sizeof( float ) * o->up * TAPS );
	if ( !o->filter ) return 0;
	double cutoff = MIN( 1.0, (double)to / from ) * 0.94;
	for ( int phase = 0; phase < o->up; phase++ )
	{
		double sum = 0;
		float* row = o->filter + phase * TAPS;
		for ( int i = 0; i < TAPS; i++ )
		{
			double x = i - ( TAPS / 2 - 1 ) - (double)phase / o->up, w = x / ( TAPS / 2 );
			double sinc = fabs( x ) < 1e-9 ? 1 : sin( 3.14159265358979 * x * cutoff ) / ( 3.14159265358979 * x * cutoff );
			double value = fabs( w ) < 1 ? sinc * Bessel( 8 * sqrt( 1 - w * w ) ) : 0;
			row[i] = (float)value;
			sum += value;
		}
		for ( int i = 0; i < TAPS; i++ ) row[i] = (float)( row[i] / sum );
	}
	return 1;
}

static void Pull( Output* o, float* output, int frames )
{
	int64_t read = LOAD( o->read ), written = LOAD( o->written ), dropped = LOAD( o->dropped );
	if ( dropped > read ) read = MIN( dropped, written );
	int need = o->filter ? TAPS : 1, i = 0;
	if ( !LOAD( paused ) )
	{
		for ( ; i < frames && written - read >= need; i++ )
		{
			const float* in = o->ring + ( read & ( RING - 1 ) ) * 2;
			float left = 0, right = 0;
			if ( o->filter )
			{
				const float* row = o->filter + o->phase * TAPS;
				for ( int k = 0; k < TAPS; k++ )
				{
					left += in[2 * k] * row[k];
					right += in[2 * k + 1] * row[k];
				}
				o->phase += o->down;
				while ( o->phase >= o->up ) o->phase -= o->up, read++;
			}
			else
			{
				left = in[0];
				right = in[1];
				read++;
			}

			o->last[0] = output[2 * i] = left;
			o->last[1] = output[2 * i + 1] = right;
			float loudest = MAX( fabsf( left ), fabsf( right ) );
			if ( loudest > o->peak ) o->peak = loudest;
		}
		if ( i > 0 ) o->started = 1, o->missing = 0;
	}

	// Nothing to play. Fading out what was last there doesn't click
	if ( i < frames && o->started && !o->missing && !LOAD( paused ) ) o->missing = 1, STORE( o->gaps, LOAD( o->gaps ) + 1 );
	for ( ; i < frames; i++ )
	{
		output[2 * i] = o->last[0] *= 0.99f;
		output[2 * i + 1] = o->last[1] *= 0.99f;
	}
	STORE( o->read, read );
}

EXPORT int OutputQueued( Output* o )
{
	if ( LOAD( o->dead ) ) return -1;
	int64_t read = MAX( LOAD( o->read ), LOAD( o->dropped ) );
	return (int)( LOAD( o->written ) - read );
}

EXPORT void OutputSubmit( Output* o, const float* samples, int frames )
{
#ifndef _WIN32
	// The mixer's thread goes before others, as Android's own sound threads do. .NET's priorities do nothing there
	static __thread int first = 1;
	if ( first ) first = 0, setpriority( PRIO_PROCESS, (id_t)gettid(), -16 );
#endif

	int64_t written = LOAD( o->written );
	if ( written + frames - LOAD( o->read ) > RING - TAPS ) return;
	for ( int i = 0; i < frames; i++ )
	{
		int at = (int)( ( written + i ) & ( RING - 1 ) );
		o->ring[2 * at] = samples[2 * i];
		o->ring[2 * at + 1] = samples[2 * i + 1];
		if ( at >= TAPS ) continue;
		o->ring[2 * ( at + RING )] = samples[2 * i];
		o->ring[2 * ( at + RING ) + 1] = samples[2 * i + 1];
	}
	STORE( o->written, written + frames );
}

EXPORT void OutputClear( Output* o ) { STORE( o->dropped, LOAD( o->written ) ); }
EXPORT void OutputPause( int pause ) { STORE( paused, pause ); }

EXPORT void OutputReport( float* report )
{
	memset( report, 0, sizeof( float ) * 4 );
	Output* o = current;
	if ( !o ) return;
	report[0] = (float)o->rate;
	report[1] = (float)o->burst;
	report[2] = (float)LOAD( o->gaps );
	report[3] = o->peak;
	STORE( o->gaps, 0 );
	o->peak = 0;
}

static void Discard( Output* o )
{
	if ( current == o ) current = NULL;
	free( o->filter );
	free( o );
}

#ifdef _WIN32

// A PC has engine2 for its speakers. This takes the sound as fast as speakers would, into the file SBOX_AUDIO_WAV names
static DWORD WINAPI Record( void* argument )
{
	Output* o = (Output*)argument;
	LARGE_INTEGER frequency, start, now;
	QueryPerformanceFrequency( &frequency );
	QueryPerformanceCounter( &start );
	int64_t done = 0;
	while ( !o->stop )
	{
		Sleep( 2 );
		QueryPerformanceCounter( &now );
		float block[256 * 2];
		int16_t out[256 * 2];
		while ( ( done + 256 ) * frequency.QuadPart <= ( now.QuadPart - start.QuadPart ) * o->rate )
		{
			Pull( o, block, 256 );
			done += 256;
			if ( !o->file ) continue;
			for ( int i = 0; i < 512; i++ ) out[i] = (int16_t)( MIN( MAX( block[i], -1 ), 1 ) * 32767 );
			fwrite( out, sizeof( out ), 1, o->file );
		}
	}
	return 0;
}

EXPORT void OutputClose( Output* o )
{
	o->stop = 1;
	WaitForSingleObject( o->thread, INFINITE );
	CloseHandle( o->thread );
	if ( o->file )
	{
		uint32_t size = (uint32_t)ftell( o->file ), rest = size - 8, data = size - 44;
		fseek( o->file, 4, SEEK_SET );
		fwrite( &rest, 4, 1, o->file );
		fseek( o->file, 40, SEEK_SET );
		fwrite( &data, 4, 1, o->file );
		fclose( o->file );
	}
	Discard( o );
}

EXPORT Output* OutputOpen( uint32_t device, int rate )
{
	Output* o = (Output*)calloc( 1, sizeof( Output ) );
	if ( !o || !SetRate( o, rate, 48000 ) ) return free( o ), NULL;
	o->burst = 256;
	char path[MAX_PATH];
	if ( GetEnvironmentVariableA( "SBOX_AUDIO_WAV", path, MAX_PATH ) > 0 ) o->file = fopen( path, "wb" );
	if ( o->file )
	{
		struct { char riff[4]; uint32_t size; char wave[8]; uint32_t header; uint16_t format, channels; uint32_t rate, second; uint16_t frame, bits; char data[4]; uint32_t bytes; } h =
			{ { 'R', 'I', 'F', 'F' }, 0, { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }, 16, 1, 2, 48000, 192000, 4, 16, { 'd', 'a', 't', 'a' }, 0 };
		fwrite( &h, 44, 1, o->file );
	}
	o->thread = CreateThread( NULL, 0, Record, o, 0, NULL );
	current = o;
	return o;
}

EXPORT int OutputResume( Output* o ) { return !LOAD( o->dead ); }

#else

static aaudio_data_callback_result_t OnData( AAudioStream* stream, void* argument, void* data, int32_t frames )
{
	Output* o = (Output*)argument;
	Pull( o, (float*)data, frames );

	// The least delay that doesn't stutter is found by trying
	int xruns = AAudioStream_getXRunCount( stream );
	if ( xruns > o->xruns )
	{
		o->xruns = xruns;
		AAudioStream_setBufferSizeInFrames( stream, AAudioStream_getBufferSizeInFrames( stream ) + o->burst );
	}
	return AAUDIO_CALLBACK_RESULT_CONTINUE;
}

// Headphones were plugged in or out, for one. It can't be closed from here: the engine sees it's dead and opens another
static void OnError( AAudioStream* stream, void* argument, aaudio_result_t error ) { STORE( ( (Output*)argument )->dead, 1 ); }

EXPORT void OutputClose( Output* o )
{
	AAudioStream_requestStop( o->stream );
	AAudioStream_close( o->stream );
	Discard( o );
}

static int OpenStream( Output* o, int rate, int from )
{
	AAudioStreamBuilder* builder;
	if ( AAudio_createStreamBuilder( &builder ) != AAUDIO_OK ) return 0;
	AAudioStreamBuilder_setFormat( builder, AAUDIO_FORMAT_PCM_FLOAT );
	AAudioStreamBuilder_setChannelCount( builder, 2 );
	AAudioStreamBuilder_setUsage( builder, AAUDIO_USAGE_GAME );
	AAudioStreamBuilder_setPerformanceMode( builder, AAUDIO_PERFORMANCE_MODE_LOW_LATENCY );
	if ( rate > 0 ) AAudioStreamBuilder_setSampleRate( builder, rate );
	AAudioStreamBuilder_setDataCallback( builder, OnData, o );
	AAudioStreamBuilder_setErrorCallback( builder, OnError, o );
	aaudio_result_t result = AAudioStreamBuilder_openStream( builder, &o->stream );
	AAudioStreamBuilder_delete( builder );
	if ( result != AAUDIO_OK ) return 0;

	// The device's own rate has the least delay. It's 48000 on a Quest
	if ( AAudioStream_getChannelCount( o->stream ) == 2 && AAudioStream_getFormat( o->stream ) == AAUDIO_FORMAT_PCM_FLOAT && SetRate( o, from, AAudioStream_getSampleRate( o->stream ) ) ) return 1;
	AAudioStream_close( o->stream );
	return 0;
}

EXPORT Output* OutputOpen( uint32_t device, int rate )
{
	Output* o = (Output*)calloc( 1, sizeof( Output ) );
	if ( !o ) return NULL;
	if ( !OpenStream( o, 0, rate ) && !OpenStream( o, rate, rate ) ) return free( o ), NULL;
	o->burst = MAX( AAudioStream_getFramesPerBurst( o->stream ), 1 );
	AAudioStream_setBufferSizeInFrames( o->stream, o->burst * 2 );
	current = o;
	return o;
}

EXPORT int OutputResume( Output* o )
{
	if ( LOAD( o->dead ) ) return 0;
	aaudio_stream_state_t state = AAudioStream_getState( o->stream );
	if ( state == AAUDIO_STREAM_STATE_STARTED || state == AAUDIO_STREAM_STATE_STARTING ) return 1;
	return AAudioStream_requestStart( o->stream ) == AAUDIO_OK;
}

#endif

// ---- The microphone. Opening one takes longer than a frame has, so a thread of its own does that, and closes it while the
// headset is off

#define HEARD 16384

typedef struct
{
	Counter written, quit, dead;
	int64_t read;
	float ring[HEARD];
	int rate;
#ifdef _WIN32
	int16_t* sound;
	int frames;
#else
	AAudioStream* stream;
#endif
} Microphone;

// Of the last one, for the log
static Counter microphoneOpen, microphoneError, microphoneHeard;

static void Hear( Microphone* m, const float* samples, int frames )
{
	int64_t written = LOAD( m->written );
	for ( int i = 0; i < frames; i++ ) m->ring[( written + i ) & ( HEARD - 1 )] = samples[i];
	STORE( m->written, written + frames );
	STORE( microphoneHeard, LOAD( microphoneHeard ) + frames );
}

// Never waits. What's older than a fifth of a second is left out
EXPORT int MicrophoneRead( Microphone* m, float* samples, int most )
{
	int64_t written = LOAD( m->written );
	if ( LOAD( paused ) ) m->read = written;
	if ( written - m->read > m->rate / 5 ) m->read = written - m->rate / 5;
	int count = (int)MIN( written - m->read, most );
	for ( int i = 0; i < count; i++ ) samples[i] = m->ring[( m->read + i ) & ( HEARD - 1 )];
	m->read += count;
	return count;
}

// Its thread frees it
EXPORT void MicrophoneClose( Microphone* m ) { STORE( m->quit, 1 ); }

// Whether it's open, the error if it couldn't be, and the frames heard since the last time
EXPORT void MicrophoneReport( int* report )
{
	report[0] = (int)LOAD( microphoneOpen );
	report[1] = (int)LOAD( microphoneError );
	report[2] = (int)LOAD( microphoneHeard );
	STORE( microphoneHeard, 0 );
}

#ifdef _WIN32

// On a PC the file SBOX_MICROPHONE_WAV names is said over and over: 16 bits, one channel, at the rate that's asked for
static DWORD WINAPI Attend( void* argument )
{
	Microphone* m = (Microphone*)argument;
	LARGE_INTEGER frequency, start, now;
	QueryPerformanceFrequency( &frequency );
	QueryPerformanceCounter( &start );
	int64_t done = 0;
	STORE( microphoneOpen, 1 );
	while ( !LOAD( m->quit ) )
	{
		Sleep( 5 );
		QueryPerformanceCounter( &now );
		for ( ; ( done + 240 ) * frequency.QuadPart <= ( now.QuadPart - start.QuadPart ) * m->rate; done += 240 )
		{
			float block[240];
			for ( int i = 0; i < 240; i++ ) block[i] = m->sound[( done + i ) % m->frames] / 32768.0f;
			if ( !LOAD( paused ) ) Hear( m, block, 240 );
		}
	}
	STORE( microphoneOpen, 0 );
	free( m->sound );
	free( m );
	return 0;
}

EXPORT Microphone* MicrophoneOpen( int rate )
{
	char path[MAX_PATH];
	if ( GetEnvironmentVariableA( "SBOX_MICROPHONE_WAV", path, MAX_PATH ) == 0 ) return NULL;
	FILE* file = fopen( path, "rb" );
	if ( !file ) return NULL;
	fseek( file, 0, SEEK_END );
	long bytes = ftell( file ) - 44;
	Microphone* m = bytes > 1 ? (Microphone*)calloc( 1, sizeof( Microphone ) ) : NULL;
	if ( m )
	{
		m->rate = rate;
		m->frames = bytes / 2;
		m->sound = (int16_t*)calloc( m->frames, 2 );
		fseek( file, 44, SEEK_SET );
		fread( m->sound, 2, m->frames, file );
		CloseHandle( CreateThread( NULL, 0, Attend, m, 0, NULL ) );
	}
	fclose( file );
	return m;
}

#else

static aaudio_data_callback_result_t OnHeard( AAudioStream* stream, void* argument, void* data, int32_t frames )
{
	Hear( (Microphone*)argument, (const float*)data, frames );
	return AAUDIO_CALLBACK_RESULT_CONTINUE;
}

static void OnMicrophoneError( AAudioStream* stream, void* argument, aaudio_result_t error ) { STORE( ( (Microphone*)argument )->dead, 1 ); }

static int StartMicrophone( Microphone* m )
{
	// The first leaves out what the headset's own speakers play, so that others don't hear themselves
	const aaudio_input_preset_t presets[] = { AAUDIO_INPUT_PRESET_VOICE_COMMUNICATION, AAUDIO_INPUT_PRESET_VOICE_RECOGNITION };
	STORE( m->dead, 0 );
	for ( int i = 0; i < 2; i++ )
	{
		AAudioStreamBuilder* builder;
		if ( AAudio_createStreamBuilder( &builder ) != AAUDIO_OK ) return 0;
		AAudioStreamBuilder_setDirection( builder, AAUDIO_DIRECTION_INPUT );
		AAudioStreamBuilder_setFormat( builder, AAUDIO_FORMAT_PCM_FLOAT );
		AAudioStreamBuilder_setChannelCount( builder, 1 );
		AAudioStreamBuilder_setSampleRate( builder, m->rate );
		AAudioStreamBuilder_setInputPreset( builder, presets[i] );
		AAudioStreamBuilder_setDataCallback( builder, OnHeard, m );
		AAudioStreamBuilder_setErrorCallback( builder, OnMicrophoneError, m );
		aaudio_result_t result = AAudioStreamBuilder_openStream( builder, &m->stream );
		AAudioStreamBuilder_delete( builder );
		if ( result != AAUDIO_OK ) m->stream = NULL;
		else
		{
			if ( AAudioStream_getSampleRate( m->stream ) != m->rate || AAudioStream_getChannelCount( m->stream ) != 1 || AAudioStream_getFormat( m->stream ) != AAUDIO_FORMAT_PCM_FLOAT ) result = AAUDIO_ERROR_INVALID_FORMAT;
			else result = AAudioStream_requestStart( m->stream );
			if ( result == AAUDIO_OK )
			{
				STORE( microphoneError, 0 );
				STORE( microphoneOpen, 1 );
				return 1;
			}
			AAudioStream_close( m->stream );
			m->stream = NULL;
		}
		STORE( microphoneError, result );
	}
	return 0;
}

static void StopMicrophone( Microphone* m )
{
	if ( !m->stream ) return;
	AAudioStream_requestStop( m->stream );
	AAudioStream_close( m->stream );
	m->stream = NULL;
	STORE( microphoneOpen, 0 );
}

static void* Attend( void* argument )
{
	Microphone* m = (Microphone*)argument;
	int wait = 0;
	while ( !LOAD( m->quit ) )
	{
		int off = LOAD( paused ) != 0;
		if ( off || LOAD( m->dead ) ) StopMicrophone( m );
		if ( wait > 0 ) wait--;
		else if ( !off && !m->stream && !StartMicrophone( m ) ) wait = 100;
		usleep( 10000 );
	}
	StopMicrophone( m );
	free( m );
	return NULL;
}

EXPORT Microphone* MicrophoneOpen( int rate )
{
	Microphone* m = (Microphone*)calloc( 1, sizeof( Microphone ) );
	if ( !m ) return NULL;
	m->rate = rate;
	pthread_t thread;
	if ( pthread_create( &thread, NULL, Attend, m ) != 0 ) return free( m ), NULL;
	pthread_detach( thread );
	return m;
}

#endif
