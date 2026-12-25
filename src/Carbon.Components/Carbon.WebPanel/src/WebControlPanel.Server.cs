using Facepunch;
using Facepunch.Math;
using Fleck;

namespace Carbon;

public static partial class WebControlPanel
{
	public static BridgeWrite StartRpcResponse()
	{
		var write = BridgeWrite.Rent();
		write.BridgeMessage(BridgeMessages.Channels.Rpc);
		write.WriteObject(currentRpcId);
		return write;
	}

	public static BridgeWrite StartRpcResponse(string rpc)
	{
		var write = BridgeWrite.Rent();
		write.BridgeMessage(BridgeMessages.Channels.Rpc);
		write.WriteObject(Vault.Pool.Get(rpc));
		return write;
	}

	public static BridgeWrite StartRpcResponse(uint rpc)
	{
		var write = BridgeWrite.Rent();
		write.BridgeMessage(BridgeMessages.Channels.Rpc);
		write.WriteObject(rpc);
		return write;
	}

	public static void SendRpcResponse(BridgeConnection connection, BridgeWrite write)
	{
		connection.Send(write);
		BridgeWrite.Return(ref write);
	}

	public static void SendRpcResponse(List<BridgeConnection> connections, BridgeWrite write)
	{
		for (int i = 0; i < connections.Count; i++)
		{
			connections[i].Send(write);
		}
		BridgeWrite.Return(ref write);
	}

	public static void RpcResponse(BridgeRead read)
	{
		var write = StartRpcResponse();
		SendRpcResponse(read.Connection, write);
	}

	public static void RpcResponse<T1>(BridgeRead read, T1 arg1)
	{
		var write = StartRpcResponse();
		write.WriteObject(arg1);
		SendRpcResponse(read.Connection, write);
	}

	public static void RpcResponse<T1, T2>(BridgeRead read, T1 arg1, T2 arg2)
	{
		var write = StartRpcResponse();
		write.WriteObject(arg1);
		write.WriteObject(arg2);
		SendRpcResponse(read.Connection, write);
	}

	public static void RpcResponse<T1, T2, T3>(BridgeRead read, T1 arg1, T2 arg2, T3 arg3)
	{
		var write = StartRpcResponse();
		write.WriteObject(arg1);
		write.WriteObject(arg2);
		write.WriteObject(arg3);
		SendRpcResponse(read.Connection, write);
	}

	public static void RpcResponse<T1, T2, T3, T4>(BridgeRead read, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
	{
		var write = StartRpcResponse();
		write.WriteObject(arg1);
		write.WriteObject(arg2);
		write.WriteObject(arg3);
		write.WriteObject(arg4);
		SendRpcResponse(read.Connection, write);
	}

	public static void RpcResponse<T1, T2, T3, T4, T5>(BridgeRead read, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
	{
		var write = StartRpcResponse();
		write.WriteObject(arg1);
		write.WriteObject(arg2);
		write.WriteObject(arg3);
		write.WriteObject(arg4);
		write.WriteObject(arg5);
		SendRpcResponse(read.Connection, write);
	}

	public static void Reply(this BridgeConnection connection, string message)
	{
		var write = StartRpcResponse(CONSOLE_LOG);
		write.WriteObject(message);
		write.WriteObject(Output.LogTypeToString.Get(LogType.Log));
		write.WriteObject(Epoch.Current);
		SendRpcResponse(connection, write);
	}

	public class ServerConfig
	{
		/// <summary>IP address to listen on. localhost listens on all of them, use 127.0.0.1 for this machine only. Can't be empty.</summary>
		public string Ip = "localhost";
		/// <summary>Port to listen on. The panel doesn't start while this is 0.</summary>
		public int Port;
		/// <summary>Most connections at once.</summary>
		public int MaxConnections = 500;
		/// <summary>Most connections at once from one IP address.</summary>
		public int MaxConnectionsPerIp = 5;
	}

	public class RelayConfig
	{
		internal const string DefaultAddress = "wss://panel.carbon-relay.workers.dev";

		/// <summary>Connects out to the relay, so the panel works without an open port. What goes through it is encrypted, the relay can't read it.</summary>
		public bool Enabled;
		/// <summary>Address of a relay you run yourself. Empty uses Carbon's.</summary>
		public string Address = string.Empty;
		/// <summary>Secret key the server's ID is made from, also without the relay. Carbon fills it in. Empty it to get a new ID, then everyone has to sign in with Steam again.</summary>
		public string Key = string.Empty;

		internal string GetAddress()
		{
			return string.IsNullOrWhiteSpace(Address) ? DefaultAddress : Address.Trim();
		}
	}

	public class PanelConfig
	{
		/// <summary>Resolution of the map image, 0.1 to 1. Lower is smaller and loads faster.</summary>
		public float MapImageScale = 1f;
	}

	public class Server : BridgeServer
	{
		public override void OnServerConnected()
		{
			base.OnServerConnected();
			Analytics.webcontrolpanel_serverconnect();
		}

		public override bool OnPasswordValidate(string password)
		{
			return true;
		}

		public override bool UsesPassword => HasPasswords;

		/// <summary>Everyone may connect. Until they are signed in they can't do anything else, see WebControlPanel.Login.cs</summary>
		public override bool SignsInLater => true;

		private static string GetPassword(IWebSocketConnection socket)
		{
			return socket.ConnectionInfo.Path?.TrimStart('/') ?? string.Empty;
		}

		public override bool OnSocketValidate(IWebSocketConnection socket)
		{
			var password = GetPassword(socket);
			// When nobody has a password anymore, the one that sent it gets told.
			if (password.Length == 0 || !HasPasswords)
			{
				return true;
			}
			var group = BridgeRelay.GroupOf(socket.ConnectionInfo.ClientIpAddress);
			if (HasGuessedTooMuch(group))
			{
				return false;
			}
			if (FindPasswordAccount(password) != null)
			{
				return true;
			}
			CountWrongPassword(group);
			return false;
		}

		/// <summary>Passwords come in the path. They are from before connections to the port were encrypted, and so are the panels that send them.</summary>
		protected override bool MayBePlain(IWebSocketConnection socket)
		{
			return GetPassword(socket).Length > 0;
		}

		public override void OnBridgeConnection(BridgeConnection connection)
		{
			var password = GetPassword(connection.Socket);
			if (FindPasswordAccount(password) is { } account)
			{
				Analytics.webcontrolpanel_clientconnect();
				connection.Reference = account;
				return;
			}
			connection.Reference = new PendingLogin { HasPassword = password.Length > 0 };
		}

		public override void OnBridgeDisconnection(BridgeConnection connection)
		{
			ForgetCalls(connection);
			connectionDevices.Remove(connection.Id);
			CloseCode(connection.Id);
		}

		/// <summary>Stopping drops the connections without <see cref="OnBridgeDisconnection"/>.</summary>
		public override void OnServerDisconnected()
		{
			base.OnServerDisconnected();
			while (reads.Count > 0)
			{
				var read = reads.Dequeue();
				BridgeRead.Return(ref read);
			}
			connectionDevices.Clear();
			foreach (var connection in codeDocuments.Keys.ToArray())
			{
				CloseCode(connection);
			}
		}
	}

	public class ServerMessages : BridgeMessages
	{
		public override bool ShouldPool => false;

		protected override void OnCommand(BridgeRead read)
		{
			BridgeRead.Return(ref read);
		}

		protected override void OnCustom(BridgeRead read)
		{
			BridgeRead.Return(ref read);
		}

		protected override void OnRpc(BridgeRead read)
		{
			EnqueueRpc(read);
		}

		protected override void OnUnhandled(BridgeRead read)
		{
			BridgeRead.Return(ref read);
		}
	}
}
