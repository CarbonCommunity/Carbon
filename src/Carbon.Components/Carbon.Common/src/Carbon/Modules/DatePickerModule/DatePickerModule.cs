using static Carbon.Components.CUI;

namespace Carbon.Modules;

/// <summary>Date picker that plugins and the admin panel can open for a player.</summary>
/// <remarks>Always on.</remarks>
public partial class DatePickerModule : CarbonModule<EmptyModuleConfig, EmptyModuleData>
{
	public AdminModule Admin { get; internal set; }
	public readonly Handler Handler = new();

	public override string Name => "DatePicker";
	public override VersionNumber Version => new(1, 0, 0);
	public override Type Type => typeof(DatePickerModule);
	public override bool EnabledByDefault => true;
	public override bool ForceEnabled => true;

	public const string OnDatePicked = "datepicker_ondatepicked";
	public const string PanelId = "carbonuidatepicker";
	public const string PanelCursorLockId = "carbonuidatepickercurlock";

	internal static float AnimationLength = 0.005f;
	internal static float CurrentAnimation = 0f;

	internal static readonly string[] Months = new string[]
	{
			"January", "February", "March", "April", "May", "June",
			"July", "August", "September", "October", "November", "December"
	};

	public override bool InitEnd()
	{
		Admin = GetModule<AdminModule>();
		return base.InitEnd();
	}

	public void Open(BasePlayer player, Action<DateTime> onDatePicked)
	{
		if (!ModuleConfiguration.Enabled)
		{
			var empty = string.Empty;
			onDatePicked?.Invoke(default);
			return;
		}

		DrawCursorLocker(player);
		Draw(player, onDatePicked);
	}
	public void Close(BasePlayer player)
	{
		if (player == null) return;

		var ap = Admin.GetPlayerSession(player);
		ap.ClearStorage(ap.SelectedTab, PanelId);
		ap.ClearStorage(ap.SelectedTab, OnDatePicked);
		Handler.Destroy(PanelId, player);
		Handler.Destroy(PanelCursorLockId, player);
	}

	internal void Draw(BasePlayer player, Action<DateTime> onDatePicked, DateTime? selection = null)
	{
		if (player == null) return;

		var ap = Admin.GetPlayerSession(player);

		var date = selection ?? DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Unspecified);
		ap.SetStorage(ap.SelectedTab, OnDatePicked, onDatePicked);
		ap.SetStorage(ap.SelectedTab, PanelId, date);

		using var cui = new CUI(Handler);

		var container = cui.CreateContainer(PanelId,
			color: "0 0 0 0.75",
			xMin: 0, xMax: 1, yMin: 0, yMax: 1,
			needsCursor: true, destroyUi: PanelId);

		var color = cui.CreatePanel(container, parent: PanelId,
			color: "0 0 0 0.6",
			xMin: 0.3f, xMax: 0.7f, yMin: 0.275f, yMax: 0.825f);
		var main = cui.CreatePanel(container, parent: color,
			color: "0 0 0 0.5",
			blur: true);

		cui.CreateText(container, parent: main,
			color: "1 1 1 0.8",
			text: "<b>Date Picker</b>", 18,
			xMin: 0f, yMin: 0.8f, xMax: 1f, yMax: 0.98f,
			align: TextAnchor.UpperCenter,
			font: Handler.FontTypes.RobotoCondensedBold);

		#region Main

		var scale = 20f;
		var offset = scale * 0.770f;
		var total = (scale * 2) - 8f;

		var topRightColor = Color.blue;
		var bottomRightColor = Color.green;
		var topLeftColor = Color.red;
		var bottomLeftColor = Color.yellow;

		var year = cui.CreatePanel(container, main,
			color: "1 1 1 0.1",
			xMin: 0.15f, xMax: 0.85f, yMin: 0.86f, yMax: 0.92f);
		cui.CreateProtectedInputField(container, year, "1 1 1 0.7", $"{date.Year}", 10, 4, false, command: PanelId + $".action yearchange ");
		cui.CreateProtectedButton(container, year, "1 1 1 0.2", "1 1 1 0.7", "<", 8,
			xMin: 0f, xMax: 0.1f, command: PanelId + $".action yearappend -1");
		cui.CreateProtectedButton(container, year, "1 1 1 0.2", "1 1 1 0.7", ">", 8,
			xMin: 0.9f, xMax: 1f, command: PanelId + $".action yearappend 1");

		var months = cui.CreatePanel(container, parent: main,
			color: "0 0 0 0",
			xMin: 0.15f, xMax: 0.85f, yMin: 0.71f, yMax: 0.85f);
		var monthHeight = 1f;
		var monthOffset = 0f;
		var monthWidth = 1f / (Months.Length / 2);
		for (float i = 0; i < Months.Length; i++)
		{
			cui.CreateProtectedButton(container, months,
				color: $"1 1 1 {(date.Month == i + 1 ? 0.2 : 0.1)}",
				textColor: "1 1 1 0.7",
				text: Months[(int)i], size: 8,
				xMin: monthOffset, xMax: monthOffset + monthWidth,
				yMin: monthHeight - 0.5f, yMax: monthHeight, command: PanelId + $".action monthchange {i + 1}");
			monthOffset += monthWidth;

			if (i == (Months.Length - 1) / 2)
			{
				monthOffset = 0f;
				monthHeight = 0.5f;
			}
		}

		var days = cui.CreatePanel(container, parent: main,
			color: "0 0 0 0",
			xMin: 0.15f, xMax: 0.85f, yMin: 0.15f, yMax: 0.7f);
		var totalDaysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
		var daysOffset = 0f;
		var daysHeight = 1f / (31 / 6);
		var dayWidth = 1f / 7f;
		var daysHeightOffset = 1f;
		for (float i = 0; i < totalDaysInMonth; i++)
		{
			cui.CreateProtectedButton(container, days, $"1 1 1 {(date.Day == i + 1 ? 0.2 : 0.05)}", "1 1 1 0.7", $"{i + 1}", 8,
				xMin: daysOffset, xMax: daysOffset + dayWidth,
				yMin: daysHeightOffset - daysHeight, yMax: daysHeightOffset, command: PanelId + $".action daychange {i + 1}");
			daysOffset += dayWidth;

			if ((i + 1) % 7 == 0)
			{
				daysOffset = 0f;
				daysHeightOffset -= daysHeight;
			}
		}

		#endregion

		cui.CreateProtectedButton(container, parent: main,
			color: "0.2 0.6 0.2 0.5",
			textColor: "0.5 1 0.5 1",
			text: "NOW", 9,
			xMin: 0.9f, xMax: 0.95f, yMin: 0.95f, yMax: 0.99f,
			command: PanelId + ".action reset");

		cui.CreateProtectedButton(container, parent: main,
			color: "0.6 0.2 0.2 0.9",
			textColor: "1 0.5 0.5 1",
			text: "X", 8,
			xMin: 0.96f, xMax: 0.99f, yMin: 0.95f, yMax: 0.99f,
			command: PanelId + ".close",
			font: Handler.FontTypes.DroidSansMono);

		cui.CreateProtectedButton(container, main, "0.3 1 0.3 0.2", "0.8 1 0.8 1", "CONFIRM".SpacedString(1), 8,
			xMin: 0.4f, xMax: 0.6f, yMin: 0.05f, yMax: 0.12f,
			command: PanelId + $".action confirm");

		cui.Send(container, player);

		CurrentAnimation = 0;
	}
	internal void DrawCursorLocker(BasePlayer player)
	{
		using var cui = new CUI(Handler);

		var container = cui.CreateContainer(PanelCursorLockId,
			color: "0 0 0 0",
			xMin: 0, xMax: 0, yMin: 0, yMax: 0,
			fadeIn: 0.005f,
			needsCursor: true);

		cui.Send(container, player);
	}

	#region Commands

	[ProtectedCommand(PanelId + ".close")]
	private void CloseDatePickerUI(ConsoleSystem.Arg args)
	{
		Close(args.Player());
	}
	[ProtectedCommand(PanelId + ".action")]
	private void ActionDatePickerUI(ConsoleSystem.Arg args)
	{
		var player = args.Player();
		var ap = Admin.GetPlayerSession(player);
		if (ap.GetStorage<DateTime?>(ap.SelectedTab, PanelId) is not DateTime date) return;

		var onDatePicked = ap.GetStorage<Action<DateTime>>(ap.SelectedTab, OnDatePicked);
		var year = date.Year;
		var month = date.Month;
		var day = date.Day;

		switch (args.GetString(0))
		{
			case "yearchange":
				year = args.GetInt(1, DateTime.UtcNow.Year);
				break;

			case "monthchange":
				month = args.GetInt(1, 1).Clamp(1, 12);
				break;

			case "daychange":
				day = args.GetInt(1, 1);
				break;

			case "yearappend":
				year += args.GetInt(1, 0);
				break;

			case "reset":
				Draw(player, onDatePicked);
				return;

			case "confirm":
				Close(player);
				onDatePicked?.Invoke(date);
				return;
		}

		year = year.Clamp(1977, 2100);
		day = day.Clamp(1, DateTime.DaysInMonth(year, month));
		Draw(player, onDatePicked, new DateTime(year, month, day));
	}

	#endregion
}
