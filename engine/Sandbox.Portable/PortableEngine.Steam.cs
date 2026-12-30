using System.Runtime.InteropServices;

namespace Sandbox.Portable;

static unsafe partial class PortableEngine
{
	/// <summary>
	/// There's no Steam, and the engine asks before it uses most of it. What it doesn't ask about does nothing.
	/// </summary>
	static void InstallSteam()
	{
		SteamNative.User.__N.Steam_User_IsAvailable = &Never;
		SteamNative.Friends.__N.Steam_Friends_IsAvailable = &Never;
		SteamNative.GameServer.__N.Steam_GameServer_IsAvailable = &Never;
		SteamNative.Matchmaking.__N.Steam_Matchmaking_IsAvailable = &Never;
		SteamNative.NetworkingMessages.__N.StmNtwrkng_Messages_IsAvailable = &Never;
		SteamNative.NetworkingSockets.__N.StmNtwrkng_Sockets_IsAvailable = &Never;
		SteamNative.NetworkingUtils.__N.StmNtwrkng_Utils_SetSendRate = &NoSendRate;
		SteamNative.NetworkingUtils.__N.StmNtwrkng_Utils_SetSimulatedNetworkConditions = &NoConditions;
		SteamNative.Utils.__N.Steam_Utils_InitFilterText = &Never;
		SteamNative.Utils.__N.Steam_Utils_FilterText = &Unfiltered;
	}

	// The engine takes these as done, so it doesn't ask in every frame
	[UnmanagedCallersOnly] static int NoSendRate( int bytes ) => 1;
	[UnmanagedCallersOnly] static int NoConditions( int delay, int loss ) => 1;
	[UnmanagedCallersOnly] static int Never() => 0;
	[UnmanagedCallersOnly] static InteropData Unfiltered( long context, ulong player, IntPtr text ) => Text.To( Text.From( text ) );
}
