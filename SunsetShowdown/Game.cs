using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SunsetShowdown;

// Sunset Showdown – the card game in the plugin.
//  • challenge: right-click a player → "Challenge to Sunset Showdown" (or your target), browser players via your album link
//  • the match runs on venuekit.club (same rules as the website) – the plugin only shows it and sends your moves
//  • rolls: venuekit.club rolls for both players – the rolls show in the match chat (no /random in the game chat).
//  • match chat: only the two players; you send a message only with Enter or the Send button.
public sealed partial class Plugin
{
	private SdData? _sd;
	private Game? _game;
	private string _gameId = "";
	private DateTime _gameAt = DateTime.MinValue;
	private bool _gameBusy;

	// picking cards: for a challenge (id) or "ai"
	private string _pickFor = "";
	private readonly List<string> _pick = new();
	private string _pickField = "";
	private int _skPick = -1;
	private int _amount = 50;

	// background poll (challenges, roll requests)
	private DateTime _pollAt = DateTime.MinValue;
	private bool _polling, _fast;
	private long _since;
	private bool _polledOnce;               // the first poll after a start only notes where we are (no old messages)
	private readonly List<(string id, string from, double at)> _invites = new();   // challenges waiting for an answer (pop-up)
	private string _myName = "", _myWorld = "";
	private string _reqKey = "";            // the roll request we already told the player about
	private int _reqMax;
	private string _reqId = "";
	private readonly HashSet<string> _sentRolls = new();

	private bool ShowdownOn => _album?.Showdown == true;

	private void GameStart()
	{
		Services.ContextMenu.OnMenuOpened += OnMenu;
		Services.Framework.Update += OnUpdate;
	}
	private void GameStop()
	{
		Services.ContextMenu.OnMenuOpened -= OnMenu;
		Services.Framework.Update -= OnUpdate;
		Services.Chat.ChatMessage -= OnChat;
	}

	private static string CharHash(string name, string world)
	{
		byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes("vkch|" + name.Trim().ToLowerInvariant() + "@" + world.Trim().ToLowerInvariant()));
		return Convert.ToHexString(b).ToLowerInvariant();
	}

	// ====================== RIGHT-CLICK ======================
	private void OnMenu(IMenuOpenedArgs args)
	{
		try
		{
			if (!Connected || args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault t) return;
			string name = t.TargetName ?? "", world = t.TargetHomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (name == "" || world == "" || (name == _myName && world == _myWorld)) return;
			args.AddMenuItem(new MenuItem
			{
				Name = "Challenge to Sunset Showdown",
				PrefixChar = 'S',
				OnClicked = _ => Challenge(name, world),
			});
		}
		catch (Exception e) { Services.Log.Info("menu: " + e.Message); }
	}

	private void Challenge(string name, string world)
	{
		string key = _cfg.Key, h = CharHash(name, world);
		Run(async () =>
		{
			JsonElement r = await _api.Call("sdpChallenge", key, h);
			string id = J.Str(r, "id");
			Services.Chat.Print($"[Sunset Showdown] You challenged {name}! Pick your 3 cards now.");
			await Services.Framework.RunOnFrameworkThread(() => { if (id != "") _oppChar[id] = name; _open = true; _tab = 2; StartPick(id); });
		});
	}

	private void ChallengeTarget()
	{
		if (Services.TargetManager.Target is IPlayerCharacter pc)
		{
			string w = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (w != "") { Challenge(pc.Name.TextValue, w); return; }
		}
		_status = "Target a player first (or right-click them).";
	}

	// ====================== SERVER ======================
	private Task<JsonElement> Sd(string fn, params object?[] args) => _api.Call("sdpCall", _cfg.Key, fn, args);

	private void LoadSd() => Run(async () =>
	{
		var d = SdData.Parse(await Sd("sdData"));
		await Services.Framework.RunOnFrameworkThread(() => _sd = d);
		LoadQuests();   // weekly quests: fresh progress after every match
	});

	private void OpenGame(string id)
	{
		_gameId = id; _game = null; _skPick = -1; _pickFor = ""; _chatIn = ""; _chatSeen = -1;
		_gameAt = DateTime.MinValue; _gameDoneAt = DateTime.UtcNow;
	}

	// one move, then show the new state
	private void Move(string fn, params object?[] args)
	{
		string id = _gameId;
		Run(async () =>
		{
			var g = Game.Parse(await Sd(fn, new object?[] { id }.Concat(args).ToArray()));
			await Services.Framework.RunOnFrameworkThread(() => { if (_gameId == id) { _game = g; _gameAt = DateTime.UtcNow; _skPick = -1; } });
		});
	}

	private void RefreshGame()
	{
		if (_gameBusy || _gameId == "" || !Connected) return;
		string id = _gameId, key = _cfg.Key;
		_gameBusy = true; _gameAt = DateTime.UtcNow;
		_ = Task.Run(async () =>
		{
			try
			{
				var g = Game.Parse(await _api.Call("sdpCall", key, "sdGet", new object?[] { id }));
				await Services.Framework.RunOnFrameworkThread(() => { if (_gameId == id) _game = g; });
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { Services.Log.Info("game: " + e.Message); }
			finally { _gameBusy = false; }
		});
	}

	// every frame: poll the server now and then, and the open match every 2 s
	private void OnUpdate(IFramework fw)
	{
		try
		{
			var me = Services.ObjectTable.LocalPlayer;
			if (me != null) { _myName = me.Name.TextValue; _myWorld = me.HomeWorld.ValueNullable?.Name.ExtractText() ?? ""; }
			if (!Connected || me == null) return;
			var now = DateTime.UtcNow;
			if (!_polling && now >= _pollAt) Poll();
			QTick();
			WatchTick();   // 🏆 tournament matches nearby (Watch.cs)
			bool chatLive = _game != null && _game.Status == "done" && !_game.Ai && _open && (now - _gameDoneAt).TotalMinutes < 15;   // after the end the chat stays live a while ("gg")
			if (_game != null && _game.Status != "done") _gameDoneAt = now;
			if (_gameId != "" && (_open || _fast || WorldWanted) && (_game == null || _game.Status != "done" || chatLive) && now - _gameAt > TimeSpan.FromSeconds(_fast || _open || WorldWanted ? 2 : 10)) RefreshGame();
		}
		catch (Exception e) { Services.Log.Info("update: " + e.Message); }
	}

	private void Poll()
	{
		_polling = true;
		string key = _cfg.Key, ch = _myName, world = _myWorld;
		long since = _since;
		_ = Task.Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("sdpPoll", key, ch, world, since);
				bool fast = J.Bool(r, "fast");
				var notes = new List<(long n, string t, string id, string from)>();
				if (r.TryGetProperty("notes", out var ns) && ns.ValueKind == JsonValueKind.Array)
					foreach (var n in ns.EnumerateArray()) notes.Add((J.Int(n, "n"), J.Str(n, "t"), J.Str(n, "id"), J.Str(n, "from")));
				string reqId = "", reqKey = ""; int reqMax = 0;
				if (r.TryGetProperty("sd", out var sd) && sd.ValueKind == JsonValueKind.Object) { reqId = J.Str(sd, "id"); reqMax = J.Int(sd, "max"); reqKey = reqId + "|" + J.Int(sd, "round") + "|" + reqMax; }
				long now = J.Int(r, "now");
				var live = ParseLive(r);   // 🏆 running tournament matches (Watch.cs)
				await Services.Framework.RunOnFrameworkThread(() => { _tLive = live; bool first = !_polledOnce; _polledOnce = true; if (first) _since = Math.Max(_since, now); Polled(fast, notes, reqId, reqKey, reqMax, first); });
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { Services.Log.Info("poll: " + e.Message); }
			finally { _pollAt = DateTime.UtcNow + TimeSpan.FromSeconds(_fast ? 2 : 20); _polling = false; }
		});
	}

	private void Polled(bool fast, List<(long n, string t, string id, string from)> notes, string reqId, string reqKey, int reqMax, bool first)
	{
		_fast = fast;
		foreach (var n in notes.OrderBy(x => x.n))
		{
			_since = Math.Max(_since, n.n);
			if (first) continue;   // after a restart: no old messages
			if (n.t == "sd")
			{
				Services.Chat.Print($"[Sunset Showdown] {n.from} challenges you! Accept or decline in the pop-up (or later with /showdown play).");
				_sd = null;
				if (n.id != "" && !_invites.Any(x => x.id == n.id)) _invites.Add((n.id, n.from, Time));
				try { UIGlobals.PlayChatSoundEffect(5); } catch { }
			}
			else if (n.t == "sdno")
			{
				Services.Chat.Print($"[Sunset Showdown] {n.from} declined your challenge.");
				_sd = null;
				if (_gameId == n.id) _gameAt = DateTime.MinValue;
			}
			else if (n.t == "sdq") _qPollAt = DateTime.MinValue;      // match finder found someone – ask right away
			else if (n.t == "sdgo") { Services.Chat.Print($"[Sunset Showdown] {n.from} picked their cards – the match begins!"); if (_gameId == "" || _gameId == n.id) { OpenGame(n.id); _open = true; _tab = 2; } }
		}
		_reqId = reqId; _reqMax = reqMax;
		if (reqKey != "" && reqKey != _reqKey)
		{
			_reqKey = reqKey;
			if (_gameId != reqId) OpenGame(reqId);
			if (!_open) { _open = true; _tab = 2; }
			try { UIGlobals.PlayChatSoundEffect(2); } catch { }
		}
		if (reqKey == "") _reqKey = "";
	}

	// ====================== CHALLENGE POP-UP ======================
	// someone challenged you: a small window, also when the album is closed – accept (opens the card picker), decline or later
	// available width as if the scrollbar were always there – so showing / hiding the scrollbar never changes the layout
	private static float StableW()
	{
		float w = ImGui.GetContentRegionAvail().X;
		if (ImGui.GetScrollMaxY() <= 0) w -= ImGui.GetStyle().ScrollbarSize;
		return Math.Max(50, w);
	}

	private void DrawInvites()
	{
		if (_invites.Count == 0 || !Connected) return;
		var (id, from, at) = _invites[0];
		var vp = ImGui.GetMainViewport();
		ImGui.SetNextWindowPos(vp.Pos + new Vector2(vp.Size.X / 2, vp.Size.Y * 0.28f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
		ImGui.SetNextWindowBgAlpha(0.96f);
		bool open = true;
		if (!ImGui.Begin("Sunset Showdown – challenge###sdinvite", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
		{
			ImGui.End();
			if (!open) _invites.RemoveAt(0);
			return;
		}
		// a soft glow line on top that pulses for a few seconds
		float pulse = (float)Math.Max(0, 1 - (Time - at) / 6) * (0.5f + 0.5f * (float)Math.Sin(Time * 6));
		var dl = ImGui.GetWindowDrawList();
		Vector2 wp = ImGui.GetWindowPos(), ws = ImGui.GetWindowSize();
		dl.AddRectFilled(wp, wp + new Vector2(ws.X, 3), ImGui.GetColorU32(new Vector4(1f, 0.6f, 0.25f, 0.5f + 0.5f * pulse)));
		ImGui.TextColored(Fire, from);
		ImGui.SameLine(0, 4);
		ImGui.TextUnformatted("challenges you to Sunset Showdown!");
		ImGui.TextColored(Muted, "Pick 3 cards and fight lane by lane – venuekit.club rolls for both of you.");
		if (_invites.Count > 1) ImGui.TextColored(Muted, $"+{_invites.Count - 1} more challenge{(_invites.Count == 2 ? "" : "s")} waiting");
		ImGui.Spacing();
		ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.55f, 0.3f, 1));
		if (ImGui.Button("Accept – pick my cards"))
		{
			_invites.RemoveAt(0);
			_oppChar[id] = from;
			_open = true; _tab = 2;
			if (_album == null) LoadAlbum();
			StartPick(id);
		}
		ImGui.PopStyleColor();
		ImGui.SameLine();
		if (ImGui.Button("Decline") && !_busy) { _invites.RemoveAt(0); Decline(id, from); }
		ImGui.SameLine();
		if (ImGui.Button("Later")) _invites.RemoveAt(0);
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("The challenge stays in your Showdown list (/showdown play).");
		ImGui.End();
		if (!open && _invites.Count > 0 && _invites[0].id == id) _invites.RemoveAt(0);
	}

	private void Decline(string id, string from) => Run(async () =>
	{
		await Sd("sdDecline", id);
		await Services.Framework.RunOnFrameworkThread(() => { _sd = null; if (_pickFor == id) _pickFor = ""; });
		Services.Chat.Print($"[Sunset Showdown] You declined the challenge of {from}.");
	});

	// ====================== ROLLS ======================
	// the button: types /random <max> in the chat for you – only when you click it
	private static unsafe void SendRandom(int max)
	{
		if (max < 1 || max > 999) return;
		Services.Framework.RunOnFrameworkThread(() =>
		{
			try
			{
				var s = Utf8String.FromString("/random " + max);
				UIModule.Instance()->ProcessChatBoxEntry(s);
				s->Dtor(true);
			}
			catch (Exception e) { Services.Log.Warning("random: " + e.Message); Services.Chat.Print($"[Sunset Showdown] Please type /random {max} yourself."); }
		});
	}

	private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage m)
	{
		try
		{
			if (!Connected || m.LogKind != XivChatType.RandomNumber) return;
			bool parsed = Plugin.ParseRoll(m.Message.TextValue, out int roll, out int max);
			var pp = m.Message.Payloads.OfType<PlayerPayload>().FirstOrDefault();
			string name = pp?.PlayerName ?? "", world = pp?.World.ValueNullable?.Name.ExtractText() ?? "";
			bool own = pp == null || (name == _myName && world == _myWorld);
			// during my running match: other players' rolls disappear from my chat – only the ones that can be my opponent's stay
			var gm = _game;
			if (!own && _cfg.HideOtherRolls && _gameId != "" && gm != null && gm.Status == "play")
			{
				var ol = gm.Lane >= 0 ? gm.TheirsAt(gm.Lane) : null;
				bool maybeOpp = parsed && gm.Mode != "ai" && ol != null && ol.Alive && ol.AtkNow == max;
				if (!maybeOpp) { m.PreventOriginal(); return; }
			}
			if (!parsed) return;
			object item;
			if (own)
			{
				if (_reqId == "" || max != _reqMax) return;           // not my turn to roll
				item = new { own = true, roll, max };
			}
			else
			{
				// only rolls that fit the lane of my opponent right now
				var g = _game;
				if (g == null || g.Status != "play" || g.Lane < 0 || g.RollOpp != null) return;
				var o = g.TheirsAt(g.Lane);
				if (o == null || !o.Alive || o.AtkNow != max || world == "") return;
				item = new { h = CharHash(name, world), roll, max };
			}
			string key = _cfg.Key, dedupe = (own ? "me" : name + world) + "|" + roll + "|" + max + "|" + DateTime.UtcNow.ToString("HHmmss");
			lock (_sentRolls) { if (!_sentRolls.Add(dedupe)) return; if (_sentRolls.Count > 50) _sentRolls.Clear(); }
			_ = Task.Run(async () =>
			{
				try { await _api.Call("sdpRolls", key, new object[] { item }); }
				catch (Exception e) { Services.Log.Info("roll: " + e.Message); }
				_gameAt = DateTime.MinValue; _pollAt = DateTime.MinValue;   // show the result right away
			});
		}
		catch (Exception e) { Services.Log.Info("chat: " + e.Message); }
	}

	// the result text differs per client language: drop a "1-600" range start, then the roll is the smaller, the max the larger number
	private static readonly System.Text.RegularExpressions.Regex Nums = new(@"\d+");
	private static readonly System.Text.RegularExpressions.Regex Range = new(@"\b1\s*[-–~]\s*(\d+)");
	internal static bool ParseRoll(string text, out int roll, out int max)
	{
		roll = max = 0;
		var nums = new List<int>();
		var rm = Range.Match(text);
		string rest = text;
		if (rm.Success) { nums.Add(int.Parse(rm.Groups[1].Value)); rest = text.Remove(rm.Index, rm.Length); }
		foreach (System.Text.RegularExpressions.Match x in Nums.Matches(rest)) if (int.TryParse(x.Value, out int n)) nums.Add(n);
		if (nums.Count == 1 && !rm.Success) { roll = nums[0]; max = 999; return roll >= 1 && roll <= 999; }
		if (nums.Count < 2) return false;
		if (nums.Count > 2) { if (!rm.Success) return false; nums = nums.GetRange(0, 2); }
		roll = Math.Min(nums[0], nums[1]); max = Math.Max(nums[0], nums[1]);
		return roll >= 1 && max <= 999;
	}

	// ====================== THE SHOWDOWN TAB ======================
	private void DrawShowdown()
	{
		if (_pickFor != "") { DrawPicker(); return; }
		if (_gameId != "") { DrawGame(); return; }
		DrawSdHome();
	}

	private void DrawSdHome()
	{
		if (_sd == null && !_busy) LoadSd();
		ImGui.Spacing();
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(300, ImGui.GetContentRegionAvail().X - 10));
		ImGui.TextColored(Muted, "Pick 3 cards – their order is your lanes 1, 2 and 3. Every round all lanes fight one after another: both cards roll 1 to their attack, the lower roll loses the difference as health. Defeat all 3 enemy cards to win.");
		ImGui.PopTextWrapPos();
		ImGui.Spacing();
		DrawQueueButton();
		DrawBoardPicker();
		if (ImGui.Button("Practice vs computer")) StartPick("ai");
		ImGui.SameLine();
		if (ImGui.Button("Challenge my target")) ChallengeTarget();
		ImGui.SameLine();
		if (ImGui.SmallButton(_busy ? "Loading..." : "Refresh list") && !_busy) LoadSd();
		ImGui.TextColored(Muted, "Or right-click a player -> \"Challenge to Sunset Showdown\".");
		if (_album != null && _album.Did != "")
		{
			ImGui.TextColored(Muted, "Players in the browser challenge you from your album link:");
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy album link")) { ImGui.SetClipboardText(_cfg.BaseUrl + "/cards?u=" + _album.Did); Services.Chat.Print("[Sunset Showdown] Album link copied."); }
		}
		Status();
		DrawQuests();
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Fire, "Your Showdowns");
		var sd = _sd;
		if (sd == null) { ImGui.TextColored(Muted, "Loading..."); return; }
		if (sd.Games.Count == 0) { ImGui.TextColored(Muted, "No Showdowns yet."); return; }
		if (ImGui.BeginTable("games", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
		{
			foreach (var g in sd.Games)
			{
				ImGui.TableNextRow();
				ImGui.TableNextColumn();
				ImGui.TextColored(Muted, g.Mode == "ai" ? "Computer" : g.Mode == "game" ? "In-game" : "Duel");
				ImGui.TableNextColumn();
				ImGui.TextUnformatted(g.Opp);
				ImGui.TableNextColumn();
				string st = g.Declined != "" ? (g.Declined == "me" ? "you declined" : "declined") : g.Status == "pick" ? (g.Mine ? "waiting for the other player" : "pick your cards!") : g.Status == "play" ? "running" : g.Won == true ? "won" : "lost";
				ImGui.TextColored(g.Status == "pick" && !g.Mine ? Fire : g.Won == true ? Good : Muted, st);
				ImGui.TableNextColumn();
				if (g.Status == "pick" && !g.Mine) { if (ImGui.SmallButton("Pick cards##" + g.Id)) StartPick(g.Id); }
				else if (ImGui.SmallButton((g.Status == "done" ? "View" : "Open") + "##" + g.Id)) OpenGame(g.Id);
				if (g.Status == "done" && g.OppId != "")
				{
					ImGui.SameLine();
					if (ImGui.SmallButton("Rematch##" + g.Id)) Rematch(g.OppId, g.Opp);
				}
			}
			ImGui.EndTable();
		}
	}

	private void Rematch(string did, string name) => Run(async () =>
	{
		JsonElement r = await Sd("sdChallenge", did);
		string id = J.Str(r, "id");
		Services.Chat.Print($"[Sunset Showdown] You challenged {name} again!");
		await Services.Framework.RunOnFrameworkThread(() => StartPick(id));
	});

	// ---------- picking 3 cards ----------
	private void StartPick(string forId)
	{
		_pickFor = forId; _pick.Clear(); _pickField = ""; _gameId = ""; _game = null;
		if (_sd == null) LoadSd();
	}

	private List<(string refId, Card c, Venue v)> OwnFighters()
	{
		var l = new List<(string, Card, Venue)>();
		if (_album == null) return l;
		foreach (var v in _album.Venues)
			foreach (var c in v.Cards)
				if (!c.Locked && !c.Effect && c.Sd != null && c.Sd.Atk > 0) l.Add((v.Slug + "|" + c.Id, c, v));
		return l.OrderByDescending(x => x.Item2.Sd!.Atk).ToList();
	}
	private List<(string refId, Card c, Venue v)> OwnFields()
	{
		var l = new List<(string, Card, Venue)>();
		if (_album == null) return l;
		foreach (var v in _album.Venues) foreach (var c in v.Cards) if (!c.Locked && c.Effect && c.FxKind == "field") l.Add((v.Slug + "|" + c.Id, c, v));
		return l;
	}

	private void DrawPicker()
	{
		var own = OwnFighters();
		ImGui.TextColored(Fire, _pickFor == "ai" ? "Practice vs computer – pick 3 cards" : "Pick your 3 cards");
		ImGui.SameLine();
		if (ImGui.SmallButton("Back")) { _pickFor = ""; return; }
		ImGui.TextColored(Muted, "Click a card to add it, click again to remove it. The order is your lanes – your opponent sees them only when the battle starts.");
		for (int i = 0; i < 3; i++)
		{
			if (i > 0) ImGui.SameLine();
			var x = i < _pick.Count ? own.FirstOrDefault(o => o.refId == _pick[i]) : default;
			ImGui.TextColored(i < _pick.Count ? Ice : Muted, $"Lane {i + 1}: " + (x.c != null ? x.c.Name : "–") + "   ");
		}
		ImGui.SameLine();
		bool can = _pick.Count == 3 && !_busy;
		if (!can) ImGui.BeginDisabled();
		if (ImGui.Button("Ready!")) LockPick();
		if (!can) ImGui.EndDisabled();
		// premade decks
		var decks = _sd?.Decks.Where(d => d.Cards.Count == 3).ToList();
		if (decks != null && decks.Count > 0)
		{
			ImGui.TextColored(Muted, "Load a deck:");
			foreach (var d in decks)
			{
				ImGui.SameLine();
				if (ImGui.SmallButton((d.Name != "" ? d.Name : "Deck " + d.Slot) + "##deck" + d.Slot)) { _pick.Clear(); _pick.AddRange(d.Cards); _pickField = d.Field; }
			}
		}
		var fields = OwnFields();
		if (fields.Count > 0)
		{
			var cur = fields.FirstOrDefault(f => f.refId == _pickField);
			ImGui.SetNextItemWidth(260);
			if (ImGui.BeginCombo("Field card (optional)", cur.c != null ? cur.c.Name : "none"))
			{
				if (ImGui.Selectable("none", _pickField == "")) _pickField = "";
				foreach (var f in fields)
				{
					if (ImGui.Selectable(f.c.Name + "##" + f.refId, f.refId == _pickField)) _pickField = f.refId;
					if (ImGui.IsItemHovered()) ImGui.SetTooltip(f.c.FxText);
				}
				ImGui.EndCombo();
			}
		}
		Status();
		if (own.Count == 0) { ImGui.TextColored(Fire, "You have no cards with Sunset Showdown values yet."); return; }

		var shown = PickFilterBar(own);
		ImGui.BeginChild("##pickgrid", new Vector2(0, 0));
		ImGui.Dummy(new Vector2(0, 8));
		if (shown.Count == 0) ImGui.TextColored(Muted, "No cards match the filter.");
		float w = _cfg.CardWidth, gap = 14;
		int cols = Math.Max(1, (int)((StableW() + gap) / (w + gap)));
		var dl = ImGui.GetWindowDrawList();
		var o = new CardArt.Opts { Stats = true, Skills = _album?.Skills, Time = Time, Desc = false };
		ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap + 4));
		for (int i = 0; i < shown.Count; i++)
		{
			var (refId, c, v) = shown[i];
			if (i % cols != 0) ImGui.SameLine();
			ImGui.InvisibleButton("##pk" + i, new Vector2(w, w * CardArt.Ratio));
			bool hov = ImGui.IsItemHovered();
			if (!ImGui.IsItemVisible()) continue;
			Vector2 p = ImGui.GetItemRectMin();
			int used = _pick.Count(r => r == refId);
			o.Hover = hov;
			CardArt.Draw(dl, _tex, c, v, hov ? p - new Vector2(0, 3) : p, w, o);
			if (used > 0)
			{
				dl.AddRect(p - new Vector2(4, 4), p + new Vector2(w + 4, w * CardArt.Ratio + 4), ImGui.GetColorU32(Ice), 10, ImDrawFlags.None, 3);
				string lanes = string.Join(" ", _pick.Select((r, k) => r == refId ? "L" + (k + 1) : "").Where(s => s != ""));
				Vector2 b0 = p + new Vector2(w / 2 - CardArt.TextW(lanes, 15) / 2 - 6, w * CardArt.Ratio - 26);
				dl.AddRectFilled(b0, b0 + new Vector2(CardArt.TextW(lanes, 15) + 12, 22), ImGui.GetColorU32(Ice), 8);
				dl.AddText(ImGui.GetFont(), 15, b0 + new Vector2(6, 3), ImGui.GetColorU32(new Vector4(0.05f, 0.1f, 0.15f, 1)), lanes);
			}
			if (hov && c.Sd != null && _album != null && _album.Skills.TryGetValue(c.Sd.Sk, out var sk)) ImGui.SetTooltip(sk.Name + "\n" + sk.Text);
			if (ImGui.IsItemClicked())
			{
				int have = Math.Max(1, c.Count);
				if (used > 0 && (used >= have || _pick.Count >= 3)) _pick.RemoveAt(_pick.LastIndexOf(refId));
				else if (_pick.Count < 3) _pick.Add(refId);
			}
		}
		ImGui.PopStyleVar();
		ImGui.EndChild();
	}

	// 🔎 filter of the card picker: element, archetype, venue, name (kept while you pick)
	private string _pfEl = "", _pfArch = "", _pfVen = "", _pfQ = "";
	private static readonly Dictionary<string, string> ElName = new()
	{
		["sun"] = "Sun", ["moon"] = "Moon", ["fire"] = "Fire", ["water"] = "Water", ["nature"] = "Nature", ["electricity"] = "Electricity", ["anomaly"] = "Anomaly",
	};
	private List<(string refId, Card c, Venue v)> PickFilterBar(List<(string refId, Card c, Venue v)> own)
	{
		if (own.Count == 0) return own;
		var els = own.Select(x => x.c.Sd!.El).Where(x => x != "").Distinct().OrderBy(x => x).ToList();
		var archs = own.Select(x => x.c.Sd!.Arch).Where(x => x != "").Distinct().OrderBy(x => x).ToList();
		var vens = own.Select(x => x.v).GroupBy(v => v.Slug).Select(gr => gr.First()).ToList();
		void Combo(string id, string all, ref string cur, List<(string Key, string Label)> list, float width)
		{
			ImGui.SetNextItemWidth(width);
			string c0 = cur;
			string label = c0 == "" ? all : list.FirstOrDefault(x => x.Key == c0).Label ?? c0;
			if (ImGui.BeginCombo(id, label))
			{
				if (ImGui.Selectable(all, cur == "")) cur = "";
				foreach (var (k, l) in list) if (ImGui.Selectable(l + "##" + k, cur == k)) cur = k;
				ImGui.EndCombo();
			}
		}
		Combo("##pfel", "All elements", ref _pfEl, els.Select(e => (e, ElName.GetValueOrDefault(e, e))).ToList(), 140);
		ImGui.SameLine();
		Combo("##pfar", "All archetypes", ref _pfArch, archs.Select(a => (a, CardArt.Archetypes.GetValueOrDefault(a, a))).ToList(), 150);
		if (vens.Count > 1) { ImGui.SameLine(); Combo("##pfve", "All venues", ref _pfVen, vens.Select(v => (v.Slug, v.Name)).ToList(), 180); }
		ImGui.SameLine();
		ImGui.SetNextItemWidth(170);
		ImGui.InputTextWithHint("##pfq", "Search a card", ref _pfQ, 40);
		if (_pfEl != "" || _pfArch != "" || _pfVen != "" || _pfQ != "") { ImGui.SameLine(); if (ImGui.SmallButton("Reset##pf")) { _pfEl = _pfArch = _pfVen = _pfQ = ""; } }
		string q = _pfQ.Trim();
		return own.Where(x => (_pfEl == "" || x.c.Sd!.El == _pfEl) && (_pfArch == "" || x.c.Sd!.Arch == _pfArch) && (_pfVen == "" || x.v.Slug == _pfVen)
			&& (q == "" || x.c.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
	}

	private void LockPick()
	{
		string forId = _pickFor, field = _pickField;
		var refs = _pick.ToArray();
		Run(async () =>
		{
			JsonElement r = forId == "ai" ? await Sd("sdStartAi", refs, Array.Empty<string>(), field) : await Sd("sdPick", forId, refs, Array.Empty<string>(), field);
			var g = Game.Parse(r);
			await Services.Framework.RunOnFrameworkThread(() => { _pickFor = ""; _gameId = g.Id; _game = g; _gameAt = DateTime.UtcNow; _sd = null; });
		});
	}

	// ---------- the board ----------
	private void DrawGame()
	{
		var g = _game;
		ImGui.TextColored(Fire, "Sunset Showdown");
		if (g != null)
		{
			ImGui.SameLine();
			ImGui.TextColored(Muted, $"·  Round {g.Round}  ·  vs {g.OppName}" + (g.Moon == "new" ? "  ·  New moon" : g.Moon == "full" ? "  ·  Full moon" : ""));
		}
		ImGui.SameLine();
		if (ImGui.SmallButton("Back to the list")) { _gameId = ""; _game = null; _sd = null; return; }
		if (g != null && g.Status != "done")
		{
			ImGui.SameLine();
			if (ImGui.SmallButton("Give up")) ImGui.OpenPopup("giveup");
			if (ImGui.BeginPopup("giveup"))
			{
				ImGui.TextUnformatted("Give up this Showdown?");
				if (ImGui.Button("Yes, give up")) { Move("sdGive"); ImGui.CloseCurrentPopup(); }
				ImGui.SameLine();
				if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
				ImGui.EndPopup();
			}
		}
		Status();
		if (g == null) { ImGui.TextColored(Muted, "Loading the match..."); return; }
		// the match chat is always open: on the right (wide window) or at the bottom – with a tab for the battle log
		float full = ImGui.GetContentRegionAvail().X, chatW = full >= 760 ? 290 : 0;
		if (chatW > 0) ImGui.BeginChild("##sdmain", new Vector2(full - chatW - 8, 0));
		else ImGui.BeginChild("##sdmain", new Vector2(0, Math.Max(200, ImGui.GetContentRegionAvail().Y - 190)));
		DrawGameMain(g);
		ImGui.EndChild();
		if (chatW > 0) ImGui.SameLine(0, 8);
		DrawMatchChat(g, chatW > 0 ? new Vector2(chatW, 0) : new Vector2(0, 0));
	}

	private void DrawGameMain(Game g)
	{
		if (g.Status == "pick")
		{
			ImGui.Spacing();
			if (!g.Picked) { ImGui.TextUnformatted("Pick your 3 cards for this Showdown."); if (ImGui.Button("Pick cards")) StartPick(g.Id); }
			else ImGui.TextColored(Muted, $"Waiting for {g.OppName} to pick their cards...");
			return;
		}
		if (g.V != 2 || g.Mine.Count == 0) { ImGui.TextColored(Muted, g.OldRules ? "This Showdown was started with the old rules and has ended." : "This Showdown has ended."); return; }

		if (g.FieldName != "" || g.OppFieldName != "")
		{
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
			if (g.FieldName != "") ImGui.TextColored(Ice, "Your field: " + g.FieldName + " – " + g.FieldText);
			if (g.OppFieldName != "") ImGui.TextColored(Muted, "Their field: " + g.OppFieldName + " – " + g.OppFieldText);
			ImGui.PopTextWrapPos();
		}

		ImGui.BeginChild("##board", new Vector2(0, 0));
		// the width without a scrollbar would change the card size, the cards the height, the height the scrollbar …
		// – that made the board flicker (e.g. when a switch is shown). Always leave room for the scrollbar.
		float avail = StableW(), gap = 12;
		float colW = Math.Max(110, (avail - gap * 2) / 3);
		float w = Math.Clamp(colW - 16, 90, Math.Max(90, _cfg.CardWidth));   // up to "Card size" in the settings – a wider window gives bigger cards (and bigger ATK / HP)
		var res = g.Lane >= 0 ? g.Cur : g.Last;
		var dl = ImGui.GetWindowDrawList();
		float x0 = ImGui.GetCursorPosX();
		ImGui.TextColored(Muted, "Opponent:");
		ImGui.SameLine();
		SupDraw.Name(g.OppName, g.OppSup, new Vector4(0.9f, 0.9f, 0.92f, 1), Time);
		if (g.OppReady && g.Phase == "wait-plan") { ImGui.SameLine(); ImGui.TextColored(Good, "(ready)"); }
		float top = ImGui.GetCursorPosY();
		float maxY = top;
		FxBegin(g);
		for (int L = 0; L < 3; L++)
		{
			ImGui.SetCursorPos(new Vector2(x0 + L * (colW + gap), top));
			ImGui.BeginGroup();
			var m = g.MineAt(L); var o = g.TheirsAt(L);
			bool cur = g.Lane == L;
			ImGui.TextColored(cur ? Fire : Muted, $"Lane {L + 1}" + (cur ? "  < now" : ""));
			DrawFighter(dl, o, w, g.OppSw != null && g.OppSw.Contains(L));
			if (o != null) FxCard(L, "opp", _fighterMin, w);
			// result of this lane
			bool fight = m != null && o != null && m.Alive && o.Alive;
			float ry = ImGui.GetCursorPosY();
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + colW - 6);
			var e = res.FirstOrDefault(x => x.T == "lane" && x.L == L);
			if (fight && e != null)
			{
				ImGui.TextColored(e.Win == "A" ? Good : e.Win == "B" ? Fire : Muted, $"{e.A} : {e.B}");
				ImGui.SameLine();
				string dmg = e.Win == "" ? "same roll" : e.Nosw ? "switching – no damage" : (e.Win == "A" ? e.Cb : e.Ca) + " -" + e.Dmg + (e.Bonus ? " +" : "") + (e.Allin > 0 ? " x" + e.Allin : "") + (e.Back > 0 ? " · back " + e.Back : "");
				ImGui.TextColored(Muted, dmg);
				if (e.Ko != "") ImGui.TextColored(Fire, e.Ko + " is out!");
			}
			else if (cur && g.Phase == "roll")
				ImGui.TextColored(Ice, $"You {(g.RollMe?.ToString() ?? "?")} : {(g.RollOpp?.ToString() ?? "?")} {g.OppName}");
			else if (!fight) ImGui.TextColored(m != null && m.Alive ? Good : Muted, m != null && m.Alive ? "Lane won – your card waits" : o != null && o.Alive ? "Lane lost" : "");
			else ImGui.TextUnformatted(" ");
			ImGui.PopTextWrapPos();
			ImGui.SetCursorPosY(Math.Max(ImGui.GetCursorPosY(), ry + ImGui.GetTextLineHeightWithSpacing() * 3));
			DrawFighter(dl, m, w, g.Sw != null && g.Sw.Contains(L));
			if (m != null) FxCard(L, "me", _fighterMin, w);
			DrawSkill(g, m, L, colW);
			ImGui.EndGroup();
			maxY = Math.Max(maxY, ImGui.GetItemRectMax().Y - ImGui.GetWindowPos().Y + ImGui.GetScrollY());
		}
		if (!_wLive) FxDraw(g);   // ✨ Nova boards + effects (Fx.cs) – with the world view on, the effects fly in the world (World.cs)
		ImGui.SetCursorPos(new Vector2(x0, maxY + 6));
		ImGui.TextColored(Muted, "You:");
		ImGui.SameLine();
		SupDraw.Name(g.MeName, g.MeSup, new Vector4(0.9f, 0.9f, 0.92f, 1), Time);
		// what happened at the start / end of the round
		foreach (var fx in res.Where(x => x.T == "fx")) ImGui.TextColored(fx.S == "A" ? Ice : Muted, fx.Text);
		foreach (var sw in res.Where(x => x.T == "switch" || x.T == "merge")) ImGui.TextColored(Muted, sw.T == "merge" ? "No lane could fight any more – the cards closed up." : SwitchText(sw, g));
		ImGui.Separator();
		DrawAction(g);
		ImGui.Spacing();
		ImGui.EndChild();
	}

	private bool _logTab;   // the chat panel shows the battle log instead of the chat

	private Vector2 _fighterMin;   // where the last card was drawn (effects)
	private void DrawFighter(ImDrawListPtr dl, Fighter? f, float w, bool switching)
	{
		if (f == null) { ImGui.Dummy(new Vector2(w, 20)); return; }
		float h = w * CardArt.Ratio;
		ImGui.Dummy(new Vector2(w, h));
		Vector2 p = ImGui.GetItemRectMin();
		_fighterMin = p;
		bool hov = ImGui.IsItemHovered();
		CardArt.Draw(dl, _tex, f.Card!, f.Venue, p, w, new CardArt.Opts { Stats = true, Skills = _album?.Skills, Hp = f.Hp, Time = Time, Desc = false, Hover = hov && f.Alive });
		if (!f.Alive)
		{
			dl.AddRectFilled(p, p + new Vector2(w, h), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.72f)), w * 0.06f);
			string ko = "KO";
			dl.AddText(ImGui.GetFont(), w * 0.3f, p + new Vector2(w / 2 - CardArt.TextW(ko, w * 0.3f) / 2, h / 2 - w * 0.15f), ImGui.GetColorU32(Fire), ko);
		}
		if (switching) dl.AddRect(p - new Vector2(3, 3), p + new Vector2(w + 3, h + 3), ImGui.GetColorU32(Ice), 8, ImDrawFlags.None, 2);
		if (hov && _album != null && _album.Skills.TryGetValue(f.Sk, out var sk)) ImGui.SetTooltip(f.Name + "\n" + sk.Name + (f.Silenced ? " (silenced)" : "") + "\n" + sk.Text);
		// HP bar
		ImGui.Dummy(new Vector2(w, 14));
		Vector2 b0 = ImGui.GetItemRectMin(), b1 = b0 + new Vector2(w, 12);
		float k = f.Max > 0 ? Math.Clamp((float)f.Hp / f.Max, 0, 1) : 0;
		dl.AddRectFilled(b0, b1, ImGui.GetColorU32(new Vector4(0.15f, 0.15f, 0.18f, 1)), 4);
		var col = k > 0.5f ? Good : k > 0.25f ? new Vector4(1f, 0.8f, 0.3f, 1) : Fire;
		if (k > 0) dl.AddRectFilled(b0, new Vector2(b0.X + w * k, b1.Y), ImGui.GetColorU32(col), 4);
		string hp = $"{Math.Max(0, f.Hp)} / {f.Max}";
		dl.AddText(ImGui.GetFont(), 12, new Vector2(b0.X + w / 2 - CardArt.TextW(hp, 12) / 2, b0.Y), ImGui.GetColorU32(new Vector4(1, 1, 1, 1)), hp);
		// status
		var chips = new List<string>();
		if (f.Burn) chips.Add("burning");
		if (f.Shield) chips.Add("shield");
		if (f.Silenced) chips.Add("silenced");
		if (f.Stacks > 0) chips.Add($"tide {f.Stacks}/3");
		if (f.Ab > 0) chips.Add($"+{f.Ab} ATK");
		if (f.Rb > 0) chips.Add($"+{f.Rb} roll");
		ImGui.TextColored(Ice, chips.Count > 0 ? string.Join(" · ", chips) : " ");
	}

	private void DrawSkill(Game g, Fighter? m, int L, float colW)
	{
		if (m == null || !m.Alive || _album == null || !_album.Skills.TryGetValue(m.Sk, out var sk)) return;
		if (sk.Kind != "active" || g.Phase != "plan")
		{
			// passive / reactive skills work by themselves – nothing to click
			ImGui.TextColored(Muted, sk.Name + (sk.Kind == "active" ? " (next round)" : sk.Kind == "reactive" ? " (works by itself)" : " (passive, works by itself)"));
			if (ImGui.IsItemHovered()) ImGui.SetTooltip(sk.Text);
			return;
		}
		if (g.Plan.TryGetValue(L, out int t))
		{
			string to = sk.Target == "self" ? "" : sk.Target == "amount" ? $" -> {t} HP to ATK" : sk.Target == "predict" ? (t == 1 ? " -> Loss" : " -> Win")
				: sk.Target == "enemy" ? $" -> enemy lane {t + 1}" : sk.Target == "any" && t >= 3 ? $" -> enemy lane {t - 2}" : $" -> your lane {t + 1}";
			ImGui.TextColored(Good, "Planned: " + sk.Name + to);
			if (ImGui.SmallButton("Undo##sk" + L)) Move("sdSkill", L, -1);
			return;
		}
		if (_skPick != L)
		{
			ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.42f, 0.62f, 1f));
			ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.22f, 0.55f, 0.8f, 1f));
			bool use = ImGui.Button("Use skill: " + sk.Name + "##sk" + L);
			ImGui.PopStyleColor(2);
			if (use)
			{
				if (sk.Target == "self") Move("sdSkill", L, L);
				else { _skPick = L; _amount = Math.Min(50, Math.Max(1, m.Hp - 1)); }
			}
			if (ImGui.IsItemHovered()) ImGui.SetTooltip(sk.Text);
			return;
		}
		// choose the target
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + colW - 6);
		if (sk.Target == "amount")
		{
			ImGui.TextUnformatted("How much HP into ATK?");
			ImGui.SetNextItemWidth(colW - 20);
			ImGui.SliderInt("##amt" + L, ref _amount, 1, Math.Max(1, m.Hp - 1));
			if (ImGui.SmallButton("OK##amt" + L)) Move("sdSkill", L, _amount);
		}
		else if (sk.Target == "predict")
		{
			ImGui.TextUnformatted("Your prediction for this lane:");
			if (ImGui.SmallButton("Win##pr" + L)) Move("sdSkill", L, 0);
			ImGui.SameLine();
			if (ImGui.SmallButton("Loss##pr" + L)) Move("sdSkill", L, 1);
		}
		else
		{
			if (sk.Target != "enemy") LaneButtons(g.Mine, 0, "Your lane:", L);
			if (sk.Target == "enemy" || sk.Target == "any") LaneButtons(g.Theirs, sk.Target == "any" ? 3 : 0, "Enemy lane:", L);
		}
		ImGui.SameLine();
		if (ImGui.SmallButton("x##skx" + L)) _skPick = -1;
		ImGui.PopTextWrapPos();
	}

	private void LaneButtons(List<Fighter?> list, int off, string label, int L)
	{
		ImGui.TextUnformatted(label);
		for (int t = 0; t < 3; t++)
		{
			if (t >= list.Count || list[t] == null || !list[t]!.Alive) continue;
			ImGui.SameLine();
			if (ImGui.SmallButton($"{t + 1}##ln{L}_{off}_{t}")) Move("sdSkill", L, t + off);
		}
	}

	private void DrawAction(Game g)
	{
		if (g.Status == "done")
		{
			if (g.Declined != "") ImGui.TextColored(Muted, g.Declined == "me" ? "You declined this challenge." : "They declined your challenge.");
			else ImGui.TextColored(g.Winner == "me" ? Good : Fire, g.Winner == "me" ? "You won!" : "You lost.");
			if (g.Winner == "me" && g.MeSup?.Tier == "nova") Sparks(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
			if (g.GaveUp != "") { ImGui.SameLine(); ImGui.TextColored(Muted, g.GaveUp == "me" ? "(you gave up)" : "(they gave up)"); }
			if (ImGui.Button("Back to the list")) { _gameId = ""; _game = null; _sd = null; }
			return;
		}
		switch (g.Phase)
		{
			case "plan":
				{
					if (g.Mine.Any(f => f != null && f.Alive && _album != null && _album.Skills.TryGetValue(f.Sk, out var ks) && ks.Kind == "active"))
						ImGui.TextColored(Ice, "Skills: press \"Use skill\" under a card (once per round), pick the target – then Fight!");
					ImGui.TextUnformatted("Switch:");
					int[][] pairs = { new[] { 0, 1 }, new[] { 0, 2 }, new[] { 1, 2 } };
					foreach (var p in pairs)
					{
						var a = g.MineAt(p[0]); var b = g.MineAt(p[1]);
						if (!((a?.Alive ?? false) || (b?.Alive ?? false))) continue;
						bool on = g.Sw != null && g.Sw[0] == p[0] && g.Sw[1] == p[1];
						ImGui.SameLine();
						if (ImGui.SmallButton((on ? "[x] " : "") + $"Lane {p[0] + 1} <> {p[1] + 1}##sw{p[0]}{p[1]}")) Move("sdSwitch", p[0], p[1]);
					}
					ImGui.SameLine();
					if (ImGui.SmallButton((g.Sw == null ? "[x] " : "") + "No switch##sw-")) Move("sdSwitch", -1, -1);
					ImGui.TextColored(Muted, "A switch costs a turn: both cards still fight in their old lanes this round, but only take damage. They trade places at the end of the round.");
					if (ImGui.Button("Fight!", new Vector2(320, 34)) && !_busy) Move("sdRoll");
					break;
				}
			case "wait-plan": ImGui.TextColored(Muted, $"{g.OppName} is planning..."); break;
			case "react":
				ImGui.TextUnformatted($"Lane {g.Lane + 1}: {g.EffMe} : {g.EffOpp}  ({g.ReactLeft} s)");
				if (ImGui.Button("Pass")) Move("sdReact", -1);
				break;
			case "wait-react": ImGui.TextColored(Muted, $"{g.OppName} may react..."); break;
			default:
				ImGui.TextColored(Muted, $"Lane {g.Lane + 1}: rolling...");
				break;
		}
	}

	// ====================== MATCH CHAT ======================
	// only the two players; the server's rolls show here like /random. Sending only with Enter or the button.
	private string _chatIn = "";
	private int _chatSeen = -1;
	private bool _chatBusy;
	private DateTime _gameDoneAt = DateTime.UtcNow;

	private void DrawMatchChat(Game g, Vector2 size)
	{
		ImGui.BeginChild("##sdchat", size);
		// tabs: chat ⇄ battle log
		void Tab(string label, bool on, bool log)
		{
			if (on) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.25f, 0.4f, 0.55f, 1));
			if (ImGui.SmallButton(label)) _logTab = log;
			if (on) ImGui.PopStyleColor();
		}
		Tab("Match chat##tabc", !_logTab, false);
		ImGui.SameLine(0, 4);
		Tab("Battle log##tabl", _logTab, true);
		if (_logTab)
		{
			ImGui.BeginChild("##sdlogl", new Vector2(0, 0));
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
			if (g.Log.Count == 0) ImGui.TextColored(Muted, "Nothing happened yet.");
			foreach (var e in Enumerable.Reverse(g.Log)) { string t = EvText(e, g); if (t != "") ImGui.TextColored(e.S == "B" ? Muted : new Vector4(0.9f, 0.9f, 0.92f, 1), t); }
			ImGui.PopTextWrapPos();
			ImGui.EndChild();
			ImGui.EndChild();
			return;
		}
		float inputH = g.Ai ? ImGui.GetTextLineHeightWithSpacing() : ImGui.GetFrameHeightWithSpacing() + 4;
		ImGui.BeginChild("##sdmsgs", new Vector2(0, -inputH));
		bool atEnd = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 20;
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
		if (g.Chat.Count == 0) ImGui.TextColored(Muted, g.Ai ? "No rolls yet." : $"No messages yet – say hi to {g.OppName}!");
		foreach (var x in g.Chat)
		{
			string tm = DateTimeOffset.FromUnixTimeSeconds(x.T).ToLocalTime().ToString("HH:mm");
			bool me = x.From == "me";
			var nameCol = me ? Ice : Fire;
			ImGui.TextColored(Muted, tm);
			ImGui.SameLine(0, 5);
			if (x.Sys == "roll")
			{
				ImGui.TextColored(nameCol, (me ? g.MeName : g.OppName));
				ImGui.SameLine(0, 4);
				ImGui.TextUnformatted($"rolls {x.Roll}");
				ImGui.SameLine(0, 4);
				ImGui.TextColored(Muted, $"(1–{x.Max}) · Lane {x.Lane}" + (x.Rr ? " · re-roll" : ""));
			}
			else
			{
				ImGui.TextColored(nameCol, (me ? g.MeName : g.OppName) + ":");
				ImGui.SameLine(0, 4);
				ImGui.TextWrapped(x.M);
			}
		}
		ImGui.PopTextWrapPos();
		if (g.Chat.Count != _chatSeen) { if (atEnd || _chatSeen < 0 || (g.Chat.Count > 0 && g.Chat[^1].From == "me")) ImGui.SetScrollHereY(1f); _chatSeen = g.Chat.Count; }
		ImGui.EndChild();
		if (g.Ai) ImGui.TextColored(Muted, "The rolls show up here.");
		else
		{
			ImGui.SetNextItemWidth(Math.Max(60, ImGui.GetContentRegionAvail().X - 60));
			bool enter = ImGui.InputTextWithHint("##sdchatin", "Say something nice...", ref _chatIn, 200, ImGuiInputTextFlags.EnterReturnsTrue);
			ImGui.SameLine();
			if ((ImGui.Button("Send") || enter) && !_chatBusy && _chatIn.Trim() != "") { SendChat(g.Id, _chatIn.Trim()); ImGui.SetKeyboardFocusHere(-1); }
		}
		ImGui.EndChild();
	}

	private void SendChat(string id, string text)
	{
		_chatBusy = true;
		string key = _cfg.Key;
		_ = Task.Run(async () =>
		{
			try
			{
				var r = await _api.Call("sdpCall", key, "sdChat", new object?[] { id, text });
				var list = Game.ChatList(r);
				await Services.Framework.RunOnFrameworkThread(() => { _chatIn = ""; if (_game != null && _game.Id == id) _game.Chat = list; });
			}
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { Services.Chat.Print("[Sunset Showdown] " + e.Message); }
			finally { _chatBusy = false; }
		});
	}

	// Nova supporters: sparks around "You won!" (a few seconds after the end)
	private double _winAt;
	private string _winId = "";
	private void Sparks(Vector2 a, Vector2 b)
	{
		if (_winId != _gameId) { _winId = _gameId; _winAt = Time; }
		float t = (float)(Time - _winAt);
		if (t > 2.5f) return;
		var dl = ImGui.GetForegroundDrawList();
		Vector2 c = (a + b) / 2;
		Vector4[] cols = { new(0.5f, 0.86f, 1f, 1), new(0.79f, 0.61f, 1f, 1), new(1f, 0.54f, 0.3f, 1), new(1, 1, 1, 1) };
		for (int i = 0; i < 24; i++)
		{
			double ang = i / 24.0 * Math.PI * 2;
			float d = 20 + t * (90 + (i % 5) * 18), al = Math.Max(0, 1 - t / 2.5f);
			var col = cols[i % 4]; col.W = al;
			dl.AddCircleFilled(c + new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang) * 0.6f) * d, 3.5f * al + 1, ImGui.GetColorU32(col));
		}
	}

	private static string SwitchText(Ev e, Game g) => e.S == "A" ? $"You switched lane {e.A + 1} <> {e.B + 1}" : $"{g.OppName} switched lane {e.A + 1} <> {e.B + 1}";

	private string EvText(Ev e, Game g)
	{
		switch (e.T)
		{
			case "lane":
				return $"#{e.N} · Lane {e.L + 1}: {e.A} vs {e.B}" + (e.Win != "" ? " -> " + (e.Win == "A" ? e.Cb : e.Ca) + " -" + e.Dmg + (e.Nosw ? " (switching)" : "") : " -> same roll") + (e.Ko != "" ? " · " + e.Ko + " is out" : "");
			case "switch": return SwitchText(e, g);
			case "merge": return "cards closed up";
			case "item": return e.Name + ": " + e.Text;
			case "skill": return e.Card + ": " + (_album != null && _album.Skills.TryGetValue(e.Sk, out var s) ? s.Name : e.Sk);
			case "fx": return "· " + e.Text;
			case "start": return "Battle started";
			case "giveup": return (e.S == "A" ? "You" : g.OppName) + " gave up";
			default: return "";
		}
	}
}
