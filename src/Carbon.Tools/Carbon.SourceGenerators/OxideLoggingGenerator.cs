using System.Text;
using Microsoft.CodeAnalysis;

namespace Carbon.SourceGenerators;

[Generator]
public sealed class OxideLoggingGenerator : IIncrementalGenerator
{
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		context.RegisterSourceOutput(context.CompilationProvider.Select(static (c, _) => c.AssemblyName), static (output, name) =>
		{
			if (name != "Carbon.Oxide")
				return;

			Emit(output, "Oxide.Core", "OxideMod", "LogInfo", "LogWarning", "LogError");
			Emit(output, "Oxide.Plugins", "CSharpPlugin", "Puts", "PrintWarning", "PrintError");
			Emit(output, "Oxide.Plugins", "CovalencePlugin", "Log", "LogWarning", "LogError");
			Emit(output, "Oxide.Core.Logging", "Logger", "Write");
		});
	}

	private static void Emit(SourceProductionContext output, string ns, string type, params string[] methods)
	{
		// Carbon.Compat can bring its own copy of the attribute
		var source = new StringBuilder($"#pragma warning disable CS0436\nnamespace {ns};\npublic partial class {type}\n{{\n");
		var (modifiers, logType, logTypeArg) = type == "Logger" ? ("virtual ", "LogType type, ", "type, ") : ("", "", "");
		foreach (var method in methods)
		{
			if (type is "CSharpPlugin" or "CovalencePlugin")
			{
				source.AppendLine($"public void {method}(string value) => base.{method}(value);");
				var modifier = method is "Puts" or "PrintWarning" ? "new " : "";
				source.AppendLine($"public {modifier}void {method}(string format, params object[] args) => base.{method}(format, args);");
			}

			for (int count = 1; count <= 8; count++)
			{
				var indices = Enumerable.Range(1, count);
				var types = string.Join(", ", indices.Select(i => $"T{i}"));
				var parameters = string.Join(", ", indices.Select(i => $"T{i} arg{i}"));
				var args = string.Join(", ", indices.Select(i => $"arg{i}"));
				// Existing source calls should keep binding to the non-generic overloads.
				source.AppendLine("[System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]");
				source.AppendLine($"public {modifiers}void {method}<{types}>({logType}string format, {parameters}) => {method}({logTypeArg}Cysharp.Text.ZString.Format(format, {args}));");
			}
		}

		output.AddSource($"{type}.Logging.g.cs", source.AppendLine("}").ToString());
	}
}
