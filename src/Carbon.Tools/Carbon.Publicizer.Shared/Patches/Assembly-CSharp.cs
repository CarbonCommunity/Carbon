using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Carbon.Publicizer;

#pragma warning disable

public class AssemblyCSharp() : Patch(RustManagedDirectory, "Assembly-CSharp.dll")
{
	public override bool Execute()
	{
		if (!base.Execute()) return false;

		try
		{
			InjectBootstrap();
			InjectPackageFields();
		}
		catch (Exception ex)
		{
			Console.WriteLine(ex);
			return false;
		}

		return true;
	}

	private void InjectBootstrap()
	{
		if (bootstrap == null)
		{
			return;
		}

		var type1 = bootstrap.MainModule.GetType("Carbon", "Bootstrap") ?? throw new Exception("Unable to get a type for 'Carbon.Bootstrap'");
		var method1 = type1.Methods.Single(x => x.Name == "Initialize") ?? throw new Exception("Unable to get a method definition for 'Tier0'");
		var type2 = assembly.MainModule.GetType("Bootstrap") ?? throw new Exception("Unable to get a type for 'Bootstrap'");
		var method2 = type2.Methods.Single(x => x.Name == "Init_Tier0") ?? throw new Exception("Unable to get a method definition for 'Init_Tier0'");

		if (method2.Body.Instructions.Any(x => x.OpCode == OpCodes.Call && x.Operand.ToString().Contains("Carbon.Bootstrap::Initialize")))
		{
			return;
		}

		if (IsFerrite)
		{
			InjectGuardedBootstrap(type2, method2, method1);
			return;
		}

		var processor = method2.Body.GetILProcessor();
		var instruction = processor.Create( OpCodes.Call, assembly.MainModule.ImportReference(method1));

		method2.Body.Instructions[method2.Body.Instructions.Count - 1] = instruction;
		method2.Body.Instructions.Insert(method2.Body.Instructions.Count, processor.Create(OpCodes.Ret));
		method2.Body.OptimizeMacros();
	}

	// On disk this outlives Carbon: if it can't load, the error is logged and Rust boots without it
	private void InjectGuardedBootstrap(TypeDefinition type, MethodDefinition tier0, MethodDefinition initialize)
	{
		var module = assembly.MainModule;
		if (type.Methods.Any(x => x.Name == "CarbonInitialize"))
		{
			return;
		}

		var helper = new MethodDefinition("CarbonInitialize", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Void)
		{
			ImplAttributes = MethodImplAttributes.NoInlining
		};
		helper.Body.Instructions.Add(Instruction.Create(OpCodes.Call, module.ImportReference(initialize)));
		helper.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		type.Methods.Add(helper);

		var instructions = tier0.Body.Instructions;
		var tryStart = instructions[instructions.Count - 1];
		var end = Instruction.Create(OpCodes.Ret);
		var handlerStart = Instruction.Create(OpCodes.Call, module.ImportReference(typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(object)])));

		tryStart.OpCode = OpCodes.Call;
		tryStart.Operand = helper;
		instructions.Add(Instruction.Create(OpCodes.Leave, end));
		instructions.Add(handlerStart);
		instructions.Add(Instruction.Create(OpCodes.Leave, end));
		instructions.Add(end);

		tier0.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
		{
			TryStart = tryStart,
			TryEnd = handlerStart,
			HandlerStart = handlerStart,
			HandlerEnd = end,
			CatchType = new TypeReference("System", "Exception", module, module.TypeSystem.CoreLibrary)
		});
	}

	/// <summary>Adds the fields declared by packages through [InjectField].</summary>
	private void InjectPackageFields()
	{
		foreach (var (targetType, fieldName, fieldType) in InjectedFields)
		{
			try
			{
				var type = assembly.MainModule.GetType(targetType) ?? throw new Exception($"Unable to get a type for '{targetType}'");

				if (type.Fields.Any(x => x.Name == fieldName))
				{
					continue;
				}

				type.Fields.Add(new FieldDefinition(fieldName, Mono.Cecil.FieldAttributes.Public | Mono.Cecil.FieldAttributes.NotSerialized, assembly.MainModule.ImportReference(fieldType)));
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed injecting field '{targetType}.{fieldName}': {ex.Message}");
			}
		}
	}
}
