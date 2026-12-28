using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Pictomancy;
using System.Numerics;

namespace SunsetShowdown;

// 🌍 The match in the game world (optional, OFF by default – Settings → "Show my matches in the game world").
//  • every card is drawn with the same code as in the window (CardArt: finishes, Nova nebula, ranks, live ATK/HP)
//    into its own texture, every frame – so all effects keep moving
//  • Pictomancy (sourpuh, AGPL-3.0) puts these textures into the world with depth: pillars and people in front hide them
//  • the battle effects (Fx.cs) fly between the places of the cards on the screen
//  • opponent close by (15 yalms) → the field lies between the two of you, your cards in front of you, theirs in front of them;
//    otherwise (or "Always in front of me") their row stands a few metres in front of you, facing you
// Only on this screen – nothing is sent anywhere. Idea: HoloDuel by Sunset Coast.
// If anything in here fails, it switches itself off (with a note in the settings) – the window keeps working.
public sealed partial class Plugin
{
	private PctContext? _pct;
	private bool _wFailed;
	private string _wStatus = "";
	private bool _wLive;   // the world board was drawn in the last frame → the window leaves the battle effects to it
	private readonly Dictionary<(int, string), IDrawListTextureWrap> _wTex = new();
	private Vector3 _wAnchor;
	private float _wYaw;
	private ushort _wTerr;
	private string _wGame = "";
	private readonly Dictionary<string, string> _oppChar = new();   // match → opponent's character (from the challenge / invite) – only kept here
	private const float WTexW = 300;      // texture width of one card (pixels)
	private const float WBar = 26;        // HP bar under the card (pixels)

	private bool WorldWanted => _cfg.WorldCards && !_wFailed && _gameId != "";

	private void DrawWorld()
	{
		bool was = _wLive;
		_wLive = false;
		if (_wFailed || (!_cfg.WorldCards && !_cfg.WatchTournaments)) { if (_wTex.Count > 0) WorldRelease(); return; }
		var me = Services.ObjectTable.LocalPlayer;
		Game? g = null; IPlayerCharacter? a = null, b = null; bool spect = false;
		var own = _game;
		if (_cfg.WorldCards && own != null && me != null && own.V == 2 && own.Mine.Count > 0 && own.Status != "pick" && !(own.Status == "done" && (DateTime.UtcNow - _gameDoneAt).TotalSeconds > 90))
		{ g = own; a = me; }   // your own match (the last picture stays a little after the end)
		else if (_cfg.WatchTournaments && _watch != null && _watch.V == 2 && _watch.Mine.Count > 0 && _watch.Status != "pick" && WatchChars() is { } wc)
		{ g = _watch; a = wc.A; b = wc.B; spect = true; }   // 🏆 a tournament match nearby (Watch.cs)
		if (g == null || a == null) { if (was) _fxRects.Clear(); _sfxQ.Clear(); return; }
		try { DrawWorldInner(g, a, b, spect); }
		catch (Exception e)
		{
			_wFailed = true; _wLive = false;
			_wStatus = "The world view stopped: " + e.Message;
			Services.Log.Error(e, "Sunset Showdown world view");
			try { WorldRelease(); _pct?.Dispose(); } catch { }
			_pct = null;
		}
		if (was && !_wLive) _fxRects.Clear();
		if (_wLive) SfxTick(); else _sfxQ.Clear();   // 🔊 only with the world view (Sfx.cs)
	}

	// me = the character of side A (you, or the first player when you watch) · spect: watching – both rows in front of their players, no buttons
	private void DrawWorldInner(Game g, IPlayerCharacter me, IPlayerCharacter? forcedOpp, bool spect)
	{
		ushort terr = (ushort)Services.ClientState.TerritoryType;
		Vector3 P = me.Position;
		float S = Math.Clamp(_cfg.WorldSize, 0.5f, 2.5f);
		float cw = 0.55f * S, ch = cw * (CardArt.Ratio + WBar / WTexW), gap = cw * 1.28f;
		float lift = Math.Clamp(_cfg.WorldHeight, -1f, 2f);

		// ---- where the two rows stand
		var opp = spect ? forcedOpp : _cfg.WorldFixed ? null : WorldOpp(g, me);
		Vector3 dir, meRow, oppRow;
		if (opp != null)
		{
			var d = opp.Position - P; d.Y = 0;
			float len = Math.Max(0.5f, d.Length());
			dir = d / len;
			float k = Math.Min(1.4f, len * 0.3f);
			meRow = P + dir * k; oppRow = opp.Position - dir * k;
			_wGame = "";   // when they walk away, anchor anew
		}
		else
		{
			if (_wGame != g.Id || _wTerr != terr || Vector3.Distance(P, _wAnchor) > 8) { _wAnchor = P; _wYaw = me.Rotation; _wGame = g.Id; _wTerr = terr; }
			dir = new Vector3(MathF.Sin(_wYaw), 0, MathF.Cos(_wYaw));
			meRow = _wAnchor + dir * 1.5f; oppRow = _wAnchor + dir * (1.5f + 3.2f * S);
		}
		var side = new Vector3(dir.Z, 0, -dir.X);
		// lane 1 on the left of the screen, like in the window
		if (Services.GameGui.WorldToScreen(meRow - side, out var sl) && Services.GameGui.WorldToScreen(meRow + side, out var sr) && sl.X > sr.X) side = -side;

		var cards = new List<(int L, string Row, Fighter F, Vector3 C, bool Sw)>();
		for (int L = 0; L < 3; L++)
		{
			var m = g.MineAt(L); var o = g.TheirsAt(L);
			float off = (L - 1) * gap;
			float hOpp = spect ? 1.35f : 1.75f, hMe = spect ? 1.35f : 0.95f;   // watching: both rows at the same height
			if (o != null) cards.Add((L, "opp", o, oppRow + side * off + Vector3.UnitY * (hOpp * S + lift), g.OppSw != null && g.OppSw.Contains(L)));
			if (m != null) cards.Add((L, "me", m, meRow + side * off + Vector3.UnitY * (hMe * S + lift), g.Sw != null && g.Sw.Contains(L)));
		}

		// 🔊 the end of the match: a fanfare for the winner (and for everyone watching)
		if (g.Status == "done" && _wWinSeen != g.Id)
		{
			_wWinSeen = g.Id;
			if ((spect || g.Winner == "me") && (spect || (DateTime.UtcNow - _gameDoneAt).TotalSeconds < 8)) Sfx("victory", 0.7);
		}

		FxOnShow(g);   // first: the new lane results tell when a deadly hit lands (WorldKoAt)
		// ---- KO: a card that dies shatters into pieces and is gone (WorldShards) – a card that was out already is not shown
		var breaking = new HashSet<(int, string)>();
		cards.RemoveAll(c =>
		{
			var k = (g.Id, c.L, c.Row);
			string cid = c.F.Card?.Id ?? "";
			// a card that broke once stays gone (cards do not come back – the view may still show it alive for a moment)
			if (_wDie.TryGetValue(k, out double t0) && _wDieCard.GetValueOrDefault(k) == cid)
			{
				if (Time < t0) return false;                 // the deadly hit is still flying
				if (Time - t0 > ShatterTime) return true;
				breaking.Add((c.L, c.Row));
				return false;
			}
			if (c.F.Alive) { _wSeenAlive[k] = cid; return false; }
			if (!_wSeenAlive.ContainsKey(k)) return true;    // was out already
			// it just died: at the hit of the lane (FxOnShow → WorldKoAt), else (burn, skills …) right now
			t0 = _wKoAt.TryGetValue(k, out double at) && at > Time - 0.2 ? at : Time;
			_wDie[k] = t0; _wDieCard[k] = cid;
			Sfx("shatter", Math.Max(0, t0 - Time));
			return Time < t0 ? false : !breaking.Add((c.L, c.Row));
		});

		// ---- the cards as textures (every frame – finishes, nebula and effects move)
		foreach (var c in cards) WorldCardTex(g, (c.L, c.Row), c.F, c.Sw, false);   // no KO sign in the world – the card breaks instead
		foreach (var gone in _wTex.Keys.Where(key => !cards.Any(c => (c.L, c.Row) == key)).ToList()) { _wTex[gone].Dispose(); _wTex.Remove(gone); }

		// ---- into the world
		_pct ??= PctService.Initialize(Services.PluginInterface, new PctOptions { EnableVfxRenderer = false, EnableKtkOutput = false });
		var rects = new Dictionary<(int, string), (Vector2 Min, Vector2 Max)>();
		var full = new Dictionary<(int, string), (Vector2 Min, Vector2 Max)>();
		var shards = new List<(IDrawListTextureWrap Tex, (Vector2 TL, Vector2 TR, Vector2 BL, Vector2 BR) Q, double T0, int Seed)>();
		using (var draw = PctService.Draw(hints: new PctDrawHints { DefaultParams = new PctDxParams { OccludedAlpha = 0.22f, OcclusionTolerance = 0.12f } }))
		{
			if (draw == null) return;   // cutscene, loading screen …
			foreach (var c in cards)
			{
				if (!_wTex.TryGetValue((c.L, c.Row), out var tex)) continue;
				// gently floating, like a hologram
				var center = c.C + Vector3.UnitY * (0.03f * S * MathF.Sin((float)Time * 1.6f + c.L * 1.3f + (c.Row == "me" ? 0 : 2)));
				var right = side * cw;
				var down = -Vector3.UnitY * ch;
				// seen from behind: flip, so the card is never mirrored
				Vector3 tl = center - right / 2 - down / 2, tr = tl + right, bl = tl + down;
				if (Services.GameGui.WorldToScreen(tl, out var a) && Services.GameGui.WorldToScreen(tr, out var b) && Services.GameGui.WorldToScreen(bl, out var e))
					if ((b.X - a.X) * (e.Y - a.Y) - (b.Y - a.Y) * (e.X - a.X) < 0) right = -right;
				if (breaking.Contains((c.L, c.Row)))
				{
					var q = WorldQuad(center - right / 2 - down / 2, right, down);
					if (q != null) shards.Add((tex, q.Value, _wDie[(g.Id, c.L, c.Row)], c.L * 7 + (c.Row == "me" ? 0 : 3)));
					continue;
				}
				draw.AddImage(tex, center, right, down);
				// where it is on the screen (for the battle effects) – only the card, not the HP bar
				var cardDown = -Vector3.UnitY * (cw * CardArt.Ratio);
				var r = WorldRect(center - right / 2 - down / 2, right, cardDown);
				if (r != null) rects[(c.L, c.Row)] = r.Value;
				var rf = WorldRect(center - right / 2 - down / 2, right, down);
				if (rf != null) full[(c.L, c.Row)] = rf.Value;
			}
		}

		foreach (var sh in shards) WorldShards(sh.Tex, sh.Q, sh.T0, sh.Seed);

		// ---- battle effects between the cards
		FxOnShow(g);
		_fxRects.Clear();
		_fxBoard = null;
		foreach (var kv in rects)
		{
			_fxRects[kv.Key] = kv.Value;
			_fxBoard = _fxBoard == null ? kv.Value : (Vector2.Min(_fxBoard.Value.Min, kv.Value.Min), Vector2.Max(_fxBoard.Value.Max, kv.Value.Max));
		}
		if (_fxRects.Count > 0) FxDraw(g, ImGui.GetBackgroundDrawList(), false);
		_wLive = true;
		_wStatus = "";

		// ---- playing in the world: skills under your cards, switch + Fight on one side, chat / battle log on the other
		if (!spect && _cfg.WorldControls && full.Count > 0) WorldControls(g, full);
		if (spect && full.Count > 0) WatchLabel(g, full);
		WorldInfo(g, rects, cards.ToDictionary(c => (c.L, c.Row), c => c.F), spect);
	}

	// ⓘ on the opponent's cards (watching: on all cards) – mouse over shows the card's skill and numbers
	private bool _wAlbumAsked;
	private void WorldInfo(Game g, Dictionary<(int, string), (Vector2 Min, Vector2 Max)> rects, Dictionary<(int, string), Fighter> fighters, bool spect)
	{
		if (_album == null && !_wAlbumAsked && Connected) { _wAlbumAsked = true; LoadAlbum(); }   // the skill texts come with the album
		foreach (var kv in rects)
		{
			if (!spect && kv.Key.Item2 != "opp") continue;
			if (!fighters.TryGetValue(kv.Key, out var f)) continue;
			var r = kv.Value;
			float sz = Math.Clamp((r.Max.X - r.Min.X) * 0.14f, 16, 26);
			ImGui.SetNextWindowPos(new Vector2(r.Max.X - sz * 0.35f, r.Min.Y - sz * 0.35f), ImGuiCond.Always, new Vector2(0.5f, 0.5f));
			ImGui.SetNextWindowBgAlpha(0);
			ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
			ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
			try
			{
				if (ImGui.Begin("##sdw_i" + kv.Key.Item1 + kv.Key.Item2, WFlags | ImGuiWindowFlags.NoBackground))
				{
					ImGui.InvisibleButton("##i", new Vector2(sz, sz));
					bool hov = ImGui.IsItemHovered();
					var dl = ImGui.GetWindowDrawList();
					Vector2 c = ImGui.GetItemRectMin() + new Vector2(sz / 2, sz / 2);
					dl.AddCircleFilled(c, sz / 2, ImGui.GetColorU32(hov ? new Vector4(0.25f, 0.6f, 0.9f, 1) : new Vector4(0.06f, 0.09f, 0.15f, 0.88f)));
					dl.AddCircle(c, sz / 2, ImGui.GetColorU32(new Vector4(0.62f, 0.86f, 1, 0.95f)), 24, 1.6f);
					float fs = sz * 0.72f; string i = "i";
					dl.AddText(ImGui.GetFont(), fs, c - new Vector2(CardArt.TextW(i, fs) / 2, fs / 2), ImGui.GetColorU32(new Vector4(1, 1, 1, 1)), i);
					if (hov) WorldInfoTip(f);
				}
			}
			finally { ImGui.End(); ImGui.PopStyleVar(2); }
		}
	}
	private void WorldInfoTip(Fighter f)
	{
		ImGui.BeginTooltip();
		ImGui.PushTextWrapPos(ImGui.GetFontSize() * 22);
		ImGui.TextColored(Fire, f.Name);
		string el = f.El != "" ? char.ToUpper(f.El[0]) + f.El[1..] : "";
		string line = string.Join(" · ", new[] { el, CardArt.Archetypes.GetValueOrDefault(f.Arch, "") }.Where(x => x != ""));
		if (line != "") ImGui.TextColored(Muted, line);
		ImGui.TextUnformatted($"ATK {(f.AtkNow > 0 ? f.AtkNow : f.Atk)}   ·   HP {Math.Max(0, f.Hp)} / {f.Max}");
		if (_album != null && _album.Skills.TryGetValue(f.Sk, out var sk))
		{
			ImGui.Spacing();
			ImGui.TextColored(Ice, sk.Name + (sk.Kind == "active" ? "  (active)" : sk.Kind == "reactive" ? "  (reaction)" : "  (passive)") + (f.Silenced ? "  – silenced" : ""));
			ImGui.TextUnformatted(sk.Text);
		}
		else if (f.Sk != "") ImGui.TextColored(Muted, "Skill: " + f.Sk);
		var chips = new List<string>();
		if (f.Burn) chips.Add("burning");
		if (f.Shield) chips.Add("shield");
		if (f.Stacks > 0) chips.Add($"tide {f.Stacks}/3");
		if (f.Ab > 0) chips.Add($"+{f.Ab} ATK");
		if (f.Rb > 0) chips.Add($"+{f.Rb} roll");
		if (!f.Alive) chips.Add("out");
		if (chips.Count > 0) { ImGui.Spacing(); ImGui.TextColored(Good, string.Join(" · ", chips)); }
		ImGui.PopTextWrapPos();
		ImGui.EndTooltip();
	}

	// watching: who plays, which tournament, which round – above the field
	private void WatchLabel(Game g, Dictionary<(int, string), (Vector2 Min, Vector2 Max)> full)
	{
		Vector2 bmin = new(float.MaxValue), bmax = new(float.MinValue);
		foreach (var r in full.Values) { bmin = Vector2.Min(bmin, r.Min); bmax = Vector2.Max(bmax, r.Max); }
		var dl = ImGui.GetBackgroundDrawList();
		var gold = new Vector4(0.96f, 0.78f, 0.29f, 1);
		string t1 = g.Tour != "" ? g.Tour : "Tournament";
		string t2 = g.Status == "done" ? (g.Winner == "me" ? g.MeName : g.OppName) + " wins!" : g.MeName + "   vs   " + g.OppName;
		string t3 = g.Status == "done" ? "Final round " + g.Round : "Round " + g.Round;
		float f1 = 30, f2 = 26, f3 = 20, icon = 28, pad = 16, gap = 6;
		string cup = FontAwesomeIcon.Trophy.ToIconString();
		float iw = icon + 10;
		float w1 = iw + CardArt.TextW(t1, f1), w2 = CardArt.TextW(t2, f2), w3 = CardArt.TextW(t3, f3);
		float bw = Math.Max(w1, Math.Max(w2, w3)) + pad * 2, bh = f1 + f2 + f3 + gap * 2 + pad * 2 - 6;
		float cx = (bmin.X + bmax.X) / 2, y0 = bmin.Y - bh - 18;
		Vector2 p0 = new(cx - bw / 2, y0), p1 = new(cx + bw / 2, y0 + bh);
		dl.AddRectFilled(p0 + new Vector2(3, 4), p1 + new Vector2(3, 4), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), 14);
		dl.AddRectFilled(p0, p1, ImGui.GetColorU32(new Vector4(0.04f, 0.05f, 0.09f, 0.82f)), 14);
		dl.AddRect(p0, p1, ImGui.GetColorU32(gold), 14, ImDrawFlags.None, 2.5f);
		dl.AddRect(p0 + new Vector2(4, 4), p1 - new Vector2(4, 4), ImGui.GetColorU32(new Vector4(gold.X, gold.Y, gold.Z, 0.35f)), 11, ImDrawFlags.None, 1f);
		float y = y0 + pad - 2;
		float x1 = cx - w1 / 2;
		dl.AddText(UiBuilder.IconFont, icon, new Vector2(x1, y + (f1 - icon) / 2), ImGui.GetColorU32(gold), cup);
		dl.AddText(ImGui.GetFont(), f1, new Vector2(x1 + iw, y), ImGui.GetColorU32(gold), t1);
		y += f1 + gap;
		dl.AddText(ImGui.GetFont(), f2, new Vector2(cx - w2 / 2, y), ImGui.GetColorU32(new Vector4(0.95f, 0.96f, 0.99f, 1)), t2);
		y += f2 + gap;
		dl.AddText(ImGui.GetFont(), f3, new Vector2(cx - w3 / 2, y), ImGui.GetColorU32(Muted), t3);
	}

	// ====================== CONTROLS IN THE WORLD ======================
	private const ImGuiWindowFlags WFlags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings
		| ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking;

	private void WorldControls(Game g, Dictionary<(int, string), (Vector2 Min, Vector2 Max)> full)
	{
		var vp = ImGui.GetMainViewport();
		Vector2 lo = vp.Pos + new Vector2(8, 8), hi = vp.Pos + vp.Size - new Vector2(8, 8);
		Vector2 Clamp(Vector2 v) => Vector2.Clamp(v, lo, hi);
		Vector2 bmin = new(float.MaxValue), bmax = new(float.MinValue);
		foreach (var r in full.Values) { bmin = Vector2.Min(bmin, r.Min); bmax = Vector2.Max(bmax, r.Max); }
		float midY = (bmin.Y + bmax.Y) / 2;

		// skills under your cards
		if (g.Status != "done")
			for (int L = 0; L < 3; L++)
			{
				var m = g.MineAt(L);
				if (m == null || !m.Alive || !full.TryGetValue((L, "me"), out var r)) continue;
				if (_album == null || !_album.Skills.TryGetValue(m.Sk, out var sk)) continue;
				float cw = Math.Max(80, r.Max.X - r.Min.X);   // as wide as the card – only the target picker may be wider
				ImGui.SetNextWindowPos(Clamp(new Vector2((r.Min.X + r.Max.X) / 2, r.Max.Y + 4)), ImGuiCond.Always, new Vector2(0.5f, 0));
				ImGui.SetNextWindowBgAlpha(0.6f);
				ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(4, 3));
				try { if (ImGui.Begin("##sdw_sk" + L, WFlags)) WorldSkill(g, m, sk, L, cw - 8); }
				finally { ImGui.End(); ImGui.PopStyleVar(); }
			}

		// switch + Fight
		ImGui.SetNextWindowPos(Clamp(new Vector2(bmin.X - 14, midY)), ImGuiCond.Always, new Vector2(1, 0.5f));
		ImGui.SetNextWindowBgAlpha(0.72f);
		try { if (ImGui.Begin("##sdw_act", WFlags)) WorldAction(g); }
		finally { ImGui.End(); }

		// match chat / battle log
		ImGui.SetNextWindowPos(Clamp(new Vector2(bmax.X + 14, midY)), ImGuiCond.Always, new Vector2(0, 0.5f));
		ImGui.SetNextWindowSize(new Vector2(300, 280), ImGuiCond.Always);
		ImGui.SetNextWindowBgAlpha(0.72f);
		try { if (ImGui.Begin("##sdw_chat", WFlags & ~ImGuiWindowFlags.AlwaysAutoResize)) DrawMatchChat(g, new Vector2(0, 0)); }
		finally { ImGui.End(); }
	}

	// the skill under a card in the world: short (as wide as the card), the whole text on mouse-over
	private void WorldSkill(Game g, Fighter m, SkillInfo sk, int L, float w)
	{
		string kind = sk.Kind == "active" ? "active – once per round" : sk.Kind == "reactive" ? "reaction – works by itself" : "passive – works by itself";
		void Tip(string extra = "") { if (ImGui.IsItemHovered()) ImGui.SetTooltip(sk.Name + "  (" + kind + ")" + (m.Silenced ? "  – silenced" : "") + "\n" + sk.Text + extra); }
		if (sk.Kind != "active" || g.Phase != "plan")
		{
			ImGui.TextColored(Muted, Fit(sk.Name + (sk.Kind == "active" ? " (next round)" : ""), w));
			Tip();
			return;
		}
		if (g.Plan.TryGetValue(L, out int t))
		{
			string to = sk.Target == "self" ? "" : sk.Target == "amount" ? $"\nPlanned: {t} HP into ATK" : sk.Target == "predict" ? (t == 1 ? "\nPlanned: Loss" : "\nPlanned: Win")
				: sk.Target == "enemy" ? $"\nPlanned: enemy lane {t + 1}" : sk.Target == "any" && t >= 3 ? $"\nPlanned: enemy lane {t - 2}" : $"\nPlanned: your lane {t + 1}";
			ImGui.TextColored(Good, "Planned");
			Tip(to);
			ImGui.SameLine(0, 4);
			if (ImGui.SmallButton("Undo##wsku" + L)) Move("sdSkill", L, -1);
			return;
		}
		if (_skPick == L) { DrawSkill(g, m, L, Math.Max(w, 200)); return; }   // choosing the target
		ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.42f, 0.62f, 1f));
		ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.22f, 0.55f, 0.8f, 1f));
		bool use = ImGui.Button(Fit("Use skill", w - 8) + "##wsk" + L, new Vector2(w, 0));
		ImGui.PopStyleColor(2);
		Tip();
		if (use)
		{
			if (sk.Target == "self") Move("sdSkill", L, L);
			else { _skPick = L; _amount = Math.Min(50, Math.Max(1, m.Hp - 1)); }
		}
	}
	// a text cut to a width (...)
	private static string Fit(string s, float w)
	{
		if (ImGui.CalcTextSize(s).X <= w) return s;
		while (s.Length > 1 && ImGui.CalcTextSize(s + "...").X > w) s = s[..^1];
		return s.TrimEnd() + "...";
	}

	// the short version of the action area (Game.cs DrawAction)
	private void WorldAction(Game g)
	{
		ImGui.TextColored(Fire, "Sunset Showdown");
		ImGui.TextColored(Muted, $"Round {g.Round}  ·  vs {g.OppName}");
		ImGui.Separator();
		if (g.Status == "done")
		{
			if (g.Declined != "") ImGui.TextColored(Muted, g.Declined == "me" ? "You declined this challenge." : "They declined your challenge.");
			else ImGui.TextColored(g.Winner == "me" ? Good : Fire, g.Winner == "me" ? "You won!" : "You lost.");
			if (g.GaveUp != "") ImGui.TextColored(Muted, g.GaveUp == "me" ? "(you gave up)" : "(they gave up)");
			if (ImGui.Button("Close the field##wclose")) { _gameId = ""; _game = null; _sd = null; }
			return;
		}
		switch (g.Phase)
		{
			case "plan":
				{
					ImGui.TextUnformatted("Switch:");
					int[][] pairs = { new[] { 0, 1 }, new[] { 0, 2 }, new[] { 1, 2 } };
					foreach (var p in pairs)
					{
						var a = g.MineAt(p[0]); var b = g.MineAt(p[1]);
						if (!((a?.Alive ?? false) || (b?.Alive ?? false))) continue;
						bool on = g.Sw != null && g.Sw[0] == p[0] && g.Sw[1] == p[1];
						if (ImGui.SmallButton((on ? "[x] " : "") + $"Lane {p[0] + 1} <> {p[1] + 1}##wsw{p[0]}{p[1]}")) Move("sdSwitch", p[0], p[1]);
					}
					if (ImGui.SmallButton((g.Sw == null ? "[x] " : "") + "No switch##wsw-")) Move("sdSwitch", -1, -1);
					if (ImGui.IsItemHovered()) ImGui.SetTooltip("A switch costs a turn: both cards still fight in their old lanes this round, but only take damage. They trade places at the end of the round.");
					ImGui.Spacing();
					ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.75f, 0.32f, 0.12f, 1));
					ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.9f, 0.42f, 0.16f, 1));
					bool fight = ImGui.Button("Fight!##wfight", new Vector2(170, 38));
					ImGui.PopStyleColor(2);
					if (fight && !_busy) Move("sdRoll");
					break;
				}
			case "wait-plan": ImGui.TextColored(Muted, $"{g.OppName} is planning..."); break;
			case "react":
				ImGui.TextUnformatted($"Lane {g.Lane + 1}: {g.EffMe} : {g.EffOpp}  ({g.ReactLeft} s)");
				if (ImGui.Button("Pass##wpass")) Move("sdReact", -1);
				break;
			case "wait-react": ImGui.TextColored(Muted, $"{g.OppName} may react..."); break;
			default: ImGui.TextColored(Muted, $"Lane {g.Lane + 1}: rolling..."); break;
		}
	}

	// ====================== ROLLS ON THE CARDS ======================
	// the roll of each lane shows big on both cards for a few seconds (and live while the lane is rolling)
	private readonly Dictionary<string, double> _wRollSeen = new();
	private string _wRollGame = "";
	private const double RollShow = 4.5;
	private (int V, Vector4 Col, float A, float Pop)? WorldRoll(Game g, int L, string row)
	{
		if (_wRollGame != g.Id) { _wRollGame = g.Id; _wRollSeen.Clear(); foreach (var e0 in g.Cur.Concat(g.Last)) if (e0.T == "lane") _wRollSeen[RollKey(g, e0)] = -100; }
		// live: the lane that is rolling right now
		if (g.Lane == L && (g.Phase == "roll" || g.Phase == "react" || g.Phase == "wait-react"))
		{
			int? v = row == "me" ? (g.EffMe ?? g.RollMe) : (g.EffOpp ?? g.RollOpp);
			if (v != null)
			{
				if (_wDiceSeen.Add($"{g.Id}:{g.Round}:{L}:{row}:{v}")) Sfx("dice", 0, 0.7f);   // 🔊
				return (v.Value, Ice, 1, 1);
			}
		}
		var res = g.Lane >= 0 ? g.Cur : g.Last;
		var e = res.LastOrDefault(x => x.T == "lane" && x.L == L);
		if (e == null) return null;
		string key = RollKey(g, e);
		if (!_wRollSeen.TryGetValue(key, out double at)) { at = Time; _wRollSeen[key] = at; }
		double age = Time - at;
		if (age > RollShow) return null;
		bool mine = row == "me";
		var col = e.Win == "" ? Muted : (e.Win == "A") == mine ? Good : Fire;
		float a = (float)Math.Clamp((RollShow - age) / 0.6, 0, 1);
		float pop = 1 + 0.35f * (float)Math.Max(0, 1 - age / 0.25);
		return (mine ? e.A : e.B, col, a, pop);
	}
	private static string RollKey(Game g, Ev e) => $"{g.Id}:{e.N}:{e.L}:{e.A}:{e.B}";

	// ====================== KO: THE CARD SHATTERS ======================
	private readonly Dictionary<(string, int, string), string> _wSeenAlive = new();
	private readonly Dictionary<(string, int, string), double> _wDie = new();
	private const double ShatterTime = 1.4;
	private readonly Dictionary<(string, int, string), string> _wDieCard = new();
	private readonly Dictionary<(string, int, string), double> _wKoAt = new();
	// FxOnShow: this card is knocked out by a hit that lands at 'at'
	private void WorldKoAt(Game g, int lane, string row, double at) => _wKoAt[(g.Id, lane, row)] = at;
	private string _wWinSeen = "";
	private readonly HashSet<string> _wDiceSeen = new();

	// the four screen corners of a card in the world (null when part of it is behind the camera)
	private static (Vector2, Vector2, Vector2, Vector2)? WorldQuad(Vector3 tl, Vector3 right, Vector3 down)
	{
		if (!Services.GameGui.WorldToScreen(tl, out var a) || !Services.GameGui.WorldToScreen(tl + right, out var b)
			|| !Services.GameGui.WorldToScreen(tl + down, out var c) || !Services.GameGui.WorldToScreen(tl + right + down, out var d)) return null;
		return (a, b, c, d);
	}

	// the card breaks into pieces: a grid with crooked lines, every piece flies off, spins and fades
	private void WorldShards(IDrawListTextureWrap tex, (Vector2 TL, Vector2 TR, Vector2 BL, Vector2 BR) q, double t0, int seed)
	{
		float age = (float)(Time - t0);
		if (age < 0 || age > ShatterTime) return;
		var dl = ImGui.GetBackgroundDrawList();
		const int NX = 4, NY = 6;
		var rnd = new Random(seed * 7919 + 17);
		// texture area of the card (without the frame margin and the HP bar)
		float tw = tex.Width, th = tex.Height, cw = WTexW, chh = WTexW * CardArt.Ratio;
		Vector2 uv0 = new(4 / tw, 4 / th), uv1 = new((4 + cw) / tw, (4 + chh) / th);
		// crooked grid points (0..1), the outer edge stays straight
		var gp = new Vector2[NX + 1, NY + 1];
		for (int x = 0; x <= NX; x++)
			for (int y = 0; y <= NY; y++)
			{
				float jx = x == 0 || x == NX ? 0 : (float)(rnd.NextDouble() - 0.5) * 0.5f / NX;
				float jy = y == 0 || y == NY ? 0 : (float)(rnd.NextDouble() - 0.5) * 0.5f / NY;
				gp[x, y] = new Vector2((float)x / NX + jx, (float)y / NY + jy);
			}
		Vector2 P(Vector2 u) => Vector2.Lerp(Vector2.Lerp(q.TL, q.TR, u.X), Vector2.Lerp(q.BL, q.BR, u.X), u.Y);
		Vector2 UV(Vector2 u) => Vector2.Lerp(uv0, uv1, u);
		var center = (q.TL + q.TR + q.BL + q.BR) / 4;
		float size = Vector2.Distance(q.TL, q.BR);
		// a short white flash when it breaks
		if (age < 0.12f) dl.AddQuadFilled(q.TL, q.TR, q.BR, q.BL, ImGui.GetColorU32(new Vector4(0.9f, 0.97f, 1, 0.75f * (1 - age / 0.12f))));
		float hold = 0.08f;   // the cracks show for a moment before the pieces fly
		for (int x = 0; x < NX; x++)
			for (int y = 0; y < NY; y++)
			{
				Vector2 a = gp[x, y], b = gp[x + 1, y], c = gp[x + 1, y + 1], d = gp[x, y + 1];
				Vector2 pa = P(a), pb = P(b), pc = P(c), pd = P(d);
				var mid = (pa + pb + pc + pd) / 4;
				var dir = mid - center; float len = dir.Length(); dir = len > 0.01f ? dir / len : new Vector2(0, -1);
				float sp = size * (0.55f + 0.7f * (float)rnd.NextDouble());
				float spin = (float)(rnd.NextDouble() - 0.5) * 7f;
				float tt = Math.Max(0, age - hold);
				var off = dir * sp * tt + new Vector2(0, size * 1.6f * tt * tt) + new Vector2(0, -size * 0.35f * tt);   // out, up a little, then down
				float rot = spin * tt;
				float alpha = Math.Clamp(1 - (age - 0.45f) / (float)(ShatterTime - 0.45), 0, 1);
				float shrink = 1 - 0.35f * Math.Clamp(tt / (float)ShatterTime, 0, 1);
				Vector2 R(Vector2 p) { var v = (p - mid) * shrink; float cs = MathF.Cos(rot), sn = MathF.Sin(rot); return mid + off + new Vector2(v.X * cs - v.Y * sn, v.X * sn + v.Y * cs); }
				uint col = ImGui.GetColorU32(new Vector4(1, 1, 1, alpha));
				dl.AddImageQuad(tex.Handle, R(pa), R(pb), R(pc), R(pd), UV(a), UV(b), UV(c), UV(d), col);
				// a bright edge on every piece
				dl.AddQuad(R(pa), R(pb), R(pc), R(pd), ImGui.GetColorU32(new Vector4(0.85f, 0.95f, 1, 0.55f * alpha)), 1.2f);
			}
	}

	// the screen rectangle of a card in the world (null when part of it is behind the camera)
	private static (Vector2, Vector2)? WorldRect(Vector3 tl, Vector3 right, Vector3 down)
	{
		var pts = new[] { tl, tl + right, tl + down, tl + right + down };
		Vector2 mn = new(float.MaxValue), mx = new(float.MinValue);
		foreach (var p in pts)
		{
			if (!Services.GameGui.WorldToScreen(p, out var s)) return null;
			mn = Vector2.Min(mn, s); mx = Vector2.Max(mx, s);
		}
		return (mn, mx);
	}

	// the opponent's character, if they are close by (found by name – never sent anywhere)
	private IPlayerCharacter? WorldOpp(Game g, IPlayerCharacter me)
	{
		if (g.Ai) return null;
		var names = new List<string>();
		if (_oppChar.TryGetValue(g.Id, out var n) && n != "") names.Add(n);
		if (g.OppName != "") names.Add(g.OppName);
		for (int i = 0; i < names.Count; i++) { int at = names[i].IndexOf('@'); if (at > 0) names[i] = names[i][..at]; names[i] = names[i].Trim(); }
		IPlayerCharacter? best = null; float bd = 15;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
			string nm = pc.Name.TextValue;
			if (!names.Any(x => x.Equals(nm, StringComparison.OrdinalIgnoreCase))) continue;
			float d = Vector3.Distance(pc.Position, me.Position);
			if (d < bd) { bd = d; best = pc; }
		}
		return best;
	}

	// one card (+ KO, switch frame, hit flash and HP bar) into its texture
	private void WorldCardTex(Game g, (int, string) key, Fighter f, bool switching, bool ko = true)
	{
		float w = WTexW, h = w * CardArt.Ratio;
		var size = new Vector2(w + 8, h + WBar + 8);
		if (!_wTex.TryGetValue(key, out var tex)) { tex = Services.TextureProvider.CreateDrawListTexture("Sunset Showdown world card"); _wTex[key] = tex; }
		if (tex.Width != (int)MathF.Ceiling(size.X) || tex.Height != (int)MathF.Ceiling(size.Y)) tex.Size = size;
		using var dd = BufferBackedImDrawData.Create();
		var dl = dd.ListPtr;
		var p = new Vector2(4, 4);
		CardArt.Draw(dl, _tex, f.Card!, f.Venue, p, w, new CardArt.Opts { Stats = true, Skills = _album?.Skills, Hp = f.Hp, Time = Time, Desc = false });
		if (!f.Alive && ko)
		{
			dl.AddRectFilled(p, p + new Vector2(w, h), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.72f)), w * 0.06f);
			string koT = "KO";
			dl.AddText(ImGui.GetFont(), w * 0.3f, p + new Vector2(w / 2 - CardArt.TextW(koT, w * 0.3f) / 2, h / 2 - w * 0.15f), ImGui.GetColorU32(Fire), koT);
		}
		if (switching) dl.AddRect(p + new Vector2(1, 1), p + new Vector2(w - 1, h - 1), ImGui.GetColorU32(Ice), w * 0.06f, ImDrawFlags.None, 4);
		if (_fxFlash.TryGetValue(key, out double t0))
		{
			float a = 1 - (float)((Time - t0) / 0.45);
			if (a > 0) dl.AddRectFilled(p, p + new Vector2(w, h), ImGui.GetColorU32(new Vector4(0.85f, 0.97f, 1, 0.55f * a)), w * 0.06f);
		}
		// the roll of this lane, big in the middle of the card
		var roll = WorldRoll(g, key.Item1, key.Item2);
		if (roll != null)
		{
			var (v, col0, al, pop) = roll.Value;
			string t = v.ToString();
			float fs0 = w * 0.3f * pop, tw = CardArt.TextW(t, fs0);
			var c0 = p + new Vector2(w / 2, h * 0.52f);
			Vector2 r0 = c0 - new Vector2(tw / 2 + w * 0.08f, fs0 * 0.62f), r1 = c0 + new Vector2(tw / 2 + w * 0.08f, fs0 * 0.62f);
			dl.AddRectFilled(r0, r1, ImGui.GetColorU32(new Vector4(0.03f, 0.04f, 0.07f, 0.78f * al)), fs0 * 0.35f);
			dl.AddRect(r0, r1, ImGui.GetColorU32(new Vector4(col0.X, col0.Y, col0.Z, 0.9f * al)), fs0 * 0.35f, ImDrawFlags.None, 3);
			dl.AddText(ImGui.GetFont(), fs0, c0 - new Vector2(tw / 2, fs0 / 2) + new Vector2(2, 2), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.7f * al)), t);
			dl.AddText(ImGui.GetFont(), fs0, c0 - new Vector2(tw / 2, fs0 / 2), ImGui.GetColorU32(new Vector4(col0.X, col0.Y, col0.Z, al)), t);
		}
		// HP bar
		Vector2 b0 = p + new Vector2(0, h + 6), b1 = b0 + new Vector2(w, WBar - 6);
		float k = f.Max > 0 ? Math.Clamp((float)f.Hp / f.Max, 0, 1) : 0;
		dl.AddRectFilled(b0, b1, ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.11f, 0.9f)), 6);
		var col = k > 0.5f ? Good : k > 0.25f ? new Vector4(1f, 0.8f, 0.3f, 1) : Fire;
		if (k > 0) dl.AddRectFilled(b0, new Vector2(b0.X + w * k, b1.Y), ImGui.GetColorU32(col), 6);
		string hp = $"{Math.Max(0, f.Hp)} / {f.Max}";
		float fs = WBar - 8;
		dl.AddText(ImGui.GetFont(), fs, new Vector2(b0.X + w / 2 - CardArt.TextW(hp, fs) / 2, b0.Y + 1), ImGui.GetColorU32(new Vector4(1, 1, 1, 1)), hp);
		dd.DataPtr.DisplaySize = size;
		dd.UpdateDrawDataStatistics();
		tex.Draw(dd.DataPtr);
	}

	private void WorldRelease()
	{
		foreach (var t in _wTex.Values) { try { t.Dispose(); } catch { } }
		_wTex.Clear();
	}

	private void WorldDispose()
	{
		WorldRelease();
		try { _pct?.Dispose(); } catch (Exception e) { Services.Log.Warning("world view: " + e.Message); }
		_pct = null;
	}

	// settings (only with Sunset Showdown)
	private void DrawWorldSettings()
	{
		if (ImGui.Checkbox("Watch tournament matches nearby", ref _cfg.WatchTournaments)) { if (!_cfg.WatchTournaments) WatchStop(); Save(); }
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("When two players of a Sunset Showdown tournament fight next to you, their cards float in front of them – with all effects and rolls.\nYour PC finds them by itself: nothing about the players around you is sent anywhere.");
		if (ImGui.Checkbox("Show my matches in the game world (test)", ref _cfg.WorldCards)) { _wFailed = false; _wStatus = ""; Save(); }
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your cards and your opponent's cards float as holograms in front of the characters – with all card effects and the battle effects flying between them.\nOnly on your screen. Your opponent sees it only if they turn it on, too.\nYou still play in this window.");
		if (!_cfg.WorldCards) return;
		ImGui.Indent();
		if (ImGui.Checkbox("Play in the world (skills, Fight, chat)", ref _cfg.WorldControls)) Save();
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Skill buttons under your cards, switch and Fight on one side, the match chat and battle log on the other.\nYou can close the Showdown window and play right there.");
		if (ImGui.Checkbox("Sound effects##wsfx", ref _cfg.Sfx)) Save();
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Attacks, hits, rolls, breaking cards and the victory fanfare.\nFollow the game's volume (master × sound effects) – silent when you mute sound effects in the game.");
		if (_cfg.Sfx) { ImGui.SameLine(); ImGui.SetNextItemWidth(140); if (ImGui.SliderFloat("Volume##wsfxv", ref _cfg.SfxVolume, 0f, 1f, "%.0f%%".Replace("%.0f", ((int)(_cfg.SfxVolume * 100)).ToString()))) Save(); ImGui.SameLine(); if (ImGui.SmallButton("Test##wsfxt")) { Sfx("fire"); SfxTick(); } }
		if (ImGui.Checkbox("Always in front of me", ref _cfg.WorldFixed)) Save();
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: when your opponent stands close by, the field lies between the two of you.\nOn: always your row in front of you and theirs a few metres further.");
		ImGui.SetNextItemWidth(160);
		if (ImGui.SliderFloat("Size##wsize", ref _cfg.WorldSize, 0.5f, 2.5f, "%.1f×")) Save();
		ImGui.SameLine();
		ImGui.SetNextItemWidth(160);
		if (ImGui.SliderFloat("Height##wh", ref _cfg.WorldHeight, -1f, 2f, "%.1f m")) Save();
		if (_wFailed)
		{
			ImGui.TextColored(Fire, _wStatus != "" ? _wStatus : "The world view stopped.");
			ImGui.SameLine();
			if (ImGui.SmallButton("Try again")) { _wFailed = false; _wStatus = ""; }
		}
		ImGui.Unindent();
	}
}
