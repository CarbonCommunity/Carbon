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

		var webObject = new GameObject(nameof(WebControlPanel)).AddComponent<WebBehaviour>();
		Object.DontDestroyOnLoad(webObject.gameObject);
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
			MAPINFO_CACHE = MapInfo.Get(config.Panel.MapImageScale);
		}
		if (config.Enabled && !string.IsNullOrEmpty(reason))
		{
			Logger.Warn($"WebControlPanel couldn't start: {reason}");
		}
	}

	public static void Shutdown()
	{
		Output.OnPostMessage -= OnLog;
		if (server == null)
		{
			return;
		}
		server.Shutdown();
		server = null;
	}

	public static void Frame()
	{
		while (reads.Count > 0)
		{
			var read = reads.Dequeue();
			if (read == null)
			{
				continue;
			}
			RunRpc(read);
			BridgeRead.Return(ref read);
		}
	}

	private static void RunRpc(BridgeRead read)
	{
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
		catch(Exception ex)
		{
			Logger.Error($"Failed WebControlPanel.RunRpc", ex.InnerException);
		}
	}

	private static void EnqueueRpc(BridgeRead read)
	{
		reads.Enqueue(read);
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
		}
	}
}
