using Color = System.Drawing.Color;

namespace Carbon.Components.Graphics;

/// <summary>
/// Carbon base-line for multithreaded Chart image generating, drawn by <see cref="Canvas"/> on every platform.
/// </summary>
public struct Chart
{
	public string Name;
	public ChartSettings Settings;
	public ChartRect Rect;
	public Layer[] Layers;

	internal int width;
	internal int height;
	internal Color background;
	internal string[] verticalLabels;
	internal string[] horizontalLabels;
	internal Color textColor;
	internal Action<byte[], Exception> onProcessEnded;
	internal byte[] image;

	public static Chart Create(string name, int width, int height, ChartSettings settings, ChartRect rect,
		Layer[] layers, string[] verticalLabels, string[] horizontalLabels, Color textColor, Color background)
	{
		Chart chart = default;

		chart.Name = name;
		chart.Settings = settings;
		chart.Rect = rect;
		chart.Layers = layers;
		chart.verticalLabels = verticalLabels;
		chart.horizontalLabels = horizontalLabels;
		chart.width = width;
		chart.height = height;
		chart.background = background;
		chart.textColor = textColor;

		return chart;
	}

	public void StartProcess(Action<byte[], Exception> onProcessEnded = null)
	{
		this.onProcessEnded = onProcessEnded;

		var thread = new ProcessingThread();
		thread.Chart = this;
		thread.Start();
		Community.Runtime.Core.persistence.StartCoroutine(thread.WaitFor());
	}

	public struct ChartSettings
	{
		public bool VerticalLabels;
		public bool HorizontalLabels;
		/// <summary>
		/// Dim gray when left empty.
		/// </summary>
		public Color GridColor;
	}
	public struct ChartRect
	{
		public float Width;
		public float Height;
		public float X;
		public float Y;
	}

	public class Layer
	{
		public string Name;
		public ulong[] Data;
		public bool Disabled;
		public LayerSettings LayerSettings;

		public void ToggleDisabled()
		{
			Disabled = !Disabled;
		}
	}
	public class LayerSettings
	{
		public Color Color;
		public int Shadows;
	}

	internal void DrawChart(Canvas canvas, IEnumerable<Layer> layers, string[] verticalLabels, string[] horizontalLabels)
	{
		var grid = Settings.GridColor.A == 0 ? Color.DimGray : Settings.GridColor;

		if (Settings.HorizontalLabels)
		{
			for (int i = 0; i < horizontalLabels.Length; i++)
			{
				var x = Rect.X + (i) * (Rect.Width / (horizontalLabels.Length - 1));
				var y = Rect.Y + Rect.Height + 5;
				canvas.DrawText(horizontalLabels[i], textColor, x, y + 15, Canvas.TextAlign.Center);
			}
		}

		if (Settings.VerticalLabels)
		{
			for (int i = 0; i < verticalLabels.Length; i++)
			{
				var x = Rect.X - 15;
				var y = Rect.Y + Rect.Height - i * (Rect.Height / (verticalLabels.Length - 1));
				canvas.DrawText(verticalLabels[i], textColor, x, y, Canvas.TextAlign.Right);
			}
		}

		for (int i = 0; i < verticalLabels.Length; i++)
		{
			var y = Rect.Y + Rect.Height - (i) * (Rect.Height / (verticalLabels.Length - 1));
			canvas.DrawLine(grid, Rect.X, y, Rect.X + Rect.Width, y);
		}

		for (int i = 0; i < horizontalLabels.Length; i++)
		{
			var x = Rect.X + (i) * (Rect.Width / (horizontalLabels.Length - 1));
			canvas.DrawLine(grid, x, Rect.Y, x, Rect.Y + Rect.Height);
		}

		canvas.DrawLine(grid, Rect.X, Rect.Y, Rect.X, Rect.Y + Rect.Height);
		canvas.DrawLine(grid, Rect.X, Rect.Y + Rect.Height, Rect.X + Rect.Width, Rect.Y + Rect.Height);

		foreach (var layer in layers)
		{
			if (layer.Disabled || layer.Data is not { Length: > 0 })
			{
				continue;
			}

			DrawChartContentShadows(canvas, layer.Data, Rect.Width, Rect.Height, Rect.X, Rect.Y, layer.LayerSettings);
		}

		foreach (var layer in layers)
		{
			if (layer.Disabled || layer.Data is not { Length: > 0 })
			{
				continue;
			}

			DrawChartContentLineDots(canvas, layer.Data, Rect.Width, Rect.Height, Rect.X, Rect.Y, layer.LayerSettings);
		}
	}
	internal void DrawChartContentShadows(Canvas canvas, ulong[] data, float chartWidth, float chartHeight, float chartX, float chartY, LayerSettings layerSettings)
	{
		var highestValue = Math.Max(data.Max(), 1UL);
		var spaceBetweenPoints = chartWidth / Math.Max(data.Length - 1, 1);
		var bottom = chartY + chartHeight;

		for (int i = 0; i < data.Length - 1; i++)
		{
			var x = chartX + spaceBetweenPoints * i;
			var y = chartY + chartHeight - data[i] * (chartHeight / highestValue);
			var nextX = chartX + spaceBetweenPoints * (i + 1);
			var nextY = chartY + chartHeight - data[i + 1] * (chartHeight / highestValue);

			void CreateShadow(float multiply, int alpha)
			{
				canvas.FillColumns(Color.FromArgb(alpha.Clamp(0, 255), layerSettings.Color), x, y * multiply, nextX, nextY * multiply, bottom);
			}

			for (float s = 1; s < layerSettings.Shadows; s++)
			{
				CreateShadow(
					s.Scale(0, layerSettings.Shadows, 1f, 0.75f),
					(int)s.Scale(0, layerSettings.Shadows, 25f, 0f));
			}

			if (layerSettings.Shadows > 0)
			{
				CreateShadow(1, (int)(layerSettings.Color.A * 0.2f));
			}
		}
	}
	internal void DrawChartContentLineDots(Canvas canvas, ulong[] data, float chartWidth, float chartHeight, float chartX, float chartY, LayerSettings layerSettings)
	{
		var highestValue = Math.Max(data.Max(), 1UL);
		var spaceBetweenPoints = chartWidth / Math.Max(data.Length - 1, 1);

		for (int i = 0; i < data.Length; i++)
		{
			var final = i >= data.Length - 1;
			var x = chartX + spaceBetweenPoints * i;
			var y = chartY + chartHeight - data[i] * (chartHeight / highestValue);

			var nextX = final ? x : chartX + spaceBetweenPoints * (i + 1);
			var nextY = final ? y : chartY + chartHeight - data[i + 1] * (chartHeight / highestValue);

			canvas.DrawLine(layerSettings.Color, x, y, nextX, nextY, 2f);
		}

		for (int i = 0; i < data.Length; i++)
		{
			var x = chartX + spaceBetweenPoints * i;
			var y = chartY + chartHeight - data[i] * (chartHeight / highestValue);
			canvas.FillCircle(layerSettings.Color, x, y, 7.5f);
		}
	}

	public class ProcessingThread : BaseThreadedJob
	{
		public Chart Chart;
		public Exception Exception;

		public override void ThreadFunction()
		{
			try
			{
				var canvas = new Canvas(Chart.width, Chart.height);
				canvas.Clear(Chart.background);

				Chart.DrawChart(canvas, Chart.Layers, Chart.verticalLabels, Chart.horizontalLabels);

				Chart.image = canvas.ToPng();
			}
			catch (Exception ex)
			{
				Exception = ex;
				Logger.Error("Chart processing failed! Report to developers", ex);
			}

			base.ThreadFunction();
		}

		public override void OnFinished()
		{
			Chart.onProcessEnded?.Invoke(Chart.image, Exception);

			base.OnFinished();
		}
	}
}
