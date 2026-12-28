using Newtonsoft.Json;

namespace Carbon.Components;

public static partial class WorldExtras
{
	/// <summary>What a building block is made of, with its skin, color and wallpaper. It is in the save from then on.</summary>
	private static void ApplyBlock(BuildingBlock block, EntityData options)
	{
		if (options.Device is not { Grade: >= 0 and <= 4 } device)
		{
			return;
		}

		var grade = (BuildingGrade.Enum)device.Grade;

		// For a skin it doesn't have, the game would take twigs.
		if (!ulong.TryParse(options.Skin, out var skin) || block.blockDefinition.GetGrade(grade, skin).gradeBase.type != grade)
		{
			skin = 0;
		}

		block.ChangeGradeAndSkin(grade, skin);

		if (device.Color is { } color)
		{
			block.SetColorId(color);
		}

		for (var side = 0; side < 2 && side < device.Papers?.Length; side++)
		{
			if (device.Papers[side] is { } paper && ulong.TryParse(paper.Skin, out var id))
			{
				block.SetWallpaper(id, side, paper.Rotation);
			}
		}

		block.SetHealthToMax();
	}

	public class WallpaperData
	{
		[JsonProperty("skin")] public string Skin { get; set; }

		/// <summary>Degrees.</summary>
		[JsonProperty("rotation")] public float Rotation { get; set; }
	}
}
