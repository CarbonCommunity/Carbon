#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Carbon.FerriteLifecycle;

[Generator]
public sealed class FerriteLifecycleGenerator : ISourceGenerator
{
	private const string ProviderName = "ScriptTables";
	private const string ProviderNamespace = "Ferrite.Generated.Lifecycle";

	private static readonly SymbolDisplayFormat FullyQualified = SymbolDisplayFormat.FullyQualifiedFormat;

	private static readonly DiagnosticDescriptor GenerationFailed = new(
		id: "FER3001",
		title: "Ferrite lifecycle table generation failed",
		messageFormat: "Failed to generate Ferrite lifecycle table for '{0}': {1}. Reflection fallback will be used.",
		category: "Ferrite.Lifecycle",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor TableSkipped = new(
		id: "FER3002",
		title: "Ferrite lifecycle table skipped",
		messageFormat: "Skipped Ferrite lifecycle table for '{0}': {1}. Reflection fallback will be used.",
		category: "Ferrite.Lifecycle",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly Dictionary<string, ScriptMessages> NoArgumentLifecycle = new(StringComparer.Ordinal)
	{
		["Awake"] = ScriptMessages.Awake,
		["OnEnable"] = ScriptMessages.OnEnable,
		["OnDisable"] = ScriptMessages.OnDisable,
		["OnDestroy"] = ScriptMessages.OnDestroy,
		["OnApplicationQuit"] = ScriptMessages.OnApplicationQuit,
		["OnBeforeTransformParentChanged"] = ScriptMessages.OnBeforeTransformParentChanged,
		["OnTransformParentChanged"] = ScriptMessages.OnTransformParentChanged,
		["OnTransformChildrenChanged"] = ScriptMessages.OnTransformChildrenChanged
	};

	private static readonly Dictionary<string, (ScriptMessages Message, string ParameterType)> ObjectArgumentLifecycle = new(StringComparer.Ordinal)
	{
		["OnCollisionEnter"] = (ScriptMessages.OnCollisionEnter, "Ferrite.Collision"),
		["OnCollisionStay"] = (ScriptMessages.OnCollisionStay, "Ferrite.Collision"),
		["OnCollisionExit"] = (ScriptMessages.OnCollisionExit, "Ferrite.Collision"),
		["OnTriggerEnter"] = (ScriptMessages.OnTriggerEnter, "Ferrite.Collider"),
		["OnTriggerStay"] = (ScriptMessages.OnTriggerStay, "Ferrite.Collider"),
		["OnTriggerExit"] = (ScriptMessages.OnTriggerExit, "Ferrite.Collider"),
		["OnJointBreak"] = (ScriptMessages.OnJointBreak, "System.Single")
	};

	private static readonly SpecialType[] NumericSpecialTypes =
	{
		SpecialType.System_Char,
		SpecialType.System_SByte,
		SpecialType.System_Byte,
		SpecialType.System_Int16,
		SpecialType.System_UInt16,
		SpecialType.System_Int32,
		SpecialType.System_UInt32,
		SpecialType.System_Int64,
		SpecialType.System_UInt64,
		SpecialType.System_Single,
		SpecialType.System_Double
	};

	public void Initialize(GeneratorInitializationContext context)
	{
	}

	public void Execute(GeneratorExecutionContext context)
	{
		var monoBehaviour = context.Compilation.GetTypeByMetadataName("Ferrite.MonoBehaviour");
		var providerBase = context.Compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptTableProvider");
		var scriptType = context.Compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptType");
		var scriptMessage = context.Compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessage");
		var scriptMessages = context.Compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessages");
		var iEnumerator = context.Compilation.GetTypeByMetadataName("System.Collections.IEnumerator");
		var defaultExecutionOrder = context.Compilation.GetTypeByMetadataName("Ferrite.DefaultExecutionOrder");
		var disallowMultiple = context.Compilation.GetTypeByMetadataName("Ferrite.DisallowMultipleComponent");
		var requireComponent = context.Compilation.GetTypeByMetadataName("Ferrite.RequireComponent");

		if (monoBehaviour == null || providerBase == null || scriptType == null || scriptMessage == null || scriptMessages == null)
		{
			return;
		}

		context.CancellationToken.ThrowIfCancellationRequested();

		var all = new List<INamedTypeSymbol>();
		CollectTypes(context.Compilation.Assembly.GlobalNamespace, all);
		all.Sort((left, right) => string.CompareOrdinal(left.ToDisplayString(FullyQualified), right.ToDisplayString(FullyQualified)));

		var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
		var usedNames = new HashSet<string>(StringComparer.Ordinal);
		var emitted = new List<(INamedTypeSymbol Type, string Name, string Source)>();
		foreach (var type in all)
		{
			context.CancellationToken.ThrowIfCancellationRequested();

			if (type.TypeKind != TypeKind.Class
			    || type.IsStatic
			    || type.IsImplicitlyDeclared
			    || (type.Name.Length > 0 && type.Name[0] == '<'))
			{
				continue;
			}

			try
			{
				if (!DerivesFrom(type, monoBehaviour))
				{
					continue;
				}

				if (type.IsGenericType || GetAllTypeParameters(type).Count > 0)
				{
					ReportSkip(context, type, "generic MonoBehaviour types cannot be emitted");
					continue;
				}

				if (IsFileLocal(type))
				{
					ReportSkip(context, type, "file-local types are not accessible to generated code");
					continue;
				}

				if (IsObsoleteError(type))
				{
					ReportSkip(context, type, "the type is marked obsolete as error");
					continue;
				}

				if (!IsAccessible(type, context.Compilation))
				{
					ReportSkip(context, type, "the type is not accessible to generated code");
					continue;
				}

				if (HasUnsupportedDispatchSignatures(type, monoBehaviour, context.Compilation))
				{
					ReportSkip(context, type, "a dispatch signature cannot be emitted safely");
					continue;
				}

				if (HasUnsupportedRequiredComponents(type, requireComponent, context.Compilation))
				{
					ReportSkip(context, type, "RequireComponent references an inaccessible type");
					continue;
				}

				if (!seen.Add(type))
				{
					continue;
				}

				var name = SafeName(type, usedNames);
				var typeSource = new StringBuilder();
				EmitType(typeSource, type, name, monoBehaviour, iEnumerator, defaultExecutionOrder, disallowMultiple, requireComponent, context.Compilation);
				emitted.Add((type, name, typeSource.ToString()));
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex)
			{
				context.ReportDiagnostic(Diagnostic.Create(
					GenerationFailed,
					LocationOf(type),
					type.ToDisplayString(),
					ex.GetType().Name + ": " + ex.Message));
			}
		}

		if (emitted.Count == 0)
		{
			return;
		}

		var source = new StringBuilder();
		source.AppendLine("// <auto-generated/>");
		source.AppendLine("#nullable disable");
		source.AppendLine("#pragma warning disable CS0612, CS0618, CS0619");
		source.AppendLine("using System;");
		source.AppendLine("using System.Collections;");
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using System.Runtime.CompilerServices;");
		source.AppendLine();
		source.Append("[assembly: global::Ferrite.Lifecycle.ScriptTables(typeof(global::")
			.Append(ProviderNamespace).Append('.').Append(ProviderName).AppendLine("))]");
		source.AppendLine();
		source.Append("namespace ").AppendLine(ProviderNamespace);
		source.AppendLine("{");
		source.AppendLine("\t[global::System.CodeDom.Compiler.GeneratedCode(\"Carbon.FerriteLifecycle.Generator\", \"1\")]");
		source.Append("\tinternal sealed class ").Append(ProviderName).AppendLine(" : global::Ferrite.Lifecycle.ScriptTableProvider");
		source.AppendLine("\t{");
		source.AppendLine("\t\tprivate static readonly global::System.Collections.Generic.Dictionary<global::System.Type, global::System.Func<global::Ferrite.Lifecycle.ScriptType>> Tables = new global::System.Collections.Generic.Dictionary<global::System.Type, global::System.Func<global::Ferrite.Lifecycle.ScriptType>>");
		source.AppendLine("\t\t{");
		foreach (var item in emitted)
		{
			source.Append("\t\t\t[typeof(").Append(TypeName(item.Type)).Append(")] = () => new ").Append(item.Name).AppendLine("(),");
		}
		source.AppendLine("\t\t};");
		source.AppendLine();
		source.AppendLine("\t\tpublic override global::Ferrite.Lifecycle.ScriptType Create(global::System.Type type)");
		source.AppendLine("\t\t{");
		source.AppendLine("\t\t\treturn type != null && Tables.TryGetValue(type, out var factory) ? factory() : null;");
		source.AppendLine("\t\t}");
		source.AppendLine("\t}");
		source.AppendLine();

		foreach (var item in emitted)
		{
			source.Append(item.Source);
		}

		source.AppendLine("}");

		context.AddSource("FerriteLifecycleTables.g.cs", SourceText.From(source.ToString(), Encoding.UTF8));
	}

	private static void ReportSkip(GeneratorExecutionContext context, INamedTypeSymbol type, string reason)
	{
		context.ReportDiagnostic(Diagnostic.Create(TableSkipped, LocationOf(type), type.ToDisplayString(), reason));
	}

	private static Location LocationOf(INamedTypeSymbol type)
	{
		return type.Locations.FirstOrDefault() ?? Location.None;
	}

	private sealed class TypeLevel
	{
		public INamedTypeSymbol Type;
		public List<IMethodSymbol> Declared;
	}

	private sealed class DispatchGroup
	{
		public string Name;
		public IMethodSymbol First;
		public List<IMethodSymbol> Candidates;
	}

	private sealed class AccessorInfo
	{
		public string Holder;
		public string Method;
		public string OpenTargetType;
		public string ClosedTargetType;
		public string TypeArguments;
		public IMethodSymbol SignatureMethod;
		public Dictionary<ITypeParameterSymbol, string> Renames;
	}

	private sealed class HolderInfo
	{
		public string Name;
		public INamedTypeSymbol Definition;
		public List<ITypeParameterSymbol> TypeParameters;
		public Dictionary<ITypeParameterSymbol, string> Renames;
	}

	private static void EmitType(
		StringBuilder source,
		INamedTypeSymbol type,
		string className,
		INamedTypeSymbol monoBehaviour,
		INamedTypeSymbol iEnumerator,
		INamedTypeSymbol defaultExecutionOrder,
		INamedTypeSymbol disallowMultiple,
		INamedTypeSymbol requireComponent,
		Compilation compilation)
	{
		var typeName = TypeName(type);
		var methodTargets = new Dictionary<IMethodSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
		var levels = CollectLevels(type, monoBehaviour, methodTargets, compilation);

		var noArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		var objectArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		var floatArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		IMethodSymbol startRoutine = null;
		IMethodSymbol startVoid = null;
		IMethodSymbol fixedUpdate = null;
		IMethodSymbol update = null;
		IMethodSymbol lateUpdate = null;

		// Unity resolves a callback by name from the most-derived class that declares it.
		// An invalid declaration at that level hides the base declaration; overloads at one level
		// are searched for a valid signature before giving up.
		var start = FindNoArgument(levels, "Start");
		if (start != null && CanUseAccessor(start, compilation))
		{
			if (start.ReturnsVoid)
			{
				startVoid = start;
			}
			else if (IsCoroutineReturn(start, iEnumerator))
			{
				startRoutine = start;
			}
		}

		foreach (var pair in NoArgumentLifecycle)
		{
			var method = FindNoArgument(levels, pair.Key);
			if (method != null && method.ReturnsVoid && CanUseAccessor(method, compilation))
			{
				noArgument.Add((method, pair.Value));
			}
		}

		var updateMethod = FindNoArgument(levels, "FixedUpdate");
		if (updateMethod != null && updateMethod.ReturnsVoid && CanUseAccessor(updateMethod, compilation))
		{
			fixedUpdate = updateMethod;
		}

		updateMethod = FindNoArgument(levels, "Update");
		if (updateMethod != null && updateMethod.ReturnsVoid && CanUseAccessor(updateMethod, compilation))
		{
			update = updateMethod;
		}

		updateMethod = FindNoArgument(levels, "LateUpdate");
		if (updateMethod != null && updateMethod.ReturnsVoid && CanUseAccessor(updateMethod, compilation))
		{
			lateUpdate = updateMethod;
		}

		foreach (var pair in ObjectArgumentLifecycle)
		{
			var method = FindArgumentEvent(levels, pair.Key, pair.Value.ParameterType, compilation);
			if (method == null)
			{
				continue;
			}

			if (pair.Value.Message == ScriptMessages.OnJointBreak)
			{
				floatArgument.Add((method, pair.Value.Message));
			}
			else
			{
				objectArgument.Add((method, pair.Value.Message));
			}
		}

		// Reflection marks these callbacks from every declared method, even when a derived
		// declaration is malformed. Runtime dispatch decides whether a call can be made.
		var flagOnly = ScriptMessages.None;
		if (HasFlagMethod(levels, "OnApplicationFocus", requireZeroArguments: false))
		{
			flagOnly |= ScriptMessages.OnApplicationFocus;
		}
		if (HasFlagMethod(levels, "OnBecameVisible", requireZeroArguments: true))
		{
			flagOnly |= ScriptMessages.OnBecameVisible;
		}
		if (HasFlagMethod(levels, "OnBecameInvisible", requireZeroArguments: true))
		{
			flagOnly |= ScriptMessages.OnBecameInvisible;
		}
		if (HasFlagMethod(levels, "OnAnimatorMove", requireZeroArguments: true))
		{
			flagOnly |= ScriptMessages.OnAnimatorMove;
		}

		// Send only considers the first method with the name and at most one parameter
		// while walking the hierarchy from most derived to base.
		var sendMethods = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Parameters.Length <= 1 && !sendMethods.ContainsKey(method.Name))
				{
					sendMethods[method.Name] = method;
				}
			}
		}

		// SendMessage mirrors Ferrite's MessageTarget.Find: the first declaration at the
		// most-derived level with the name determines argument handling, and all one-argument
		// overloads at that level and inherited non-private ones form the candidate list.
		var messageGroups = new List<DispatchGroup>();
		var seenNames = new HashSet<string>(StringComparer.Ordinal);
		for (var levelIndex = 0; levelIndex < levels.Count; levelIndex++)
		{
			foreach (var method in levels[levelIndex].Declared)
			{
				if (!seenNames.Add(method.Name))
				{
					continue;
				}

				var candidates = new List<IMethodSymbol>();
				var candidateTypes = new HashSet<string>(StringComparer.Ordinal);
				for (var candidateLevelIndex = levelIndex; candidateLevelIndex < levels.Count; candidateLevelIndex++)
				{
					foreach (var candidate in levels[candidateLevelIndex].Declared)
					{
						if (candidate.Name != method.Name
						    || candidate.Parameters.Length != 1
						    || candidate.Parameters[0].RefKind != RefKind.None)
						{
							continue;
						}

						if (candidateLevelIndex > levelIndex && candidate.DeclaredAccessibility == Accessibility.Private)
						{
							continue;
						}

						var key = TypeName(candidate.Parameters[0].Type);
						if (candidateTypes.Add(key))
						{
							candidates.Add(candidate);
						}
					}
				}

				messageGroups.Add(new DispatchGroup
				{
					Name = method.Name,
					First = method,
					Candidates = SortOverloads(candidates, compilation)
				});
			}
		}

		var accessors = new Dictionary<IMethodSymbol, AccessorInfo>(SymbolEqualityComparer.Default);
		var genericHolders = new List<HolderInfo>();
		void Use(IMethodSymbol method)
		{
			if (method == null || accessors.ContainsKey(method))
			{
				return;
			}

			var holder = "A";
			var openTarget = typeName;
			var closedTarget = typeName;
			var typeArguments = string.Empty;
			var signatureMethod = method;
			Dictionary<ITypeParameterSymbol, string> holderRenames = null;
			if (methodTargets.TryGetValue(method, out var targetType) && targetType is INamedTypeSymbol named)
			{
				openTarget = TypeName(named);
				closedTarget = openTarget;
				var allTypeArguments = GetAllTypeArguments(named);
				if (allTypeArguments.Count > 0)
				{
					var definition = named.OriginalDefinition;
					var holderInfo = genericHolders.FirstOrDefault(x => SymbolEqualityComparer.Default.Equals(x.Definition, definition));
					if (holderInfo == null)
					{
						var typeParameters = GetAllTypeParameters(definition);
						var renames = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);
						for (var i = 0; i < typeParameters.Count; i++)
						{
							renames[typeParameters[i]] = "T" + i;
						}

						holderInfo = new HolderInfo
						{
							Name = "A" + genericHolders.Count,
							Definition = definition,
							TypeParameters = typeParameters,
							Renames = renames
						};
						genericHolders.Add(holderInfo);
					}

					holder = holderInfo.Name;
					holderRenames = holderInfo.Renames;
					openTarget = TypeName(definition, holderRenames);
					closedTarget = TypeName(named);
					typeArguments = string.Join(", ", allTypeArguments.Select(x => TypeName(x)));
					signatureMethod = method.OriginalDefinition;
				}
			}

			accessors[method] = new AccessorInfo
			{
				Holder = holder,
				Method = "M" + accessors.Count,
				OpenTargetType = openTarget,
				ClosedTargetType = closedTarget,
				TypeArguments = typeArguments,
				SignatureMethod = signatureMethod,
				Renames = holderRenames
			};
		}

		if (startVoid != null)
		{
			noArgument.Add((startVoid, ScriptMessages.Start));
		}
		if (startRoutine != null)
		{
			noArgument.Add((startRoutine, ScriptMessages.Start));
		}

		foreach (var item in noArgument)
		{
			Use(item.Method);
		}

		foreach (var item in objectArgument)
		{
			Use(item.Method);
		}

		foreach (var item in floatArgument)
		{
			Use(item.Method);
		}

		Use(startRoutine);
		Use(fixedUpdate);
		Use(update);
		Use(lateUpdate);
		foreach (var method in sendMethods.Values)
		{
			if (CanUseAccessor(method, compilation))
			{
				Use(method);
			}
		}
		foreach (var group in messageGroups)
		{
			if (group.First.Parameters.Length <= 1 && CanUseAccessor(group.First, compilation))
			{
				Use(group.First);
			}
			foreach (var candidate in group.Candidates)
			{
				if (CanUseAccessor(candidate, compilation))
				{
					Use(candidate);
				}
			}
		}

		var messages = flagOnly;
		foreach (var item in noArgument)
		{
			messages |= item.Message;
		}

		foreach (var item in objectArgument)
		{
			messages |= item.Message;
		}

		foreach (var item in floatArgument)
		{
			messages |= item.Message;
		}

		if (startVoid != null)
		{
			messages |= ScriptMessages.Start;
		}

		if (startRoutine != null)
		{
			messages |= ScriptMessages.Start | ScriptMessages.StartRoutine;
		}

		if (fixedUpdate != null)
		{
			messages |= ScriptMessages.FixedUpdate;
		}

		if (update != null)
		{
			messages |= ScriptMessages.Update;
		}

		if (lateUpdate != null)
		{
			messages |= ScriptMessages.LateUpdate;
		}

		source.AppendLine("\t[global::System.CodeDom.Compiler.GeneratedCode(\"Carbon.FerriteLifecycle.Generator\", \"1\")]");
		source.Append("\tinternal sealed class ").Append(className).AppendLine(" : global::Ferrite.Lifecycle.ScriptType");
		source.AppendLine("\t{");
		source.AppendLine("\t\tprivate static class A");
		source.AppendLine("\t\t{");

		foreach (var pair in accessors)
		{
			if (pair.Value.Holder == "A")
			{
				EmitAccessor(source, pair.Key, pair.Value.Method, pair.Value.OpenTargetType, pair.Value.SignatureMethod, pair.Value.Renames);
			}
		}

		source.AppendLine("\t\t}");
		source.AppendLine();

		foreach (var holder in genericHolders)
		{
			source.Append("\t\tprivate static class ").Append(holder.Name).Append('<')
				.Append(string.Join(", ", holder.TypeParameters.Select(x => holder.Renames[x]))).AppendLine(">");
			foreach (var parameter in holder.TypeParameters)
			{
				AppendConstraints(source, parameter, holder.Renames);
			}
			source.AppendLine("\t\t{");
			foreach (var pair in accessors)
			{
				if (pair.Value.Holder == holder.Name)
				{
					EmitAccessor(source, pair.Key, pair.Value.Method, pair.Value.OpenTargetType, pair.Value.SignatureMethod, pair.Value.Renames);
				}
			}
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		var executionOrder = GetExecutionOrder(type, defaultExecutionOrder);
		var disallowMultipleValue = HasDisallowMultiple(type, disallowMultiple);
		var requiredComponents = GetRequiredComponents(type, requireComponent);

		var constructor = type.IsAbstract ? null : type.InstanceConstructors.FirstOrDefault(x => x.Parameters.Length == 0);
		var canCreate = constructor != null;
		var directCreate = canCreate
			&& (constructor.DeclaredAccessibility == Accessibility.Public
			    || constructor.DeclaredAccessibility == Accessibility.Internal
			    || constructor.DeclaredAccessibility == Accessibility.ProtectedOrInternal);
		if (canCreate)
		{
			source.AppendLine("\t\tpublic override bool CanCreate => true;");
			source.AppendLine();
		}

		if (canCreate && !directCreate)
		{
			source.AppendLine("\t\t[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]");
			source.Append("\t\tprivate static extern ").Append(typeName).AppendLine(" CreateInstance();");
			source.AppendLine();
		}

		source.Append("\t\tpublic ").Append(className).AppendLine("()");
		source.Append("\t\t\t: base(typeof(").Append(typeName).Append("), (global::Ferrite.Lifecycle.ScriptMessages)(")
			.Append(MessageExpression(messages)).Append("), ").Append(executionOrder).AppendLine(", null)");
		source.AppendLine("\t\t{");
		source.AppendLine("\t\t}");
		source.AppendLine();

		if (disallowMultipleValue)
		{
			source.AppendLine("\t\tpublic override bool DisallowMultiple => true;");
			source.AppendLine();
		}

		if (requiredComponents.Count > 0)
		{
			source.Append("\t\tprivate static readonly global::System.Type[] RequiredComponentsValue = new global::System.Type[] { ")
				.Append(string.Join(", ", requiredComponents.Select(x => "typeof(" + TypeName(x) + ")")))
				.AppendLine(" };");
			source.AppendLine("\t\tpublic override global::System.Type[] RequiredComponents => RequiredComponentsValue;");
			source.AppendLine();
		}

		if (canCreate)
		{
			source.AppendLine("\t\tpublic override global::Ferrite.MonoBehaviour Create()");
			source.AppendLine("\t\t{");
			if (directCreate)
			{
				source.Append("\t\t\treturn new ").Append(typeName).AppendLine("();");
			}
			else
			{
				source.AppendLine("\t\t\treturn CreateInstance();");
			}
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		if (startRoutine != null)
		{
			source.AppendLine("\t\tpublic override global::System.Collections.IEnumerator StartRoutine(global::Ferrite.MonoBehaviour target)");
			source.AppendLine("\t\t{");
			source.Append("\t\t\treturn ").Append(CallExpression(startRoutine, accessors, null, false, iEnumerator)).AppendLine(";");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		EmitUpdateOverride(source, "FixedUpdateOne", fixedUpdate, accessors);
		EmitUpdateOverride(source, "UpdateOne", update, accessors);
		EmitUpdateOverride(source, "LateUpdateOne", lateUpdate, accessors);

		if (noArgument.Count > 0)
		{
			source.AppendLine("\t\tpublic override void Invoke(global::Ferrite.MonoBehaviour target, global::Ferrite.Lifecycle.ScriptMessage message)");
			source.AppendLine("\t\t{");
			source.AppendLine("\t\t\tswitch (message)");
			source.AppendLine("\t\t\t{");
			foreach (var item in noArgument)
			{
				source.Append("\t\t\t\tcase global::Ferrite.Lifecycle.ScriptMessage.").Append(item.Message.ToString()).AppendLine(":");
				source.Append("\t\t\t\t\t").Append(CallExpression(item.Method, accessors, null, false, iEnumerator)).AppendLine(";");
				source.AppendLine("\t\t\t\t\tbreak;");
			}
			source.AppendLine("\t\t\t\tdefault:");
			source.AppendLine("\t\t\t\t\tbase.Invoke(target, message);");
			source.AppendLine("\t\t\t\t\tbreak;");
			source.AppendLine("\t\t\t}");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		if (objectArgument.Count > 0)
		{
			source.AppendLine("\t\tpublic override void InvokeWith(global::Ferrite.MonoBehaviour target, global::Ferrite.Lifecycle.ScriptMessage message, object argument)");
			source.AppendLine("\t\t{");
			source.AppendLine("\t\t\tswitch (message)");
			source.AppendLine("\t\t\t{");
			foreach (var item in objectArgument)
			{
				source.Append("\t\t\t\tcase global::Ferrite.Lifecycle.ScriptMessage.").Append(item.Message.ToString()).AppendLine(":");
				if (item.Method.Parameters.Length == 0)
				{
					source.Append("\t\t\t\t\t").Append(CallExpression(item.Method, accessors, null, false, iEnumerator)).AppendLine(";");
				}
				else
				{
					var parameterType = TypeName(item.Method.Parameters[0].Type);
					var value = item.Method.Parameters[0].Type.IsValueType
						? "((" + parameterType + ")argument)"
						: "global::System.Runtime.CompilerServices.Unsafe.As<" + parameterType + ">(argument)";
					source.Append("\t\t\t\t\t").Append(CallExpression(item.Method, accessors, value, false, iEnumerator)).AppendLine(";");
				}
				source.AppendLine("\t\t\t\t\tbreak;");
			}
			source.AppendLine("\t\t\t\tdefault:");
			source.Append("\t\t\t\t\tbase.InvokeWith(target, message, argument);");
			source.AppendLine();
			source.AppendLine("\t\t\t\t\tbreak;");
			source.AppendLine("\t\t\t}");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		if (floatArgument.Count > 0)
		{
			source.AppendLine("\t\tpublic override void InvokeWith(global::Ferrite.MonoBehaviour target, global::Ferrite.Lifecycle.ScriptMessage message, float value)");
			source.AppendLine("\t\t{");
			source.AppendLine("\t\t\tswitch (message)");
			source.AppendLine("\t\t\t{");
			foreach (var item in floatArgument)
			{
				source.Append("\t\t\t\tcase global::Ferrite.Lifecycle.ScriptMessage.").Append(item.Message.ToString()).AppendLine(":");
				var arg = item.Method.Parameters.Length == 0 ? null : "value";
				source.Append("\t\t\t\t\t").Append(CallExpression(item.Method, accessors, arg, false, iEnumerator)).AppendLine(";");
				source.AppendLine("\t\t\t\t\tbreak;");
			}
			source.AppendLine("\t\t\t\tdefault:");
			source.AppendLine("\t\t\t\t\tbase.InvokeWith(target, message, value);");
			source.AppendLine("\t\t\t\t\tbreak;");
			source.AppendLine("\t\t\t}");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		if (sendMethods.Count > 0)
		{
			source.AppendLine("\t\tpublic override bool Send(global::Ferrite.MonoBehaviour target, string name, object value, ref bool called)");
			source.AppendLine("\t\t{");
			source.AppendLine("\t\t\tswitch (name)");
			source.AppendLine("\t\t\t{");
			foreach (var pair in sendMethods)
			{
				EmitSendCase(source, pair.Key, pair.Value, accessors, iEnumerator, compilation);
			}
			source.AppendLine("\t\t\t\tdefault:");
			source.AppendLine("\t\t\t\t\treturn SendToOutsideBase(target, name, value, ref called);");
			source.AppendLine("\t\t\t}");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		if (messageGroups.Count > 0)
		{
			source.AppendLine("\t\tpublic override bool SendMessage(global::Ferrite.MonoBehaviour target, string name, object value)");
			source.AppendLine("\t\t{");
			source.AppendLine("\t\t\tswitch (name)");
			source.AppendLine("\t\t\t{");
			foreach (var group in messageGroups)
			{
				EmitSendMessageCase(source, group, accessors, iEnumerator, compilation);
			}
			source.AppendLine("\t\t\t\tdefault:");
			source.AppendLine("\t\t\t\t\treturn SendMessageToOutsideBase(target, name, value);");
			source.AppendLine("\t\t\t}");
			source.AppendLine("\t\t}");
			source.AppendLine();
		}

		source.AppendLine("\t}");
		source.AppendLine();
	}

	private static List<TypeLevel> CollectLevels(INamedTypeSymbol type, INamedTypeSymbol monoBehaviour, Dictionary<IMethodSymbol, ITypeSymbol> targets, Compilation compilation)
	{
		var levels = new List<TypeLevel>();
		for (var current = type; current != null && !SymbolEqualityComparer.Default.Equals(current, monoBehaviour); current = current.BaseType)
		{
			if (current.TypeKind != TypeKind.Class || !IsAccessible(current, compilation))
			{
				continue;
			}

			var declared = new List<IMethodSymbol>();
			foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
			{
				if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, current))
				{
					continue;
				}

				if (method.MethodKind != MethodKind.Ordinary
				    || method.IsStatic
				    || method.IsGenericMethod)
				{
					continue;
				}

				if (method.Name.Length > 0 && method.Name[0] == '<')
				{
					continue;
				}

				declared.Add(method);
				targets[method] = current;
			}

			levels.Add(new TypeLevel { Type = current, Declared = declared });
		}

		return levels;
	}

	private static bool HasUnsupportedDispatchSignatures(INamedTypeSymbol type, INamedTypeSymbol monoBehaviour, Compilation compilation)
	{
		var targets = new Dictionary<IMethodSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
		var levels = CollectLevels(type, monoBehaviour, targets, compilation);
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Parameters.Length > 1)
				{
					continue;
				}

				if (method.Parameters.Length == 1 && method.Parameters[0].RefKind != RefKind.None)
				{
					continue;
				}

				if (!CanUseAccessor(method, compilation))
				{
					return true;
				}
			}
		}

		return false;
	}

	private static IMethodSymbol FindNoArgument(List<TypeLevel> levels, string name)
	{
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Name == name && method.Parameters.Length == 0)
				{
					return method;
				}
			}
		}

		return null;
	}

	private static bool HasFlagMethod(List<TypeLevel> levels, string name, bool requireZeroArguments)
	{
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Name == name && (!requireZeroArguments || method.Parameters.Length == 0))
				{
					return true;
				}
			}
		}

		return false;
	}

	private static IMethodSymbol FindArgumentEvent(List<TypeLevel> levels, string name, string expectedType, Compilation compilation)
	{
		foreach (var level in levels)
		{
			var named = level.Declared.Where(x => x.Name == name).ToList();
			if (named.Count == 0)
			{
				continue;
			}

			foreach (var method in named)
			{
				if (method.Parameters.Length == 1
				    && method.ReturnsVoid
				    && MatchesType(method.Parameters[0].Type, expectedType)
				    && CanUseAccessor(method, compilation))
				{
					return method;
				}
			}

			foreach (var method in named)
			{
				if (method.Parameters.Length == 0 && method.ReturnsVoid && CanUseAccessor(method, compilation))
				{
					return method;
				}
			}

			return null;
		}

		return null;
	}

	private static bool MatchesType(ITypeSymbol type, string expected)
	{
		if (expected == "System.Single")
		{
			return type.SpecialType == SpecialType.System_Single;
		}

		return type.ToDisplayString() == expected;
	}

	private static void EmitSendCase(StringBuilder source, string name, IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol iEnumerator, Compilation compilation)
	{
		source.Append("\t\t\t\tcase \"").Append(Escape(name)).AppendLine("\":");
		source.AppendLine("\t\t\t\t{");
		var usable = CanUseAccessor(method, compilation);
		if (method.Parameters.Length == 0)
		{
			if (usable)
			{
				AppendCallStatement(source, "\t\t\t\t\t", method, accessors, null, false, iEnumerator);
				source.AppendLine("\t\t\t\t\tcalled = true;");
			}
			source.AppendLine("\t\t\t\t\treturn true;");
		}
		else
		{
			if (usable)
			{
				var parameterType = PatternTypeName(method.Parameters[0].Type);
				source.Append("\t\t\t\t\tif (value != null && value is ").Append(parameterType).AppendLine(" arg)");
				source.AppendLine("\t\t\t\t\t{");
				AppendCallStatement(source, "\t\t\t\t\t\t", method, accessors, "arg", false, iEnumerator);
				source.AppendLine("\t\t\t\t\t\tcalled = true;");
				source.AppendLine("\t\t\t\t\t}");
			}
			source.AppendLine("\t\t\t\t\treturn true;");
		}
		source.AppendLine("\t\t\t\t}");
	}

	private static void EmitSendMessageCase(StringBuilder source, DispatchGroup group, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol iEnumerator, Compilation compilation)
	{
		source.Append("\t\t\t\tcase \"").Append(Escape(group.Name)).AppendLine("\":");
		source.AppendLine("\t\t\t\t{");
		var first = group.First;
		if (first.Parameters.Length == 0)
		{
			if (CanUseAccessor(first, compilation))
			{
				AppendCallStatement(source, "\t\t\t\t\t", first, accessors, null, true, iEnumerator);
			}
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		if (first.Parameters.Length > 1)
		{
			source.Append("\t\t\t\t\tglobal::Ferrite.Lifecycle.ScriptType.MessageArgumentCount(target, \"")
				.Append(Escape(group.Name)).Append("\", (value != null) ? 1 : 0, ").Append(first.Parameters.Length).AppendLine(");");
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		source.AppendLine("\t\t\t\t\tif (value == null)");
		source.AppendLine("\t\t\t\t\t{");
		source.Append("\t\t\t\t\t\tglobal::Ferrite.Lifecycle.ScriptType.MessageArgumentCount(target, \"")
			.Append(Escape(group.Name)).AppendLine("\", 0, 1);");
		source.AppendLine("\t\t\t\t\t\treturn true;");
		source.AppendLine("\t\t\t\t\t}");

		if (first.Parameters[0].RefKind != RefKind.None)
		{
			source.Append("\t\t\t\t\tglobal::Ferrite.Lifecycle.ScriptType.MessageByRef(target, \"")
				.Append(Escape(group.Name)).AppendLine("\");");
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		var argIndex = 0;
		if (CanUseAccessor(first, compilation) && TryGetTypeCode(first.Parameters[0].Type.SpecialType, out var firstToCode))
		{
			foreach (var sourceType in NumericSpecialTypes)
			{
				if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == firstToCode)
				{
					continue;
				}

				if ((firstToCode == 9 && (fromCode == 13 || fromCode == 14))
				    || (firstToCode == 13 && fromCode == 14))
				{
					EmitNumericCall(source, "\t\t\t\t\t", group.Name, first, sourceType, TypeName(first.Parameters[0].Type), accessors, iEnumerator, argIndex++);
				}
			}
		}

		foreach (var candidate in group.Candidates)
		{
			if (!CanUseAccessor(candidate, compilation))
			{
				continue;
			}

			var parameter = candidate.Parameters[0].Type;
			var parameterType = TypeName(parameter);
			var parameterPatternType = PatternTypeName(parameter);
			source.Append("\t\t\t\t\tif (value is ").Append(parameterPatternType).Append(" arg").Append(argIndex++).AppendLine(")");
			source.AppendLine("\t\t\t\t\t{");
			AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, "arg" + (argIndex - 1), true, iEnumerator);
			source.AppendLine("\t\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t\t}");

			if (!TryGetTypeCode(parameter.SpecialType, out var toCode))
			{
				continue;
			}

			foreach (var sourceType in NumericSpecialTypes)
			{
				if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == toCode || !Widens(fromCode, toCode))
				{
					continue;
				}

				EmitNumericCall(source, "\t\t\t\t\t", group.Name, candidate, sourceType, parameterType, accessors, iEnumerator, argIndex++);
			}
		}

		foreach (var candidate in group.Candidates)
		{
			if (!CanUseAccessor(candidate, compilation))
			{
				continue;
			}

			var parameter = candidate.Parameters[0];
			if (!parameter.IsParams || !(parameter.Type is IArrayTypeSymbol arrayType))
			{
				continue;
			}

			var elementType = arrayType.ElementType;
			var elementTypeName = TypeName(elementType);
			var elementPatternType = PatternTypeName(elementType);
			var arrayTypeName = TypeName(parameter.Type);
			source.Append("\t\t\t\t\tif (value is ").Append(elementPatternType).Append(" param").Append(argIndex++).AppendLine(")");
			source.AppendLine("\t\t\t\t\t{");
			AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, "new " + arrayTypeName + " { param" + (argIndex - 1) + " }", true, iEnumerator);
			source.AppendLine("\t\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t\t}");

			if (!TryGetTypeCode(elementType.SpecialType, out var toCode))
			{
				continue;
			}

			foreach (var sourceType in NumericSpecialTypes)
			{
				if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == toCode || !Widens(fromCode, toCode))
				{
					continue;
				}

				var keyword = KeywordFor(sourceType);
				source.Append("\t\t\t\t\tif (value is ").Append(keyword).Append(" paramN").Append(argIndex++).AppendLine(")");
				source.AppendLine("\t\t\t\t\t{");
				var argument = "new " + arrayTypeName + " { (" + elementTypeName + ")paramN" + (argIndex - 1) + " }";
				AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, argument, true, iEnumerator);
				source.AppendLine("\t\t\t\t\t\treturn true;");
				source.AppendLine("\t\t\t\t\t}");
			}
		}

		source.Append("\t\t\t\t\tglobal::Ferrite.Lifecycle.ScriptType.MessageNotFound(target, \"")
			.Append(Escape(group.Name)).AppendLine("\");");
		source.AppendLine("\t\t\t\t\treturn true;");
		source.AppendLine("\t\t\t\t}");
	}

	private static void EmitNumericCall(StringBuilder source, string indent, string name, IMethodSymbol method, SpecialType sourceType, string targetType, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol iEnumerator, int index)
	{
		var keyword = KeywordFor(sourceType);
		source.Append(indent).Append("if (value is ").Append(keyword).Append(" n").Append(index).AppendLine(")");
		source.AppendLine(indent + "{");
		AppendCallStatement(source, indent + "\t", method, accessors, "((" + targetType + ")n" + index + ")", true, iEnumerator);
		source.AppendLine(indent + "\treturn true;");
		source.AppendLine(indent + "}");
	}

	private static void AppendCallStatement(StringBuilder source, string indent, IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, string argument, bool startCoroutine, INamedTypeSymbol iEnumerator)
	{
		source.Append(indent).Append(CallExpression(method, accessors, argument, startCoroutine, iEnumerator)).AppendLine(";");
	}

	private static string CallExpression(IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, string argument, bool startCoroutine, INamedTypeSymbol iEnumerator)
	{
		var accessor = accessors[method];
		var call = AccessorName(accessor) + "(global::System.Runtime.CompilerServices.Unsafe.As<" + accessor.ClosedTargetType + ">(target)"
			+ (argument == null ? string.Empty : ", " + argument) + ")";
		if (startCoroutine && IsCoroutineReturn(method, iEnumerator))
		{
			return "target.StartCoroutine(" + call + ")";
		}

		return call;
	}

	private static string AccessorName(AccessorInfo accessor)
	{
		return accessor.Holder
			+ (accessor.TypeArguments.Length == 0 ? string.Empty : "<" + accessor.TypeArguments + ">")
			+ "." + accessor.Method;
	}

	private static void EmitUpdateOverride(StringBuilder source, string methodName, IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors)
	{
		if (method == null)
		{
			return;
		}

		var accessor = accessors[method];
		source.Append("\t\tpublic override void ").Append(methodName).AppendLine("(global::Ferrite.MonoBehaviour target)");
		source.AppendLine("\t\t{");
		source.Append("\t\t\t").Append(AccessorName(accessor)).Append("(global::System.Runtime.CompilerServices.Unsafe.As<")
			.Append(accessor.ClosedTargetType).AppendLine(">(target));");
		source.AppendLine("\t\t}");
		source.AppendLine();
	}

	private static void EmitAccessor(StringBuilder source, IMethodSymbol method, string accessor, string targetType, IMethodSymbol signatureMethod, Dictionary<ITypeParameterSymbol, string> renames)
	{
		string returnType;
		if (signatureMethod.ReturnsVoid)
		{
			returnType = "void";
		}
		else
		{
			var typeName = TypeName(signatureMethod.ReturnType, renames);
			returnType = signatureMethod.ReturnsByRef
				? "ref " + typeName
				: signatureMethod.ReturnsByRefReadonly ? "ref readonly " + typeName : typeName;
		}

		source.Append("\t\t\t[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"")
			.Append(Escape(method.Name)).AppendLine("\")]");
		source.Append("\t\t\tpublic static extern ").Append(returnType).Append(' ').Append(accessor).Append('(')
			.Append(targetType).Append(" target");
		foreach (var parameter in signatureMethod.Parameters)
		{
			source.Append(", ").Append(TypeName(parameter.Type, renames)).Append(" value");
		}
		source.AppendLine(");");
	}

	private static bool CanUseAccessor(IMethodSymbol method, Compilation compilation)
	{
		if (method == null || method.Parameters.Any(x => x.RefKind != RefKind.None))
		{
			return false;
		}

		if (!IsAccessible(method.ReturnType, compilation))
		{
			return false;
		}

		return method.Parameters.All(x => IsAccessible(x.Type, compilation));
	}

	private static bool IsCoroutineReturn(IMethodSymbol method, INamedTypeSymbol iEnumerator)
	{
		return method != null
			&& !method.ReturnsByRef
			&& !method.ReturnsByRefReadonly
			&& IsEnumerator(method.ReturnType, iEnumerator);
	}

	private static bool IsEnumerator(ITypeSymbol type, INamedTypeSymbol iEnumerator)
	{
		if (type == null)
		{
			return false;
		}

		if (iEnumerator != null)
		{
			return SymbolEqualityComparer.Default.Equals(type, iEnumerator);
		}

		return type.ToDisplayString() == "System.Collections.IEnumerator";
	}

	private static string MessageExpression(ScriptMessages messages)
	{
		if (messages == ScriptMessages.None)
		{
			return "global::Ferrite.Lifecycle.ScriptMessages.None";
		}

		return string.Join(" | ", messages.ToString().Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)
			.Select(x => "global::Ferrite.Lifecycle.ScriptMessages." + x));
	}

	private static List<ITypeParameterSymbol> GetAllTypeParameters(INamedTypeSymbol type)
	{
		var parameters = new List<ITypeParameterSymbol>();
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				parameters.InsertRange(0, current.TypeParameters);
			}
		}

		return parameters;
	}

	private static List<ITypeSymbol> GetAllTypeArguments(INamedTypeSymbol type)
	{
		var arguments = new List<ITypeSymbol>();
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				arguments.InsertRange(0, current.TypeArguments);
			}
		}

		return arguments;
	}

	private static string TypeName(ITypeSymbol type)
	{
		return TypeName(type, null);
	}

	private static string TypeName(ITypeSymbol type, Dictionary<ITypeParameterSymbol, string> renames)
	{
		if (type is IDynamicTypeSymbol)
		{
			return "object";
		}

		if (renames != null && renames.Count > 0)
		{
			if (type is ITypeParameterSymbol typeParameter && renames.TryGetValue(typeParameter, out var mapped))
			{
				return mapped;
			}

			if (type is IArrayTypeSymbol array)
			{
				return TypeName(array.ElementType, renames) + "[" + new string(',', array.Rank - 1) + "]";
			}

			if (type is INamedTypeSymbol named)
			{
				return NamedTypeName(named, renames);
			}
		}

		return type.ToDisplayString(FullyQualified);
	}

	private static string PatternTypeName(ITypeSymbol type)
	{
		if (type is INamedTypeSymbol named
		    && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
		    && named.TypeArguments.Length == 1)
		{
			return PatternTypeName(named.TypeArguments[0]);
		}

		return TypeName(type);
	}

	private static string NamedTypeName(INamedTypeSymbol named, Dictionary<ITypeParameterSymbol, string> renames)
	{
		if (named.TypeKind == TypeKind.Error || (named.SpecialType != SpecialType.None && named.TypeArguments.Length == 0))
		{
			return named.ToDisplayString(FullyQualified);
		}

		var chain = new List<INamedTypeSymbol>();
		for (var current = named; current != null; current = current.ContainingType)
		{
			chain.Add(current);
		}

		chain.Reverse();
		var builder = new StringBuilder("global::");
		var outer = chain[0];
		if (outer.ContainingNamespace != null && !outer.ContainingNamespace.IsGlobalNamespace)
		{
			builder.Append(outer.ContainingNamespace.ToDisplayString()).Append('.');
		}

		for (var i = 0; i < chain.Count; i++)
		{
			if (i > 0)
			{
				builder.Append('.');
			}

			var part = chain[i];
			builder.Append(EscapeIdentifier(part.Name));
			if (part.TypeArguments.Length > 0)
			{
				builder.Append('<').Append(string.Join(", ", part.TypeArguments.Select(x => TypeName(x, renames)))).Append('>');
			}
		}

		return builder.ToString();
	}

	private static List<IMethodSymbol> SortOverloads(List<IMethodSymbol> methods, Compilation compilation)
	{
		if (methods.Count < 2)
		{
			return methods;
		}

		var remaining = new List<IMethodSymbol>(methods);
		var result = new List<IMethodSymbol>(methods.Count);
		while (remaining.Count > 0)
		{
			var index = 0;
			for (var j = 0; j < remaining.Count; j++)
			{
				var parameter = ParameterType(remaining[j]);
				var moreSpecific = false;
				for (var k = 0; k < remaining.Count; k++)
				{
					if (k != j && MoreSpecific(ParameterType(remaining[k]), parameter, compilation))
					{
						moreSpecific = true;
						break;
					}
				}

				if (!moreSpecific)
				{
					index = j;
					break;
				}
			}

			result.Add(remaining[index]);
			remaining.RemoveAt(index);
		}

		return result;
	}

	private static ITypeSymbol ParameterType(IMethodSymbol method)
	{
		return method.Parameters.Length == 1 ? method.Parameters[0].Type : null;
	}

	private static bool MoreSpecific(ITypeSymbol a, ITypeSymbol b, Compilation compilation)
	{
		if (a == null || b == null || SymbolEqualityComparer.Default.Equals(a, b))
		{
			return false;
		}

		if (!IsAssignableTo(a, b, compilation))
		{
			return IsNumeric(a) && IsNumeric(b)
				&& TryGetTypeCode(a.SpecialType, out var from)
				&& TryGetTypeCode(b.SpecialType, out var to)
				&& Widens(from, to);
		}

		return true;
	}

	private static bool IsAssignableTo(ITypeSymbol a, ITypeSymbol b, Compilation compilation)
	{
		if (SymbolEqualityComparer.Default.Equals(a, b) || b.SpecialType == SpecialType.System_Object)
		{
			return true;
		}

		for (var current = a.BaseType; current != null; current = current.BaseType)
		{
			if (SymbolEqualityComparer.Default.Equals(current, b))
			{
				return true;
			}
		}

		if (a.AllInterfaces.Any(x => SymbolEqualityComparer.Default.Equals(x, b)))
		{
			return true;
		}

		if (a is ITypeParameterSymbol || b is ITypeParameterSymbol)
		{
			return false;
		}

		if (compilation is CSharpCompilation csharp)
		{
			var conversion = csharp.ClassifyConversion(a, b);
			return conversion.IsImplicit
				&& !conversion.IsUserDefined
				&& (conversion.IsReference || conversion.IsBoxing || conversion.IsNullable);
		}

		return false;
	}

	private static bool IsNumeric(ITypeSymbol type)
	{
		return TryGetTypeCode(type.SpecialType, out _);
	}

	private static string KeywordFor(SpecialType type)
	{
		switch (type)
		{
			case SpecialType.System_Char: return "char";
			case SpecialType.System_SByte: return "sbyte";
			case SpecialType.System_Byte: return "byte";
			case SpecialType.System_Int16: return "short";
			case SpecialType.System_UInt16: return "ushort";
			case SpecialType.System_Int32: return "int";
			case SpecialType.System_UInt32: return "uint";
			case SpecialType.System_Int64: return "long";
			case SpecialType.System_UInt64: return "ulong";
			case SpecialType.System_Single: return "float";
			case SpecialType.System_Double: return "double";
			default: return null;
		}
	}

	private static bool TryGetTypeCode(SpecialType type, out int code)
	{
		switch (type)
		{
			case SpecialType.System_Char: code = 4; return true;
			case SpecialType.System_SByte: code = 5; return true;
			case SpecialType.System_Byte: code = 6; return true;
			case SpecialType.System_Int16: code = 7; return true;
			case SpecialType.System_UInt16: code = 8; return true;
			case SpecialType.System_Int32: code = 9; return true;
			case SpecialType.System_UInt32: code = 10; return true;
			case SpecialType.System_Int64: code = 11; return true;
			case SpecialType.System_UInt64: code = 12; return true;
			case SpecialType.System_Single: code = 13; return true;
			case SpecialType.System_Double: code = 14; return true;
			default: code = 0; return false;
		}
	}

	private static void AppendConstraints(StringBuilder source, ITypeParameterSymbol parameter, Dictionary<ITypeParameterSymbol, string> renames)
	{
		var constraints = new List<string>();
		if (parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("unmanaged");
		}
		else if (parameter.HasValueTypeConstraint)
		{
			constraints.Add("struct");
		}
		else if (parameter.HasReferenceTypeConstraint)
		{
			constraints.Add("class");
		}

		if (parameter.HasNotNullConstraint && !parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("notnull");
		}

		foreach (var type in parameter.ConstraintTypes)
		{
			constraints.Add(TypeName(type, renames));
		}

		if (parameter.HasConstructorConstraint && !parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("new()");
		}

		if (constraints.Count > 0)
		{
			var name = renames != null && renames.TryGetValue(parameter, out var mapped) ? mapped : parameter.Name;
			source.Append("\t\t\twhere ").Append(name).Append(" : ").AppendLine(string.Join(", ", constraints));
		}
	}

	private static bool Widens(int from, int to)
	{
		switch (to)
		{
			case 7: return from == 5 || from == 6;
			case 8: return from == 4 || from == 6;
			case 4: return from == 6 || from == 8;
			case 9: return (uint)(from - 4) <= 4u;
			case 10: return from == 4 || from == 6 || from == 8;
			case 11: return (uint)(from - 4) <= 6u;
			case 12: return from == 4 || from == 6 || from == 8 || from == 10;
			case 13: return (uint)(from - 4) <= 8u;
			case 14: return (uint)(from - 4) <= 9u;
			default: return false;
		}
	}

	private static string SafeName(INamedTypeSymbol type, HashSet<string> used)
	{
		var name = new StringBuilder("S_");
		foreach (var character in type.ToDisplayString(FullyQualified))
		{
			name.Append(char.IsLetterOrDigit(character) ? character : '_');
		}

		var value = name.ToString();
		var suffix = 1;
		while (!used.Add(value))
		{
			value = name + "_" + suffix++;
		}

		return value;
	}

	private static string Escape(string value)
	{
		return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	private static string EscapeIdentifier(string value)
	{
		return SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None ? value : "@" + value;
	}

	private static void CollectTypes(INamespaceOrTypeSymbol symbol, List<INamedTypeSymbol> output)
	{
		foreach (var member in symbol.GetMembers())
		{
			if (member is INamespaceSymbol ns)
			{
				CollectTypes(ns, output);
			}
			else if (member is INamedTypeSymbol type)
			{
				output.Add(type);
				CollectTypes(type, output);
			}
		}
	}

	private static bool IsObsoleteError(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.ContainingType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				if (attribute.AttributeClass?.ToDisplayString() != "System.ObsoleteAttribute")
				{
					continue;
				}

				if (attribute.ConstructorArguments.Length == 2
				    && attribute.ConstructorArguments[1].Value is bool isError
				    && isError)
				{
					return true;
				}
			}
		}

		return false;
	}

	private static int GetExecutionOrder(INamedTypeSymbol type, INamedTypeSymbol attributeType)
	{
		if (attributeType == null)
		{
			return 0;
		}

		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType)
				    && attribute.ConstructorArguments.Length == 1
				    && attribute.ConstructorArguments[0].Value is int order)
				{
					return order;
				}
			}
		}

		return 0;
	}

	private static bool HasDisallowMultiple(INamedTypeSymbol type, INamedTypeSymbol attributeType)
	{
		return attributeType != null
			&& type.GetAttributes().Any(x => SymbolEqualityComparer.Default.Equals(x.AttributeClass, attributeType));
	}

	private static List<ITypeSymbol> GetRequiredComponents(INamedTypeSymbol type, INamedTypeSymbol attributeType)
	{
		var required = new List<ITypeSymbol>();
		if (attributeType == null)
		{
			return required;
		}

		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
				{
					continue;
				}

				foreach (var argument in attribute.ConstructorArguments)
				{
					if (argument.Kind == TypedConstantKind.Type && argument.Value is ITypeSymbol component)
					{
						required.Add(component);
					}
				}
			}
		}

		return required;
	}

	private static bool HasUnsupportedRequiredComponents(INamedTypeSymbol type, INamedTypeSymbol attributeType, Compilation compilation)
	{
		return GetRequiredComponents(type, attributeType).Any(x => !IsAccessible(x, compilation));
	}

	private static bool IsFileLocal(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsFileLocal)
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsAccessible(ITypeSymbol type, Compilation compilation)
	{
		switch (type)
		{
			case ITypeParameterSymbol _:
				return false;
			case IArrayTypeSymbol array:
				return IsAccessible(array.ElementType, compilation);
			case IPointerTypeSymbol _:
			case IFunctionPointerTypeSymbol _:
				return false;
			case INamedTypeSymbol named:
				if (named.TypeKind == TypeKind.Error || named.IsRefLikeType)
				{
					return false;
				}

				if (!compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
				{
					return false;
				}

				return named.TypeArguments.All(x => IsAccessible(x, compilation));
			default:
				return true;
		}
	}

	private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol baseType)
	{
		for (var current = type?.BaseType; current != null; current = current.BaseType)
		{
			if (SymbolEqualityComparer.Default.Equals(current, baseType))
			{
				return true;
			}
		}

		return false;
	}

	[Flags]
	private enum ScriptMessages : uint
	{
		None = 0,
		Awake = 1,
		OnEnable = 2,
		Start = 4,
		StartRoutine = 8,
		FixedUpdate = 0x10,
		Update = 0x20,
		LateUpdate = 0x40,
		OnDisable = 0x80,
		OnDestroy = 0x100,
		OnApplicationQuit = 0x200,
		OnBeforeTransformParentChanged = 0x400,
		OnTransformParentChanged = 0x800,
		OnTransformChildrenChanged = 0x1000,
		OnCollisionEnter = 0x2000,
		OnCollisionStay = 0x4000,
		OnCollisionExit = 0x8000,
		OnTriggerEnter = 0x10000,
		OnTriggerStay = 0x20000,
		OnTriggerExit = 0x40000,
		OnJointBreak = 0x80000,
		OnApplicationFocus = 0x100000,
		OnBecameVisible = 0x200000,
		OnBecameInvisible = 0x400000,
		OnAnimatorMove = 0x800000
	}
}
