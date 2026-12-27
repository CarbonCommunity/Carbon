namespace Oxide.Core.Plugins;

/// <summary>Oxide's name for <see cref="global::HookMethodAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Method)]
public class HookMethodAttribute : global::HookMethodAttribute
{
	public HookMethodAttribute() { }
	public HookMethodAttribute(string name) : base(name) { }
}
