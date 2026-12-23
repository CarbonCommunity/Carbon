using System.Text;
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

	private byte[] _incomingKey;
	private byte[] _outgoingKey;
	private ulong _incomingCount;
	private ulong _outgoingCount;
	private MemoryStream _parts;

	public bool IsReady => _incomingKey != null;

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
		_outgoingKey = keys.AsSpan(32).ToArray();
		_incomingKey = keys.AsSpan(0, 32).ToArray();
		return Join(identity.PublicKey, minePublic, identity.Sign(transcript));
	}

	/// <summary>Null while parts of the message are missing. Throws when it isn't exactly what the panel sent next.</summary>
	public byte[] Decrypt(byte[] data, int maxLength)
	{
		var plain = Crypt(false, _incomingKey, _incomingCount++, data);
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

	/// <summary>One part of a message. They have to be sent in the order this is called.</summary>
	public byte[] Encrypt(byte[] data, int offset, int length)
	{
		var plain = new byte[length + 1];
		plain[0] = offset + length >= data.Length ? (byte)1 : (byte)0;
		Buffer.BlockCopy(data, offset, plain, 1, length);
		return Crypt(true, _outgoingKey, _outgoingCount++, plain);
	}

	private static byte[] Crypt(bool isEncrypting, byte[] key, ulong count, byte[] data)
	{
		var nonce = new byte[12];
		BitConverter.GetBytes(count).CopyTo(nonce, 4);
		var cipher = new GcmBlockCipher(new AesEngine());
		cipher.Init(isEncrypting, new AeadParameters(new KeyParameter(key), 128, nonce));
		var result = new byte[cipher.GetOutputSize(data.Length)];
		var written = cipher.ProcessBytes(data, 0, data.Length, result, 0);
		cipher.DoFinal(result, written);
		return result;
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
}
