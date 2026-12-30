using System.Drawing;
using Facepunch;
using ProtoBuf;
#if FERRITE
using Object = Ferrite.Object;
#else
using Object = UnityEngine.Object;
#endif
using Ping = ConVar.Ping;

namespace Carbon;

public static partial class WebControlPanel
{
	public static Dictionary<uint, WebCall> rpcs = [];
	/// <summary>Types whose private static [WebCall] methods get registered.</summary>
	public static HashSet<Type> RpcTypes { get; } = [typeof(WebControlPanel)];
	public static Server server;
	public static ServerMessages serverMessages = new();
	public static Config config;

	private static uint currentRpcId;
	private static object[] args = [1];
	private static Queue<BridgeRead> reads = new();
	private static WebBehaviour behaviour;

	/// <summary>How long calls may take in one frame before the others wait for the next one.</summary>
	private const double MaxCallMsPerFrame = 8;
	/// <summary>Calls of one connection that can wait. Panels never have that many.</summary>
	private const int MaxWaitingCalls = 500;
	private const ushort CloseTooMuch = 4031;

	public static void Init()
	{
		LoadConfig();
		LoadMapReports();
		rpcs.Clear();
		foreach (var type in RpcTypes)
		{
			RegisterRpcs(type);
		}
		Output.OnPostMessage += OnLog;
		Community.Runtime.Events.Subscribe(CarbonEvent.PluginLoadFailed, _ => SendPluginsToAllConnections());
		Community.Runtime.Events.Subscribe(CarbonEvent.PluginUnloaded, _ => RegisterMissingRpcs());

		behaviour = new GameObject(nameof(WebControlPanel)).AddComponent<WebBehaviour>();
		Object.DontDestroyOnLoad(behaviour.gameObject);
	}

	/// <summary>
	/// Plugins can replace calls with their own, and take them out when they unload. The WebPanelMap plugin does, from before Carbon had its calls.
	/// </summary>
	private static void RegisterMissingRpcs()
	{
		foreach (var type in RpcTypes)
		{
			RegisterRpcs(type, onlyMissing: true);
		}
	}

	private static void RegisterRpcs(Type type, bool onlyMissing = false)
	{
		var methods = type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic);
		for (int i = 0; i < methods.Length; i++)
		{
			var method = methods[i];
			if (method.GetCustomAttribute<WebCall>() is not WebCall rpc)
			{
				continue;
			}
			rpc.Setup(method);
			if (onlyMissing && rpcs.ContainsKey(rpc.MethodId))
			{
				continue;
			}
			rpc.Conditions = [.. method.GetCustomAttributes<WebCall.Condition>()];
			rpcs[rpc.MethodId] = rpc;
		}
	}

	public static void ServerInit()
	{
		if (config.ShouldStartServer(out string reason))
		{
			StartMapPicture();
		}
		if (config.Enabled && !string.IsNullOrEmpty(reason))
		{
			Logger.Warn($"WebControlPanel couldn't start: {reason}");
		}
	}

	public static void Shutdown()
	{
		Output.OnPostMessage -= OnLog;
		FinishFileEdits();
		StopMapPicture();
		LiveWorld.Shutdown();
		EntityMover.Shutdown();
		EntityCopies.Forget();
		if (server == null)
		{
			return;
		}
		server.Shutdown();
		server = null;
	}

	public static void Frame()
	{
		var budget = new FrameBudget(MaxCallMsPerFrame);
		while (reads.Count > 0 && !budget.IsSpent)
		{
			var read = reads.Dequeue();
			try
			{
				RunRpc(read);
			}
			catch (Exception ex)
			{
				Logger.Error("Failed WebControlPanel.Frame", ex);
			}
			finally
			{
				BridgeRead.Return(ref read);
			}
		}
	}

	private static void RunRpc(BridgeRead read)
	{
		if (read.Connection?.Reference == null || read.Unread < sizeof(uint))
		{
			return;
		}
		currentRpcId = read.UInt32();
		if(!rpcs.TryGetValue(currentRpcId, out WebCall rpc))
		{
			return;
		}
		if (read.Connection.Reference is PendingLogin { HasPassword: true })
		{
			// Not with a close code: Fleck drops the socket right after sending one, and then it sometimes never arrives.
			AnswerLogin(read.Connection, LoginResult.NeedsSteam);
			return;
		}
		if (rpc.BeforeLogin ? read.Connection.Reference is not PendingLogin : read.Connection.Reference is not Account)
		{
			return;
		}
		if (rpc.Conditions != null)
		{
			for (int i = 0; i < rpc.Conditions.Length; i++)
			{
				var condition = rpc.Conditions[i];
				if (!condition.Test(read.Connection))
				{
					return;
				}
			}
		}
		try
		{
			args[0] = read;
			rpc.Method.Invoke(null, args);
		}
		catch (Exception) when (rpc.BeforeLogin)
		{
			read.Connection.Reference = null;
			read.Connection.Socket?.Close(CloseTookTooLong);
		}
		catch(Exception ex)
		{
			Logger.Error($"Failed WebControlPanel.RunRpc ({rpc.Method.Name})", ex.InnerException ?? ex);
		}
	}

	private static void EnqueueRpc(BridgeRead read)
	{
		var connection = read.Connection;
		if (connection?.Reference == null)
		{
			BridgeRead.Return(ref read);
			return;
		}
		if (reads.Count >= MaxWaitingCalls && reads.Count(x => x.Connection == connection) >= MaxWaitingCalls)
		{
			BridgeRead.Return(ref read);
			connection.Reference = null;
			connection.Socket?.Close(CloseTooMuch);
			return;
		}
		reads.Enqueue(read);
	}

	/// <summary>Connections get used again, so what one still asked for must not run as someone else.</summary>
	private static void ForgetCalls(BridgeConnection connection)
	{
		foreach (var read in reads)
		{
			if (read.Connection == connection)
			{
				read.Connection = null;
			}
		}
	}

	[AttributeUsage(AttributeTargets.Method)]
	public class WebCall : Attribute
	{
		public MethodInfo Method;
		public uint MethodId;
		public Condition[] Conditions;
		/// <summary>Only for signing in. Everything else needs an account.</summary>
		public bool BeforeLogin;

		public void Setup(MethodInfo method)
		{
			Method = method;
			MethodId = Vault.Pool.Get(method.Name);
		}

		[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
		public class Condition : Attribute
		{
			public virtual bool Test(BridgeConnection connection)
			{
				return true;
			}

			[AttributeUsage(AttributeTargets.Method)]
			public class Owner : Condition
			{
				public override bool Test(BridgeConnection connection)
				{
					return connection.Reference is Account { IsOwner: true };
				}
			}

			[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
			public class Permission(PermissionTypes permission) : Condition
			{
				public PermissionTypes PermissionType = permission;

				public override bool Test(BridgeConnection connection)
				{
					return Account.HasPermission(connection, PermissionType);
				}
			}
		}
	}

	public class WebBehaviour : FacepunchBehaviour
	{
		public void Update()
		{
			ReleaseCode();
			if (server == null)
			{
				return;
			}
			Frame();
			RunLogins();
			LiveWorld.Frame();
			EntityMover.Frame();
		}
	}
}
