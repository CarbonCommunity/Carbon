using System;
using System.Collections.Generic;

namespace Carbon.Jobs;

/// <summary>
/// Finds a place in one text back in a rewritten version of it, and the other way around.
/// The lines have to be the same ones. In a line that changed, everything before and after the change is exact.
/// </summary>
public sealed class TextLineMap
{
	private readonly string original;
	private readonly string prepared;
	private readonly List<int> originalLines;
	private readonly List<int> preparedLines;

	public TextLineMap(string original, string prepared)
	{
		if (original == prepared)
		{
			return;
		}
		this.original = original;
		this.prepared = prepared;
		originalLines = FindLines(original);
		preparedLines = FindLines(prepared);
	}

	public int ToPrepared(int position)
	{
		return original == null ? position : Convert(position, original, originalLines, prepared, preparedLines);
	}

	public int ToOriginal(int position)
	{
		return original == null ? position : Convert(position, prepared, preparedLines, original, originalLines);
	}

	private static List<int> FindLines(string text)
	{
		var lines = new List<int> { 0 };
		for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1))
		{
			lines.Add(i + 1);
		}
		return lines;
	}

	private static int Convert(int position, string from, List<int> fromLines, string to, List<int> toLines)
	{
		position = Math.Max(0, Math.Min(position, from.Length));
		var line = fromLines.BinarySearch(position);
		line = line < 0 ? ~line - 1 : line;
		if (line >= toLines.Count)
		{
			return to.Length;
		}

		var fromStart = fromLines[line];
		var toStart = toLines[line];
		var fromLength = LengthOf(from, fromLines, line);
		var toLength = LengthOf(to, toLines, line);
		var column = position - fromStart;

		var shorter = Math.Min(fromLength, toLength);
		var same = 0;
		while (same < shorter && from[fromStart + same] == to[toStart + same])
		{
			same++;
		}
		if (column <= same)
		{
			return toStart + column;
		}
		var sameEnd = 0;
		while (sameEnd < shorter - same && from[fromStart + fromLength - 1 - sameEnd] == to[toStart + toLength - 1 - sameEnd])
		{
			sameEnd++;
		}
		var untilEnd = fromLength - column;
		return untilEnd <= sameEnd ? toStart + toLength - untilEnd : toStart + Math.Min(column, toLength - sameEnd);
	}

	/// <summary>With the line break.</summary>
	private static int LengthOf(string text, List<int> lines, int line)
	{
		return (line + 1 < lines.Count ? lines[line + 1] : text.Length) - lines[line];
	}
}
