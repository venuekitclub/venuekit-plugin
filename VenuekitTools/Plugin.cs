using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VenuekitTools;

// Venuekit Tools – the optional automation add-on of the Venuekit plugin.
// Works only for venues whose owner switched it on (venuekit.club → Plugin → Venuekit Tools); the server checks that.
//   • Pay: the open pay (Payroll) – one click per person: target, /trade, enter the gil (≤ 1,000,000 per trade), press Trade + confirm,
//     check that the gil really left, mark it paid on venuekit.club, optional /tell.
//   • Shouts: the venue's shout plan is sent by itself – opening hours only, at the venue only, at least shoutMin minutes apart.
// The connection (venue, key, where you are) comes from the Venuekit plugin (IPC "Venuekit.Tools.Link").
public sealed class Plugin : IDalamudPlugin
{
	private const long MaxTrade = 1_000_000;
	private static readonly Vector4 Ice = new(0.55f, 0.85f, 1f, 1f), Fire = new(1f, 0.6f, 0.25f, 1f), Muted = new(0.65f, 0.65f, 0.7f, 1f), Good = new(0.45f, 0.9f, 0.55f, 1f), Bad = new(1f, 0.45f, 0.45f, 1f);

	private readonly Configuration _cfg;
	private readonly VenuekitApi _api;
	private readonly ICallGateSubscriber<string> _ipcLink;
	private readonly ICallGateProvider<bool> _ipcAlive;
	private bool _open;
	private volatile string _status = "";
	private volatile bool _busy;

	// ---- connection from the Venuekit plugin ----
	private sealed class LinkInfo { public string Slug = "", Key = "", Venue = ""; }
	private List<LinkInfo> _links = new();
	private string _active = "", _place = "", _base = "https://venuekit.club";
	private bool _hasVenuekit;
	private DateTime _nextLink = DateTime.MinValue;

	// ---- what the server says ----
	private sealed class Tools { public bool Pay, Shouts, Tell, Parts; public string TellText = ""; public int ShoutMin = 15; }
	private sealed class Shout { public string Id = "", Text = ""; public List<long> Due = new(); }
	private sealed class Info { public Tools Tools = new(); public string Night = "", Venue = ""; public List<Shout> Shouts = new(); }
	private readonly Dictionary<string, Info> _info = new();
	private readonly Dictionary<string, DateTime> _infoAt = new();

	private sealed class PayLine { public string Person = "", Name = "", Ign = "", World = "", Area = ""; public long Open; public bool Paid; public List<(string t, long a)> Parts = new(); }
	private sealed class PayWeek { public string Week = "", Label = "", Prev = "", Next = "", Currency = "Gil"; public List<PayLine> Lines = new(); }
	private PayWeek? _pay;
	private string _payFor = "", _payWeek = "";
	private DateTime _payAt = DateTime.MinValue;

	public Plugin(IDalamudPluginInterface pi)
	{
		pi.Create<Services>();
		Configuration? c = null;
		try { c = pi.GetPluginConfig() as Configuration; } catch (Exception e) { Services.Log.Warning("settings: " + e.Message); }
		_cfg = c ?? new Configuration();
		_cfg.ShoutsDone ??= new(); _cfg.LastShout ??= new();
		string ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
		_api = new VenuekitApi("https://venuekit.club", ver);
		_ipcLink = Services.PluginInterface.GetIpcSubscriber<string>("Venuekit.Tools.Link");
		_ipcAlive = Services.PluginInterface.GetIpcProvider<bool>("VenuekitTools.Alive");
		_ipcAlive.RegisterFunc(() => true);
		Services.CommandManager.AddHandler("/vktools", new CommandInfo((_, _) => _open = !_open) { HelpMessage = "Open Venuekit Tools (pay your staff, automatic shouts)." });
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
		Services.CommandManager.RemoveHandler("/vktools");
		try { _ipcAlive.UnregisterFunc(); } catch { }
		_api.Dispose();
	}

	private void Toggle() => _open = !_open;
	private void Save() => Services.PluginInterface.SavePluginConfig(_cfg);
	private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
	private void Echo(string msg) => Services.Chat.Print(new XivChatEntry { Type = XivChatType.Echo, Message = "[Venuekit Tools] " + msg });

	private void Run(Func<Task> job)
	{
		if (_busy) return;
		_busy = true; _status = "";
		Task.Run(async () =>
		{
			try { await job(); }
			catch (Exception e) { _status = e.Message; Services.Log.Warning(e.Message); }
			finally { _busy = false; }
		});
	}

	// ====================== CONNECTION ======================
	private void ReadLink()
	{
		_nextLink = DateTime.UtcNow.AddSeconds(2);
		string json;
		try { json = _ipcLink.InvokeFunc(); _hasVenuekit = true; }
		catch { _hasVenuekit = false; _links = new(); _active = ""; return; }
		try
		{
			using var doc = JsonDocument.Parse(json);
			var r = doc.RootElement;
			var list = new List<LinkInfo>();
			if (r.TryGetProperty("links", out var ls) && ls.ValueKind == JsonValueKind.Array)
				foreach (var l in ls.EnumerateArray()) list.Add(new LinkInfo { Slug = S(l, "slug"), Key = S(l, "key"), Venue = S(l, "venue") });
			_links = list.Where(l => l.Slug != "" && l.Key != "").ToList();
			_active = S(r, "active"); _place = S(r, "place");
			string b = S(r, "b"); if (b.StartsWith("https://")) _base = b;
		}
		catch (Exception e) { Services.Log.Warning("link: " + e.Message); }
	}
	private static string S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
	private static bool B(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
	private static long N(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? (long)Math.Round(d) : 0;

	private LinkInfo? View => _links.FirstOrDefault(l => l.Slug == _active) ?? _links.FirstOrDefault(l => l.Slug == _cfg.View) ?? _links.FirstOrDefault();

	private void LoadInfo(LinkInfo l)
	{
		_infoAt[l.Slug] = DateTime.UtcNow;
		string place = _place;
		Task.Run(async () =>
		{
			try
			{
				var r = await _api.Call("plugStaffInfo", l.Slug, l.Key, place);
				var i = new Info { Venue = S(r, "venue") };
				if (r.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Object)
					i.Tools = new Tools { Pay = B(t, "pay"), Shouts = B(t, "shouts"), Tell = B(t, "tell"), Parts = B(t, "parts"), TellText = S(t, "tellText"), ShoutMin = (int)Math.Max(15, N(t, "shoutMin")) };
				if (r.TryGetProperty("night", out var n) && n.ValueKind == JsonValueKind.Object) i.Night = S(n, "night");
				if (r.TryGetProperty("shouts", out var so) && so.ValueKind == JsonValueKind.Array)
					foreach (var x in so.EnumerateArray())
					{
						var s = new Shout { Id = S(x, "id"), Text = S(x, "text") };
						if (x.TryGetProperty("due", out var d) && d.ValueKind == JsonValueKind.Array) foreach (var v in d.EnumerateArray()) if (v.ValueKind == JsonValueKind.Number) s.Due.Add(v.GetInt64());
						i.Shouts.Add(s);
					}
				await Services.Framework.RunOnFrameworkThread(() => _info[l.Slug] = i);
			}
			catch (Exception e) { _status = e.Message; Services.Log.Info("info: " + e.Message); }
		});
	}

	// ====================== FRAME ======================
	private void OnUpdate(Dalamud.Plugin.Services.IFramework fw)
	{
		if (DateTime.UtcNow >= _nextLink) ReadLink();
		if (!Services.ClientState.IsLoggedIn) return;
		foreach (var l in _links)
			if (!_infoAt.TryGetValue(l.Slug, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(l.Slug == _active ? 2 : 10)) LoadInfo(l);
		SendQueued();
		TradeStep();
		CheckShouts();
	}

	// ====================== CHAT (queue with waits) ======================
	private readonly List<(DateTime at, string msg)> _queue = new();
	private void Queue(IEnumerable<(string msg, double wait)> parts)
	{
		var t = _queue.Count > 0 ? _queue[^1].at : DateTime.UtcNow;
		foreach (var (m, w) in parts) { t = t.AddSeconds(Math.Max(w, 0.6)); _queue.Add((t, m)); }
	}
	private void SendQueued()
	{
		while (_queue.Count > 0 && _queue[0].at <= DateTime.UtcNow) { SendOne(_queue[0].msg); _queue.RemoveAt(0); }
	}
	private static unsafe void SendOne(string msg)
	{
		try
		{
			var u = Utf8String.FromString(ChatCmd.Local(msg));   // German / French / Japanese client: the command of that language
			UIModule.Instance()->ProcessChatBoxEntry(u);
			u->Dtor(true);
		}
		catch (Exception e) { Services.Log.Warning("chat: " + e.Message); }
	}

	// ====================== SHOUTS ======================
	private static readonly string[] ShoutCmds = { "/sh", "/shout", "/y", "/yell", "/s", "/say", "/fc", "/freecompany", "/p", "/party" };
	private static List<(string msg, double wait)> ShoutParts(string text)
	{
		var parts = new List<(string, double)>();
		double wait = 0; string chan = "";
		foreach (var piece in Regex.Split(text.Replace("\r", ""), @"(<wait\.\d+(?:\.\d+)?>|\n)"))
		{
			var m = Regex.Match(piece, @"^<wait\.(\d+(?:\.\d+)?)>$");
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
	// only chat channels – every line must start with one of them (or follow a line that did)
	private static bool ShoutOk(string text)
	{
		var parts = ShoutParts(text);
		if (parts.Count == 0 || parts.Count > 10) return false;
		foreach (var (t, _) in parts)
		{
			if (!t.StartsWith("/")) return false;
			string cmd = t.Split(' ', 2)[0].ToLowerInvariant();
			if (!ShoutCmds.Contains(cmd) || t.Length <= cmd.Length + 1) return false;
		}
		return true;
	}
	private DateTime _nextShoutCheck = DateTime.MinValue;
	private void CheckShouts()
	{
		if (DateTime.UtcNow < _nextShoutCheck) return;
		_nextShoutCheck = DateTime.UtcNow.AddSeconds(5);
		if (_active == "" || !_info.TryGetValue(_active, out var info)) return;   // only at the venue
		if (!info.Tools.Shouts || info.Night == "") return;                         // unlocked + opening night
		if (_cfg.PauseNight == _active + "|" + info.Night) return;
		if (_trade != null || _queue.Count > 0) return;
		long now = Now;
		_cfg.LastShout.TryGetValue(_active, out long last);
		if (now - last < info.Tools.ShoutMin * 60L) return;
		foreach (var s in info.Shouts)
			foreach (long d in s.Due)
			{
				string key = _active + "|" + info.Night + "|" + s.Id + "|" + d;
				if (d > now || now - d > 600 || _cfg.ShoutsDone.Contains(key)) continue;
				_cfg.ShoutsDone.Add(key);
				if (_cfg.ShoutsDone.Count > 300) _cfg.ShoutsDone.RemoveRange(0, _cfg.ShoutsDone.Count - 300);
				if (!ShoutOk(s.Text)) { Echo("A planned shout was skipped – every line must start with a chat channel like /sh or /y."); Save(); return; }
				Queue(ShoutParts(s.Text));
				_cfg.LastShout[_active] = now;
				Save();
				Echo("Shout sent.");
				return;   // one shout at a time – the next waits for the minimum gap
			}
	}

	// ====================== PAY (trade) ======================
	private sealed class TradeJob
	{
		public LinkInfo Link = null!; public PayLine Line = null!; public string Week = "";
		public long Left, Chunk, GilBefore; public string Step = "start"; public DateTime At = DateTime.UtcNow, Pressed = DateTime.MinValue; public bool AskedPress;
	}
	private TradeJob? _trade;
	private readonly Dictionary<string, long> _paidSoFar = new();   // person|area|week → gil already traded (a cancelled payout goes on from there)
	private static string PKey(PayLine l, string week) => l.Person + "|" + l.Area + "|" + week;

	private static unsafe long Gil() { var im = InventoryManager.Instance(); return im == null ? 0 : im->GetInventoryItemCount(1); }
	private static unsafe int TradeState() { var im = InventoryManager.Instance(); return im == null ? 0 : (int)im->TradeLocalState; }

	// names as typed on the website may have extra spaces ("Nessanie  Silmarien") – compare without them
	private static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();

	private IPlayerCharacter? Find(PayLine l)
	{
		foreach (var o in Services.ObjectTable)
			if (o is IPlayerCharacter pc && Norm(pc.Name.TextValue).Equals(Norm(l.Ign), StringComparison.OrdinalIgnoreCase)
				&& (pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "").Equals(l.World, StringComparison.OrdinalIgnoreCase)) return pc;
		return null;
	}

	// why "Pay" can not be clicked: nobody with that name around, or the home world does not match
	private string Why(PayLine l)
	{
		foreach (var o in Services.ObjectTable)
			if (o is IPlayerCharacter pc && Norm(pc.Name.TextValue).Equals(Norm(l.Ign), StringComparison.OrdinalIgnoreCase))
			{
				string w = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "?";
				return $"{pc.Name.TextValue} is here, but from {w} – venuekit.club says {l.World}. Fix the home world on the website, then Refresh.";
			}
		return $"Not near you – looking for {Norm(l.Ign)} @ {l.World}. Check the spelling on venuekit.club if they stand next to you.";
	}

	private void StartPay(LinkInfo link, PayLine line, string week)
	{
		if (_trade != null) return;
		var me = Services.ObjectTable.LocalPlayer;
		var pc = Find(line);
		if (me == null) return;
		if (pc == null) { _status = $"{line.Ign} @ {line.World} is not near you."; return; }
		if (Vector3.Distance(pc.Position, me.Position) > 5f) { _status = $"Walk closer to {line.Ign} (max. 5 yalms)."; return; }
		_paidSoFar.TryGetValue(PKey(line, week), out long done);
		long left = line.Open - done;
		if (left <= 0) { _status = "Nothing left to pay."; return; }
		if (Gil() < Math.Min(left, MaxTrade)) { _status = "You do not have enough gil."; return; }
		_trade = new TradeJob { Link = link, Line = line, Week = week, Left = left };
		_status = "";
		NextTrade();
	}
	private void NextTrade()
	{
		var j = _trade!; var pc = Find(j.Line);
		if (pc == null) { Fail("The person walked away."); return; }
		j.Chunk = Math.Min(j.Left, MaxTrade);
		j.GilBefore = Gil();
		Services.TargetManager.Target = pc;
		SendOne("/trade");
		j.Step = "wait"; j.At = DateTime.UtcNow; j.AskedPress = false; j.Pressed = DateTime.MinValue;
		_status = $"Trade request sent to {j.Line.Ign} – they have to accept it.";
	}
	private void Fail(string why)
	{
		_status = why;
		if (_trade != null) Echo(why);
		_trade = null;
	}
	private static unsafe AtkUnitBase* Addon(string name)
	{
		var a = RaptureAtkUnitManager.Instance()->GetAddonByName(name);
		return a != null && a->IsVisible ? a : null;
	}
	private static unsafe void Click(AtkUnitBase* a, int v, bool close)
	{
		var val = stackalloc AtkValue[1];
		val[0].Type = AtkValueType.Int;
		val[0].Int = v;
		a->FireCallback(1, val, close);
	}
	private unsafe void TradeStep()
	{
		var j = _trade;
		if (j == null) return;
		int st = TradeState();
		double secs = (DateTime.UtcNow - j.At).TotalSeconds;
		switch (j.Step)
		{
			case "wait":   // the other person accepts the request → the trade window opens
				if (st == 3) { InventoryManager.Instance()->SetTradeGilAmount((uint)j.Chunk); j.Step = "gil"; j.At = DateTime.UtcNow; _status = $"{j.Chunk:N0} gil entered."; }
				else if (secs > 30) { Fail($"{j.Line.Ign} did not accept the trade."); }
				break;
			case "gil":    // press "Trade" (if allowed), then wait for both to confirm
				if (st == 4 || st == 5 || st == 6) { j.Step = "confirm"; j.At = DateTime.UtcNow; break; }
				if (st <= 1) { Done(); break; }
				if (secs > 0.8 && _cfg.PressTrade && j.Pressed == DateTime.MinValue) { var t = Addon("Trade"); if (t != null) { Click(t, 0, false); j.Pressed = DateTime.UtcNow; } }
				if (secs > 4 && !j.AskedPress) { j.AskedPress = true; _status = "Press \"Trade\" in the trade window."; }
				if (secs > 90) { Fail("The trade took too long."); }
				break;
			case "confirm":   // the final question "Trade?" – yes
				if (st <= 1) { Done(); break; }
				if (_cfg.PressTrade && st == 5) { var y = Addon("SelectYesno"); if (y != null && (DateTime.UtcNow - j.Pressed).TotalSeconds > 0.8) { Click(y, 0, true); j.Pressed = DateTime.UtcNow; } }
				if (secs > 90) { Fail("The trade took too long."); }
				break;
		}
	}
	// the trade window closed: did the gil really leave?
	private void Done()
	{
		var j = _trade!;
		long gone = j.GilBefore - Gil();
		if (gone < j.Chunk) { Fail(gone > 0 ? $"Only {gone:N0} gil left your inventory – please check." : "The trade was cancelled."); return; }
		string key = PKey(j.Line, j.Week);
		_paidSoFar[key] = (_paidSoFar.TryGetValue(key, out long d) ? d : 0) + j.Chunk;
		j.Left -= j.Chunk;
		if (j.Left > 0) { j.Step = "next"; _status = $"{j.Left:N0} gil left – next trade…"; Task.Delay(1500).ContinueWith(_ => Services.Framework.RunOnFrameworkThread(() => { if (_trade == j) NextTrade(); })); return; }
		// all paid: mark it on venuekit.club, then the /tell
		var info = _info.TryGetValue(j.Link.Slug, out var i) ? i : null;
		long total = j.Line.Open;
		_trade = null;
		_status = $"{j.Line.Ign} got {total:N0} gil.";
		Task.Run(async () =>
		{
			try
			{
				await _api.Call("plugStaffPayMark", j.Link.Slug, j.Link.Key, j.Week, j.Line.Person, j.Line.Area, true);
				await Services.Framework.RunOnFrameworkThread(() => { _paidSoFar.Remove(key); j.Line.Paid = true; j.Line.Open = 0; Echo($"{j.Line.Ign}: {total:N0} gil paid and marked as paid."); });
			}
			catch (Exception e) { _status = "Paid in-game, but venuekit.club could not mark it: " + e.Message + " – please mark it on the website."; }
		});
		if (info != null && info.Tools.Tell && info.Tools.TellText != "")
		{
			string text = info.Tools.TellText.Replace("{amount}", total.ToString("N0")).Replace("{name}", j.Line.Ign.Split(' ')[0]).Replace("{venue}", info.Venue);
			text = Regex.Replace(text, @"[\r\n]+", " ");
			string to = $"/tell {Norm(j.Line.Ign)}@{j.Line.World} ";
			var msgs = new List<(string, double)> { (to + text, 1.5) };
			// what the pay is made of: "You worked for 6 hours: 600,000 Gil; Plus Head Bonus: 300,000 Gil; …" (several tells if it is long)
			if (info.Tools.Parts && j.Line.Parts.Count > 0)
			{
				var bits = j.Line.Parts.Select((q, i) => (i == 0 ? "" : "Plus ") + Regex.Replace(q.t, @"[\r\n]+", " ") + ": " + q.a.ToString("N0") + " Gil").ToList();
				long sum = j.Line.Parts.Sum(q => q.a);
				if (sum > total) bits.Add("Minus already paid: " + (sum - total).ToString("N0") + " Gil");
				string line = "";
				foreach (var bit in bits)
				{
					if (line != "" && System.Text.Encoding.UTF8.GetByteCount(to + line + "; " + bit) > 480) { msgs.Add((to + line, 1.2)); line = ""; }
					line = line == "" ? bit : line + "; " + bit;
				}
				if (line != "") msgs.Add((to + line, 1.2));
			}
			Queue(msgs);
		}
	}

	private void LoadPay(LinkInfo l, string week) => Run(async () =>
	{
		_payAt = DateTime.UtcNow;
		var r = await _api.Call("plugStaffPay", l.Slug, l.Key, week);
		var p = new PayWeek { Week = S(r, "week"), Label = S(r, "label"), Prev = S(r, "prev"), Next = S(r, "next"), Currency = S(r, "currency") };
		if (r.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array)
			foreach (var x in ls.EnumerateArray())
			{
				var pl = new PayLine { Person = S(x, "person"), Name = S(x, "name"), Ign = S(x, "ign"), World = S(x, "world"), Area = S(x, "area"), Open = N(x, "open"), Paid = B(x, "paid") };
				if (x.TryGetProperty("parts", out var ps) && ps.ValueKind == JsonValueKind.Array) foreach (var q in ps.EnumerateArray()) pl.Parts.Add((S(q, "t"), N(q, "a")));
				p.Lines.Add(pl);
			}
		await Services.Framework.RunOnFrameworkThread(() => { _pay = p; _payFor = l.Slug; _payWeek = p.Week; });
	});

	// ====================== WINDOW ======================
	private void Draw()
	{
		if (!_open) return;
		ImGui.SetNextWindowSize(new Vector2(560, 480), ImGuiCond.FirstUseEver);
		if (!ImGui.Begin("Venuekit Tools###vktools", ref _open)) { ImGui.End(); return; }
		try { DrawBody(); }
		catch (Exception e) { ImGui.TextColored(Bad, e.Message); }
		ImGui.End();
	}

	private void DrawBody()
	{
		if (!_hasVenuekit) { ImGui.TextWrapped("Venuekit Tools works together with the Venuekit plugin. Install it and connect it with your staff account (/vk)."); return; }
		if (_links.Count == 0) { ImGui.TextWrapped("Connect the Venuekit plugin with your venue first (/vk)."); return; }
		var l = View!;
		if (_links.Count > 1)
		{
			ImGui.SetNextItemWidth(220);
			if (ImGui.BeginCombo("Venue", l.Venue != "" ? l.Venue : l.Slug))
			{
				foreach (var x in _links) if (ImGui.Selectable((x.Venue != "" ? x.Venue : x.Slug) + "##" + x.Slug, x.Slug == l.Slug)) { _cfg.View = x.Slug; Save(); }
				ImGui.EndCombo();
			}
		}
		else ImGui.TextColored(Ice, l.Venue != "" ? l.Venue : l.Slug);
		ImGui.SameLine();
		ImGui.TextColored(_active == l.Slug ? Good : Muted, _active == l.Slug ? "· you are at the venue" : "· not at the venue");
		if (!_info.TryGetValue(l.Slug, out var info)) { ImGui.TextColored(Muted, "Loading…"); return; }
		if (!info.Tools.Pay && !info.Tools.Shouts)
		{
			ImGui.TextWrapped("Your venue owner has not switched on Venuekit Tools (venuekit.club → Plugin → Venuekit Tools), or you may not pay staff at this venue.");
			return;
		}
		if (_status != "") ImGui.TextColored(Fire, _status);
		ImGui.Separator();
		if (ImGui.BeginTabBar("vkt"))
		{
			if (info.Tools.Pay && ImGui.BeginTabItem("Pay")) { DrawPay(l, info); ImGui.EndTabItem(); }
			if (info.Tools.Shouts && ImGui.BeginTabItem("Shouts")) { DrawShouts(l, info); ImGui.EndTabItem(); }
			ImGui.EndTabBar();
		}
	}

	private void DrawPay(LinkInfo l, Info info)
	{
		if (_pay == null || _payFor != l.Slug) { if (!_busy) LoadPay(l, ""); ImGui.TextColored(Muted, "Loading…"); return; }
		var p = _pay;
		// fresh names / worlds from venuekit.club every minute while this tab is open
		if (!_busy && _trade == null && DateTime.UtcNow - _payAt > TimeSpan.FromSeconds(60)) LoadPay(l, _payWeek);
		if (p.Prev != "" && ImGui.SmallButton("<##prev") && !_busy) LoadPay(l, p.Prev);
		ImGui.SameLine(); ImGui.TextUnformatted(p.Label != "" ? p.Label : p.Week); ImGui.SameLine();
		if (p.Next != "" && ImGui.SmallButton(">##next") && !_busy) LoadPay(l, p.Next);
		ImGui.SameLine();
		if (ImGui.SmallButton(_busy ? "Loading…" : "Refresh") && !_busy) LoadPay(l, _payWeek);
		bool press = _cfg.PressTrade;
		if (ImGui.Checkbox("Press \"Trade\" and confirm by itself", ref press)) { _cfg.PressTrade = press; Save(); }
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: the plugin opens the trade and enters the gil – you press Trade and confirm yourself.");
		ImGui.TextColored(Muted, "Stand next to the person and click Pay. They accept the trade as usual.");
		if (_trade != null) { ImGui.SameLine(); if (ImGui.SmallButton("Stop")) Fail("Stopped."); }
		var open = p.Lines.Where(x => x.Open > 0).ToList();
		if (open.Count == 0) { ImGui.TextColored(Good, "Everyone is paid for this week."); return; }
		if (!ImGui.BeginTable("pay", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
		ImGui.TableSetupColumn("Who", ImGuiTableColumnFlags.WidthStretch, 2);
		ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 2);
		ImGui.TableSetupColumn("Open", ImGuiTableColumnFlags.WidthStretch, 1);
		ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 70);
		ImGui.TableHeadersRow();
		foreach (var x in open)
		{
			ImGui.TableNextRow();
			ImGui.TableNextColumn(); ImGui.TextUnformatted(x.Name); if (x.Area != "") { ImGui.SameLine(); ImGui.TextColored(Muted, x.Area); }
			ImGui.TableNextColumn();
			bool ok = x.Ign != "" && x.World != "";
			if (ok) ImGui.TextUnformatted(x.Ign + " @ " + x.World);
			else ImGui.TextColored(Bad, x.Ign == "" ? "Character missing" : "World missing");
			if (!ok && ImGui.IsItemHovered()) ImGui.SetTooltip("Add the character name and home world on venuekit.club (Members → Edit, or their own profile).");
			ImGui.TableNextColumn();
			_paidSoFar.TryGetValue(PKey(x, p.Week), out long done);
			ImGui.TextUnformatted((x.Open - done).ToString("N0"));
			if (done > 0) { ImGui.SameLine(); ImGui.TextColored(Muted, $"({done:N0} traded)"); }
			ImGui.TableNextColumn();
			bool near = ok && Find(x) != null, busy = _trade != null;
			if (!ok || busy || !near) ImGui.BeginDisabled();
			if (ImGui.SmallButton((_trade != null && _trade.Line == x ? "…" : "Pay") + "##" + x.Person + x.Area)) StartPay(l, x, p.Week);
			if (!ok || busy || !near) ImGui.EndDisabled();
			if (ok && !near && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Why(x));
		}
		ImGui.EndTable();
	}

	private void DrawShouts(LinkInfo l, Info info)
	{
		ImGui.TextWrapped($"The shout plan of your venue is sent by itself: only during opening hours, only while you are at the venue, at least {info.Tools.ShoutMin} minutes apart.");
		if (info.Night == "") { ImGui.TextColored(Muted, "No opening night right now."); return; }
		string pk = l.Slug + "|" + info.Night;
		bool paused = _cfg.PauseNight == pk;
		if (ImGui.Button(paused ? "Resume shouts tonight" : "Pause shouts tonight")) { _cfg.PauseNight = paused ? "" : pk; Save(); }
		_cfg.LastShout.TryGetValue(l.Slug, out long last);
		if (last > 0) ImGui.TextColored(Muted, "Last shout: " + DateTimeOffset.FromUnixTimeSeconds(last).ToLocalTime().ToString("HH:mm"));
		long now = Now;
		var next = info.Shouts.SelectMany(s => s.Due.Select(d => (s, d))).Where(x => x.d > now - 600 && !_cfg.ShoutsDone.Contains(l.Slug + "|" + info.Night + "|" + x.s.Id + "|" + x.d)).OrderBy(x => x.d).Take(5).ToList();
		ImGui.Spacing();
		ImGui.TextColored(Ice, "Next shouts");
		if (next.Count == 0) ImGui.TextColored(Muted, "None planned for you tonight.");
		foreach (var (s, d) in next)
		{
			ImGui.TextColored(Fire, DateTimeOffset.FromUnixTimeSeconds(d).ToLocalTime().ToString("HH:mm"));
			ImGui.SameLine();
			string first = ShoutParts(s.Text).Select(x => x.msg).FirstOrDefault() ?? "";
			ImGui.TextUnformatted(first.Length > 70 ? first[..70] + "…" : first);
			if (!ShoutOk(s.Text)) { ImGui.SameLine(); ImGui.TextColored(Bad, "(no chat channel – skipped)"); }
		}
	}
}
