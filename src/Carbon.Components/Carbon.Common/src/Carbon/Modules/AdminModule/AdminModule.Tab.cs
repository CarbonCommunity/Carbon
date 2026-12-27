using Facepunch;

namespace Carbon.Modules;

public partial class AdminModule
{
	public class Tab : IDisposable
	{
		public string Id;
		public string Name;
		public string Access;
		public Plugin Plugin;
		public Action<Tab, CUI, CuiElementContainer, string, PlayerSession> Over, Under, Override;
		public Dictionary<int, OptionPool> Columns = new();
		public Action<PlayerSession, Tab> OnChange;
		public TabDialog Dialog;
		public bool IsFullscreen;
		internal Func<PlayerSession, Tab> CreateInstance;
		internal Tab Definition;

		public Tab(string id, string name, Plugin plugin, Action<PlayerSession, Tab> onChange = null, string access = null)
		{
			Id = id;
			Name = name;
			Plugin = plugin;
			OnChange = onChange;
			Access = access;
		}

		/// <summary>The admin's own copy of this tab, or the tab itself when it is shared.</summary>
		public Tab ForSession(PlayerSession session)
		{
			if (CreateInstance == null) return this;

			if (!session.Tabs.TryGetValue(Id, out var tab) || tab.Definition != this)
			{
				session.Tabs[Id] = tab = CreateInstance(session);
				tab.Definition = this;
			}
			return tab;
		}

		public void ClearColumn(int column, bool erase = false)
		{
			if (Columns.TryGetValue(column, out var rows))
			{
				rows.ClearToPool();

				if (erase)
				{
					Columns[column] = null;
					Columns.Remove(column);
				}
			}
		}
		public void ClearAfter(int index, bool erase = false)
		{
			var count = Columns.Count;

			for (int i = 0; i < count; i++)
			{
				if (i >= index) ClearColumn(i, erase);
			}
		}
		public Tab AddColumn(int column, bool clear = false)
		{
			if (!Columns.TryGetValue(column, out var options))
			{
				Columns[column] = options = new();
			}

			if (clear)
			{
				options.ClearToPool();
			}

			return this;
		}
		public Tab AddRow(int column, Option row, bool hidden = false)
		{
			var isPinned = column < 0;
			column = Mathf.Abs(column) - (isPinned ? 1 : 0);
			row.CurrentlyHidden = row.Hidden = hidden;

			if (!Columns.TryGetValue(column, out var options))
			{
				Columns[column] = options = new();
			}

			if (isPinned)
			{
				options.pinnedOption = row;
			}
			else
			{
				options.Add(row);
			}

			return this;
		}
		public Tab InsertRow(int column, int index, Option row, bool hidden = false)
		{
			row.CurrentlyHidden = row.Hidden = hidden;

			if (!Columns.TryGetValue(column, out var options))
			{
				Columns[column] = options = new();
			}

			options.Insert(index, row);

			return this;
		}

		public Tab AddName(int column, string name, TextAnchor align = TextAnchor.MiddleLeft, bool hidden = false)
		{
			var option = Pool.Get<OptionName>();
			option.Name = name;
			option.Align = align;

			return AddRow(column, option, hidden);
		}
		public Tab AddButton(int column, string name, Action<PlayerSession> callback, Func<PlayerSession, OptionButton.Types> type = null, TextAnchor align = TextAnchor.MiddleCenter, bool hidden = false)
		{
			var option = Pool.Get<OptionButton>();
			option.Name = name;
			option.Align = align;
			option.Callback = callback;
			option.Type = type;

			return AddRow(column, option, hidden);
		}
		public Tab AddToggle(int column, string name, Action<PlayerSession> callback, Func<PlayerSession, bool> isOn = null, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionToggle>();
			option.Name = name;
			option.Callback = callback;
			option.IsOn = ap =>
			{
				try
				{
					return (isOn?.Invoke(ap)).GetValueOrDefault(false);
				}
				catch (Exception ex)
				{
					Logger.Error($"AddToggle[{column}][{name}] failed", ex);
				}

				return false;
			};
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddText(int column, string name, int size, string color, TextAnchor align = TextAnchor.MiddleCenter, CUI.Handler.FontTypes font = CUI.Handler.FontTypes.RobotoCondensedRegular, bool isInput = false, bool hidden = false)
		{
			var option = Pool.Get<OptionText>();
			option.Name = name;
			option.Size = size;
			option.Color = color;
			option.Align = align;
			option.Font = font;
			option.IsInput = isInput;

			return AddRow(column, option, hidden);
		}
		public Tab AddInput(int column, string name, Func<PlayerSession, string> placeholder, int characterLimit, bool readOnly, Action<PlayerSession, object[]> callback = null, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionInput>();
			option.Name = name;
			option.Placeholder = placeholder;
			option.CharacterLimit = characterLimit;
			option.ReadOnly = readOnly;
			option.Callback = callback;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddInput(int column, string name, Func<PlayerSession, string> placeholder, Action<PlayerSession, object[]> callback = null, string tooltip = null, bool hidden = false)
		{
			return AddInput(column, name, placeholder, 0, callback == null, callback, tooltip, hidden);
		}
		public Tab AddEnum(int column, string name, Action<PlayerSession, bool> callback, Func<PlayerSession, string> text, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionEnum>();
			option.Name = name;
			option.Callback = callback;
			option.Text = text;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddDropdown(int column, string name, Func<PlayerSession, int> index, Action<PlayerSession, int> callback, string[] options, string[] optionsIcons = null, float optionsIconScale = 0f, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionDropdown>();
			option.Name = name;
			option.Index = index;
			option.Callback = callback;
			option.Options = options;
			option.OptionsIcons = optionsIcons;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddRange(int column, string name, float min, float max, Func<PlayerSession, float> value, Action<PlayerSession, float> callback, Func<PlayerSession, string> text = null, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionRange>();
			option.Name = name;
			option.Min = min;
			option.Max = max;
			option.Value = value;
			option.Callback = callback;
			option.Text = text;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddButtonArray(int column, params OptionButton[] buttons)
		{
			var option = Pool.Get<OptionButtonArray>();
			option.Name = string.Empty;
			option.Buttons = buttons;

			return AddRow(column, option);
		}
		public Tab AddInputButton(int column, string name, float buttonPriority, OptionInput input, OptionButton button, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionInputButton>();
			option.Name = name;
			option.ButtonPriority = buttonPriority;
			option.Input = input;
			option.Button = button;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddColor(int column, string name, Func<string> color, Action<PlayerSession, string, string, float> callback, string tooltip = null, bool hidden = false)
		{
			var option = Pool.Get<OptionColor>();
			option.Name = name;
			option.Color = color;
			option.Callback = callback;
			option.Tooltip = tooltip;

			return AddRow(column, option, hidden);
		}
		public Tab AddWidget(int column, int height, Action<PlayerSession, CUI, CuiElementContainer, string> callback)
		{
			for (int i = 0; i < height; i++)
			{
				AddRow(column, Pool.Get<OptionSpace>());
			}

			var option = Pool.Get<OptionWidget>();
			option.Name = string.Empty;
			option.Height = height;
			option.Callback = callback;

			return AddRow(column, option);
		}
		public Tab AddChart(int column, string name, TextAnchor nameAlign, int nameSize, Components.Graphics.Chart.Layer[] layers, string[] verticalLabels, IEnumerable<string> horizontalLabels, Components.Graphics.Chart.ChartSettings settings, bool responsive = true)
		{
			var chartIndex = Columns[column].Count;

			for (int i = 0; i < 8; i++)
			{
				AddRow(column, Pool.Get<OptionSpace>());
			}

			if (!responsive)
			{
				for (int i = 1; i < Columns.Count; i++)
				{
					for (int z = 0; z < 9; z++)
					{
						InsertRow(i, chartIndex, Pool.Get<OptionSpace>());
					}
				}
			}

			var option = Pool.Get<OptionChart>();
			option.Setup(name, nameAlign, nameSize, layers, verticalLabels, horizontalLabels, settings, responsive);

			return AddRow(column, option);
		}
		public Tab AddSpace(int column)
		{
			var option = Pool.Get<OptionSpace>();
			return AddRow(column, option);
		}

		public void CreateDialog(string title, Action<PlayerSession> onConfirm, Action<PlayerSession> onDecline = null)
		{
			Dialog = new TabDialog(title, onConfirm, onDecline);
		}
		public void ResetHiddens()
		{
			foreach (var column in Columns)
			{
				foreach (var row in column.Value)
				{
					row.CurrentlyHidden = row.Hidden;
				}
			}
		}
		public virtual void Dispose()
		{
			foreach (var column in Columns)
			{
				column.Value.ClearToPool();
			}

			Columns.Clear();
			Columns = null;
		}

		public class TabDialog
		{
			public string Title;
			public Action<PlayerSession> OnConfirm, OnDecline;

			public TabDialog(string title, Action<PlayerSession> onConfirm, Action<PlayerSession> onDecline)
			{
				Title = title;
				OnConfirm = onConfirm;
				OnDecline = onDecline;
			}
		}

		public class OptionPool : List<Option>
		{
			public Option pinnedOption;

			public void ClearToPool()
			{
				ReturnToPool();
				Clear();
			}
			public void ReturnToPool()
			{
				if (pinnedOption != null)
				{
					Pool.Free(ref pinnedOption);
				}
				for (int i = 0; i < Count; i++)
				{
					var option = this[i];
					Pool.Free(ref option);
				}
			}
		}

		public class Option : Pool.IPooled
		{
			public string Name;
			public string Tooltip;
			public bool Hidden;
			public bool CurrentlyHidden;

			public Option() { }
			public Option(string name, string tooltip = null, bool hidden = false)
			{
				Name = name;
				Tooltip = tooltip;
				CurrentlyHidden = Hidden = hidden;
			}

			public void EnterPool()
			{

			}

			public void LeavePool()
			{

			}
		}
		public class OptionName : Option
		{
			public TextAnchor Align;

			public OptionName() { }
			public OptionName(string name, TextAnchor align, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden) { Align = align; }
		}
		public class OptionText : Option
		{
			public int Size;
			public string Color;
			public TextAnchor Align;
			public CUI.Handler.FontTypes Font;
			public bool IsInput;

			public OptionText() { }
			public OptionText(string name, int size, string color, TextAnchor align, CUI.Handler.FontTypes font, bool isInput, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden) { Align = align; Size = size; Color = color; Font = font; IsInput = isInput; }
		}
		public class OptionInput : Option
		{
			public Func<PlayerSession, string> Placeholder;
			public int CharacterLimit;
			public bool ReadOnly;
			public Action<PlayerSession, object[]> Callback;

			public OptionInput() { }
			public OptionInput(string name, Func<PlayerSession, string> placeholder, int characterLimit, bool readOnly, Action<PlayerSession, object[]> args, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Placeholder = ap => { try { return placeholder?.Invoke(ap); } catch (Exception ex) { Logger.Error($"Failed OptionInput.Placeholder callback ({name}): {ex.Message}"); return string.Empty; } };
				Callback = (ap, args2) => { try { args?.Invoke(ap, args2); } catch (Exception ex) { Logger.Error($"Failed OptionInput.Callback callback ({name}): {ex.Message}"); } };
				CharacterLimit = characterLimit;
				ReadOnly = readOnly;
			}
		}
		public class OptionButton : Option
		{
			public Func<PlayerSession, Types> Type;
			public Action<PlayerSession> Callback;
			public TextAnchor Align = TextAnchor.MiddleCenter;

			public enum Types
			{
				None,
				Selected,
				Warned,
				Important
			}

			public OptionButton() { }
			public OptionButton(string name, TextAnchor align, Action<PlayerSession> callback, Func<PlayerSession, Types> type = null, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Align = align;
				Callback = (ap) => { try { callback?.Invoke(ap); } catch (Exception ex) { Logger.Error($"Failed OptionButton.Callback callback ({name}): {ex.Message}"); } };
				Type = (ap) => { try { return (type?.Invoke(ap)).GetValueOrDefault(Types.None); } catch (Exception ex) { Logger.Error($"Failed OptionButton.Type callback ({name}): {ex.Message}"); return Types.None; } };
			}
			public OptionButton(string name, Action<PlayerSession> callback, Func<PlayerSession, Types> type = null, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Callback = callback;
				Type = type;
			}
		}
		public class OptionToggle : Option
		{
			public Func<PlayerSession, bool> IsOn;
			public Action<PlayerSession> Callback;

			public OptionToggle() { }
			public OptionToggle(string name, Action<PlayerSession> callback, Func<PlayerSession, bool> isOn = null, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Callback = (ap) => { try { callback?.Invoke(ap); } catch (Exception ex) { Logger.Error($"Failed OptionToggle.Callback callback ({name}): {ex.Message}"); } };
				IsOn = (ap) => { try { return (isOn?.Invoke(ap)).GetValueOrDefault(false); } catch (Exception ex) { Logger.Error($"Failed OptionToggle.IsOn callback ({name}): {ex.Message}"); return false; } };
			}
		}
		public class OptionEnum : Option
		{
			public Func<PlayerSession, string> Text;
			public Action<PlayerSession, bool> Callback;

			public OptionEnum() { }
			public OptionEnum(string name, Action<PlayerSession, bool> callback, Func<PlayerSession, string> text, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Callback = (ap, value) => { try { callback?.Invoke(ap, value); } catch (Exception ex) { Logger.Error($"Failed OptionEnum.Callback callback ({name}): {ex.Message}"); } };
				Text = (ap) => { try { return text?.Invoke(ap); } catch (Exception ex) { Logger.Error($"Failed OptionToggle.Callback callback ({name}): {ex.Message}"); return string.Empty; } };
			}
		}
		public class OptionRange : Option
		{
			public float Min = 0;
			public float Max = 1;
			public Func<PlayerSession, float> Value;
			public Action<PlayerSession, float> Callback;
			public Func<PlayerSession, string> Text;

			public OptionRange() { }
			public OptionRange(string name, float min, float max, Func<PlayerSession, float> value, Action<PlayerSession, float> callback, Func<PlayerSession, string> text, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Min = min;
				Max = max;
				Callback = (ap, value) => { try { callback?.Invoke(ap, value); } catch (Exception ex) { Logger.Error($"Failed OptionRange.Callback callback ({name}): {ex.Message}"); } };
				Value = (ap) => { try { return (value?.Invoke(ap)).GetValueOrDefault(0); } catch (Exception ex) { Logger.Error($"Failed OptionRange.Callback callback ({name}): {ex.Message}"); return 0f; } };
				Text = (ap) => { try { return text?.Invoke(ap); } catch (Exception ex) { Logger.Error($"Failed OptionRange.Callback callback ({name}): {ex.Message}"); return string.Empty; } };
			}
		}
		public class OptionDropdown : Option
		{
			public Func<PlayerSession, int> Index;
			public Action<PlayerSession, int> Callback;
			public string[] Options;
			public string[] OptionsIcons;

			public OptionDropdown() { }
			public OptionDropdown(string name, Func<PlayerSession, int> index, Action<PlayerSession, int> callback, string[] options, string[] optionsIcons, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Index = (ap) => { try { return (index?.Invoke(ap)).GetValueOrDefault(0); } catch (Exception ex) { Logger.Error($"Failed OptionRange.Callback callback ({name}): {ex.Message}"); return 0; } };
				Callback = (ap, value) => { try { callback?.Invoke(ap, value); } catch (Exception ex) { Logger.Error($"Failed OptionRange.Callback callback ({name}): {ex.Message}"); } };
				Options = options;
				OptionsIcons = optionsIcons;
			}
		}
		public class OptionInputButton : Option
		{
			public OptionInput Input;
			public OptionButton Button;
			public float ButtonPriority = 0.25f;

			public OptionInputButton() { }
			public OptionInputButton(string name, float buttonPriority, OptionInput input, OptionButton button, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				ButtonPriority = buttonPriority;
				Input = input;
				Button = button;
			}
		}
		public class OptionButtonArray : Option
		{
			public OptionButton[] Buttons;

			public OptionButtonArray() { }
			public OptionButtonArray(string name, string tooltip = null, bool hidden = false, params OptionButton[] buttons) : base(name, tooltip, hidden)
			{
				Buttons = buttons;
			}
		}
		public class OptionColor : Option
		{
			public Func<string> Color;
			public Action<PlayerSession, string, string, float> Callback;

			public OptionColor() { }
			public OptionColor(string name, Func<string> color, Action<PlayerSession, string, string, float> callback, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Color = color;
				Callback = callback;
			}
		}
		public class OptionWidget : Option
		{
			public int Height = 1;
			public string WidgetPanel;
			public Action<PlayerSession, CUI, CuiElementContainer, string> Callback;

			public OptionWidget() { }
			public OptionWidget(string name, int height, Action<PlayerSession, CUI, CuiElementContainer, string> callback, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
				Height = height;
				Callback = callback;
			}
		}
		public class OptionSpace : Option
		{
			public OptionSpace() { }
			public OptionSpace(string name, string tooltip = null, bool hidden = false) : base(name, tooltip, hidden)
			{
			}
		}
		public class OptionChart : Option
		{
			public static ChartCacheDatabase Cache = new();

			public class ChartCacheDatabase : Dictionary<string, ChartCache>
			{
				public ChartCache GetOrProcessCache(string identifier, Components.Graphics.Chart chart, Action<ChartCache> onProcessed)
				{
					if (string.IsNullOrEmpty(identifier))
					{
						return default;
					}

					if (TryGetValue(identifier, out var chartCache) && chartCache.Status != ChartCache.StatusTypes.Failure)
					{
						onProcessed?.Invoke(chartCache);
						return chartCache;
					}

					chartCache.Dispose();
					chartCache = default;
					chartCache.ViewingPool = new();
					chartCache.Status = ChartCache.StatusTypes.Processing;

					chart.StartProcess((data, exception) =>
					{
						if (exception != null)
						{
							chartCache.Status = ChartCache.StatusTypes.Failure;
							this[identifier] = chartCache;
							onProcessed?.Invoke(chartCache);
							return;
						}

						chartCache.Status = ChartCache.StatusTypes.Finalized;
						chartCache.Crc = FileStorage.ComputeCrc(data);
						chartCache.Data = data;
						this[identifier] = chartCache;
						onProcessed?.Invoke(chartCache);
					});

					return this[identifier] = chartCache;
				}

				public void ClearPlayerViewer(ulong player)
				{
					foreach (var cache in this)
					{
						cache.Value.ClearPlayerViewer(player);
					}
				}
			}

			public struct ChartCache
			{
				public enum StatusTypes
				{
					Finalized,
					Processing,
					Failure
				}

				public StatusTypes Status;
				public uint Crc;
				public byte[] Data;
				public List<ulong> ViewingPool;

				public void ClearPlayerViewer(ulong player)
				{
					ViewingPool?.RemoveAll(x => x == player);
				}
				public bool HasPlayerReceivedData(ulong player)
				{
					var has = ViewingPool.Contains(player);

					if (!has)
					{
						ViewingPool.Add(player);
					}

					return has;
				}

				public void Dispose()
				{
					if (Data != null)
					{
						Array.Clear(Data, 0, Data.Length);
					}

					Data = null;
					Crc = default;
					Status = default;
					ViewingPool?.Clear();
					ViewingPool = null;
				}
			}

			public bool Responsive;
			public int NameSize = 20;
			public TextAnchor NameAlign = TextAnchor.UpperLeft;
			public const int Height = 8;
			public Components.Graphics.Chart.ChartSettings Settings;
			public Components.Graphics.Chart Chart;

			internal string _identifier { get; private set; }

			public string GetIdentifier(bool reset = false)
			{
				if (reset || string.IsNullOrEmpty(_identifier))
				{
					_identifier = GenerateIdentifier();
				}

				return _identifier;
			}
			public string GenerateIdentifier()
			{
				return $"chart_{Chart.Name.Replace(" ", string.Empty)}_{Chart.Layers.Where(x => !x.Disabled).Select(x => $"{x.Name.Replace(" ", string.Empty)}_{x.LayerSettings.Shadows}").ToString("_")}{Chart.Layers.Where(x => !x.Disabled).SumULong(x => (ulong)(x.Name.Length) + x.Data.SumULong(y => y) + (ulong)(x.Disabled ? 0 : 1))}";
			}

			public bool IsEmpty()
			{
				return Chart.Layers.Length == 0;
			}

			public OptionChart() { }

			public void Setup(string name, TextAnchor nameAlign, int nameSize, Components.Graphics.Chart.Layer[] layers,
				string[] verticalLabels, IEnumerable<string> horizontalLabels,
				Components.Graphics.Chart.ChartSettings settings, bool responsive)
			{
				Name = name;
				NameAlign = nameAlign;
				NameSize = nameSize;
				Responsive = responsive;
				Components.Graphics.Chart.ChartRect rect = default;
				const float xOffset = 75;
				const int width = 10750;
				rect.Width = width - (xOffset * 2f);
				rect.Height = 450;
				rect.X = xOffset;
				rect.Y = 100;

				Chart = Components.Graphics.Chart.Create(name, width, 600, settings, rect, layers, verticalLabels,
					horizontalLabels.ToArray(), System.Drawing.Color.White, System.Drawing.Color.Transparent);

				GetIdentifier();
			}
		}
	}
}
