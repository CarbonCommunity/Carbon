#if FERRITE
namespace System.Runtime.CompilerServices2;

// Oxide's marker must not activate the CLR's inline array layout.
[AttributeUsage(AttributeTargets.Struct)]
[Diagnostics.Conditional("MULTI_TARGETING_SUPPORT_ATTRIBUTES")]
public sealed class InlineArrayAttribute(int length) : Attribute
{
    public int Length { get; } = length;
}
#endif
