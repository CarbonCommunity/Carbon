using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace Carbon.Jobs;

/// <summary>What the .xml files next to assemblies say about what is in them. A file gets read once something in it is asked for.</summary>
public sealed class ScriptDocumentation(IReadOnlyList<string> folders)
{
	private readonly ConcurrentDictionary<string, Lazy<Dictionary<string, string>>> assemblies = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Null when there is nothing about it.</summary>
	public string Find(ISymbol symbol)
	{
		if (symbol.ContainingAssembly?.Name is not { } assembly || symbol.GetDocumentationCommentId() is not { } id)
		{
			return null;
		}
		var members = assemblies.GetOrAdd(assembly, name => new Lazy<Dictionary<string, string>>(() => Read(name))).Value;
		return members.TryGetValue(id, out var xml) ? xml : null;
	}

	private Dictionary<string, string> Read(string assembly)
	{
		var members = new Dictionary<string, string>();
		var file = folders.Select(x => Path.Combine(x, $"{assembly}.xml")).FirstOrDefault(File.Exists);
		if (file == null)
		{
			return members;
		}
		try
		{
			using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
			while (reader.ReadToFollowing("member"))
			{
				if (reader.GetAttribute("name") is { } name)
				{
					members[name] = $"<member>{reader.ReadInnerXml()}</member>";
				}
			}
		}
		catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
		{
			// What came before still helps.
		}
		return members;
	}

	/// <summary>The summary as plain text, or nothing.</summary>
	public static string ReadSummary(string xml)
	{
		if (string.IsNullOrWhiteSpace(xml))
		{
			return string.Empty;
		}
		try
		{
			if (XElement.Parse(xml).DescendantsAndSelf("summary").FirstOrDefault() is not { } summary)
			{
				return string.Empty;
			}
			var text = new StringBuilder();
			Write(summary, text);
			return Regex.Replace(text.ToString(), @"\s+", " ").Trim();
		}
		catch (XmlException)
		{
			return string.Empty;
		}
	}

	private static void Write(XElement element, StringBuilder text)
	{
		foreach (var node in element.Nodes())
		{
			if (node is XText content)
			{
				text.Append(content.Value);
			}
			else if (node is XElement inner)
			{
				if (inner.IsEmpty && (inner.Attribute("cref") ?? inner.Attribute("name") ?? inner.Attribute("langword"))?.Value is { } name)
				{
					// "M:Carbon.Logger.Log(System.Object)" is Log to a person.
					var end = name.IndexOf('(');
					name = end < 0 ? name : name.Substring(0, end);
					text.Append(name.Substring(Math.Max(name.LastIndexOf('.'), name.LastIndexOf(':')) + 1));
				}
				else
				{
					text.Append(' ');
					Write(inner, text);
					text.Append(' ');
				}
			}
		}
	}
}
