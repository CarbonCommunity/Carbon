using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Fleck;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Carbon.Components;

/// <summary>
/// Encrypts one connection with a panel, through the relay or directly. How it starts:
/// 1. The panel sends the version and a key made for this connection.
/// 2. This sends the server's public key, its own key for this connection and a signature over both.
/// 3. Both make the same two encryption keys from that, and everything after is AES-GCM with a counter as nonce. So a message
///    that was changed, added, repeated or left out ends the connection.
/// The other end is tools/server/encrypted.ts in the Carbon.Documentation repository.
/// </summary>
internal sealed class BridgeCipher
{
	/// <summary>First byte of a panel that has no password and signs in over the encrypted connection.</summary>
	public const byte Version = 2;
	public const int MaxPart = 256 * 1024;
	public const int MaxIncoming = 8 * 1024 * 1024;
	/// <summary>For someone who isn't signed in yet. What Steam gave them is the longest thing they have to send.</summary>
	public const int MaxBeforeSignIn = 16 * 1024;
	/// <summary>What every part has besides the message: if it's the last one, and the tag.</summary>
	private const int PartOverhead = 1 + GcmEncryptor.TagSize;

	private Direction _incoming;
	private GcmEncryptor _outgoing;
	private ulong _sent;
	private MemoryStream _parts;

	public bool IsReady => _incoming != null;

	/// <summary>Takes the panel's key for this connection and gives what to answer, which is the only thing that goes out readable.</summary>
	public byte[] Meet(BridgeRelayKey identity, byte[] theirs)
	{
		var mine = BridgeRelayKey.CreatePrivate();
		var minePublic = BridgeRelayKey.GetPublicKey(mine);
		var transcript = Join(Encoding.ASCII.GetBytes("carbon-relay-1 session "), theirs, minePublic, identity.PublicKey);

		var generator = new HkdfBytesGenerator(new Sha256Digest());
		generator.Init(new HkdfParameters(BridgeRelayKey.Agree(mine, theirs), BridgeRelayKey.Hash(transcript), Encoding.ASCII.GetBytes("carbon-relay-1 keys")));
		var keys = new byte[64];
		generator.GenerateBytes(keys, 0, keys.Length);
		_outgoing = new GcmEncryptor(new KeyParameter(keys, 32, 32));
		_incoming = new Direction(new KeyParameter(keys, 0, 32));
		return Join(identity.PublicKey, minePublic, identity.Sign(transcript));
	}

	/// <summary>Null while parts of the message are missing. Throws when it isn't exactly what the panel sent next.</summary>
	public byte[] Decrypt(byte[] data, int maxLength)
	{
		if (data.Length - PartOverhead > maxLength)
		{
			throw new InvalidDataException();
		}
		var cipher = _incoming.Next();
		var plain = new byte[cipher.GetOutputSize(data.Length)];
		var written = cipher.ProcessBytes(data, 0, data.Length, plain, 0);
		cipher.DoFinal(plain, written);
		var isLast = plain[0] == 1;
		if ((_parts?.Length ?? 0) + plain.Length - 1 > maxLength)
		{
			throw new InvalidDataException();
		}
		if (isLast && _parts == null)
		{
			return plain.AsSpan(1).ToArray();
		}
		_parts ??= new MemoryStream();
		_parts.Write(plain, 1, plain.Length - 1);
		if (!isLast)
		{
			return null;
		}
		var whole = _parts.ToArray();
		_parts = null;
		return whole;
	}

	/// <summary>
	/// The part of a message that starts at the offset. They have to be sent in the order this is called.
	/// What it returns is from the pool, and starts with as many free bytes as asked for.
	/// </summary>
	public MemoryBuffer Encrypt(MemoryBuffer message, int offset, int free = 0)
	{
		var length = Math.Min(MaxPart, message.Length - offset);
		var size = free + length + PartOverhead;
		var result = new MemoryBuffer(ArrayPool<byte>.Shared.Rent(size), size);
		var isLast = offset + length >= message.Length ? (byte)1 : (byte)0;
		_outgoing.Encrypt(_sent++, isLast, message.Data, offset, length, result.Data, free);
		return result;
	}

	/// <summary>A copy from the pool, for a message that gets encrypted later. Give it back with <see cref="Release"/>.</summary>
	public static MemoryBuffer Copy(ReadOnlySpan<byte> prefix, MemoryBuffer message)
	{
		var length = prefix.Length + message.Length;
		var data = ArrayPool<byte>.Shared.Rent(length);
		prefix.CopyTo(data);
		message.Data.AsSpan(0, message.Length).CopyTo(data.AsSpan(prefix.Length));
		return new MemoryBuffer(data, length);
	}

	/// <summary>Everything in the process shares the pool, so nothing readable goes back into it.</summary>
	public static void Release(MemoryBuffer message)
	{
		Array.Clear(message.Data, 0, message.Length);
		message.Dispose();
	}

	public static byte[] Join(params byte[][] parts)
	{
		var result = new byte[parts.Sum(x => x.Length)];
		var at = 0;
		foreach (var part in parts)
		{
			part.CopyTo(result, at);
			at += part.Length;
		}
		return result;
	}

	/// <summary>The key for what comes in, with its counter. The cipher stays, as preparing it for a key is slow.</summary>
	private sealed class Direction(KeyParameter key)
	{
		private readonly GcmBlockCipher _cipher = new(new AesEngine());
		private KeyParameter _newKey = key;
		private ulong _count;

		/// <summary>The cipher, ready for the next message. Without a key it keeps the one it has.</summary>
		public GcmBlockCipher Next()
		{
			// Always a new one: the cipher keeps the last one to compare, and with the same array it would think the count didn't change.
			var nonce = new byte[12];
			BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), _count++);
			_cipher.Init(false, new AeadParameters(_newKey, 128, nonce));
			_newKey = null;
			return _cipher;
		}
	}
}
