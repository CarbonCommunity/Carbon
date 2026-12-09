using System.IO.Compression;
using Color = System.Drawing.Color;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Components.Graphics;

/// <summary>
/// A managed RGBA raster with anti-aliased lines, discs, column-filled shapes, a built-in 5x7 font and a PNG encoder.
/// It replaces GDI+ for charts, which .NET only has on Windows.
/// </summary>
public sealed class Canvas
{
	public readonly int Width;
	public readonly int Height;

	private readonly byte[] _pixels;

	public Canvas(int width, int height)
	{
		Width = width;
		Height = height;
		_pixels = new byte[width * height * 4];
	}

	public void Clear(Color color)
	{
		for (var i = 0; i < _pixels.Length; i += 4)
		{
			_pixels[i] = color.R;
			_pixels[i + 1] = color.G;
			_pixels[i + 2] = color.B;
			_pixels[i + 3] = color.A;
		}
	}

	/// <summary>
	/// Blends <paramref name="color"/> over a pixel, <paramref name="coverage"/> scaling its alpha.
	/// </summary>
	public void Blend(int x, int y, Color color, float coverage)
	{
		if ((uint)x >= (uint)Width || (uint)y >= (uint)Height || coverage <= 0f)
		{
			return;
		}

		var sa = color.A / 255f * Math.Min(coverage, 1f);

		if (sa <= 0f)
		{
			return;
		}

		var i = (y * Width + x) * 4;
		var da = _pixels[i + 3] / 255f;
		var oa = sa + da * (1f - sa);

		if (oa <= 0f)
		{
			return;
		}

		var dw = da * (1f - sa);
		_pixels[i] = (byte)((color.R * sa + _pixels[i] * dw) / oa + 0.5f);
		_pixels[i + 1] = (byte)((color.G * sa + _pixels[i + 1] * dw) / oa + 0.5f);
		_pixels[i + 2] = (byte)((color.B * sa + _pixels[i + 2] * dw) / oa + 0.5f);
		_pixels[i + 3] = (byte)(oa * 255f + 0.5f);
	}

	/// <summary>
	/// Draws an anti-aliased line of <paramref name="thickness"/> pixels.
	/// </summary>
	public void DrawLine(Color color, float x0, float y0, float x1, float y1, float thickness = 1f)
	{
		if (!IsFinite(x0) || !IsFinite(y0) || !IsFinite(x1) || !IsFinite(y1))
		{
			return;
		}

		var half = thickness * 0.5f;
		var minX = Math.Max((int)Math.Floor(Math.Min(x0, x1) - half - 1), 0);
		var maxX = Math.Min((int)Math.Ceiling(Math.Max(x0, x1) + half + 1), Width - 1);
		var minY = Math.Max((int)Math.Floor(Math.Min(y0, y1) - half - 1), 0);
		var maxY = Math.Min((int)Math.Ceiling(Math.Max(y0, y1) + half + 1), Height - 1);

		var dx = x1 - x0;
		var dy = y1 - y0;
		var lengthSquared = dx * dx + dy * dy;

		for (var y = minY; y <= maxY; y++)
		{
			var py = y + 0.5f;

			for (var x = minX; x <= maxX; x++)
			{
				var px = x + 0.5f;
				var t = lengthSquared <= 0f ? 0f : ((px - x0) * dx + (py - y0) * dy) / lengthSquared;
				t = t < 0f ? 0f : t > 1f ? 1f : t;

				var ex = px - (x0 + t * dx);
				var ey = py - (y0 + t * dy);
				var distance = (float)Math.Sqrt(ex * ex + ey * ey);

				Blend(x, y, color, half + 0.5f - distance);
			}
		}
	}

	/// <summary>
	/// Fills an anti-aliased disc.
	/// </summary>
	public void FillCircle(Color color, float cx, float cy, float radius)
	{
		if (!IsFinite(cx) || !IsFinite(cy))
		{
			return;
		}

		var minX = Math.Max((int)Math.Floor(cx - radius - 1), 0);
		var maxX = Math.Min((int)Math.Ceiling(cx + radius + 1), Width - 1);
		var minY = Math.Max((int)Math.Floor(cy - radius - 1), 0);
		var maxY = Math.Min((int)Math.Ceiling(cy + radius + 1), Height - 1);

		for (var y = minY; y <= maxY; y++)
		{
			for (var x = minX; x <= maxX; x++)
			{
				var ex = x + 0.5f - cx;
				var ey = y + 0.5f - cy;
				Blend(x, y, color, radius + 0.5f - (float)Math.Sqrt(ex * ex + ey * ey));
			}
		}
	}

	/// <summary>
	/// Fills the shape between <paramref name="x0"/> and <paramref name="x1"/> whose top runs from
	/// <paramref name="top0"/> to <paramref name="top1"/> and whose bottom is <paramref name="bottom"/>.
	/// </summary>
	public void FillColumns(Color color, float x0, float top0, float x1, float top1, float bottom)
	{
		if (!IsFinite(x0) || !IsFinite(x1) || !IsFinite(top0) || !IsFinite(top1) || x1 <= x0)
		{
			return;
		}

		var minX = Math.Max((int)Math.Floor(x0), 0);
		var maxX = Math.Min((int)Math.Ceiling(x1) - 1, Width - 1);

		for (var x = minX; x <= maxX; x++)
		{
			// Horizontal coverage of the column by [x0, x1)
			var horizontal = Math.Min(x + 1f, x1) - Math.Max(x, x0);

			if (horizontal <= 0f)
			{
				continue;
			}

			var t = ((x + 0.5f) - x0) / (x1 - x0);
			var top = top0 + (top1 - top0) * Math.Min(Math.Max(t, 0f), 1f);
			var firstRow = Math.Max((int)Math.Floor(top), 0);
			var lastRow = Math.Min((int)Math.Ceiling(bottom) - 1, Height - 1);

			for (var y = firstRow; y <= lastRow; y++)
			{
				var vertical = Math.Min(y + 1f, bottom) - Math.Max(y, top);
				Blend(x, y, color, horizontal * vertical);
			}
		}
	}

	public enum TextAlign
	{
		Left,
		Center,
		Right
	}

	/// <summary>
	/// Draws text in the built-in font, vertically centred on <paramref name="y"/>.
	/// </summary>
	public void DrawText(string text, Color color, float x, float y, TextAlign align, int scale = 3)
	{
		if (string.IsNullOrEmpty(text))
		{
			return;
		}

		var width = MeasureText(text, scale);
		var left = align switch
		{
			TextAlign.Center => x - width * 0.5f,
			TextAlign.Right => x - width,
			_ => x
		};
		var originX = (int)Math.Round(left);
		var originY = (int)Math.Round(y - GlyphHeight * scale * 0.5f);

		for (var c = 0; c < text.Length; c++)
		{
			var glyph = GetGlyph(text[c]);
			var glyphX = originX + c * GlyphAdvance * scale;

			for (var column = 0; column < GlyphWidth; column++)
			{
				var bits = Font[glyph * GlyphWidth + column];

				for (var row = 0; row < 8; row++)
				{
					if ((bits & (1 << row)) == 0)
					{
						continue;
					}

					for (var sy = 0; sy < scale; sy++)
					{
						for (var sx = 0; sx < scale; sx++)
						{
							Blend(glyphX + column * scale + sx, originY + row * scale + sy, color, 1f);
						}
					}
				}
			}
		}
	}

	public static int MeasureText(string text, int scale = 3)
	{
		return string.IsNullOrEmpty(text) ? 0 : (text.Length * GlyphAdvance - (GlyphAdvance - GlyphWidth)) * scale;
	}

	/// <summary>
	/// Encodes the canvas as a 32-bit RGBA PNG.
	/// </summary>
	public byte[] ToPng()
	{
		using var output = new MemoryStream();
		output.Write(PngSignature, 0, PngSignature.Length);

		var header = new byte[13];
		WriteBigEndian(header, 0, (uint)Width);
		WriteBigEndian(header, 4, (uint)Height);
		header[8] = 8; // bit depth
		header[9] = 6; // RGBA
		WriteChunk(output, "IHDR", header, header.Length);

		using (var data = new MemoryStream())
		{
			// zlib header: deflate, 32K window, no preset dictionary
			data.WriteByte(0x78);
			data.WriteByte(0x01);

			var adler = new Adler32();
			var stride = Width * 4;
			var row = new byte[stride + 1];

			using (var deflate = new DeflateStream(data, System.IO.Compression.CompressionLevel.Fastest, true))
			{
				for (var y = 0; y < Height; y++)
				{
					// Sub filter: each byte minus the one a pixel to its left, which flattens the long runs of a chart
					row[0] = 1;
					var offset = y * stride;

					for (var i = 0; i < stride; i++)
					{
						var left = i >= 4 ? _pixels[offset + i - 4] : (byte)0;
						row[i + 1] = (byte)(_pixels[offset + i] - left);
					}

					adler.Update(row, row.Length);
					deflate.Write(row, 0, row.Length);
				}
			}

			var checksum = new byte[4];
			WriteBigEndian(checksum, 0, adler.Value);
			data.Write(checksum, 0, 4);

			WriteChunk(output, "IDAT", data.GetBuffer(), (int)data.Length);
		}

		WriteChunk(output, "IEND", Array.Empty<byte>(), 0);
		return output.ToArray();
	}

	private static bool IsFinite(float value)
	{
		return !float.IsNaN(value) && !float.IsInfinity(value);
	}

	#region PNG

	private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
	private static readonly uint[] CrcTable = CreateCrcTable();

	private static uint[] CreateCrcTable()
	{
		var table = new uint[256];

		for (uint n = 0; n < 256; n++)
		{
			var c = n;

			for (var k = 0; k < 8; k++)
			{
				c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
			}

			table[n] = c;
		}

		return table;
	}

	private static void WriteChunk(Stream output, string type, byte[] data, int length)
	{
		var header = new byte[8];
		WriteBigEndian(header, 0, (uint)length);

		for (var i = 0; i < 4; i++)
		{
			header[4 + i] = (byte)type[i];
		}

		output.Write(header, 0, 8);
		output.Write(data, 0, length);

		var crc = 0xFFFFFFFFu;

		for (var i = 4; i < 8; i++)
		{
			crc = CrcTable[(crc ^ header[i]) & 0xFF] ^ (crc >> 8);
		}

		for (var i = 0; i < length; i++)
		{
			crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
		}

		var footer = new byte[4];
		WriteBigEndian(footer, 0, crc ^ 0xFFFFFFFFu);
		output.Write(footer, 0, 4);
	}

	private static void WriteBigEndian(byte[] buffer, int offset, uint value)
	{
		buffer[offset] = (byte)(value >> 24);
		buffer[offset + 1] = (byte)(value >> 16);
		buffer[offset + 2] = (byte)(value >> 8);
		buffer[offset + 3] = (byte)value;
	}

	private struct Adler32()
	{
		private uint _a = 1;
		private uint _b;

		public readonly uint Value => (_b << 16) | _a;

		public void Update(byte[] data, int length)
		{
			const uint Modulo = 65521;

			// Sums stay below 2^32 for 5552 bytes before they need reducing
			for (var start = 0; start < length; start += 5552)
			{
				var end = Math.Min(start + 5552, length);

				for (var i = start; i < end; i++)
				{
					_a += data[i];
					_b += _a;
				}

				_a %= Modulo;
				_b %= Modulo;
			}
		}
	}

	#endregion

	#region Font

	private const int GlyphWidth = 5;
	private const int GlyphHeight = 7;
	private const int GlyphAdvance = 6;
	private const char FirstGlyph = ' ';
	private const char LastGlyph = '~';

	private static int GetGlyph(char c)
	{
		return c is < FirstGlyph or > LastGlyph ? '?' - FirstGlyph : c - FirstGlyph;
	}

	// 5x7 glyphs for ' ' to '~', a byte per column with the top row in the lowest bit; the eighth bit holds descenders
	private static readonly byte[] Font =
	[
		0x00, 0x00, 0x00, 0x00, 0x00, // ' '
		0x00, 0x00, 0x5F, 0x00, 0x00, // !
		0x00, 0x07, 0x00, 0x07, 0x00, // "
		0x14, 0x7F, 0x14, 0x7F, 0x14, // #
		0x24, 0x2A, 0x7F, 0x2A, 0x12, // $
		0x23, 0x13, 0x08, 0x64, 0x62, // %
		0x36, 0x49, 0x56, 0x20, 0x50, // &
		0x00, 0x08, 0x07, 0x03, 0x00, // '
		0x00, 0x1C, 0x22, 0x41, 0x00, // (
		0x00, 0x41, 0x22, 0x1C, 0x00, // )
		0x2A, 0x1C, 0x7F, 0x1C, 0x2A, // *
		0x08, 0x08, 0x3E, 0x08, 0x08, // +
		0x00, 0x80, 0x70, 0x30, 0x00, // ,
		0x08, 0x08, 0x08, 0x08, 0x08, // -
		0x00, 0x00, 0x60, 0x60, 0x00, // .
		0x20, 0x10, 0x08, 0x04, 0x02, // /
		0x3E, 0x51, 0x49, 0x45, 0x3E, // 0
		0x00, 0x42, 0x7F, 0x40, 0x00, // 1
		0x72, 0x49, 0x49, 0x49, 0x46, // 2
		0x21, 0x41, 0x49, 0x4D, 0x33, // 3
		0x18, 0x14, 0x12, 0x7F, 0x10, // 4
		0x27, 0x45, 0x45, 0x45, 0x39, // 5
		0x3C, 0x4A, 0x49, 0x49, 0x31, // 6
		0x41, 0x21, 0x11, 0x09, 0x07, // 7
		0x36, 0x49, 0x49, 0x49, 0x36, // 8
		0x46, 0x49, 0x49, 0x29, 0x1E, // 9
		0x00, 0x00, 0x14, 0x00, 0x00, // :
		0x00, 0x40, 0x34, 0x00, 0x00, // ;
		0x00, 0x08, 0x14, 0x22, 0x41, // <
		0x14, 0x14, 0x14, 0x14, 0x14, // =
		0x00, 0x41, 0x22, 0x14, 0x08, // >
		0x02, 0x01, 0x59, 0x09, 0x06, // ?
		0x3E, 0x41, 0x5D, 0x59, 0x4E, // @
		0x7C, 0x12, 0x11, 0x12, 0x7C, // A
		0x7F, 0x49, 0x49, 0x49, 0x36, // B
		0x3E, 0x41, 0x41, 0x41, 0x22, // C
		0x7F, 0x41, 0x41, 0x41, 0x3E, // D
		0x7F, 0x49, 0x49, 0x49, 0x41, // E
		0x7F, 0x09, 0x09, 0x09, 0x01, // F
		0x3E, 0x41, 0x41, 0x51, 0x73, // G
		0x7F, 0x08, 0x08, 0x08, 0x7F, // H
		0x00, 0x41, 0x7F, 0x41, 0x00, // I
		0x20, 0x40, 0x41, 0x3F, 0x01, // J
		0x7F, 0x08, 0x14, 0x22, 0x41, // K
		0x7F, 0x40, 0x40, 0x40, 0x40, // L
		0x7F, 0x02, 0x1C, 0x02, 0x7F, // M
		0x7F, 0x04, 0x08, 0x10, 0x7F, // N
		0x3E, 0x41, 0x41, 0x41, 0x3E, // O
		0x7F, 0x09, 0x09, 0x09, 0x06, // P
		0x3E, 0x41, 0x51, 0x21, 0x5E, // Q
		0x7F, 0x09, 0x19, 0x29, 0x46, // R
		0x26, 0x49, 0x49, 0x49, 0x32, // S
		0x03, 0x01, 0x7F, 0x01, 0x03, // T
		0x3F, 0x40, 0x40, 0x40, 0x3F, // U
		0x1F, 0x20, 0x40, 0x20, 0x1F, // V
		0x3F, 0x40, 0x38, 0x40, 0x3F, // W
		0x63, 0x14, 0x08, 0x14, 0x63, // X
		0x03, 0x04, 0x78, 0x04, 0x03, // Y
		0x61, 0x59, 0x49, 0x4D, 0x43, // Z
		0x00, 0x7F, 0x41, 0x41, 0x41, // [
		0x02, 0x04, 0x08, 0x10, 0x20, // \
		0x00, 0x41, 0x41, 0x41, 0x7F, // ]
		0x04, 0x02, 0x01, 0x02, 0x04, // ^
		0x40, 0x40, 0x40, 0x40, 0x40, // _
		0x00, 0x03, 0x07, 0x08, 0x00, // `
		0x20, 0x54, 0x54, 0x78, 0x40, // a
		0x7F, 0x28, 0x44, 0x44, 0x38, // b
		0x38, 0x44, 0x44, 0x44, 0x28, // c
		0x38, 0x44, 0x44, 0x28, 0x7F, // d
		0x38, 0x54, 0x54, 0x54, 0x18, // e
		0x00, 0x08, 0x7E, 0x09, 0x02, // f
		0x18, 0xA4, 0xA4, 0x9C, 0x78, // g
		0x7F, 0x08, 0x04, 0x04, 0x78, // h
		0x00, 0x44, 0x7D, 0x40, 0x00, // i
		0x20, 0x40, 0x40, 0x3D, 0x00, // j
		0x7F, 0x10, 0x28, 0x44, 0x00, // k
		0x00, 0x41, 0x7F, 0x40, 0x00, // l
		0x7C, 0x04, 0x78, 0x04, 0x78, // m
		0x7C, 0x08, 0x04, 0x04, 0x78, // n
		0x38, 0x44, 0x44, 0x44, 0x38, // o
		0xFC, 0x18, 0x24, 0x24, 0x18, // p
		0x18, 0x24, 0x24, 0x18, 0xFC, // q
		0x7C, 0x08, 0x04, 0x04, 0x08, // r
		0x48, 0x54, 0x54, 0x54, 0x24, // s
		0x04, 0x04, 0x3F, 0x44, 0x24, // t
		0x3C, 0x40, 0x40, 0x20, 0x7C, // u
		0x1C, 0x20, 0x40, 0x20, 0x1C, // v
		0x3C, 0x40, 0x30, 0x40, 0x3C, // w
		0x44, 0x28, 0x10, 0x28, 0x44, // x
		0x4C, 0x90, 0x90, 0x90, 0x7C, // y
		0x44, 0x64, 0x54, 0x4C, 0x44, // z
		0x00, 0x08, 0x36, 0x41, 0x00, // {
		0x00, 0x00, 0x77, 0x00, 0x00, // |
		0x00, 0x41, 0x36, 0x08, 0x00, // }
		0x02, 0x01, 0x02, 0x04, 0x02  // ~
	];

	#endregion
}
