namespace Oxide.Core;

/// <summary>Oxide's version type, converts to <see cref="Carbon.VersionNumber"/>.</summary>
public struct VersionNumber
{
	public int Major;

	public int Minor;

	public int Patch;

	public VersionNumber(int major, int minor, int patch)
	{
		Major = major;
		Minor = minor;
		Patch = patch;
	}

	public static implicit operator Carbon.VersionNumber(VersionNumber value) => new(value.Major, value.Minor, value.Patch);
	public static explicit operator VersionNumber(Carbon.VersionNumber value) => new(value.Major, value.Minor, value.Patch);

	public static bool operator ==(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a == (Carbon.VersionNumber)b;

	public static bool operator !=(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a != (Carbon.VersionNumber)b;

	public static bool operator >(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a > (Carbon.VersionNumber)b;

	public static bool operator >=(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a >= (Carbon.VersionNumber)b;

	public static bool operator <(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a < (Carbon.VersionNumber)b;

	public static bool operator <=(VersionNumber a, VersionNumber b) => (Carbon.VersionNumber)a <= (Carbon.VersionNumber)b;

	public override string ToString()
	{
		return ((Carbon.VersionNumber)this).ToString();
	}

	public override bool Equals(object obj)
	{
		return obj switch
		{
			VersionNumber version => this == version,
			Carbon.VersionNumber version => this == version,
			_ => false
		};
	}

	public override int GetHashCode()
	{
		return ((Carbon.VersionNumber)this).GetHashCode();
	}
}
