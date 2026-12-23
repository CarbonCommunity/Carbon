using System.Security.Cryptography;
using System.Text;

namespace Carbon;

/// <summary>
/// Files in the folder Rust runs in. Only for the owner: whoever can change a plugin can do anything on the server.
/// Text can be changed. Everything else is only listed. Nothing is made, moved or deleted.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>Largest file that opens whole and can be changed. Rust reads text over 4 MB as empty, so this has to stay well below.</summary>
	private const int MaxFileSize = 2 * 1024 * 1024;
	/// <summary>How much of the end of a larger one is shown, most often a log.</summary>
	private const int FileTailSize = 512 * 1024;
	private const int MaxFilesListed = 10_000;
	private const int MaxFilePathLength = 4096;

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
	[WebCall.Condition.Owner]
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
	[WebCall.Condition.Owner]
	private static void RPC_FileState(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		long size = 0, modified = 0;
		var problem = TryFiles(() => GetFileFacts(FindTextFile(path), out size, out modified));
		RpcResponse(read, problem, size, modified);
	}

	/// <summary>The text of a file. Of one that is too large only the end, which can't be saved.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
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
	[WebCall.Condition.Owner]
	private static void RPC_FileSave(BridgeRead read)
	{
		var path = read.StringRaw(MaxFilePathLength);
		var version = read.StringRaw(128);
		var isForced = read.Bool();
		var length = read.Int32();
		var text = read.StringRaw();

		var isConflict = false;
		var newVersion = string.Empty;
		long size = 0, modified = 0;
		var problem = TryFiles(() =>
		{
			// Text that is too long or that broke off arrives empty, and would wipe the file.
			if (length is < 0 or > MaxFileSize || Encoding.UTF8.GetByteCount(text) != length)
			{
				throw new FileProblem($"This is too large to save here. At most {MaxFileSize / 1024 / 1024} MB work.");
			}
			var info = FindTextFile(path);
			var file = ReadFileText(info);
			if (!file.CanSave)
			{
				throw new FileProblem(file.IsCut ? "This file is too large to change here." : "This file isn't in an encoding that can be saved without damage.");
			}
			if (!isForced && file.Version != version)
			{
				isConflict = true;
				throw new FileProblem("This file changed on the server since you opened it.");
			}
			byte[] bytes = [.. file.Encoding.GetPreamble(), .. file.Encoding.GetBytes(text)];
			WriteFile(info.FullName, bytes, file.Bytes);
			info.Refresh();
			GetFileFacts(info, out size, out modified);
			newVersion = GetFileVersion(bytes);
			Logger.Log($"{ownerAccount.Name} changed {path} in the Control Panel");
		});
		RpcResponse(read, problem, isConflict, newVersion, size, modified);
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
			// Old Windows files. Good enough to read them, but not to write them back.
			file.Text = Encoding.GetEncoding(28591).GetString(file.Bytes, skip, file.Bytes.Length - skip);
			file.EncodingName = "Unknown encoding";
			file.CanSave = false;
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
