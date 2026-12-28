namespace Carbon;

internal sealed partial class LiveView
{
	/// <summary>They get told what a prefab is once.</summary>
	public void Introduce(LiveLook look)
	{
		if (!looks.Add(look.Id))
		{
			return;
		}
		output.Write((byte)LiveRecord.Look);
		output.Write(look.Id);
		output.WriteText(look.Path);
		output.Write((byte)look.Kind);
		output.Write(look.Bounds.center);
		output.Write(look.Bounds.size);
	}

	public void Introduce(ItemDefinition item)
	{
		if (!items.Add(item.itemid))
		{
			return;
		}
		output.Write((byte)LiveRecord.Item);
		output.Write(item.itemid);
		output.WriteText(item.shortname);
	}

	public void Add(LiveWriter record)
	{
		output.Append(record);
		if (output.Length >= PartLength)
		{
			Send();
		}
	}

	public void Send()
	{
		if (output.Length == 0)
		{
			return;
		}
		sent += (uint)output.Length;
		var write = WebControlPanel.StartRpcResponse(LiveWorld.MessageName);
		write.WriteObject(sent);
		write.Write(output.Data, 0, output.Length);
		output.Length = 0;
		WebControlPanel.SendRpcResponse(Connection, write);
		IsBehind |= Ahead > MostAhead;
	}
}
