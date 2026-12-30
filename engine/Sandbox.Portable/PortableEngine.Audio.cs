using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NativeEngine;
using Sandbox.Audio;
using Sandbox.Engine;

namespace Sandbox.Portable;

/// <summary>
/// Sound. The mixer is C#, what it needs beside it is in audio.c: decoders, Steam Audio, the rest of the effects and the device.
/// </summary>
static unsafe partial class PortableEngine
{
	static IntPtr audio;

	/// <summary>
	/// Whether there's anything to hear sounds with.
	/// </summary>
	public static bool HasAudio => audio != IntPtr.Zero;

	/// <param name="library">The path or name of the library audio.c makes. Without it the sounds of a game are silent.</param>
	public static void InstallAudio( string library )
	{
		AudioRead.__N.AudioRead_Begin = &BeginRead;
		AudioRead.__N.AudioRead_IsComplete = &ReadIsComplete;
		AudioRead.__N.AudioRead_Size = &ReadSize;
		AudioRead.__N.AudioRead_CopyTo = &ReadCopyTo;
		AudioRead.__N.AudioRead_Dispose = &HandleRelease;

		// What moves a mouth to any sound isn't made for this. Sounds compiled with their mouth shapes have them all the same
		OVRLipSyncGlobal.__N.globalOVRLipSync_ovrLipSync_CreateContextEx = (delegate* unmanaged< out uint, long, int, int, long >)(delegate* unmanaged< uint*, long, int, int, long >)&NoLipSync;
		OVRLipSyncGlobal.__N.globalOVRLipSync_ovrLipSync_DestroyContext = &LipSyncDone;
		OVRLipSyncGlobal.__N.globalOVRLipSync_ovrLipSync_ProcessFrameEx = (delegate* unmanaged< uint, IntPtr, int, long, ref OVRLipSync.Frame, long >)(delegate* unmanaged< uint, IntPtr, int, long, IntPtr, long >)&StillMouth;

		try
		{
			if ( library is not null ) audio = NativeLibrary.Load( library, typeof( PortableEngine ).Assembly, null );
		}
		catch ( Exception e ) when ( e is DllNotFoundException or BadImageFormatException )
		{
			Warn( $"There's no sound: {e.Message}" );
		}

		InstallVoice();
		if ( !HasAudio )
		{
			AudioDecoder.__N.AudioDecoder_Open = &NoDecoder;
			AudioNative.__N.AudioNative_Initialize = &StartsNot;

			// Voices are sounds without a file, so they get as far as being placed around the player
			BinauralEffect.snd_steamaudio = false;
			return;
		}

		AudioDecoder.__N.AudioDecoder_Open = (delegate* unmanaged< int, int, int, int, IntPtr, int, IntPtr, int, IntPtr, int, IntPtr >)Audio( "DecoderOpen" );
		AudioDecoder.__N.AudioDecoder_Seek = (delegate* unmanaged< IntPtr, int, int >)Audio( "DecoderSeek" );
		AudioDecoder.__N.AudioDecoder_Read = (delegate* unmanaged< IntPtr, IntPtr, int, int >)Audio( "DecoderRead" );
		AudioDecoder.__N.AudioDecoder_Dispose = (delegate* unmanaged< IntPtr, void >)Audio( "DecoderDispose" );
		NativeEngine.OpusDecoder.__N.OpusDecoder_Open = (delegate* unmanaged< int, int, IntPtr >)Audio( "OpusOpen" );
		NativeEngine.OpusDecoder.__N.OpusDecoder_Decode = (delegate* unmanaged< IntPtr, IntPtr, int, IntPtr, int, int >)Audio( "OpusDecode" );
		NativeEngine.OpusDecoder.__N.OpusDecoder_Close = (delegate* unmanaged< IntPtr, void >)Audio( "OpusClose" );

		CSimplePCMWaveData.__N.CSmplPCMWvDt_Create = (delegate* unmanaged< IntPtr >)Audio( "WaveCreate" );
		CSimplePCMWaveData.__N.CSmplPCMWvDt_Dispose = (delegate* unmanaged< IntPtr, void >)Audio( "WaveDispose" );
		CSimplePCMWaveData.__N.CSmplPCMWvDt_ParseMP3File = (delegate* unmanaged< IntPtr, IntPtr, int, void >)Audio( "WaveParseMp3" );
		CSimplePCMWaveData.__N.CSmplPCMWvDt_ParseOGGFile = (delegate* unmanaged< IntPtr, IntPtr, int, int >)Audio( "WaveParseOgg" );
		CSimplePCMWaveData.__N.CSmplPCMWvDt_TakePCMData = &TakeWave;
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_nFormat = (delegate* unmanaged[SuppressGCTransition]< IntPtr, uint >)Audio( "WaveFormat" );
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_nSampleRate = (delegate* unmanaged[SuppressGCTransition]< IntPtr, uint >)Audio( "WaveRate" );
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_nChannels = (delegate* unmanaged[SuppressGCTransition]< IntPtr, uint >)Audio( "WaveChannels" );
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_nSampleCount = (delegate* unmanaged[SuppressGCTransition]< IntPtr, uint >)Audio( "WaveFrames" );
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_nBits = (delegate* unmanaged[SuppressGCTransition]< IntPtr, uint >)Audio( "WaveBits" );
		CSimplePCMWaveData.__N.Get__CSmplPCMWvDt_m_flDuration = (delegate* unmanaged[SuppressGCTransition]< IntPtr, float >)Audio( "WaveDuration" );

		var error = ((delegate* unmanaged< int >)Audio( "EffectsStart" ))();
		if ( error != 0 ) Warn( $"Steam Audio doesn't start ({error}): sounds aren't placed around the player" );
		CBinauralEffect.__N.CBinauralEffect_Create = (delegate* unmanaged[SuppressGCTransition]< IntPtr >)Audio( "BinauralCreate" );
		CBinauralEffect.__N.CBinauralEffect_Dispose = (delegate* unmanaged[SuppressGCTransition]< IntPtr, void >)Audio( "BinauralDispose" );
		CBinauralEffect.__N.CBinauralEffect_Apply = (delegate* unmanaged[SuppressGCTransition]< IntPtr, Vector3*, float, int, ref MixBufferView, ref MixBufferView, void >)Audio( "BinauralApply" );
		CDirectEffect.__N.CDirectEffect_Create = (delegate* unmanaged[SuppressGCTransition]< IntPtr >)Audio( "DirectCreate" );
		CDirectEffect.__N.CDirectEffect_Dispose = (delegate* unmanaged[SuppressGCTransition]< IntPtr, void >)Audio( "DirectDispose" );
		CDirectEffect.__N.CDirectEffect_Apply = (delegate* unmanaged[SuppressGCTransition]< IntPtr, float, float, float, float, float, float, float, float, ref MixBufferView, ref MixBufferView, void >)Audio( "DirectApply" );
		CReverbEffect.__N.CReverbEffect_Create = (delegate* unmanaged[SuppressGCTransition]< IntPtr >)Audio( "ReverbCreate" );
		CReverbEffect.__N.CReverbEffect_Dispose = (delegate* unmanaged[SuppressGCTransition]< IntPtr, void >)Audio( "ReverbDispose" );
		CReverbEffect.__N.CReverbEffect_Apply = (delegate* unmanaged[SuppressGCTransition]< IntPtr, float, float, float, ref MixBufferView, ref MixBufferView, void >)Audio( "ReverbApply" );
		PitchShift.__N.CPitchShiftFFT_Create = (delegate* unmanaged< IntPtr >)Audio( "PitchCreate" );
		PitchShift.__N.CPitchShiftFFT_Dispose = (delegate* unmanaged< IntPtr, void >)Audio( "PitchDispose" );
		PitchShift.__N.CPitchShiftFFT_Process = (delegate* unmanaged< IntPtr, IntPtr, IntPtr, float, void >)Audio( "PitchProcess" );
		global::DspInstance.__N.DspInstance_Create = (delegate* unmanaged< int, int, IntPtr, IntPtr, IntPtr >)Audio( "DspCreate" );
		global::DspInstance.__N.DspInstance_Dispose = (delegate* unmanaged< IntPtr, void >)Audio( "DspDispose" );
		global::DspInstance.__N.DspInstance_ProcessChannel = (delegate* unmanaged< IntPtr, IntPtr, IntPtr, int, void >)Audio( "DspProcess" );

		AudioNative.__N.AudioNative_Initialize = &Starts;
		AudioNative.__N.AudioNative_Shutdown = &Nothing;
		AudioNative.__N.AudioNative_Open = (delegate* unmanaged< uint, int, IntPtr >)Audio( "OutputOpen" );
		AudioNative.__N.AudioNative_Close = (delegate* unmanaged< IntPtr, void >)Audio( "OutputClose" );
		AudioNative.__N.AudioNative_Resume = (delegate* unmanaged< IntPtr, int >)Audio( "OutputResume" );
		AudioNative.__N.AudioNative_QueuedFrames = (delegate* unmanaged< IntPtr, int >)Audio( "OutputQueued" );
		AudioNative.__N.AudioNative_Submit = (delegate* unmanaged< IntPtr, IntPtr, int, void >)Audio( "OutputSubmit" );
		AudioNative.__N.AudioNative_ClearBuffer = (delegate* unmanaged< IntPtr, void >)Audio( "OutputClear" );
		AudioNative.__N.AudioNative_GetDevices = (delegate* unmanaged< out int, IntPtr >)(delegate* unmanaged< int*, IntPtr >)&OnlyTheDefault;
		AudioNative.__N.AudioNative_FreeDevices = &Forget;
	}

	static IntPtr Audio( string name ) => NativeLibrary.GetExport( audio, name );

	/// <summary>
	/// What the device played since the last time: its rate, frames a burst, the gaps it had because the mixer was late and
	/// the loudest sample.
	/// </summary>
	public static (int Rate, int Burst, int Gaps, float Peak) AudioReport()
	{
		var report = stackalloc float[4];
		if ( HasAudio ) ((delegate* unmanaged< float*, void >)Audio( "OutputReport" ))( report );
		return ((int)report[0], (int)report[1], (int)report[2], report[3]);
	}

	/// <summary>
	/// The headset is off or shows something else: be quiet until it's back.
	/// </summary>
	public static void PauseAudio( bool pause )
	{
		if ( HasAudio ) ((delegate* unmanaged< int, void >)Audio( "OutputPause" ))( pause ? 1 : 0 );
	}

	[UnmanagedCallersOnly] static IntPtr NoDecoder( int format, int rate, int channels, int frames, IntPtr data, int bytes, IntPtr header, int headerSize, IntPtr seek, int count ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static int Starts() => 1;
	[UnmanagedCallersOnly] static int StartsNot() => 0;
	[UnmanagedCallersOnly] static void Forget( IntPtr memory ) { }
	[UnmanagedCallersOnly] static long LipSyncDone( uint context ) => 0;
	[UnmanagedCallersOnly] static long StillMouth( uint context, IntPtr samples, int count, long type, IntPtr frame ) => 0;

	[UnmanagedCallersOnly]
	static long NoLipSync( uint* context, long provider, int rate, int acceleration )
	{
		*context = 0;
		return 0;
	}

	[UnmanagedCallersOnly]
	static IntPtr OnlyTheDefault( int* count )
	{
		*count = 0;
		return IntPtr.Zero;
	}

	/// <summary>
	/// A sound's file, read while the scene goes on.
	/// </summary>
	[UnmanagedCallersOnly]
	static IntPtr BeginRead( IntPtr path ) => Try( () =>
	{
		var name = Text.From( path );
		var files = GlobalContext.Current.FileMount;
		return files is null || !files.FileExists( name ) ? IntPtr.Zero : Handle.Make( Task.Run( () => files.ReadAllBytes( name ).ToArray() ) );
	}, IntPtr.Zero, "Reading a sound" );

	/// <summary>What was read, nothing when it couldn't be.</summary>
	static byte[] Bytes( IntPtr read ) => Handle.Get<Task<byte[]>>( read ) is { IsCompletedSuccessfully: true } task ? task.Result : [];

	[UnmanagedCallersOnly] static int ReadIsComplete( IntPtr read ) => Handle.Get<Task<byte[]>>( read ) is { IsCompleted: false } ? 0 : 1;
	[UnmanagedCallersOnly] static int ReadSize( IntPtr read ) => Bytes( read ).Length;

	[UnmanagedCallersOnly]
	static int ReadCopyTo( IntPtr read, IntPtr to, int size )
	{
		var bytes = Bytes( read );
		if ( bytes.Length == 0 || size > bytes.Length ) return 0;
		bytes.AsSpan( 0, size ).CopyTo( new Span<byte>( (void*)to, size ) );
		return 1;
	}

	/// <summary>As InteropData, with bytes the engine frees.</summary>
	struct OwnedBytes
	{
		public IntPtr Data;
		public int Length;
		public uint NeedsFree;
	}

	[UnmanagedCallersOnly]
	static InteropData TakeWave( IntPtr wave )
	{
		int length;
		var samples = ((delegate* unmanaged< IntPtr, int*, IntPtr >)Audio( "WaveSamples" ))( wave, &length );
		if ( length <= 0 ) return default;
		var bytes = new OwnedBytes { Data = InteropMemory.Alloc( (ulong)length ), Length = length, NeedsFree = 1 };
		Buffer.MemoryCopy( (void*)samples, (void*)bytes.Data, length, length );
		return Unsafe.BitCast<OwnedBytes, InteropData>( bytes );
	}
}
