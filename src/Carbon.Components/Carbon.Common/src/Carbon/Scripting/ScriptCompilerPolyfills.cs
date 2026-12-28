using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Carbon.CompilerPolyfills;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon.Jobs;

internal static class ScriptCompilerPolyfills
{
	private const int MaxCachedProbes = 8;

	private static readonly List<(HashSet<MetadataReference> references, SyntaxTree tree)> _probeCache = new();

	public static void InjectMissingPolyfills(List<SyntaxTree> trees, IReadOnlyCollection<MetadataReference> references, CSharpParseOptions parseOptions)
	{
		var tree = GetPolyfillTree(references, parseOptions);

		if (tree != null)
		{
			trees.Insert(0, tree);
		}
	}

	private static SyntaxTree GetPolyfillTree(IReadOnlyCollection<MetadataReference> references, CSharpParseOptions parseOptions)
	{
		var key = new HashSet<MetadataReference>(references, ReferenceIdentityComparer.Instance);

		lock (_probeCache)
		{
			for (var i = _probeCache.Count - 1; i >= 0; i--)
			{
				var entry = _probeCache[i];

				if (entry.references.SetEquals(key))
				{
					_probeCache.RemoveAt(i);
					_probeCache.Add(entry);
					return entry.tree;
				}
			}
		}

		var probeCompilation = CSharpCompilation.Create("__CarbonPolyfillProbe", references: references);
		var source = CompilerPolyfillCatalog.BuildSource(metadataName => IsPublic(probeCompilation.GetTypeByMetadataName(metadataName)), false);
		var tree = source.Length == 0 ? null : CSharpSyntaxTree.ParseText(source, parseOptions.WithPreprocessorSymbols(), "__Carbon.CompilerPolyfills.g.cs", Encoding.UTF8);

		lock (_probeCache)
		{
			if (_probeCache.Count >= MaxCachedProbes)
			{
				_probeCache.RemoveAt(0);
			}

			_probeCache.Add((key, tree));
		}

		return tree;
	}

	private static bool IsPublic(INamedTypeSymbol symbol)
	{
		return symbol?.DeclaredAccessibility == Accessibility.Public;
	}

	private sealed class ReferenceIdentityComparer : IEqualityComparer<MetadataReference>
	{
		public static readonly ReferenceIdentityComparer Instance = new();

		public bool Equals(MetadataReference x, MetadataReference y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(MetadataReference obj)
		{
			return RuntimeHelpers.GetHashCode(obj);
		}
	}
}
