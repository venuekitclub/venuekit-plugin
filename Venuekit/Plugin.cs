using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Venuekit;

// Venuekit staff plugin – /venuekit or /vk
//  • connect to your Venuekit member account with a one-time code
//  • owners / managers save the venue location (house / apartment) once
//  • guest counter: counts the players seen at the venue during opening hours – only the NUMBER is sent
//  • shout reminders: the shout plan from the website pops up for whoever is on duty (text is copied, never sent)
//  • door helper: new guests at the venue (local only) + a welcome text to copy
//  • raffle helper: collects /random rolls from the chat, ranking + winner
//  • stamps: guests who linked their character on venuekit.club get their stamp after ~15 min at the venue
//    (the plugin only gets hashes of linked characters and reports only matches)
// The plugin never sends chat messages by itself.
public sealed class Plugin : IDalamudPlugin
{
	private static readonly string[] Commands = { "/venuekit", "/vk" };
	private const double TickSec = 10, SendEverySec = 300, InfoEverySec = 300;

	private readonly Configuration _cfg;
	private readonly VenuekitApi _api;
	private readonly string _version;
	private bool _open;

	private volatile string _status = "";
	private volatile bool _busy;
	private string _code = "";
	private volatile Info? _info;
	private string _infoPlace = "";
	private DateTime _nextInfo = DateTime.MinValue, _nextTick = DateTime.MinValue, _nextSend = DateTime.MinValue;
	private HashSet<string> _staff = new();
	private readonly HashSet<string> _seen;

	// current place (updated on the framework thread)
	private string _place = "", _placeLabel = "";
	private string _myName = "", _myWorld = "";

	private sealed class Night { public string night = ""; public long start, end; public string open = "", close = ""; }
	private sealed class Shift { public string area = "", pos = "", from = "", to = ""; }
	private sealed class Shout { public string id = "", text = ""; public List<long> due = new(); }
	private sealed class Info
	{
		public string venue = "", me = "";
		public bool canPlace, here;
		public List<(string key, string label)> places = new();
		public Night? night;
		public int? count;
		public bool countByPlugin;
		public List<Shift> shifts = new();
		public List<Shout> shouts = new();
		public bool stampsOn;
		public int stampMin = 900;
		public HashSet<string> chars = new();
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
		if (_cfg.Welcome.StartsWith("/s ")) _cfg.Welcome = _cfg.Welcome[3..];   // 1.1.0 default had /s in the text – now "Send as"
		_cfg.WelcomeMore ??= new();
		_cfg.Seen ??= new(); _cfg.ShoutsDone ??= new(); _cfg.StampDone ??= new();
		_seen = new HashSet<string>(_cfg.Seen);
		Save();

		_api = new VenuekitApi(_cfg.BaseUrl, _version);
		foreach (string cmd in Commands)
			Services.CommandManager.AddHandler(cmd, new CommandInfo(OnCommand) { HelpMessage = "Open the Venuekit staff window.", ShowInHelp = cmd == "/venuekit" });
		Services.PluginInterface.UiBuilder.Draw += Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi += Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi += Toggle;
		Services.Framework.Update += OnUpdate;
		Services.Chat.ChatMessage += OnChat;
	}

	public void Dispose()
	{
		Services.Chat.ChatMessage -= OnChat;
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

	private void OnCommand(string cmd, string args)
	{
		string a = args.Trim().ToLowerInvariant();
		if (a == "raffle") { _open = true; _tab = 3; return; }
		if (a == "door") { _open = true; _tab = 2; return; }
		Toggle();
	}
	private void Toggle() { _open = !_open; if (_open) _nextInfo = DateTime.MinValue; }
	private bool Linked => _cfg.Key != "";
	private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
	private static string Clock(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("HH:mm");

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
		_myName = me.Name.TextValue;
		_myWorld = me.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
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
		if (now < _nextTick && !(_open && now >= _nextInfo)) return;
		if (!Services.ClientState.IsLoggedIn || Services.ObjectTable.LocalPlayer == null) return;
		string before = _place;
		UpdatePlace();
		if (!Linked) { _nextTick = now.AddSeconds(TickSec); return; }

		// ask the server again: every 5 min, when the window is opened, or when the place changed
		if (!_busy && (now >= _nextInfo || before != _place)) { _nextInfo = now.AddSeconds(InfoEverySec); RefreshInfo(); }

		if (now < _nextTick) return;
		_nextTick = now.AddSeconds(TickSec);
		Info? info = _info;
		if (info == null) return;
		CheckShouts(info);
		bool here = info.here && _infoPlace == _place;
		if (!here) return;
		bool open = info.night != null && Now >= info.night.start - 1800 && Now <= info.night.end + 3600;
		ScanPlayers(info, open);
		if (open && _cfg.CountGuests && !_busy && now >= _nextSend && _seen.Count != _cfg.Sent && _seen.Count > 0)
		{ _nextSend = now.AddSeconds(SendEverySec); SendCount(info.night!.night, _seen.Count); }
	}

	private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

	// ====================== PLAYERS AROUND (count · door · stamps) ======================
	private sealed class Arrival { public string name = "", world = "", first = ""; public long at; public int next; }
	private readonly List<Arrival> _arrivals = new();
	private readonly HashSet<string> _doorSeen = new();       // names – memory only, never saved or sent
	private string _doorNight = "";
	private bool _doorPrimed;                                 // the first look after arriving: whoever is there already is not "new"
	private readonly Dictionary<string, long> _stampFirst = new();   // char hash → first seen (memory only)
	private readonly List<string> _stamped = new();                  // names of guests stamped tonight (shown to you only)

	private void ScanPlayers(Info info, bool open)
	{
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (me == null) return;
		string night = info.night?.night ?? DateTime.Now.ToString("yyyy-MM-dd");
		if (open && _cfg.CountNight != night) { lock (_seen) _seen.Clear(); _cfg.CountNight = night; _cfg.Sent = -1; }
		if (_doorNight != night) { _doorNight = night; _doorSeen.Clear(); _doorPrimed = false; _arrivals.Clear(); _stampFirst.Clear(); _stamped.Clear(); }
		if (_cfg.StampNight != night) { _cfg.StampNight = night; _cfg.StampDone.Clear(); }
		int before = _seen.Count;
		long now = Now;
		bool first = !_doorPrimed;
		_doorPrimed = true;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
			string name = pc.Name.TextValue;
			if (name == "" || _staff.Contains(Sha("vkig|" + name.Trim().ToLowerInvariant()))) continue;
			string world = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (open && _cfg.CountGuests) lock (_seen) _seen.Add(Sha(_cfg.Salt + "|" + night + "|" + name + "@" + pc.HomeWorld.RowId));

			string dk = name + "@" + world;
			if (_cfg.DoorHelper && _doorSeen.Add(dk) && !first)
			{
				var a = new Arrival { name = name, world = world, first = name.Split(' ')[0], at = now };
				_arrivals.Insert(0, a);
				if (_arrivals.Count > 50) _arrivals.RemoveAt(_arrivals.Count - 1);
				if (_cfg.DoorChat) Services.Chat.Print($"[Venuekit] New guest: {name} ({world})");
			}
			else if (!_cfg.DoorHelper) _doorSeen.Add(dk);

			if (open && info.stampsOn && world != "")
			{
				string ch = Sha("vkch|" + name.Trim().ToLowerInvariant() + "@" + world.ToLowerInvariant());
				if (info.chars.Contains(ch) && !_cfg.StampDone.Contains(ch))
				{
					if (!_stampFirst.TryGetValue(ch, out long f)) _stampFirst[ch] = now;
					else if (now - f >= info.stampMin) { _cfg.StampDone.Add(ch); Save(); ReportStamp(night, ch, name); }
				}
			}
		}
		if (_seen.Count != before) Save();
	}

	// ====================== SHOUT REMINDERS ======================
	private sealed class Pending { public string key = "", text = ""; public long due; }
	private readonly List<Pending> _pending = new();
	private long _snoozeUntil;

	private void CheckShouts(Info info)
	{
		if (info.night == null) return;
		long now = Now;
		foreach (var s in info.shouts)
			foreach (long d in s.due)
			{
				string key = info.night.night + "|" + s.id + "|" + d;
				if (d > now || now - d > 600 || _cfg.ShoutsDone.Contains(key) || _pending.Any(p => p.key == key)) continue;
				_pending.Add(new Pending { key = key, text = s.text, due = d });
				if (_cfg.ShoutSound) PlaySound();
			}
		if (_cfg.ShoutsDone.Count > 300) _cfg.ShoutsDone.RemoveRange(0, _cfg.ShoutsDone.Count - 300);
	}

	private static void PlaySound()
	{
		try { UIGlobals.PlayChatSoundEffect(6); } catch (Exception e) { Services.Log.Warning("sound: " + e.Message); }
	}

	private void ShoutDone(Pending p)
	{
		_pending.Remove(p);
		_cfg.ShoutsDone.Add(p.key);
		Save();
	}

	// ====================== RAFFLE ======================
	private sealed class Roll { public string who = "", name = ""; public int roll; public long at; }
	private bool _raffleOn;
	private readonly List<Roll> _rolls = new();
	private static readonly Regex Nums = new(@"\d+", RegexOptions.Compiled);
	private static readonly Regex Range = new(@"\b1\s*[-–~]\s*(\d+)", RegexOptions.Compiled);

	// the result text differs per client language: drop a "1-600" range start, then the roll is the smaller, the max the larger number
	internal static bool ParseRoll(string text, out int roll, out int max)
	{
		roll = max = 0;
		var nums = new List<int>();
		var rm = Range.Match(text);
		string rest = text;
		if (rm.Success) { nums.Add(int.Parse(rm.Groups[1].Value)); rest = text.Remove(rm.Index, rm.Length); }
		foreach (Match x in Nums.Matches(rest)) if (int.TryParse(x.Value, out int n)) nums.Add(n);
		if (nums.Count < 2) return false;
		if (nums.Count > 2) { if (!rm.Success) return false; nums = nums.GetRange(0, 2); }
		roll = Math.Min(nums[0], nums[1]); max = Math.Max(nums[0], nums[1]);
		return roll >= 1 && max <= 999;
	}

	private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage m)
	{
		try
		{
			if (!_raffleOn || m.LogKind != XivChatType.RandomNumber) return;
			string text = m.Message.TextValue;
			if (!ParseRoll(text, out int roll, out int max)) return;
			if (_cfg.RaffleMax > 0 && max != _cfg.RaffleMax) return;
			string name, world;
			var pp = m.Message.Payloads.OfType<PlayerPayload>().FirstOrDefault();
			if (pp != null) { name = pp.PlayerName; world = pp.World.ValueNullable?.Name.ExtractText() ?? ""; }
			else { name = _myName; world = _myWorld; }   // "You roll …"
			if (name == "") return;
			string who = name + "@" + world;
			lock (_rolls)
			{
				if (_rolls.Any(r => r.who == who)) return;   // only the first roll counts
				_rolls.Add(new Roll { who = who, name = name, roll = roll, at = Now });
			}
		}
		catch (Exception e) { Services.Log.Warning("raffle: " + e.Message); }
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
			if (r.TryGetProperty("shifts", out var sh) && sh.ValueKind == JsonValueKind.Array)
				foreach (var x in sh.EnumerateArray()) i.shifts.Add(new Shift { area = Str(x, "area"), pos = Str(x, "pos"), from = Str(x, "from"), to = Str(x, "to") });
			if (r.TryGetProperty("shouts", out var so) && so.ValueKind == JsonValueKind.Array)
				foreach (var x in so.EnumerateArray())
				{
					var s = new Shout { id = Str(x, "id"), text = Str(x, "text") };
					if (x.TryGetProperty("due", out var d) && d.ValueKind == JsonValueKind.Array) foreach (var t in d.EnumerateArray()) s.due.Add(t.GetInt64());
					i.shouts.Add(s);
				}
			if (r.TryGetProperty("stamps", out var st) && st.ValueKind == JsonValueKind.Object && Bool(st, "on"))
			{
				i.stampsOn = true;
				if (st.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Number) i.stampMin = mn.GetInt32();
				if (st.TryGetProperty("chars", out var ch) && ch.ValueKind == JsonValueKind.Array) foreach (var h in ch.EnumerateArray()) i.chars.Add(h.GetString() ?? "");
			}
			var staff = new HashSet<string>();
			if (r.TryGetProperty("staff", out var sf) && sf.ValueKind == JsonValueKind.Array)
				foreach (var s in sf.EnumerateArray()) staff.Add(s.GetString() ?? "");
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

	// stamps go out on their own (not blocked by other requests); on a network error they are tried again later
	private void ReportStamp(string night, string hash, string name)
	{
		string place = _place, slug = _cfg.Slug, key = _cfg.Key;
		_ = Task.Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("plugStaffStamp", slug, key, night, hash, place);
				if (Bool(r, "stamped")) lock (_stamped) _stamped.Insert(0, name);
			}
			catch (VenuekitApi.ApiException e) { Services.Log.Info("stamp: " + e.Message); }
			catch (Exception e)
			{
				Services.Log.Warning("stamp: " + e.Message);
				await Services.Framework.RunOnFrameworkThread(() => { _cfg.StampDone.Remove(hash); _stampFirst.Remove(hash); });
			}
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

	// ====================== WINDOWS ======================
	private static readonly Vector4 Ice = new(0.55f, 0.85f, 1f, 1f), Fire = new(1f, 0.6f, 0.25f, 1f), Muted = new(0.65f, 0.65f, 0.7f, 1f), Good = new(0.45f, 0.9f, 0.55f, 1f);
	private int _tab = -1;
	private const float WrapW = 380;

	private void Draw()
	{
		DrawShoutPopup();
		if (!_open) return;
		ImGui.SetNextWindowSizeConstraints(new Vector2(400, 0), new Vector2(620, 900));
		if (!ImGui.Begin("Venuekit###venuekit-staff", ref _open, ImGuiWindowFlags.AlwaysAutoResize))
		{
			ImGui.End();
			return;
		}
		if (!Linked) DrawConnect();
		else
		{
			ImGui.TextColored(Ice, _cfg.Venue != "" ? _cfg.Venue : "Venuekit");
			ImGui.SameLine();
			ImGui.TextColored(Muted, "· " + _cfg.Me);
			if (ImGui.BeginTabBar("vktabs"))
			{
				if (Tab("Venue", 0)) { DrawVenue(); ImGui.EndTabItem(); }
				if (Tab("Shouts", 1)) { DrawShouts(); ImGui.EndTabItem(); }
				if (Tab("Door", 2)) { DrawDoor(); ImGui.EndTabItem(); }
				if (Tab("Raffle", 3)) { DrawRaffle(); ImGui.EndTabItem(); }
				ImGui.EndTabBar();
			}
			_tab = -1;
			DrawFooter();
		}
		string st = _status;
		if (st != "") { ImGui.Spacing(); Wrapped(Fire, st); }
		ImGui.End();
	}

	private bool Tab(string label, int i)
	{
		if (_tab == i) { bool open = true; return ImGui.BeginTabItem(label, ref open, ImGuiTabItemFlags.SetSelected); }
		return ImGui.BeginTabItem(label);
	}

	private static void Wrapped(Vector4 col, string text)
	{
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW);
		ImGui.TextColored(col, text);
		ImGui.PopTextWrapPos();
	}

	private static void Copy(string text, string what)
	{
		ImGui.SetClipboardText(text);
		Services.Chat.Print($"[Venuekit] {what} copied – open the chat, press Ctrl+V and Enter.");
	}

	private void DrawConnect()
	{
		ImGui.TextColored(Ice, "Connect to your Venuekit account");
		Wrapped(Muted, "1. On venuekit.club log in to your venue > My profile > 'Make a connect code'.");
		Wrapped(Muted, "2. Enter the code here:");
		ImGui.SetNextItemWidth(160);
		ImGui.InputText("##code", ref _code, 12);
		ImGui.SameLine();
		bool can = !_busy && _code.Replace("-", "").Trim().Length == 8 && Services.ObjectTable.LocalPlayer != null;
		if (!can) ImGui.BeginDisabled();
		if (ImGui.Button(_busy ? "Connecting..." : "Connect")) Pair();
		if (!can) ImGui.EndDisabled();
		ImGui.Spacing();
		if (ImGui.SmallButton("Open venuekit.club")) OpenUrl(_cfg.BaseUrl);
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
	}

	private void DrawVenue()
	{
		Info? i = _info;
		if (i == null) { ImGui.TextColored(Muted, _busy ? "Loading..." : "Waiting for the game..."); return; }

		bool here = i.here && _infoPlace == _place;
		if (here) ImGui.TextColored(Good, "You are at the venue.");
		else if (_place != "") Wrapped(Muted, _placeLabel + " – not saved as your venue.");
		else ImGui.TextColored(Muted, "Not at the venue.");
		if (i.places.Count == 0)
			Wrapped(Fire, i.canPlace ? "No venue location saved yet – stand inside your venue and press the button below." : "Your owner has not saved the venue location yet.");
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
			int mine = _cfg.CountNight == i.night.night ? _seen.Count : 0;
			ImGui.Text($"Guests you have seen: {mine}");
			if (i.count != null) { ImGui.SameLine(); ImGui.TextColored(Muted, $"· on Venuekit: {i.count}" + (i.countByPlugin ? "" : " (typed in)")); }
			bool counting = _cfg.CountGuests && here;
			ImGui.TextColored(counting ? Good : Muted, counting ? "Counting..." : _cfg.CountGuests ? "Counts while you are at the venue." : "Paused.");
		}
		bool cg = _cfg.CountGuests;
		if (ImGui.Checkbox("Count guests automatically", ref cg)) { _cfg.CountGuests = cg; Save(); }
		Wrapped(Muted, "Only the number is sent – never names. Members of your venue with their character name on Venuekit are not counted.");

		if (i.stampsOn)
		{
			ImGui.Spacing();
			ImGui.Separator();
			ImGui.TextColored(Ice, "Stamp card");
			Wrapped(Muted, $"Guests who linked their character on venuekit.club get tonight's stamp after {i.stampMin / 60} minutes at the venue – automatically.");
			string[] st; lock (_stamped) st = _stamped.ToArray();
			if (st.Length > 0) Wrapped(Good, $"Stamped tonight ({st.Length}): " + string.Join(", ", st.Take(15)) + (st.Length > 15 ? " ..." : ""));
		}
	}

	private void DrawShouts()
	{
		Info? i = _info;
		if (i == null) { ImGui.TextColored(Muted, "Loading..."); return; }
		if (i.shifts.Count == 0) Wrapped(Muted, i.night == null ? "The venue is not open right now." : "You have no shift tonight – shout reminders come when you are on duty.");
		foreach (var s in i.shifts) ImGui.Text($"Your shift: {s.area} · {s.pos}  {s.from}–{s.to}");
		ImGui.Spacing();
		var next = i.shouts.SelectMany(s => s.due.Select(d => (s, d))).Where(x => x.d > Now - 600).OrderBy(x => x.d).Take(12).ToList();
		if (i.shifts.Count > 0 && next.Count == 0) ImGui.TextColored(Muted, "No more shouts planned for you tonight.");
		int n = 0;
		foreach (var (s, d) in next)
		{
			ImGui.TextColored(d <= Now ? Fire : Muted, Clock(d));
			ImGui.SameLine();
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW - 110);
			ImGui.TextUnformatted(s.text);
			ImGui.PopTextWrapPos();
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy##sh" + n++)) Copy(s.text, "Shout");
		}
		ImGui.Spacing();
		bool snd = _cfg.ShoutSound;
		if (ImGui.Checkbox("Sound with the reminder", ref snd)) { _cfg.ShoutSound = snd; Save(); }
		Wrapped(Muted, "Your owner or heads plan the shouts on venuekit.club (Staff > Shouts). The plugin never sends them for you.");
	}

	private void DrawShoutPopup()
	{
		if (_pending.Count == 0 || Now < _snoozeUntil) return;
		Pending p = _pending[0];
		ImGui.SetNextWindowSizeConstraints(new Vector2(360, 0), new Vector2(560, 400));
		bool keep = true;
		if (ImGui.Begin("Venuekit – time to shout!###venuekit-shout", ref keep, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
		{
			ImGui.TextColored(Fire, "Shout (" + Clock(p.due) + ")" + (_pending.Count > 1 ? $"  +{_pending.Count - 1} more" : ""));
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 400);
			ImGui.TextUnformatted(p.text);
			ImGui.PopTextWrapPos();
			ImGui.Spacing();
			if (ImGui.Button("Copy text")) { Copy(p.text, "Shout"); ShoutDone(p); }
			ImGui.SameLine();
			if (ImGui.Button("Done")) ShoutDone(p);
			ImGui.SameLine();
			if (ImGui.Button("Remind me in 5 min")) _snoozeUntil = Now + 300;
			ImGui.TextColored(Muted, "Copy, then Ctrl+V in the chat and Enter.");
		}
		ImGui.End();
		if (!keep) ShoutDone(p);
	}

	private static readonly string[] WelcomeModes = { "Whisper (/tell)", "Say (/s)", "Text as it is" };
	private List<string> WelcomeTexts() => new[] { _cfg.Welcome }.Concat(_cfg.WelcomeMore).Where(x => x.Trim() != "").ToList();
	private string WelcomeLine(Arrival a, string text)
	{
		string t = text.Replace("{first}", a.first).Replace("{name}", a.name).Replace("{venue}", _cfg.Venue).Trim();
		return _cfg.WelcomeMode switch
		{
			0 => "/tell " + a.name + (a.world != "" ? "@" + a.world : "") + " " + t,
			1 => "/s " + t,
			_ => t
		};
	}

	private void DrawDoor()
	{
		Info? i = _info;
		bool on = _cfg.DoorHelper;
		if (ImGui.Checkbox("Show new guests", ref on)) { _cfg.DoorHelper = on; Save(); }
		ImGui.SameLine();
		bool chat = _cfg.DoorChat;
		if (ImGui.Checkbox("Also in my chat log", ref chat)) { _cfg.DoorChat = chat; Save(); }
		Wrapped(Muted, "Players who come into the venue while you are there. Only on your PC – nothing is sent.");
		ImGui.SetNextItemWidth(170);
		int wm = _cfg.WelcomeMode;
		if (ImGui.Combo("Send as##wm", ref wm, WelcomeModes, WelcomeModes.Length)) { _cfg.WelcomeMode = wm; Save(); }
		ImGui.SetNextItemWidth(WrapW);
		string w = _cfg.Welcome;
		if (ImGui.InputText("##welcome", ref w, 200)) { _cfg.Welcome = w; Save(); }
		if (_cfg.WelcomeMore.Count < 4) { ImGui.SameLine(); if (ImGui.SmallButton(" + ##wadd")) { _cfg.WelcomeMore.Add(""); Save(); } }
		for (int k = 0; k < _cfg.WelcomeMore.Count; k++)
		{
			ImGui.SetNextItemWidth(WrapW);
			string m = _cfg.WelcomeMore[k];
			if (ImGui.InputText("##wmore" + k, ref m, 200)) { _cfg.WelcomeMore[k] = m; Save(); }
			ImGui.SameLine();
			if (ImGui.SmallButton(" - ##wdel" + k)) { _cfg.WelcomeMore.RemoveAt(k); Save(); break; }
		}
		ImGui.TextColored(Muted, "{first} = first name, {name} = full name, {venue}. + adds another message.");
		ImGui.Spacing();
		if (i == null || !(i.here && _infoPlace == _place)) { ImGui.TextColored(Muted, "You are not at the venue."); }
		if (_arrivals.Count == 0) ImGui.TextColored(Muted, "No new guests yet.");
		int n = 0;
		foreach (var a in _arrivals.Take(20).ToList())
		{
			ImGui.TextColored(Muted, Clock(a.at));
			ImGui.SameLine();
			ImGui.Text($"{a.name}");
			ImGui.SameLine();
			ImGui.TextColored(Muted, a.world);
			ImGui.SameLine();
			var texts = WelcomeTexts();
			if (texts.Count == 0) continue;
			int idx = a.next % texts.Count;
			string label = texts.Count > 1 ? $"Copy {idx + 1}/{texts.Count}" : "Copy welcome";
			if (a.next >= texts.Count) label = "Copy again 1/" + texts.Count;
			if (ImGui.SmallButton(label + "##d" + n++))
			{
				Copy(WelcomeLine(a, texts[idx]), texts.Count > 1 ? $"Message {idx + 1} of {texts.Count}" : "Welcome text");
				a.next++;
			}
			if (texts.Count > 1 && a.next > 0 && a.next < texts.Count) { ImGui.SameLine(); ImGui.TextColored(Good, a.next + " copied"); }
		}
		if (_arrivals.Count > 0 && ImGui.SmallButton("Clear list")) _arrivals.Clear();
	}

	private void DrawRaffle()
	{
		ImGui.SetNextItemWidth(120);
		int max = _cfg.RaffleMax;
		if (ImGui.InputInt("/random max (0 = any)", ref max)) { _cfg.RaffleMax = Math.Clamp(max, 0, 999); Save(); }
		if (!_raffleOn) { if (ImGui.Button(_rolls.Count > 0 ? "Start again" : "Start raffle")) { lock (_rolls) _rolls.Clear(); _raffleOn = true; } }
		else if (ImGui.Button("Stop")) _raffleOn = false;
		ImGui.SameLine();
		if (ImGui.Button("Copy announcement")) Copy(_cfg.RaffleAnnounce.Replace("{max}", _cfg.RaffleMax > 0 ? _cfg.RaffleMax.ToString() : ""), "Announcement");
		if (!_raffleOn && _rolls.Count > 0) { ImGui.SameLine(); if (ImGui.Button("Reset")) lock (_rolls) _rolls.Clear(); }
		ImGui.TextColored(_raffleOn ? Good : Muted, _raffleOn ? "Collecting rolls from the chat – only the first roll of each player counts." : "Not running.");

		Roll[] list; lock (_rolls) list = _rolls.OrderByDescending(r => r.roll).ThenBy(r => r.at).ToArray();
		if (list.Length > 0)
		{
			int top = list[0].roll;
			var winners = list.Where(r => r.roll == top).ToList();
			ImGui.Spacing();
			if (winners.Count > 1) ImGui.TextColored(Fire, $"Tie at {top}: " + string.Join(", ", winners.Select(x => x.name)) + " – roll again!");
			else
			{
				ImGui.TextColored(Good, $"Winner: {list[0].name} ({top})");
				ImGui.SameLine();
				if (ImGui.SmallButton("Copy winner text")) Copy(_cfg.RaffleWinner.Replace("{name}", list[0].name).Replace("{roll}", top.ToString()), "Winner text");
			}
			ImGui.Text($"{list.Length} rolls:");
			foreach (var r in list.Take(25)) { ImGui.Text($"{r.roll,4}"); ImGui.SameLine(); ImGui.TextColored(r.roll == top ? Good : Muted, r.name); }
		}
		ImGui.Spacing();
		ImGui.SetNextItemWidth(WrapW);
		string an = _cfg.RaffleAnnounce;
		if (ImGui.InputText("##ann", ref an, 200)) { _cfg.RaffleAnnounce = an; Save(); }
		ImGui.SetNextItemWidth(WrapW);
		string wi = _cfg.RaffleWinner;
		if (ImGui.InputText("##win", ref wi, 200)) { _cfg.RaffleWinner = wi; Save(); }
		ImGui.TextColored(Muted, "Texts: {max}, {name}, {roll}. Tip: /vk raffle opens this tab.");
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
