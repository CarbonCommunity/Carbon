using AsmResolver.DotNet.Serialized;
using AsmResolver.PE.DotNet.Metadata.Tables;
using Carbon.Base;
using Carbon.Compat.Converters;
using Carbon.Compat.Legacy.EventCompat;
using Carbon.Compat.Lib;
using HarmonyLib;
using Oxide.Compatibility;
using Oxide.Plugins;

namespace Carbon.Compat.Patches.Oxide;

/*
 *
 * Copyright (c) 2023-2024 Patrette, under the GNU v3 license rights
 * Copyright (c) 2023-2024 Carbon Community, under the GNU v3 license rights
 *
 */

public class OxideTypeRef : BaseOxidePatch
{
#if FERRITE
    private static readonly AssemblyReference SystemRuntime = new("System.Runtime", new Version(0, 0, 0, 0));
    private static readonly AssemblyReference SystemInterop = new("System.Runtime.InteropServices", new Version(0, 0, 0, 0));
    private static readonly AssemblyReference NetStandard = new("netstandard", new Version(0, 0, 0, 0));
    private static readonly Assembly RuntimeFacade = Assembly.Load(SystemRuntime.Name.Value);
    private static readonly Assembly InteropFacade = Assembly.Load(SystemInterop.Name.Value);
    private static readonly Assembly StandardFacade = Assembly.Load(NetStandard.Name.Value);
#endif

    public static List<string> PluginToBaseHookable = new()
	{
        "System.Void Oxide.Core.Libraries.Permission::RegisterPermission(System.String, Oxide.Core.Plugins.Plugin)",
        "System.Boolean Oxide.Core.Libraries.Permission::PermissionExists(System.String, Oxide.Core.Plugins.Plugin)",
        "System.Void Oxide.Core.Libraries.Lang::RegisterMessages(System.Collections.Generic.Dictionary`2<System.String, System.String>, Oxide.Core.Plugins.Plugin, System.String)",
        "System.Void Oxide.Game.Rust.Libraries.Command::RemoveConsoleCommand(System.String, Oxide.Core.Plugins.Plugin)",
        "System.Collections.Generic.Dictionary`2<System.String, System.String> Oxide.Core.Libraries.Lang::GetMessages(System.String, Oxide.Core.Plugins.Plugin)",
        "System.Void Oxide.Plugins.CSharpPlugin::LogToFile(System.String, System.String, Oxide.Core.Plugins.Plugin, System.Boolean, System.Boolean)"
    };

    public override void Apply(ModuleDefinition assembly, ReferenceImporter importer, ref BaseConverter.Context context)
    {
        foreach (MemberReference memberReference in assembly.GetImportedMemberReferences())
        {
            AssemblyReference aref = memberReference.DeclaringType.DefinitionAssembly();

            if (memberReference.Signature is FieldSignature &&
                memberReference.DeclaringType.FullName is "Oxide.Plugins.CSharpPlugin" or "Oxide.Plugins.RustPlugin" &&
                OxideHelpers.IsOxideASM(aref))
            {
                Type owner = typeof(CSharpPlugin).GetField(memberReference.Name)?.DeclaringType;

                if (owner != null)
                {
                    memberReference.Parent = importer.ImportType(owner);
                }

                continue;
            }

            if (memberReference.Signature is MethodSignature methodSignature)
            {
	            if (!OxideHelpers.IsOxideASM(aref))
	            {
		            continue;
	            }

	            string fullName = memberReference.FullName;

	            if (memberReference.DeclaringType.FullName == "Oxide.Core.Plugins.Plugin" &&
	                memberReference.Name?.Value is "AddCovalenceCommand" or "AddUniversalCommand")
	            {
		            memberReference.Parent = importer.ImportType(typeof(global::Oxide.Core.Plugins.Plugin));
		            memberReference.Name = methodSignature.ParameterTypes[0].FullName == "System.String"
			            ? nameof(global::Oxide.Core.Plugins.Plugin.AddCovalenceCommandSingle)
			            : "AddCovalenceCommand";
		            continue;
	            }

	            if (PluginToBaseHookable.Contains(memberReference.FullName))
	            {
		            for (int index = 0; index < methodSignature.ParameterTypes.Count; index++)
		            {
			            TypeSignature typeSig = methodSignature.ParameterTypes[index];

			            if (typeSig.FullName == "Oxide.Core.Plugins.Plugin" && OxideHelpers.IsOxideASM(typeSig.DefinitionAssembly()))
			            {
				            methodSignature.ParameterTypes[index] = importer.ImportTypeSignature(memberReference.Name == "LogToFile" ? typeof(global::Carbon.Plugins.Plugin) : typeof(BaseHookable));
			            }
		            }

		            continue;
	            }

	            if (methodSignature.GenericParameterCount == 1 && fullName == "!!0 Oxide.Core.Interface::Call<?>(System.String, System.Object[])")
	            {
		            memberReference.Parent = importer.ImportType(typeof(OxideCompat));
		            memberReference.Name = nameof(OxideCompat.OxideCallHookGeneric);
		            continue;
	            }
            }
        }

        foreach (TypeReference typeReference in assembly.GetImportedTypeReferences())
        {
            ProcessTypeRef(typeReference, importer);
        }

        if (assembly is not SerializedModuleDefinition module)
        {
            return;
        }

        int count = module.ReaderContext.TablesStream.GetTable<CustomAttributeRow>(TableIndex.CustomAttribute).Count;
        for (uint rid = 1; rid <= count; rid++)
        {
            try
            {
                var attr = module.LookupMember<CustomAttribute>(new MetadataToken(TableIndex.CustomAttribute, rid));
                var signature = Helpers.ReadSignature(assembly, attr);
                bool changed = false;
                for (int i = 0; i < signature?.FixedArguments.Count; i++)
                {
                    changed |= ProcessArgument(signature.FixedArguments[i]);
                }
                for (int i = 0; i < signature?.NamedArguments.Count; i++)
                {
                    var arg = signature.NamedArguments[i];
                    changed |= ProcessSignature(arg.ArgumentType);
                    changed |= ProcessArgument(arg.Argument);
                }

                if (changed)
                {
                    attr.Signature = new CustomAttributeSignature(signature.FixedArguments, signature.NamedArguments);
                }
            }
            catch { }
        }

        bool ProcessArgument(CustomAttributeArgument arg)
        {
            bool changed = false;
            for (int i = 0; i < arg.Elements.Count; i++)
            {
                var value = arg.Elements[i];
                if (value is BoxedArgument boxed)
                {
                    changed |= ProcessSignature(boxed.Type);
                    value = boxed.Value;
                }
                if (value is TypeSignature signature)
                {
                    changed |= ProcessSignature(signature);
                }
            }
            return changed;
        }

        bool ProcessSignature(TypeSignature signature)
        {
            while (signature is TypeSpecificationSignature spec)
            {
                signature = spec.BaseType;
            }

            bool changed = ProcessTypeRef(signature.GetUnderlyingTypeDefOrRef() as TypeReference, importer);
            if (signature is GenericInstanceTypeSignature generic)
            {
                for (int i = 0; i < generic.TypeArguments.Count; i++)
                {
                    changed |= ProcessSignature(generic.TypeArguments[i]);
                }
            }
            return changed;
        }
    }

    public static bool ProcessTypeRef(TypeReference type, ReferenceImporter importer)
    {
	    if (type?.Scope is not AssemblyReference aref)
	    {
		    return false;
	    }

#if FERRITE
        // The exported extension must also bind against the SDK, which does not reference System.Private.CoreLib.
        if (aref.Name == "Oxide.Common" && type.Namespace?.Value.StartsWith("System.", StringComparison.Ordinal) == true)
        {
            var name = type.FullName;
            if (RuntimeFacade.GetType(name)?.IsPublic == true)
            {
                type.Scope = SystemRuntime.ImportWith(importer);
                return true;
            }
            if (InteropFacade.GetType(name)?.IsPublic == true)
            {
                type.Scope = SystemInterop.ImportWith(importer);
                return true;
            }
        }

        // The SDK forwards fewer legacy types than the runtime does.
        if (aref.Name?.Value is "mscorlib" or "System" or "System.Core" && StandardFacade.GetType(type.FullName)?.IsPublic == true)
        {
            type.Scope = NetStandard.ImportWith(importer);
            return true;
        }
#endif

        if (!OxideHelpers.IsOxideASM(aref))
        {
	        return false;
        }

        if (type.FullName == "Oxide.Core.Event" || type.FullName.StartsWith("Oxide.Core.Event`"))
        {
	        type.Scope = (IResolutionScope)importer.ImportType(typeof(OxideEvents));
	        return true;
        }

        if (type.FullName == "Oxide.Core.Plugins.PluginEvent")
        {
	        type.Namespace = string.Empty;
        }

        if (type.Namespace.StartsWith("Newtonsoft.Json"))
        {
	        type.Scope = OxideHelpers.GetNewtonsoftScope(type, importer);
	        return true;
        }

        if (type.Namespace.StartsWith("ProtoBuf"))
        {
	        if (type.Namespace == "ProtoBuf" && type.Name == "Serializer")
		        type.Scope = CompatManager.protobuf.ImportWith(importer);
	        else
		        type.Scope = CompatManager.protobufCore.ImportWith(importer);
	        return true;
        }

        if (type.Namespace.StartsWith("WebSocketSharp"))
        {
	        if (type.Namespace == "WebSocketSharp.Net" && type.Name == "SslConfiguration")
		        type.Name = "ClientSslConfiguration";

	        type.Scope = CompatManager.wsSharp.ImportWith(importer);
	        return true;
        }

        if (type.Namespace == "Oxide.Plugins" && type.Name.EndsWith("Attribute"))
        {
	        type.Namespace = string.Empty;

	        if (type.Name == nameof(PermissionAttribute) || type.Name == nameof(GroupAttribute))
	        {
		        goto oxide;
	        }

	        goto sdk;
        }

        if (type.FullName == "Oxide.Plugins.Hash`2")
        {
	        type.Namespace = string.Empty;
	        goto oxide;
        }

        if (type.FullName == "Oxide.Core.Plugins.HookMethodAttribute")
        {
	        type.Namespace = string.Empty;
	        goto sdk;
        }

        if (type.FullName == "Oxide.Core.Plugins.PluginManager")
        {
	        type.Namespace = string.Empty;
        }

        var mapped = OxideTypeMap.Map(type.FullName);
        if (mapped != null)
        {
	        var split = mapped.LastIndexOf('.');
	        type.Namespace = mapped.Substring(0, split);
	        type.Name = mapped.Substring(split + 1);
	        type.Scope = (mapped.StartsWith("Oxide.") ? OxideHelpers.OxideAssembly : CompatManager.Common).ImportWith(importer);
	        return true;
        }

        oxide:
        type.Scope = OxideHelpers.OxideAssembly.ImportWith(importer);
        return true;

        sdk:
        type.Scope = CompatManager.SDK.ImportWith(importer);
        return true;
    }
}
