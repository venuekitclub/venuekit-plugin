using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// 🔍 Match finder (venuekit.club gs/SdQueue.js) – finds another player on the website or in the plugin.
//  • "Find a match" → a small window shows the search; a sound + pop-up when someone is found, 60 s to accept
//  • both accept → the card picker opens; after 10 minutes without an opponent you may practise meanwhile
//  • nothing is sent to the game chat; you only join / accept with a click
public sealed partial class Plugin
{
	private sealed class QMatch { public string Id = "", Opp = "", Game = "", Declined = ""; public int Left; public bool Mine, Theirs, Gone; public Sup? OppSup; }

	private bool _qOn, _qBusy, _qPolling, _qAiOffered, _qAiShow;
	private long _qSince, _qNow;
	private int _qCount, _qAiAfter = 600;
	private QMatch? _qMatch;
	private string _qShown = "", _qDone = "";
	private double _qLeftAt, _qNowAt;  // Time when the last answer arrived (countdown / search time run on locally)
	private DateTime _qPollAt = DateTime.MinValue;
	private int _gcSearching;          // for the chat tab: how many look for a match

	private void QApply(JsonElement r)
	{
		_qOn = J.Bool(r, "queued"); _qSince = J.Int(r, "since"); _qNow = J.Int(r, "now"); _qNowAt = Clock; _qCount = J.Int(r, "count");
		if (J.Int(r, "aiAfter") > 0) _qAiAfter = J.Int(r, "aiAfter");
		_qMatch = null;
		if (r.TryGetProperty("match", out var m) && m.ValueKind == JsonValueKind.Object)
			_qMatch = new QMatch { Id = J.Str(m, "id"), Opp = J.Str(m, "opp"), Game = J.Str(m, "game"), Declined = J.Str(m, "declined"), Left = J.Int(m, "left"), Mine = J.Bool(m, "mine"), Theirs = J.Bool(m, "theirs"), Gone = J.Bool(m, "gone"), OppSup = Sup.Parse(m, "oppSup") };
		var q = _qMatch;
		if (q != null && q.Game != "" && _qDone != q.Id + "g")
		{
			_qDone = q.Id + "g"; _qOn = false; _qShown = "";
			Services.Chat.Print($"[Sunset Showdown] Match with {q.Opp} – pick your cards!");
			_open = true; _tab = 2;
			if (_album == null) LoadAlbum();
			StartPick(q.Game);
		}
		else if (q != null && q.Gone && _qDone != q.Id + "x")
		{
			_qDone = q.Id + "x"; _qShown = "";
			Services.Chat.Print(q.Declined == "opp" ? $"[Sunset Showdown] {q.Opp} did not accept – you keep searching." : "[Sunset Showdown] You did not accept – you left the match finder.");
		}
		else if (q != null && !q.Gone && q.Game == "")
		{
			if (_qShown != q.Id) { _qShown = q.Id; try { UIGlobals.PlayChatSoundEffect(6); } catch { } }
			_qLeftAt = Clock;
		}
		if (_qOn && !_qAiOffered && (q == null || q.Gone) && _qNow - _qSince >= _qAiAfter) { _qAiOffered = true; _qAiShow = true; }
	}

	private void QCall(string fn, params object?[] args)
	{
		if (_qBusy) return;
		_qBusy = true;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await Sd(fn, args);
				await Services.Framework.RunOnFrameworkThread(() => QApply(r));
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { Services.Chat.Print("[Sunset Showdown] " + e.Message); }
			finally { _qBusy = false; }
		});
	}
	private void QJoin() { _qAiOffered = false; QCall("sdqJoin"); }
	private void QLeave() { QCall("sdqLeave"); _qOn = false; }

	private static double Clock => Environment.TickCount64 / 1000.0;   // safe outside the draw thread
	private long QElapsed() => Math.Max(0, _qNow - _qSince + (long)(Clock - _qNowAt));

	// every frame (from OnUpdate): poll every 3 s while searching or a match waits
	private void QTick()
	{
		if (!Connected || _qPolling || !(_qOn || (_qMatch != null && !_qMatch.Gone && _qMatch.Game == ""))) return;
		if (DateTime.UtcNow < _qPollAt) return;
		_qPolling = true;
		string key = _cfg.Key;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await _api.Call("sdpCall", key, "sdqStatus", Array.Empty<object?>());
				await Services.Framework.RunOnFrameworkThread(() => QApply(r));
			}
			catch (Exception e) { Services.Log.Info("queue: " + e.Message); }
			finally { _qPolling = false; _qPollAt = DateTime.UtcNow + TimeSpan.FromSeconds(3); }
		});
	}

	// the button on the Showdown page
	private void DrawQueueButton()
	{
		if (_qOn)
		{
			long s = QElapsed();
			ImGui.TextColored(Ice, $"Searching for a match... {s / 60}:{s % 60:00}  ·  {_qCount} in the queue");
			ImGui.SameLine();
			if (ImGui.SmallButton("Cancel search")) QLeave();
		}
		else if (ImGui.Button("Find a match")) QJoin();
		if (!_qOn && ImGui.IsItemHovered()) ImGui.SetTooltip("Finds another player (website or plugin). When someone is found you hear a sound and have 60 seconds to accept.");
	}

	// always on screen (also with the album closed): the search, the found match, the practice offer
	private void DrawQueueWindows()
	{
		if (!Connected) return;
		var vp = ImGui.GetMainViewport();
		var q = _qMatch;
		if (q != null && !q.Gone && q.Game == "")
		{
			int left = Math.Max(0, q.Left - (int)(Clock - _qLeftAt));
			ImGui.SetNextWindowPos(vp.Pos + new Vector2(vp.Size.X / 2, vp.Size.Y * 0.3f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
			ImGui.SetNextWindowBgAlpha(0.97f);
			if (ImGui.Begin("Sunset Showdown – match found###sdqfound", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
			{
				var dl = ImGui.GetWindowDrawList();
				Vector2 wp = ImGui.GetWindowPos(), ws = ImGui.GetWindowSize();
				float pulse = 0.5f + 0.5f * (float)Math.Sin(Time * 5);
				dl.AddRectFilled(wp, wp + new Vector2(ws.X * left / 60f, 3), ImGui.GetColorU32(new Vector4(0.5f, 0.86f, 1f, 0.6f + 0.4f * pulse)));
				ImGui.TextColored(Fire, "Match found!");
				ImGui.TextUnformatted("Sunset Showdown against");
				ImGui.SameLine();
				SupDraw.Name(q.Opp, q.OppSup, new Vector4(0.95f, 0.95f, 0.95f, 1), Time);
				ImGui.TextColored(left <= 10 ? Fire : Ice, $"{left} seconds to accept");
				ImGui.Spacing();
				if (q.Mine) ImGui.TextColored(Muted, $"Waiting for {q.Opp} to accept...");
				else
				{
					ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.55f, 0.3f, 1));
					if (ImGui.Button("Accept", new Vector2(140, 32)) && !_qBusy) QCall("sdqAnswer", q.Id, true);
					ImGui.PopStyleColor();
					ImGui.SameLine();
					if (ImGui.Button("Decline", new Vector2(100, 32)) && !_qBusy) { QCall("sdqAnswer", q.Id, false); _qOn = false; }
					if (q.Theirs) ImGui.TextColored(Good, $"{q.Opp} already accepted!");
				}
			}
			ImGui.End();
		}
		else if (_qAiShow)
		{
			ImGui.SetNextWindowPos(vp.Pos + new Vector2(vp.Size.X / 2, vp.Size.Y * 0.3f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
			bool open = true;
			if (ImGui.Begin("Sunset Showdown – no opponent yet###sdqai", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
			{
				ImGui.TextUnformatted("No opponent yet. Practise against the computer while you keep searching?");
				ImGui.TextColored(Muted, "When someone is found, the pop-up shows up anyway.");
				if (ImGui.Button("Yes, practise")) { _qAiShow = false; _open = true; _tab = 2; if (_album == null) LoadAlbum(); StartPick("ai"); }
				ImGui.SameLine();
				if (ImGui.Button("No, keep searching")) _qAiShow = false;
			}
			ImGui.End();
			if (!open) _qAiShow = false;
		}
		else if (_qOn && !_open)
		{
			// small reminder at the top while the album is closed
			ImGui.SetNextWindowPos(vp.Pos + new Vector2(vp.Size.X / 2, 40), ImGuiCond.Appearing, new Vector2(0.5f, 0));
			ImGui.SetNextWindowBgAlpha(0.85f);
			if (ImGui.Begin("###sdqsearch", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing))
			{
				long s = QElapsed();
				ImGui.TextColored(Ice, $"Sunset Showdown: searching... {s / 60}:{s % 60:00}  ·  {_qCount} in the queue");
				ImGui.SameLine();
				if (ImGui.SmallButton("Cancel")) QLeave();
			}
			ImGui.End();
		}
	}
}
