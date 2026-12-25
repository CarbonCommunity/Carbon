using Microsoft.CodeAnalysis;

namespace Carbon;

/// <summary>
/// Finds code that is nested deeper than anybody writes it. The compiler calls itself for every level, and running out of stack
/// ends its thread, or all of the server on .NET.
/// </summary>
internal static class CodeDepth
{
	private const int MaxBrackets = 500;
	private const int MaxLevel = 2000;
	private const int MaxDepth = 250;

	/// <summary>With each of these, a?[0]?[0], the compiler takes twice as long.</summary>
	private const int MaxConditionalIndexes = 16;
	private const int MaxDirectives = 5000;
	private const int MaxDirectiveLength = 1000;

	/// <summary>Looks for what the compiler can't even read: brackets, type arguments, tags in comments, ?. and long conditions.</summary>
	public static bool IsTooDeep(string text)
	{
		var open = new Stack<int>();
		var start = 0;
		var level = 0;
		var directives = 0;
		var isNewLine = true;
		var last = '\0';
		var isLineComment = false;
		var isBlockComment = false;

		for (var i = 0; i < text.Length; i++)
		{
			var character = text[i];
			var next = i + 1 < text.Length ? text[i + 1] : '\0';

			if (character == '#' && isNewLine)
			{
				var end = text.IndexOfAny(_lineEnds, i);

				if (++directives > MaxDirectives || (end < 0 ? text.Length : end) - i > MaxDirectiveLength)
				{
					return true;
				}
			}

			isNewLine = character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029' || (isNewLine && char.IsWhiteSpace(character));

			switch (character)
			{
				case '(' or '[' or '{':
					if (character == '[' && last == '?')
					{
						level += MaxLevel / MaxConditionalIndexes;
					}

					open.Push(start);
					start = ++level;
					break;

				case ')' or ']' or '}' when open.Count != 0:
					level = start - 1;
					start = open.Pop();

					if (character == '}' && !isLineComment && !isBlockComment)
					{
						level = start;
					}

					break;

				case ';' when !isLineComment && !isBlockComment:
					level = start;
					break;

				case '<' when next == '/' && i + 2 < text.Length && text[i + 2] is not ('*' or '/'):
				case '/' when next == '>':
					level = Math.Max(start, level - 1);
					break;

				case '<' or '?':
					level++;
					break;

				case '/' when next == '/' && i + 2 < text.Length && text[i + 2] == '/':
					isLineComment = true;
					break;

				case '/' when next == '*':
					isBlockComment = true;
					break;

				case '*' when next == '/':
					isBlockComment = false;
					break;

				case '\r' or '\n':
					isLineComment = false;
					break;
			}

			if (!char.IsWhiteSpace(character))
			{
				last = character;
			}

			if (level > MaxLevel || open.Count > MaxBrackets)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Looks for everything else, which the compiler can read but not make sense of.</summary>
	public static bool IsTooDeep(SyntaxTree tree)
	{
		var waiting = new Stack<ChildSyntaxList.Enumerator>();
		waiting.Push(tree.GetRoot().ChildNodesAndTokens().GetEnumerator());

		while (waiting.Count != 0)
		{
			var children = waiting.Pop();

			while (children.MoveNext())
			{
				if (!children.Current.IsNode)
				{
					continue;
				}

				waiting.Push(children);
				children = children.Current.ChildNodesAndTokens().GetEnumerator();

				if (waiting.Count > MaxDepth)
				{
					return true;
				}
			}
		}

		return false;
	}

	private static readonly char[] _lineEnds = ['\r', '\n', '\u0085', '\u2028', '\u2029'];
}
