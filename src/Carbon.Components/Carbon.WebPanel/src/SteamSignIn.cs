using System.Net;
using System.Net.Security;
using System.Text;

namespace Carbon;

/// <summary>
/// Checks what Steam gave a browser when someone signed in there (OpenID 2.0). The browser only carries it here, so nothing in it counts
/// before the server asked Steam itself.
/// </summary>
public static class SteamSignIn
{
	private const string Endpoint = "https://steamcommunity.com/openid/login";
	private const string Namespace = "http://specs.openid.net/auth/2.0";
	/// <summary>The page of the panel Steam sends people back to.</summary>
	private const string ReturnPath = "/tools/control-panel/steam?state=";
	private const int MaxAnswer = 4096;
	private const int TimeoutMs = 10_000;

	private static readonly TimeSpan _validFor = TimeSpan.FromMinutes(10);
	private static readonly string[] _mustBeSigned = ["op_endpoint", "claimed_id", "identity", "return_to", "response_nonce", "assoc_handle"];
	/// <summary>All that Steam answers with. The rest is refused: with a name that is almost one of these, Steam could check another value than this reads.</summary>
	private static readonly string[] _known = ["openid.ns", "openid.mode", "openid.op_endpoint", "openid.claimed_id", "openid.identity", "openid.return_to",
		"openid.response_nonce", "openid.assoc_handle", "openid.signed", "openid.sig"];
	private static readonly Regex _claimedId = new(@"\Ahttps?://steamcommunity\.com/openid/id/(7656119[0-9]{10})\z", RegexOptions.CultureInvariant);
	private static readonly Regex _steamId = new(@"\A7656119[0-9]{10}\z", RegexOptions.CultureInvariant);
	/// <summary>Only programs on the same computer as the browser can listen there.</summary>
	private static readonly Regex _localPage = new(@"\Ahttp://(localhost|127\.0\.0\.1)(:[0-9]{1,5})?\z", RegexOptions.CultureInvariant);
	/// <summary>Sign-ins that were used, until they are too old anyway. Only for the main thread.</summary>
	private static readonly Dictionary<string, DateTime> _used = [];

	public enum Result
	{
		Ok,
		Invalid,
		/// <summary>It's from another time than the server's clock shows.</summary>
		WrongTime,
		Unreachable
	}

	public static bool IsSteamId(string text)
	{
		return text != null && _steamId.IsMatch(text);
	}

	/// <summary>
	/// What the address Steam returns to has to end with. It ties the sign-in to one server and one browser: another server can't
	/// use it here, and whoever gets hold of it can't use it without the browser's key.
	/// </summary>
	public static string GetState(string serverId, string deviceKey)
	{
		return BridgeRelayKey.ToText(BridgeRelayKey.Hash(Encoding.ASCII.GetBytes($"carbon-panel-1 steam {serverId} {deviceKey}")));
	}

	/// <summary>Reads the answer and checks all that can be checked without Steam. The Steam ID can't be trusted until <see cref="Ask"/> says so.</summary>
	/// <param name="answer">Everything after the ? in the address Steam returned to.</param>
	/// <param name="pages">Where the panel may be, like https://carbonmod.gg</param>
	public static Result Read(string answer, string state, string[] pages, out Dictionary<string, string> fields, out string steamId)
	{
		steamId = null;
		fields = new(StringComparer.Ordinal);
		foreach (var part in answer.TrimStart('?').Split('&'))
		{
			var equals = part.IndexOf('=');
			if (equals < 0 || !part.StartsWith("openid.", StringComparison.Ordinal))
			{
				continue;
			}
			var name = part[..equals];
			// Two values for one name could make Steam check another one than this reads.
			if (fields.ContainsKey(name) || !_known.Contains(name))
			{
				return Result.Invalid;
			}
			fields[name] = Uri.UnescapeDataString(part[(equals + 1)..].Replace('+', ' '));
		}

		if (Get(fields, "ns") != Namespace || Get(fields, "mode") != "id_res" || Get(fields, "op_endpoint") != Endpoint)
		{
			return Result.Invalid;
		}
		// Steam only vouches for the fields in this list.
		var signed = Get(fields, "signed").Split(',');
		if (_mustBeSigned.Any(x => !signed.Contains(x)))
		{
			return Result.Invalid;
		}
		var claimed = _claimedId.Match(Get(fields, "claimed_id"));
		if (!claimed.Success || Get(fields, "identity") != Get(fields, "claimed_id"))
		{
			return Result.Invalid;
		}
		if (!IsOurs(Get(fields, "return_to"), state, pages))
		{
			return Result.Invalid;
		}

		var nonce = Get(fields, "response_nonce");
		if (nonce.Length < 20 || !DateTime.TryParseExact(nonce[..20], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
			    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var made))
		{
			return Result.Invalid;
		}
		var now = DateTime.UtcNow;
		if ((now - made).Duration() > _validFor)
		{
			return Result.WrongTime;
		}
		foreach (var old in _used.Where(x => x.Value < now).Select(x => x.Key).ToArray())
		{
			_used.Remove(old);
		}
		if (_used.ContainsKey(nonce))
		{
			return Result.Invalid;
		}
		_used[nonce] = made + _validFor + _validFor;

		steamId = claimed.Groups[1].Value;
		return Result.Ok;
	}

	/// <summary>Asks Steam if it made this. Takes a moment, so it isn't for the main thread.</summary>
	public static Result Ask(Dictionary<string, string> fields)
	{
		try
		{
			var text = string.Join("&", fields.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Key == "openid.mode" ? "check_authentication" : x.Value)}"));
			var body = Encoding.ASCII.GetBytes(text);
			var request = WebRequest.CreateHttp(Endpoint);
			request.Method = "POST";
			request.ContentType = "application/x-www-form-urlencoded";
			request.ContentLength = body.Length;
			request.Timeout = TimeoutMs;
			request.ReadWriteTimeout = TimeoutMs;
			request.Proxy = null;
			request.AllowAutoRedirect = false;
			// Oxide's web requests accept any certificate, for the whole process. Here that would let whoever is between the server and Steam
			// sign in as anyone. The connection can't be shared with those requests either.
			request.ServerCertificateValidationCallback = (_, _, _, errors) => errors == SslPolicyErrors.None;
			request.KeepAlive = false;
			request.ConnectionGroupName = "CarbonSteamSignIn";

			using (var stream = request.GetRequestStream())
			{
				stream.Write(body, 0, body.Length);
			}
			using var response = (HttpWebResponse)request.GetResponse();
			if (response.StatusCode != HttpStatusCode.OK)
			{
				return Result.Unreachable;
			}
			using var reader = new StreamReader(response.GetResponseStream()!, Encoding.UTF8);
			var buffer = new char[MaxAnswer];
			var lines = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)).Split('\n');
			if (!lines.Contains($"ns:{Namespace}"))
			{
				return Result.Unreachable;
			}
			return lines.Contains("is_valid:true") ? Result.Ok : Result.Invalid;
		}
		catch (Exception ex)
		{
			Logger.Warn($"Couldn't ask Steam about a sign-in to the Control Panel: {ex.GetBaseException().Message}");
			return Result.Unreachable;
		}
	}

	private static bool IsOurs(string returnTo, string state, string[] pages)
	{
		var end = ReturnPath + state;
		if (!returnTo.EndsWith(end, StringComparison.Ordinal))
		{
			return false;
		}
		var page = returnTo[..^end.Length];
		return _localPage.IsMatch(page) || (pages?.Any(x => x != null && x.Trim().TrimEnd('/') == page) ?? false);
	}

	private static string Get(Dictionary<string, string> fields, string name)
	{
		return fields.TryGetValue($"openid.{name}", out var value) ? value : string.Empty;
	}
}
