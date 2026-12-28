using Facepunch;
using Facepunch.Math;

namespace Carbon;

public static partial class WebControlPanel
{
	public static readonly uint CHAT_LOG = Vault.Pool.Get("RPC_ChatLog");

	private const int MaxChatInputLength = 2048;
	private const string DefaultChatColor = "#af5";

	/// <summary>It goes into a tag, where anything else could end the tag and start others.</summary>
	private static readonly Regex _chatColor = new(@"\A#?[A-Za-z0-9]{1,20}\z", RegexOptions.CultureInvariant);

	/// <summary>
	/// Every message that was sent to the panels, oldest first. The game's own history leaves out what chat plugins send themselves.
	/// </summary>
	private static readonly Queue<ConVar.Chat.ChatEntry> chatHistory = new();
	private static ConVar.Chat.ChatEntry lastChat;
	private static int lastChatFrame = -1;
	private static bool wasLastChatRecorded;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ChatView)]
	private static void RPC_ChatTail(BridgeRead read)
	{
		var count = read.Int32();
		using var logs = Pool.Get<PooledList<ConVar.Chat.ChatEntry>>();
		logs.AddRange(chatHistory.Skip(chatHistory.Count - count));
		var write = StartRpcResponse();
		write.WriteObject(logs.Count);
		foreach (var log in logs)
		{
			write.WriteObject((int)log.Channel);
			write.WriteObject(log.Message);
			write.WriteObject(log.UserId);
			write.WriteObject(log.Username);
			write.WriteObject(log.Color);
			write.WriteObject(log.Time);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ChatInput)]
	private static void RPC_ChatInput(BridgeRead read)
	{
		var username = read.String().EscapeRichText();
		var message = read.String(MaxChatInputLength);
		var color = read.String();
		var userId = read.String();
		if (!_chatColor.IsMatch(color))
		{
			color = DefaultChatColor;
		}
		ConsoleNetwork.BroadcastToAllClients("chat.add", 2, userId, $"<color={color}>{username}</color>: {message}");
		ConVar.Chat.Record(new ConVar.Chat.ChatEntry()
		{
			Channel = ConVar.Chat.ChatChannel.Global,
			Message = message,
			UserId = userId,
			Username = username,
			Color = color,
			Time = Epoch.Current
		});
		// The name and Steam ID can be anyone's, so this is the only place that says who it was.
		if (read.Connection.Reference is Account account)
		{
			Logger.Log($"{account.Name} [{account.SteamId}] wrote in the chat from the Control Panel as {username} [{userId}]: {message}");
		}
	}

	/// <summary>A player said something. When no plugin takes over, the game records it right after.</summary>
	public static void OnPlayerChat(BasePlayer player, string message, ConVar.Chat.ChatChannel channel)
	{
		AddChat(new ConVar.Chat.ChatEntry
		{
			Channel = channel,
			Message = message,
			UserId = player.UserIDString,
			Username = player.displayName,
			Color = ConVar.Chat.GetNameColor(player.userID, player),
			Time = Epoch.Current
		}, false);
	}

	/// <summary>The game or a plugin put a message in the game's history. That's also how messages by the server arrive.</summary>
	public static void OnChatRecorded(ConVar.Chat.ChatEntry entry)
	{
		AddChat(entry, true);
	}

	private static void AddChat(ConVar.Chat.ChatEntry entry, bool isRecorded)
	{
		// Most messages of players come in both ways, one right after the other
		var isRepeat = lastChatFrame == Time.frameCount && wasLastChatRecorded != isRecorded &&
		               lastChat.UserId == entry.UserId && lastChat.Channel == entry.Channel;
		lastChat = entry;
		lastChatFrame = isRepeat ? -1 : Time.frameCount;
		wasLastChatRecorded = isRecorded;
		if (isRepeat)
		{
			return;
		}

		chatHistory.Enqueue(entry);
		while (chatHistory.Count > Math.Max(ConVar.Chat.historysize, 10))
		{
			chatHistory.Dequeue();
		}
		SendChat(entry);
	}

	private static void SendChat(ConVar.Chat.ChatEntry entry)
	{
		if (server == null)
		{
			return;
		}
		using var connections = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			var connection = server.ConnectionsList[i];
			if (connection.Reference is not Account account || !account.Rights.chat_view)
			{
				continue;
			}
			connections.Add(connection);
		}

		if (connections.Count == 0)
		{
			return;
		}
		var write = StartRpcResponse(CHAT_LOG);
		write.WriteObject((int)entry.Channel);
		write.WriteObject(entry.Message);
		write.WriteObject(entry.UserId);
		write.WriteObject(entry.Username);
		write.WriteObject(entry.Color);
		write.WriteObject(entry.Time);
		SendRpcResponse(connections, write);
	}
}
