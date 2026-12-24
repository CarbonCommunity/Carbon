using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Carbon.Core;
using JetBrains.Annotations;
using Oxide.Core.Extensions;
using Oxide.Core.Libraries;
using Oxide.Core.Plugins;
using Oxide.Plugins;

namespace Carbon.Compat.Lib;

/*
 *
 * Copyright (c) 2023-2024 Patrette, under the GNU v3 license rights
 * Copyright (c) 2023-2024 Carbon Community, under the GNU v3 license rights
 *
 */

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public static partial class OxideCompat
{
	internal const string LEGACY_MSG = "Used for oxide backwards compatibility";

    internal static Dictionary<Assembly, ModLoader.Package> modPackages = new();

    public static void RegisterPluginLoader(Oxide.Core.Extensions.ExtensionManager self, PluginLoader loader, Extension oxideExt)
    {
        self.RegisterPluginLoader(loader);

        string asmName = Assembly.GetCallingAssembly().GetName().Name;

        Assembly asm = oxideExt != null ? oxideExt.GetType().Assembly : loader.GetType().Assembly;
        string name = oxideExt != null ? oxideExt.Name : asm.GetName().Name;
        string author = oxideExt != null ? oxideExt.Author : "Carbon.Compat";

        if (!modPackages.TryGetValue(asm, out ModLoader.Package package))
        {
	        ModLoader.RegisterPackage(package = modPackages[asm] =
		        ModLoader.Package.Get($"{name} - {author} (Oxide Extension)", false));
        }
        foreach (Type type in loader.CorePlugins)
        {
	        if (type.IsAbstract)
	        {
		        continue;
	        }

            try
            {
                ModLoader.InitializePlugin(type, out var plugin, package, precompiled: true, preInit: oxideExt == null ? null :
                    rustPlugin =>
                    {
                        rustPlugin.Version = oxideExt.Version;
                        if (rustPlugin.Author == "Carbon.Compat" && !string.IsNullOrWhiteSpace(oxideExt.Author))
                            rustPlugin.Author = oxideExt.Author;
                    });
				plugin.IsCorePlugin = true;
                plugin.IsExtension = true;
            }
            catch (Exception e)
            {
                Logger.Error($"Failed to load plugin {type.Name} in oxide extension {asmName}: {e}");
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string GetMessage1(global::Oxide.Core.Libraries.Lang lang, string key, Plugin plugin, string player)
    {
	    return lang.GetMessage(key, plugin, player);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AddConsoleCommand1(global::Oxide.Game.Rust.Libraries.Command cmd, string name, Plugin plugin, Func<ConsoleSystem.Arg, bool> callback)
    {
        cmd.AddConsoleCommand(name, plugin, callback);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AddChatCommand1(global::Oxide.Game.Rust.Libraries.Command cmd, string name, Plugin plugin, Action<BasePlayer, string, string[]> callback)
    {
        cmd.AddChatCommand(name, plugin, callback);
    }

    public static void AddChatCommand2(global::Oxide.Game.Rust.Libraries.Command cmd, string name, Plugin plugin, string callback)
    {
        cmd.AddChatCommand(name, plugin, (player, command, args) => plugin.CallHook(callback, player, command, args));
    }

    public static void AddConsoleCommand2(global::Oxide.Game.Rust.Libraries.Command cmd, string name, Plugin plugin, string callback)
    {
        cmd.AddConsoleCommand(name, plugin, arg => plugin.CallHook(callback, arg) != null);
    }

    public static void RemoveChatCommand(global::Oxide.Game.Rust.Libraries.Command cmd, string name, Plugin plugin)
    {
        Community.Runtime.CommandManager.ClearCommands(x => x is Carbon.Commands.Command.Chat && x.Name == name && x.Reference == plugin);
    }

    public static void GrantUserPermission(Permission permission, string id, string name, Plugin owner)
    {
        if (permission.PermissionExists(name, owner))
        {
            // Otherwise the grant lands on the blank user shared by everyone who never joined
            permission.GetUserData(id, true);
            permission.GrantUserPermission(id, name, owner);
        }
    }

    public static void GrantGroupPermission(Permission permission, string group, string name, Plugin owner)
    {
        permission.GrantGroupPermission(group, name, owner);
    }

    public static void RevokeUserPermission(Permission permission, string id, string name)
    {
        permission.RevokeUserPermission(id, name);
    }

    public static void RevokeGroupPermission(Permission permission, string group, string name)
    {
        permission.RevokeGroupPermission(group, name);
    }

    public static void AddUserGroup(Permission permission, string id, string group)
    {
        permission.AddUserGroup(id, group, true);
    }

    public static UserData GetUserData(Permission permission, string id)
    {
        return permission.GetUserData(id, true);
    }

    public static void EnqueueWebRequest(WebRequests webRequests, string url, string body, Action<int, string> callback, Plugin owner, RequestMethod method, Dictionary<string, string> headers, float timeout, DecompressionMethods decompression)
    {
        webRequests.Enqueue(url, body, callback, owner, method, headers, timeout, decompression);
    }

    public static void StartWebRequest(WebRequests.WebRequest request)
    {
        request.Start();
    }

    public static bool DestroyTimer(global::Oxide.Core.Libraries.Timer.TimerInstance timer)
    {
        return timer.Destroy();
    }

    public static bool IsPluginValid(Plugin plugin)
    {
        return plugin != null;
    }

    public static bool IsPluginNull(Plugin plugin)
    {
        return plugin == null;
    }

    public static double GetTotalHookTime(Plugin plugin)
    {
        return plugin.TotalHookTime.TotalSeconds;
    }

    public static global::Oxide.Core.Libraries.Plugins GetPlugins(CSharpPlugin plugin)
    {
        return (plugin as RustPlugin)?.plugins ?? new global::Oxide.Core.Libraries.Plugins(global::Oxide.Core.Interface.Oxide.RootPluginManager);
    }

    public static global::Oxide.Core.Libraries.Covalence.Covalence GetCovalence(CSharpPlugin plugin)
    {
        return (plugin as RustPlugin)?.covalence ?? global::Oxide.Core.Interface.Oxide.GetLibrary<global::Oxide.Core.Libraries.Covalence.Covalence>();
    }

    public static global::Oxide.Game.Rust.Libraries.Player GetPlayer(RustPlugin plugin)
    {
        return plugin.Player;
    }

    public static global::Oxide.Game.Rust.Libraries.Server GetServer(RustPlugin plugin)
    {
        return plugin.Server;
    }

    public static void RaiseError(Plugin plugin, string message)
    {
        plugin.RaiseError(message);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T OxideCallHookGeneric<T>(string hook, params object[] args)
    {
        return (T)global::Oxide.Core.Interface.Call<T>(hook, args);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string GetExtensionDirectory(global::Oxide.Core.OxideMod _)
    {
        return Defines.GetExtensionsFolder();
    }
}
