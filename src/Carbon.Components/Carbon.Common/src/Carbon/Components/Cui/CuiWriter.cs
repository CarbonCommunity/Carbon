using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection.Emit;
using System.Text;
using Network;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Carbon.Components;

/// <summary>
/// Classes of plugins are left to the JSON library, because a writer kept for them would outlive the plugin.
/// </summary>
internal sealed class CuiWriter
{
	private delegate void ObjectWriter(CuiWriter writer, object target);

	[ThreadStatic]
	private static CuiWriter _current;

	private static readonly ConcurrentDictionary<Type, ObjectWriter> _writers = new();

	private const int MaxKeptBuffer = 1024 * 1024;

	private byte[] _buffer = new byte[16 * 1024];
	private int _length;

	public static CuiWriter Write(IReadOnlyList<CuiElement> elements)
	{
		var writer = Start();
		writer.WriteList(elements);
		return writer;
	}

	/// <summary>
	/// For finished JSON, because <see cref="NetWrite.String"/> clears a buffer eight times the longest string it ever sent on every call.
	/// </summary>
	public static CuiWriter Write(string json)
	{
		var writer = Start();
		writer.Append(json ?? string.Empty);
		return writer;
	}

	public string ToJson()
	{
		var json = Encoding.UTF8.GetString(_buffer, 0, _length);
		Release();
		return json;
	}

	public void CopyTo(NetWrite write)
	{
		write.BytesWithSize(new ReadOnlySpan<byte>(_buffer, 0, _length));
		Release();
	}

	// Taken until its text is copied, because a plugin can send UI while this one is being written or sent
	private static CuiWriter Start()
	{
		var writer = _current ?? new CuiWriter();
		_current = null;
		writer._length = 0;
		return writer;
	}

	private void Release()
	{
		if (_buffer.Length <= MaxKeptBuffer)
		{
			_current = this;
		}
	}

	#region Text

	private void Append(byte value)
	{
		Reserve(1);
		_buffer[_length++] = value;
	}

	private void Append(byte[] value)
	{
		Reserve(value.Length);
		Buffer.BlockCopy(value, 0, _buffer, _length, value.Length);
		_length += value.Length;
	}

	private void Append(string value) => Append(value, 0, value.Length);

	private void Append(string value, int start, int count)
	{
		Reserve(Encoding.UTF8.GetMaxByteCount(count));
		_length += Encoding.UTF8.GetBytes(value, start, count, _buffer, _length);
	}

	private void Reserve(int count)
	{
		if (_length + count > _buffer.Length)
		{
			Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
		}
	}

	private void Close(byte bracket)
	{
		if (_buffer[_length - 1] == ',')
		{
			_length--;
		}

		Append(bracket);
	}

	#endregion

	#region Values

	private void WriteString(string value)
	{
		Append((byte)'"');
		// Only WriteRare needs more than three bytes for a character
		Reserve(value.Length * 3);
		var buffer = _buffer;
		var length = _length;

		for (int i = 0; i < value.Length; i++)
		{
			var character = value[i];

			if (character is >= ' ' and < '\u0080' and not ('"' or '\\') or '\n')
			{
				buffer[length++] = (byte)character;
			}
			else if (character is '"' or '\\')
			{
				buffer[length++] = (byte)'\\';

				// A line break here too, because Oxide replaces each \n of the finished JSON
				if (character == '\\' && i + 1 < value.Length && value[i + 1] == 'n')
				{
					character = '\n';
					i++;
				}

				buffer[length++] = (byte)character;
			}
			else if (character is >= '\u0080' and < '\u0800' and not '\u0085')
			{
				buffer[length++] = (byte)(0xC0 | character >> 6);
				buffer[length++] = (byte)(0x80 | character & 0x3F);
			}
			else if (character is >= '\u0800' and not (>= '\ud800' and <= '\udfff' or '\u2028' or '\u2029'))
			{
				buffer[length++] = (byte)(0xE0 | character >> 12);
				buffer[length++] = (byte)(0x80 | character >> 6 & 0x3F);
				buffer[length++] = (byte)(0x80 | character & 0x3F);
			}
			else
			{
				_length = length;
				i = WriteRare(value, i);
				Reserve((value.Length - i) * 3);
				buffer = _buffer;
				length = _length;
			}
		}

		_length = length;
		Append((byte)'"');
	}

	private int WriteRare(string value, int index)
	{
		if (char.IsSurrogate(value[index]))
		{
			var count = char.IsSurrogatePair(value, index) ? 2 : 1;
			Append(value, index, count);
			return index + count - 1;
		}

		var escaped = JsonConvert.ToString(value[index]);
		Append(escaped, 1, escaped.Length - 2);
		return index;
	}

	private void WriteList<T>(IReadOnlyList<T> list) where T : class
	{
		if (list == null)
		{
			Append("null");
			return;
		}

		Append((byte)'[');

		for (int i = 0; i < list.Count; i++)
		{
			WriteObject(list[i]);
			Append((byte)',');
		}

		Close((byte)']');
	}

	private void WriteObject(object value)
	{
		if (value == null || GetWriter(value.GetType()) is not { } write)
		{
			Append(CuiHelper.Serialize(value));
			return;
		}

		Append((byte)'{');
		write(this, value);
		Close((byte)'}');
	}

	private void WriteMember<T>(byte[] name, bool writeDefault, T value)
	{
		if (value == null || !writeDefault && EqualityComparer<T>.Default.Equals(value, default))
		{
			return;
		}

		Append(name);
		Values<T>.Write(this, value);
		Append((byte)',');
	}

	private static class Values<T>
	{
		public static readonly Action<CuiWriter, T> Write = (Action<CuiWriter, T>)Get(typeof(T));

		private static Delegate Get(Type type)
		{
			if (type == typeof(string)) return (Action<CuiWriter, string>)((writer, value) => writer.WriteString(value));
			if (type == typeof(bool)) return (Action<CuiWriter, bool>)((writer, value) => writer.Append(value ? "true" : "false"));
			if (type == typeof(bool?)) return (Action<CuiWriter, bool?>)((writer, value) => writer.Append(value.Value ? "true" : "false"));
			if (type == typeof(int)) return (Action<CuiWriter, int>)((writer, value) => writer.Append(value.ToString(CultureInfo.InvariantCulture)));
			if (type == typeof(ulong)) return (Action<CuiWriter, ulong>)((writer, value) => writer.Append(value.ToString(CultureInfo.InvariantCulture)));
			if (type == typeof(float)) return (Action<CuiWriter, float>)((writer, value) => writer.Append(JsonConvert.ToString(value)));
			if (type == typeof(float?)) return (Action<CuiWriter, float?>)((writer, value) => writer.Append(JsonConvert.ToString(value.Value)));
			if (type == typeof(List<ICuiComponent>)) return (Action<CuiWriter, List<ICuiComponent>>)((writer, value) => writer.WriteList(value));

			if ((Nullable.GetUnderlyingType(type) ?? type).IsEnum)
			{
				var texts = new ConcurrentDictionary<T, byte[]>();
				return (Action<CuiWriter, T>)((writer, value) => writer.Append(texts.GetOrAdd(value, WriteEnum)));
			}

			return (Action<CuiWriter, T>)((writer, value) => writer.WriteObject(value));
		}

		private static byte[] WriteEnum(T value)
		{
			using var text = new StringWriter(CultureInfo.InvariantCulture);
			new StringEnumConverter().WriteJson(new JsonTextWriter(text), value, CuiHelper.Serializer);
			return Encoding.UTF8.GetBytes(text.ToString());
		}
	}

	#endregion

	private static ObjectWriter GetWriter(Type type)
	{
		if (_writers.TryGetValue(type, out var write) || type.Assembly.GetName().Name is not ("Carbon.Common" or "Carbon.Oxide"))
		{
			return write;
		}

		var properties = ((JsonObjectContract)CuiHelper.Serializer.ContractResolver.ResolveContract(type)).Properties;
		var names = new byte[properties.Count][];
		var method = new DynamicMethod($"Write{type.Name}", typeof(void), [typeof(byte[][]), typeof(CuiWriter), typeof(object)], typeof(CuiWriter), true);
		var writeMember = typeof(CuiWriter).GetMethod(nameof(WriteMember), BindingFlags.Instance | BindingFlags.NonPublic);
		var il = method.GetILGenerator();

		for (int i = 0; i < names.Length; i++)
		{
			var property = properties[i];

			if (property.Ignored)
			{
				continue;
			}

			names[i] = Encoding.UTF8.GetBytes($"\"{property.PropertyName}\":");

			il.Emit(OpCodes.Ldarg_1);
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(OpCodes.Ldc_I4, i);
			il.Emit(OpCodes.Ldelem_Ref);
			il.Emit(property.DefaultValueHandling == DefaultValueHandling.Include ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
			il.Emit(OpCodes.Ldarg_2);
			il.Emit(OpCodes.Castclass, property.DeclaringType);
			il.Emit(OpCodes.Callvirt, property.DeclaringType.GetProperty(property.UnderlyingName, property.PropertyType).GetMethod);
			il.Emit(OpCodes.Call, writeMember.MakeGenericMethod(property.PropertyType));
		}

		il.Emit(OpCodes.Ret);
		return _writers[type] = (ObjectWriter)method.CreateDelegate(typeof(ObjectWriter), names);
	}
}
