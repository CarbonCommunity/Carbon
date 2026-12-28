namespace Carbon;

/// <summary>
/// Collects something large in arrays from the pool. A MemoryStream copies all of it whenever it grows and leaves a multiple of it behind,
/// and the garbage collector stops the whole server.
/// </summary>
internal sealed class PartStream : Stream
{
	private const int PartSize = 256 * 1024;

	private readonly List<byte[]> _parts = [];
	private long _length;

	public override bool CanRead => false;
	public override bool CanSeek => false;
	public override bool CanWrite => true;
	public override long Length => _length;
	public override long Position
	{
		get => _length;
		set => throw new NotSupportedException();
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		while (count > 0)
		{
			var at = (int)(_length % PartSize);
			if (at == 0)
			{
				_parts.Add(System.Buffers.ArrayPool<byte>.Shared.Rent(PartSize));
			}
			var length = Math.Min(count, PartSize - at);
			Buffer.BlockCopy(buffer, offset, _parts[^1], at, length);
			_length += length;
			offset += length;
			count -= length;
		}
	}

	public byte[] ToArray()
	{
		var result = new byte[_length];
		for (int i = 0; i < _parts.Count; i++)
		{
			var at = i * PartSize;
			Buffer.BlockCopy(_parts[i], 0, result, at, Math.Min(PartSize, result.Length - at));
		}
		return result;
	}

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException();
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		throw new NotSupportedException();
	}

	public override void SetLength(long value)
	{
		throw new NotSupportedException();
	}

	protected override void Dispose(bool disposing)
	{
		foreach (var part in _parts)
		{
			System.Buffers.ArrayPool<byte>.Shared.Return(part);
		}
		_parts.Clear();
		_length = 0;
		base.Dispose(disposing);
	}
}
