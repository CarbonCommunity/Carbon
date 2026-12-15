namespace Oxide.Plugins
{
	public static class RustExtensionMethods
	{
		public static bool IsSteamId(this ulong userID) => GlobalEx.IsSteamId(userID);
	}
}
