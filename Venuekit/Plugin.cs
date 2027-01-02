using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Venuekit;

// Venuekit staff plugin – /venuekit or /vk
//  • connect one or more venues (staff often work at 3–4 venues) with a one-time code from each venue's website
//  • the venue you are standing in is detected by its saved location – only that venue counts guests / gives stamps
//  • guest counter: counts the players seen at the venue during opening hours – only the NUMBER is sent
//  • shout reminders: the shout plans of all your venues pop up when you are on duty (text is copied, never sent)
//  • door helper: new guests at the venue (local only) – one click targets them for your own welcome macros
//  • raffle helper: collects /random rolls from the chat, ranking + winner
//  • stamps: guests who linked their character on venuekit.club get their stamp after ~15 min at the venue
//    (the plugin only gets hashes of linked characters and reports only matches)
// The plugin never sends chat messages by itself.
public sealed partial class Plugin : IDalamudPlugin
{
	private static readonly string[] Commands = { "/venuekit", "/vk" };
	private const double TickSec = 10, SendEverySec = 300, InfoEverySec = 300;
	private const int MaxVenues = 8;

	private readonly Configuration _cfg;
	private readonly VenuekitApi _api;
	private readonly string _version;
	private bool _open;

	private volatile string _status = "";
	private volatile bool _busy;
	private string _code = "";
	private bool _adding;                         // "Connect another venue" form open
	private string _view = "";                    // slug of the venue shown in the Venue tab
	private string _lastActive = "";
	private DateTime _nextInfo = DateTime.MinValue, _nextTick = DateTime.MinValue, _nextSend = DateTime.MinValue;

	// runtime state per connected venue
	private sealed class Live
	{
		public Info? info;
		public string infoPlace = "";
		public HashSet<string> staff = new();
		public HashSet<string> seen = new();
		public readonly Dictionary<string, long> stampFirst = new();
		public readonly List<string> stamped = new();
	}
	private readonly Dictionary<string, Live> _live = new();
	private Live L(Link l) { if (!_live.TryGetValue(l.Slug, out var x)) { x = new Live { seen = new HashSet<string>(l.Seen) }; _live[l.Slug] = x; } return x; }

	// current place (updated on the framework thread)
	private string _place = "", _placeLabel = "";
	private string _myName = "", _myWorld = "";

	private sealed class Night { public string night = ""; public long start, end, closeAt; public string open = "", close = ""; }
	private sealed class MyPay { public double wage, takings, toPay; public bool settled; public string currency = ""; }
	private sealed class Shift { public string area = "", pos = "", from = "", to = ""; }
	private sealed class Shout { public string id = "", text = ""; public List<long> due = new(); }
	private sealed class Drink { public string id = "", name = "", cat = "", note = ""; public List<string> ing = new(), items = new(); }
	private sealed class Info
	{
		public bool toolsShouts;   // the owner lets the optional Venuekit Tools plugin send the shout plan
		public string venue = "", me = "";
		public bool canPlace, here;
		public List<(string key, string label)> places = new();
		public Night? night;
		public int? count;
		public bool countByPlugin;
		public List<Shift> shifts = new();
		public List<Shout> shouts = new();
		public List<Drink> drinks = new();
		public bool stampsOn;
		public int stampMin = 900;
		public HashSet<string> chars = new();
		public Dictionary<string, int> visits = new();
		public List<string> income = new();
		public string incomeCat = "";   // the category for my trades (from my area on the website)
		public List<(string name, string genre, long start, long end, string twitch)> sets = new();
		public long lineupStart, lineupEnd;
		public int? live;
		public Buyout? buyout;
		public HashSet<string>? tabs;     // null = every tab (older server)
		public string logo = "";
		public bool canPay, canAcc, canBooster, routeOn;
		public MyPay? myPay;     // this week, when the venue lets staff keep their takings
		public bool countGil = true;   // false: gil you receive is not counted (Plugin settings on venuekit.club)
	}

	public Plugin(IDalamudPluginInterface pi)
	{
		pi.Create<Services>();
		_version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
		Configuration? c = null;
		try { c = pi.GetPluginConfig() as Configuration; } catch (Exception e) { Services.Log.Warning("Old settings could not be read: " + e.Message); }
		_cfg = c ?? new Configuration();
		if (_cfg.Version < 2) { _cfg.Key = ""; }   // settings of the old browser plugin
		_cfg.Links ??= new(); _cfg.ShoutsDone ??= new(); _cfg.Seen ??= new();
		if (_cfg.Key != "" && _cfg.Slug != "" && !_cfg.Links.Any(l => l.Slug == _cfg.Slug))   // 1.x: one venue → list
			_cfg.Links.Add(new Link { Key = _cfg.Key, Slug = _cfg.Slug, Venue = _cfg.Venue, Me = _cfg.Me, CountNight = _cfg.CountNight, Seen = _cfg.Seen.ToList(), Sent = _cfg.Sent });
		_cfg.Key = ""; _cfg.Slug = ""; _cfg.Seen = new();
		_cfg.Version = 3;
		foreach (var l in _cfg.Links) { l.Seen ??= new(); l.StampDone ??= new(); }
		if (string.IsNullOrEmpty(_cfg.Salt)) _cfg.Salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
		_view = _cfg.Links.FirstOrDefault()?.Slug ?? "";
		Save();

		_api = new VenuekitApi(_cfg.BaseUrl, _version);
		foreach (string cmd in Commands)
			Services.CommandManager.AddHandler(cmd, new CommandInfo(OnCommand) { HelpMessage = "Open the Venuekit staff window.", ShowInHelp = cmd == "/venuekit" });
		Services.PluginInterface.UiBuilder.Draw += Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi += Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi += Toggle;
		Services.Framework.Update += OnUpdate;
		Services.Chat.ChatMessage += OnChat;
		Services.ContextMenu.OnMenuOpened += OnMenu;   // 🎁 right-click a guest → give a booster pack (Booster.cs)
		// bridge for the optional Venuekit Tools plugin: which venues are connected and where you are (this plugin itself never automates anything)
		_ipcLink = Services.PluginInterface.GetIpcProvider<string>("Venuekit.Tools.Link");
		_ipcLink.RegisterFunc(IpcLink);
		_ipcAlive = Services.PluginInterface.GetIpcSubscriber<bool>("VenuekitTools.Alive");
	}

	private readonly Dalamud.Plugin.Ipc.ICallGateProvider<string> _ipcLink;
	private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> _ipcAlive;
	private bool _toolsAlive; private DateTime _toolsCheck = DateTime.MinValue;
	private bool ToolsAlive()
	{
		if (DateTime.UtcNow < _toolsCheck) return _toolsAlive;
		_toolsCheck = DateTime.UtcNow.AddSeconds(10);
		try { _toolsAlive = _ipcAlive.InvokeFunc(); } catch { _toolsAlive = false; }
		return _toolsAlive;
	}
	private string IpcLink()
	{
		try { return JsonSerializer.Serialize(new { b = _cfg.BaseUrl, place = _place, active = Active?.Slug ?? "", links = _cfg.Links.Select(l => new { slug = l.Slug, key = l.Key, venue = l.Venue }).ToList() }); }
		catch { return "{}"; }
	}

	public void Dispose()
	{
		Services.Chat.ChatMessage -= OnChat;
		Services.ContextMenu.OnMenuOpened -= OnMenu;
		try { _ipcLink.UnregisterFunc(); } catch { }
		Services.Framework.Update -= OnUpdate;
		Services.PluginInterface.UiBuilder.Draw -= Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi -= Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
		foreach (string cmd in Commands) Services.CommandManager.RemoveHandler(cmd);
		_api.Dispose();
		foreach (var t in _logos.Values) t?.Dispose();
	}

	private void Save()
	{
		foreach (var l in _cfg.Links) if (_live.TryGetValue(l.Slug, out var x)) lock (x.seen) l.Seen = x.seen.ToList();
		Services.PluginInterface.SavePluginConfig(_cfg);
	}

	private void OnCommand(string cmd, string args)
	{
		string a = args.Trim().ToLowerInvariant();
		if (a == "raffle") { _open = true; _tab = 3; return; }
		if (a == "route") { _open = true; _tab = 8; return; }
		if (a == "door") { _open = true; _tab = 2; return; }
		if (a == "bar") { _open = true; _tab = 4; return; }
		if (a == "pay") { _open = true; _tab = 6; return; }
		if (a == "acc" || a == "accounting") { _open = true; _tab = 7; return; }
		if (a == "djs" || a == "dj") { _open = true; _tab = 5; return; }
		Toggle();
	}
	private void Toggle() { _open = !_open; if (_open) _nextInfo = DateTime.MinValue; }
	private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
	private static string Clock(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("HH:mm");

	// the connected venue whose saved location you are standing in
	private Link? Active => _place == "" || _placeTerr != (ushort)Services.ClientState.TerritoryType ? null
		: _cfg.Links.FirstOrDefault(l => { var x = L(l); return x.info != null && x.info.here && x.infoPlace == _place; });
	// door helper also works outside, in the housing ward of a saved venue (only players close to you)
	private Link? DoorLink => Active ?? (_ward == "" || _placeTerr != (ushort)Services.ClientState.TerritoryType ? null
		: _cfg.Links.FirstOrDefault(l => L(l).info?.places.Any(p => SameWard(p.key, _ward)) == true));
	// a saved place "w67-t1375-20-38-0-0" belongs to the ward "w67-mist-20": some house interiors have no district name of their own
	// ("t" + territory) – then world + ward number decide
	private static bool SameWard(string key, string ward)
	{
		if (key.StartsWith(ward + "-")) return true;
		string[] k = key.Split('-'), w = ward.Split('-');
		return k.Length >= 3 && w.Length >= 3 && k[0] == w[0] && k[2] == w[2] && k[1].StartsWith("t");
	}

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
	private static readonly Dictionary<string, string> DistrictName = new(StringComparer.Ordinal)
	{
		["mist"] = "Mist", ["lavender"] = "Lavender Beds", ["goblet"] = "The Goblet", ["shirogane"] = "Shirogane", ["empyreum"] = "Empyreum"
	};

	private string _placeWhy = "";   // why no place was detected (shown in the Venue tab, helps with support)
	private string _ward = "";       // "w<world>-<district>-<ward>" – also outside in the housing ward (door staff at the entrance)
	private ushort _placeTerr;      // territory the place belongs to (a teleport clears it at once)
	private unsafe void UpdatePlace()
	{
		_place = ""; _placeLabel = ""; _ward = "";
		_placeTerr = (ushort)Services.ClientState.TerritoryType;
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (me == null) return;
		_myName = me.Name.TextValue;
		_myWorld = me.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
		ushort terr = (ushort)Services.ClientState.TerritoryType;
		HousingManager* hm = HousingManager.Instance();
		if (hm == null) { _placeWhy = $"t{terr} · no housing"; return; }
		bool inside = hm->IsInside();
		int ward = hm->GetCurrentWard() + 1, plot = hm->GetCurrentPlot(), div = hm->GetCurrentDivision(), room = hm->GetCurrentRoom();
		_placeWhy = $"t{terr} · in {(inside ? 1 : 0)} · w{ward} · p{plot} · d{div} · r{room}";
		if (ward <= 0) return;
		if (!inside)
		{
			if (District.TryGetValue(terr, out string? od)) _ward = $"w{me.CurrentWorld.RowId}-{od}-{ward}";   // outside in a housing ward
			return;
		}
		// district: known housing areas, otherwise the zone name of the territory (new or unusual interiors)
		if (!District.TryGetValue(terr, out string? d))
		{
			string zone = "";
			try { zone = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(terr)?.PlaceNameZone.ValueNullable?.Name.ExtractText() ?? ""; } catch { }
			string z = zone.ToLowerInvariant();
			d = z.Contains("mist") ? "mist" : z.Contains("lavender") ? "lavender" : z.Contains("goblet") ? "goblet" : z.Contains("shirogane") ? "shirogane" : z.Contains("empyreum") ? "empyreum" : "t" + terr;
			if (!DistrictName.ContainsKey(d)) DistrictName[d] = zone != "" ? zone : "Housing " + terr;
		}
		uint world = me.CurrentWorld.RowId;
		string p = plot < 0 ? "m" + (-plot) : (plot + 1).ToString();
		_place = $"w{world}-{d}-{ward}-{p}-{div}-{Math.Max(0, room)}";
		_ward = $"w{world}-{d}-{ward}";
		string wn = me.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "";
		string where = plot < 0 ? $"Apartment {room}" : room > 0 ? $"Plot {plot + 1}, Room {room}" : $"Plot {plot + 1}";
		_placeLabel = $"{DistrictName[d]} · Ward {ward} · {where}" + (wn != "" ? $" ({wn})" : "");
	}

	// ====================== LOOP (framework thread) ======================
	private void OnUpdate(IFramework fw)
	{
		DateTime now = DateTime.UtcNow;
		ushort terr = (ushort)Services.ClientState.TerritoryType;
		if (terr != _lastTerr) { _lastTerr = terr; _doorPrimed = false; _nextTick = DateTime.MinValue; _nextDoor = now.AddSeconds(2); }   // teleported / walked in: look again soon, whoever is there already is not "new"
		if (_cfg.Links.Count > 0) { WatchTrade(); DoorScan(); RouteTick(); }
		if (now < _nextTick && !(_open && now >= _nextInfo)) return;
		if (!Services.ClientState.IsLoggedIn || Services.ObjectTable.LocalPlayer == null) return;
		string before = _place;
		UpdatePlace();
		if (_cfg.Links.Count == 0) { _nextTick = now.AddSeconds(TickSec); return; }

		// ask the server again: every 5 min, when the window is opened, or when the place changed
		if (!_busy && (now >= _nextInfo || before != _place)) { _nextInfo = now.AddSeconds(InfoEverySec); RefreshInfo(); }

		if (now < _nextTick) return;
		_nextTick = now.AddSeconds(TickSec);
		foreach (var l in _cfg.Links.ToList()) CheckShouts(l);
		SyncIncome();
		Pulse();
		CheckBuyout();
		Link? act = Active;
		if (act != null && act.Slug != _lastActive) _view = act.Slug;   // walked into one of your venues → show it
		_lastActive = act?.Slug ?? "";
		if (act == null) return;
		var x = L(act);
		Info info = x.info!;
		bool open = info.night != null && Now >= info.night.start - 1800 && Now <= info.night.end + 3600;
		ScanPlayers(act, x, info, open);
		if (open && !_busy && now >= _nextNow && _present >= 0) { _nextNow = now.AddSeconds(SendEverySec); SendNow(act, info.night!.night, _present); }
		if (open && !_busy && now >= _nextSend && x.seen.Count != act.Sent && x.seen.Count > 0)
		{ _nextSend = now.AddSeconds(SendEverySec); SendCount(act, info.night!.night, x.seen.Count); }
	}

	private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

	// ====================== PLAYERS AROUND (count · door · stamps) ======================
	private sealed class Arrival { public string name = "", world = ""; public long at; public bool done; public bool linked; public int visits; }
	private readonly List<Arrival> _arrivals = new();
	private readonly HashSet<string> _doorSeen = new();       // names – memory only, never saved or sent
	private string _doorKey = "";
	private bool _doorPrimed;                                 // the first look after arriving: whoever is there already is not "new"

	private void ScanPlayers(Link l, Live x, Info info, bool open)
	{
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (me == null) return;
		string night = info.night?.night ?? DateTime.Now.ToString("yyyy-MM-dd");
		if (open && l.CountNight != night) { lock (x.seen) x.seen.Clear(); l.CountNight = night; l.Sent = -1; }
		if (l.StampNight != night) { l.StampNight = night; l.StampDone.Clear(); x.stampFirst.Clear(); lock (x.stamped) x.stamped.Clear(); }
		int before = x.seen.Count;
		int present = 0;
		long now = Now;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
			string name = pc.Name.TextValue;
			if (name == "") continue;
			string world = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			// everybody counts – guests, staff and DJs (like Venue Manager); stamps stay for guests only
			present++;
			if (open) lock (x.seen) x.seen.Add(Sha(_cfg.Salt + "|" + l.Slug + "|" + night + "|" + name + "@" + pc.HomeWorld.RowId));
			if (IsStaff(x, name)) continue;

			if (open && world != "" && info.chars.Count > 0)
			{
				string ch = Sha("vkch|" + name.Trim().ToLowerInvariant() + "@" + world.ToLowerInvariant());
				if (info.chars.Contains(ch) && !l.StampDone.Contains(ch))
				{
					if (!x.stampFirst.TryGetValue(ch, out long f)) x.stampFirst[ch] = now;
					else if (now - f >= info.stampMin) { l.StampDone.Add(ch); Save(); ReportStamp(l, night, ch, name); }
				}
			}
		}
		if (x.seen.Count != before) Save();
		_present = present;
	}
	private int _present = -1;              // guests around you right now (number only)

	// members of the venue (by IGN hash) – cached per name, so the door check can run every second
	private readonly Dictionary<string, bool> _staffCache = new();
	private HashSet<string>? _staffCacheOf;
	private bool IsStaff(Live x, string name)
	{
		if (!ReferenceEquals(_staffCacheOf, x.staff)) { _staffCache.Clear(); _staffCacheOf = x.staff; }
		if (!_staffCache.TryGetValue(name, out bool st)) { st = x.staff.Contains(Sha("vkig|" + name.Trim().ToLowerInvariant())); _staffCache[name] = st; }
		return st;
	}

	// door helper: every second, so new guests show up right when they walk in (names stay on this PC)
	private DateTime _nextDoor = DateTime.MinValue;
	private ushort _lastTerr;
	private void DoorScan()
	{
		if (!_cfg.DoorHelper || DateTime.UtcNow < _nextDoor) return;
		_nextDoor = DateTime.UtcNow.AddSeconds(1);
		Link? l = DoorLink;
		if (l == null) { _doorPrimed = false; return; }
		bool inside = Active != null;
		var x = L(l);
		Info? info = x.info;
		IPlayerCharacter? me = Services.ObjectTable.LocalPlayer;
		if (info == null || me == null) return;
		string key = l.Slug + "|" + (info.night?.night ?? DateTime.Now.ToString("yyyy-MM-dd"));
		if (_doorKey != key) { _doorKey = key; _doorSeen.Clear(); _doorPrimed = false; _arrivals.Clear(); }
		bool first = !_doorPrimed;
		_doorPrimed = true;
		long now = Now;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
			string name = pc.Name.TextValue;
			if (name == "" || IsStaff(x, name)) continue;
			if (!inside && Vector3.Distance(pc.Position, me.Position) > 30f) continue;   // outside: only who comes to the entrance
			string world = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (!_doorSeen.Add(name + "@" + world) || first) continue;
			string hh = world != "" ? Sha("vkch|" + name.Trim().ToLowerInvariant() + "@" + world.ToLowerInvariant()) : "";
			_arrivals.Insert(0, new Arrival { name = name, world = world, at = now, linked = hh != "" && info.chars.Contains(hh), visits = hh != "" && info.visits.TryGetValue(hh, out int vv) ? vv : 0 });
			if (_arrivals.Count > 50) _arrivals.RemoveAt(_arrivals.Count - 1);
			if (_cfg.DoorChat && Can("door", l)) Services.Chat.Print($"[Venuekit] New guest: {name} ({world})");
		}
	}
	private DateTime _nextNow = DateTime.MinValue;

	// ====================== SHOUT REMINDERS ======================
	private sealed class Pending { public string key = "", text = "", venue = ""; public long due; }
	private readonly List<Pending> _pending = new();
	private long _snoozeUntil;

	private void CheckShouts(Link l)
	{
		Info? info = L(l).info;
		if (info?.night == null || !Can("shouts", l)) return;
		if (info.toolsShouts && ToolsAlive()) return;   // Venuekit Tools sends the shouts – no reminder on top
		long now = Now;
		foreach (var s in info.shouts)
			foreach (long d in s.due)
			{
				string key = l.Slug + "|" + info.night.night + "|" + s.id + "|" + d;
				if (d > now || now - d > 600 || _cfg.ShoutsDone.Contains(key) || _pending.Any(p => p.key == key)) continue;
				_pending.Add(new Pending { key = key, text = s.text, due = d, venue = l.Venue });
				if (_cfg.ShoutSound) PlaySound();
				// echo – only you see it
				Services.Chat.Print(new XivChatEntry { Type = XivChatType.Echo, Message = "[Venuekit] Time to shout" + (_cfg.Links.Count > 1 ? " (" + l.Venue + ")" : "") + ": " + string.Join("  |  ", ShoutParts(s.text).Select(x => x.msg)) });
			}
		if (_cfg.ShoutsDone.Count > 300) _cfg.ShoutsDone.RemoveRange(0, _cfg.ShoutsDone.Count - 300);
	}

	private static void PlaySound()
	{
		try { UIGlobals.PlayChatSoundEffect(6); } catch (Exception e) { Services.Log.Warning("sound: " + e.Message); }
	}

	// "Shout now": posts the planned shout – only when you click the button. Only chat channels are allowed
	// (/sh, /y, /s, /fc, /p …); a shout without a channel goes to the chat channel you have selected.
	private static readonly string[] ShoutCmds = { "/sh", "/shout", "/y", "/yell", "/s", "/say", "/fc", "/freecompany", "/p", "/party" };
	// A shout can be several chat messages, like a macro: one per line, and <wait.2> waits 2 seconds before the next.
	// A line without a channel uses the channel of the line before (/y line, then "more text" = /y more text).
	private static List<(string msg, double wait)> ShoutParts(string text)
	{
		var parts = new List<(string, double)>();
		double wait = 0;
		string chan = "";
		foreach (var piece in System.Text.RegularExpressions.Regex.Split(text.Replace("\r", ""), @"(<wait\.\d+(?:\.\d+)?>|\n)"))
		{
			var m = System.Text.RegularExpressions.Regex.Match(piece, @"^<wait\.(\d+(?:\.\d+)?)>$");
			if (m.Success) { wait += double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); continue; }
			string t = piece.Trim();
			if (t == "") continue;
			if (!t.StartsWith("/") && chan != "") t = chan + " " + t;
			if (t.StartsWith("/")) chan = t.Split(' ', 2)[0];
			while (System.Text.Encoding.UTF8.GetByteCount(t) > 500) t = t[..^1];
			parts.Add((t, parts.Count == 0 ? 0 : Math.Clamp(wait, 0.6, 60)));
			wait = 0;
		}
		return parts;
	}
	private static bool ShoutOk(string text)
	{
		var parts = ShoutParts(text);
		if (parts.Count == 0 || parts.Count > 10) return false;
		foreach (var (t, _) in parts)
		{
			if (!t.StartsWith("/")) continue;
			string cmd = t.Split(' ', 2)[0].ToLowerInvariant();
			if (!ShoutCmds.Contains(cmd) || t.Length <= cmd.Length + 1) return false;
		}
		return true;
	}
	private static string ShoutCount(string text) { int n = ShoutParts(text).Count; return n > 1 ? $" ({n} messages)" : ""; }
	private static unsafe void SendOne(string msg)
	{
		try
		{
			var u = Utf8String.FromString(ChatCmd.Local(msg));   // German / French / Japanese client: the command of that language
			UIModule.Instance()->ProcessChatBoxEntry(u);
			u->Dtor(true);
		}
		catch (Exception e) { Services.Log.Warning("shout: " + e.Message); Services.Chat.Print("[Venuekit] The shout could not be sent – please copy it."); }
	}
	// only on your click; the messages of one shout go out one after the other (with their waits)
	private static void SendShout(string text, bool echo = false)
	{
		if (!ShoutOk(text)) { Services.Chat.Print("[Venuekit] This shout can not be sent by the plugin – please copy it."); return; }
		var parts = ShoutParts(text);
		// preview: every message as /echo (only you see it)
		if (echo) parts = parts.Select(p => ("/echo " + (p.msg.StartsWith("/") ? (p.msg.Split(' ', 2).ElementAtOrDefault(1) ?? "") : p.msg), p.wait)).ToList();
		Task.Run(async () =>
		{
			foreach (var (msg, wait) in parts)
			{
				if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
				await Services.Framework.RunOnFrameworkThread(() => SendOne(msg));
			}
		});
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
		// plain "/random" (no max): only the roll is in the text – the game rolls 1–999
		if (nums.Count == 1 && !rm.Success) { roll = nums[0]; max = 999; return roll >= 1 && roll <= 999; }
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
			catch (Exception e) { _status = e.Message; Services.Log.Warning(e.Message); }
			finally { _busy = false; }
		});
	}

	// the login of a venue ended (owner removed you, logged out everywhere …) → only that venue is disconnected
	private void Dropped(Link l, string msg)
	{
		Services.Framework.RunOnFrameworkThread(() =>
		{
			_cfg.Links.Remove(l); _live.Remove(l.Slug);
			if (_view == l.Slug) _view = _cfg.Links.FirstOrDefault()?.Slug ?? "";
			Save();
			_status = l.Venue + ": " + msg;
		});
	}

	private void RefreshInfo()
	{
		string place = _place;
		var links = _cfg.Links.ToList();
		Run(async () =>
		{
			string err = "";
			foreach (var l in links)
			{
				try { await RefreshOne(l, place); }
				catch (VenuekitApi.ApiException e) when (e.Auth) { Dropped(l, e.Message); }
				catch (Exception e) { err = l.Venue + ": " + e.Message; Services.Log.Warning(err); }
			}
			_status = err;
		});
	}

	private async Task RefreshOne(Link l, string place)
	{
		JsonElement r = await _api.Call("plugStaffInfo", l.Slug, l.Key, place);
		var i = new Info { venue = Str(r, "venue"), me = Str(r, "me"), canPlace = Bool(r, "canPlace"), here = Bool(r, "here") };
		if (r.TryGetProperty("places", out var pl) && pl.ValueKind == JsonValueKind.Array)
			foreach (var p in pl.EnumerateArray()) i.places.Add((Str(p, "key"), Str(p, "label")));
		if (r.TryGetProperty("night", out var n) && n.ValueKind == JsonValueKind.Object)
			i.night = new Night { night = Str(n, "night"), start = n.GetProperty("start").GetInt64(), end = n.GetProperty("end").GetInt64(), open = Str(n, "open"), close = Str(n, "close"),
				closeAt = n.TryGetProperty("closeAt", out var ca) && ca.ValueKind == JsonValueKind.Number ? ca.GetInt64() : 0 };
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
		if (r.TryGetProperty("drinks", out var dk) && dk.ValueKind == JsonValueKind.Array)
			foreach (var x in dk.EnumerateArray())
			{
				var d = new Drink { id = Str(x, "id"), name = Str(x, "name"), cat = Str(x, "cat"), note = Str(x, "note") };
				if (x.TryGetProperty("ing", out var g) && g.ValueKind == JsonValueKind.Array) foreach (var t in g.EnumerateArray()) d.ing.Add(t.GetString() ?? "");
				if (x.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Array) foreach (var t in it.EnumerateArray()) d.items.Add(t.GetString() ?? "");
				i.drinks.Add(d);
			}
		if (r.TryGetProperty("stamps", out var st) && st.ValueKind == JsonValueKind.Object)
		{
			i.stampsOn = Bool(st, "on");
			if (st.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Number) i.stampMin = mn.GetInt32();
			if (st.TryGetProperty("chars", out var ch) && ch.ValueKind == JsonValueKind.Array) foreach (var h in ch.EnumerateArray()) i.chars.Add(h.GetString() ?? "");
			if (st.TryGetProperty("visits", out var vi) && vi.ValueKind == JsonValueKind.Object) foreach (var p in vi.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) i.visits[p.Name] = p.Value.GetInt32();
		}
		if (r.TryGetProperty("live", out var lv) && lv.ValueKind == JsonValueKind.Number) i.live = lv.GetInt32();
		i.buyout = ParseBuyout(r);
		i.logo = Str(r, "logo");
		i.canPay = Bool(r, "canPay");
		i.canBooster = Bool(r, "canBooster");
		i.routeOn = Bool(r, "routeOn");
		i.canAcc = Bool(r, "canAcc");
		if (r.TryGetProperty("tools", out var tl) && tl.ValueKind == JsonValueKind.Object) i.toolsShouts = Bool(tl, "shouts");
		if (r.TryGetProperty("countGil", out var cg) && cg.ValueKind == JsonValueKind.False) i.countGil = false;
		if (r.TryGetProperty("myPay", out var mp) && mp.ValueKind == JsonValueKind.Object)
			i.myPay = new MyPay { wage = Num(mp, "wage"), takings = Num(mp, "takings"), toPay = Num(mp, "toPay"), settled = Bool(mp, "settled"), currency = Str(mp, "currency") };
		if (r.TryGetProperty("tabs", out var tb) && tb.ValueKind == JsonValueKind.Array) { i.tabs = new HashSet<string>(); foreach (var t in tb.EnumerateArray()) i.tabs.Add(t.GetString() ?? ""); }
		if (r.TryGetProperty("income", out var ic) && ic.ValueKind == JsonValueKind.Array) foreach (var c2 in ic.EnumerateArray()) i.income.Add(c2.GetString() ?? "");
		if (r.TryGetProperty("incomeCat", out var icc) && icc.ValueKind == JsonValueKind.String) i.incomeCat = icc.GetString() ?? "";
		if (r.TryGetProperty("lineup", out var lu) && lu.ValueKind == JsonValueKind.Object && lu.TryGetProperty("sets", out var sets) && sets.ValueKind == JsonValueKind.Array)
		{
			i.lineupStart = lu.TryGetProperty("start", out var ls) && ls.ValueKind == JsonValueKind.Number ? ls.GetInt64() : 0;
			i.lineupEnd = lu.TryGetProperty("end", out var le) && le.ValueKind == JsonValueKind.Number ? le.GetInt64() : 0;
			foreach (var b in sets.EnumerateArray()) i.sets.Add((Str(b, "name"), Str(b, "genre"), b.GetProperty("start").GetInt64(), b.GetProperty("end").GetInt64(), Str(b, "twitch")));
		}
		var staff = new HashSet<string>();
		if (r.TryGetProperty("staff", out var sf) && sf.ValueKind == JsonValueKind.Array)
			foreach (var s in sf.EnumerateArray()) staff.Add(s.GetString() ?? "");
		await Services.Framework.RunOnFrameworkThread(() =>
		{
			var x = L(l);
			x.staff = staff; x.infoPlace = place; x.info = i;
			l.Venue = i.venue; l.Me = i.me;
		});
	}

	// how many guests are here right now → guest curve + live number (Tonight, Discord live board)
	private void SendNow(Link l, string night, int n)
	{
		string place = _place;
		Run(async () =>
		{
			try { JsonElement r = await _api.Call("plugStaffNow", l.Slug, l.Key, night, n, place); Info? i = L(l).info; if (i != null && r.TryGetProperty("live", out var lv)) i.live = lv.GetInt32(); }
			catch (VenuekitApi.ApiException e) when (e.Auth) { Dropped(l, e.Message); }
		});
	}

	private void SendCount(Link l, string night, int n)
	{
		string place = _place;
		Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("plugStaffGuests", l.Slug, l.Key, night, n, place);
				l.Sent = n; Save();
				Info? i = L(l).info;
				if (i != null) { i.count = r.GetProperty("guests").GetInt32(); i.countByPlugin = !Bool(r, "kept"); }
			}
			catch (VenuekitApi.ApiException e) when (e.Auth) { Dropped(l, e.Message); }
		});
	}

	// stamps go out on their own (not blocked by other requests); on a network error they are tried again later
	private void ReportStamp(Link l, string night, string hash, string name)
	{
		string place = _place;
		var x = L(l);
		_ = Task.Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("plugStaffStamp", l.Slug, l.Key, night, hash, place);
				if (Bool(r, "stamped")) lock (x.stamped) x.stamped.Insert(0, name);
			}
			catch (VenuekitApi.ApiException e) { Services.Log.Info("stamp: " + e.Message); }
			catch (Exception e)
			{
				Services.Log.Warning("stamp: " + e.Message);
				await Services.Framework.RunOnFrameworkThread(() => { l.StampDone.Remove(hash); x.stampFirst.Remove(hash); });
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
			var link = new Link { Key = Str(r, "key"), Slug = Str(r, "slug"), Venue = Str(r, "venue"), Me = Str(r, "me") };
			await Services.Framework.RunOnFrameworkThread(() =>
			{
				var old = _cfg.Links.FirstOrDefault(x => x.Slug == link.Slug);
				if (old != null) { old.Key = link.Key; old.Venue = link.Venue; old.Me = link.Me; }   // connected again (e.g. after "log out everywhere")
				else _cfg.Links.Add(link);
				_view = link.Slug; _adding = false; _code = ""; _status = ""; _nextInfo = DateTime.MinValue;
				Save();
			});
			Services.Chat.Print($"[Venuekit] Connected to {link.Venue} as {link.Me}.");
		});
	}

	private void SetPlace(Link l, bool remove)
	{
		string place = _place, label = _placeLabel;
		Run(async () =>
		{
			await _api.Call("plugStaffPlace", l.Slug, l.Key, place, label, remove);
			await RefreshOne(l, place);
		});
	}

	private void Unlink(Link l)
	{
		_cfg.Links.Remove(l); _live.Remove(l.Slug);
		_view = _cfg.Links.FirstOrDefault()?.Slug ?? "";
		Save();
		_ = Task.Run(async () => { try { await _api.Call("plugStaffUnlink", l.Slug, l.Key); } catch { } });
	}

	private static double Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
	private static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
	private static bool Bool(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

	// ====================== WINDOWS ======================
	private static readonly Vector4 Ice = new(0.55f, 0.85f, 1f, 1f), Fire = new(1f, 0.6f, 0.25f, 1f), Muted = new(0.65f, 0.65f, 0.7f, 1f), Good = new(0.45f, 0.9f, 0.55f, 1f);
	private int _tab = -1;
	private const float WrapW = 380;

	private void Draw()
	{
		DrawShoutPopup();
		DrawBooster();
		DrawBuyoutTimer();
		DrawGlow();
		_glow.Clear();          // the Bar tab fills it again while a drink is open
		if (!_open) return;
		ImGui.SetNextWindowSizeConstraints(new Vector2(400, 0), new Vector2(620, 900));
		if (!ImGui.Begin("Venuekit###venuekit-staff", ref _open, ImGuiWindowFlags.AlwaysAutoResize))
		{
			ImGui.End();
			return;
		}
		if (_cfg.Links.Count == 0 || _adding) DrawConnect();
		else
		{
			DrawVenuePicker();
			if (ImGui.BeginTabBar("vktabs"))
			{
				if (Tab("Venue", 0)) { DrawVenue(); ImGui.EndTabItem(); }
				if (Can("shouts") && Tab("Shouts", 1)) { DrawShouts(); ImGui.EndTabItem(); }
				if (Can("djs") && Tab("DJs", 5)) { DrawLineup(); ImGui.EndTabItem(); }
				if (Can("bar") && Tab("Bar", 4)) { DrawBar(); ImGui.EndTabItem(); }
				if (Can("door") && Tab("Door", 2)) { DrawDoor(); ImGui.EndTabItem(); }
				if (Can("raffle") && Tab("Raffle", 3)) { DrawRaffle(); ImGui.EndTabItem(); }
				if (Can("route") && (Viewed != null && L(Viewed).info?.routeOn == true) && Tab("Route", 8)) { DrawRoute(); ImGui.EndTabItem(); }
				if (CanPay() && Tab("Pay", 6)) { DrawPay(); ImGui.EndTabItem(); }
				if (CanAcc() && Tab("Accounting", 7)) { DrawAccounting(); ImGui.EndTabItem(); }
				ImGui.EndTabBar();
			}
			_tab = -1;
			DrawFooter();
		}
		string st = _status;
		if (st != "") { ImGui.Spacing(); Wrapped(Fire, st); }
		ImGui.End();
	}

	private Link? Viewed => _cfg.Links.FirstOrDefault(l => l.Slug == _view) ?? _cfg.Links.FirstOrDefault();

	private void DrawVenuePicker()
	{
		Link? v = Viewed, act = Active;
		if (v == null) return;
		string Label(Link l) => (l.Venue != "" ? l.Venue : l.Slug) + (act == l ? "  (you are here)" : "");
		DrawLogo(v, 20);
		if (_cfg.Links.Count == 1) { ImGui.TextColored(Ice, Label(v)); }
		else
		{
			ImGui.SetNextItemWidth(260);
			if (ImGui.BeginCombo("##venue", Label(v)))
			{
				foreach (var l in _cfg.Links)
				{
					DrawLogo(l, 16);
					if (ImGui.Selectable(Label(l) + "##v" + l.Slug, l == v)) _view = l.Slug;
				}
				ImGui.EndCombo();
			}
		}
		ImGui.SameLine();
		ImGui.TextColored(Muted, "· " + v.Me);
	}

	// small venue logo in front of the name (downloaded once, kept for the session)
	private readonly Dictionary<string, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap?> _logos = new();
	private readonly HttpClient _logoHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
	private void DrawLogo(Link l, float size)
	{
		string url = L(l).info?.logo ?? "";
		if (url == "") return;
		if (url.StartsWith("/")) url = _cfg.BaseUrl.TrimEnd('/') + url;
		if (!_logos.TryGetValue(url, out var tex))
		{
			_logos[url] = null;   // loading (or failed) – no logo until it is there
			_ = Task.Run(async () =>
			{
				try
				{
					byte[] bytes = await _logoHttp.GetByteArrayAsync(url);
					var wrap = await Services.TextureProvider.CreateFromImageAsync(bytes);
					await Services.Framework.RunOnFrameworkThread(() => _logos[url] = wrap);
				}
				catch (Exception e) { Services.Log.Info("logo: " + e.Message); }
			});
			return;
		}
		if (tex == null) return;
		float w = tex.Width >= tex.Height ? size : size * tex.Width / Math.Max(1, tex.Height);
		float h = tex.Height >= tex.Width ? size : size * tex.Height / Math.Max(1, tex.Width);
		ImGui.Image(tex.Handle, new Vector2(w, h));
		ImGui.SameLine();
	}

	// ---------- payouts (owner / managers / heads – same as Payroll → Payouts on the website) ----------
	private bool CanPay() { Link? v = Viewed; return v != null && L(v).info?.canPay == true; }
	private sealed class PayLine { public string person = "", name = "", ign = "", area = ""; public double nights, hours, total, open, carry, paidAmount, takings, kept; public bool paid, canUndo; }
	private sealed class PayWeek { public string week = "", label = "", prev = "", next = "", currency = ""; public List<PayLine> lines = new(); }
	private PayWeek? _pay;
	private string _paySlug = "", _payWeek = "";
	private DateTime _payAt = DateTime.MinValue;
	private static PayWeek ParsePay(JsonElement r)
	{
		var w = new PayWeek { week = Str(r, "week"), label = Str(r, "label"), prev = Str(r, "prev"), next = Str(r, "next"), currency = Str(r, "currency") };
		if (r.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array)
			foreach (var x in ls.EnumerateArray())
			{
				double N(string k) => x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
				w.lines.Add(new PayLine { person = Str(x, "person"), name = Str(x, "name"), ign = Str(x, "ign"), area = Str(x, "area"), nights = N("nights"), hours = N("hours"),
					total = N("total"), open = N("open"), carry = N("carry"), paidAmount = N("paidAmount"), takings = N("takings"), kept = N("kept"), paid = Bool(x, "paid"), canUndo = Bool(x, "canUndo") });
			}
		return w;
	}
	private void LoadPay(Link l, string week)
	{
		_paySlug = l.Slug; _payWeek = week;
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffPay", l.Slug, l.Key, week);
			var p = ParsePay(r);
			await Services.Framework.RunOnFrameworkThread(() => { _pay = p; _payWeek = p.week; });
		});
	}
	private void MarkPaid(Link l, PayLine x, bool paid)
	{
		string week = _pay?.week ?? "";
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffPayMark", l.Slug, l.Key, week, x.person, x.area, paid);
			var p = ParsePay(r);
			await Services.Framework.RunOnFrameworkThread(() => _pay = p);
		});
	}
	private static string Gil(double v, string cur) => $"{Math.Round(v):N0} {cur}";
	private void DrawPay()
	{
		Link? l = Viewed;
		if (l == null) return;
		if (_paySlug != l.Slug) { _pay = null; LoadPay(l, ""); _payAt = DateTime.UtcNow; }   // once per venue
		else if (_pay != null && !_busy && DateTime.UtcNow - _payAt > TimeSpan.FromSeconds(60)) { _payAt = DateTime.UtcNow; LoadPay(l, _pay.week); }   // stay in sync with the website and other managers
		var p = _pay;
		if (p == null) { ImGui.TextColored(Muted, _busy ? "Loading..." : "Could not load the payouts."); if (!_busy && ImGui.SmallButton("Try again##pt0")) LoadPay(l, ""); return; }
		if (_busy) ImGui.BeginDisabled();
		if (ImGui.SmallButton("<##pw")) LoadPay(l, p.prev);
		ImGui.SameLine();
		ImGui.TextColored(Ice, p.label);
		ImGui.SameLine();
		if (ImGui.SmallButton(">##nw")) LoadPay(l, p.next);
		ImGui.SameLine();
		if (ImGui.SmallButton("Refresh##pr")) LoadPay(l, p.week);
		if (_busy) ImGui.EndDisabled();
		if (p.lines.Count == 0) { ImGui.TextColored(Muted, "No payouts this week."); return; }
		double open = p.lines.Where(x => x.open > 0).Sum(x => x.open), owed = -p.lines.Where(x => x.open < 0).Sum(x => x.open);
		bool anyOpen = p.lines.Any(x => !x.paid && (x.open != 0 || x.kept != 0));
		string sum = (open > 0 ? $"Still to pay: {Gil(open, p.currency)}" : "") + (open > 0 && owed > 0 ? " · " : "") + (owed > 0 ? $"to receive: {Gil(owed, p.currency)}" : "");
		ImGui.TextColored(anyOpen ? Fire : Good, anyOpen ? (sum != "" ? sum : "Kept takings to settle") : "Everything is paid.");
		string area = null!;
		int n = 0;
		foreach (var x in p.lines)
		{
			if (x.area != area) { area = x.area; ImGui.Spacing(); ImGui.TextColored(Ice, area); }
			ImGui.Text(x.name);
			ImGui.SameLine();
			ImGui.TextColored(Muted, x.hours > 0 ? $"{x.hours:0.#} h" : x.nights > 0 ? $"{x.nights:0} nights" : "");
			ImGui.SameLine();
			bool kept = x.kept != 0 && !x.paid;    // "staff keep their takings": pay minus what they took in
			if (kept)
			{
				ImGui.TextColored(Muted, $"earned {Gil(x.open + x.kept, p.currency)} - kept {Gil(x.kept, p.currency)} =");
				ImGui.SameLine();
				if (x.open > 0) ImGui.TextColored(Fire, "pay " + Gil(x.open, p.currency));
				else if (x.open < 0) ImGui.TextColored(Fire, "gives you " + Gil(-x.open, p.currency));
				else ImGui.TextColored(Good, "even");
			}
			else if (x.open > 0) ImGui.TextColored(Fire, Gil(x.open, p.currency) + (x.carry > 0 ? $" (incl. {Gil(x.carry, p.currency)} from earlier)" : ""));
			else ImGui.TextColored(Good, x.paid ? $"paid {Gil(x.paidAmount, p.currency)}" : Gil(x.total, p.currency));
			ImGui.SameLine();
			if (_busy) ImGui.BeginDisabled();
			if ((x.open > 0 || kept) && ImGui.SmallButton((x.open > 0 ? "Mark paid" : x.open < 0 ? "Mark received" : "Mark settled") + "##mp" + n)) MarkPaid(l, x, true);
			else if (x.open <= 0 && !kept && x.canUndo && ImGui.SmallButton("Undo##mu" + n)) MarkPaid(l, x, false);
			if (_busy) ImGui.EndDisabled();
			if (x.ign != "" && x.open != 0 && !x.paid)
			{
				var pc = Services.ObjectTable.FirstOrDefault(o => o is IPlayerCharacter c && c.Name.TextValue.Equals(x.ign, StringComparison.OrdinalIgnoreCase));
				if (pc != null) { ImGui.SameLine(); if (ImGui.SmallButton("Target##pt" + n)) Services.TargetManager.Target = pc; }
			}
			ImGui.Dummy(Vector2.Zero);   // ends the row – one line per person, even when there is no button
			n++;
		}
		ImGui.Spacing();
		Wrapped(Muted, "Same payouts as on venuekit.club (Payroll > Payouts). “Target” selects the staff member if they are nearby – trade the gil yourself, then press “Mark paid” (or “Mark received” when they give the venue the rest of their takings).");
	}

	// tabs the owner allows for my areas (venue you are in, otherwise the one picked above)
	private bool Can(string tab, Link? l = null)
	{
		l ??= Active ?? Viewed;
		var t = l != null ? L(l).info?.tabs : null;
		return t == null || t.Contains(tab);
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
		ImGui.TextColored(Ice, _cfg.Links.Count == 0 ? "Connect to your Venuekit account" : "Connect another venue");
		Wrapped(Muted, "1. On venuekit.club log in to the venue > My profile > 'Make a connect code'.");
		Wrapped(Muted, "2. Enter the code here:");
		ImGui.SetNextItemWidth(160);
		ImGui.InputText("##code", ref _code, 12);
		ImGui.SameLine();
		bool can = !_busy && _code.Replace("-", "").Trim().Length == 8 && Services.ObjectTable.LocalPlayer != null;
		if (!can) ImGui.BeginDisabled();
		if (ImGui.Button(_busy ? "Connecting..." : "Connect")) Pair();
		if (!can) ImGui.EndDisabled();
		if (_cfg.Links.Count > 0) { ImGui.SameLine(); if (ImGui.Button("Cancel")) { _adding = false; _code = ""; } }
		Wrapped(Muted, "Working at several venues? Connect each of them – the plugin knows which venue you are in by its saved location.");
		ImGui.Spacing();
		if (ImGui.SmallButton("Open venuekit.club")) OpenUrl(_cfg.BaseUrl);
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
	}

	private void DrawVenue()
	{
		Link? l = Viewed;
		if (l == null) return;
		var x = L(l);
		Info? i = x.info;
		if (i == null) { ImGui.TextColored(Muted, _busy ? "Loading..." : "Waiting for the game..."); return; }

		bool here = i.here && x.infoPlace == _place && _place != "";
		Link? act = Active;
		if (here) ImGui.TextColored(Good, "You are at this venue.");
		else if (act != null) Wrapped(Muted, "You are at " + act.Venue + " right now – this venue does not count there.");
		else if (_place != "") Wrapped(Muted, _placeLabel + " – not saved for this venue.");
		else { ImGui.TextColored(Muted, "Not at the venue."); if (_placeWhy != "") { ImGui.SameLine(); ImGui.TextColored(new Vector4(0.45f, 0.45f, 0.5f, 1), "(" + _placeWhy + ")"); } }
		if (i.places.Count == 0)
			Wrapped(Fire, i.canPlace ? "No venue location saved yet – stand inside the venue and press the button below." : "The owner has not saved the venue location yet.");
		if (i.canPlace && _place != "" && (act == null || act == l))
		{
			bool saved = i.places.Any(p => p.key == _place);
			if (_busy) ImGui.BeginDisabled();
			if (!saved && ImGui.Button("Set this place as " + l.Venue)) SetPlace(l, false);
			if (saved && ImGui.Button("Remove this place")) SetPlace(l, true);
			if (_busy) ImGui.EndDisabled();
		}

		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Ice, "Guest counter");
		if (i.night == null) ImGui.TextColored(Muted, "The venue is not open right now.");
		else
		{
			ImGui.Text($"Tonight: {i.night.open}–{i.night.close}");
			int mine = l.CountNight == i.night.night ? x.seen.Count : 0;
			if (here && _present >= 0) ImGui.TextColored(Good, $"Right now: {_present} guests around you" + (i.live != null && i.live != _present ? $" (venue: {i.live})" : ""));
			else if (i.live != null) ImGui.TextColored(Good, $"Right now at the venue: {i.live} guests");
			ImGui.Text($"Guests you have seen tonight: {mine}");
			if (i.count != null) { ImGui.SameLine(); ImGui.TextColored(Muted, $"· on Venuekit: {i.count}" + (i.countByPlugin ? "" : " (typed in)")); }
			ImGui.TextColored(here ? Good : Muted, here ? "Counting..." : "Counts while you are at the venue.");
		}
		Wrapped(Muted, "Every staff member's plugin helps counting. Only the number is sent – never names. Only the saved location of a venue counts. Everybody inside counts – guests, staff and DJs.");

		if (i.stampsOn || i.chars.Count > 0)
		{
			ImGui.Spacing();
			ImGui.Separator();
			ImGui.TextColored(Ice, i.stampsOn ? "Stamp card" : "Regulars");
			if (!i.stampsOn) Wrapped(Muted, $"Guests who linked their character on venuekit.club are counted as a visit after {i.stampMin / 60} minutes – the Door tab shows your regulars.");
			else
			Wrapped(Muted, $"Guests who linked their character on venuekit.club get tonight's stamp after {i.stampMin / 60} minutes at the venue – automatically.");
			string[] st; lock (x.stamped) st = x.stamped.ToArray();
			if (st.Length > 0) Wrapped(Good, $"Stamped tonight ({st.Length}): " + string.Join(", ", st.Take(15)) + (st.Length > 15 ? " ..." : ""));
		}
	}

	private void DrawShouts()
	{
		bool multi = _cfg.Links.Count > 1;
		var all = _cfg.Links.Select(l => (l, i: L(l).info)).Where(t => t.i != null).ToList();
		var shifts = all.SelectMany(t => t.i!.shifts.Select(s => (t.l, s))).ToList();
		if (shifts.Count == 0) Wrapped(Muted, "You have no shift tonight – shout reminders come when you are on duty.");
		foreach (var (l, s) in shifts) ImGui.Text((multi ? l.Venue + ": " : "") + $"{s.area} · {s.pos}  {s.from}–{s.to}");
		ImGui.Spacing();
		var next = all.SelectMany(t => t.i!.shouts.SelectMany(s => s.due.Select(d => (t.l, s, d)))).Where(x => x.d > Now - 600).OrderBy(x => x.d).Take(12).ToList();
		if (shifts.Count > 0 && next.Count == 0) ImGui.TextColored(Muted, "No more shouts planned for you tonight.");
		int n = 0;
		foreach (var (l, s, d) in next)
		{
			ImGui.TextColored(d <= Now ? Fire : Muted, Clock(d) + (multi ? " " + l.Venue : ""));
			ImGui.SameLine();
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW - 110);
			ImGui.TextUnformatted(s.text);
			ImGui.PopTextWrapPos();
			ImGui.SameLine();
			if (ShoutOk(s.text)) { if (ImGui.SmallButton("Shout now" + ShoutCount(s.text) + "##shn" + n)) SendShout(s.text); ImGui.SameLine(); }
			if (ImGui.SmallButton("Copy##sh" + n++)) Copy(s.text, "Shout");
		}
		ImGui.Spacing();
		bool snd = _cfg.ShoutSound;
		if (ImGui.Checkbox("Sound with the reminder", ref snd)) { _cfg.ShoutSound = snd; Save(); }
		Wrapped(Muted, "Owners and heads plan the shouts on venuekit.club (Staff > Shouts). At the time you get a sound and a line in your chat – \"Shout now\" posts it. The plugin never sends anything by itself.");
		DrawShoutTest();
	}

	// ---------- test: every shout you plan or get, filled in for now – shown only to you (/echo) ----------
	private sealed class ShoutTest { public string text = "", note = ""; }
	private List<ShoutTest>? _shTest;
	private string _shTestVenue = "";
	private void DrawShoutTest()
	{
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Ice, "Test the shouts");
		Link? l = Viewed ?? _cfg.Links.FirstOrDefault();
		if (l == null) return;
		if (_busy) ImGui.BeginDisabled();
		if (ImGui.SmallButton(_shTest == null ? "Load the shouts to test##sht" : "Reload##sht"))
			Run(async () =>
			{
				var r = await _api.Call("plugStaffShoutTest", l.Slug, l.Key);
				var list = new List<ShoutTest>();
				if (r.ValueKind == JsonValueKind.Array) foreach (var x in r.EnumerateArray()) list.Add(new ShoutTest { text = Str(x, "text"), note = Str(x, "note") });
				await Services.Framework.RunOnFrameworkThread(() => { _shTest = list; _shTestVenue = l.Venue; });
			});
		if (_busy) ImGui.EndDisabled();
		ImGui.SameLine();
		ImGui.TextColored(Muted, "\"Preview\" shows a shout only to you (/echo) – with its waits, nothing goes to the chat.");
		if (_shTest == null) return;
		if (_shTest.Count == 0) { ImGui.TextColored(Muted, "No shouts planned" + (_cfg.Links.Count > 1 ? " at " + _shTestVenue : "") + "."); return; }
		int n = 0;
		foreach (var t in _shTest)
		{
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW);
			ImGui.TextUnformatted(t.text);
			if (t.note != "") ImGui.TextColored(Muted, t.note);
			ImGui.PopTextWrapPos();
			if (ImGui.SmallButton("Preview" + ShoutCount(t.text) + "##shp" + n)) SendShout(t.text, true);
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy##shc" + n)) Copy(t.text, "Shout");
			n++;
			ImGui.Spacing();
		}
	}

	private void DrawShoutPopup()
	{
		if (_pending.Count == 0 || Now < _snoozeUntil) return;
		Pending p = _pending[0];
		ImGui.SetNextWindowSizeConstraints(new Vector2(360, 0), new Vector2(560, 400));
		bool keep = true;
		if (ImGui.Begin("Venuekit – time to shout!###venuekit-shout", ref keep, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
		{
			ImGui.TextColored(Fire, (_cfg.Links.Count > 1 ? p.venue + " · " : "") + "Shout (" + Clock(p.due) + ")" + (_pending.Count > 1 ? $"  +{_pending.Count - 1} more" : ""));
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 400);
			ImGui.TextUnformatted(p.text);
			ImGui.PopTextWrapPos();
			ImGui.Spacing();
			if (ShoutOk(p.text)) { if (ImGui.Button("Shout now" + ShoutCount(p.text))) { SendShout(p.text); ShoutDone(p); } ImGui.SameLine(); }
			if (ImGui.Button("Copy text")) { Copy(p.text, "Shout"); ShoutDone(p); }
			ImGui.SameLine();
			if (ImGui.Button("Done")) ShoutDone(p);
			ImGui.SameLine();
			if (ImGui.Button("Remind me in 5 min")) _snoozeUntil = Now + 300;
			ImGui.TextColored(Muted, p.text.TrimStart().StartsWith("/") ? "\"Shout now\" posts it right away." : "\"Shout now\" posts it in the chat channel you have selected.");
		}
		ImGui.End();
		if (!keep) ShoutDone(p);
	}

	// ---------- Bar: drinks of the venue you are in (or the one picked above) – click a drink for its ingredients ----------
	private string _barSearch = "", _barOpen = "";
	private void DrawBar()
	{
		Link? l = Active ?? Viewed;
		if (l == null) return;
		Info? i = L(l).info;
		if (i == null) { ImGui.TextColored(Muted, "Loading..."); return; }
		if (_cfg.Links.Count > 1) ImGui.TextColored(Muted, "Bar of " + l.Venue);
		if (ImGui.CollapsingHeader("Bar buyout" + (i.buyout != null ? " – FREE BAR" : ""), i.buyout != null ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) DrawBuyout(l, i);
		if (ImGui.CollapsingHeader($"Orders ({_orders.Count(o => !o.done)})", ImGuiTreeNodeFlags.DefaultOpen)) DrawOrders(i);
		if (i.income.Count > 0 && ImGui.CollapsingHeader("Gil received tonight")) DrawIncome(l, i);
		if (!ImGui.CollapsingHeader("Menu", ImGuiTreeNodeFlags.DefaultOpen)) return;
		if (i.drinks.Count == 0) { Wrapped(Muted, "No drinks yet – the owner or a head adds them on venuekit.club (Staff > Bar menu)."); return; }
		ImGui.SetNextItemWidth(220);
		ImGui.InputTextWithHint("##barsearch", "Search a drink or ingredient", ref _barSearch, 40);
		string q = _barSearch.Trim().ToLowerInvariant();
		var list = i.drinks.Where(d => q == "" || d.name.ToLowerInvariant().Contains(q) || d.ing.Any(x => x.ToLowerInvariant().Contains(q))).ToList();
		if (list.Count == 0) ImGui.TextColored(Muted, "Nothing found.");
		string cat = null!;
		foreach (var d in list)
		{
			if (d.cat != cat) { cat = d.cat; if (cat != "") { ImGui.Spacing(); ImGui.TextColored(Ice, cat); } }
			bool open = _barOpen == d.id;
			if (ImGui.Selectable((open ? "v  " : ">  ") + d.name + "##dr" + d.id, open)) _barOpen = open ? "" : d.id;
			if (!open) continue;
			ImGui.Indent(18);
			foreach (var g in d.ing) ImGui.BulletText(g);
			if (d.items.Count > 0)
			{
				ImGui.TextColored(Ice, "In-game items:");
				foreach (var line in d.items) DrawItem(line);
			}
			if (d.note != "") Wrapped(Muted, d.note);
			ImGui.Unindent(18);
			ImGui.Spacing();
		}
	}

	// ---------- bar buyout: the bar is paid for x hours – every staff plugin at the venue shows the countdown ----------
	private sealed class Buyout { public long start, end; public string by = "", note = ""; }
	private static Buyout? ParseBuyout(JsonElement r)
	{
		if (!r.TryGetProperty("buyout", out var b) || b.ValueKind != JsonValueKind.Object) return null;
		return new Buyout { start = b.GetProperty("start").GetInt64(), end = b.GetProperty("end").GetInt64(), by = Str(b, "by"), note = Str(b, "note") };
	}
	private static string Left(long sec) { sec = Math.Max(0, sec); return sec >= 3600 ? $"{sec / 3600}:{sec % 3600 / 60:00}:{sec % 60:00}" : $"{sec / 60}:{sec % 60:00}"; }

	private float _boHours = 2f;
	private string _boNote = "";
	private bool _boTimer = true;
	private void DrawBuyout(Link l, Info i)
	{
		var b = i.buyout;
		long now = Now;
		if (b != null && b.end > now)
		{
			ImGui.TextColored(Fire, $"FREE BAR – {Left(b.end - now)} left");
			ImGui.SameLine();
			ImGui.TextColored(Muted, $"(until {Clock(b.end)})");
			if (b.note != "") ImGui.Text(b.note);
			ImGui.TextColored(Muted, $"Started {Clock(b.start)} by {b.by}");
			if (_busy) ImGui.BeginDisabled();
			if (ImGui.SmallButton("+15 min")) BuyoutCall(l, 0, "", 15, false);
			ImGui.SameLine();
			if (ImGui.SmallButton("+30 min")) BuyoutCall(l, 0, "", 30, false);
			ImGui.SameLine();
			if (ImGui.SmallButton("End now")) BuyoutCall(l, 0, "", 0, true);
			if (_busy) ImGui.EndDisabled();
			ImGui.Checkbox("Show the timer on screen", ref _boTimer);
		}
		else
		{
			Wrapped(Muted, "Someone bought out the bar? Start the countdown – every bartender with the plugin sees it, with a sound at the start, 5 minutes before the end and at the end.");
			ImGui.SetNextItemWidth(110);
			ImGui.InputFloat("hours##bo", ref _boHours, 0.5f, 1f, "%.1f");
			_boHours = Math.Clamp(_boHours, 0.25f, 12f);
			ImGui.SetNextItemWidth(WrapW - 120);
			ImGui.InputTextWithHint("##bonote", "Note (optional), e.g. Birthday party", ref _boNote, 60);
			if (_busy) ImGui.BeginDisabled();
			if (ImGui.Button($"Start buyout ({_boHours:0.#} h)")) BuyoutCall(l, (int)Math.Round(_boHours * 60), _boNote, 0, false);
			if (_busy) ImGui.EndDisabled();
		}
		ImGui.Spacing();
	}

	private void BuyoutCall(Link l, int minutes, string note, int add, bool stop)
	{
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffBuyout", l.Slug, l.Key, minutes, note, add, stop);
			var b = ParseBuyout(r);
			await Services.Framework.RunOnFrameworkThread(() => { var i = L(l).info; if (i != null) i.buyout = b; if (!stop) _boNote = ""; });
		});
	}

	// every minute at the venue: is there a buyout? (others may have started it)
	private DateTime _nextPulse = DateTime.MinValue;
	private void Pulse()
	{
		Link? l = Active;
		if (l == null || _busy || DateTime.UtcNow < _nextPulse) return;
		_nextPulse = DateTime.UtcNow.AddSeconds(60);
		Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("plugStaffPulse", l.Slug, l.Key);
				var b = ParseBuyout(r);
				int? live = r.TryGetProperty("live", out var lv) && lv.ValueKind == JsonValueKind.Number ? lv.GetInt32() : null;
				await Services.Framework.RunOnFrameworkThread(() => { var i = L(l).info; if (i != null) { i.buyout = b; i.live = live; } });
			}
			catch (VenuekitApi.ApiException e) when (e.Auth) { Dropped(l, e.Message); }
		});
	}

	// sounds: start · 5 minutes before the end · end (once each)
	private long _boSeen, _boWarned, _boEnded;
	private Buyout? _boLast;
	private void CheckBuyout()
	{
		Link? l = Active;
		var b = l != null && Can("bar", l) ? L(l).info?.buyout : null;
		long now = Now;
		if (b != null && b.end > now)
		{
			if (_boSeen != b.start) { _boSeen = b.start; _boWarned = 0; PlaySound(); Services.Chat.Print($"[Venuekit] Bar buyout: FREE BAR until {Clock(b.end)}" + (b.note != "" ? $" – {b.note}" : "") + "."); }
			if (b.end - now <= 300 && _boWarned != b.end) { _boWarned = b.end; PlaySound(); Services.Chat.Print("[Venuekit] Bar buyout ends in 5 minutes."); }
			_boLast = b;
		}
		else if (_boLast != null && _boEnded != _boLast.start)
		{
			_boEnded = _boLast.start;
			if (now - _boLast.end < 600 || b == null) { PlaySound(); Services.Chat.Print("[Venuekit] Bar buyout is over – drinks are paid again."); }
			_boLast = null;
		}
	}

	private void DrawBuyoutTimer()
	{
		if (!_boTimer) return;
		Link? l = Active;
		var b = l != null && Can("bar", l) ? L(l).info?.buyout : null;
		long now = Now;
		if (b == null || b.end <= now) return;
		ImGui.SetNextWindowBgAlpha(0.75f);
		if (ImGui.Begin("Free bar###venuekit-buyout", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing))
		{
			ImGui.TextColored(b.end - now <= 300 ? Fire : Good, $"FREE BAR  {Left(b.end - now)}");
			if (b.note != "") ImGui.TextColored(Muted, b.note);
		}
		ImGui.End();
	}

	// ---------- order list (only on this PC) ----------
	private sealed class Order { public string guest = "", drink = ""; public long at; public bool done; }
	private readonly List<Order> _orders = new();
	private string _orderGuest = "";
	private int _orderDrink;
	private void DrawOrders(Info i)
	{
		ImGui.SetNextItemWidth(150);
		ImGui.InputTextWithHint("##og", "Guest", ref _orderGuest, 40);
		ImGui.SameLine();
		if (ImGui.SmallButton("Target")) { var t = Services.TargetManager.Target; if (t is IPlayerCharacter pc) _orderGuest = pc.Name.TextValue; }
		ImGui.SameLine();
		string[] names = i.drinks.Select(d => d.name).ToArray();
		if (names.Length > 0)
		{
			_orderDrink = Math.Clamp(_orderDrink, 0, names.Length - 1);
			ImGui.SetNextItemWidth(150);
			ImGui.Combo("##od", ref _orderDrink, names, names.Length);
			ImGui.SameLine();
		}
		bool can = _orderGuest.Trim() != "" && names.Length > 0;
		if (!can) ImGui.BeginDisabled();
		if (ImGui.SmallButton("Add")) { _orders.Add(new Order { guest = _orderGuest.Trim(), drink = names[_orderDrink], at = Now }); _orderGuest = ""; }
		if (!can) ImGui.EndDisabled();
		int n = 0;
		foreach (var o in _orders.ToList())
		{
			bool d = o.done;
			if (ImGui.Checkbox($"##ok{n}", ref d)) o.done = d;
			ImGui.SameLine();
			ImGui.TextColored(o.done ? Muted : Ice, Clock(o.at));
			ImGui.SameLine();
			ImGui.TextColored(o.done ? Muted : new Vector4(1, 1, 1, 1), $"{o.guest} – {o.drink}");
			ImGui.SameLine();
			if (ImGui.SmallButton("Open##oo" + n)) { var dr = i.drinks.FirstOrDefault(x => x.name == o.drink); if (dr != null) _barOpen = dr.id; }
			ImGui.SameLine();
			if (ImGui.SmallButton("x##ox" + n)) _orders.Remove(o);
			n++;
		}
		if (_orders.Any(o => o.done) && ImGui.SmallButton("Remove done")) _orders.RemoveAll(o => o.done);
		ImGui.Spacing();
	}

	// ---------- gil received in trades → payroll accounting (totals per category only) ----------
	// your area on venuekit.club decides it (barkeepers → "Bar"); older server: "Bar" or the first category
	private static string IncomeCat(Info i) =>
		i.incomeCat != "" && i.income.Contains(i.incomeCat) ? i.incomeCat : i.income.FirstOrDefault(c => c.Equals("Bar", StringComparison.OrdinalIgnoreCase)) ?? i.income.FirstOrDefault() ?? "";
	private string TipCat(Info i) => i.income.FirstOrDefault(c => c.Equals("Tips", StringComparison.OrdinalIgnoreCase) || c.Equals("Tip", StringComparison.OrdinalIgnoreCase)) ?? "";
	private int _addGil;
	private void DrawIncome(Link l, Info i)
	{
		string tipCat = TipCat(i);
		string[] cats = i.income.Concat(new[] { "Ignore" }).ToArray();
		Wrapped(Muted, $"Every trade in which you receive gil at the venue shows up here and counts as {IncomeCat(i)} – change single trades below if needed. Only the totals per category go to Venuekit (accounting), no names.");
		if (!i.countGil) { ImGui.TextColored(Muted, "Gil you receive is not counted at this venue (your area is not ticked under \"Gil received\" on venuekit.club → Plugin)."); return; }
		// a trade the plugin missed: add it by hand
		if (i.night != null)
		{
			ImGui.SetNextItemWidth(120);
			ImGui.InputInt("##addgil", ref _addGil, 0);
			ImGui.SameLine();
			if (ImGui.Button("Add missed gil") && _addGil > 0)
			{
				if (l.IncomeNight != i.night.night) { l.IncomeNight = i.night.night; l.Income.Clear(); l.IncomeSent = ""; }
				l.Income.Add(new IncomeEntry { At = Now, Amount = _addGil, Partner = "(added by hand)", Cat = IncomeCat(i) });
				Save(); _addGil = 0;
			}
			if (ImGui.IsItemHovered()) ImGui.SetTooltip("A trade that did not show up here? Enter the gil and add it – it counts like a trade.");
		}
		if (l.IncomeNight != (i.night?.night ?? "") || l.Income.Count == 0) { ImGui.TextColored(Muted, "No gil received tonight yet."); return; }
		int n = 0;
		foreach (var e in l.Income.ToList())
		{
			ImGui.TextColored(Muted, Clock(e.At));
			ImGui.SameLine();
			ImGui.Text($"{e.Amount:N0} gil");
			ImGui.SameLine();
			ImGui.TextColored(Muted, e.Partner);
			ImGui.SameLine();
			int ci = e.Cat == "" ? cats.Length - 1 : Math.Max(0, Array.IndexOf(cats, e.Cat));
			ImGui.SetNextItemWidth(90);
			if (ImGui.Combo("##ic" + n, ref ci, cats, cats.Length)) { e.Cat = ci == cats.Length - 1 ? "" : cats[ci]; Save(); }
			if (tipCat != "" && e.Cat != "" && e.Cat != tipCat)
			{
				ImGui.SameLine();
				bool ti = e.TipIncluded;
				if (ImGui.Checkbox("Tip included##it" + n, ref ti)) { e.TipIncluded = ti; Save(); }
				if (e.TipIncluded)
				{
					ImGui.SameLine();
					ImGui.SetNextItemWidth(90);
					int tip = (int)Math.Min(e.Tip, int.MaxValue);
					if (ImGui.InputInt("##tip" + n, ref tip, 0)) { e.Tip = Math.Clamp(tip, 0, e.Amount); Save(); }
				}
			}
			n++;
		}
		var t = IncomeTotals(l, i);
		ImGui.Spacing();
		ImGui.TextColored(Good, "Tonight: " + (t.Count == 0 ? "nothing" : string.Join(" · ", t.Select(kv => $"{kv.Key} {kv.Value:N0}"))));
		// the venue lets staff keep their takings: what is left after the wage (from the website's payroll, this week)
		var mp = i.myPay;
		if (mp != null)
		{
			ImGui.Spacing();
			if (mp.settled) ImGui.TextColored(Good, "Your pay this week is settled.");
			else if (Math.Round(mp.toPay) < 0) ImGui.TextColored(Fire, $"After your wage: give {Gil(-mp.toPay, mp.currency)} to the venue");
			else if (Math.Round(mp.toPay) > 0) ImGui.TextColored(Fire, $"After your takings: the venue still pays you {Gil(mp.toPay, mp.currency)}");
			else ImGui.TextColored(Good, "Your wage and takings are even – nothing to give.");
			Wrapped(Muted, $"This week: wage {Gil(mp.wage, mp.currency)} · takings {Gil(mp.takings, mp.currency)} (tips stay with you). Updates every few minutes.");
		}
	}

	private Dictionary<string, long> IncomeTotals(Link l, Info i)
	{
		string tipCat = TipCat(i);
		var t = new Dictionary<string, long>();
		void Add(string c, long v) { if (c == "" || v <= 0 || !i.income.Contains(c)) return; t[c] = (t.TryGetValue(c, out var o) ? o : 0) + v; }
		foreach (var e in l.Income)
		{
			if (e.Cat == "") continue;
			long tip = e.TipIncluded && tipCat != "" && e.Cat != tipCat ? Math.Clamp(e.Tip, 0, e.Amount) : 0;
			Add(e.Cat, e.Amount - tip);
			Add(tipCat, tip);
		}
		return t;
	}

	// trade window watch (every frame, cheap): gil when it opened → gil a moment after it closed
	private bool _tradeOpen;
	private long _tradeGil, _tradeCheckAt;
	private string _tradePartner = "", _curWho = "";
	private int _curScan;

	// the name of the trade partner, read from the trade window itself: every text in the window is compared with the players
	// standing next to you – works in every client language and no matter whom you have targeted. Stays on this PC (never sent).
	private unsafe string TradeName(AtkUnitBase* unit)
	{
		try
		{
			var me = Services.ObjectTable.LocalPlayer;
			if (me == null) return "";
			var near = new HashSet<string>();
			foreach (var o in Services.ObjectTable)
				if (o is IPlayerCharacter pc && pc.Address != me.Address && Vector3.Distance(pc.Position, me.Position) <= 8f) near.Add(Norm(pc.Name.TextValue));
			if (near.Count == 0) return "";
			return FindName(&unit->UldManager, near, 0);
		}
		catch { return ""; }
	}
	private static unsafe string FindName(AtkUldManager* m, HashSet<string> near, int depth)
	{
		if (m == null || m->NodeList == null || depth > 3) return "";
		for (int k = 0; k < m->NodeListCount; k++)
		{
			var n = m->NodeList[k];
			if (n == null) continue;
			if (n->Type == NodeType.Text)
			{
				string t = Norm(((AtkTextNode*)n)->NodeText.ToString());
				if (t != "" && near.Contains(t)) return t;
				if (t.Length < 60) { var hit = near.FirstOrDefault(nm => t.Contains(nm)); if (hit != null) return hit; }   // e.g. "Trade with Name"
			}
			else if ((int)n->Type >= 1000)
			{
				var c = ((AtkComponentNode*)n)->Component;
				if (c != null) { string r = FindName(&c->UldManager, near, depth + 1); if (r != "") return r; }
			}
		}
		return "";
	}
	private static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();

	private unsafe void WatchTrade()
	{
		try
		{
			var stage = AtkStage.Instance();
			if (stage == null || stage->RaptureAtkUnitManager == null) return;
			var unit = stage->RaptureAtkUnitManager->GetAddonByName("Trade");
			bool open = unit != null && unit->IsVisible;
			var inv = InventoryManager.Instance();
			if (inv == null) return;
			if (open && !_tradeOpen) { _curWho = ""; _curScan = 0; }
			if (open && _curWho == "" && _curScan++ % 10 == 0) _curWho = TradeName(unit);   // the name shows a few frames after the window opens
			if (!open && _tradeOpen)
			{
				if (_curWho == "")
				{
					// window name not found: fall back to your target, but only if it stands right next to you
					var me = Services.ObjectTable.LocalPlayer;
					if (Services.TargetManager.Target is IPlayerCharacter pc && me != null && Vector3.Distance(pc.Position, me.Position) <= 5f) _curWho = Norm(pc.Name.TextValue);
				}
				if (_tradeCheckAt > 0)
				{
					// the next trade opened before the gil of the last one was counted (fast trades, e.g. 3 × 1,000,000):
					// keep the gil from before the FIRST trade – the check after the last trade counts them all together
					if (_curWho != _tradePartner) _tradePartner = "";
				}
				else _tradePartner = _curWho;
				_tradeCheckAt = Environment.TickCount64 + 2500;   // gil arrives a moment after the window closes
			}
			if (open && !_tradeOpen && _tradeCheckAt == 0) _tradeGil = Gil(inv);
			_tradeOpen = open;
			if (_tradeCheckAt > 0 && !open && Environment.TickCount64 >= _tradeCheckAt)
			{
				_tradeCheckAt = 0;
				long diff = Gil(inv) - _tradeGil;
				if (diff > 0) TradeReceived(diff, _tradePartner);
			}
		}
		catch (Exception e) { Services.Log.Warning("trade: " + e.Message); }
	}

	private static unsafe long Gil(InventoryManager* inv)
	{
		long g = 0;
		try { var c = inv->GetInventoryContainer(InventoryType.Currency); if (c != null) { var sl = c->GetInventorySlot(0); if (sl != null && sl->ItemId == 1) g = sl->Quantity; } } catch { }
		if (g == 0) try { g = inv->GetInventoryItemCount(1); } catch { }
		return g;
	}

	private void TradeReceived(long amount, string partner)
	{
		Link? l = Active;
		string why(string r) { Services.Chat.Print($"[Venuekit] {amount:N0} gil received – not counted: {r}"); return r; }
		if (l == null) return;   // not at one of your venues: gil from anywhere else is none of Venuekit's business – no message
		Info? i = L(l).info;
		if (i == null) { why("Venuekit has not answered yet."); return; }
		if (!Can("bar", l)) return;   // only staff who see the Bar tab count gil
		if (i.income.Count == 0) { why("Payroll is not active at " + l.Venue + "."); return; }
		if (i.night == null) { why(l.Venue + " is not open right now (opening hours on venuekit.club)."); return; }
		if (l.IncomeNight != i.night.night) { l.IncomeNight = i.night.night; l.Income.Clear(); l.IncomeSent = ""; }
		if (!i.countGil) return;   // the venue does not count gil you receive (e.g. Management collecting the takings) – venuekit.club → Plugin
		// gil from a colleague (handing over takings, the owner paying wages …) is not money from guests
		if (partner != "" && IsStaff(L(l), partner)) { why($"it came from {partner}, a member of {l.Venue} – gil between staff does not count as takings."); return; }
		string cat = IncomeCat(i);
		l.Income.Add(new IncomeEntry { At = Now, Amount = amount, Partner = partner, Cat = cat });
		Save();
		Services.Chat.Print($"[Venuekit] {amount:N0} gil received" + (partner != "" ? $" from {partner}" : "") + (cat != "" ? $" – counted as {cat} (/vk bar to change)." : "."));
	}

	// send the totals when they changed (at most every 30 s)
	private DateTime _nextIncome = DateTime.MinValue;
	private void SyncIncome()
	{
		if (DateTime.UtcNow < _nextIncome || _busy) return;
		foreach (var l in _cfg.Links)
		{
			Info? i = L(l).info;
			if (i?.night == null || i.income.Count == 0 || l.IncomeNight != i.night.night) continue;
			var t = IncomeTotals(l, i);
			string sig = string.Join(";", t.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value));
			if (sig == l.IncomeSent) continue;
			_nextIncome = DateTime.UtcNow.AddSeconds(30);
			string night = i.night.night;
			Run(async () =>
			{
				try { await _api.Call("plugStaffIncome", l.Slug, l.Key, night, t); l.IncomeSent = sig; Save(); }
				catch (VenuekitApi.ApiException e) when (e.Auth) { Dropped(l, e.Message); }
			});
			return;
		}
	}

	// ---------- DJ lineup tonight ----------
	private void DrawLineup()
	{
		Link? l = Active ?? Viewed;
		if (l == null) return;
		Info? i = L(l).info;
		if (i == null) { ImGui.TextColored(Muted, "Loading..."); return; }
		if (_cfg.Links.Count > 1) ImGui.TextColored(Muted, "Lineup of " + l.Venue);
		long now = Now;
		if (i.sets.Count == 0) { ImGui.TextColored(Muted, "No DJ sets tonight."); }
		int n = 0;
		var cur = i.sets.FirstOrDefault(x => x.start <= now && now < x.end);
		var next = i.sets.FirstOrDefault(x => x.start > now);
		if (cur.name != null) ImGui.TextColored(Fire, $"Live now: {cur.name}" + (cur.genre != "" ? $" · {cur.genre}" : "") + $" (until {Clock(cur.end)})");
		if (next.name != null) ImGui.TextColored(Ice, $"Next: {next.name} in {Mins(next.start - now)}");
		ImGui.Spacing();
		foreach (var x in i.sets)
		{
			bool live = x.start <= now && now < x.end, past = x.end <= now;
			var col = live ? Fire : past ? Muted : new Vector4(1, 1, 1, 1);
			ImGui.TextColored(col, $"{Clock(x.start)}–{Clock(x.end)}  {x.name}" + (x.genre != "" ? $" · {x.genre}" : ""));
			if (x.twitch != "")
			{
				ImGui.SameLine();
				if (ImGui.SmallButton("Copy Twitch##tw" + n)) Copy(x.twitch, "Twitch link of " + x.name);
			}
			n++;
		}
		if (i.night != null)
		{
			ImGui.Spacing();
			long close = i.night.closeAt > 0 ? i.night.closeAt : i.night.end;
			ImGui.TextColored(Muted, now < close ? $"Closing at {Clock(close)} (in {Mins(close - now)})" : "Closing time has passed.");
		}
	}
	private static string Mins(long sec) { long m = Math.Max(0, sec) / 60; return m >= 60 ? $"{m / 60} h {m % 60} min" : $"{m} min"; }

	// "2x Cherry Blossom Cocktail" → amount + the game item (English name, shown in your client language, with icon and how many you carry)
	private sealed class GameItem { public uint id; public uint icon; public string name = ""; }
	private readonly Dictionary<string, GameItem?> _items = new();
	private static readonly Regex Amount = new(@"^\s*(\d+)\s*[x×]\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
	private GameItem? FindItem(string name)
	{
		string key = name.Trim().ToLowerInvariant();
		if (_items.TryGetValue(key, out var hit)) return hit;
		GameItem? found = null;
		try
		{
			var en = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
			foreach (var row in en)
			{
				if (!string.Equals(row.Name.ExtractText(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
				string local = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(row.RowId)?.Name.ExtractText() ?? row.Name.ExtractText();
				found = new GameItem { id = row.RowId, icon = row.Icon, name = local };
				break;
			}
		}
		catch (Exception e) { Services.Log.Warning("item: " + e.Message); }
		_items[key] = found;
		return found;
	}

	private unsafe void DrawItem(string line)
	{
		var m = Amount.Match(line);
		string amount = m.Success ? m.Groups[1].Value + "x " : "";
		string name = m.Success ? line[m.Length..] : line;
		var it = FindItem(name);
		if (it == null) { ImGui.BulletText(line); return; }
		try
		{
			var tex = Services.TextureProvider.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup(it.icon)).GetWrapOrEmpty();
			ImGui.Image(tex.Handle, new Vector2(22, 22));
			ImGui.SameLine();
		}
		catch { }
		ImGui.Text(amount + it.name);
		var where = ItemPlaces(it.id);
		ImGui.SameLine();
		if (where.Count == 0) { ImGui.TextColored(Fire, "(not in your inventory)"); return; }
		int have = where.Sum(w => w.qty);
		ImGui.TextColored(Good, $"(you have {have})");
		ImGui.Indent(26);
		ImGui.TextColored(Muted, string.Join(" · ", where.Take(4).Select(w => $"Bag {w.bag + 1}, slot {w.slot + 1}")) + (where.Count > 4 ? " ..." : ""));
		ImGui.Unindent(26);
		_glow.Add(it.icon);
		_glow.Add(it.icon + 1000000);   // HQ icon
	}

	// where an item lies in your 4 inventory bags
	private static unsafe List<(int bag, int slot, int qty)> ItemPlaces(uint itemId)
	{
		var list = new List<(int, int, int)>();
		try
		{
			var inv = InventoryManager.Instance();
			if (inv == null) return list;
			for (int b = 0; b < 4; b++)
			{
				var c = inv->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + b));
				if (c == null) continue;
				for (int i = 0; i < c->Size; i++)
				{
					var slot = c->GetInventorySlot(i);
					if (slot != null && slot->ItemId == itemId && slot->Quantity > 0) list.Add((b, i, (int)slot->Quantity));
				}
			}
		}
		catch (Exception e) { Services.Log.Warning("inventory: " + e.Message); }
		return list;
	}

	// ---------- glowing frame around the inventory fields of the opened drink's items (only drawn on your screen) ----------
	private readonly HashSet<uint> _glow = new();     // icon ids to highlight (filled while the Bar tab draws the opened drink)
	private static readonly string[] GridAddons = { "InventoryGrid", "InventoryGrid0", "InventoryGrid1", "InventoryGrid2", "InventoryGrid3",
		"InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E" };

	private unsafe void DrawGlow()
	{
		if (_glow.Count == 0) return;
		try
		{
			var stage = AtkStage.Instance();
			if (stage == null || stage->RaptureAtkUnitManager == null) return;
			var dl = ImGui.GetForegroundDrawList();
			Vector2 vp = ImGui.GetMainViewport().Pos;
			float pulse = 0.55f + 0.45f * (float)Math.Sin(Environment.TickCount64 / 180.0);
			foreach (string name in GridAddons)
			{
				var unit = stage->RaptureAtkUnitManager->GetAddonByName(name);
				if (unit == null || !unit->IsVisible) continue;
				float sc = unit->Scale;
				for (int n = 0; n < unit->UldManager.NodeListCount; n++)
				{
					AtkResNode* node = unit->UldManager.NodeList[n];
					if (node == null || (int)node->Type < 1000 || !node->IsVisible()) continue;
					var comp = ((AtkComponentNode*)node)->Component;
					if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
					var icon = ((AtkComponentDragDrop*)comp)->AtkComponentIcon;
					if (icon == null || !_glow.Contains((uint)icon->IconId)) continue;
					Vector2 a = vp + new Vector2(node->ScreenX, node->ScreenY);
					Vector2 b = a + new Vector2(node->Width * sc, node->Height * sc);
					uint col = ImGui.GetColorU32(new Vector4(0.45f, 0.9f, 1f, pulse));
					uint halo = ImGui.GetColorU32(new Vector4(0.45f, 0.9f, 1f, pulse * 0.35f));
					dl.AddRect(a - new Vector2(3, 3), b + new Vector2(3, 3), halo, 6f, ImDrawFlags.None, 6f);
					dl.AddRect(a, b, col, 4f, ImDrawFlags.None, 2.5f);
				}
			}
		}
		catch (Exception e) { Services.Log.Warning("glow: " + e.Message); _glow.Clear(); }
	}

	// click a guest → they become your target (for your own welcome macros with <t>)
	private void TargetGuest(Arrival a)
	{
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.Name.TextValue != a.name) continue;
			if (a.world != "" && (pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "") != a.world) continue;
			Services.TargetManager.Target = pc;
			a.done = true;
			return;
		}
		_status = a.name + " is not nearby anymore.";
	}

	private static bool Nearby(Arrival a)
	{
		foreach (var o in Services.ObjectTable)
			if (o is IPlayerCharacter pc && pc.Name.TextValue == a.name && (a.world == "" || (pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "") == a.world)) return true;
		return false;
	}

	private void DrawDoor()
	{
		bool on = _cfg.DoorHelper;
		if (ImGui.Checkbox("Show new guests", ref on)) { _cfg.DoorHelper = on; Save(); }
		ImGui.SameLine();
		bool chat = _cfg.DoorChat;
		if (ImGui.Checkbox("Also in my chat log", ref chat)) { _cfg.DoorChat = chat; Save(); }
		Wrapped(Muted, "Players who come into the venue while you are there. Click a name to target them – then use your welcome macros. Guests who linked their character on venuekit.club show how often they visited. Only on your PC, nothing is sent.");
		ImGui.Spacing();
		Link? act = Active;
		if (DoorLink == null) ImGui.TextColored(Muted, "You are not at one of your venues.");
		else if (act == null) ImGui.TextColored(Muted, "Outside in the ward – showing players who come within 30 yalms.");
		if (_arrivals.Count == 0) ImGui.TextColored(Muted, "No new guests yet.");
		int n = 0;
		var next = _arrivals.LastOrDefault(x => !x.done && Nearby(x));
		if (next != null && ImGui.Button("Target next guest: " + next.name)) TargetGuest(next);
		foreach (var a in _arrivals.Take(25).ToList())
		{
			bool near = Nearby(a);
			ImGui.TextColored(Muted, Clock(a.at));
			ImGui.SameLine();
			if (!near) ImGui.BeginDisabled();
			if (ImGui.Button((a.done ? "(done) " : "") + a.name + "##g" + n++)) TargetGuest(a);
			if (!near) ImGui.EndDisabled();
			ImGui.SameLine();
			ImGui.TextColored(Muted, a.world + (near ? "" : " · left"));
			if (a.linked)
			{
				ImGui.SameLine();
				if (a.visits >= 3) ImGui.TextColored(Fire, $"* Regular · {a.visits} visits");
				else if (a.visits > 0) ImGui.TextColored(Ice, $"{a.visits + 1}. visit");
				else ImGui.TextColored(Good, "First visit!");
			}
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
		if (ImGui.Button("Copy announcement")) Copy(_cfg.RaffleAnnounce.Replace(" {max}", _cfg.RaffleMax > 0 && _cfg.RaffleMax != 999 ? " " + _cfg.RaffleMax : "").Replace("{max}", _cfg.RaffleMax > 0 && _cfg.RaffleMax != 999 ? _cfg.RaffleMax.ToString() : ""), "Announcement");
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
		Link? v = Viewed;
		if (_cfg.Links.Count < MaxVenues && ImGui.SmallButton("+ Add venue")) { _adding = true; _code = ""; }
		ImGui.SameLine();
		if (v != null && ImGui.SmallButton("Open venuekit.club")) OpenUrl(_cfg.BaseUrl + "/" + v.Slug);
		ImGui.SameLine();
		if (v != null && ImGui.SmallButton("Disconnect " + v.Venue)) Unlink(v);
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
	}

	private static void OpenUrl(string url)
	{
		try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
	}
}
