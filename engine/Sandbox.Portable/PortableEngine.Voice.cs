using System.Diagnostics;
using System.Runtime.InteropServices;
using NativeEngine;
using Sandbox.Audio;

namespace Sandbox.Portable;

/// <summary>
/// The microphone, and how voices are packed. When to listen, how loud it is and who hears it is VoiceManager's and VoiceChat's.
/// </summary>
static unsafe partial class PortableEngine
{
	/// <summary>
	/// Whether the player lets the app use the microphone, asked when the game wants to listen. It can ask them, and say yes later.
	/// </summary>
	public static Func<bool> MayListen { get; set; }

	// When it was last wanted and couldn't be had. VoiceManager doesn't try again by itself
	static long refused;

	static void InstallVoice()
	{
		VoiceGlue.__N.VoiceGlue_GetRecordingDeviceCount = &MicrophoneCount;
		VoiceGlue.__N.VoiceGlue_GetRecordingDeviceName = &MicrophoneName;
		VoiceGlue.__N.VoiceGlue_GetDefaultRecordingDeviceName = &DefaultMicrophone;
		VoiceGlue.__N.VoiceGlue_OpenCapture = &OpenMicrophone;
		if ( !HasAudio )
		{
			// It opens neither the microphone nor a decoder, and doesn't use the rest without them
			VoiceGlue.__N.VoiceGlue_CreateEncoder = &NoEncoder;
			VoiceGlue.__N.VoiceGlue_CreateDecoder = &NoVoice;
			return;
		}

		VoiceGlue.__N.VoiceGlue_CloseCapture = (delegate* unmanaged< IntPtr, void >)Audio( "MicrophoneClose" );
		VoiceGlue.__N.VoiceGlue_ReadCapture = (delegate* unmanaged< IntPtr, IntPtr, int, int >)Audio( "MicrophoneRead" );
		VoiceGlue.__N.VoiceGlue_CreateEncoder = (delegate* unmanaged< int, int, IntPtr >)Audio( "VoiceEncoderOpen" );
		VoiceGlue.__N.VoiceGlue_DestroyEncoder = (delegate* unmanaged< IntPtr, void >)Audio( "VoiceEncoderClose" );
		VoiceGlue.__N.VoiceGlue_Encode = (delegate* unmanaged< IntPtr, IntPtr, int, IntPtr, int, int >)Audio( "VoiceEncode" );
		VoiceGlue.__N.VoiceGlue_CreateDecoder = (delegate* unmanaged< int, IntPtr >)Audio( "VoiceDecoderOpen" );
		VoiceGlue.__N.VoiceGlue_DestroyDecoder = (delegate* unmanaged< IntPtr, void >)Audio( "OpusClose" );
		VoiceGlue.__N.VoiceGlue_Decode = (delegate* unmanaged< IntPtr, IntPtr, int, IntPtr, int, int >)Audio( "OpusDecode" );
	}

	/// <summary>
	/// Let the engine try the microphone again a second after it couldn't be had: the player may have said yes by now.
	/// </summary>
	public static void RetryMicrophone()
	{
		if ( refused == 0 || Stopwatch.GetElapsedTime( refused ).TotalSeconds < 1 ) return;
		refused = 0;
		VoiceManager.OnAudioDevicesChanged();
	}

	/// <summary>
	/// Whether the microphone is open, the error if it couldn't be opened, and how much it heard since the last time, in seconds.
	/// </summary>
	public static (bool Open, int Error, float Heard) MicrophoneReport()
	{
		var report = stackalloc int[3];
		if ( HasAudio ) ((delegate* unmanaged< int*, void >)Audio( "MicrophoneReport" ))( report );
		return (report[0] != 0, report[1], report[2] / (float)VoiceManager.SampleRate);
	}

	const string Microphone = "Microphone";

	[UnmanagedCallersOnly] static int MicrophoneCount() => HasAudio ? 1 : 0;
	[UnmanagedCallersOnly] static InteropData MicrophoneName( int index ) => Text.To( Microphone );
	[UnmanagedCallersOnly] static InteropData DefaultMicrophone() => Text.To( HasAudio ? Microphone : "" );
	[UnmanagedCallersOnly] static IntPtr NoEncoder( int rate, int bitrate ) => IntPtr.Zero;
	[UnmanagedCallersOnly] static IntPtr NoVoice( int rate ) => IntPtr.Zero;

	[UnmanagedCallersOnly]
	static IntPtr OpenMicrophone( IntPtr name, int rate ) => Try( () =>
	{
		var microphone = HasAudio && MayListen?.Invoke() != false ? ((delegate* unmanaged< int, IntPtr >)Audio( "MicrophoneOpen" ))( rate ) : IntPtr.Zero;
		if ( microphone == IntPtr.Zero ) refused = Stopwatch.GetTimestamp();
		return microphone;
	}, IntPtr.Zero, "Opening the microphone" );
}
