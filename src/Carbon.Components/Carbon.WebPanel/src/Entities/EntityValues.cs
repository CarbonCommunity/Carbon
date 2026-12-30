namespace Carbon;

/// <summary>What can be seen and changed of an entity besides where it is and its flags, all as text.</summary>
internal static partial class EntityValues
{
	/// <summary>What a value is, so the panel knows how to show it. It reads these as numbers.</summary>
	public enum Kind : byte
	{
		Toggle,
		Whole,
		Number,
		Text,
		Choice,
		Vector,
		/// <summary>A Steam ID or the number of a skin: whole, but not to count with.</summary>
		Id
	}

	/// <summary>The part of the panel it goes to.</summary>
	public enum Part : byte
	{
		/// <summary>What people know from playing.</summary>
		Usual,
		/// <summary>A field of the game that prefabs come with.</summary>
		Field,
		/// <summary>A field in which the game keeps track of something.</summary>
		State
	}

	public abstract class Value(string key, Part part, Kind kind)
	{
		public readonly string key = key;
		public readonly Part part = part;
		public readonly Kind kind = kind;
		/// <summary>The class it belongs to, for those that are fields.</summary>
		public string owner = string.Empty;

		public abstract bool IsIn(BaseEntity entity);
		public abstract string Read(BaseEntity entity);
		/// <summary>Throws a <see cref="FormatException"/> with what is wrong, for the one who typed it.</summary>
		public abstract void Write(BaseEntity entity, string text);

		public virtual string[] ChoicesOf(BaseEntity entity)
		{
			return [];
		}
	}

	/// <summary>Everything of one entity. The fields are many, so only when someone wants to see them.</summary>
	public static List<Value> Of(BaseEntity entity, bool withFields)
	{
		var all = new List<Value>();
		for (int i = 0; i < usual.Length; i++)
		{
			if (usual[i].IsIn(entity))
			{
				all.Add(usual[i]);
			}
		}
		if (withFields)
		{
			all.AddRange(FieldsOf(entity));
		}
		return all;
	}

	/// <summary>Answers with what is wrong, or nothing.</summary>
	public static string Set(BaseEntity entity, string key, string text)
	{
		var value = Array.Find(usual, x => x.key == key && x.IsIn(entity)) ?? Array.Find(FieldsOf(entity), x => x.key == key);
		if (value == null)
		{
			return "This entity doesn't have that.";
		}
		try
		{
			value.Write(entity, text);
			return string.Empty;
		}
		catch (FormatException ex)
		{
			return ex.Message;
		}
		catch (OverflowException)
		{
			return "That number is too large.";
		}
	}

	private static float ParseNumber(string text)
	{
		// Not the infinite ones, which break the physics and the health of an entity.
		return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && !float.IsNaN(number) && !float.IsInfinity(number)
			? number
			: throw new FormatException("That isn't a number.");
	}

	private static long ParseWhole(string text)
	{
		return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
			? number
			: throw new FormatException("That isn't a whole number.");
	}

	private static ulong ParseId(string text)
	{
		return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
			? number
			: throw new FormatException("That isn't a whole number.");
	}

	private static bool ParseToggle(string text)
	{
		return text == "1";
	}

	private static string Show(bool value)
	{
		return value ? "1" : "0";
	}

	private static string Show(float value)
	{
		return value.ToString("R", CultureInfo.InvariantCulture);
	}
}
