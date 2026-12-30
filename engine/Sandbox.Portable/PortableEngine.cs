using System.Runtime.InteropServices;

namespace Sandbox.Portable;

/// <summary>
/// Fills in the functions the engine calls in engine2, so that it runs where there is no engine2. Only what a scene needs is here.
/// Any other function throws when it's called, with the caller in the stack.
/// </summary>
internal static unsafe partial class PortableEngine
{
	static IntPtr library;

	/// <summary>
	/// Where warnings about what can't be done here go.
	/// </summary>
	public static Action<string> Warn { get; set; } = message => Internal.GlobalSystemNamespace.Log.Warning( message );

	/// <param name="nativeLibrary">The path or name of the library portable.c makes.</param>
	public static void Install( string nativeLibrary )
	{
		if ( library != IntPtr.Zero ) return;
		library = NativeLibrary.Load( nativeLibrary, typeof( PortableEngine ).Assembly, null );

		Handle.SizeOf = (delegate* unmanaged< int, int >)Native( "SizeOf" );
		InstallNative();
		InstallHandles();
		InstallMemory();
		InstallMaterials();
		InstallTextures();
		InstallPhysics();
		InstallMeshes();
		InstallModels();
		InstallModelBuilder();
		InstallAnimation();
		InstallFrustum();
		InstallFiles();
		InstallSteam();
		InstallCompression();
	}

	static IntPtr Native( string name ) => NativeLibrary.GetExport( library, name );

	/// <summary>
	/// Nothing may be thrown into the engine's native calls, so what goes wrong is logged and <paramref name="otherwise"/> is
	/// the answer.
	/// </summary>
	static T Try<T>( Func<T> work, T otherwise, string what )
	{
		try
		{
			return work();
		}
		catch ( Exception e )
		{
			Warn( $"{what}: {e}" );
			return otherwise;
		}
	}

	static void InstallMemory()
	{
		NativeEngine.InteropMemory.__N.glblntrpMmry_Alloc = &Alloc;
		NativeEngine.InteropMemory.__N.glblntrpMmry_Free = &Free;
		NativeEngine.InteropMemory.__N.glblntrpMmry_ReleaseFreedMemory = &Nothing;
		NativeEngine.CUtlVectorVector.__N.CtlVctrVctr_Create = &VectorsCreate;
		NativeEngine.CUtlVectorVector.__N.CtlVctrVctr_DeleteThis = &HandleRelease;
		NativeEngine.CUtlVectorVector.__N.CtlVctrVctr_Count = &VectorsCount;
		NativeEngine.CUtlVectorVector.__N.CtlVctrVctr_Element = &VectorsElement;
	}

	[UnmanagedCallersOnly] static IntPtr Alloc( ulong size ) => (IntPtr)NativeMemory.Alloc( (nuint)size );
	[UnmanagedCallersOnly] static void Free( IntPtr memory ) => NativeMemory.Free( (void*)memory );
	[UnmanagedCallersOnly] static void Nothing() { }
	[UnmanagedCallersOnly] static void HandleRelease( IntPtr self ) => Handle.Release( self );
	[UnmanagedCallersOnly] static IntPtr VectorsCreate( int grow, int size ) => Handle.Make( new List<Vector3>() );
	[UnmanagedCallersOnly] static int VectorsCount( IntPtr self ) => Handle.Get<List<Vector3>>( self ).Count;
	[UnmanagedCallersOnly] static Vector3 VectorsElement( IntPtr self, int i ) => Handle.Get<List<Vector3>>( self )[i];
}
