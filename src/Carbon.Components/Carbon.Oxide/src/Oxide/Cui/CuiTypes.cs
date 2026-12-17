using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using CarbonCui = Carbon.Components;

namespace Oxide.Game.Rust.Cui;

public interface ICuiComponent : CarbonCui.ICuiComponent;

public interface ICuiColor : CarbonCui.ICuiColor;

public interface ICuiEnableable : CarbonCui.ICuiEnableable;

public interface ICuiGraphic : CarbonCui.ICuiGraphic;

public enum TimerFormat
{
	None,
	SecondsHundreth,
	MinutesSeconds,
	MinutesSecondsHundreth,
	HoursMinutes,
	HoursMinutesSeconds,
	HoursMinutesSecondsMilliseconds,
	HoursMinutesSecondsTenths,
	DaysHoursMinutes,
	DaysHoursMinutesSeconds,
	Custom
}

public class ComponentConverter : CarbonCui.ComponentConverter;

public class JsonContext : CarbonCui.JsonContext;

public class CuiElementContainer : CarbonCui.CuiElementContainer;

public class CuiElement : CarbonCui.CuiElement;

public class CuiButton : CarbonCui.CuiButton;

public class CuiLabel : CarbonCui.CuiLabel;

public class CuiPanel : CarbonCui.CuiPanel;

public class CuiRectTransform : CarbonCui.CuiRectTransform;

public abstract class CuiLayoutGroupComponent : CarbonCui.CuiLayoutGroupComponent, ICuiComponent, ICuiEnableable;

public class CuiCountdownComponent : CarbonCui.CuiCountdownComponent, ICuiComponent, ICuiEnableable
{
	[JsonConverter(typeof(StringEnumConverter))]
	[JsonProperty("timerFormat")]
	public new TimerFormat TimerFormat
	{
		get => (TimerFormat)base.TimerFormat;
		set => base.TimerFormat = (CarbonCui.TimerFormat)value;
	}
}

public class CuiButtonComponent : CarbonCui.CuiButtonComponent, ICuiComponent, ICuiColor, ICuiEnableable, ICuiGraphic;

public class CuiImageComponent : CarbonCui.CuiImageComponent, ICuiComponent, ICuiColor, ICuiEnableable, ICuiGraphic;

public class CuiRawImageComponent : CarbonCui.CuiRawImageComponent, ICuiComponent, ICuiColor, ICuiEnableable, ICuiGraphic;

public class CuiTextComponent : CarbonCui.CuiTextComponent, ICuiComponent, ICuiColor, ICuiEnableable, ICuiGraphic;

public class CuiInputFieldComponent : CarbonCui.CuiInputFieldComponent, ICuiComponent, ICuiColor, ICuiEnableable, ICuiGraphic;

public class CuiOutlineComponent : CarbonCui.CuiOutlineComponent, ICuiComponent, ICuiColor, ICuiEnableable;

public class CuiRectTransformComponent : CarbonCui.CuiRectTransformComponent, ICuiComponent;

public class CuiNeedsCursorComponent : CarbonCui.CuiNeedsCursorComponent, ICuiComponent, ICuiEnableable;

public class CuiNeedsKeyboardComponent : CarbonCui.CuiNeedsKeyboardComponent, ICuiComponent, ICuiEnableable;

public class CuiCanvasGroupComponent : CarbonCui.CuiCanvasGroupComponent, ICuiComponent, ICuiEnableable;

public class CuiMaskComponent : CarbonCui.CuiMaskComponent, ICuiComponent, ICuiEnableable;

public class CuiTooltipComponent : CarbonCui.CuiTooltipComponent, ICuiComponent, ICuiEnableable;

public class CuiScrollViewComponent : CarbonCui.CuiScrollViewComponent, ICuiComponent, ICuiEnableable;

public class CuiGridLayoutGroupComponent : CarbonCui.CuiGridLayoutGroupComponent, ICuiComponent, ICuiEnableable;

public class CuiHorizontalLayoutGroupComponent : CarbonCui.CuiHorizontalLayoutGroupComponent, ICuiComponent, ICuiEnableable;

public class CuiVerticalLayoutGroupComponent : CarbonCui.CuiVerticalLayoutGroupComponent, ICuiComponent, ICuiEnableable;

public class CuiContentSizeFitterComponent : CarbonCui.CuiContentSizeFitterComponent, ICuiComponent, ICuiEnableable;

public class CuiLayoutElementComponent : CarbonCui.CuiLayoutElementComponent, ICuiComponent, ICuiEnableable;

public class CuiDraggableComponent : CarbonCui.CuiDraggableComponent, ICuiComponent, ICuiEnableable;

public class CuiSlotComponent : CarbonCui.CuiSlotComponent, ICuiComponent, ICuiEnableable;

public class CuiScrollbar : CarbonCui.CuiScrollbar, ICuiComponent, ICuiEnableable;
