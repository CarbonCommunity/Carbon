using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;

namespace Carbon;

public static partial class WebControlPanel
{
	private const string Ok = "ok";

	/// <summary>Sends the result of a task from the main thread, unless whoever asked is gone or signed out by then.</summary>
	private static void AnswerWhenDone<T>(BridgeRead read, Task<T> task, Action<BridgeWrite, T> writeResult)
	{
		var rpc = currentRpcId;
		var connection = read.Connection;
		WhenDone(connection, task, result =>
		{
			var write = StartRpcResponse(rpc);
			writeResult(write, result);
			SendRpcResponse(connection, write);
		});
	}

	/// <summary>
	/// Like <see cref="AnswerWhenDone"/> for large answers, which <see cref="PackAnswer"/> puts together away from the server's frame. Nothing copies them here.
	/// </summary>
	private static void AnswerWithMessage(BridgeRead read, Task<byte[]> message)
	{
		var connection = read.Connection;
		WhenDone(connection, message, connection.SendShared);
	}

	/// <summary>A whole answer of a call, written on another thread. So nothing in there may touch the game.</summary>
	private static Task<byte[]> PackAnswer(string rpc, Action<BinaryWriter> writeAnswer)
	{
		var id = Vault.Pool.Get(rpc);
		return mapWork.Run(() =>
		{
			using var output = new PartStream();
			using var writer = new BinaryWriter(output);
			WriteAnswerStart(writer, id);
			writeAnswer(writer);
			writer.Flush();
			return output.ToArray();
		});
	}

	private static void WriteAnswerStart(BinaryWriter writer, uint rpc)
	{
		writer.Write((int)BridgeMessages.Channels.Rpc);
		writer.Write(rpc);
	}

	/// <summary>Goes on with the result of a task on the main thread, or the default one if it failed. Not when the connection is gone or signed out by then.</summary>
	private static void WhenDone<T>(BridgeConnection connection, Task<T> task, Action<T> finish)
	{
		var number = connection.Id;
		var account = connection.Reference;
		task.ContinueWith(done => Community.Runtime.Scheduler.NextFrame(() =>
		{
			// Connections get used again.
			if (server == null || !server.Connections.TryGetValue(number, out var current) || current != connection || connection.Reference != account)
			{
				return;
			}
			if (done.IsFaulted)
			{
				Logger.Error("Failed to prepare an answer of the Control Panel", done.Exception?.InnerException);
			}
			finish(done is { IsFaulted: false, IsCanceled: false } ? done.Result : default);
		}), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
	}

	/// <summary>Done in the next frame, on the main thread.</summary>
	private static Task NextFrame()
	{
		var next = new TaskCompletionSource<bool>();
		Community.Runtime.Scheduler.NextFrame(() => next.TrySetResult(true));
		return next.Task;
	}

	private static ItemContainer FindContainer(int id, BasePlayer player)
	{
		return id switch
		{
			0 => player.inventory.containerMain,
			1 => player.inventory.containerBelt,
			2 => player.inventory.containerWear,
			3 => player.inventory.GetContainer(PlayerInventory.Type.BackpackContents),
			_ => null,
		};
	}

	private static string CompressStringToBase64(string data)
	{
		if (string.IsNullOrEmpty(data))
			return string.Empty;

		byte[] bytes = Encoding.UTF8.GetBytes(data);
		using var output = new MemoryStream();
		using (var gzip = new GZipStream(output, CompressionMode.Compress))
		{
			gzip.Write(bytes, 0, bytes.Length);
		}

		return Convert.ToBase64String(output.ToArray());
	}

	/* javascript

	 async function compressStringToBase64(str) {
	       if (!str) return '';

	       const stream = new Blob([new TextEncoder().encode(str)]).stream();
	       const compressedStream = stream.pipeThrough(new CompressionStream('gzip'));
	       const compressedBuffer = await new Response(compressedStream).arrayBuffer();

	       // Convert to Base64 without binary string conversion
	       const bytes = new Uint8Array(compressedBuffer);
	       return btoa(String.fromCharCode(...bytes));
	   }
	 */

	private static string DecompressBase64ToString(string base64)
	{
		if (string.IsNullOrEmpty(base64))
			return string.Empty;

		byte[] compressed = Convert.FromBase64String(base64);
		using var input = new MemoryStream(compressed);
		using var gzip = new GZipStream(input, CompressionMode.Decompress);
		using var output = new MemoryStream();
		gzip.CopyTo(output);
		return Encoding.UTF8.GetString(output.ToArray());
	}


	/* javascript

	async function decompressBase64ToString(base64) {
	    if (!base64) return '';

	    const binary = atob(base64);
	    const bytes = Uint8Array.from(binary, m => m.codePointAt(0));

	    const stream = new Blob([bytes]).stream();
	    const decompressedStream = stream.pipeThrough(new DecompressionStream('gzip'));
	    const decompressedBuffer = await new Response(decompressedStream).arrayBuffer();

	    return new TextDecoder().decode(decompressedBuffer);
	}
	 */

	private struct ResponseError(ResponseErrorCodes code, string error)
	{
		[JsonProperty] public ResponseErrorCodes Code = code;
		[JsonProperty] public string Error = error;
	}

	private enum ResponseErrorCodes
	{
		InvalidArgs = 1,
		NoSuchFile,
	}
}
