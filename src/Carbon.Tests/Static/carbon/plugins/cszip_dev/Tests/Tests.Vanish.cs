using System;
using System.Threading.Tasks;
using Carbon.Base;
using Carbon.Extensions;
using Carbon.Modules;
using Carbon.Test;
using HarmonyLib;
using Network;
using UnityEngine;

namespace Carbon.Plugins;

public partial class Tests
{
	public class VanishTests
	{
		private static readonly object Sync = new();
		private static Connection watcher;
		private static ulong watchedId;
		private static bool watchedVisible;

		[Integrations.Test.Assert(Timeout = 60_000)]
		public Task vanish_removes_player_from_observers(Integrations.Test.Assert test)
		{
			return Run(test, async (module, target) =>
			{
				Join(watcher);
				test.IsTrue(await WaitForVisible(true), "observer receives the player");

				module.DoVanish(target, true);
				test.IsTrue(await WaitForVisible(false), "observer drops the vanished player");

				module.DoVanish(target, false);
				test.IsTrue(await WaitForVisible(true), "observer receives the player again");
			});
		}

		[Integrations.Test.Assert(Timeout = 60_000)]
		public Task vanished_player_stays_hidden_after_disconnect(Integrations.Test.Assert test)
		{
			return Run(test, async (module, target) =>
			{
				module.DoVanish(target, true);
				Join(watcher);
				Leave(target);
				test.IsFalse(await WaitForVisible(true), "observer never receives the vanished sleeper");
			}, occlusion: true);
		}

		private static async Task Run(Integrations.Test.Assert test, Func<VanishModule, BasePlayer, Task> body, bool occlusion = false)
		{
			var module = BaseModule.GetModule<VanishModule>();
			var wasEnabled = module.IsEnabled();
			var hadOcclusion = ServerOcclusion.OcclusionEnabled;
			var target = (BasePlayer)null;
			var harmony = new Harmony("carbon.tests.vanish");
			try
			{
				module.SetEnabled(true);
				ServerOcclusion.OcclusionEnabled = occlusion;
				harmony.Patch(AccessTools.Method(typeof(NetWrite), nameof(NetWrite.Send)), prefix: new HarmonyMethod(typeof(VanishTests), nameof(OnSend)));

				target = Join(CreateConnection(76561199900000101));
				lock (Sync)
				{
					watcher = CreateConnection(76561199900000102);
					watchedId = target.net.ID.Value;
					watchedVisible = false;
				}
				await body(module, target);
			}
			finally
			{
				Remove(watcher?.player as BasePlayer);
				Remove(target);
				watcher = null;
				harmony.UnpatchAll(harmony.Id);
				module.SetEnabled(wasEnabled);
				ServerOcclusion.OcclusionEnabled = hadOcclusion;
			}
			test.Complete();
		}

		private static void OnSend(NetWrite __instance, SendInfo info)
		{
			lock (Sync)
			{
				if (watcher == null || (info.connection != watcher && info.connections?.Contains(watcher) != true))
				{
					return;
				}

				var (buffer, length) = __instance.GetBuffer();
				switch ((Message.Type)(buffer[0] - 140))
				{
					case Message.Type.Entities:
						using (var entity = ProtoBuf.Entity.Deserialize(buffer.AsSpan(5, length - 5).ToArray()))
						{
							watchedVisible |= entity.baseNetworkable.uid.Value == watchedId;
						}
						break;
					case Message.Type.EntityDestroy when BitConverter.ToUInt64(buffer, 1) == watchedId:
						watchedVisible = false;
						break;
				}
			}
		}

		private static async Task<bool> WaitForVisible(bool visible)
		{
			for (var i = 0; i < 50; i++)
			{
				if (watchedVisible == visible)
				{
					return true;
				}
				await AsyncEx.WaitForSeconds(0.1f);
			}
			return false;
		}

		private static Connection CreateConnection(ulong steamId)
		{
			return new Connection
			{
				guid = steamId, userid = steamId, ownerid = steamId, username = steamId.ToString(), ipaddress = "127.0.0.1:0",
				active = true, connected = true, state = Connection.State.Connected,
				authStatusSteam = "ok", authStatusEAC = "ok", authStatusNexus = "ok", authStatusCentralizedBans = "ok", authStatusPremiumServer = "ok"
			};
		}

		private static BasePlayer Join(Connection connection)
		{
			Net.sv.connections.Add(connection);
			var player = ServerMgr.Instance.SpawnNewPlayer(connection);
			player.EnableSaving(false);
			if (player.IsDead())
			{
				player.Respawn();
			}
			player.SetPlayerFlag(BasePlayer.PlayerFlags.ReceivingSnapshot, false);
			player.EndSleeping();
			player.Teleport(new Vector3(0, 1000, 0));
			player.UpdateNetworkGroup();
			return player;
		}

		private static void Leave(BasePlayer player)
		{
			var connection = player.net.connection;
			Net.sv.connections.Remove(connection);
			ServerMgr.Instance.OnDisconnected("test", connection);
		}

		private static void Remove(BasePlayer player)
		{
			if (player == null || player.IsDestroyed)
			{
				return;
			}
			if (player.IsConnected)
			{
				Leave(player);
			}
			player.Kill();
		}
	}
}
