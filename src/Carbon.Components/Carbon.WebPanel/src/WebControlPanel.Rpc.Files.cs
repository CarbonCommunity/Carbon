using System.Security.Cryptography;
using System.Text;

namespace Carbon;

/// <summary>
/// Files in the folder Rust runs in. For accounts with files_view and files_edit: whoever can change a plugin can do anything on the server.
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

	/// <summary>What is in a folder. The path is relative to the server's folder, with slashes. Empty is that folder itself.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileList(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		FileSystemInfo[] entries = [];
		var isCut = false;
		var problem = TryFiles(() =>
		{
			if (FindFile(path) is not DirectoryInfo folder)
			{
				throw new FileProblem("This isn't a folder.");
			}
			entries = [.. folder.EnumerateFileSystemInfos().Take(MaxFilesListed + 1)];
			isCut = entries.Length > MaxFilesListed;
		});

		var write = StartRpcResponse();
		write.WriteObject(problem);
		write.WriteObject(isCut);
		var count = Math.Min(entries.Length, MaxFilesListed);
		write.WriteObject(count);
		for (int i = 0; i < count; i++)
		{
			var entry = entries[i];
			write.WriteObject(entry.Name);
			write.WriteObject((int)GetFileKind(entry));
			GetFileFacts(entry, out var size, out var modified);
			write.WriteObject(size);
			write.WriteObject(modified);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Size and time of a file, to notice that it changed.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileState(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		long size = 0, modified = 0;
		var problem = TryFiles(() => GetFileFacts(FindTextFile(path), out size, out modified));
		RpcResponse(read, problem, size, modified);
	}

	/// <summary>The text of a file. Of one that is too large only the end, which can't be saved.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_FileRead(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		FileText file = null;
		long size = 0, modified = 0;
		var problem = TryFiles(() =>
		{
			var info = FindTextFile(path);
			// Before reading, so a change in between shows as one.
			GetFileFacts(info, out size, out modified);
			file = ReadFileText(info);
		});

		var write = StartRpcResponse();
		write.WriteObject(problem);
		if (file != null)
		{
			var text = Encoding.UTF8.GetBytes(file.Text);
			write.WriteObject(size);
			write.WriteObject(modified);
			write.WriteObject(file.Version);
			write.WriteObject(file.EncodingName);
			write.WriteObject(file.IsCut);
			write.WriteObject(file.CanSave);
			write.WriteObject(text.Length);
			write.WriteObject(text);
		}
		SendRpcResponse(read.Connection, write);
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

		var isConflict = false;
		var newVersion = string.Empty;
		long size = 0, modified = 0;
		var problem = TryFiles(() =>
		{
			// Text that is too long or that broke off arrives empty, and would wipe the file.
			if (length is < 0 or > MaxFileTextLength || Encoding.UTF8.GetByteCount(text) != length)
			{
				throw new FileProblem(TooLargeToSave);
			}
			var info = FindTextFile(path);
			var file = ReadFileText(info);
			if (!file.CanSave)
			{
				throw new FileProblem("This file is too large to change here.");
			}
			if (!isForced && file.Version != version)
			{
				isConflict = true;
				throw new FileProblem("This file changed on the server since you opened it.");
			}
			var bytes = EncodeFileText(file, text);
			WriteFile(info.FullName, bytes, file.Bytes);
			info.Refresh();
			GetFileFacts(info, out size, out modified);
			newVersion = GetFileVersion(bytes);
			Logger.Log($"{who} changed {path} in the Control Panel");
		});
		RpcResponse(read, problem, isConflict, newVersion, size, modified);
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
		var path = string.Empty;
		var problem = TryFiles(() =>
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
			path = JoinFilePath(folderPath, name);
			Logger.Log($"{who} made {path} in the Control Panel");
		});
		RpcResponse(read, problem, path);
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
		var newPath = string.Empty;
		var problem = TryFiles(() =>
		{
			var entry = FindFile(path);
			CheckMayGo(entry, path);
			var folder = FindFolder(folderPath);
			if (entry is DirectoryInfo && $"{folderPath}/".StartsWith($"{path}/", StringComparison.Ordinal))
			{
				throw new FileProblem("A folder can't go into itself.");
			}
			newPath = JoinFilePath(folderPath, name);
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
		});
		RpcResponse(read, problem, newPath);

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
		var problem = TryFiles(() =>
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
		});
		RpcResponse(read, problem);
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
	/// The server's folder, the files with the panel's keys and the folders around them stay. Somewhere else the keys would open like any other file.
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
		if (entry is not DirectoryInfo)
		{
			return;
		}
		var start = entry.FullName + Path.DirectorySeparatorChar;
		foreach (var closed in new[] { Defines.GetWebPanelConfigFile(), Defines.GetWebPanelDevicesFile() })
		{
			if (Path.GetFullPath(closed).StartsWith(start, StringComparison.OrdinalIgnoreCase))
			{
				throw new FileProblem("The panel runs from this folder, so it has to stay.");
			}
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
		if (IsClosedFile(path, Defines.GetWebPanelConfigFile()) || IsClosedFile(path, Defines.GetWebPanelDevicesFile()))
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
	}

	/// <summary>
	/// Goes down from the server's folder one name at a time, and only to names that are listed there exactly like that.
	/// So "..", other drives, streams, short names and other spellings of a closed file lead nowhere, and links aren't followed.
	/// </summary>
	private static FileSystemInfo FindFile(string path)
	{
		FileSystemInfo current = new DirectoryInfo(Defines.GetRustRootFolder());
		if (path.Length == 0)
		{
			return current;
		}
		foreach (var name in path.Split('/'))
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
		if (IsClosedFile(entry.FullName, Defines.GetWebPanelConfigFile()) || IsClosedFile(entry.FullName, Defines.GetWebPanelDevicesFile()))
		{
			return FileKinds.Closed;
		}
		return BinaryExtensions.Contains(entry.Extension) ? FileKinds.Binary : FileKinds.Text;
	}

	private static bool IsClosedFile(string path, string closed)
	{
		return string.Equals(path, Path.GetFullPath(closed), StringComparison.OrdinalIgnoreCase);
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
