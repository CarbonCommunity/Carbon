using System.Text;

namespace Carbon;

/// <summary>Bytes in the layout of the bridge, in an array that is used again and again: a server's frame is no place for garbage.</summary>
internal sealed unsafe class LiveWriter
{
	private const float RotationSteps = 32767f;

	public byte[] Data = new byte[4096];
	public int Length;

	public void Write<T>(T value) where T : unmanaged
	{
		MakeRoom(sizeof(T));
		fixed (byte* at = &Data[Length])
		{
			*(T*)at = value;
		}
		Length += sizeof(T);
	}

	/// <summary>In 8 bytes instead of 16, which is still exact to a hundredth of a degree.</summary>
	public void WriteRotation(Quaternion value)
	{
		Write((short)(value.x * RotationSteps));
		Write((short)(value.y * RotationSteps));
		Write((short)(value.z * RotationSteps));
		Write((short)(value.w * RotationSteps));
	}

	public void WriteText(string value)
	{
		value ??= string.Empty;
		MakeRoom(sizeof(uint) + Encoding.UTF8.GetMaxByteCount(value.Length));
		var length = Encoding.UTF8.GetBytes(value, 0, value.Length, Data, Length + sizeof(uint));
		Write((uint)length);
		Length += length;
	}

	public void Append(LiveWriter other)
	{
		MakeRoom(other.Length);
		Buffer.BlockCopy(other.Data, 0, Data, Length, other.Length);
		Length += other.Length;
	}

	private void MakeRoom(int bytes)
	{
		if (Length + bytes > Data.Length)
		{
			Array.Resize(ref Data, Math.Max(Data.Length * 2, Length + bytes));
		}
	}
}
