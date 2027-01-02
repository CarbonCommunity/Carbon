namespace Carbon;

/// <summary>
/// What a live message is made of: how much was sent so far (uint32), then records until its end, each with one of these as its first byte.
/// The panel knows the numbers, so only add at the end.
/// </summary>
internal enum LiveRecord : byte
{
	/// <summary>Everything known so far is void. The first one there is.</summary>
	Start,
	/// <summary>There is no live map: byte <see cref="LiveRefusal"/>.</summary>
	Refused,
	/// <summary>A prefab that others are about to name: uint32 ID, text path, byte <see cref="LiveKind"/>, vector3 center and size of its box.</summary>
	Look,
	/// <summary>An item that others are about to name: int32 ID, text short name.</summary>
	Item,
	/// <summary>All there is in a cell comes now: uint32 cell.</summary>
	CellStart,
	/// <summary>Everything in the cell that didn't come since <see cref="CellStart"/> is gone: uint32 cell.</summary>
	CellDone,
	/// <summary>The camera left the cell behind, with everything in it: uint32 cell.</summary>
	CellGone,
	/// <summary>
	/// An entity that is new or changed: uint64 ID, uint32 cell, uint32 look of its prefab, uint32 look of what is shown, byte <see cref="LiveBits"/>,
	/// uint32 flags of the game, vector3 position, rotation. Then what the bits say, in their order.
	/// </summary>
	Entity,
	/// <summary>uint64 ID, vector3 position, rotation.</summary>
	Moved,
	/// <summary>A player or NPC: uint64 ID, then as in <see cref="LiveBits.IsPerson"/> from the pose on, with the position first.</summary>
	Walked,
	/// <summary>uint64 ID, byte <see cref="LiveEnd"/>.</summary>
	Gone,
	/// <summary>
	/// Something to see or hear for a moment: uint32 look, byte type of the game, uint64 ID of the entity it's on or 0, vector3 position,
	/// vector3 normal or the velocity of a bullet, float scale, int32 number.
	/// </summary>
	Effect,
	/// <summary>What all of this takes of the server's frames: float ms in one on average, float ms in the longest, byte how many watch.</summary>
	Cost,
	/// <summary>
	/// An animal does something other than going somewhere, like a bite or a howl: uint64 ID, uint32 the animation by the hash the game sends to
	/// players, or 0 when it's interrupted.
	/// </summary>
	Acted,
	/// <summary>The <see cref="Entity"/> right after this one has a skin: uint64 its number. It comes with the entity every time, so without it there is none.</summary>
	Skin,
	/// <summary>
	/// What a player says: uint64 ID of the player, uint16 length, and that many bytes the way Steam packed them on their computer.
	/// Only for panels that asked for it, see <see cref="LiveView.MayHear"/>.
	/// </summary>
	Voice
}

[Flags]
internal enum LiveBits : byte
{
	None,
	/// <summary>Moves along with another entity: uint64 ID, vector3 position, rotation. These two are relative to it.</summary>
	HasParent = 1,
	/// <summary>float size.</summary>
	HasScale = 2,
	/// <summary>
	/// A player or NPC: pose (uint32 flags of the game's ModelState, int16 yaw, int16 pitch in hundredths of a degree), text name,
	/// uint64 Steam ID or 0, int32 item in the hands or 0, byte count and int32 items of the clothes.
	/// </summary>
	IsPerson = 4,
	IsDead = 8,
	IsWounded = 16,
	/// <summary>
	/// A building block with more to it than its skin: uint64 the conditional models of that skin it has now, one bit for each in the order of
	/// the prefab, uint32 number of its color or 0.
	/// </summary>
	IsBlock = 32,
	/// <summary>uint64 skin and float rotation in degrees, for the soft side of a building block and then for its hard one.</summary>
	HasWallpaper = 64,
	/// <summary>
	/// A vehicle that lost some of its health, which is what the game has it smoke and burn by: byte how much is left with 255 for all of it, then
	/// byte count and the same for each of its weak spots. Only the patrol helicopter has any.
	/// </summary>
	IsDamaged = 128
}

/// <summary>How an entity ended for the camera.</summary>
internal enum LiveEnd : byte
{
	/// <summary>It went somewhere the camera doesn't see.</summary>
	Left,
	Removed,
	Destroyed
}

internal enum LiveRefusal : byte
{
	TurnedOff,
	Full,
	Broken
}
