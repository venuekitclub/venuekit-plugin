using Dalamud.Interface.Textures.TextureWraps;

namespace SunsetShowdown;

// Card pictures and venue logos from venuekit.club – downloaded when they are first drawn, kept for the session.
internal sealed class Textures : IDisposable
{
	private readonly string _base;
	private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
	private readonly Dictionary<string, IDalamudTextureWrap?> _tex = new();
	private readonly HashSet<string> _failed = new();
	private readonly SemaphoreSlim _gate = new(4);
	private bool _disposed;

	public Textures(string baseUrl, string version)
	{
		_base = baseUrl.TrimEnd('/');
		_http.DefaultRequestHeaders.UserAgent.ParseAdd("SunsetShowdownPlugin/" + version);
	}

	private string Url(string u)
	{
		if (u.StartsWith("/")) return _base + u;                                           // /blob/… on venuekit.club
		if (u.StartsWith("https://")) return _base + "/img?u=" + Uri.EscapeDataString(u);   // other pictures (e.g. Discord) through Venuekit
		return "";
	}

	// null while loading (or when the picture can not be loaded)
	public IDalamudTextureWrap? Get(string src)
	{
		if (string.IsNullOrEmpty(src) || _disposed) return null;
		if (_tex.TryGetValue(src, out var t)) return t;
		_tex[src] = null;
		string url = Url(src);
		if (url == "") { _failed.Add(src); return null; }
		_ = Task.Run(async () =>
		{
			await _gate.WaitAsync();
			try
			{
				byte[] bytes = await _http.GetByteArrayAsync(url);
				var wrap = await Services.TextureProvider.CreateFromImageAsync(bytes);
				await Services.Framework.RunOnFrameworkThread(() => { if (_disposed) wrap.Dispose(); else _tex[src] = wrap; });
			}
			catch (Exception e) { Services.Log.Info("picture " + src + ": " + e.Message); lock (_failed) _failed.Add(src); }
			finally { _gate.Release(); }
		});
		return null;
	}

	public bool Failed(string src) { lock (_failed) return _failed.Contains(src); }

	public void Dispose()
	{
		_disposed = true;
		foreach (var t in _tex.Values) t?.Dispose();
		_tex.Clear();
		_http.Dispose();
	}
}
