using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Oxide.Compatibility;

/// <summary>
/// Translates Oxide plugin sources to Carbon's native API before they compile:
/// <list type="bullet">
/// <item>fully qualified Oxide names of natively provided types get rewritten (see <see cref="OxideTypeMap"/>),</item>
/// <item>'using Oxide.X;' brings in aliases for the native types that used to live in that namespace,</item>
/// <item>imports of Oxide namespaces that no longer exist get dropped.</item>
/// </list>
/// Registered through <see cref="Carbon.Jobs.ScriptCompilationThread.SourceTransformers"/>.
/// </summary>
public static class OxideSourceTranslator
{
	private const string GlobalPrefix = "global::";

	/// <summary>Oxide namespaces (and their parents) that still contain real types in this package.</summary>
	public static HashSet<string> LiveNamespaces { get; } = CollectLiveNamespaces();

	private static HashSet<string> CollectLiveNamespaces()
	{
		var result = new HashSet<string>();
		Type[] types;

		try
		{
			types = typeof(OxideSourceTranslator).Assembly.GetTypes();
		}
		catch (ReflectionTypeLoadException ex)
		{
			types = ex.Types.Where(x => x != null).ToArray();
		}

		foreach (var type in types)
		{
			string ns;

			try
			{
				ns = type.Namespace;
			}
			catch
			{
				continue;
			}

			while (!string.IsNullOrEmpty(ns) && (ns == "Oxide" || ns.StartsWith("Oxide.")))
			{
				result.Add(ns);
				var index = ns.LastIndexOf('.');
				ns = index < 0 ? null : ns.Substring(0, index);
			}
		}

		return result;
	}

	/// <summary>Every Oxide namespace a plugin may name: the live ones plus those the renamed types came from.</summary>
	public static HashSet<string> KnownNamespaces { get; } = CollectKnownNamespaces();

	private static HashSet<string> CollectKnownNamespaces()
	{
		var result = new HashSet<string>(LiveNamespaces);

		foreach (var type in OxideTypeMap.Types.Keys)
		{
			for (var index = type.LastIndexOf('.'); index > 0; index = type.LastIndexOf('.', index - 1))
			{
				result.Add(type.Substring(0, index));
			}
		}

		return result;
	}

	/// <summary>Native types the renamed Oxide types map to, as (namespace, name).</summary>
	private static readonly HashSet<(string, string)> NativeTypes = new(OxideTypeMap.Types.Values.Select(SplitTypeName));

	/// <summary>Segments a name relative to an Oxide namespace can start with ('Core' in 'Core.Libraries.Permission').</summary>
	private static readonly HashSet<string> RelativeHeads = new(KnownNamespaces.SelectMany(x => x.Split('.').Skip(1)));

	[ThreadStatic] private static IReadOnlyList<SourceFile> _batch;
	[ThreadStatic] private static PooledHashSet<(string, string)> _batchTypes;

	public static string Transform(SourceFile source, string content, CSharpParseOptions options)
	{
		var batch = source?.Batch is { Count: > 1 } files ? files : null;
		Dictionary<string, string> namespaceAliases = null;

		try
		{
			if (content.IndexOf("Oxide", StringComparison.Ordinal) < 0)
			{
				return null;
			}

			var root = CSharpSyntaxTree.ParseText(content, options).GetCompilationUnitRoot();
			CollectNamespaceAliases(root.Usings, root.Members, ref namespaceAliases);

			if (batch != null)
			{
				return Rewrite(root, namespaceAliases, GetBatchTypes(batch, options));
			}

			using var declaredTypes = Facepunch.Pool.Get<PooledHashSet<(string, string)>>();
			CollectDeclaredTypes(root.Members, null, declaredTypes);
			return Rewrite(root, namespaceAliases, declaredTypes);
		}
		finally
		{
			if (namespaceAliases != null)
			{
				Facepunch.Pool.FreeUnmanaged(ref namespaceAliases);
			}

			if (batch != null && ReferenceEquals(source, batch[batch.Count - 1]))
			{
				ReleaseBatch();
			}
		}
	}

	private static string Rewrite(CompilationUnitSyntax root, Dictionary<string, string> namespaceAliases, HashSet<(string, string)> declaredTypes)
	{
		using var changes = Facepunch.Pool.Get<PooledList<TextChange>>();
		new Rewriter(namespaceAliases, declaredTypes, changes).Visit(root);
		return changes.Count == 0 ? null : root.SyntaxTree.GetText().WithChanges(changes).ToString();
	}

	private static HashSet<(string, string)> GetBatchTypes(IReadOnlyList<SourceFile> batch, CSharpParseOptions options)
	{
		if (ReferenceEquals(_batch, batch))
		{
			return _batchTypes;
		}

		ReleaseBatch();

		_batch = batch;
		_batchTypes = Facepunch.Pool.Get<PooledHashSet<(string, string)>>();

		foreach (var file in batch)
		{
			if (!string.IsNullOrEmpty(file.Content))
			{
				CollectDeclaredTypes(CSharpSyntaxTree.ParseText(file.Content, options).GetCompilationUnitRoot().Members, null, _batchTypes);
			}
		}

		return _batchTypes;
	}

	private static void ReleaseBatch()
	{
		((IDisposable)_batchTypes)?.Dispose();
		_batchTypes = null;
		_batch = null;
	}

	private static void CollectDeclaredTypes(SyntaxList<MemberDeclarationSyntax> members, string ns, HashSet<(string, string)> output)
	{
		foreach (var member in members)
		{
			switch (member)
			{
				case BaseNamespaceDeclarationSyntax nested:
					CollectDeclaredTypes(nested.Members, Rewriter.FullNamespaceName(nested), output);
					break;

				case BaseTypeDeclarationSyntax type when ns != null:
					output.Add((ns, type.Identifier.ValueText));
					break;

				case DelegateDeclarationSyntax @delegate when ns != null:
					output.Add((ns, @delegate.Identifier.ValueText));
					break;
			}
		}
	}

	/// <summary>Aliases of Oxide namespaces ('using Cui = Oxide.Game.Rust.Cui;'), alias -> namespace. Left null when there are none.</summary>
	private static void CollectNamespaceAliases(SyntaxList<UsingDirectiveSyntax> usings, SyntaxList<MemberDeclarationSyntax> members, ref Dictionary<string, string> output)
	{
		foreach (var directive in usings)
		{
			if (directive.Alias == null || directive.Name == null || !StartsWithOxide(directive.Name))
			{
				continue;
			}

			var target = Rewriter.Normalize(directive.Name);

			if (KnownNamespaces.Contains(target))
			{
				output ??= Facepunch.Pool.Get<Dictionary<string, string>>();
				output[directive.Alias.Name.Identifier.ValueText] = target;
			}
		}

		foreach (var member in members)
		{
			if (member is BaseNamespaceDeclarationSyntax nested)
			{
				CollectNamespaceAliases(nested.Usings, nested.Members, ref output);
			}
		}
	}

	private static (string, string) SplitTypeName(string fullName)
	{
		var index = fullName.LastIndexOf('.');
		return index < 0 ? (string.Empty, fullName) : (fullName.Substring(0, index), fullName.Substring(index + 1));
	}

	/// <summary>The leftmost identifier of a dotted name, without allocating.</summary>
	private static SimpleNameSyntax Head(SyntaxNode node)
	{
		while (true)
		{
			switch (node)
			{
				case QualifiedNameSyntax qualified:
					node = qualified.Left;
					continue;

				case MemberAccessExpressionSyntax access:
					node = access.Expression;
					continue;

				case AliasQualifiedNameSyntax aliased:
					return aliased.Alias.Identifier.ValueText == "global" ? aliased.Name : aliased.Alias;

				case SimpleNameSyntax name:
					return name;

				default:
					return null;
			}
		}
	}

	private static bool StartsWithOxide(SyntaxNode node) => Head(node)?.Identifier.ValueText == "Oxide";

	private sealed class Rewriter(Dictionary<string, string> namespaceAliases, HashSet<(string, string)> declaredTypes, List<TextChange> changes) : CSharpSyntaxWalker
	{
		/// <summary>The namespace being visited, which relative names are looked up from.</summary>
		private string _namespace;

		/// <summary>Whether <see cref="_namespace"/> is an Oxide namespace, the only ones relative names resolve from.</summary>
		private bool _inOxideNamespace;

		private void Replace(SyntaxNode node, string replacement)
		{
			var span = node.SyntaxTree.GetLineSpan(node.Span);
			var breaks = span.EndLinePosition.Line - span.StartLinePosition.Line;
			changes.Add(new TextChange(node.Span, breaks == 0 ? replacement : replacement + new string('\n', breaks)));
		}

		public override void VisitQualifiedName(QualifiedNameSyntax node)
		{
			var mapped = CanMap(node) ? Resolve(Normalize(node)) : null;
			if (mapped != null)
				Replace(node, GlobalPrefix + mapped);
			else
				base.VisitQualifiedName(node);
		}

		public override void VisitAliasQualifiedName(AliasQualifiedNameSyntax node)
		{
			var mapped = CanMap(node) ? Resolve(Normalize(node)) : null;
			if (mapped != null)
				Replace(node, GlobalPrefix + mapped);
			else
				base.VisitAliasQualifiedName(node);
		}

		public override void VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
		{
			if (CanMap(node) && IsDottedChain(node))
			{
				var mapped = Resolve(Normalize(node));
				if (mapped != null)
				{
					Replace(node, GlobalPrefix + mapped);
					return;
				}
			}

			base.VisitMemberAccessExpression(node);
		}

		public override void VisitCompilationUnit(CompilationUnitSyntax node)
		{
			ProcessUsings(node.Usings, null, 0);
			base.VisitCompilationUnit(node);
		}

		public override void VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
		{
			var name = FullNamespaceName(node);
			var previous = _namespace;
			EnterNamespace(name);
			ProcessUsings(node.Usings, name, node.Externs.Count == 0 ? node.OpenBraceToken.Span.End : node.Externs.Last().Span.End);
			base.VisitNamespaceDeclaration(node);
			EnterNamespace(previous);
		}

		public override void VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax node)
		{
			var name = FullNamespaceName(node);
			var previous = _namespace;
			EnterNamespace(name);
			ProcessUsings(node.Usings, name, node.Externs.Count == 0 ? node.SemicolonToken.Span.End : node.Externs.Last().Span.End);
			base.VisitFileScopedNamespaceDeclaration(node);
			EnterNamespace(previous);
		}

		private void EnterNamespace(string name)
		{
			_namespace = name;
			_inOxideNamespace = name != null && IsOxideNamespace(name);
		}

		/// <summary>Cheap check ahead of <see cref="Resolve"/>: only names starting at Oxide, an Oxide namespace alias or a relative Oxide segment can map.</summary>
		private bool CanMap(SyntaxNode node)
		{
			var head = Head(node)?.Identifier.ValueText;

			return head != null && (head == "Oxide" || (namespaceAliases?.ContainsKey(head) ?? false) || (_inOxideNamespace && RelativeHeads.Contains(head)));
		}

		private static string MapExactType(string name) => OxideTypeMap.Types.TryGetValue(name, out var type) ? type : null;

		/// <summary>
		/// Maps a name the way C# binds it: fully qualified, through an alias of an Oxide namespace,
		/// or relative to the enclosing Oxide namespaces ('Core.Libraries.Permission' inside 'Oxide.Plugins').
		/// </summary>
		private string Resolve(string name)
		{
			var mapped = MapExactType(name);

			if (mapped != null)
			{
				return mapped;
			}

			var aliasSplit = name.IndexOf("::", StringComparison.Ordinal);
			var dot = name.IndexOf('.');
			var head = aliasSplit >= 0 ? name.Substring(0, aliasSplit) : dot >= 0 ? name.Substring(0, dot) : null;

			if (head == null)
			{
				return null;
			}

			if (namespaceAliases != null && namespaceAliases.TryGetValue(head, out var target))
			{
				return MapExactType($"{target}.{name.Substring(head.Length + (aliasSplit >= 0 ? 2 : 1))}");
			}

			if (aliasSplit >= 0 || !_inOxideNamespace)
			{
				return null;
			}

			for (var scope = _namespace; !string.IsNullOrEmpty(scope) && IsOxideNamespace(scope); scope = ParentNamespace(scope))
			{
				if (KnownNamespaces.Contains($"{scope}.{head}"))
				{
					return MapExactType($"{scope}.{name}");
				}
			}

			return null;
		}

		/// <summary>
		/// Swaps Oxide namespace imports for aliases of the native types that lived there.
		/// Code inside an Oxide namespace implicitly sees that namespace's types, so those get aliases too.
		/// </summary>
		private void ProcessUsings(SyntaxList<UsingDirectiveSyntax> usings, string scope, int position)
		{
			var aliases = Facepunch.Pool.Get<Dictionary<string, string>>();

			try
			{
				foreach (var directive in usings)
				{
					position = directive.Span.End;
					if (directive.Alias != null && directive.Name != null && IsRemovedNamespace(directive.Name))
					{
						Replace(directive, string.Empty);
						continue;
					}

					if (directive.Alias != null || directive.StaticKeyword != default || directive.Name == null)
					{
						continue;
					}

					if (StartsWithOxide(directive.Name))
					{
						AddAliases(Normalize(directive.Name), aliases, scope);

						if (IsRemovedNamespace(directive.Name))
						{
							Replace(directive, string.Empty);
						}
					}
				}

				for (var ns = scope; !string.IsNullOrEmpty(ns); ns = ParentNamespace(ns))
				{
					AddAliases(ns, aliases, scope);
				}

				foreach (var alias in aliases)
				{
					if (HasAlias(usings, alias.Key))
					{
						continue;
					}

					changes.Add(new TextChange(new TextSpan(position, 0), $" using {alias.Key} = {GlobalPrefix}{alias.Value};"));
				}
			}
			finally
			{
				Facepunch.Pool.FreeUnmanaged(ref aliases);
			}
		}

		private static bool HasAlias(SyntaxList<UsingDirectiveSyntax> usings, string alias)
		{
			foreach (var directive in usings)
			{
				if (directive.Alias != null && directive.Alias.Name.Identifier.ValueText == alias)
				{
					return true;
				}
			}

			return false;
		}

		private void AddAliases(string ns, Dictionary<string, string> aliases, string scope)
		{
			if (!OxideTypeMap.ByNamespace.TryGetValue(ns, out var types))
			{
				return;
			}

			foreach (var type in types)
			{
				if (scope != null && (declaredTypes.Contains((scope, type.Key)) || NativeTypes.Contains((scope, type.Key))))
				{
					continue;
				}

				aliases[type.Key] = type.Value;
			}
		}

		private static bool IsRemovedNamespace(NameSyntax name) => StartsWithOxide(name) && IsRemovedNamespace(Normalize(name));

		private static bool IsRemovedNamespace(string ns) => IsOxideNamespace(ns) && KnownNamespaces.Contains(ns) && !LiveNamespaces.Contains(ns);

		private static string ParentNamespace(string ns) => ns.IndexOf('.') >= 0 ? ns.Substring(0, ns.LastIndexOf('.')) : null;

		internal static string FullNamespaceName(BaseNamespaceDeclarationSyntax node)
		{
			var name = Normalize(node.Name);

			for (var parent = node.Parent as BaseNamespaceDeclarationSyntax; parent != null; parent = parent.Parent as BaseNamespaceDeclarationSyntax)
			{
				name = Normalize(parent.Name) + "." + name;
			}

			return name;
		}

		private static bool IsOxideNamespace(string ns) => ns == "Oxide" || ns.StartsWith("Oxide.", StringComparison.Ordinal);

		private static bool IsDottedChain(ExpressionSyntax expression)
		{
			return expression switch
			{
				IdentifierNameSyntax => true,
				AliasQualifiedNameSyntax => true,
				MemberAccessExpressionSyntax { Name: IdentifierNameSyntax } access => IsDottedChain(access.Expression),
				_ => false
			};
		}

		internal static string Normalize(SyntaxNode node)
		{
			var text = node.ToString();

			for (var i = 0; i < text.Length; i++)
			{
				if (char.IsWhiteSpace(text[i]))
				{
					text = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
					break;
				}
			}

			return text.StartsWith(GlobalPrefix, StringComparison.Ordinal) ? text.Substring(GlobalPrefix.Length) : text;
		}
	}
}
