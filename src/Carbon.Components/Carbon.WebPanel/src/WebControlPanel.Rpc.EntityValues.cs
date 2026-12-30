namespace Carbon;

public static partial class WebControlPanel
{
	private const string EntityGone = "This entity is gone.";

	/// <summary>
	/// Everything about one entity that can be changed. Only for those who may change it, as there are codes of locks in it. Begins with whether it's
	/// still there.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntityValues(BridgeRead read)
	{
		var entity = FindEntity(read.UInt64());
		var withFields = read.Bool();
		var write = StartRpcResponse();
		write.WriteObject(entity != null);
		if (entity != null)
		{
			WriteEntityValues(write, entity, withFields);
		}
		SendRpcResponse(read.Connection, write);
	}

	private static void WriteEntityValues(BridgeWrite write, BaseEntity entity, bool withFields)
	{
		var position = entity.transform.position;
		var rotation = entity.GetNetworkRotation();
		if (entity is not BasePlayer)
		{
			// On something else, that's only how it is turned on there.
			rotation = entity.transform.rotation;
		}
		write.WriteObject(entity.PrefabName);
		write.WriteObject(entity.GetType().Name);
		write.WriteObject((int)entity.flags);
		write.WriteObject(position.x);
		write.WriteObject(position.y);
		write.WriteObject(position.z);
		write.WriteObject(rotation.x);
		write.WriteObject(rotation.y);
		write.WriteObject(rotation.z);
		write.WriteObject(rotation.w);
		write.WriteObject(entity.transform.localScale.x);
		write.WriteObject(entity.GetParentEntity() is { } parent && parent.IsValid() ? parent.net.ID.Value : 0UL);

		var values = EntityValues.Of(entity, withFields);
		write.WriteObject(values.Count);
		for (int i = 0; i < values.Count; i++)
		{
			var value = values[i];
			var choices = value.ChoicesOf(entity);
			write.WriteObject(value.key);
			write.WriteObject(value.owner);
			write.WriteObject((int)value.part);
			write.WriteObject((int)value.kind);
			write.WriteObject(value.Read(entity));
			write.WriteObject(choices.Length);
			for (int j = 0; j < choices.Length; j++)
			{
				write.WriteObject(choices[j]);
			}
		}
	}

	/// <summary>Changes one of them. Answers with what is wrong, or nothing.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitySetValue(BridgeRead read)
	{
		var entity = FindEntity(read.UInt64());
		var key = read.String();
		var text = read.String(1024);
		RpcResponse(read, entity == null ? EntityGone : EntityValues.Set(entity, key, text));
	}

	/// <summary>Turns a flag on or off. Answers with what is wrong, or nothing.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitySetFlag(BridgeRead read)
	{
		var entity = FindEntity(read.UInt64());
		var flag = (BaseEntity.Flags)read.Int32();
		var isOn = read.Bool();
		if (entity == null)
		{
			RpcResponse(read, EntityGone);
			return;
		}
		if (!Enum.IsDefined(typeof(BaseEntity.Flags), flag))
		{
			RpcResponse(read, "This server doesn't have that flag.");
			return;
		}
		using (var flags = entity.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
		{
			flags.Set(flag, isOn);
		}
		RpcResponse(read, string.Empty);
	}
}
