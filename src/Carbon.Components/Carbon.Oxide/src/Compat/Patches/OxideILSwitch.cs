using System.Reflection;
using Carbon.Compat.Converters;
using Carbon.Compat.Lib;
using HarmonyLib;
using Oxide.Plugins;

using ElementType = AsmResolver.PE.DotNet.Metadata.Tables.Rows.ElementType;

namespace Carbon.Compat.Patches.Oxide;

/*
 *
 * Copyright (c) 2023-2024 Patrette, under the GNU v3 license rights
 * Copyright (c) 2023-2024 Carbon Community, under the GNU v3 license rights
 *
 */

public class OxideILSwitch : BaseOxidePatch
{
    private static MethodInfo pluginLoaderMethod = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.RegisterPluginLoader));
    private static MethodInfo consoleCommand1 = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.AddConsoleCommand1));
    private static MethodInfo chatCommand1 = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.AddChatCommand1));
    private static MethodInfo getExtensionDirectory = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.GetExtensionDirectory));

    private static MethodInfo onAddedToManagerCompat = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.OnAddedToManagerCompat));
    private static MethodInfo onRemovedFromManagerCompat = AccessTools.Method(typeof(OxideCompat), nameof(OxideCompat.OnRemovedFromManagerCompat));

    private static FieldInfo rustPluginTimer = AccessTools.Field(typeof(RustPlugin), "timer");
    private static MethodInfo pluginTimersLibrary = AccessTools.PropertyGetter(typeof(PluginTimers), nameof(PluginTimers.Library));

    private static readonly Dictionary<string, string> redirects = new()
    {
        ["System.Void Oxide.Core.Libraries.Permission::GrantUserPermission(System.String, System.String, Oxide.Core.Plugins.Plugin)"] = nameof(OxideCompat.GrantUserPermission),
        ["System.Void Oxide.Core.Libraries.Permission::GrantGroupPermission(System.String, System.String, Oxide.Core.Plugins.Plugin)"] = nameof(OxideCompat.GrantGroupPermission),
        ["System.Void Oxide.Core.Libraries.Permission::RevokeUserPermission(System.String, System.String)"] = nameof(OxideCompat.RevokeUserPermission),
        ["System.Void Oxide.Core.Libraries.Permission::RevokeGroupPermission(System.String, System.String)"] = nameof(OxideCompat.RevokeGroupPermission),
        ["System.Void Oxide.Core.Libraries.Permission::AddUserGroup(System.String, System.String)"] = nameof(OxideCompat.AddUserGroup),
        ["Oxide.Core.Libraries.UserData Oxide.Core.Libraries.Permission::GetUserData(System.String)"] = nameof(OxideCompat.GetUserData),
        ["System.String Oxide.Core.Libraries.Lang::GetMessage(System.String, Oxide.Core.Plugins.Plugin, System.String)"] = nameof(OxideCompat.GetMessage1),
        ["System.Void Oxide.Game.Rust.Libraries.Command::AddChatCommand(System.String, Oxide.Core.Plugins.Plugin, System.String)"] = nameof(OxideCompat.AddChatCommand2),
        ["System.Void Oxide.Game.Rust.Libraries.Command::AddConsoleCommand(System.String, Oxide.Core.Plugins.Plugin, System.String)"] = nameof(OxideCompat.AddConsoleCommand2),
        ["System.Void Oxide.Game.Rust.Libraries.Command::RemoveChatCommand(System.String, Oxide.Core.Plugins.Plugin)"] = nameof(OxideCompat.RemoveChatCommand),
        ["System.Void Oxide.Core.Libraries.WebRequests::Enqueue(System.String, System.String, System.Action`2<System.Int32, System.String>, Oxide.Core.Plugins.Plugin, Oxide.Core.Libraries.RequestMethod, System.Collections.Generic.Dictionary`2<System.String, System.String>, System.Single, System.Net.DecompressionMethods)"] = nameof(OxideCompat.EnqueueWebRequest),
        ["System.Void Oxide.Core.Libraries.WebRequests+WebRequest::Start()"] = nameof(OxideCompat.StartWebRequest),
        ["System.Boolean Oxide.Core.Libraries.Timer+TimerInstance::DestroyToPool()"] = nameof(OxideCompat.DestroyTimer),
        ["System.Boolean Oxide.Core.Plugins.Plugin::op_Implicit(Oxide.Core.Plugins.Plugin)"] = nameof(OxideCompat.IsPluginValid),
        ["System.Boolean Oxide.Core.Plugins.Plugin::op_LogicalNot(Oxide.Core.Plugins.Plugin)"] = nameof(OxideCompat.IsPluginNull),
        ["System.Double Oxide.Core.Plugins.Plugin::get_TotalHookTime()"] = nameof(OxideCompat.GetTotalHookTime),
        ["Oxide.Core.Libraries.Plugins Oxide.Plugins.CSharpPlugin::plugins"] = nameof(OxideCompat.GetPlugins),
        ["Oxide.Core.Libraries.Covalence.Covalence Oxide.Plugins.CSharpPlugin::covalence"] = nameof(OxideCompat.GetCovalence),
        ["Oxide.Game.Rust.Libraries.Player Oxide.Plugins.RustPlugin::Player"] = nameof(OxideCompat.GetPlayer),
        ["Oxide.Game.Rust.Libraries.Server Oxide.Plugins.RustPlugin::Server"] = nameof(OxideCompat.GetServer),
        ["System.Void Oxide.Core.Plugins.Plugin::RaiseError(System.String)"] = nameof(OxideCompat.RaiseError),
    };

    private static bool IsCarbon(ITypeDescriptor type)
    {
        return OxideHelpers.IsCarbon(type);
    }

    private static bool IsPlugin(TypeSignature type)
    {
        return type.FullName == "Oxide.Core.Plugins.Plugin";
    }

    public override void Apply(ModuleDefinition assembly, ReferenceImporter importer, ref BaseConverter.Context context)
    {
        PrefabIdPatch.Apply(assembly);

        foreach (TypeDefinition type in assembly.GetAllTypes())
        {
            bool classIsRustPlugin = type.IsBaseType(OxideHelpers.IsCSharpPluginBase);
            bool classOxideExtension = type.IsBaseType(x => x.FullName == "Oxide.Core.Extensions.Extension" && IsCarbon(x));

            foreach (MethodDefinition method in type.Methods)
            {
                bool isRustPluginInstance = !method.IsStatic && classIsRustPlugin;

                if (method.MethodBody is not CilMethodBody body)
                {
	                continue;
                }

                for (int index = 0; index < body.Instructions.Count; index++)
                {
                    CilInstruction CIL = body.Instructions[index];

                    if (CIL.Operand is MemberReference rref &&
                        rref.Parent is TypeReference rtw &&
                        IsCarbon(rtw) &&
                        (rref.Signature is not FieldSignature || CIL.OpCode == CilOpCodes.Ldfld) &&
                        redirects.TryGetValue(rref.FullName, out string redirect))
                    {
                        if (CIL.OpCode == CilOpCodes.Callvirt || CIL.OpCode == CilOpCodes.Ldfld)
                        {
                            CIL.OpCode = CilOpCodes.Call;
                        }
                        CIL.Operand = importer.ImportMethod(AccessTools.Method(typeof(OxideCompat), redirect));
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MemberReference aref &&
                        aref.Name == "RegisterPluginLoader" &&
                        aref.Parent is TypeReference atw &&
                        IsCarbon(atw))
                    {
                        CIL.OpCode = CilOpCodes.Call;
                        CIL.Operand = importer.ImportMethod(pluginLoaderMethod);
                        body.Instructions.Insert(index++, new CilInstruction(!method.IsStatic && classOxideExtension ? CilOpCodes.Ldarg_0 : CilOpCodes.Ldnull));
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MemberReference bref &&
                        bref.Name == "AddConsoleCommand" &&
                        bref.Parent is TypeReference btw &&
                        btw.FullName == "Oxide.Game.Rust.Libraries.Command" &&
                        bref.Signature is MethodSignature asig &&
                        asig.ParameterTypes.Count == 3 &&
                        asig.ParameterTypes[0].ElementType == ElementType.String &&
                        IsPlugin(asig.ParameterTypes[1]) &&
                        asig.ParameterTypes[2].FullName == "System.Func`2<ConsoleSystem+Arg, System.Boolean>" &&
                        IsCarbon(btw))
                    {
                        CIL.OpCode = CilOpCodes.Call;
                        CIL.Operand = importer.ImportMethod(consoleCommand1);
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MemberReference cref &&
                        cref.Name == "AddChatCommand" &&
                        cref.Parent is TypeReference ctw &&
                        ctw.FullName == "Oxide.Game.Rust.Libraries.Command" &&
                        cref.Signature is MethodSignature bsig &&
                        bsig.ParameterTypes.Count == 3 &&
                        bsig.ParameterTypes[0].ElementType == ElementType.String &&
                        IsPlugin(bsig.ParameterTypes[1]) &&
                        IsCarbon(ctw))
                    {
                        switch (bsig.ParameterTypes[2].FullName)
                        {
                            case "System.Action`3<BasePlayer, System.String, System.String[]>":
                                CIL.Operand = importer.ImportMethod(chatCommand1);
                                goto cend;
                            default:
                                continue;
                        }
                        cend:
                        CIL.OpCode = CilOpCodes.Call;
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MemberReference dref &&
                        dref.Name == "RegisterLibrary" &&
                        dref.Parent is TypeReference dtw &&
                        dtw.FullName == "Oxide.Core.Extensions.ExtensionManager" &&
                        IsCarbon(dtw))
                    {
                        CIL.OpCode = CilOpCodes.Pop;
                        CIL.Operand = null;
                        body.Instructions.InsertRange(index, new CilInstruction[]
                        {
                            new CilInstruction(CilOpCodes.Pop),
                            new CilInstruction(CilOpCodes.Pop)
                        });
                        index+=2;
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MemberReference eref &&
                        eref.Name == "get_ExtensionDirectory" &&
                        eref.Parent is TypeReference etw &&
                        etw.FullName == "Oxide.Core.OxideMod" &&
                        IsCarbon(etw))
                    {
                        CIL.OpCode = CilOpCodes.Call;
                        CIL.Operand = importer.ImportMethod(getExtensionDirectory);
                        continue;
                    }

                    if (isRustPluginInstance && CIL.OpCode == CilOpCodes.Callvirt &&
                        CIL.Operand is MethodSpecification gspec &&
                        gspec.Method is MemberReference gref &&
                        gref.Parent is TypeReference gtw &&
                        gref.Name == "GetLibrary" &&
                        gtw.FullName == "Oxide.Core.OxideMod" &&
                        gspec.Signature.TypeArguments.Count == 1 &&
                        gspec.Signature.TypeArguments[0].FullName is "Oxide.Core.Libraries.Timer" &&
                        IsCarbon(gtw))
                    {
                        CIL.OpCode = CilOpCodes.Pop;
                        CIL.Operand = null;
                        body.Instructions.InsertRange(++index, new CilInstruction[]
                        {
                            new CilInstruction(CilOpCodes.Pop),
                            new CilInstruction(CilOpCodes.Ldarg_0),
                            new CilInstruction(CilOpCodes.Ldfld, importer.ImportField(rustPluginTimer)),
                            new CilInstruction(CilOpCodes.Callvirt, importer.ImportMethod(pluginTimersLibrary))
                        });
                        continue;
                    }

                    if (CIL.OpCode == CilOpCodes.Ldfld &&
                        CIL.Operand is MemberReference href &&
                        href.Signature is FieldSignature hsig &&
                        href.Parent is TypeReference htw &&
                        htw.FullName == "Oxide.Core.Plugins.Plugin" &&
                        hsig.FieldType.FullName == "Oxide.Core.Plugins.PluginManagerEvent" &&
                        IsCarbon(htw))
                    {
                        switch (href.Name.ToString())
                        {
                            case "OnAddedToManager":
                                CIL.Operand = importer.ImportMethod(onAddedToManagerCompat);
                                goto cend;
                            case "OnRemovedFromManager":
                                CIL.Operand = importer.ImportMethod(onRemovedFromManagerCompat);
                                goto cend;
                            default:
                                continue;
                        }
                        cend:
                        CIL.OpCode = CilOpCodes.Call;
                        continue;
                    }
                }
            }
        }
    }
}
