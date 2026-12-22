using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;

namespace Carbon;

public static partial class WebControlPanel
{
	private const string Ok = "ok";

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
