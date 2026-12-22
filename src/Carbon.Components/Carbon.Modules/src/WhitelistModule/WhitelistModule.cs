using Carbon.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using Carbon.Base;
using Net = Network.Net;

namespace Carbon.Modules;

/// <summary>Only lets players join who are on your list.</summary>
/// <remarks>Players with auth level 2 can always join. In Carbon Vanilla there are no groups or permissions, so nobody else can.</remarks>
public partial class WhitelistModule : CarbonModule<WhitelistConfig, EmptyModuleData>
{
	internal static WhitelistModule Singleton { get; set; }

	public override string Name => "Whitelist";
	public override VersionNumber Version => new(1, 0, 0);
	public override Type Type => typeof(WhitelistModule);
	public override bool ForceModded => false;

	public WhitelistModule()
	{
		Singleton = this;
	}

	public override void OnServerInit(bool initial)
	{
		base.OnServerInit(initial);

		if (!initial) return;

		OnEnabled(true);
	}
	public override void OnEnabled(bool initialized)
	{
		base.OnEnabled(initialized);

		Subscribe("CanUserLogin");

		if (!initialized)
		{
			return;
		}

		AccessControl.Current.Unregister(this);
		AccessControl.Current.Register(ConfigInstance.BypassPermission, this);

		AccessControl.Current.RegisterGroup(ConfigInstance.BypassGroup, "Whitelisted");
	}
	public override void OnDisabled(bool initialized)
	{
		base.OnDisabled(initialized);

		Unsubscribe("CanUserLogin");
	}

	public override Dictionary<string, Dictionary<string, string>> GetDefaultPhrases()
	{
		return new Dictionary<string, Dictionary<string, string>>
		{
			["en"] = new()
			{
				["denied"] = "Not whitelisted"
			}
		};
	}

	#region Hooks

	private object CanUserLogin(string name, string id, string ipAddress)
	{
		var connection = Net.sv.connections.FirstOrDefault(x => x.userid.ToString() == id);

		if (connection.authLevel >= 2 || CanBypass(id))
		{
			return null;
		}

		ConsoleNetwork.SendClientCommand(connection, $"echo {GetPhrase("denied", id)}");
		Community.Runtime.Core.NextTick(() => ConnectionAuth.Reject(connection, GetPhrase("denied", id), null));
		return null;
	}

	#endregion

	public bool CanBypass(string playerId)
	{
		return AccessControl.Current.Allows(playerId, ConfigInstance.BypassPermission) || AccessControl.Current.IsMember(playerId, ConfigInstance.BypassGroup);
	}
}

public class WhitelistConfig
{
	/// <summary>Players with this permission can join.</summary>
	public string BypassPermission = "whitelist.bypass";
	/// <summary>Members of this group can join. The module creates the group.</summary>
	public string BypassGroup = "whitelisted";
}
