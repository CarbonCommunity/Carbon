using System.Buffers.Binary;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes.Gcm;
using Org.BouncyCastle.Crypto.Parameters;

namespace Carbon.Components;

/// <summary>
/// AES-GCM like GcmBlockCipher, with the same AES and hash from BouncyCastle. That one makes a new array for every 32 bytes, so a picture of the map
/// left hundreds of thousands of them to the garbage collector, which stops the whole server. This one makes none.
/// </summary>
internal sealed class GcmEncryptor
{
	public const int TagSize = 16;
	private const int BlockSize = 16;

	private readonly AesEngine _aes = new();
	private readonly Tables4kGcmMultiplier _multiplier = new();
	private readonly byte[] _counter = new byte[BlockSize];
	private readonly byte[] _keyStream = new byte[BlockSize];
	private readonly byte[] _hash = new byte[BlockSize];
	private readonly byte[] _mask = new byte[BlockSize];

	public GcmEncryptor(KeyParameter key)
	{
		_aes.Init(true, key);
		var hashKey = new byte[BlockSize];
		_aes.ProcessBlock(hashKey, 0, hashKey, 0);
		_multiplier.Init(hashKey);
	}

	/// <summary>
	/// Encrypts one byte and what follows it from somewhere else, and puts the tag behind. A nonce can never be used again with the same key.
	/// </summary>
	/// <param name="nonce">The last 8 bytes of the nonce, little endian. The 4 before are zero.</param>
	public void Encrypt(ulong nonce, byte first, byte[] input, int offset, int length, byte[] output, int outputOffset)
	{
		Array.Clear(_counter, 0, BlockSize);
		Array.Clear(_hash, 0, BlockSize);
		BinaryPrimitives.WriteUInt64LittleEndian(_counter.AsSpan(4), nonce);
		var block = 1u;
		BinaryPrimitives.WriteUInt32BigEndian(_counter.AsSpan(12), block);
		_aes.ProcessBlock(_counter, 0, _mask, 0);

		var total = length + 1;
		for (int done = 0; done < total; done += BlockSize)
		{
			BinaryPrimitives.WriteUInt32BigEndian(_counter.AsSpan(12), ++block);
			_aes.ProcessBlock(_counter, 0, _keyStream, 0);
			var i = 0;
			if (done == 0)
			{
				var encrypted = (byte)(first ^ _keyStream[0]);
				output[outputOffset] = encrypted;
				_hash[0] ^= encrypted;
				i = 1;
			}
			var count = Math.Min(BlockSize, total - done);
			var from = offset + done - 1;
			var to = outputOffset + done;
			for (; i < count; i++)
			{
				var encrypted = (byte)(input[from + i] ^ _keyStream[i]);
				output[to + i] = encrypted;
				_hash[i] ^= encrypted;
			}
			_multiplier.MultiplyH(_hash);
		}

		// The first half would be the bits of what is only authenticated, and there is nothing like that.
		var bits = BinaryPrimitives.ReadUInt64BigEndian(_hash.AsSpan(8)) ^ ((ulong)total * 8);
		BinaryPrimitives.WriteUInt64BigEndian(_hash.AsSpan(8), bits);
		_multiplier.MultiplyH(_hash);
		for (int i = 0; i < TagSize; i++)
		{
			output[outputOffset + total + i] = (byte)(_hash[i] ^ _mask[i]);
		}
	}
}
