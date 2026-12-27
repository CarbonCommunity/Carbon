using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Carbon.Jobs;

/// <summary>
/// Understands one state of a source file: what is wrong with it, what can be typed somewhere, and what a name stands for.
/// Knows nothing about where the text comes from. Positions are the ones in the original text, before it was prepared for compiling.
/// Can be used from several threads at once.
/// </summary>
public sealed class ScriptAnalysis
{
	public const int MaxProblems = 200;
	public const int MaxSuggestions = 300;
	private const int MaxSignatures = 30;
	private const int MaxReferences = 1000;
	private const int MaxFixes = 20;

	/// <summary>Only add at the end, the Control Panel knows them by their number.</summary>
	public enum Kinds
	{
		Other,
		Namespace,
		Class,
		Struct,
		Interface,
		Enum,
		Delegate,
		EnumMember,
		Constant,
		Field,
		Property,
		Event,
		Method,
		Local,
		Parameter,
		TypeParameter
	}

	public struct Problem
	{
		public int Start;
		public int End;
		public bool IsError;
		public string Id;
		public string Message;
		/// <summary>Namespaces that have what is missing.</summary>
		public string[] Namespaces;
	}

	public struct Suggestion
	{
		public string Label;
		public Kinds Kind;
		/// <summary>In brackets behind the name: the parameters of a method.</summary>
		public string Parameters;
		/// <summary>What it is or gives back.</summary>
		public string Type;
		public int Overloads;
		public bool IsObsolete;
		/// <summary>Goes in place of everything from <see cref="Suggestions.InsertStart"/>. Null inserts the label.</summary>
		public string Insert;
	}

	public class Suggestions
	{
		/// <summary>Where the word starts that is being typed.</summary>
		public int Start;
		public int InsertStart;
		/// <summary>There are more. Typing on can bring up others.</summary>
		public bool IsCut;
		/// <summary>Anything can go here, also keywords. Not after a dot, for one.</summary>
		public bool IsOpen;
		/// <summary>In a class but not in one of its methods, where a hook can go.</summary>
		public bool IsInType;
		public List<Suggestion> Items = [];
	}

	public class Description
	{
		public int Start;
		public int End;
		public Kinds Kind;
		public string Code = string.Empty;
		public string Summary = string.Empty;
		/// <summary>Null when it isn't obsolete.</summary>
		public string Obsolete;
		/// <summary>The assembly it comes from. Empty for what is in the plugin.</summary>
		public string Assembly = string.Empty;
		public int Overloads;
	}

	public class Signature
	{
		public string Before = string.Empty;
		public string[] Parameters = [];
		public string After = string.Empty;
		public string Summary = string.Empty;
	}

	public class Signatures
	{
		/// <summary>Where the bracket opens.</summary>
		public int Start;
		public int Active;
		public int ActiveParameter;
		public List<Signature> Items = [];
	}

	public class Definition
	{
		/// <summary>The file it is in, or null for this one.</summary>
		public string File;
		/// <summary>In this file.</summary>
		public int Position;
		/// <summary>In another one, starting at 0.</summary>
		public int Line;
		public int Column;
		/// <summary>What it is, when it comes from an assembly.</summary>
		public MetadataMember Member;
	}

	public class MetadataMember
	{
		public string Assembly;
		/// <summary>The way reflection writes it: "Space.Outer+Inner`1".</summary>
		public string Type;
		/// <summary>The one documentation uses.</summary>
		public string Id;
		public string Name;
	}

	public struct Reference
	{
		/// <summary>The file it is in, or null for this one.</summary>
		public string File;
		/// <summary>In this file.</summary>
		public int Start;
		public int Length;
		/// <summary>Starting at 0.</summary>
		public int Line;
		public int Column;
		/// <summary>The line it is on.</summary>
		public string Text;
	}

	public class References
	{
		public string Name;
		/// <summary>Only what the plugin itself has can get another name.</summary>
		public bool CanRename;
		public List<Reference> Items = [];
	}

	/// <summary>The compiler says these about code that is fine in a plugin, or that the plugin can't change.</summary>
	private static readonly HashSet<string> IgnoredProblems =
	[
		"CS0649", // Never assigned: Carbon fills in [PluginReference]
		"CS0436", // Compiler polyfills
		"CS1701", "CS1702", "CS1705",
		"CS8632", "CS8669"
	];

	private static readonly SymbolDisplayFormat TypeFormat = new(
		SymbolDisplayGlobalNamespaceStyle.Omitted,
		SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
		SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

	private static readonly SymbolDisplayFormat ParameterFormat = TypeFormat
		.WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeParamsRefOut
			| SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeExtensionThis);

	private static readonly SymbolDisplayFormat FullFormat = ParameterFormat
		.WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeTypeConstraints)
		.WithMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeContainingType
			| SymbolDisplayMemberOptions.IncludeConstantValue | SymbolDisplayMemberOptions.IncludeRef)
		.WithKindOptions(SymbolDisplayKindOptions.IncludeTypeKeyword | SymbolDisplayKindOptions.IncludeNamespaceKeyword)
		.WithLocalOptions(SymbolDisplayLocalOptions.IncludeType | SymbolDisplayLocalOptions.IncludeConstantValue | SymbolDisplayLocalOptions.IncludeRef);

	private readonly CSharpCompilation compilation;
	private readonly SyntaxTree tree;
	private readonly SyntaxNode root;
	private readonly SemanticModel model;
	private readonly TextLineMap map;
	private readonly string original;
	private readonly Func<ISymbol, string> findDocumentation;

	/// <param name="compilation">Has the tree in it, and all it needs.</param>
	/// <param name="original">The text as it was typed. The tree can have been made from a version that got rewritten for compiling.</param>
	/// <param name="findDocumentation">Gives the XML documentation of something from an assembly, or null.</param>
	public ScriptAnalysis(CSharpCompilation compilation, SyntaxTree tree, string original, Func<ISymbol, string> findDocumentation = null)
	{
		this.compilation = compilation;
		this.tree = tree;
		this.original = original;
		this.findDocumentation = findDocumentation;
		root = tree.GetRoot();
		model = compilation.GetSemanticModel(tree);
		map = new TextLineMap(original, tree.GetText().ToString());
	}

	// ---------- Problems ----------

	public List<Problem> FindProblems(CancellationToken cancellation = default)
	{
		var result = new List<Problem>();
		foreach (var diagnostic in model.GetDiagnostics(null, cancellation)
			         .Where(x => x.Severity >= DiagnosticSeverity.Warning && !x.IsSuppressed && !IgnoredProblems.Contains(x.Id))
			         .OrderByDescending(x => x.Severity)
			         .Take(MaxProblems))
		{
			var span = diagnostic.Location.SourceSpan;
			result.Add(new Problem
			{
				Start = map.ToOriginal(span.Start),
				End = map.ToOriginal(span.End),
				IsError = diagnostic.Severity == DiagnosticSeverity.Error,
				Id = diagnostic.Id,
				Message = diagnostic.GetMessage(CultureInfo.InvariantCulture),
				Namespaces = diagnostic.Id is "CS0246" or "CS0103" && result.Count < MaxFixes ? FindNamespaces(root.FindToken(span.Start), cancellation) : []
			});
		}
		return result;
	}

	/// <summary>Where a type with this name is that only misses its using.</summary>
	private string[] FindNamespaces(SyntaxToken name, CancellationToken cancellation)
	{
		if (!name.IsKind(SyntaxKind.IdentifierToken) || name.Parent is not SimpleNameSyntax { Parent: not QualifiedNameSyntax } used)
		{
			return [];
		}
		var arity = used is GenericNameSyntax generic ? generic.TypeArgumentList.Arguments.Count : 0;
		string[] names = used.Parent is AttributeSyntax ? [name.ValueText, $"{name.ValueText}Attribute"] : [name.ValueText];
		var result = new List<string>();
		var open = new Stack<INamespaceSymbol>([compilation.GlobalNamespace]);
		while (open.Count > 0)
		{
			cancellation.ThrowIfCancellationRequested();
			var space = open.Pop();
			if (!space.IsGlobalNamespace && names.Any(x => space.GetTypeMembers(x, arity).Any(y => compilation.IsSymbolAccessibleWithin(y, compilation.Assembly))))
			{
				result.Add(space.ToDisplayString());
			}
			foreach (var inner in space.GetNamespaceMembers())
			{
				open.Push(inner);
			}
		}
		return [.. result.OrderBy(x => x.Length).ThenBy(x => x, StringComparer.Ordinal).Take(5)];
	}

	/// <summary>The lines, starting at 0, of usings that nothing needs.</summary>
	public List<int> FindUnusedUsings(CancellationToken cancellation = default)
	{
		var unused = new HashSet<Microsoft.CodeAnalysis.Text.TextSpan>(model.GetDiagnostics(null, cancellation).Where(x => x.Id == "CS8019").Select(x => x.Location.SourceSpan));
		var text = tree.GetText().Lines;
		// Carbon can put several in the place of one, and that one goes when none of them is needed.
		return [.. root.DescendantNodes(x => x is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()
			.GroupBy(x => text.GetLineFromPosition(x.SpanStart).LineNumber)
			.Where(x => x.All(y => unused.Contains(y.Span)))
			.Select(x => x.Key)
			.OrderBy(x => x)];
	}

	// ---------- What can be typed ----------

	public Suggestions Suggest(int originalPosition, CancellationToken cancellation = default)
	{
		var position = map.ToPrepared(originalPosition);
		var result = new Suggestions { Start = originalPosition, InsertStart = originalPosition };
		if (IsInTrivia(position))
		{
			return result;
		}

		result.IsInType = model.GetEnclosingSymbol(position) is INamedTypeSymbol;

		var left = TokenBefore(position);
		var typed = string.Empty;
		var start = position;
		if (IsWord(left) && left.SpanStart < position && left.Span.End >= position)
		{
			if (IsNameOfNewThing(left))
			{
				return result;
			}
			start = left.SpanStart;
			typed = left.Text.Substring(0, position - start);
			left = left.GetPreviousToken();
		}
		else if (IsInLiteral(left, position))
		{
			return result;
		}
		result.Start = result.InsertStart = originalPosition - typed.Length;

		if (left.Kind() is SyntaxKind.DotToken or SyntaxKind.MinusGreaterThanToken or SyntaxKind.ColonColonToken)
		{
			AddSymbols(result, FindMembers(left, start), typed.TrimStart('@'), start, cancellation);
			return result;
		}
		if (left.IsKind(SyntaxKind.OverrideKeyword))
		{
			AddOverrides(result, left, start, typed);
			return result;
		}
		if (left.Kind() is SyntaxKind.NumericLiteralToken)
		{
			return result;
		}
		if (left.Parent is UsingDirectiveSyntax import && (left.IsKind(SyntaxKind.UsingKeyword) || left.IsKind(SyntaxKind.StaticKeyword) || left.IsKind(SyntaxKind.EqualsToken)))
		{
			var isNamespace = left.IsKind(SyntaxKind.UsingKeyword) && import.Alias == null;
			AddSymbols(result, model.LookupNamespacesAndTypes(start).Where(x => !isNamespace || x is INamespaceSymbol), typed, start, cancellation);
			return result;
		}
		if (left.Parent is AttributeListSyntax && (left.IsKind(SyntaxKind.OpenBracketToken) || left.IsKind(SyntaxKind.CommaToken)))
		{
			AddSymbols(result, model.LookupNamespacesAndTypes(start).Where(IsAttribute), typed, start, cancellation, isAttribute: true);
			return result;
		}
		if (left.Parent is InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax or WithExpressionSyntax } initializer
		    && (left.IsKind(SyntaxKind.OpenBraceToken) || left.IsKind(SyntaxKind.CommaToken))
		    && FindInitializedMembers(initializer, start) is { Count: > 0 } members)
		{
			AddSymbols(result, members, typed, start, cancellation);
			return result;
		}

		result.IsOpen = true;
		IEnumerable<ISymbol> symbols = IsInCode(start)
			? model.LookupSymbols(start).Where(x => !IsLaterLocal(x, start))
			: model.LookupNamespacesAndTypes(start);
		AddSymbols(result, symbols, typed.TrimStart('@'), start, cancellation);
		return result;
	}

	private void AddSymbols(Suggestions result, IEnumerable<ISymbol> symbols, string typed, int position, CancellationToken cancellation, bool isAttribute = false)
	{
		var found = new Dictionary<string, (ISymbol symbol, int count, int rank)>();
		foreach (var symbol in symbols)
		{
			cancellation.ThrowIfCancellationRequested();
			if (!symbol.CanBeReferencedByName || symbol.Name.Length == 0)
			{
				continue;
			}
			var name = symbol.Name;
			if (isAttribute && name.EndsWith("Attribute", StringComparison.Ordinal) && name.Length > 9)
			{
				name = name.Substring(0, name.Length - 9);
			}
			var match = Match(name, typed);
			if (match < 0)
			{
				continue;
			}
			found[name] = found.TryGetValue(name, out var known)
				? (known.symbol, known.count + 1, known.rank)
				: (symbol, 0, match * 10 + Distance(symbol));
		}

		result.IsCut = found.Count > MaxSuggestions;
		foreach (var item in found.OrderBy(x => x.Value.rank).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Take(MaxSuggestions))
		{
			cancellation.ThrowIfCancellationRequested();
			result.Items.Add(CreateSuggestion(item.Key, item.Value.symbol, item.Value.count));
		}
	}

	private static Suggestion CreateSuggestion(string name, ISymbol symbol, int overloads)
	{
		var suggestion = new Suggestion
		{
			Label = SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? $"@{name}" : name,
			Kind = KindOf(symbol),
			Parameters = string.Empty,
			Type = string.Empty,
			Overloads = overloads,
			IsObsolete = FindObsolete(symbol) != null
		};
		switch (symbol)
		{
			case IMethodSymbol method:
				suggestion.Parameters = $"({string.Join(", ", method.Parameters.Select(x => x.ToDisplayString(ParameterFormat)))})";
				suggestion.Type = method.ReturnType.ToDisplayString(TypeFormat);
				break;
			case IPropertySymbol property:
				suggestion.Type = property.Type.ToDisplayString(TypeFormat);
				break;
			case IFieldSymbol { ContainingType.TypeKind: not TypeKind.Enum } field:
				suggestion.Type = field.Type.ToDisplayString(TypeFormat);
				break;
			case IEventSymbol @event:
				suggestion.Type = @event.Type.ToDisplayString(TypeFormat);
				break;
			case ILocalSymbol local:
				suggestion.Type = local.Type.ToDisplayString(TypeFormat);
				break;
			case IParameterSymbol parameter:
				suggestion.Type = parameter.Type.ToDisplayString(TypeFormat);
				break;
			case INamedTypeSymbol type:
				if (type.TypeParameters.Length > 0)
				{
					suggestion.Parameters = $"<{string.Join(", ", type.TypeParameters.Select(x => x.Name))}>";
				}
				suggestion.Type = type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() : string.Empty;
				break;
		}
		return suggestion;
	}

	/// <summary>0 when it starts with what was typed, higher the less it fits, and -1 when it doesn't.</summary>
	private static int Match(string name, string typed)
	{
		if (typed.Length == 0 || name.StartsWith(typed, StringComparison.Ordinal))
		{
			return 0;
		}
		if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
		{
			return 1;
		}
		if (typed.Length < 2)
		{
			return -1;
		}
		if (name.IndexOf(typed, StringComparison.OrdinalIgnoreCase) >= 0)
		{
			return 2;
		}

		// "gbp" for GetBasePlayer
		var next = 0;
		for (var i = 0; i < name.Length && next < typed.Length; i++)
		{
			var isStart = i == 0 || char.IsUpper(name[i]) || name[i - 1] == '_';
			if (isStart && char.ToUpperInvariant(name[i]) == char.ToUpperInvariant(typed[next]))
			{
				next++;
			}
		}
		return next == typed.Length ? 3 : -1;
	}

	/// <summary>What is closer to where someone types comes first.</summary>
	private static int Distance(ISymbol symbol)
	{
		return symbol switch
		{
			ILocalSymbol or IParameterSymbol or IRangeVariableSymbol => 0,
			INamespaceSymbol => 8,
			ITypeSymbol => symbol.Locations.Any(x => x.IsInSource) ? 2 : 6,
			_ when symbol.Locations.Any(x => x.IsInSource) => 1,
			IMethodSymbol { ReducedFrom: not null } => 5,
			_ => symbol.ContainingType?.SpecialType == SpecialType.System_Object ? 7 : 4
		};
	}

	private IEnumerable<ISymbol> FindMembers(SyntaxToken dot, int position)
	{
		var target = dot.Parent switch
		{
			MemberAccessExpressionSyntax access => access.Expression,
			QualifiedNameSyntax name => name.Left,
			AliasQualifiedNameSyntax alias => alias.Alias,
			MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault(x => !x.Expression.Span.Contains(binding.Span))?.Expression,
			_ => (ExpressionSyntax)null
		};
		if (target is null or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NumericLiteralExpression })
		{
			return [];
		}
		if (target is BaseExpressionSyntax)
		{
			return model.LookupBaseMembers(position);
		}

		var symbol = SymbolOf(model.GetSymbolInfo(target));
		var type = model.GetTypeInfo(target).Type;
		if (symbol is not INamespaceOrTypeSymbol or IErrorTypeSymbol && type is null or IErrorTypeSymbol)
		{
			// A half-typed line runs into the next one, and "player.\nvar x" then reads as the name of a type.
			var expression = SyntaxFactory.ParseExpression(target.ToString());
			symbol = SymbolOf(model.GetSpeculativeSymbolInfo(target.SpanStart, expression, SpeculativeBindingOption.BindAsExpression));
			type = model.GetSpeculativeTypeInfo(target.SpanStart, expression, SpeculativeBindingOption.BindAsExpression).Type;
			if (symbol == null && type is null or IErrorTypeSymbol)
			{
				symbol = SymbolOf(model.GetSpeculativeSymbolInfo(target.SpanStart, expression, SpeculativeBindingOption.BindAsTypeOrNamespace));
			}
		}

		switch (symbol)
		{
			case INamespaceSymbol space:
				return model.LookupNamespacesAndTypes(position, space);
			case ITypeSymbol named:
				return FindStaticMembers(position, named);
		}
		if (type == null || symbol is IMethodSymbol && target is not InvocationExpressionSyntax)
		{
			return [];
		}
		if (dot.Parent is MemberBindingExpressionSyntax && type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
		{
			type = nullable.TypeArguments[0];
		}
		if (dot.IsKind(SyntaxKind.MinusGreaterThanToken) && type is IPointerTypeSymbol pointer)
		{
			type = pointer.PointedAtType;
		}

		var members = model.LookupSymbols(position, type, includeReducedExtensionMethods: true).Where(x => !x.IsStatic && x is not ITypeSymbol);
		// "Color Color": the name is the one of its type too.
		return target is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == type.Name ? members.Concat(FindStaticMembers(position, type)) : members;
	}

	private IEnumerable<ISymbol> FindStaticMembers(int position, ITypeSymbol type)
	{
		return type.TypeKind == TypeKind.Enum ? type.GetMembers().OfType<IFieldSymbol>() : model.LookupStaticMembers(position, type);
	}

	private List<ISymbol> FindInitializedMembers(InitializerExpressionSyntax initializer, int position)
	{
		if (model.GetTypeInfo(initializer.Parent).Type is not { } type)
		{
			return null;
		}
		var used = new HashSet<string>(initializer.Expressions.OfType<AssignmentExpressionSyntax>().Select(x => x.Left.ToString()));
		return [.. model.LookupSymbols(position, type).Where(x => !x.IsStatic && !used.Contains(x.Name)
			&& x is IPropertySymbol { IsIndexer: false, SetMethod: not null } or IFieldSymbol { IsReadOnly: false, IsConst: false })];
	}

	private void AddOverrides(Suggestions result, SyntaxToken left, int position, string typed)
	{
		var symbol = model.GetEnclosingSymbol(position);
		if ((symbol as INamedTypeSymbol ?? symbol?.ContainingType) is not { } type)
		{
			return;
		}

		// "protected" and the like get written again, the way the method has them.
		var first = left;
		while (first.GetPreviousToken() is var previous && SyntaxFacts.IsAccessibilityModifier(previous.Kind()))
		{
			first = previous;
		}
		result.InsertStart = map.ToOriginal(first.SpanStart);

		var taken = new HashSet<string>(type.GetMembers().OfType<IMethodSymbol>().Where(x => x.IsOverride).Select(SignatureOf));
		for (var current = type.BaseType; current != null; current = current.BaseType)
		{
			foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
			{
				if (method.MethodKind != MethodKind.Ordinary || !method.CanBeReferencedByName || !(method.IsVirtual || method.IsAbstract || method.IsOverride)
				    || !taken.Add(SignatureOf(method)) || method.IsSealed || Match(method.Name, typed) < 0
				    || method.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal
				    // Carbon's own, like ILoadConfig. Nothing to override in a plugin.
				    || method.Name.Length > 1 && method.Name[0] == 'I' && char.IsUpper(method.Name[1]))
				{
					continue;
				}
				var suggestion = CreateSuggestion(method.Name, method, 0);
				suggestion.Insert = WriteOverride(method, position);
				result.Items.Add(suggestion);
			}
		}
		result.Items = [.. result.Items.OrderBy(x => Match(x.Label, typed)).ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase)];

		static string SignatureOf(IMethodSymbol method)
		{
			return $"{method.Name}({string.Join(",", method.Parameters.Select(x => x.Type.ToDisplayString()))})";
		}
	}

	private string WriteOverride(IMethodSymbol method, int position)
	{
		var access = method.DeclaredAccessibility == Accessibility.Public ? "public" : "protected";
		var generics = method.TypeParameters.Length > 0 ? $"<{string.Join(", ", method.TypeParameters.Select(x => x.Name))}>" : string.Empty;
		var parameters = string.Join(", ", method.Parameters.Select(x => $"{Prefix(x)}{x.Type.ToMinimalDisplayString(model, position)} {x.Name}"));
		var arguments = string.Join(", ", method.Parameters.Select(x => $"{Prefix(x)}{x.Name}"));
		var body = method.IsAbstract
			? "throw new System.NotImplementedException();"
			: $"{(method.ReturnsVoid ? string.Empty : "return ")}base.{method.Name}{generics}({arguments});";
		return $"{access} override {method.ReturnType.ToMinimalDisplayString(model, position)} {method.Name}{generics}({parameters})\n{{\n\t{body}\n}}";

		static string Prefix(IParameterSymbol parameter)
		{
			return parameter.RefKind switch
			{
				RefKind.Ref => "ref ",
				RefKind.Out => "out ",
				RefKind.In => "in ",
				_ => string.Empty
			};
		}
	}

	// ---------- What something is ----------

	/// <summary>Null when there is nothing to say about it.</summary>
	public Description Describe(int originalPosition)
	{
		var token = WordAt(map.ToPrepared(originalPosition));
		if (FindSymbol(token) is not { } symbol)
		{
			return null;
		}
		var overloads = symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary, ContainingType: not null } method
			? method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Count() - 1
			: 0;
		var isInSource = symbol.Locations.Any(x => x.IsInSource);
		return new Description
		{
			Start = map.ToOriginal(token.SpanStart),
			End = map.ToOriginal(token.Span.End),
			Kind = KindOf(symbol),
			Code = symbol.ToDisplayString(FullFormat),
			Summary = FindSummary(symbol),
			Obsolete = FindObsolete(symbol),
			Assembly = isInSource || symbol is INamespaceSymbol ? string.Empty : GetPluginName(symbol.ContainingAssembly?.Name) ?? symbol.ContainingAssembly?.Name ?? string.Empty,
			Overloads = Math.Max(0, overloads)
		};
	}

	/// <summary>Null when that is nothing with a name.</summary>
	public Definition FindDefinition(int originalPosition)
	{
		if (FindSymbol(WordAt(map.ToPrepared(originalPosition))) is not { } symbol)
		{
			return null;
		}
		var locations = symbol.Locations.Where(x => x.IsInSource).ToList();
		if (locations.Count == 0)
		{
			return CreateMember(symbol) is { } member ? new Definition { Member = member } : null;
		}
		if (locations.FirstOrDefault(x => x.SourceTree == tree) is { } here)
		{
			return new Definition { Position = map.ToOriginal(here.SourceSpan.Start) };
		}
		var line = locations[0].GetLineSpan().StartLinePosition;
		return new Definition { File = locations[0].SourceTree?.FilePath, Line = line.Line, Column = line.Character };
	}

	/// <summary>Where something is in this file that another plugin knows from the compiled one. Null when it isn't here anymore.</summary>
	public Definition FindDeclaration(MetadataMember member)
	{
		var shortName = member.Type.Substring(member.Type.LastIndexOfAny(['.', '+']) + 1);
		var type = compilation.Assembly.GetTypeByMetadataName(member.Type)
			?? compilation.GetSymbolsWithName(shortName, SymbolFilter.Type).OfType<INamedTypeSymbol>().FirstOrDefault();
		if (type == null)
		{
			return null;
		}
		ISymbol symbol = type;
		if (!member.Id.StartsWith("T:", StringComparison.Ordinal))
		{
			// The ID has the types of the parameters in it, and those can be from a plugin that isn't known here.
			var name = member.Name.Substring(member.Name.LastIndexOf('.') + 1);
			symbol = type.GetMembers().FirstOrDefault(x => x.GetDocumentationCommentId() == member.Id) ?? type.GetMembers(name).FirstOrDefault() ?? type;
		}
		if ((symbol.Locations.FirstOrDefault(x => x.IsInSource) ?? type.Locations.FirstOrDefault(x => x.IsInSource)) is not { } location)
		{
			return null;
		}
		if (location.SourceTree != tree)
		{
			var place = location.GetLineSpan().StartLinePosition;
			return new Definition { File = location.SourceTree!.FilePath, Line = place.Line, Column = place.Character };
		}
		var start = map.ToOriginal(location.SourceSpan.Start);
		var lineStart = start == 0 ? 0 : original.LastIndexOf('\n', start - 1) + 1;
		return new Definition { File = tree.FilePath, Line = original.Take(start).Count(x => x == '\n'), Column = start - lineStart };
	}

	/// <summary>Compiled plugins are called Script.Name.cs.guid. Null for any other assembly.</summary>
	public static string GetPluginName(string assembly)
	{
		const string start = "Script.";
		const int guid = 33;
		if (assembly == null || !assembly.StartsWith(start, StringComparison.Ordinal) || assembly.Length <= start.Length + guid || assembly[^guid] != '.')
		{
			return null;
		}
		var name = assembly.Substring(start.Length, assembly.Length - start.Length - guid);
		return name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 3) : name;
	}

	private static MetadataMember CreateMember(ISymbol symbol)
	{
		symbol = ((symbol as IMethodSymbol)?.ReducedFrom ?? symbol).OriginalDefinition;
		if (symbol.ContainingAssembly is not { } assembly || (symbol as INamedTypeSymbol ?? symbol.ContainingType) is not { } type)
		{
			return null;
		}
		var name = type.MetadataName;
		for (var outer = type.ContainingType; outer != null; outer = outer.ContainingType)
		{
			name = $"{outer.MetadataName}+{name}";
		}
		if (type.ContainingNamespace is { IsGlobalNamespace: false } space)
		{
			name = $"{space.ToDisplayString()}.{name}";
		}
		return new MetadataMember { Assembly = assembly.Name, Type = name, Id = symbol.GetDocumentationCommentId() ?? string.Empty, Name = symbol is INamedTypeSymbol ? type.Name : $"{type.Name}.{symbol.Name}" };
	}

	/// <summary>Everywhere the plugin uses it, with the place it is from. Null when that is nothing with a name.</summary>
	public References FindReferences(int originalPosition, CancellationToken cancellation = default)
	{
		var token = WordAt(map.ToPrepared(originalPosition));
		if (FindSymbol(token) is not { } symbol || !token.IsKind(SyntaxKind.IdentifierToken))
		{
			return null;
		}
		symbol = GetIdentity(symbol);
		var result = new References { Name = symbol.Name, CanRename = symbol.Locations.All(x => x.IsInSource) && symbol is not INamespaceSymbol };
		var names = new HashSet<string> { symbol.Name, token.ValueText };
		foreach (var source in compilation.SyntaxTrees.OrderBy(x => x != tree))
		{
			var sourceModel = source == tree ? model : compilation.GetSemanticModel(source);
			foreach (var word in source.GetRoot(cancellation).DescendantTokens().Where(x => x.IsKind(SyntaxKind.IdentifierToken) && names.Contains(x.ValueText)))
			{
				cancellation.ThrowIfCancellationRequested();
				if (FindSymbol(word, sourceModel) is not { } found || !SymbolEqualityComparer.Default.Equals(GetIdentity(found), symbol))
				{
					continue;
				}
				if (result.Items.Count >= MaxReferences)
				{
					// Some would keep the old name.
					result.CanRename = false;
					return result;
				}
				result.Items.Add(CreateReference(source, word));
			}
		}
		return result;
	}

	private Reference CreateReference(SyntaxTree source, SyntaxToken word)
	{
		// The @ stays when it gets another name.
		var skip = word.Text.StartsWith("@", StringComparison.Ordinal) ? 1 : 0;
		var place = source.GetText().Lines.GetLinePosition(word.SpanStart + skip);
		var reference = new Reference
		{
			Line = place.Line,
			Column = place.Character,
			Length = word.Text.Length - skip
		};
		if (source != tree)
		{
			reference.File = source.FilePath;
			reference.Text = source.GetText().Lines[place.Line].ToString().TrimEnd();
			return reference;
		}
		reference.Start = map.ToOriginal(word.SpanStart + skip);
		var start = reference.Start == 0 ? 0 : original.LastIndexOf('\n', reference.Start - 1) + 1;
		var end = original.IndexOf('\n', reference.Start);
		reference.Column = reference.Start - start;
		reference.Text = original.Substring(start, (end < 0 ? original.Length : end) - start).TrimEnd();
		return reference;
	}

	/// <summary>A constructor goes with its type, and List&lt;int&gt; with every other list.</summary>
	private static ISymbol GetIdentity(ISymbol symbol)
	{
		symbol = symbol switch
		{
			IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor } method => method.ContainingType,
			IMethodSymbol { ReducedFrom: { } full } => full,
			_ => symbol
		};
		return symbol.OriginalDefinition;
	}

	private ISymbol FindSymbol(SyntaxToken token)
	{
		return FindSymbol(token, model);
	}

	private static ISymbol FindSymbol(SyntaxToken token, SemanticModel model)
	{
		if (token.Parent is not { } node || !IsWord(token) && token.Parent is not PredefinedTypeSyntax)
		{
			return null;
		}
		if (IsNameOfNewThing(token))
		{
			return model.GetDeclaredSymbol(node);
		}
		var symbol = SymbolOf(model.GetSymbolInfo(node)) ?? model.GetTypeInfo(node).Type;
		if (symbol is null or IErrorTypeSymbol)
		{
			return null;
		}
		return symbol switch
		{
			// [ChatCommand] is its constructor to the compiler.
			IMethodSymbol { MethodKind: MethodKind.Constructor } constructor when node.Ancestors().Any(x => x is AttributeSyntax) => constructor.ContainingType,
			INamedTypeSymbol type when node.Parent is ObjectCreationExpressionSyntax creation && creation.Type == node && model.GetSymbolInfo(creation).Symbol is { } made
				&& type.TypeKind != TypeKind.Delegate => made.IsImplicitlyDeclared ? type : made,
			_ => symbol
		};
	}

	// ---------- What a method takes ----------

	/// <summary>Null outside of the brackets of a call.</summary>
	public Signatures FindSignatures(int originalPosition)
	{
		var position = map.ToPrepared(originalPosition);
		if (IsInTrivia(position))
		{
			return null;
		}

		for (var node = TokenBefore(position).Parent; node != null; node = node.Parent)
		{
			// The body of a lambda is its own place.
			if (node is BlockSyntax or MemberDeclarationSyntax)
			{
				return null;
			}
			var (open, close, commas) = node switch
			{
				ArgumentListSyntax list => (list.OpenParenToken, list.CloseParenToken, list.Arguments.GetSeparators()),
				BracketedArgumentListSyntax list => (list.OpenBracketToken, list.CloseBracketToken, list.Arguments.GetSeparators()),
				AttributeArgumentListSyntax list => (list.OpenParenToken, list.CloseParenToken, list.Arguments.GetSeparators()),
				_ => (default, default, null)
			};
			if (commas == null || position <= open.SpanStart || !close.IsMissing && position > close.SpanStart)
			{
				continue;
			}
			var result = CreateSignatures(node, commas.Count(x => !x.IsMissing && x.SpanStart < position));
			if (result != null)
			{
				result.Start = map.ToOriginal(open.SpanStart);
			}
			return result;
		}
		return null;
	}

	private Signatures CreateSignatures(SyntaxNode list, int parameter)
	{
		IEnumerable<ISymbol> candidates = list.Parent switch
		{
			InvocationExpressionSyntax call => FindCalled(call),
			BaseObjectCreationExpressionSyntax creation => (model.GetTypeInfo(creation).Type as INamedTypeSymbol)?.InstanceConstructors,
			ConstructorInitializerSyntax initializer => initializer.IsKind(SyntaxKind.BaseConstructorInitializer)
				? model.GetEnclosingSymbol(initializer.SpanStart)?.ContainingType?.BaseType?.InstanceConstructors
				: model.GetEnclosingSymbol(initializer.SpanStart)?.ContainingType?.InstanceConstructors,
			PrimaryConstructorBaseTypeSyntax @base => (model.GetTypeInfo(@base.Type).Type as INamedTypeSymbol)?.InstanceConstructors,
			AttributeSyntax attribute => (model.GetTypeInfo(attribute).Type as INamedTypeSymbol)?.InstanceConstructors.Where(x => x.DeclaredAccessibility == Accessibility.Public),
			ElementAccessExpressionSyntax element when model.GetTypeInfo(element.Expression).Type is { } type => model.LookupSymbols(element.SpanStart, type).Concat(FindIndexers(type)).OfType<IPropertySymbol>().Where(x => x.IsIndexer),
			_ => null
		};
		var methods = candidates?.Distinct(SymbolEqualityComparer.Default).OrderBy(x => ParametersOf(x).Length).Take(MaxSignatures).ToList();
		if (methods == null || methods.Count == 0)
		{
			return null;
		}

		var chosen = model.GetSymbolInfo(list.Parent!).Symbol;
		var active = methods.FindIndex(x => SymbolEqualityComparer.Default.Equals(x, chosen));
		if (active < 0 || !Takes(methods[active]))
		{
			active = methods.FindIndex(x => ParametersOf(x) is var parameters && parameter < parameters.Length && !parameters[^1].IsParams);
			if (active < 0)
			{
				active = Math.Max(0, methods.FindIndex(Takes));
			}
		}
		return new Signatures
		{
			Active = active,
			ActiveParameter = ParametersOf(methods[active]) is { Length: > 0 } last && last[^1].IsParams ? Math.Min(parameter, last.Length - 1) : parameter,
			Items = methods.ConvertAll(CreateSignature)
		};

		bool Takes(ISymbol method)
		{
			var parameters = ParametersOf(method);
			return parameter < parameters.Length || parameter == 0 || parameters.Length > 0 && parameters[^1].IsParams;
		}
	}

	private IEnumerable<ISymbol> FindCalled(InvocationExpressionSyntax call)
	{
		var group = model.GetMemberGroup(call.Expression).OfType<IMethodSymbol>().ToList();
		if (group.Count > 0)
		{
			return group;
		}
		return model.GetTypeInfo(call.Expression).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? [invoke] : [];
	}

	private static IEnumerable<ISymbol> FindIndexers(ITypeSymbol type)
	{
		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var member in current.GetMembers().OfType<IPropertySymbol>().Where(x => x.IsIndexer && x.DeclaredAccessibility == Accessibility.Public))
			{
				yield return member;
			}
		}
	}

	private Signature CreateSignature(ISymbol symbol)
	{
		var name = symbol switch
		{
			IMethodSymbol { MethodKind: MethodKind.Constructor } => symbol.ContainingType.ToDisplayString(TypeFormat),
			IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } invoke => $"{invoke.ReturnType.ToDisplayString(TypeFormat)} {symbol.ContainingType.Name}",
			IMethodSymbol method => $"{method.ReturnType.ToDisplayString(TypeFormat)} {method.Name}{(method.TypeArguments.Length > 0 ? $"<{string.Join(", ", method.TypeArguments.Select(x => x.ToDisplayString(TypeFormat)))}>" : string.Empty)}",
			IPropertySymbol property => $"{property.Type.ToDisplayString(TypeFormat)} this",
			_ => symbol.Name
		};
		var isIndexer = symbol is IPropertySymbol;
		return new Signature
		{
			Before = name + (isIndexer ? "[" : "("),
			Parameters = [.. ParametersOf(symbol).Select(x => x.ToDisplayString(ParameterFormat))],
			After = isIndexer ? "]" : ")",
			Summary = FindSummary(symbol)
		};
	}

	private static System.Collections.Immutable.ImmutableArray<IParameterSymbol> ParametersOf(ISymbol symbol)
	{
		return symbol switch
		{
			IMethodSymbol method => method.Parameters,
			IPropertySymbol property => property.Parameters,
			_ => []
		};
	}

	// ---------- Places in the text ----------

	/// <summary>The last token that starts before the position.</summary>
	private SyntaxToken TokenBefore(int position)
	{
		if (position <= 0)
		{
			return default;
		}
		var token = root.FindToken(Math.Min(position, root.FullSpan.End) - 1);
		if (token.IsKind(SyntaxKind.EndOfFileToken) || token.SpanStart >= position)
		{
			token = token.GetPreviousToken();
		}
		return token;
	}

	private SyntaxToken WordAt(int position)
	{
		var token = root.FindToken(Math.Min(position, root.FullSpan.End));
		if (!token.Span.Contains(position) || !IsWord(token) && token.SpanStart == position)
		{
			var before = TokenBefore(position);
			if (before.Span.End == position && IsWord(before))
			{
				return before;
			}
		}
		return token.Span.Contains(position) ? token : default;
	}

	/// <summary>In a comment, a line with # or code that is switched off.</summary>
	private bool IsInTrivia(int position)
	{
		if (position <= 0)
		{
			return false;
		}
		var trivia = root.FindTrivia(position - 1);
		return trivia.Kind() switch
		{
			SyntaxKind.SingleLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.DisabledTextTrivia => true,
			SyntaxKind.MultiLineCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia => position < trivia.Span.End || !trivia.ToString().EndsWith("*/", StringComparison.Ordinal),
			_ => trivia.IsDirective && trivia.GetLocation().GetLineSpan().EndLinePosition.Line == tree.GetText().Lines.GetLinePosition(position).Line
		};
	}

	private static bool IsInLiteral(SyntaxToken token, int position)
	{
		switch (token.Kind())
		{
			case SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken:
				return position < token.Span.End || token.ContainsDiagnostics;
			case SyntaxKind.InterpolatedStringTextToken or SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken
				or SyntaxKind.InterpolatedSingleLineRawStringStartToken or SyntaxKind.InterpolatedMultiLineRawStringStartToken:
				return true;
			case SyntaxKind.CloseBraceToken:
				return token.Parent is InterpolationSyntax;
			default:
				return false;
		}
	}

	private static bool IsWord(SyntaxToken token)
	{
		return token.IsKind(SyntaxKind.IdentifierToken) || SyntaxFacts.IsKeywordKind(token.Kind()) || SyntaxFacts.IsContextualKeyword(token.Kind());
	}

	/// <summary>Someone is naming something there, so nothing that exists already fits.</summary>
	private static bool IsNameOfNewThing(SyntaxToken token)
	{
		return token.IsKind(SyntaxKind.IdentifierToken) && token.Parent switch
		{
			VariableDeclaratorSyntax x => x.Identifier == token,
			ParameterSyntax x => x.Identifier == token,
			MethodDeclarationSyntax x => x.Identifier == token,
			LocalFunctionStatementSyntax x => x.Identifier == token,
			ConstructorDeclarationSyntax x => x.Identifier == token,
			DestructorDeclarationSyntax x => x.Identifier == token,
			BaseTypeDeclarationSyntax x => x.Identifier == token,
			DelegateDeclarationSyntax x => x.Identifier == token,
			PropertyDeclarationSyntax x => x.Identifier == token,
			EventDeclarationSyntax x => x.Identifier == token,
			EnumMemberDeclarationSyntax x => x.Identifier == token,
			TypeParameterSyntax x => x.Identifier == token,
			SingleVariableDesignationSyntax x => x.Identifier == token,
			ForEachStatementSyntax x => x.Identifier == token,
			CatchDeclarationSyntax x => x.Identifier == token,
			TupleElementSyntax x => x.Identifier == token,
			_ => false
		};
	}

	/// <summary>Where statements or expressions go, and not only types.</summary>
	private bool IsInCode(int position)
	{
		foreach (var node in TokenBefore(position).Parent?.AncestorsAndSelf() ?? [])
		{
			switch (node)
			{
				case BlockSyntax block when position > block.OpenBraceToken.SpanStart && (block.CloseBraceToken.IsMissing || position <= block.CloseBraceToken.SpanStart):
				case ArrowExpressionClauseSyntax:
				case EqualsValueClauseSyntax:
				case ArgumentListSyntax:
				case AttributeArgumentListSyntax:
				case GlobalStatementSyntax:
					return true;
				case TypeDeclarationSyntax:
					return false;
			}
		}
		return false;
	}

	private static bool IsLaterLocal(ISymbol symbol, int position)
	{
		return symbol is ILocalSymbol && symbol.DeclaringSyntaxReferences.FirstOrDefault() is { } declared && declared.Span.Start >= position;
	}

	// ---------- Symbols ----------

	private static ISymbol SymbolOf(SymbolInfo info)
	{
		var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
		return symbol is IAliasSymbol alias ? alias.Target : symbol;
	}

	private static bool IsAttribute(ISymbol symbol)
	{
		if (symbol is INamespaceSymbol)
		{
			return true;
		}
		if (symbol is IAliasSymbol alias)
		{
			symbol = alias.Target;
		}
		for (var type = symbol as ITypeSymbol; type != null; type = type.BaseType)
		{
			if (type.Name == nameof(Attribute) && type.ContainingNamespace?.Name == nameof(System))
			{
				return !((ITypeSymbol)symbol).IsAbstract;
			}
		}
		return false;
	}

	private static Kinds KindOf(ISymbol symbol)
	{
		return symbol switch
		{
			IAliasSymbol alias => KindOf(alias.Target),
			INamespaceSymbol => Kinds.Namespace,
			ITypeParameterSymbol => Kinds.TypeParameter,
			ITypeSymbol type => type.TypeKind switch
			{
				TypeKind.Struct => Kinds.Struct,
				TypeKind.Interface => Kinds.Interface,
				TypeKind.Enum => Kinds.Enum,
				TypeKind.Delegate => Kinds.Delegate,
				_ => Kinds.Class
			},
			IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => Kinds.EnumMember,
			IFieldSymbol { IsConst: true } => Kinds.Constant,
			IFieldSymbol => Kinds.Field,
			IPropertySymbol => Kinds.Property,
			IEventSymbol => Kinds.Event,
			IMethodSymbol => Kinds.Method,
			ILocalSymbol or IRangeVariableSymbol => Kinds.Local,
			IParameterSymbol => Kinds.Parameter,
			_ => Kinds.Other
		};
	}

	private static string FindObsolete(ISymbol symbol)
	{
		foreach (var attribute in symbol.GetAttributes())
		{
			if (attribute.AttributeClass is { Name: nameof(ObsoleteAttribute) })
			{
				return attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? string.Empty : string.Empty;
			}
		}
		return null;
	}

	private string FindSummary(ISymbol symbol)
	{
		var definition = (symbol as IMethodSymbol)?.ReducedFrom ?? symbol.OriginalDefinition;
		var xml = definition.Locations.Any(x => x.IsInSource) ? definition.GetDocumentationCommentXml() : findDocumentation?.Invoke(definition);
		return ScriptDocumentation.ReadSummary(xml);
	}
}
