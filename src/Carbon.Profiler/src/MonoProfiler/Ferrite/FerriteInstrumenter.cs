#if FERRITE
using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Profiler;

/// <summary>
/// A profiled assembly: its methods' probe ids and what the profiler shows for it.
/// </summary>
public sealed class FerriteAssembly
{
	public Guid Mvid;
	public string Name;
	public byte[] Image;
	public ModuleHandle Handle;
	public bool IsBound;
}

/// <summary>
/// A method carrying probes.
/// </summary>
public sealed class FerriteMethod
{
	public FerriteAssembly Assembly;
	public string Name;
	public uint Token;
}

/// <summary>
/// Weaves <see cref="FerriteProbe"/> calls into every method of an assembly before it loads, standing in for
/// the method enter and leave callbacks of Mono's profiler API, which .NET doesn't have:
/// <code>
/// FerriteProbe.Enter(id);
/// var completed = false;
/// try { body, where each ret is: completed = true; leave end; }
/// finally { FerriteProbe.Exit(id, completed); }
/// end: ret
/// </code>
/// </summary>
public static class FerriteInstrumenter
{
	private static readonly List<FerriteMethod> _methods = new();
	private static readonly System.Reflection.MethodInfo _enter = typeof(FerriteProbe).GetMethod(nameof(FerriteProbe.Enter));
	private static readonly System.Reflection.MethodInfo _exit = typeof(FerriteProbe).GetMethod(nameof(FerriteProbe.Exit));

	public static FerriteMethod GetMethod(int id)
	{
		lock (_methods)
		{
			return id >= 0 && id < _methods.Count ? _methods[id] : null;
		}
	}

	/// <summary>
	/// Returns a copy of <paramref name="raw"/> with probes in its methods.
	/// </summary>
	public static byte[] Instrument(byte[] raw, string name, out FerriteAssembly assembly, out int instrumented, out int skipped)
	{
		instrumented = 0;
		skipped = 0;

		using var input = new MemoryStream(raw);
		using var module = ModuleDefinition.ReadModule(input, new ReaderParameters(ReadingMode.Immediate) { ReadSymbols = false });

		assembly = new FerriteAssembly { Mvid = module.Mvid, Name = name, Image = raw };

		var enter = module.ImportReference(_enter);
		var exit = module.ImportReference(_exit);
		var boolean = module.TypeSystem.Boolean;
		var methods = new List<FerriteMethod>();

		lock (_methods)
		{
			var nextId = _methods.Count;

			foreach (var type in module.GetTypes())
			{
				var typeName = type.FullName.Replace('/', '+');

				foreach (var method in type.Methods)
				{
					if (!CanInstrument(method))
					{
						if (method.HasBody)
						{
							skipped++;
						}

						continue;
					}

					var id = nextId + methods.Count;
					Weave(method, id, enter, exit, boolean);
					methods.Add(new FerriteMethod { Assembly = assembly, Name = $"{typeName}::{method.Name}", Token = method.MetadataToken.ToUInt32() });
					instrumented++;
				}
			}

			using var output = new MemoryStream();
			module.Write(output);

			// Ids are only handed out once the assembly was written
			_methods.AddRange(methods);
			return output.ToArray();
		}
	}

	private static bool CanInstrument(MethodDefinition method)
	{
		if (!method.HasBody || method.Body.Instructions.Count == 0)
		{
			return false;
		}

		foreach (var instruction in method.Body.Instructions)
		{
			var code = instruction.OpCode.Code;

			// localloc can't move into a protected region, jmp and tail calls can't leave one
			if (code is Code.Localloc or Code.Jmp or Code.Tail)
			{
				return false;
			}
		}

		return true;
	}

	private static void Weave(MethodDefinition method, int id, MethodReference enter, MethodReference exit, TypeReference boolean)
	{
		var body = method.Body;
		var il = body.GetILProcessor();
		body.SimplifyMacros();

		var returnType = method.ReturnType;
		while (returnType is IModifierType modifier)
		{
			returnType = modifier.ElementType;
		}

		var isVoid = returnType.MetadataType == MetadataType.Void;
		var completed = new VariableDefinition(boolean);
		body.Variables.Add(completed);

		VariableDefinition result = null;

		if (!isVoid)
		{
			result = new VariableDefinition(method.ReturnType);
			body.Variables.Add(result);
		}

		var first = body.Instructions[0];

		var handlerStart = il.Create(OpCodes.Ldc_I4, id);
		var end = isVoid ? il.Create(OpCodes.Ret) : il.Create(OpCodes.Ldloc, result);

		// Handlers open to the end of the method would otherwise cover what's appended below
		foreach (var handler in body.ExceptionHandlers)
		{
			handler.TryEnd ??= handlerStart;
			handler.HandlerEnd ??= handlerStart;
		}

		var returns = new List<Instruction>();

		foreach (var instruction in body.Instructions)
		{
			if (instruction.OpCode.Code == Code.Ret)
			{
				returns.Add(instruction);
			}
		}

		// Rewritten in place, so branches to a ret keep landing on it
		foreach (var ret in returns)
		{
			Instruction tail;

			if (isVoid)
			{
				ret.OpCode = OpCodes.Ldc_I4_1;
				ret.Operand = null;
				tail = ret;
			}
			else
			{
				ret.OpCode = OpCodes.Stloc;
				ret.Operand = result;
				tail = il.Create(OpCodes.Ldc_I4_1);
				il.InsertAfter(ret, tail);
			}

			var store = il.Create(OpCodes.Stloc, completed);
			il.InsertAfter(tail, store);
			il.InsertAfter(store, il.Create(OpCodes.Leave, end));
		}

		il.InsertBefore(first, il.Create(OpCodes.Ldc_I4, id));
		il.InsertBefore(first, il.Create(OpCodes.Call, enter));
		il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
		il.InsertBefore(first, il.Create(OpCodes.Stloc, completed));

		il.Append(handlerStart);
		il.Append(il.Create(OpCodes.Ldloc, completed));
		il.Append(il.Create(OpCodes.Call, exit));
		il.Append(il.Create(OpCodes.Endfinally));
		il.Append(end);

		if (!isVoid)
		{
			il.Append(il.Create(OpCodes.Ret));
		}

		body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
		{
			TryStart = first,
			TryEnd = handlerStart,
			HandlerStart = handlerStart,
			HandlerEnd = end
		});

		body.OptimizeMacros();
	}
}
#endif
