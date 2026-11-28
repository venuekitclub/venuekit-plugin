using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Venuekit;

// Venuekit staff plugin – /venuekit or /vk
//  • connect to your Venuekit member account with a one-time code
//  • owners / managers save the venue location (house / apartment) once
//  • automatic guest counter: while you are at the venue during opening hours the plugin
//    counts the players it sees and sends ONLY the number to Venuekit – never names.
public sealed class Plugin : IDalamudPlugin
{
	private static readonly string[] Commands = { "/venuekit", "/vk" };
	private const double CountEverySec = 10, SendEverySec = 300, InfoEverySec = 300;

	private readonly Configuration _cfg;
	private readonly VenuekitApi _api;
	private readonly string _version;
	private bool _open;

	// state shown in the window (written from tasks, read by the UI)
	private volatile string _status = "";
	private volatile bool _busy;
	private string _code = "";
	private volatile Info? _info;
	private string _infoPlace = "";
	private DateTime _nextInfo = DateTime.MinValue, _nextCount = DateTime.MinValue, _nextSend = DateTime.MinValue;
	private HashSet<string> _staff = new();
	private readonly HashSet<string> _seen;

	// current place (updated on the framework thread)
	private string _place = "", _placeLabel = "";

	private sealed class Night { public string night = ""; public long start, end; public string open = "", close = ""; }
	private sealed class Info
	{
		public string venue = "", me = "";
		public bool canPlace, here;
		public List<(string key, string label)> places = new();
		public Night? night;
		public int? count;
		public bool countByPlugin;
	}

	public Plugin(IDalamudPluginInterface pi)
	{
		pi.Create<Services>();
		_version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
		Configuration? c = null;
		try { c = pi.GetPluginConfig() as Configuration; } catch (Exception e) { Services.Log.Warning("Old settings could not be read: " + e.Message); }
		_cfg = c ?? new Configuration();
		if (_cfg.Version < 2) { _cfg.Version = 2; _cfg.Key = ""; }   // settings of the old browser plugin
		if (string.IsNullOrEmpty(_cfg.Salt)) _cfg.Salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
		_seen = new HashSet<string>(_cfg.Seen ?? new List<string>());
		Save();

		_api = new VenuekitApi(_cfg.BaseUrl, _version);
		foreach (string cmd in Commands)
			Services.CommandManager.AddHandler(cmd, new CommandInfo(OnCommand) { HelpMessage = "Open the Venuekit staff window.", ShowInHelp = cmd == "/venuekit" });
		Services.PluginInterface.UiBuilder.Draw += Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi += Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi += Toggle;
		Services.Framework.Update += OnUpdate;
	}

	public void Dispose()
	{
		Services.Framework.Update -= OnUpdate;
		Services.PluginInterface.UiBuilder.Draw -= Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi -= Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
		foreach (string cmd in Commands) Services.CommandManager.RemoveHandler(cmd);
		_api.Dispose();
	}

	private void Save()
	{
		lock (_seen) _cfg.Seen = _seen.ToList();
		Services.PluginInterface.SavePluginConfig(_cfg);
	}

	private void OnCommand(string cmd, string args) => Toggle();
	private void Toggle() { _open = !_open; if (_open) _nextInfo = DateTime.MinValue; }
	private bool Linked => _cfg.Key != "";

	// ====================== PLACE ======================
	private static readonly Dictionary<ushort, string> District = new();
	static Plugin()
	{
		void Add(string d, params ushort[] ids) { foreach (ushort i in ids) District[i] = d; }
		Add("mist", 339, 282, 283, 284, 384, 423, 608);
		Add("lavender", 340, 342, 343, 344, 385, 425, 609);
		Add("goblet", 341, 345, 346, 347, 386, 424, 610);
		Add("shirogane", 641, 649, 650, 651, 652, 653, 655);
		Add("empyreum", 979, 980, 981, 982, 983, 984, 999);
	}
	private static readonly Dictionary<string, string> DistrictName = new()
	{
		["mist"] = "Mist", ["lavender"] = "Lavender Beds", ["goblet"] = "The Goblet", ["shirogane"] = "Shirogane", ["empyreum"] = "Empyreum"
	};

	private unsafe void UpdatePlace()
	{
		_place = ""; _placeLabel = "";
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (me == null) return;
		if (!District.TryGetValue((ushort)Services.ClientState.TerritoryType, out string? d)) return;
		HousingManager* hm = HousingManager.Instance();
		if (hm == null || !hm->IsInside()) return;
		int ward = hm->GetCurrentWard() + 1, plot = hm->GetCurrentPlot(), div = hm->GetCurrentDivision(), room = hm->GetCurrentRoom();
		if (ward <= 0) return;
		uint world = me.CurrentWorld.RowId;
		string p = plot < 0 ? "m" + (-plot) : (plot + 1).ToString();
		_place = $"w{world}-{d}-{ward}-{p}-{div}-{Math.Max(0, room)}";
		string wn = me.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "";
		string where = plot < 0 ? $"Apartment {room}" : room > 0 ? $"Plot {plot + 1}, Room {room}" : $"Plot {plot + 1}";
		_placeLabel = $"{DistrictName[d]} · Ward {ward} · {where}" + (wn != "" ? $" ({wn})" : "");
	}

	// ====================== LOOP (framework thread) ======================
	private void OnUpdate(IFramework fw)
	{
		DateTime now = DateTime.UtcNow;
		if (now < _nextCount && !(_open && now >= _nextInfo)) return;
		if (!Services.ClientState.IsLoggedIn || Services.ObjectTable.LocalPlayer == null) return;
		string before = _place;
		UpdatePlace();
		if (!Linked) { _nextCount = now.AddSeconds(CountEverySec); return; }

		// ask the server again: every 5 min, when the window is opened, or when the place changed
		if (!_busy && (now >= _nextInfo || before != _place)) { _nextInfo = now.AddSeconds(InfoEverySec); RefreshInfo(); }

		if (now < _nextCount) return;
		_nextCount = now.AddSeconds(CountEverySec);
		Info? info = _info;
		long unix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		if (!_cfg.CountGuests || info?.night == null || !info.here || _infoPlace != _place) return;
		if (unix < info.night.start - 1800 || unix > info.night.end + 3600) return;
		CountGuests(info.night.night);
		if (!_busy && now >= _nextSend && _seen.Count != _cfg.Sent && _seen.Count > 0) { _nextSend = now.AddSeconds(SendEverySec); SendCount(info.night.night, _seen.Count); }
	}

	private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

	// every player in sight (not you, not members of your venue) – kept only as a salted hash, on this PC
	private void CountGuests(string night)
	{
		if (_cfg.CountNight != night) { lock (_seen) _seen.Clear(); _cfg.CountNight = night; _cfg.Sent = -1; }
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (me == null) return;
		int before = _seen.Count;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
			string name = pc.Name.TextValue;
			if (name == "" || _staff.Contains(Sha("vkig|" + name.Trim().ToLowerInvariant()))) continue;
			lock (_seen) _seen.Add(Sha(_cfg.Salt + "|" + night + "|" + name + "@" + pc.HomeWorld.RowId));
		}
		if (_seen.Count != before) Save();
	}

	// ====================== SERVER ======================
	private void Run(Func<Task> job)
	{
		_busy = true;
		_ = Task.Run(async () =>
		{
			try { await job(); }
			catch (VenuekitApi.ApiException e) when (e.Auth) { _cfg.Key = ""; _info = null; Save(); _status = e.Message; }
			catch (Exception e) { _status = e.Message; Services.Log.Warning(e.Message); }
			finally { _busy = false; }
		});
	}

	private void RefreshInfo()
	{
		string place = _place;
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffInfo", _cfg.Slug, _cfg.Key, place);
			var i = new Info
			{
				venue = Str(r, "venue"), me = Str(r, "me"),
				canPlace = Bool(r, "canPlace"), here = Bool(r, "here")
			};
			if (r.TryGetProperty("places", out var pl) && pl.ValueKind == JsonValueKind.Array)
				foreach (var p in pl.EnumerateArray()) i.places.Add((Str(p, "key"), Str(p, "label")));
			if (r.TryGetProperty("night", out var n) && n.ValueKind == JsonValueKind.Object)
				i.night = new Night { night = Str(n, "night"), start = n.GetProperty("start").GetInt64(), end = n.GetProperty("end").GetInt64(), open = Str(n, "open"), close = Str(n, "close") };
			if (r.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Object)
			{ i.count = c.GetProperty("guests").GetInt32(); i.countByPlugin = Bool(c, "plugin"); }
			var staff = new HashSet<string>();
			if (r.TryGetProperty("staff", out var st) && st.ValueKind == JsonValueKind.Array)
				foreach (var s in st.EnumerateArray()) staff.Add(s.GetString() ?? "");
			_staff = staff;
			_cfg.Venue = i.venue; _cfg.Me = i.me;
			_infoPlace = place;
			_info = i;
			_status = "";
		});
	}

	private void SendCount(string night, int n)
	{
		string place = _place;
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffGuests", _cfg.Slug, _cfg.Key, night, n, place);
			_cfg.Sent = n; Save();
			Info? i = _info;
			if (i != null) { i.count = r.GetProperty("guests").GetInt32(); i.countByPlugin = !Bool(r, "kept"); }
		});
	}

	private void Pair()
	{
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		string ch = me?.Name.TextValue ?? "", world = me?.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
		string code = _code;
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffPair", code, ch, world);
			_cfg.Key = Str(r, "key"); _cfg.Slug = Str(r, "slug"); _cfg.Venue = Str(r, "venue"); _cfg.Me = Str(r, "me");
			Save();
			_code = ""; _status = ""; _nextInfo = DateTime.MinValue;
			Services.Chat.Print($"[Venuekit] Connected to {_cfg.Venue} as {_cfg.Me}.");
		});
	}

	private void SetPlace(bool remove)
	{
		string place = _place, label = _placeLabel;
		Run(async () =>
		{
			await _api.Call("plugStaffPlace", _cfg.Slug, _cfg.Key, place, label, remove);
			_nextInfo = DateTime.MinValue;
		});
	}

	private void Unlink()
	{
		string slug = _cfg.Slug, key = _cfg.Key;
		_cfg.Key = ""; _cfg.Slug = ""; _cfg.Venue = ""; _cfg.Me = ""; _info = null;
		Save();
		_ = Task.Run(async () => { try { await _api.Call("plugStaffUnlink", slug, key); } catch { } });
	}

	private static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
	private static bool Bool(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

	// ====================== WINDOW ======================
	private static readonly Vector4 Ice = new(0.55f, 0.85f, 1f, 1f), Fire = new(1f, 0.6f, 0.25f, 1f), Muted = new(0.65f, 0.65f, 0.7f, 1f), Good = new(0.45f, 0.9f, 0.55f, 1f);

	private void Draw()
	{
		if (!_open) return;
		ImGui.SetNextWindowSizeConstraints(new Vector2(380, 0), new Vector2(560, 900));
		if (!ImGui.Begin("Venuekit###venuekit-staff", ref _open, ImGuiWindowFlags.AlwaysAutoResize))
		{
			ImGui.End();
			return;
		}
		if (!Linked) DrawConnect(); else DrawMain();
		string st = _status;
		if (st != "") { ImGui.Spacing(); ImGui.PushTextWrapPos(360); ImGui.TextColored(Fire, st); ImGui.PopTextWrapPos(); }
		ImGui.End();
	}

	private static void Wrapped(Vector4 col, string text)
	{
		ImGui.PushTextWrapPos(360);
		ImGui.TextColored(col, text);
		ImGui.PopTextWrapPos();
	}

	private void DrawConnect()
	{
		ImGui.TextColored(Ice, "Connect to your Venuekit account");
		Wrapped(Muted, "1. On venuekit.club log in to your venue > My profile > "Make a connect code".");
		Wrapped(Muted, "2. Enter the code here:");
		ImGui.SetNextItemWidth(160);
		ImGui.InputText("##code", ref _code, 12);
		ImGui.SameLine();
		bool can = !_busy && _code.Replace("-", "").Trim().Length == 8 && Services.ObjectTable.LocalPlayer != null;
		if (!can) ImGui.BeginDisabled();
		if (ImGui.Button(_busy ? "Connecting…" : "Connect")) Pair();
		if (!can) ImGui.EndDisabled();
		ImGui.Spacing();
		if (ImGui.SmallButton("Open venuekit.club")) OpenUrl(_cfg.BaseUrl);
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
	}

	private void DrawMain()
	{
		Info? i = _info;
		ImGui.TextColored(Ice, _cfg.Venue != "" ? _cfg.Venue : "Venuekit");
		ImGui.SameLine();
		ImGui.TextColored(Muted, "· " + _cfg.Me);
		ImGui.Separator();
		if (i == null) { ImGui.TextColored(Muted, _busy ? "Loading…" : "Waiting for the game…"); DrawFooter(); return; }

		// where am I?
		bool here = i.here && _infoPlace == _place;
		if (here) ImGui.TextColored(Good, "You are at the venue.");
		else if (_place != "") Wrapped(Muted, _placeLabel + " – not saved as your venue.");
		else ImGui.TextColored(Muted, "Not at the venue.");
		if (i.places.Count == 0)
			Wrapped(Fire, i.canPlace ? "No venue location saved yet – stand inside your venue and press the button below." : "Your owner or a manager has not saved the venue location yet.");

		if (i.canPlace && _place != "")
		{
			bool saved = i.places.Any(p => p.key == _place);
			if (_busy) ImGui.BeginDisabled();
			if (!saved && ImGui.Button("Set this place as our venue")) SetPlace(false);
			if (saved && ImGui.Button("Remove this place")) SetPlace(true);
			if (_busy) ImGui.EndDisabled();
		}

		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Ice, "Guest counter");
		if (i.night == null) ImGui.TextColored(Muted, "The venue is not open right now.");
		else
		{
			ImGui.Text($"Tonight: {i.night.open}–{i.night.close}");
			bool counting = _cfg.CountGuests && here;
			int mine = _cfg.CountNight == i.night.night ? _seen.Count : 0;
			ImGui.Text($"Guests you have seen: {mine}");
			if (i.count != null) { ImGui.SameLine(); ImGui.TextColored(Muted, $"· on Venuekit: {i.count}" + (i.countByPlugin ? "" : " (typed in)")); }
			ImGui.TextColored(counting ? Good : Muted, counting ? "Counting…" : _cfg.CountGuests ? "Counts while you are at the venue." : "Paused.");
		}
		bool cg = _cfg.CountGuests;
		if (ImGui.Checkbox("Count guests automatically", ref cg)) { _cfg.CountGuests = cg; Save(); }
		Wrapped(Muted, "Only the number is sent – never names. Members of your venue with their character name on Venuekit are not counted.");
		DrawFooter();
	}

	private void DrawFooter()
	{
		ImGui.Spacing();
		ImGui.Separator();
		if (ImGui.SmallButton("Open venuekit.club")) OpenUrl(_cfg.BaseUrl + "/" + _cfg.Slug);
		ImGui.SameLine();
		if (ImGui.SmallButton("Disconnect")) Unlink();
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
	}

	private static void OpenUrl(string url)
	{
		try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
	}
}
