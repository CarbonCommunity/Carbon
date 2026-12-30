namespace Carbon;

/// <summary>The fields the game keeps in the entity itself, by the names they have there. Most of them have no meaning without knowing the game.</summary>
internal static partial class EntityValues
{
	private static readonly Dictionary<Type, Value[]> fields = [];

	/// <summary>Those the panel has something better for.</summary>
	private static readonly HashSet<string> replaced =
	[
		nameof(BaseEntity.flags), nameof(BaseEntity.skinID), nameof(BaseEntity.OwnerID), nameof(BaseEntity.enableSaving), nameof(BaseEntity.networkEntityScale),
		nameof(BaseCombatEntity._health), nameof(BaseCombatEntity._maxHealth), nameof(StabilityEntity.grounded), nameof(BuildingBlock.grade), nameof(CodeLock.code),
		nameof(CodeLock.guestCode), nameof(CodeLock.hasCode), nameof(CodeLock.hasGuestCode), nameof(VendingMachine.shopName), nameof(SleepingBag.niceName),
		nameof(SleepingBag.deployerUserID)
	];

	/// <summary>
	/// What <see cref="BasePlayer"/> keeps says who is an admin, and a <see cref="CommandBlock"/> runs what is in it on the console. Whoever may change
	/// entities may do neither.
	/// </summary>
	private static bool IsOffLimits(Type type)
	{
		return type == typeof(BasePlayer) || type == typeof(CommandBlock);
	}

	private static Value[] FieldsOf(BaseEntity entity)
	{
		if (IsReal(entity))
		{
			return [];
		}
		var type = entity.GetType();
		if (!fields.TryGetValue(type, out var known))
		{
			fields[type] = known = FindFields(type);
		}
		return known;
	}

	private static Value[] FindFields(Type type)
	{
		var found = new List<Value>();
		var names = new HashSet<string>(replaced);
		// What the network goes by is below BaseEntity.
		for (var own = type; own != null && own != typeof(BaseNetworkable); own = own.BaseType)
		{
			if (IsOffLimits(own))
			{
				continue;
			}
			foreach (var field in own.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
			{
				// Properties keep theirs in one with a name nobody can type.
				if (!field.IsInitOnly && field.Name[0] != '<' && KindOf(field.FieldType) is { } kind && names.Add(field.Name))
				{
					found.Add(new Field(field, kind));
				}
			}
		}
		return [.. found];
	}

	private static Kind? KindOf(Type type)
	{
		if (type.IsEnum)
		{
			// Those can be several at once.
			return type.IsDefined(typeof(FlagsAttribute), false) ? null : Kind.Choice;
		}
		return Type.GetTypeCode(type) switch
		{
			TypeCode.Boolean => Kind.Toggle,
			TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 => Kind.Whole,
			TypeCode.UInt64 => Kind.Id,
			TypeCode.Single or TypeCode.Double => Kind.Number,
			TypeCode.String => Kind.Text,
			_ => type == typeof(Vector3) ? Kind.Vector : null
		};
	}

	private sealed class Field : Value
	{
		private readonly FieldInfo field;

		public Field(FieldInfo field, Kind kind) : base(field.Name, field.IsDefined(typeof(NonSerializedAttribute), false) ? Part.State : Part.Field, kind)
		{
			this.field = field;
			owner = field.DeclaringType.Name;
		}

		public override bool IsIn(BaseEntity entity)
		{
			return field.DeclaringType.IsInstanceOfType(entity);
		}

		public override string Read(BaseEntity entity)
		{
			return field.GetValue(entity) switch
			{
				null => string.Empty,
				bool value => Show(value),
				float value => Show(value),
				Vector3 value => $"{Show(value.x)} {Show(value.y)} {Show(value.z)}",
				IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
				var value => value.ToString()
			};
		}

		public override void Write(BaseEntity entity, string text)
		{
			field.SetValue(entity, Parse(text));
			entity.SendNetworkUpdate();
		}

		public override string[] ChoicesOf(BaseEntity entity)
		{
			return field.FieldType.IsEnum ? Enum.GetNames(field.FieldType) : [];
		}

		private object Parse(string text)
		{
			switch (kind)
			{
				case Kind.Toggle:
					return ParseToggle(text);
				case Kind.Whole:
					return Convert.ChangeType(ParseWhole(text), field.FieldType, CultureInfo.InvariantCulture);
				case Kind.Id:
					return ParseId(text);
				case Kind.Number:
					return Convert.ChangeType(ParseNumber(text), field.FieldType, CultureInfo.InvariantCulture);
				case Kind.Choice:
					return Enum.IsDefined(field.FieldType, text) ? Enum.Parse(field.FieldType, text) : throw new FormatException("That isn't one of the choices.");
				case Kind.Vector:
					var numbers = text.Split(' ');
					return numbers.Length == 3
						? new Vector3(ParseNumber(numbers[0]), ParseNumber(numbers[1]), ParseNumber(numbers[2]))
						: throw new FormatException("That isn't three numbers.");
				default:
					return text;
			}
		}
	}
}
