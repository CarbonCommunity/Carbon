using System.Security.Cryptography;
using System.Text;

namespace Carbon;

/// <summary>
/// Files in the folder Rust runs in, and in the folders of Carbon, wherever its switches put them. For accounts with files_view and files_edit: whoever can change a plugin can do anything on the server.
/// Only text opens and can be changed. Everything can be renamed, moved and deleted, except what the panel itself needs.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>Largest file that opens whole and can be changed.</summary>
	private const int MaxFileSize = 5 * 1024 * 1024;
	/// <summary>
	/// It travels as UTF-8, where text from other encodings gets longer. Together with the rest it has to stay below <see cref="BridgeCipher.MaxIncoming"/>.
	/// </summary>
	private const int MaxFileTextLength = 15 * 1024 * 1024 / 2;
	/// <summary>How much of the end of a larger one is shown, most often a log.</summary>
	private const int FileTailSize = 512 * 1024;
	private const int MaxFilesListed = 10_000;
	private const int MaxFilePathLength = 4096;
	private const int MaxFileNameLength = 255;

	private enum FileKinds
	{
		Folder,
		/// <summary>By its name it can be text. Only opening it tells.</summary>
		Text,
		Binary,
		/// <summary>Leads somewhere else, maybe out of the server's folder. Doesn't open.</summary>
		Link,
		/// <summary>Holds keys and passwords of the panel. Doesn't open.</summary>
		Closed
	}

	private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".dll", ".exe", ".so", ".dylib", ".pdb", ".mdb", ".bin", ".dat", ".sys", ".msi", ".com", ".o", ".a", ".lib",
		".db", ".sqlite", ".db-wal", ".db-shm", ".db-journal", ".map", ".sav", ".vault", ".protos", ".cprf",
		".zip", ".gz", ".7z", ".rar", ".tar", ".xz", ".bz2", ".cszip", ".nupkg",
		".bundle", ".assets", ".ress", ".resource", ".unity3d", ".manifest-bin",
		".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tga", ".dds", ".ico", ".webp", ".psd",
		".mp3", ".ogg", ".wav", ".mp4", ".webm", ".ttf", ".otf", ".woff", ".woff2", ".pdf"
	};

	/// <summary>What is wrong with a path or a file, in words for the person who asked.</summary>
	private class FileProblem(string message) : Exception(message);

	private const int MaxWaitingFiles = 200;

	/// <summary>Disks can take long, so files are never touched in the server's frame.</summary>
	private static readonly WorkQueue fileReads = new("Carbon.WebPanel.Files", 2, MaxWaitingFiles);
	/// <summary>One change after the other, in the order they came in.</summary>
	private static readonly WorkQueue fileEdits = new("Carbon.WebPanel.FileEdits", 1, MaxWaitingFiles);
	/// <summary>So nobody reads a file that is half written.</summary>
	private static readonly object fileContent = new();
	private static Task lastFileEdit;

	/// <summary>What came out of a call about files. Without a problem it worked.</summary>
	private sealed class FileAnswer
	{
		public string Problem = string.Empty;
		public long Size;
		public long Modified;
		public string Path = string.Empty;
		public string Version = string.Empty;
		public bool IsConflict;
		public bool IsCut;
		public FileEntry[] Entries = [];
		public FilePlaces.Place[] Places = [];
		public FileText File;
		public byte[] Text;
	}

	private struct FileEntry
	{
		public string Name;
		public FileKinds Kind;
		public long Size;
		public long Modified;
	}

	/// <summary>Does something with files on another thread, and answers with what came out.</summary>
	private static void AnswerFiles(BridgeRead read, WorkQueue queue, Action<FileAnswer> run, Action<BridgeWrite, FileAnswer> writeResult)
	{
		if (queue.IsFull)
		{
			var write = StartRpcResponse();
			writeResult(write, new FileAnswer { Problem = "The server still works on other files. Try again in a moment." });
			SendRpcResponse(read.Connection, write);
			return;
		}
		var task = queue.Run(() =>
		{
			var answer = new FileAnswer();
			answer.Problem = TryFiles(() => run(answer));
			return answer;
		});
		if (queue == fileEdits)
		{
			lastFileEdit = task;
		}
		AnswerWhenDone(read, task, writeResult);
	}

	/// <summary>Waits a moment for changes that aren't on the disk yet, before the server stops.</summary>
	private static void FinishFileEdits()
	{
		lastFileEdit?.Wait(TimeSpan.FromSeconds(10));
	}

	/// <summary>
	/// What is in a folder. The path is relative to the server's folder, with slashes. Empty is that folder itself, and also says where Carbon's folders are.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileList(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		AnswerFiles(read, fileReads, answer =>
		{
			var entries = new List<FileEntry>();
			foreach (var entry in FindFolder(path).EnumerateFileSystemInfos())
			{
				if (entries.Count == MaxFilesListed)
				{
					answer.IsCut = true;
					break;
				}
				GetFileFacts(entry, out var size, out var modified);
				entries.Add(new() { Name = entry.Name, Kind = GetFileKind(entry), Size = size, Modified = modified });
			}
			answer.Entries = [.. entries];
			answer.Places = path.Length == 0 ? filePlaces.Value.Places : [];
		}, (write, answer) =>
		{
			write.WriteObject(answer.Problem);
			write.WriteObject(answer.IsCut);
			write.WriteObject(answer.Entries.Length);
			foreach (var entry in answer.Entries)
			{
				write.WriteObject(entry.Name);
				write.WriteObject((int)entry.Kind);
				write.WriteObject(entry.Size);
				write.WriteObject(entry.Modified);
			}
			// Comes last: panels from before don't read it.
			write.WriteObject(answer.Places.Length);
			foreach (var place in answer.Places)
			{
				write.WriteObject((int)place.Kind);
				write.WriteObject(place.Path);
				write.WriteObject(place.IsStart);
			}
		});
	}

	/// <summary>Size and time of a file, to notice that it changed.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileState(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		AnswerFiles(read, fileReads, answer => GetFileFacts(FindTextFile(path), out answer.Size, out answer.Modified), (write, answer) =>
		{
			write.WriteObject(answer.Problem);
			write.WriteObject(answer.Size);
			write.WriteObject(answer.Modified);
		});
	}

	/// <summary>The text of a file. Of one that is too large only the end, which can't be saved.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileRead(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		AnswerFiles(read, fileReads, answer =>
		{
			var info = FindTextFile(path);
			lock (fileContent)
			{
				info.Refresh();
				GetFileFacts(info, out answer.Size, out answer.Modified);
				answer.File = ReadFileText(info);
			}
			answer.File.Bytes = null;
			answer.Text = Encoding.UTF8.GetBytes(answer.File.Text);
			answer.File.Text = null;
		}, (write, answer) =>
		{
			write.WriteObject(answer.Problem);
			if (answer.Text == null)
			{
				return;
			}
			write.WriteObject(answer.Size);
			write.WriteObject(answer.Modified);
			write.WriteObject(answer.File.Version);
			write.WriteObject(answer.File.EncodingName);
			write.WriteObject(answer.File.IsCut);
			write.WriteObject(answer.File.CanSave);
			write.WriteObject(answer.Text.Length);
			write.WriteObject(answer.Text);
		});
	}

	/// <summary>
	/// Changes the text of a file that is there. It keeps its encoding.
	/// Without <c>isForced</c> only when it still is the version the panel loaded, so nobody's change gets lost.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesEdit)]
	private static void RPC_FileSave(BridgeRead read)
	{
		var who = GetAccountText(read.Connection);
		var path = read.StringRaw(MaxFilePathLength);
		var version = read.StringRaw(128);
		var isForced = read.Bool();
		var length = read.Int32();
		// Without a length Rust reads anything over 4 MB as empty.
		var text = read.StringRaw(MaxFileTextLength);
		AnswerFiles(read, fileEdits, answer =>
		{
			// Text that is too long or that broke off arrives empty, and would wipe the file.
			if (length is < 0 or > MaxFileTextLength || Encoding.UTF8.GetByteCount(text) != length)
			{
				throw new FileProblem(TooLargeToSave);
			}
			var info = FindTextFile(path);
			lock (fileContent)
			{
				var file = ReadFileText(info);
				if (!file.CanSave)
				{
					throw new FileProblem("This file is too large to change here.");
				}
				if (!isForced && file.Version != version)
				{
					answer.IsConflict = true;
					throw new FileProblem("This file changed on the server since you opened it.");
				}
				var bytes = EncodeFileText(file, text);
				WriteFile(info.FullName, bytes, file.Bytes);
				info.Refresh();
				GetFileFacts(info, out answer.Size, out answer.Modified);
				answer.Version = GetFileVersion(bytes);
			}
			Logger.Log($"{who} changed {path} in the Control Panel");
		}, (write, answer) =>
		{
			write.WriteObject(answer.Problem);
			write.WriteObject(answer.IsConflict);
			write.WriteObject(answer.Version);
			write.WriteObject(answer.Size);
			write.WriteObject(answer.Modified);
		});
	}

	/// <summary>Makes an empty text file or a folder. Answers with its path.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesEdit)]
	private static void RPC_FileCreate(BridgeRead read)
	{
		var who = GetAccountText(read.Connection);
		var folderPath = read.StringRaw(MaxFilePathLength);
		var name = read.StringRaw(MaxFilePathLength);
		var isFolder = read.Bool();
		AnswerFiles(read, fileEdits, answer =>
		{
			var folder = FindFolder(folderPath);
			var target = GetFreePath(folder, name);
			if (isFolder)
			{
				Directory.CreateDirectory(target);
			}
			else if (BinaryExtensions.Contains(Path.GetExtension(name)))
			{
				throw new FileProblem($"Files ending in {Path.GetExtension(name)} aren't text, so they can't be made here.");
			}
			else
			{
				// Fails instead of emptying one that came up in between.
				new FileStream(target, FileMode.CreateNew, FileAccess.Write).Dispose();
			}
			answer.Path = JoinFilePath(folderPath, name);
			Logger.Log($"{who} made {answer.Path} in the Control Panel");
		}, WriteFilePath);
	}

	private static void WriteFilePath(BridgeWrite write, FileAnswer answer)
	{
		write.WriteObject(answer.Problem);
		write.WriteObject(answer.Path);
	}

	/// <summary>Gives a file or folder another name, another folder or both. Never replaces anything. Answers with its new path.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesEdit)]
	private static void RPC_FileMove(BridgeRead read)
	{
		var who = GetAccountText(read.Connection);
		var path = read.StringRaw(MaxFilePathLength);
		var folderPath = read.StringRaw(MaxFilePathLength);
		var name = read.StringRaw(MaxFilePathLength);
		AnswerFiles(read, fileEdits, answer =>
		{
			var entry = FindFile(path);
			CheckMayGo(entry, path);
			var folder = FindFolder(folderPath);
			if (entry is DirectoryInfo && $"{folderPath}/".StartsWith($"{path}/", StringComparison.Ordinal))
			{
				throw new FileProblem("A folder can't go into itself.");
			}
			var newPath = answer.Path = JoinFilePath(folderPath, name);
			if (newPath == path)
			{
				return;
			}
			var target = GetFreePath(folder, name, entry);
			var from = entry.FullName;
			if (string.Equals(from, target, StringComparison.OrdinalIgnoreCase))
			{
				// Only other capitals. Where those don't count it would be in its own way.
				var between = Path.Combine(folder.FullName, $"{Guid.NewGuid():N}.tmp");
				MoveEntry(entry, from, between);
				try
				{
					MoveEntry(entry, between, target);
				}
				catch
				{
					MoveEntry(entry, between, from);
					throw;
				}
			}
			else
			{
				MoveEntry(entry, from, target);
			}
			Logger.Log($"{who} moved {path} to {newPath} in the Control Panel");
		}, WriteFilePath);

		static void MoveEntry(FileSystemInfo entry, string from, string to)
		{
			if (entry is DirectoryInfo)
			{
				Directory.Move(from, to);
			}
			else
			{
				File.Move(from, to);
			}
		}
	}

	/// <summary>Deletes a file, or a folder with everything in it. There is no way back.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesEdit)]
	private static void RPC_FileDelete(BridgeRead read)
	{
		var who = GetAccountText(read.Connection);
		var path = read.StringRaw(MaxFilePathLength);
		AnswerFiles(read, fileEdits, _ =>
		{
			var entry = FindFile(path);
			CheckMayGo(entry, path);
			if (entry is DirectoryInfo folder)
			{
				CheckNoLinks(folder, path);
				folder.Delete(true);
			}
			else
			{
				entry.Delete();
			}
			Logger.Log($"{who} deleted {path} in the Control Panel");
		}, (write, answer) => write.WriteObject(answer.Problem));
	}

	/// <summary>Who did something, for the log. Several accounts can have the same name.</summary>
	private static string GetAccountText(BridgeConnection connection)
	{
		return connection.Reference is not Account account ? "Someone" : string.IsNullOrEmpty(account.SteamId) ? account.Name : $"{account.Name} [{account.SteamId}]";
	}

	private const string KeepsPanelKeys = "This file holds the keys of the panel, so it stays where it is.";

	private static DirectoryInfo FindFolder(string path)
	{
		return FindFile(path) as DirectoryInfo ?? throw new FileProblem("This isn't a folder.");
	}

	private static string JoinFilePath(string folder, string name)
	{
		return folder.Length == 0 ? name : $"{folder}/{name}";
	}

	/// <summary>
	/// The server's folder, the folders of Carbon, whatever is around them and the files with the panel's keys stay.
	/// </summary>
	private static void CheckMayGo(FileSystemInfo entry, string path)
	{
		if (path.Length == 0)
		{
			throw new FileProblem("This is the folder of the server itself.");
		}
		if (GetFileKind(entry) == FileKinds.Closed)
		{
			throw new FileProblem(KeepsPanelKeys);
		}
		if (entry is DirectoryInfo && filePlaces.Value.IsNeeded(entry.FullName))
		{
			throw new FileProblem("Carbon works with this folder, so it has to stay.");
		}
	}

	/// <summary>What a link leads to can be anywhere on the machine, and must never be deleted along with the folder.</summary>
	private static void CheckNoLinks(DirectoryInfo folder, string path)
	{
		foreach (var entry in folder.EnumerateFileSystemInfos())
		{
			var entryPath = $"{path}/{entry.Name}";
			if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
			{
				throw new FileProblem($"{entryPath} is a link to somewhere else. Remove it on the machine first.");
			}
			if (entry is DirectoryInfo inner)
			{
				CheckNoLinks(inner, entryPath);
			}
		}
	}

	/// <summary>Where something new with this name goes. The name has to work on every system, and has to be free. <c>self</c> may have it already.</summary>
	private static string GetFreePath(DirectoryInfo folder, string name, FileSystemInfo self = null)
	{
		if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
		{
			throw new FileProblem("It needs a name.");
		}
		if (Encoding.UTF8.GetByteCount(name) > MaxFileNameLength)
		{
			throw new FileProblem("This name is too long.");
		}
		if (name.Any(x => char.IsControl(x) || "<>:\"/\\|?*".IndexOf(x) >= 0))
		{
			throw new FileProblem("A name can't have any of these in it: < > : \" / \\ | ? *");
		}
		if (name[0] == ' ' || name[^1] is ' ' or '.')
		{
			throw new FileProblem("A name can't start with a space, or end with a space or a dot.");
		}
		var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
		if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
		{
			throw new FileProblem("Windows keeps this name for itself.");
		}

		var path = Path.Combine(folder.FullName, name);
		if (IsClosedFile(path))
		{
			throw new FileProblem("The panel keeps this name for its keys.");
		}
		var isSelf = self != null && string.Equals(path, self.FullName, StringComparison.OrdinalIgnoreCase);
		// The listing also has links that lead nowhere.
		if ((!isSelf && (File.Exists(path) || Directory.Exists(path))) || folder.EnumerateFileSystemInfos().Any(x => x.Name == name))
		{
			throw new FileProblem($"There already is something called {name} there.");
		}
		return path;
	}

	/// <summary>Runs it and says what went wrong, or nothing.</summary>
	private static string TryFiles(Action run)
	{
		try
		{
			run();
			return string.Empty;
		}
		catch (FileProblem ex)
		{
			return ex.Message;
		}
		catch (UnauthorizedAccessException)
		{
			return "The server isn't allowed to open this. Check who owns it and its permissions on the machine.";
		}
		catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
		{
			return ex.Message;
		}
		catch (Exception ex)
		{
			Logger.Error("Failed to work with files in the Control Panel", ex);
			return "Something went wrong. The console of the server says what.";
		}
	}

	/// <summary>The switches only count when the server starts, so this stays the same.</summary>
	private static readonly Lazy<FilePlaces> filePlaces = new(() => new FilePlaces(Defines.GetRustRootFolder(),
	[
		(CarbonFolders.Root, Defines.GetRootFolder()),
		(CarbonFolders.Settings, Defines.GetCarbonConfigFolder()),
		(CarbonFolders.Plugins, Defines.GetScriptsFolder()),
		(CarbonFolders.Configs, Defines.GetConfigsFolder()),
		(CarbonFolders.Data, Defines.GetDataFolder()),
		(CarbonFolders.Modifiers, Defines.GetModifierFolder()),
		(CarbonFolders.Modules, Defines.GetModulesFolder()),
		(CarbonFolders.Extensions, Defines.GetExtensionsFolder()),
		// Its switch is in Carbon.Oxide, which isn't always there.
		(CarbonFolders.Lang, CommandLineEx.GetArgumentResult("-carbon.langdir", Path.Combine(Defines.GetRootFolder(), "lang"))),
		(CarbonFolders.Logs, Defines.GetLogsFolder()),
		(CarbonFolders.Profiles, Defines.GetProfilesFolder()),
		(CarbonFolders.HarmonyMods, Switches.GetHarmonyDir(Path.Combine(Defines.GetRustRootFolder(), "HarmonyMods")))
	]), LazyThreadSafetyMode.PublicationOnly);

	/// <summary>
	/// Goes down from the server's folder, or one of Carbon's that is somewhere else, one name at a time, and only to names that are listed there exactly like that.
	/// So "..", other drives, streams, short names and other spellings of a closed file lead nowhere, and links aren't followed.
	/// </summary>
	private static FileSystemInfo FindFile(string path)
	{
		FileSystemInfo current = new DirectoryInfo(filePlaces.Value.FindStart(path, out var names).Folder);
		foreach (var name in names)
		{
			var next = (current as DirectoryInfo)?.EnumerateFileSystemInfos().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal));
			current = next ?? throw new FileProblem("This isn't there anymore.");
			if (GetFileKind(current) == FileKinds.Link)
			{
				throw new FileProblem("This is a link to somewhere else. Those don't open here.");
			}
		}
		return current;
	}

	private static FileInfo FindTextFile(string path)
	{
		var entry = FindFile(path);
		return GetFileKind(entry) switch
		{
			FileKinds.Text => (FileInfo)entry,
			FileKinds.Folder => throw new FileProblem("This is a folder."),
			FileKinds.Closed => throw new FileProblem("This file holds the keys of the panel, so it doesn't open here."),
			_ => throw new FileProblem("This isn't a text file.")
		};
	}

	private static FileKinds GetFileKind(FileSystemInfo entry)
	{
		if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
		{
			return FileKinds.Link;
		}
		if (entry is DirectoryInfo)
		{
			return FileKinds.Folder;
		}
		if (IsClosedFile(entry.FullName))
		{
			return FileKinds.Closed;
		}
		return BinaryExtensions.Contains(entry.Extension) ? FileKinds.Binary : FileKinds.Text;
	}

	/// <summary>The files with the panel's keys. By name, as links can lead to the same folder under another path.</summary>
	private static readonly Lazy<string[]> closedFiles = new(() => [Path.GetFileName(Defines.GetWebPanelConfigFile()), Path.GetFileName(Defines.GetWebPanelDevicesFile())]);

	private static bool IsClosedFile(string path)
	{
		return Array.Exists(closedFiles.Value, x => string.Equals(Path.GetFileName(path), x, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>The time is in Unix milliseconds. Zeros for a file that went away just now.</summary>
	private static void GetFileFacts(FileSystemInfo entry, out long size, out long modified)
	{
		size = modified = 0;
		try
		{
			size = entry is FileInfo file ? file.Length : 0;
			modified = new DateTimeOffset(entry.LastWriteTimeUtc).ToUnixTimeMilliseconds();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}
	}

	private class FileText
	{
		public byte[] Bytes;
		public string Text;
		public string Version = string.Empty;
		public Encoding Encoding;
		public string EncodingName;
		public bool IsCut;
		public bool CanSave;
	}

	private static readonly string TooLargeToSave = $"This is too large to save here. At most {MaxFileSize / 1024 / 1024} MB work.";

	/// <summary>Every byte is one character, so whatever isn't changed comes back exactly as it was.</summary>
	private static readonly Encoding SingleByteEncoding = Encoding.GetEncoding(28591, new EncoderExceptionFallback(), new DecoderExceptionFallback());

	private static byte[] EncodeFileText(FileText file, string text)
	{
		try
		{
			byte[] bytes = [.. file.Encoding.GetPreamble(), .. file.Encoding.GetBytes(text)];
			return bytes.Length <= MaxFileSize ? bytes : throw new FileProblem(TooLargeToSave);
		}
		catch (EncoderFallbackException ex)
		{
			var character = ex.CharUnknown != 0 ? ex.CharUnknown.ToString() : $"{ex.CharUnknownHigh}{ex.CharUnknownLow}";
			throw new FileProblem($"This file is in an old encoding, {file.EncodingName}, that has no {character}. Take it out to save.");
		}
	}

	private static FileText ReadFileText(FileInfo info)
	{
		// Logs are being written to while they are read.
		using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		var file = new FileText { IsCut = stream.Length > MaxFileSize };
		var start = ReadUpTo(stream, 3);
		(file.Encoding, file.EncodingName) = start switch
		{
			[0xEF, 0xBB, 0xBF] => ((Encoding)new UTF8Encoding(true, true), "UTF-8 with BOM"),
			[0xFF, 0xFE, ..] => (new UnicodeEncoding(false, true, true), "UTF-16 LE"),
			[0xFE, 0xFF, ..] => (new UnicodeEncoding(true, true, true), "UTF-16 BE"),
			_ => (new UTF8Encoding(false, true), "UTF-8")
		};
		// Both bytes of a UTF-16 character have to stay together.
		stream.Position = file.IsCut ? (stream.Length - FileTailSize) & ~1L : 0;
		file.Bytes = ReadUpTo(stream, file.IsCut ? FileTailSize : MaxFileSize + 1);
		if (file.Bytes.Length > MaxFileSize)
		{
			throw new FileProblem("This file is growing right now. Try again.");
		}

		var skip = file.IsCut ? 0 : file.Encoding.GetPreamble().Length;
		var isWide = file.Encoding is UnicodeEncoding;
		if (file.IsCut && !isWide)
		{
			// It can start in the middle of a character.
			while (skip < Math.Min(3, file.Bytes.Length) && (file.Bytes[skip] & 0xC0) == 0x80)
			{
				skip++;
			}
		}
		if (!isWide && Array.IndexOf(file.Bytes, (byte)0) >= 0)
		{
			throw new FileProblem("This isn't a text file.");
		}
		file.CanSave = !file.IsCut;
		try
		{
			file.Text = file.Encoding.GetString(file.Bytes, skip, file.Bytes.Length - skip);
		}
		catch (DecoderFallbackException)
		{
			// Old Windows files, most often.
			file.Encoding = SingleByteEncoding;
			file.EncodingName = "Latin-1";
			file.Text = file.Encoding.GetString(file.Bytes);
		}
		// Colors in logs are made with 0x1B.
		if (file.Text.Count(x => x < ' ' && x is not ('\t' or '\r' or '\n' or '\f' or '\x1B')) > file.Text.Length / 50)
		{
			throw new FileProblem("This isn't a text file.");
		}
		if (file.IsCut)
		{
			file.Text = file.Text[(file.Text.IndexOf('\n') + 1)..];
		}
		else
		{
			file.Version = GetFileVersion(file.Bytes);
		}
		return file;
	}

	private static byte[] ReadUpTo(Stream stream, int count)
	{
		var bytes = new byte[(int)Math.Min(count, Math.Max(0, stream.Length - stream.Position))];
		var length = 0;
		while (length < bytes.Length && stream.Read(bytes, length, bytes.Length - length) is > 0 and var got)
		{
			length += got;
		}
		Array.Resize(ref bytes, length);
		return bytes;
	}

	private static string GetFileVersion(byte[] bytes)
	{
		using var hash = SHA256.Create();
		return Convert.ToBase64String(hash.ComputeHash(bytes));
	}

	/// <summary>Into the same file, so its owner and permissions stay. When that fails, a full disk for one, it gets back what it had.</summary>
	private static void WriteFile(string path, byte[] bytes, byte[] before)
	{
		using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
		try
		{
			Write(bytes);
		}
		catch (IOException)
		{
			Write(before);
			throw;
		}

		void Write(byte[] content)
		{
			stream.Position = 0;
			stream.Write(content, 0, content.Length);
			stream.SetLength(content.Length);
			stream.Flush(true);
		}
	}
}
