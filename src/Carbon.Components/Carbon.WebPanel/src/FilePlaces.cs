namespace Carbon;

/// <summary>The folders Carbon works with. The panel knows them by these numbers, so new ones go to the end.</summary>
internal enum CarbonFolders
{
	Root,
	Settings,
	Plugins,
	Configs,
	Data,
	Modifiers,
	Modules,
	Extensions,
	Lang,
	Logs,
	Profiles,
	HarmonyMods
}

/// <summary>
/// Where the panel finds files. It starts at the folder Rust runs in. Switches like -carbon.rootdir and -carbon.scriptdir can put Carbon's folders
/// anywhere else on the machine, and those are starts of their own.
/// <para>A path from the server's folder is relative. One from another start is the whole path on the machine. Both have slashes.</para>
/// </summary>
internal sealed class FilePlaces
{
	/// <summary>A folder everything in it can be reached from.</summary>
	internal readonly struct Start(string folder, string path)
	{
		public readonly string Folder = folder;
		public readonly string Path = path;
	}

	/// <summary>Where one of Carbon's folders is. <c>IsStart</c> when it isn't inside of another start.</summary>
	internal readonly struct Place(CarbonFolders kind, string folder, string path, bool isStart)
	{
		public readonly CarbonFolders Kind = kind;
		public readonly string Folder = folder;
		public readonly string Path = path;
		public readonly bool IsStart = isStart;
	}

	private readonly List<Start> starts = [];

	public Place[] Places { get; }

	public FilePlaces(string serverFolder, IEnumerable<(CarbonFolders kind, string folder)> folders)
	{
		starts.Add(new(PathEx.NormalizePath(serverFolder), string.Empty));
		var places = new List<Place>();
		// The outer ones first, so those inside of them are found there.
		foreach (var (kind, given) in folders.OrderBy(x => PathEx.NormalizePath(x.folder).Length).ThenBy(x => x.kind))
		{
			var folder = PathEx.NormalizePath(given);
			// Never the whole disk, only because Carbon's folder is at the top of it.
			if (folder.Length == 0 || folder.Length <= Path.GetPathRoot(folder).Length || !Directory.Exists(folder))
			{
				continue;
			}
			var path = FindPath(folder);
			if (path == null)
			{
				path = WithSlashes(folder);
				starts.Add(new(folder, path));
			}
			places.Add(new(kind, folder, path, path.Length > 0 && starts.Any(x => x.Path == path)));
		}
		Places = [.. places.OrderBy(x => x.Kind)];
	}

	/// <summary>The start a path from the panel belongs to, and the names from there on. Those still have to be looked up one by one.</summary>
	public Start FindStart(string path, out string[] names)
	{
		var start = starts.Where(x => x.Path.Length > 0 && (path == x.Path || path.StartsWith($"{x.Path}/", StringComparison.Ordinal)))
			.OrderByDescending(x => x.Path.Length).DefaultIfEmpty(starts[0]).First();
		var rest = start.Path.Length == 0 ? path : path.Substring(Math.Min(path.Length, start.Path.Length + 1));
		names = rest.Length == 0 ? [] : rest.Split('/');
		return start;
	}

	/// <summary>The path the panel knows a file on the machine by. One that is outside of everything stays as it is.</summary>
	public string GetPath(string file)
	{
		file = PathEx.NormalizePath(file);
		return FindStartAbove(file) is { } start ? Join(start.Path, WithSlashes(RestOf(file, start.Folder))) : WithSlashes(file);
	}

	/// <summary>Whether Carbon or the server would miss this folder: it is one of theirs, or has one in it.</summary>
	public bool IsNeeded(string folder)
	{
		return starts.Any(x => IsInside(x.Folder, folder)) || Places.Any(x => IsInside(x.Folder, folder));
	}

	/// <summary>Null when no start leads there, or only through a link: those aren't followed.</summary>
	private string FindPath(string folder)
	{
		if (FindStartAbove(folder) is not { } start)
		{
			return null;
		}
		var current = new DirectoryInfo(start.Folder);
		var path = start.Path;
		foreach (var name in RestOf(folder, start.Folder).Split([Path.DirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
		{
			DirectoryInfo next;
			try
			{
				// Switches can be written in other capitals than the folder.
				var fitting = current.EnumerateDirectories().Where(x => PathEx.Equals(x.Name, name)).ToArray();
				next = fitting.FirstOrDefault(x => x.Name == name) ?? fitting.FirstOrDefault();
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}
			if (next == null || (next.Attributes & FileAttributes.ReparsePoint) != 0)
			{
				return null;
			}
			current = next;
			path = Join(path, next.Name);
		}
		return path;
	}

	/// <summary>The closest one, when there are several around it.</summary>
	private Start? FindStartAbove(string file)
	{
		return starts.Where(x => IsInside(file, x.Folder)).OrderByDescending(x => x.Folder.Length).Select(x => (Start?)x).FirstOrDefault();
	}

	private static bool IsInside(string path, string folder)
	{
		return PathEx.Equals(path, folder) || path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, PathEx.PathComparison);
	}

	private static string RestOf(string path, string folder)
	{
		return path.Substring(folder.Length).TrimStart(Path.DirectorySeparatorChar);
	}

	private static string Join(string folder, string name)
	{
		return folder.Length == 0 ? name : name.Length == 0 ? folder : $"{folder}/{name}";
	}

	private static string WithSlashes(string path)
	{
		return path.Replace(Path.DirectorySeparatorChar, '/');
	}
}
