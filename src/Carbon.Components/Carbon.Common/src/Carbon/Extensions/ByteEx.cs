using System.Runtime.Serialization.Formatters.Binary;

// MakeCopy keeps BinaryFormatter's rules ([Serializable] types, [NonSerialized] fields left out)
#pragma warning disable SYSLIB0050

namespace Carbon.Extensions;

public static class ByteEx
{
	public enum ByteTypes
	{
		Auto,
		Byte,
		Kilobyte,
		Megabyte,
		Gigabyte,
		Terabyte,
		Petabyte,
		Exabyte
	}

	public static string Format<T>(this T value, ByteTypes type = ByteTypes.Auto, bool shortName = true, string valueFormat = "0.0", string stringFormat = "{0} {1}") where T : struct, IComparable, IComparable<T>, IConvertible, IEquatable<T>, IFormattable
	{
		var num1 = (long)Convert.ChangeType(value, typeof(long));
		double num2 = 0;
		var byteType = "";

		// Exabyte
		if (num1 >= 1152921504606846976L && type == ByteTypes.Auto || type == ByteTypes.Exabyte)
		{
			byteType = shortName ? "Eb" : "Exabytes";
			num2 = num1 >> 50;
		}

		// Petabyte
		else if (num1 >= 1125899906842624L && type == ByteTypes.Auto || type == ByteTypes.Petabyte)
		{
			byteType = shortName ? "Pb" : "Petabytes";
			num2 = num1 >> 40;
		}

		// Terabyte
		else if (num1 >= 1099511627776L && type == ByteTypes.Auto || type == ByteTypes.Terabyte)
		{
			byteType = shortName ? "Tb" : "Terabytes";
			num2 = num1 >> 30;
		}

		// Gigabyte
		else if (num1 >= 1073741824L && type == ByteTypes.Auto || type == ByteTypes.Gigabyte)
		{
			byteType = shortName ? "Gb" : "Gigabytes";
			num2 = num1 >> 20;
		}

		// Megabyte
		else if (num1 >= 1048576L && type == ByteTypes.Auto || type == ByteTypes.Megabyte)
		{
			byteType = shortName ? "Mb" : "Megabytes";
			num2 = num1 >> 10;
		}

		// Kilobyte or Byte
		else
		{
			if (num1 < 1024L && type == ByteTypes.Auto || type == ByteTypes.Byte)
			{
				byteType = shortName ? "B" : "Bytes";
				return string.Format(stringFormat, num1.ToString(valueFormat), byteType);
			}

			if (type == ByteTypes.Auto || type == ByteTypes.Kilobyte)
			{
				byteType = shortName ? "Kb" : "Kilobytes";
				num2 = num1;
			}
		}

		return string.Format(stringFormat, (num2 / 1024.0).ToString(valueFormat), byteType);
	}
	public static T MakeCopy<T>(this T source)
	{
		if (!typeof(T).IsSerializable)
		{
			throw new ArgumentException("The type must be serializable.", "source");
		}

		if (source == null)
		{
			return default;
		}

#if FERRITE
		// .NET removed BinaryFormatter: copy the same graph (every field, references kept) by reflection
		return (T)DeepCopy(source, new Dictionary<object, object>(ReferenceEqualityComparer.Instance));
#else
		var formatter = new BinaryFormatter();

		using var stream = new MemoryStream();
		{
			formatter.Serialize(stream, source);
			stream.Seek(0, SeekOrigin.Begin);

			return (T)formatter.Deserialize(stream);
		}
#endif
	}

#if FERRITE
	private static object DeepCopy(object source, Dictionary<object, object> copies)
	{
		if (source == null)
		{
			return null;
		}

		var type = source.GetType();
		if (type.IsPrimitive || type.IsEnum || source is string or decimal or DateTime or TimeSpan or Guid)
		{
			return source;
		}

		if (copies.TryGetValue(source, out var existing))
		{
			return existing;
		}

		if (source is Array array)
		{
			var arrayCopy = (Array)array.Clone();
			copies[source] = arrayCopy;

			var elementType = type.GetElementType();
			if (!elementType.IsPrimitive && !elementType.IsEnum && elementType != typeof(string))
			{
				var indices = new int[array.Rank];
				for (var i = 0; i < array.Length; i++)
				{
					var remainder = i;
					for (var dimension = array.Rank - 1; dimension >= 0; dimension--)
					{
						var length = array.GetLength(dimension);
						indices[dimension] = array.GetLowerBound(dimension) + remainder % length;
						remainder /= length;
					}

					arrayCopy.SetValue(DeepCopy(array.GetValue(indices), copies), indices);
				}
			}

			return arrayCopy;
		}

		var copy = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
		copies[source] = copy;

		for (var current = type; current != null && current != typeof(object); current = current.BaseType)
		{
			foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
			{
				field.SetValue(copy, field.IsNotSerialized ? null : DeepCopy(field.GetValue(source), copies));
			}
		}

		return copy;
	}
#endif
}
