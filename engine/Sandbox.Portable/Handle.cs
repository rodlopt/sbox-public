using System.Runtime.InteropServices;

namespace Sandbox.Portable;

/// <summary>
/// The native blocks portable.c has, by the number its SizeOf takes.
/// </summary>
internal enum Block
{
	Handle,
	Body,
	Shape,
	Joint,
	Surface,
	Attachment,
	Animation,
}

/// <summary>
/// What the engine holds instead of a pointer to one of engine2's objects: native memory with what portable.c reads, and the C#
/// object behind it. It's counted, as engine2's strong handles are. The struct matches Handle in portable.c.
/// </summary>
[StructLayout( LayoutKind.Sequential )]
internal unsafe struct Handle
{
	IntPtr target;
	int references;
	int error;
	Guid guid;
	uint* boneHashes;
	int bones;
	int draws;

	// The engine asks a handle it let go of whether it's still valid, so the memory outlives it for a while
	const int Kept = 4096;
	static readonly Queue<IntPtr> released = new();

	public static delegate* unmanaged< int, int > SizeOf;

	/// <param name="target">The object behind the handle, disposed with the last reference if it can be.</param>
	public static IntPtr Make( object target, bool error = false, Guid guid = default, Block block = Block.Handle )
	{
		var handle = (Handle*)NativeMemory.AllocZeroed( (nuint)SizeOf( (int)block ) );
		handle->target = GCHandle.ToIntPtr( GCHandle.Alloc( target ) );
		handle->references = 1;
		handle->error = error ? 1 : 0;
		handle->guid = guid;
		return (IntPtr)handle;
	}

	public static T Get<T>( IntPtr handle ) where T : class
	{
		if ( handle == IntPtr.Zero ) return null;
		var target = ((Handle*)handle)->target;
		return target == IntPtr.Zero ? null : GCHandle.FromIntPtr( target ).Target as T;
	}

	/// <summary>
	/// Take a reference, unless the last one has already gone.
	/// </summary>
	public static bool TryCopy( IntPtr handle )
	{
		if ( handle == IntPtr.Zero ) return false;
		ref var references = ref ((Handle*)handle)->references;
		for ( var count = Volatile.Read( ref references ); count > 0; )
		{
			var was = Interlocked.CompareExchange( ref references, count + 1, count );
			if ( was == count ) return true;
			count = was;
		}

		return false;
	}

	public static IntPtr Copy( IntPtr handle ) => TryCopy( handle ) ? handle : IntPtr.Zero;

	public static void Release( IntPtr pointer )
	{
		var handle = (Handle*)pointer;
		if ( handle is null || Interlocked.Decrement( ref handle->references ) != 0 ) return;

		var held = GCHandle.FromIntPtr( handle->target );
		var target = held.Target;
		held.Free();
		handle->target = IntPtr.Zero;
		NativeMemory.Free( handle->boneHashes );
		handle->boneHashes = null;
		handle->bones = 0;
		(target as IDisposable)?.Dispose();

		lock ( released )
		{
			released.Enqueue( pointer );
			if ( released.Count > Kept ) NativeMemory.Free( (void*)released.Dequeue() );
		}
	}

	/// <summary>
	/// What's asked of a model without a garbage collector transition.
	/// </summary>
	public static void DescribeModel( IntPtr pointer, IReadOnlyList<string> boneNames, bool draws )
	{
		var handle = (Handle*)pointer;
		handle->boneHashes = (uint*)NativeMemory.Alloc( (nuint)Math.Max( boneNames.Count, 1 ), sizeof( uint ) );
		for ( var i = 0; i < boneNames.Count; i++ ) handle->boneHashes[i] = StringToken.FindOrCreate( boneNames[i] );
		handle->bones = boneNames.Count;
		handle->draws = draws ? 1 : 0;
	}
}

internal static unsafe class Text
{
	/// <summary>
	/// A string the engine passed.
	/// </summary>
	public static string From( IntPtr utf8 ) => Marshal.PtrToStringUTF8( utf8 );

	/// <summary>
	/// A string for the engine, which frees it.
	/// </summary>
	public static InteropData To( string text ) => InteropData.FromCallbackString( text );
}
