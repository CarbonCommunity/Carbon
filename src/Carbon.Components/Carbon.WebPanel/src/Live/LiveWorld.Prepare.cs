using System.Runtime.CompilerServices;
using Facepunch;
using Network.Visibility;

namespace Carbon;

/// <summary>
/// The first time something runs it gets compiled, and Rust's pool sets itself up for each type it's asked for the first time. Together that would
/// hold up one frame for 15 ms, so it's done on another thread before anyone gets to see something.
/// </summary>
internal static partial class LiveWorld
{
	private static Task prepared = Task.CompletedTask;
	private static bool isPreparing;

	private static void Prepare()
	{
		if (isPreparing)
		{
			return;
		}
		isPreparing = true;
		prepared = Task.Run(() =>
		{
			WarmPool<LiveView>();
			WarmPool<Cell>();
			WarmPool<Walker>();
			WarmPool<FoundGroups>();
			WarmPool<PooledList<uint>>();
			// What the game takes for finding rooms.
			WarmPool<ListHashSet<Room>>();
			WarmPool<ListHashSet<int>>();

			var writer = new LiveWriter();
			writer.Write((byte)0);
			writer.Write((short)0);
			writer.Write(0);
			writer.Write(0u);
			writer.Write(0ul);
			writer.Write(0f);
			writer.Write(Vector3.zero);
			writer.WriteText(string.Empty);

			Compile(typeof(LiveWorld));
			Compile(typeof(LiveView));
			Compile(typeof(LiveLook));
			Compile(typeof(LiveWriter));
			Compile(typeof(LivePatches));
			Compile(typeof(Manager));
			Compile(typeof(NetworkVisibilityGrid));
			Compile(typeof(RoomNetworkGroups));
			Compile(typeof(RoomSpatialIndex));
		});
	}

	/// <summary>Not back into the pool: those that aren't ours would need to be cleaned by whoever knows how.</summary>
	private static void WarmPool<T>() where T : class, new()
	{
		Pool.Get<T>();
	}

	private static void Compile(Type type)
	{
		const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
		foreach (var method in type.GetMethods(all))
		{
			if (method.ContainsGenericParameters || method.IsAbstract)
			{
				continue;
			}
			try
			{
				RuntimeHelpers.PrepareMethod(method.MethodHandle);
				// The other one does nothing on Mono.
				method.MethodHandle.GetFunctionPointer();
			}
			catch (Exception)
			{
				// It gets compiled when it's needed then.
			}
		}
	}
}
