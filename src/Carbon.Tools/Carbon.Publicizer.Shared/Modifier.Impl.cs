using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Carbon.Publicizer;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Carbon.Components;

public partial class Modifier
{
	public static ModifierBank Active = [];

	private static ModuleDefinition _protobuf;
	private static ModuleDefinition _protobufCore;

	internal static void CollectAll(string directory)
	{
		if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
		{
			return;
		}

		Active.Clear();
		ReleaseLibraries();

		var files = Directory.GetFiles(directory);
		for (int i = 0; i < files.Length; i++)
		{
			var file = files[i];
			try
			{
				Active.AddRange(Read(file));
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed reading modifier file {System.IO.Path.GetFileName(file)} ({ex.Message})\n{ex.StackTrace}");
			}
		}

		if (Active.Count > 0)
		{
			var invalidModifiers = 0;
			var invalidMembers = 0;
			for (int i = 0; i < Active.Count; i++)
			{
				var modifier = Active[i];
				if (!modifier.Validate())
				{
					invalidModifiers++;
					Active.RemoveAt(i);
					i--;
					continue;
				}

				invalidMembers += modifier.GetInvalidMembers();
				modifier.ClearInvalidMembers();
			}
		}
	}

	internal static void ReleaseLibraries()
	{
		_protobuf = null;
		_protobufCore = null;
	}

	internal static void ApplyModifiers(string assemblyFileName, AssemblyDefinition assembly, ref int modifiers, ref int members)
	{
		var name = System.IO.Path.GetFileNameWithoutExtension(assemblyFileName);
		for (int i = 0; i < Active.Count; i++)
		{
			var modifier = Active[i];
			if (!modifier.Assembly.Equals(name, StringComparison.CurrentCultureIgnoreCase))
			{
				continue;
			}

			ApplySavedModifiersImpl(assembly, modifier, ref modifiers, ref members);
			ApplyModifiersImpl(assembly, modifier, null, ref modifiers, ref members);
		}
	}

	private static void ApplyModifiersImpl(AssemblyDefinition assembly, Modifier modifier, TypeDefinition type, ref int modifiers, ref int members)
	{
		try
		{
			var saveType = type != null;
			type ??= GetTypeDefinition(assembly, modifier.Name);

			if (type == null)
			{
				Console.WriteLine($" Couldn't find type for modifier: {modifier.Name} [{modifier.Assembly}]");
				return;
			}

			modifiers++;
			for (int i = 0; i < modifier.Fields.Count; i++)
			{
				var field = modifier.Fields[i];
				if ((saveType && !field.ShouldSave) || (!saveType && field.ShouldSave))
				{
					continue;
				}

				var fieldType = GetTypeReference(assembly, field.Type);

				if (fieldType == null)
				{
					Console.WriteLine($" Couldn't find field type for modifier: {field.Name} in {modifier.Name} [{modifier.Assembly}]");
					continue;
				}

				if (type.Fields.FirstOrDefault(x => x.Name.Equals(field.Name)) != null || type.Properties.FirstOrDefault(x => x.Name.Equals(field.Name)) != null)
				{
					Console.WriteLine($" Couldn't create field for modifier: {field.Name} in {modifier.Name} [{modifier.Assembly}] as a member with the same name already exists");
					continue;
				}

				var newField = new FieldDefinition(field.Name, saveType ? Mono.Cecil.FieldAttributes.Public : Mono.Cecil.FieldAttributes.NotSerialized, assembly.MainModule.ImportReference(fieldType))
					{
						IsStatic = !saveType && field.IsStatic, Constant = field.DefaultValue
					};
				type.Fields.Add(newField);
				members++;
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($" Failed applying modifier: {modifier.Name} [{modifier.Assembly}] ({ex.Message})\n{ex.StackTrace}");
		}
	}

	private static string PascalToCamel(string text)
	{
		if (string.IsNullOrEmpty(text) || char.IsLower(text[0]))
			return text;

		return char.ToLowerInvariant(text[0]) + text.Substring(1);
	}

	private static uint ManifestHash(string str)
	{
		return string.IsNullOrEmpty(str) ? 0 : BitConverter.ToUInt32(MD5.Create().ComputeHash(Encoding.UTF8.GetBytes(str)), 0);
	}

	private static void ApplySavedModifiersImpl(AssemblyDefinition assembly, Modifier modifier, ref int modifiers, ref int members)
	{
		if (!modifier.HasSavedFields())
		{
			return;
		}

		try
		{
			var type = GetTypeDefinition(assembly, modifier.Name);

			if (type == null)
			{
				return;
			}

			var module = assembly.MainModule;
			var storeModifiers = Patch.common.MainModule.GetType("Carbon.Components", "StoredModifiers");
			var baseDataType = storeModifiers.NestedTypes.First(t => t.Name.Equals("Data", StringComparison.Ordinal));
			var dataType = module.Types.FirstOrDefault(x =>
					x.Name.Equals(type.Name + DataType, StringComparison.CurrentCulture)) ?? new TypeDefinition(
					type.Namespace, type.Name + DataType,
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class,
					module.ImportReference(baseDataType));
			var baseNetworkable = assembly.MainModule.GetType("BaseNetworkable");
			var saveInfoType = baseNetworkable.NestedTypes.First(t => t.Name.Equals("SaveInfo", StringComparison.CurrentCulture));
			var loadInfoType = baseNetworkable.NestedTypes.First(t => t.Name.Equals("LoadInfo", StringComparison.CurrentCulture));
			if (!module.Types.Contains(dataType))
			{
				module.Types.Add(dataType);
				var carbonDataField = new FieldDefinition(PascalToCamel(type.Name + DataType), Mono.Cecil.FieldAttributes.NotSerialized, assembly.MainModule.ImportReference(dataType));
				type.Fields.Add(carbonDataField);

				_protobuf ??= ReadCarbonLibrary("protobuf-net");
				_protobufCore ??= ReadCarbonLibrary("protobuf-net.Core");
				var runtimeTypeModel = _protobuf.GetType("ProtoBuf.Meta", "RuntimeTypeModel");
				var metaType = _protobuf.GetType("ProtoBuf.Meta", "MetaType");
				var protoContract = _protobufCore.GetType("ProtoBuf", "ProtoContractAttribute");
				var implicitFields = _protobufCore.GetType("ProtoBuf", "ImplicitFields");

				// Protobuf attribute
				var protoContractAttrCtor = module.ImportReference(protoContract.Methods.First(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0));
				var attr = new CustomAttribute(protoContractAttrCtor);
				attr.Properties.Add(new Mono.Cecil.CustomAttributeNamedArgument("ImplicitFields", new Mono.Cecil.CustomAttributeArgument(module.ImportReference(implicitFields), (int)ProtoBuf.ImplicitFields.AllPublic)));
				dataType.CustomAttributes.Add(attr);

				HandleRustSave();
				HandleRustLoad();
				HandleInitializer();

				void HandleInitializer()
				{
					var defaultProperty = module.ImportReference(runtimeTypeModel.Properties.First(p => p.Name == "Default").GetMethod);
					var itemMethod = module.ImportReference(runtimeTypeModel.Properties.First(p => p.Name == "Item" && p.Parameters.Count == 1 && p.Parameters[0].ParameterType.FullName == "System.Type").GetMethod);
					var addSubTypeMethod = module.ImportReference(metaType.Methods.First(m => m.Name == "AddSubType" && m.Parameters.Count == 2
						&& m.Parameters[0].ParameterType.FullName == "System.Int32" && m.Parameters[1].ParameterType.FullName == "System.Type"));
					var initialize = new MethodDefinition("Initialize", Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
					{
						initialize.IsPublic = false;
						var il = initialize.Body.GetILProcessor();

						var systemType = new TypeReference("System", "Type", module, module.TypeSystem.CoreLibrary);
						var getTypeFromHandle = new MethodReference("GetTypeFromHandle", systemType, systemType);
						getTypeFromHandle.Parameters.Add(new ParameterDefinition(new TypeReference("System", "RuntimeTypeHandle", module, module.TypeSystem.CoreLibrary, true)));
						var importedBaseType = module.ImportReference(baseDataType);
						var importedSubType = module.ImportReference(dataType);

						// RuntimeTypeModel.Default
						il.Append(il.Create(OpCodes.Call, defaultProperty));

						// [Default][typeof(Data)]
						il.Append(il.Create(OpCodes.Ldtoken, importedBaseType));
						il.Append(il.Create(OpCodes.Call, getTypeFromHandle));
						il.Append(il.Create(OpCodes.Callvirt, itemMethod));

						// .AddSubType(100, typeof(ThisType))
						var tagId = unchecked((int)ManifestHash(dataType.FullName)) & 0x0FFFFFFF;
						il.Append(il.Create(OpCodes.Ldc_I4, tagId));
						il.Append(il.Create(OpCodes.Ldtoken, importedSubType));
						il.Append(il.Create(OpCodes.Call, getTypeFromHandle));
						il.Append(il.Create(OpCodes.Callvirt, addSubTypeMethod));
						il.Append(il.Create(OpCodes.Pop));
						il.Append(il.Create(OpCodes.Ret));

						dataType.Methods.Add(initialize);
					}

					var mainConstructor = new MethodDefinition(".ctor",
						Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig |
						Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName,
						module.TypeSystem.Void);
					{
						var mIl = mainConstructor.Body.GetILProcessor();
						mIl.Append(mIl.Create(OpCodes.Ldarg_0)); // this
						mIl.Append(mIl.Create(OpCodes.Call,
							module.ImportReference(baseDataType.Methods.First(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0))));
						mIl.Append(mIl.Create(OpCodes.Ret));
						dataType.Methods.Add(mainConstructor);
					}
				}

				void HandleRustSave()
				{
					var rustSaveMethod =
						type.Methods.FirstOrDefault(x => x.Name.Equals("Save", StringComparison.CurrentCulture)) ??
						new MethodDefinition("Save",
							Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Virtual |
							Mono.Cecil.MethodAttributes.HideBySig | Mono.Cecil.MethodAttributes.ReuseSlot,
							module.TypeSystem.Void);
					var il = rustSaveMethod.Body.GetILProcessor();

					var foundBaseType = type.BaseType.Resolve();
					var saveBaseMethod = (MethodDefinition)null;
					while (saveBaseMethod == null)
					{
						saveBaseMethod = foundBaseType.Methods.FirstOrDefault(m =>
							m.Name.Equals("Save", StringComparison.CurrentCulture) && m.Parameters.Count == 1);

						if (saveBaseMethod != null || foundBaseType.BaseType is null)
						{
							break;
						}

						foundBaseType = foundBaseType.BaseType.Resolve();
					}

					var save = module.ImportReference(saveBaseMethod);
					if (!type.Methods.Contains(rustSaveMethod))
					{
						rustSaveMethod.Parameters.Add(new Mono.Cecil.ParameterDefinition("info",
							Mono.Cecil.ParameterAttributes.None, saveInfoType));
						il.Append(il.Create(OpCodes.Ldarg_0));
						il.Append(il.Create(OpCodes.Ldarg_1));
						il.Append(il.Create(OpCodes.Call, save));
						il.Append(il.Create(OpCodes.Ret));
						type.Methods.Add(rustSaveMethod);
					}

					var instr = rustSaveMethod.Body.Instructions.IndexOf(
						rustSaveMethod.Body.Instructions.FirstOrDefault(x =>
							x.OpCode == OpCodes.Call && x.Operand == save)) + 1;
					il.Body.Instructions.Insert(instr, il.Create(OpCodes.Ldarg_0));
					il.Body.Instructions.Insert(instr + 1, il.Create(OpCodes.Ldarg_0));
					il.Body.Instructions.Insert(instr + 2,
						il.Create(OpCodes.Ldfld, module.ImportReference(carbonDataField)));
					il.Body.Instructions.Insert(instr + 3, il.Create(OpCodes.Ldarg_1));
					var carbonDataLoad = new GenericInstanceMethod(storeModifiers.Methods
						.FirstOrDefault(m => m.Name.Equals("TryUpdateData", StringComparison.CurrentCulture))
						.Resolve());
					carbonDataLoad.GenericArguments.Add(dataType);
					il.Body.Instructions.Insert(instr + 4,
						il.Create(OpCodes.Call, module.ImportReference(carbonDataLoad)));
				}

				void HandleRustLoad()
				{
					var rustLoadMethod =
						type.Methods.FirstOrDefault(x => x.Name.Equals("Load", StringComparison.CurrentCulture)) ??
						new MethodDefinition("Load", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Virtual | Mono.Cecil.MethodAttributes.HideBySig | Mono.Cecil.MethodAttributes.ReuseSlot, module.TypeSystem.Void);
					var il = rustLoadMethod.Body.GetILProcessor();
					var foundBaseType = type.BaseType.Resolve();
					var loadBaseMethod = (MethodDefinition)null;
					while (loadBaseMethod == null)
					{
						loadBaseMethod = foundBaseType.Methods.FirstOrDefault(m =>
							m.Name.Equals("Load", StringComparison.CurrentCulture) && m.Parameters.Count == 1);

						if (loadBaseMethod != null || foundBaseType.BaseType is null)
						{
							break;
						}

						foundBaseType = foundBaseType.BaseType.Resolve();
					}
					if (!type.Methods.Contains(rustLoadMethod))
					{
						rustLoadMethod.Parameters.Add(new ParameterDefinition("info",
							Mono.Cecil.ParameterAttributes.None, loadInfoType));
						il.Append(il.Create(OpCodes.Ldarg_0));
						il.Append(il.Create(OpCodes.Ldarg_1));
						il.Append(il.Create(OpCodes.Call, loadBaseMethod));
						il.Append(il.Create(OpCodes.Ret));
						type.Methods.Add(rustLoadMethod);
					}

					var instr = rustLoadMethod.Body.Instructions.IndexOf(rustLoadMethod.Body.Instructions.FirstOrDefault(x => x.OpCode == OpCodes.Call && x.Operand == loadBaseMethod)) + 1;
					il.Body.Instructions.Insert(instr, il.Create(OpCodes.Ldarg_0));
					il.Body.Instructions.Insert(instr + 1, il.Create(OpCodes.Ldarg_0));
					il.Body.Instructions.Insert(instr + 2, il.Create(OpCodes.Ldflda, carbonDataField));
					il.Body.Instructions.Insert(instr + 3, il.Create(OpCodes.Ldarg_1));
					var carbonDataLoad = new GenericInstanceMethod(storeModifiers.Methods
						.FirstOrDefault(m => m.Name.Equals("TryGetData", StringComparison.CurrentCulture)).Resolve());
					carbonDataLoad.GenericArguments.Add(dataType);
					il.Body.Instructions.Insert(instr + 4,
						il.Create(OpCodes.Call, module.ImportReference(carbonDataLoad)));
				}
			}

			ApplyModifiersImpl(assembly, modifier, dataType, ref modifiers, ref members);
		}
		catch (Exception ex)
		{
			Console.WriteLine($" Failed applying saved modifier: {modifier.Name} [{modifier.Assembly}] ({ex.Message})\n{ex.StackTrace}");
		}
	}

	private static TypeDefinition GetTypeDefinition(AssemblyDefinition assembly, string name)
	{
		var type = assembly.MainModule.GetType(name);
		if (type != null)
		{
			return type;
		}

		foreach (var nameReference in assembly.MainModule.AssemblyReferences)
		{
			try
			{
				var resolvedAsm = assembly.MainModule.AssemblyResolver.Resolve(nameReference);
				var externalType = resolvedAsm.MainModule.GetType(name);
				if (externalType != null)
				{
					return externalType;
				}
			}
			catch { }
		}

		return null;
	}

	private static TypeReference GetTypeReference(AssemblyDefinition assembly, string fullName)
	{
		if (!fullName.Contains('`') || !fullName.Contains('['))
		{
			return TryResolveSimple(assembly, fullName);
		}

		var bracketStart = fullName.IndexOf('[');
		var baseName = fullName.Substring(0, bracketStart);

		var argsString = fullName.Substring(bracketStart + 1, fullName.Length - bracketStart - 2);
		var argNames = SplitGenericArgs(argsString);

		var openType = TryResolveSimple(assembly, baseName);
		if (openType == null)
		{
			return null;
		}

		var genericInstance = new GenericInstanceType(openType);
		foreach (var arg in argNames)
		{
			var argType = GetTypeReference(assembly, arg);
			if (argType == null)
			{
				return null;
			}
			genericInstance.GenericArguments.Add(argType);
		}

		return genericInstance;
	}

	private static List<string> SplitGenericArgs(string input)
	{
		var args = new List<string>();
		var depth = 0;
		var lastSplit = 0;
		for (int i = 0; i < input.Length; i++)
		{
			switch (input[i])
			{
				case '[':
					depth++;
					break;
				case ']':
					depth--;
					break;
				case ',' when depth == 0:
					args.Add(input.Substring(lastSplit, i - lastSplit).Trim());
					lastSplit = i + 1;
					break;
			}
		}

		args.Add(input.Substring(lastSplit).Trim());
		return args;
	}

	private static TypeReference TryResolveSimple(AssemblyDefinition assembly, string name)
	{
		var builtIn = GetBuiltInType(assembly.MainModule, name);
		if (builtIn != null)
		{
			return builtIn;
		}

		var typeRef = assembly.MainModule.GetType(name, true);
		if (typeRef != null)
		{
			return typeRef;
		}

		foreach (var asmRef in assembly.MainModule.AssemblyReferences)
		{
			try
			{
				var asm = assembly.MainModule.AssemblyResolver.Resolve(asmRef);
				var found = asm.MainModule.Types.FirstOrDefault(t => t.FullName.Equals(name));
				if (found != null)
				{
					return assembly.MainModule.ImportReference(found);
				}

				var forwarded = asm.MainModule.ExportedTypes.FirstOrDefault(t => t.IsForwarder && t.FullName.Equals(name))?.Resolve();
				if (forwarded != null)
				{
					return CreateReference(assembly.MainModule, forwarded, asmRef);
				}
			}
			catch { } // Ignore
		}

		return null;
	}

	private static TypeReference GetBuiltInType(ModuleDefinition module, string name)
	{
		var types = module.TypeSystem;
		return name switch
		{
			"System.Object" => types.Object,
			"System.Void" => types.Void,
			"System.Boolean" => types.Boolean,
			"System.Char" => types.Char,
			"System.SByte" => types.SByte,
			"System.Byte" => types.Byte,
			"System.Int16" => types.Int16,
			"System.UInt16" => types.UInt16,
			"System.Int32" => types.Int32,
			"System.UInt32" => types.UInt32,
			"System.Int64" => types.Int64,
			"System.UInt64" => types.UInt64,
			"System.Single" => types.Single,
			"System.Double" => types.Double,
			"System.IntPtr" => types.IntPtr,
			"System.UIntPtr" => types.UIntPtr,
			"System.String" => types.String,
			"System.TypedReference" => types.TypedReference,
			_ => null
		};
	}

	private static TypeReference CreateReference(ModuleDefinition module, TypeDefinition type, IMetadataScope scope)
	{
		var reference = new TypeReference(type.Namespace, type.Name, module, scope, type.IsValueType);
		if (type.DeclaringType != null)
		{
			reference.DeclaringType = CreateReference(module, type.DeclaringType, scope);
		}
		foreach (var parameter in type.GenericParameters)
		{
			reference.GenericParameters.Add(new GenericParameter(parameter.Name, reference));
		}
		return reference;
	}

	private static ModuleDefinition ReadCarbonLibrary(string name)
	{
		var path = System.IO.Path.Combine(Patch.CarbonManagedDirectory ?? string.Empty, "lib", $"{name}.dll");
		if (!File.Exists(path))
		{
			throw new FileNotFoundException($"Carbon's {name} wasn't found", path);
		}
		return ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(path)));
	}
}
