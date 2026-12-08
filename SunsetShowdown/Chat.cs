using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// The Venuekit chat – one chat for all collectors, the same as on venuekit.club (album → Chat).
//  • messages are only sent with Enter or the Send button – never automatically, nothing goes into the game chat
//  • other people's messages are translated into your language (venuekit.club does that) – right-click a name to report or block
public sealed partial class Plugin
{
	private sealed class GMsg { public string Id = "", D = "", N = "", M = "", L = ""; public long T; public Sup? S; }

	private readonly List<GMsg> _gc = new();
	private readonly Dictionary<string, string> _gcTr = new();
	private readonly HashSet<string> _gcTrTried = new(), _gcOrig = new();
	private readonly HashSet<string> _gcBlocked = new();
	private string _gcMe = "", _gcIn = "";
	private long _gcNow, _gcMutedUntil = -1;   // -1 = not muted, 0 = for good
	private bool _gcLoaded, _gcLoading, _gcPolling, _gcSending;
	private DateTime _gcPollAt = DateTime.MinValue, _gcSeenAt = DateTime.MinValue;
	private int _gcCount = -1;

	private static string GcLang()
	{
		string l = (Services.PluginInterface.UiLanguage ?? "en").ToLowerInvariant();
		if (l.Length > 2) l = l[..2];
		return l is "de" or "fr" or "es" ? l : "en";
	}

	private static GMsg ParseMsg(JsonElement x) => new()
	{
		Id = J.Str(x, "id"), D = J.Str(x, "d"), N = J.Str(x, "n"), M = J.Str(x, "m"), L = J.Str(x, "l"), T = J.Int(x, "t"), S = Sup.Parse(x, "s"),
	};

	private void GcApply(JsonElement r, bool all)
	{
		var list = new List<GMsg>();
		if (r.TryGetProperty("msgs", out var ms) && ms.ValueKind == JsonValueKind.Array) foreach (var x in ms.EnumerateArray()) if (x.ValueKind == JsonValueKind.Object) list.Add(ParseMsg(x));
		HashSet<string>? keep = null;
		if (r.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array) keep = ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString() ?? "").ToHashSet();
		if (all) _gc.Clear();
		foreach (var m in list) if (!_gc.Any(x => x.Id == m.Id)) _gc.Add(m);
		if (keep != null) _gc.RemoveAll(x => !keep.Contains(x.Id));   // deleted by the moderation
		_gc.Sort((a, b) => a.T.CompareTo(b.T));
		if (_gc.Count > 0) _gcNow = Math.Max(_gcNow, _gc.Max(x => x.T));
		if (r.TryGetProperty("searching", out var sq) && sq.ValueKind == JsonValueKind.Number) _gcSearching = sq.GetInt32();
	}

	private void GcLoad()
	{
		if (_gcLoading || !Connected) return;
		_gcLoading = true;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await Sd("chatInfo");
				await Services.Framework.RunOnFrameworkThread(() =>
				{
					_gcMe = J.Str(r, "me");
					_gcBlocked.Clear();
					if (r.TryGetProperty("blocked", out var b) && b.ValueKind == JsonValueKind.Array) foreach (var x in b.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) _gcBlocked.Add(x.GetString() ?? "");
					_gcMutedUntil = r.TryGetProperty("muted", out var mu) && mu.ValueKind == JsonValueKind.Number ? mu.GetInt64() : -1;
					GcApply(r, true);
					_gcLoaded = true;
				});
				GcTranslate();
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { _status = e.Message; }
			finally { _gcLoading = false; }
		});
	}

	// every 3 s while the chat tab is open
	private void GcPoll()
	{
		if (_gcPolling || !_gcLoaded) return;
		_gcPolling = true;
		long since = _gcNow;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await _api.Call("chatPoll", since);
				await Services.Framework.RunOnFrameworkThread(() => GcApply(r, false));
				GcTranslate();
			}
			catch (Exception e) { Services.Log.Info("chat: " + e.Message); }
			finally { _gcPolling = false; _gcPollAt = DateTime.UtcNow + TimeSpan.FromSeconds(3); }
		});
	}

	private void GcTranslate()
	{
		if (!_cfg.ChatTranslate) return;
		string lang = GcLang();
		List<string> need;
		lock (_gcTrTried)
		{
			need = _gc.Where(x => x.D != _gcMe && x.L != "" && x.L != lang && !_gcTr.ContainsKey(x.Id) && !_gcTrTried.Contains(x.Id)).Select(x => x.Id).TakeLast(30).ToList();
			foreach (var i in need) _gcTrTried.Add(i);
		}
		if (need.Count == 0) return;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await _api.Call("chatTr", need, lang);
				if (r.TryGetProperty("tr", out var tr) && tr.ValueKind == JsonValueKind.Object)
				{
					var got = tr.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString() ?? "");
					await Services.Framework.RunOnFrameworkThread(() => { foreach (var kv in got) _gcTr[kv.Key] = kv.Value; });
				}
			}
			catch (Exception e) { Services.Log.Info("translate: " + e.Message); }
		});
	}

	private void GcSend()
	{
		string text = _gcIn.Trim();
		if (text == "" || _gcSending) return;
		_gcSending = true;
		string lang = GcLang();
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await Sd("chatSend", text, lang);
				await Services.Framework.RunOnFrameworkThread(() => { _gcIn = ""; GcApply(r, true); _gcCount = -1; });
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { _status = e.Message; }
			finally { _gcSending = false; }
		});
	}

	private void DrawGlobalChat()
	{
		_gcSeenAt = DateTime.UtcNow;
		if (!_gcLoaded) { if (!_gcLoading) GcLoad(); ImGui.TextColored(Muted, "Loading the chat..."); return; }
		if (DateTime.UtcNow >= _gcPollAt) GcPoll();

		ImGui.TextColored(Fire, "Venuekit chat");
		ImGui.SameLine();
		ImGui.TextColored(Muted, "· one chat for all collectors – be nice");
		ImGui.SameLine();
		float right = ImGui.GetContentRegionAvail().X;
		ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, right - 190));
		if (ImGui.Checkbox("Translate for me", ref _cfg.ChatTranslate)) { Save(); if (_cfg.ChatTranslate) GcTranslate(); }
		Status();
		// match finder: how many look for a match right now
		if (_gcSearching > 0 || _qOn)
		{
			ImGui.TextColored(Ice, _gcSearching == 1 ? "1 player is looking for a match" : $"{_gcSearching} players are looking for a match");
			ImGui.SameLine();
			if (_qOn) ImGui.TextColored(Muted, "· you too");
			else if (ImGui.SmallButton("Join##gcq")) QJoin();
		}

		float inputH = ImGui.GetFrameHeightWithSpacing() + 6;
		ImGui.BeginChild("##gcmsgs", new Vector2(0, -inputH));
		bool atEnd = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 30;
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
		string lang = GcLang();
		var shown = _gc.Where(x => !_gcBlocked.Contains(x.D)).ToList();
		if (shown.Count == 0) ImGui.TextColored(Muted, "No messages yet – say hi!");
		foreach (var x in shown)
		{
			bool me = x.D == _gcMe;
			var dt = DateTimeOffset.FromUnixTimeSeconds(x.T).ToLocalTime();
			ImGui.TextColored(Muted, dt.Date == DateTime.Today ? dt.ToString("HH:mm") : dt.ToString("dd.MM. HH:mm"));
			ImGui.SameLine(0, 6);
			SupDraw.Name(x.N, x.S, me ? Ice : new Vector4(0.95f, 0.75f, 0.55f, 1), Time);
			if (!me && ImGui.BeginPopupContextItem("##gcm" + x.Id))
			{
				ImGui.TextColored(Muted, x.N);
				if (ImGui.Selectable("Report this message")) GcAct("chatReport", x.Id, "");
				if (ImGui.Selectable("Block – hide their messages")) GcBlock(x.D, true);
				ImGui.EndPopup();
			}
			if (!me && ImGui.IsItemHovered()) ImGui.SetTooltip("Right-click: report or block");
			ImGui.SameLine(0, 4);
			bool tr = _cfg.ChatTranslate && !me && x.L != lang && _gcTr.ContainsKey(x.Id);
			bool orig = _gcOrig.Contains(x.Id);
			ImGui.TextWrapped(": " + (tr && !orig ? _gcTr[x.Id] : x.M));
			if (tr)
			{
				ImGui.SameLine(0, 6);
				ImGui.TextColored(Muted, orig ? "(original)" : "(translated)");
				if (ImGui.IsItemClicked()) { if (orig) _gcOrig.Remove(x.Id); else _gcOrig.Add(x.Id); }
				if (ImGui.IsItemHovered()) ImGui.SetTooltip(orig ? "Show the translation" : "Show the original");
			}
		}
		ImGui.PopTextWrapPos();
		if (shown.Count != _gcCount) { if (atEnd || _gcCount < 0) ImGui.SetScrollHereY(1f); _gcCount = shown.Count; }
		ImGui.EndChild();

		if (_gcMutedUntil >= 0)
			ImGui.TextColored(Fire, _gcMutedUntil > 0 ? "You are muted in the chat until " + DateTimeOffset.FromUnixTimeSeconds(_gcMutedUntil).ToLocalTime().ToString("dd.MM. HH:mm") + "." : "You are muted in the chat.");
		else
		{
			ImGui.SetNextItemWidth(Math.Max(80, ImGui.GetContentRegionAvail().X - 70));
			bool enter = ImGui.InputTextWithHint("##gcin", "Write something...", ref _gcIn, 300, ImGuiInputTextFlags.EnterReturnsTrue);
			ImGui.SameLine();
			if ((ImGui.Button("Send##gc") || enter) && _gcIn.Trim() != "") { GcSend(); ImGui.SetKeyboardFocusHere(-1); }
		}
		if (_gcBlocked.Count > 0 && ImGui.CollapsingHeader($"Blocked ({_gcBlocked.Count})"))
			foreach (var d in _gcBlocked.ToList())
			{
				var last = _gc.LastOrDefault(x => x.D == d);
				ImGui.TextUnformatted(last?.N ?? d);
				ImGui.SameLine();
				if (ImGui.SmallButton("Unblock##" + d)) GcBlock(d, false);
			}
	}

	private void GcAct(string fn, string id, string why) => Run(async () =>
	{
		await Sd(fn, id, why);
		_status = "Thank you – the message was reported.";
	});

	private void GcBlock(string did, bool on) => Run(async () =>
	{
		var r = await Sd("chatBlock", did, on);
		await Services.Framework.RunOnFrameworkThread(() =>
		{
			_gcBlocked.Clear();
			if (r.TryGetProperty("blocked", out var b) && b.ValueKind == JsonValueKind.Array) foreach (var x in b.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) _gcBlocked.Add(x.GetString() ?? "");
			_gcCount = -1;
		});
	});
}
