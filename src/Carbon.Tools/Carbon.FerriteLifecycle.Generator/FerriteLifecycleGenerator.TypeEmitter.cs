#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static void EmitType(
		StringBuilder source,
		INamedTypeSymbol type,
		string className,
		INamedTypeSymbol monoBehaviour,
		INamedTypeSymbol? iEnumerator,
		INamedTypeSymbol? defaultExecutionOrder,
		INamedTypeSymbol? disallowMultiple,
		INamedTypeSymbol? requireComponent,
		Compilation compilation)
	{
		var typeName = TypeName(type);
		var methodTargets = new Dictionary<IMethodSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
		var levels = CollectLevels(type, monoBehaviour, methodTargets, compilation);

		var noArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		var objectArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		var floatArgument = new List<(IMethodSymbol Method, ScriptMessages Message)>();
		IMethodSymbol? startRoutine = null;
		IMethodSymbol? startVoid = null;
		IMethodSymbol? fixedUpdate = null;
		IMethodSymbol? update = null;
		IMethodSymbol? lateUpdate = null;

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
		void Use(IMethodSymbol? method)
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
			Dictionary<ITypeParameterSymbol, string>? holderRenames = null;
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

		source.Append("\t[global::System.CodeDom.Compiler.GeneratedCode(\"").Append(GeneratorName).Append("\", \"").Append(GeneratorVersion).AppendLine("\")]");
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

		IMethodSymbol? constructor = type.IsAbstract ? null : type.InstanceConstructors.FirstOrDefault(x => x.Parameters.Length == 0);
		var canCreate = constructor != null;
		var directCreate = constructor != null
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
				string? arg = item.Method.Parameters.Length == 0 ? null : "value";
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
}
