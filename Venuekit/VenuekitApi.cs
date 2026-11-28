using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Venuekit;

// Talks to the Venuekit server: POST /api { fn, args } → { ok, error, result }
internal sealed class VenuekitApi : IDisposable
{
	private sealed class Envelope
	{
		[JsonPropertyName("ok")] public bool Ok { get; set; }
		[JsonPropertyName("error")] public string? Error { get; set; }
		[JsonPropertyName("code")] public string? Code { get; set; }
		[JsonPropertyName("result")] public JsonElement Result { get; set; }
	}

	public sealed class ApiException : Exception
	{
		public bool Auth { get; }
		public ApiException(string msg, bool auth) : base(msg) { Auth = auth; }
	}

	private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
	private readonly CancellationTokenSource _stop = new();
	private readonly string _base;

	public VenuekitApi(string baseUrl, string version)
	{
		_base = baseUrl.TrimEnd('/');
		_http.DefaultRequestHeaders.UserAgent.ParseAdd("VenuekitStaffPlugin/" + version);
	}

	public async Task<JsonElement> Call(string fn, params object?[] args)
	{
		using HttpResponseMessage res = await _http.PostAsJsonAsync(_base + "/api", new { fn, args }, _stop.Token);
		Envelope? env = await res.Content.ReadFromJsonAsync<Envelope>(cancellationToken: _stop.Token);
		if (env == null) throw new ApiException("No answer from Venuekit.", false);
		if (!env.Ok)
		{
			string err = env.Error ?? "Something went wrong.";
			bool auth = env.Code == "AUTH" || err.StartsWith("[AUTH]");
			throw new ApiException(Regex.Replace(err, @"^\[\w+\]\s*", ""), auth);
		}
		return env.Result;
	}

	public void Dispose()
	{
		_stop.Cancel();
		_http.Dispose();
	}
}
