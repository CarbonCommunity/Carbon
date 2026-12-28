using System.Runtime.CompilerServices;

namespace Carbon.Hooks;

/// <summary>Reading the methods of a plugin takes milliseconds, so the thread that compiles it does that.</summary>
internal sealed class HookableMethod
{
	public const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	public readonly MethodInfo Method;
	public readonly HookMethodAttribute Attribute;
	public readonly ParameterInfo[] InfoParameters;
	public readonly Type[] Parameters;
	public readonly bool IsByRef;
	public readonly bool IsAsync;

	private HookableMethod(MethodInfo method)
	{
		Method = method;
		Attribute = method.GetCustomAttribute<HookMethodAttribute>();
		InfoParameters = method.GetParameters();
		Parameters = InfoParameters.Select(x => x.ParameterType).ToArray();
		IsByRef = Parameters.Any(x => x.IsByRef);
		IsAsync = method.ReturnType?.GetMethod("GetAwaiter", Type.EmptyTypes) != null ||
		          method.GetCustomAttribute<AsyncStateMachineAttribute>() != null;
	}

	public static HookableMethod[] Read(Type type, BindingFlags flags = AllInstance)
	{
		return type.GetMethods(flags).Where(x => !Generator.InternalCallHook.HasRefLikeSignature(x)).Select(x => new HookableMethod(x)).ToArray();
	}
}
