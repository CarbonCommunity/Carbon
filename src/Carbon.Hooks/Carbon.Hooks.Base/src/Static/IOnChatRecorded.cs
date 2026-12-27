using Carbon.Hooks;
using Carbon.Core;
using ConVar;

namespace Carbon.Hooks;

public partial class Category_Static
{
	public partial class Static_ChatHistory
	{
		[HookAttribute.Patch("IOnChatRecorded", "IOnChatRecorded", typeof(Chat), nameof(Chat.Record), [typeof(Chat.ChatEntry)])]
		[HookAttribute.Options(HookFlags.Static | HookFlags.Hidden | HookFlags.IgnoreChecksum)]
		public class IOnChatRecorded : Patch
		{
			public static void Postfix(Chat.ChatEntry ce)
			{
				CorePlugin.IOnChatRecorded(ce);
			}
		}
	}
}
