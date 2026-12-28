using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace SunsetShowdown;

// ✨ Nova effects (venuekit.club gs/Showdown.js SD_BOARDS, website SdFx.html – same numbers):
//  • element board: a glowing frame around the side of the field of a Nova player (top = opponent, bottom = you)
//  • strike: when a Nova player's card wins a lane, lightning goes from the card to the card it hits
//  • splash: Chain Lightning / High Voltage – the lightning jumps from the hit card to the neighbouring cards
public sealed partial class Plugin
{
	private sealed class FxEl { public Vector4 Core, Glow, Glow2; public Vector4 Dark; public Vector4[] Spark = Array.Empty<Vector4>(), Flame = Array.Empty<Vector4>(), Leaf = Array.Empty<Vector4>(), Petal = Array.Empty<Vector4>(); }
	private static Vector4 Hex(string h) => new(Convert.ToInt32(h[1..3], 16) / 255f, Convert.ToInt32(h[3..5], 16) / 255f, Convert.ToInt32(h[5..7], 16) / 255f, 1);
	private static readonly Dictionary<string, FxEl> FxEls = new()
	{
		["electricity"] = new FxEl { Core = new(1, 1, 1, 1), Glow = new(0.5f, 0.86f, 1f, 1), Glow2 = new(0.7f, 0.55f, 1f, 1),
			Spark = new[] { new Vector4(1, 1, 1, 1), new Vector4(0.75f, 0.95f, 1, 1), new Vector4(0.5f, 0.86f, 1, 1), new Vector4(0.79f, 0.66f, 1, 1) } },
		["anomaly"] = new FxEl { Core = Hex("#f6e6ff"), Glow = Hex("#c34dff"), Glow2 = Hex("#5a1aff"), Spark = new[] { Hex("#ffffff"), Hex("#e0b3ff"), Hex("#c34dff"), Hex("#4dffe6") } },
		["moon"] = new FxEl { Core = Hex("#f2f6ff"), Glow = Hex("#9fb8ff"), Glow2 = Hex("#5a6bff"), Spark = new[] { Hex("#ffffff"), Hex("#dfe7ff"), Hex("#9fb8ff"), Hex("#c9b8ff") } },
		["sun"] = new FxEl { Core = Hex("#fffbe6"), Glow = Hex("#ffd23a"), Glow2 = Hex("#ff8a2a"), Spark = new[] { Hex("#ffffff"), Hex("#fff2a0"), Hex("#ffd23a"), Hex("#ffb347") } },
		["nature"] = new FxEl { Core = Hex("#eaffd6"), Glow = Hex("#8dff4f"), Glow2 = Hex("#3fcf5a"), Dark = Hex("#1f6b34"), Spark = new[] { Hex("#d8ffb0"), Hex("#8dff4f"), Hex("#4fe06d"), Hex("#fff2a0") },
			Leaf = new[] { Hex("#5fd35a"), Hex("#8dff4f"), Hex("#3fae4a"), Hex("#b6f070") }, Petal = new[] { Hex("#ffb3d9"), Hex("#ff8fc8"), Hex("#ffd1e8") } },
		["water"] = new FxEl { Core = Hex("#e6fbff"), Glow = Hex("#4fc3ff"), Glow2 = Hex("#1e6bff"), Spark = new[] { Hex("#ffffff"), Hex("#bfefff"), Hex("#4fc3ff"), Hex("#7fd8ff") } },
		["fire"] = new FxEl { Core = Hex("#fff4c2"), Glow = Hex("#ff8a2a"), Glow2 = Hex("#ff3d1f"),
			Spark = new[] { Hex("#fff1b0"), Hex("#ffd060"), Hex("#ff9a2e"), Hex("#ff5a1f") },
			Flame = new[] { Hex("#fff3b8"), Hex("#ffc24a"), Hex("#ff7a1f"), Hex("#e0361a"), Hex("#4a2018") } },
	};
	private sealed class FxItem { public string K = "", El = ""; public int L, T; public string From = "", To = "", Row = ""; public double At, Dur, BoomAt; public bool Strong, Fired; public List<Vector2>? B; public List<List<Vector2>> Br = new(); public double Bt; }
	private sealed class FxPart { public string K = "spark"; public Vector2 P, V; public float Life, Age, R, G = 520, Ph, Rot, Vr; public Vector4 Col; public Vector4[]? Pal; }
	private readonly List<FxItem> _fx = new();
	private readonly List<FxPart> _fxParts = new();
	private readonly Dictionary<(int, string), (Vector2 Min, Vector2 Max)> _fxRects = new();
	private readonly Dictionary<(int, string), double> _fxFlash = new();
	private (Vector2 Min, Vector2 Max)? _fxBoard;
	private string _fxKey = "";
	private string _fxArcKey = "";
	private (List<Vector2> B, double Born) _fxArcTop, _fxArcBot;
	private static readonly Random FxRnd = new();

	private static List<Vector2> FxBolt(Vector2 a, Vector2 b, float rough, int depth)
	{
		var pts = new List<Vector2> { a, b };
		float off = Vector2.Distance(a, b) * rough;
		for (int d = 0; d < depth; d++)
		{
			var n = new List<Vector2> { pts[0] };
			for (int i = 0; i < pts.Count - 1; i++)
			{
				Vector2 p = pts[i], q = pts[i + 1], m = (p + q) / 2, dir = q - p;
				float l = Math.Max(1, dir.Length());
				float o = (float)(FxRnd.NextDouble() * 2 - 1) * off;
				n.Add(m + new Vector2(-dir.Y / l, dir.X / l) * o); n.Add(q);
			}
			pts = n; off *= 0.55f;
		}
		return pts;
	}
	private static uint Fc(Vector4 c, float a) => ImGui.GetColorU32(new Vector4(c.X, c.Y, c.Z, Math.Clamp(c.W * a, 0, 1)));
	private static void FxLine(ImDrawListPtr dl, List<Vector2> p, uint col, float w)
	{
		for (int i = 0; i < p.Count - 1; i++) dl.AddLine(p[i], p[i + 1], col, w);
	}
	private static void FxDrawBolt(ImDrawListPtr dl, List<Vector2> b, float a, FxEl C)
	{
		FxLine(dl, b, Fc(C.Glow2, 0.10f * a), 16);
		FxLine(dl, b, Fc(C.Glow, 0.16f * a), 10);
		FxLine(dl, b, Fc(C.Glow, 0.35f * a), 6);
		FxLine(dl, b, Fc(C.Glow, 0.9f * a), 3);
		FxLine(dl, b, Fc(C.Core, a), 1.4f);
	}
	private void FxSparks(Vector2 p, int n, FxEl C, float speed, float life)
	{
		for (int i = 0; i < n; i++)
		{
			double ang = FxRnd.NextDouble() * Math.PI * 2; float v = speed * (0.35f + (float)FxRnd.NextDouble());
			_fxParts.Add(new FxPart { P = p, V = new Vector2((float)Math.Cos(ang) * v, (float)Math.Sin(ang) * v - speed * 0.25f), Life = life * (0.6f + (float)FxRnd.NextDouble() * 0.6f), Col = C.Spark[i % C.Spark.Length], R = 1 + (float)FxRnd.NextDouble() * 2.2f });
		}
	}

	// new lane results → queue the effects (like the website fxOnShow)
	private void FxOnShow(Game g)
	{
		var ev = g.Lane >= 0 ? g.Cur : g.Last;
		var lanes = ev.Where(e => e.T == "lane").ToList();
		string key = g.Id + ":" + string.Join(",", lanes.Select(e => $"{e.N}-{e.L}-{e.A}-{e.B}")) + ":" + ev.Count(e => e.SpFrom >= 0);
		if (key == _fxKey) return;
		bool first = _fxKey == "" || _fxKey.Split(':')[0] != g.Id;
		_fxKey = key;
		if (first) return;
		double now = Time; int i = 0; var laneAt = new Dictionary<int, double>();
		foreach (var e in lanes)
		{
			if (e.Win == "" || e.Nosw || e.Dmg <= 0) continue;
			laneAt[e.L] = i * 0.55;
			bool meWon = e.Win == "A";
			bool fx = meWon ? g.MeFx : g.OppFx;
			var card = meWon ? g.MineAt(e.L) : g.TheirsAt(e.L);
			string el = card?.El ?? "";
			Sfx(el != "" ? el : "hit", i * 0.55, 0.8f);   // 🔊 the attack and the hit (Sfx.cs – only plays in the world view)
			Sfx("hit", i * 0.55 + 0.6);
			if (e.Ko != "") WorldKoAt(g, e.L, meWon ? "opp" : "me", now + i * 0.55 + 0.62);   // 💥 the card breaks when this hit lands (World.cs)
			if (!fx || !FxEls.ContainsKey(el)) { i++; continue; }
			double d = i * 0.55;
			_fx.Add(new FxItem { K = "strike", L = e.L, From = meWon ? "me" : "opp", To = meWon ? "opp" : "me", El = el, At = now + d, Dur = el == "fire" || el == "water" || el == "nature" || el == "sun" || el == "moon" || el == "anomaly" ? 0.9 : 0.75, Strong = e.Dmg >= 200 });
			int j = 0;
			foreach (var x in ev.Where(x => x.SpFrom == e.L))
				_fx.Add(new FxItem { K = "splash", L = e.L, T = x.SpTo, Row = x.SpTs == "A" ? "me" : "opp", El = x.SpEl != "" ? x.SpEl : el, At = now + d + 0.32 + j++ * 0.12, Dur = 0.7 });
			i++;
		}
		// 💥 Boom Burst (Fire tank of a Nova player takes a hit): fireballs to every enemy card
		foreach (var x in ev.Where(x => x.BbFrom >= 0))
		{
			bool mine = x.S == "A";
			if (!(mine ? g.MeFx : g.OppFx) || !FxEls.ContainsKey(x.BbEl)) continue;
			double d = (laneAt.TryGetValue(x.BbFrom, out var la) ? la : 0) + 0.45; int j = 0;
			foreach (var n in x.BbTo) _fx.Add(new FxItem { K = "ball", L = x.BbFrom, From = mine ? "me" : "opp", T = n, To = mine ? "opp" : "me", El = x.BbEl, At = now + d + j++ * 0.1, Dur = 0.75 });
		}
	}

	// before drawing the cards: forget last frame's positions
	private void FxBegin(Game g) { FxOnShow(g); _fxRects.Clear(); _fxBoard = null; }
	private void FxCard(int L, string row, Vector2 min, float w)
	{
		var max = min + new Vector2(w, w * CardArt.Ratio);
		_fxRects[(L, row)] = (min, max);
		_fxBoard = _fxBoard == null ? (min, max) : (Vector2.Min(_fxBoard.Value.Min, min), Vector2.Max(_fxBoard.Value.Max, max));
		// hit flash on the card
		if (_fxFlash.TryGetValue((L, row), out double t0))
		{
			float a = 1 - (float)((Time - t0) / 0.45);
			if (a > 0) ImGui.GetWindowDrawList().AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.85f, 0.97f, 1, 0.55f * a)), w * 0.06f);
			else _fxFlash.Remove((L, row));
		}
	}

	// after the cards: boards + effects + sparks
	// into: another draw list (the world view, World.cs) · boards: the element frames (only in the window)
	private void FxDraw(Game g, ImDrawListPtr? into = null, bool boards = true)
	{
		if (_fxBoard == null) return;
		var dl = into ?? ImGui.GetWindowDrawList();
		double t = Time;
		var B = _fxBoard.Value;
		if (boards && g.OppBoard != "") FxBoardDraw(dl, B, true, g.OppBoard, t);
		if (boards && g.MeBoard != "") FxBoardDraw(dl, B, false, g.MeBoard, t);
		_fx.RemoveAll(f => t > f.At + f.Dur + 0.05);
		foreach (var f in _fx)
		{
			if (t < f.At) continue;
			float p = (float)((t - f.At) / f.Dur);
			var C = FxEls.TryGetValue(f.El, out var ce) ? ce : FxEls["electricity"];
			if (f.K == "strike" && f.El == "fire")
			{
				if (!_fxRects.TryGetValue((f.L, f.From), out var a) || !_fxRects.TryGetValue((f.L, f.To), out var b)) continue;
				Vector2 bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X;
				if (FxFireball(dl, f, a, b, p, 0.38f, bw * (f.Strong ? 0.2f : 0.15f), 0, C, t)) { FxBurst(bc, C, f.Strong ? 40 : 26, f.Strong ? 240 : 170, bw * 0.1f); _fxFlash[(f.L, f.To)] = t; }
				if (f.Fired)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * 0.62));
					FxShock(dl, bc, bw * (f.Strong ? 1.15f : 0.9f), q, C);
					if (f.Strong && q < 0.18f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(1, 0.69f, 0.44f, (0.18f - q) * 1.3f)));
				}
			}
			else if ((f.K == "strike" || f.K == "splash") && f.El == "anomaly")
			{   // 🌀 a vortex blinks its way to the card, a rift opens, collapses and bursts into glitch shards
				bool sp = f.K == "splash";
				if (!_fxRects.TryGetValue((f.L, sp ? f.Row : f.From), out var a) || !_fxRects.TryGetValue((sp ? f.T : f.L, sp ? f.Row : f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X, ah = a.Max.Y - a.Min.Y;
				float tr = sp ? 0.4f : 0.36f, R = bw * (sp ? 0.1f : f.Strong ? 0.17f : 0.13f);
				float k = Math.Min(1, p / tr), step = MathF.Floor(k * 6) / 6;
				if (k < 1)
				{
					var x = ac + (bc - ac) * step - new Vector2(0, MathF.Sin(step * MathF.PI) * (sp ? ah * 0.3f : 0));
					FxVortex(dl, x - new Vector2(3, 0), R, (float)(t * 9), C, 0.45f, C.Spark[3]);
					FxVortex(dl, x, R, (float)(t * 9), C, 1);
					if (FxN(0.5f) > 0) FxGlitch(x, 2, C, R * 2);
				}
				if (k >= 1 && f.BoomAt == 0) f.BoomAt = t;
				if (f.BoomAt > 0)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * (1 - tr)));
					if (q < 0.4f) FxVortex(dl, bc, bw * (sp ? 0.35f : 0.55f) * (1 - q / 0.4f * 0.85f), (float)(t * 14), C, 1);
					if (q >= 0.4f && !f.Fired) { f.Fired = true; FxGlitch(bc, sp ? 10 : f.Strong ? 26 : 18, C, bw * 0.9f); FxSparks(bc, sp ? 14 : 30, C, 300, 0.6f); _fxFlash[(sp ? f.T : f.L, sp ? f.Row : f.To)] = t; }
					if (q >= 0.4f && q < 1) { float qq = (q - 0.4f) / 0.6f; FxShock(dl, bc, bw * (sp ? 0.55f : 0.95f), qq, C); FxShock(dl, bc + new Vector2(4, 0), bw * (sp ? 0.5f : 0.9f), qq, new FxEl { Core = C.Core, Glow = C.Spark[3], Glow2 = C.Glow2 }); }
					if (f.Strong && !sp && q >= 0.4f && q < 0.55f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(0.88f, 0.7f, 1, (0.55f - q) * 1.6f)));
				}
			}
			else if ((f.K == "strike" || f.K == "splash") && f.El == "moon")
			{   // 🌙 a glowing crescent spins into the card with a silver trail, crescent burst + stars on impact
				bool sp = f.K == "splash";
				if (!_fxRects.TryGetValue((f.L, sp ? f.Row : f.From), out var a) || !_fxRects.TryGetValue((sp ? f.T : f.L, sp ? f.Row : f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X, ah = a.Max.Y - a.Min.Y;
				float tr = sp ? 0.45f : 0.4f, R = bw * (sp ? 0.09f : f.Strong ? 0.17f : 0.13f), bend = (f.L % 2 == 1 ? 1 : -1) * bw * 0.45f;
				var m = (ac + bc) / 2 + new Vector2(sp ? 0 : bend, sp ? -ah * 0.35f : 0);
				Vector2 Pos(float q) { float u = 1 - q; return u * u * ac + 2 * u * q * m + q * q * bc; }
				float k = Math.Min(1, p / tr), e = k * k * (3 - 2 * k);
				if (k < 1)
				{
					for (int i = 16; i >= 1; i--) { var pp = Pos(Math.Max(0, e - i * 0.022f)); float s = R * 1.3f * (1 - i / 18f); dl.AddCircleFilled(pp, s * 0.6f, Fc(i % 2 == 1 ? C.Glow : C.Spark[3], (1 - i / 16f) * 0.35f)); }
					var h = Pos(e); FxCrescent(dl, h, R, (float)(t * 14), C, 1);
					if (FxN(0.5f) > 0) FxDust(h, C);
				}
				if (k >= 1 && !f.Fired)
				{
					f.Fired = true; f.BoomAt = t; FxStars(bc, sp ? 6 : f.Strong ? 16 : 11, C, sp ? 120 : 200); FxSparks(bc, sp ? 12 : 26, C, 260, 0.6f);
					for (int i = 0; i < 8; i++) FxDust(bc + new Vector2((Rf() - 0.5f) * bw * 0.7f, -(b.Max.Y - b.Min.Y) * 0.2f + Rf() * (b.Max.Y - b.Min.Y) * 0.2f), C);
					_fxFlash[(sp ? f.T : f.L, sp ? f.Row : f.To)] = t;
				}
				if (f.Fired)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * (1 - tr)));
					if (q < 1) { for (int i = 0; i < 4; i++) FxCrescent(dl, bc, bw * (sp ? 0.25f : 0.38f) * (0.4f + q * (0.9f + i * 0.1f)), i * MathF.PI / 2 + q * 2, C, (1 - q) * 0.55f); FxGlowBall(dl, bc, bw * 0.42f * (1 - q * 0.4f), C, (1 - q) * 0.9f); }
					if (f.Strong && !sp && q < 0.16f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(0.87f, 0.9f, 1, (0.16f - q) * 1.4f)));
				}
			}
			else if ((f.K == "strike" || f.K == "splash") && f.El == "sun")
			{   // ☀️ a little sun charges up on the card, fires a beam of light, starburst on impact
				bool sp = f.K == "splash";
				if (!_fxRects.TryGetValue((f.L, sp ? f.Row : f.From), out var a) || !_fxRects.TryGetValue((sp ? f.T : f.L, sp ? f.Row : f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X;
				float ch = sp ? 0.12f : 0.3f, fire = ch + 0.08f, R = bw * (sp ? 0.06f : f.Strong ? 0.1f : 0.08f);
				if (p < fire + 0.25f) FxSunOrb(dl, ac, R * Math.Min(1, p / ch), C, p < fire ? 1 : Math.Max(0, 1 - (p - fire) / 0.25f), t);
				if (p >= ch && p < fire + 0.35f)
				{
					float q = (p - ch) / (fire + 0.35f - ch), wd = bw * (sp ? 0.09f : f.Strong ? 0.2f : 0.15f) * MathF.Sin(Math.Min(1, q * 1.4f) * MathF.PI), reach = Math.Min(1, q * 4);
					Vector2 dir = bc - ac; float L = dir.Length(); dir /= Math.Max(1, L); var nn = new Vector2(-dir.Y, dir.X); var end = ac + dir * L * reach;
					foreach (var (k, col, al) in new[] { (2.6f, C.Glow2, 0.18f), (1.5f, C.Glow, 0.45f), (0.8f, C.Glow, 0.85f), (0.35f, C.Core, 1f) })
					{ float w = Math.Max(0.5f, wd * k / 2.6f * 2.6f); dl.AddQuadFilled(ac - nn * w * 0.35f, end - nn * w / 2, end + nn * w / 2, ac + nn * w * 0.35f, Fc(col, al)); }
					for (int i = 0; i < 4; i++) { float s = (float)((t * 3 + i / 4.0) % 1) * L * reach; dl.AddCircleFilled(ac + dir * s, wd * 0.3f, Fc(new Vector4(1, 1, 1, 1), 0.6f)); }
				}
				if (p >= fire && !f.Fired)
				{
					f.Fired = true; f.BoomAt = t; FxSparks(bc, sp ? 18 : f.Strong ? 46 : 32, C, sp ? 220 : 340, 0.7f);
					for (int i = 0; i < 6; i++) FxGold(bc + new Vector2((Rf() - 0.5f) * bw * 0.6f, (Rf() - 0.5f) * (b.Max.Y - b.Min.Y) * 0.3f), C);
					_fxFlash[(sp ? f.T : f.L, sp ? f.Row : f.To)] = t;
				}
				if (f.Fired)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * (1 - fire)));
					if (q < 1) { FxRays(dl, bc, bw * 0.05f, bw * (sp ? 0.5f : f.Strong ? 0.95f : 0.75f) * (0.4f + q * 0.6f), 16, (float)(t * 0.8), C, (1 - q) * 0.9f); FxGlowBall(dl, bc, bw * 0.45f * (1 - q * 0.5f), C, 1 - q); FxShock(dl, bc, bw * (sp ? 0.5f : 0.8f), q, C); }
					if (f.Strong && !sp && q < 0.18f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(1, 0.96f, 0.78f, (0.18f - q) * 1.5f)));
				}
			}
			else if ((f.K == "strike" || f.K == "splash") && f.El == "nature")
			{   // 🌱 a thorny vine lashes into the card, leaves sprouting, burst of leaves + petals
				bool sp = f.K == "splash";
				if (!_fxRects.TryGetValue((f.L, sp ? f.Row : f.From), out var a) || !_fxRects.TryGetValue((sp ? f.T : f.L, sp ? f.Row : f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X, ah = a.Max.Y - a.Min.Y;
				float tr = 0.42f, wd = bw * (sp ? 0.05f : f.Strong ? 0.085f : 0.07f), bend = (f.L % 2 == 1 ? 1 : -1) * bw * 0.35f;
				float head = Math.Min(1, p / tr), e = head * head * (3 - 2 * head), tail = p < tr + 0.15f ? 0 : Math.Min(1, (p - tr - 0.15f) / 0.3f);
				if (tail < 1)
				{
					var pts = new List<Vector2>(); var m = (ac + bc) / 2 + new Vector2(sp ? 0 : bend, sp ? -ah * 0.3f : 0);
					for (int i = 0; i <= 22; i++) { float q = tail + (e - tail) * i / 22f, u = 1 - q; pts.Add(u * u * ac + 2 * u * q * m + q * q * bc + new Vector2((float)Math.Sin(q * 14 + f.L) * bw * 0.05f, 0)); }
					FxVine(dl, pts, wd, C, t, Math.Min(1, e * 1.1f), true);
					if (head < 1 && FxN(0.35f) > 0) FxLeaves(pts[^1], 1, C, 60);
				}
				if (head >= 1 && !f.Fired)
				{
					f.Fired = true; f.BoomAt = t; FxLeaves(bc, sp ? 12 : f.Strong ? 34 : 24, C, sp ? 160 : f.Strong ? 300 : 230);
					for (int i = 0; i < 6; i++) FxPollen(bc + new Vector2((Rf() - 0.5f) * bw * 0.6f, (Rf() - 0.5f) * (b.Max.Y - b.Min.Y) * 0.3f), C);
					_fxFlash[(sp ? f.T : f.L, sp ? f.Row : f.To)] = t;
				}
				if (f.Fired)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * (1 - tr)));
					if (q < 1) dl.AddCircle(bc, bw * (0.2f + q * 0.75f), Fc(C.Glow, (1 - q) * 0.8f), 48, 6 * (1 - q) + 1);
					if (q < 0.35f) for (int k = 5; k >= 1; k--) dl.AddCircleFilled(bc, bw * 0.16f * k, Fc(C.Glow, (0.35f - q) * 0.22f));
					if (f.Strong && !sp && q < 0.15f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(0.85f, 1, 0.7f, (0.15f - q) * 1.3f)));
				}
			}
			else if ((f.K == "strike" || f.K == "splash") && f.El == "water")
			{   // 💧 a water jet into the card, splash + ripples
				bool sp = f.K == "splash";
				if (!_fxRects.TryGetValue((f.L, sp ? f.Row : f.From), out var a) || !_fxRects.TryGetValue((sp ? f.T : f.L, sp ? f.Row : f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X;
				float tr = sp ? 0.45f : 0.4f, wd = bw * (sp ? 0.07f : f.Strong ? 0.13f : 0.1f), bend = sp ? 0 : (f.L % 2 == 1 ? 1 : -1) * bw * 0.25f;
				float head = Math.Min(1, p / tr), tail = p < tr ? 0 : Math.Min(1, (p - tr) / 0.25f);
				if (tail < 1) { var h = FxJet(dl, ac, bc, head * head * (3 - 2 * head), tail, t, C, wd, bend); if (head < 1 && FxN(0.6f) > 0) FxDrops(h, 1, C, 80, false); }
				if (head >= 1 && !f.Fired)
				{
					f.Fired = true; f.BoomAt = t; FxDrops(bc, sp ? 16 : f.Strong ? 40 : 28, C, sp ? 220 : f.Strong ? 380 : 300, true);
					for (int i = 0; i < (sp ? 3 : 6); i++) FxBubble(new Vector2(b.Min.X + Rf() * bw, bc.Y + (Rf() - 0.3f) * (b.Max.Y - b.Min.Y) * 0.4f), C);
					_fxFlash[(sp ? f.T : f.L, sp ? f.Row : f.To)] = t;
				}
				if (f.Fired)
				{
					float q = (float)((t - f.BoomAt) / (f.Dur * (1 - tr)));
					FxRipples(dl, bc, bw * (sp ? 0.6f : f.Strong ? 1.05f : 0.85f), q, C);
					if (q < 0.35f) for (int k = 5; k >= 1; k--) dl.AddCircleFilled(bc, bw * 0.16f * k, Fc(C.Glow, (0.35f - q) * 0.25f));
					if (f.Strong && !sp && q < 0.15f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(0.75f, 0.94f, 1, (0.15f - q) * 1.3f)));
				}
			}
			else if (f.K == "ball" || (f.K == "splash" && f.El == "fire"))
			{
				bool ball = f.K == "ball";
				if (!_fxRects.TryGetValue((f.L, ball ? f.From : f.Row), out var a) || !_fxRects.TryGetValue((f.T, ball ? f.To : f.Row), out var b)) continue;
				Vector2 bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X;
				if (FxFireball(dl, f, a, b, p, 0.5f, bw * 0.09f, (a.Max.Y - a.Min.Y) * 0.35f, C, t)) { FxBurst(bc, C, 14, 130, bw * 0.07f); _fxFlash[(f.T, ball ? f.To : f.Row)] = t; }
				if (f.Fired) FxShock(dl, bc, bw * 0.55f, (float)((t - f.BoomAt) / (f.Dur * 0.5)), C);
			}
			else if (f.K == "strike")
			{
				if (!_fxRects.TryGetValue((f.L, f.From), out var a) || !_fxRects.TryGetValue((f.L, f.To), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float bw = b.Max.X - b.Min.X;
				if (!f.Fired) { f.Fired = true; FxSparks(bc, f.Strong ? 60 : 38, C, f.Strong ? 420 : 320, 0.75f); _fxFlash[(f.L, f.To)] = t; }
				if (f.B == null || t - f.Bt > 0.05)
				{
					f.B = FxBolt(ac, bc, 0.22f, 6); f.Br.Clear();
					for (int k = 0; k < 3; k++) { var q = f.B[4 + FxRnd.Next(Math.Max(1, f.B.Count - 8))]; f.Br.Add(FxBolt(q, q + new Vector2((float)(FxRnd.NextDouble() - 0.5) * bw * 1.2f, (float)(FxRnd.NextDouble() - 0.5) * bw * 0.85f), 0.3f, 4)); }
					f.Bt = t;
				}
				float al = p < 0.12f ? p / 0.12f : Math.Max(0, 1 - (p - 0.12f) / 0.88f);
				FxDrawBolt(dl, f.B, al, C);
				foreach (var br in f.Br) FxDrawBolt(dl, br, al * 0.55f, C);
				for (int k = 6; k >= 1; k--) dl.AddCircleFilled(bc, bw * 0.12f * k, Fc(C.Glow, al * 0.06f));
				if (f.Strong && p < 0.15f) dl.AddRectFilled(B.Min - new Vector2(20, 20), B.Max + new Vector2(20, 20), ImGui.GetColorU32(new Vector4(0.87f, 0.96f, 1, (0.15f - p) * 1.4f)));
			}
			else if (f.K == "splash")
			{
				if (!_fxRects.TryGetValue((f.L, f.Row), out var a) || !_fxRects.TryGetValue((f.T, f.Row), out var b)) continue;
				Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2; float h = a.Max.Y - a.Min.Y;
				if (!f.Fired) { f.Fired = true; FxSparks(bc, 30, C, 280, 0.6f); _fxFlash[(f.T, f.Row)] = t; }
				if (f.B == null || t - f.Bt > 0.045)
				{
					var mid = new Vector2((ac.X + bc.X) / 2, Math.Min(a.Min.Y, b.Min.Y) - h * 0.18f);
					var p1 = FxBolt(ac - new Vector2(0, h * 0.1f), mid, 0.18f, 4); var p2 = FxBolt(mid, bc - new Vector2(0, h * 0.1f), 0.18f, 4);
					f.B = p1.Concat(p2.Skip(1)).ToList(); f.Bt = t;
				}
				float head = Math.Min(1, p / 0.35f), al = p < 0.35f ? 1 : Math.Max(0, 1 - (p - 0.35f) / 0.65f);
				int n = Math.Max(2, (int)Math.Round(f.B.Count * head));
				FxDrawBolt(dl, f.B.Take(n).ToList(), al, C);
				if (head < 1) FxSparks(f.B[n - 1], 2, C, 120, 0.3f);
			}
		}
		// 🔥 burning cards (Living Furnace / Cauterize) of a Nova Fire player's opponent: flames licking up the card
		var Fi = FxEls["fire"];
		for (int L = 0; L < 3; L++)
			foreach (var (row, burner) in new[] { ("me", g.OppFx), ("opp", g.MeFx) })
			{
				var c = row == "me" ? g.MineAt(L) : g.TheirsAt(L);
				if (c == null || !c.Alive || !(c.Burn || c.Dot > 0) || !burner || !_fxRects.TryGetValue((L, row), out var r)) continue;
				Vector2 sz = r.Max - r.Min;
				for (int k = FxN(0.7f); k > 0; k--) FxFlame(new Vector2(r.Min.X + sz.X * (0.08f + Rf() * 0.84f), r.Min.Y + sz.Y * (0.86f + Rf() * 0.14f)), new Vector2((Rf() - 0.5f) * 16, -30 - Rf() * 40), sz.X * (0.035f + Rf() * 0.035f), 0.35f + Rf() * 0.3f, Fi);
				if (FxN(0.06f) > 0) FxEmbers(new Vector2(r.Min.X + Rf() * sz.X, r.Min.Y + sz.Y * 0.7f), 1, Fi, 50);
				float fl = 0.6f + 0.25f * (float)Math.Sin(t * 11 + L) + 0.15f * (float)Math.Sin(t * 17 + L * 2);
				uint c0 = Fc(Fi.Glow, 0.25f * fl), c1 = Fc(Fi.Glow, 0);
				dl.AddRectFilledMultiColor(new Vector2(r.Min.X, r.Min.Y + sz.Y * 0.4f), r.Max, c1, c1, c0, c0);
			}
		// particles
		float dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0.001f, 0.05f);
		_fxParts.RemoveAll(q => (q.Age += dt) >= q.Life);
		foreach (var q in _fxParts)
		{
			q.V.Y += q.G * dt * 0.35f; q.V *= 0.985f; q.P += q.V * dt;
			float a = 1 - q.Age / q.Life;
			if (q.K == "flame" && q.Pal != null)
			{   // yellow → orange → red → smoke, a soft blob of three layers
				int ci = Math.Min(q.Pal.Length - 1, (int)((1 - a) * (q.Pal.Length - 1))); bool smoke = ci >= q.Pal.Length - 1;
				float R = q.R * (0.5f + 0.8f * a) * (smoke ? 2.4f : 1.8f), al = (smoke ? 0.18f : 0.42f) * Math.Min(1, a * 2) * Math.Min(1, q.Age * 12);
				dl.AddCircleFilled(q.P, R, Fc(q.Pal[ci], al * 0.25f));
				dl.AddCircleFilled(q.P, R * 0.62f, Fc(q.Pal[ci], al * 0.45f));
				dl.AddCircleFilled(q.P, R * 0.3f, Fc(q.Pal[ci], al * 0.8f));
				continue;
			}
			if (q.K == "glitch")
			{   // a glitch block: flickers, jumps a little
				if (MathF.Sin(q.Age * 60 + q.Ph) < -0.3f) continue;
				float jx = Rf() < 0.2f ? (Rf() - 0.5f) * 8 : 0, al = Math.Min(1, a * 1.6f) * 0.85f;
				var c0 = q.P + new Vector2(jx - q.R / 2, -q.Rot / 2);
				dl.AddRectFilled(c0, c0 + new Vector2(q.R, q.Rot), Fc(q.Col, al));
				dl.AddRectFilled(c0 + new Vector2(2, q.Rot / 4), c0 + new Vector2(2 + q.R * 0.5f, q.Rot / 4 + Math.Max(1, q.Rot / 2)), Fc(new Vector4(1, 1, 1, 1), al * 0.6f));
				continue;
			}
			if (q.K == "twinkle")
			{   // a star flashing up with light rays
				q.V *= 0.94f; float s = MathF.Sin(a * MathF.PI);
				FxTwinkle(dl, q.P, q.R * s, FxEls["moon"], s, q.Col);
				continue;
			}
			if (q.K == "leaf")
			{   // a leaf / petal fluttering down
				q.V.X += (float)Math.Sin((q.Age + q.Ph) * 6) * 80 * dt; q.Rot += q.Vr * dt;
				FxLeafShape(dl, q.P, q.R, q.Rot, q.Col, Math.Min(1, a * 1.8f) * 0.95f);
				continue;
			}
			if (q.K == "pollen")
			{   // a firefly / pollen: soft glow, drifting
				q.V.X += (float)Math.Sin((q.Age + q.Ph) * 3) * 20 * dt;
				float al = (float)(Math.Sin(Math.Min(1, q.Age / q.Life) * Math.PI) * (0.6 + 0.4 * Math.Sin(q.Age * 9 + q.Ph)));
				dl.AddCircleFilled(q.P, q.R * 4, Fc(q.Col, al * 0.15f)); dl.AddCircleFilled(q.P, q.R * 2, Fc(q.Col, al * 0.35f)); dl.AddCircleFilled(q.P, q.R, Fc(q.Col, al));
				continue;
			}
			if (q.K == "drop")
			{   // a water drop: stretched along its path, with a bright core
				float al = Math.Min(1, a * 1.6f);
				dl.AddLine(q.P, q.P - q.V * 0.025f, Fc(q.Col, al), q.R * 1.6f);
				dl.AddCircleFilled(q.P, q.R * 0.55f, Fc(new Vector4(1, 1, 1, 1), al * 0.9f));
				continue;
			}
			if (q.K == "bubble")
			{   // a bubble: thin ring with a highlight, wobbling up
				q.V.X += (float)Math.Sin((q.Age + q.Ph) * 7) * 60 * dt;
				float al = Math.Min(1, a * 1.5f) * Math.Min(1, q.Age * 6) * 0.8f;
				dl.AddCircle(q.P, q.R, Fc(q.Col, al), 16, 1);
				dl.AddCircleFilled(q.P - new Vector2(q.R * 0.35f, q.R * 0.35f), q.R * 0.25f, Fc(new Vector4(1, 1, 1, 1), al));
				continue;
			}
			if (q.K == "ember") q.V.X += (float)Math.Sin((q.Age + q.Ph) * 9) * 40 * dt;
			dl.AddCircleFilled(q.P, q.R * 2.6f * (0.6f + a * 0.6f), Fc(q.Col, a * 0.18f));
			dl.AddLine(q.P, q.P - q.V * 0.03f, Fc(q.Col, a * 0.6f), q.R * 0.8f);
			dl.AddCircleFilled(q.P, q.R * (0.6f + a * 0.6f), Fc(q.Col, a));
		}
	}

	// ⚡ Electricity board: glowing edge, two current pulses running along, crackling arcs
	private void FxBoardDraw(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, string el, double t)
	{
		if (!FxEls.TryGetValue(el, out var C)) return;
		if (el == "fire") { FxBoardFire(dl, B, top, C, t); return; }
		if (el == "water") { FxBoardWater(dl, B, top, C, t); return; }
		if (el == "nature") { FxBoardNature(dl, B, top, C, t); return; }
		if (el == "sun") { FxBoardSun(dl, B, top, C, t); return; }
		if (el == "moon") { FxBoardMoon(dl, B, top, C, t); return; }
		if (el == "anomaly") { FxBoardAnomaly(dl, B, top, C, t); return; }
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, y0 = top ? B.Min.Y - pad : ym, y1 = top ? ym : B.Max.Y + pad;
		var edge = top ? new[] { new Vector2(x0, ym), new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, ym) } : new[] { new Vector2(x0, ym), new Vector2(x0, y1), new Vector2(x1, y1), new Vector2(x1, ym) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		Vector2 At(float d) { d = ((d % total) + total) % total; for (int i = 0; i < 3; i++) { if (d <= seg[i]) return Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])); d -= seg[i]; } return edge[3]; }
		float pulse = 0.55f + 0.45f * (float)Math.Sin(t * 2.1 + (top ? 0 : 1.7));
		var el4 = edge.ToList();
		FxLine(dl, el4, Fc(C.Glow2, 0.10f + 0.06f * pulse), 12);
		FxLine(dl, el4, Fc(C.Glow, 0.18f + 0.1f * pulse), 6);
		FxLine(dl, el4, Fc(C.Glow, 0.6f + 0.3f * pulse), 2);
		for (int k = 0; k < 2; k++)
		{
			float d = (float)((t * 260 + k * total / 2 + (top ? 0 : total / 4)) % total);
			for (int j = 0; j < 14; j++) { var p = At(d - j * 7); float a = (1 - j / 14f) * 0.9f; dl.AddCircleFilled(p, 7 - j * 0.3f, Fc(C.Glow, a * 0.18f)); dl.AddCircleFilled(p, 3 - j * 0.15f, Fc(j < 2 ? C.Core : C.Glow, a)); }
		}
		string key = (top ? "t" : "b") + Math.Floor(t * 4);
		ref var arc = ref (top ? ref _fxArcTop : ref _fxArcBot);
		if (!_fxArcKey.Contains(key))
		{
			_fxArcKey = (top ? _fxArcKey.Split('|').FirstOrDefault(x => x.StartsWith('b')) ?? "" : _fxArcKey.Split('|').FirstOrDefault(x => x.StartsWith('t')) ?? "") + "|" + key;
			float d = (float)FxRnd.NextDouble() * total; var a = At(d); var b = At(d + 30 + (float)FxRnd.NextDouble() * 70);
			arc = (FxBolt(a, b, 0.45f, 4), t);
			if (FxRnd.NextDouble() < 0.6) FxSparks(b, 4, C, 90, 0.4f);
		}
		double age = t - arc.Born;
		if (arc.B != null && age < 0.16)
		{
			if (FxRnd.NextDouble() < 0.5) arc.B = FxBolt(arc.B[0], arc.B[^1], 0.45f, 4);
			FxDrawBolt(dl, arc.B, 1 - (float)(age / 0.16), C);
		}
	}

	// ---------- 🔥 fire (website SdFx.html – same numbers) ----------
	private static float Rf() => (float)FxRnd.NextDouble();
	private static int FxN(float per60)   // how many to spawn this frame (rates are per 1/60 s, so it looks the same at any frame rate)
	{
		float e = per60 * Math.Clamp(ImGui.GetIO().DeltaTime, 0.001f, 0.05f) * 60; int n = (int)e;
		return n + (Rf() < e - n ? 1 : 0);
	}
	private void FxFlame(Vector2 p, Vector2 v, float r, float life, FxEl C) => _fxParts.Add(new FxPart { K = "flame", P = p, V = v, R = r, Life = life, G = -160, Pal = C.Flame });
	private void FxEmbers(Vector2 p, int n, FxEl C, float speed)
	{
		for (int i = 0; i < n; i++) _fxParts.Add(new FxPart { K = "ember", P = p, V = new Vector2((Rf() - 0.5f) * speed, -speed * (0.4f + Rf())), Life = 0.8f + Rf() * 0.8f, G = -40, R = 1 + Rf(), Col = C.Spark[i % C.Spark.Length], Ph = Rf() * 6 });
	}
	private void FxBurst(Vector2 p, FxEl C, int n, float speed, float size)
	{
		for (int i = 0; i < n; i++) { double ang = FxRnd.NextDouble() * Math.PI * 2; float v = speed * (0.3f + Rf() * 0.7f); FxFlame(p, new Vector2((float)Math.Cos(ang) * v, (float)Math.Sin(ang) * v), size * (0.7f + Rf() * 0.6f), 0.45f + Rf() * 0.35f, C); }
		FxEmbers(p, n / 2, C, speed * 0.8f);
		FxSparks(p, n / 2, C, speed * 1.4f, 0.5f);
	}
	private static void FxGlowBall(ImDrawListPtr dl, Vector2 c, float R, FxEl C, float a)
	{
		dl.AddCircleFilled(c, R, Fc(C.Glow2, 0.18f * a));
		dl.AddCircleFilled(c, R * 0.7f, Fc(C.Glow, 0.35f * a));
		dl.AddCircleFilled(c, R * 0.45f, Fc(C.Glow, 0.7f * a));
		dl.AddCircleFilled(c, R * 0.25f, Fc(C.Core, a));
		dl.AddCircleFilled(c, R * 0.12f, Fc(new Vector4(1, 1, 1, 1), a));
	}
	// fireball from card a to card b (lob = how high it arcs, 0 = straight); true on the frame it lands
	private bool FxFireball(ImDrawListPtr dl, FxItem f, (Vector2 Min, Vector2 Max) a, (Vector2 Min, Vector2 Max) b, float p, float travel, float R, float lob, FxEl C, double t)
	{
		Vector2 ac = (a.Min + a.Max) / 2, bc = (b.Min + b.Max) / 2;
		float k = Math.Min(1, p / travel), e = k * k * (1.6f - 0.6f * k);
		Vector2 Pos(float q) { var m = new Vector2((ac.X + bc.X) / 2, lob != 0 ? Math.Min(ac.Y, bc.Y) - lob : (ac.Y + bc.Y) / 2); float u = 1 - q; return u * u * ac + 2 * u * q * m + q * q * bc; }
		if (k < 1)
		{
			Vector2 h = Pos(e), d = h - Pos(Math.Max(0, e - 0.04f));
			for (int i = FxN(4); i > 0; i--) FxFlame(h + new Vector2(Rf() - 0.5f, Rf() - 0.5f) * R * 0.6f, -d * 3 + new Vector2(Rf() - 0.5f, Rf() - 0.5f) * 40, R * (0.35f + Rf() * 0.3f), 0.3f + Rf() * 0.25f, C);
			if (FxN(0.4f) > 0) FxEmbers(h, 1, C, 60);
			FxGlowBall(dl, h, R * 2.4f, C, 0.35f);
			FxGlowBall(dl, h, R, C, 1);
			return false;
		}
		if (!f.Fired) { f.Fired = true; f.BoomAt = t; return true; }
		return false;
	}
	private static void FxShock(ImDrawListPtr dl, Vector2 c, float R, float q, FxEl C)
	{
		if (q >= 1 || q < 0) return;
		float r = R * (0.25f + q * 1.1f), w = 7 * (1 - q) + 1;
		dl.AddCircle(c, r, Fc(C.Glow2, 0.3f * (1 - q)), 48, w * 2.5f);
		dl.AddCircle(c, r, Fc(C.Glow, 0.9f * (1 - q)), 48, w);
		FxGlowBall(dl, c, R * (0.4f + q * 0.6f), C, (1 - q) * (1 - q));
	}
	// 🔥 Fire board: a flickering line of embers, flames licking outwards, sparks drifting up
	private void FxBoardFire(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		float fl = 0.6f + 0.25f * (float)Math.Sin(t * 13 + (top ? 0 : 2)) + 0.15f * (float)Math.Sin(t * 7.3 + 1);
		var el4 = edge.ToList();
		FxLine(dl, el4, Fc(C.Glow2, 0.12f * fl), 12);
		FxLine(dl, el4, Fc(C.Glow, 0.22f * fl), 6);
		FxLine(dl, el4, Fc(C.Glow, 0.65f * fl), 2.4f);
		for (int i = FxN(5); i > 0; i--)
		{
			var (p, n) = At(Rf() * total); bool low = n.Y > 0;
			FxFlame(p, new Vector2(n.X * 22 + (Rf() - 0.5f) * 12, n.Y * 14 - 18 - Rf() * 34), 3.5f + Rf() * 3.5f, low ? 0.25f + Rf() * 0.15f : 0.35f + Rf() * 0.3f, C);
		}
		if (FxN(0.15f) > 0) FxEmbers(At(Rf() * total).P, 1, C, 55);
	}

	// ---------- 🌀 anomaly (website SdFx.html – same numbers) ----------
	private static void FxVortex(ImDrawListPtr dl, Vector2 c, float R, float rot, FxEl C, float a, Vector4? glow = null)
	{
		var g = glow ?? C.Glow;
		for (int arm = 0; arm < 3; arm++)
		{
			var pts = new List<Vector2>();
			for (int i = 0; i <= 18; i++) { float u = i / 18f, ang = rot + arm * MathF.PI * 2 / 3 + u * 4.2f, r = R * (1 - u * 0.92f); pts.Add(c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r); }
			FxLine(dl, pts, Fc(C.Glow2, a * 0.22f), Math.Max(0.8f, R * 0.32f)); FxLine(dl, pts, Fc(g, a * 0.7f), Math.Max(0.8f, R * 0.16f)); FxLine(dl, pts, Fc(C.Core, a * 0.95f), Math.Max(0.8f, R * 0.06f));
		}
		dl.AddCircleFilled(c, R * 0.22f, Fc(new Vector4(0.07f, 0, 0.12f, 1), a));
		dl.AddCircle(c, R * 0.24f, Fc(C.Spark[3], a * 0.9f), 24, Math.Max(0.8f, R * 0.05f));
	}
	private void FxGlitch(Vector2 p, int n, FxEl C, float spread)
	{
		for (int i = 0; i < n; i++) _fxParts.Add(new FxPart { K = "glitch", P = p + new Vector2((Rf() - 0.5f) * spread, (Rf() - 0.5f) * spread * 0.8f), V = new Vector2((Rf() - 0.5f) * 60, (Rf() - 0.5f) * 40), Life = 0.3f + Rf() * 0.45f, G = 0, R = 3 + Rf() * 12, Rot = 2 + Rf() * 5, Col = Rf() < 0.5f ? C.Glow : C.Spark[3], Ph = Rf() * 10 });
	}
	// 🌀 Anomaly board: a glitching edge with a colour split, glitch blocks flickering, little vortices
	private void FxBoardAnomaly(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { d = ((d % total) + total) % total; for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		long tick = (long)Math.Floor(t * 9);
		float Rnd(int n) { double s = Math.Sin(n * 127.1 + tick * 311.7) * 43758.5453; return (float)(s - Math.Floor(s)); }
		var pts = new List<Vector2>(); int idx = 0;
		for (float d = 0; d <= total; d += 14, idx++) { var (p, n) = At(d); float j = Rnd(idx) < 0.18f ? (Rnd(idx + 99) - 0.5f) * 10 : 0; pts.Add(p + n * j); }
		float sh = 1.5f + 1.5f * Math.Max(0, (float)Math.Sin(t * 5));
		List<Vector2> Off(float dx) => pts.Select(q => q + new Vector2(dx, 0)).ToList();
		FxLine(dl, pts, Fc(C.Glow2, 0.1f), 14); FxLine(dl, Off(-sh), Fc(C.Glow, 0.75f), 2); FxLine(dl, Off(sh), Fc(C.Spark[3], 0.6f), 2); FxLine(dl, pts, Fc(C.Core, 0.9f), 0.9f);
		for (int k = 0; k < 7; k++)
		{
			if (Rnd(k + 500) > 0.45f) continue;
			var (p, n) = At(Rnd(k + 700) * total); float w = 4 + Rnd(k + 800) * 18, h = 2 + Rnd(k + 900) * 4, o = 3 + Rnd(k + 1000) * 6;
			Vector2 size = n.X != 0 ? new Vector2(h, w) : new Vector2(w, h), cc = p + n * o;
			dl.AddRectFilled(cc - size / 2, cc + size / 2, Fc(Rnd(k + 1100) < 0.5f ? C.Glow : C.Spark[3], 0.75f));
		}
		for (int k = 0; k < 2; k++) { var (p, _) = At((float)(t * 40 + k * total / 2 + (top ? 0 : total / 4))); FxVortex(dl, p, 9, (float)(t * 4 + k), C, 0.9f); }
	}

	// ---------- 🌙 moon (website SdFx.html – same numbers) ----------
	// a crescent (bulging to the left before rotation)
	private static void FxCrescent(ImDrawListPtr dl, Vector2 c, float R, float rot, FxEl C, float a)
	{
		void Shape(float s, Vector4 col, float al)
		{
			const int n = 14; Vector2 ax = new(MathF.Cos(rot), MathF.Sin(rot)), ay = new(-ax.Y, ax.X);
			for (int i = 0; i < n; i++)
			{
				float a0 = -MathF.PI / 2 - MathF.PI * i / n, a1 = -MathF.PI / 2 - MathF.PI * (i + 1) / n;   // outer: top → left → bottom
				Vector2 o0 = c + (ax * MathF.Cos(a0) + ay * MathF.Sin(a0)) * R * s, o1 = c + (ax * MathF.Cos(a1) + ay * MathF.Sin(a1)) * R * s;
				Vector2 i0 = c + (ax * MathF.Cos(a0) * 0.42f + ay * MathF.Sin(a0)) * R * s, i1 = c + (ax * MathF.Cos(a1) * 0.42f + ay * MathF.Sin(a1)) * R * s;
				dl.AddQuadFilled(o0, o1, i1, i0, Fc(col, al));
			}
		}
		Shape(1.35f, C.Glow2, a * 0.25f); Shape(1.12f, C.Glow, a * 0.55f); Shape(1, C.Core, a);
	}
	private static void FxTwinkle(ImDrawListPtr dl, Vector2 c, float len, FxEl C, float a, Vector4? col = null)
	{
		var cc = col ?? C.Glow; float w = Math.Max(1, len * 0.12f);
		dl.AddLine(c - new Vector2(len, 0), c + new Vector2(len, 0), Fc(cc, a * 0.5f), w); dl.AddLine(c - new Vector2(0, len), c + new Vector2(0, len), Fc(cc, a * 0.5f), w);
		dl.AddLine(c - new Vector2(len * 0.5f, 0), c + new Vector2(len * 0.5f, 0), Fc(new Vector4(1, 1, 1, 1), a), w); dl.AddLine(c - new Vector2(0, len * 0.5f), c + new Vector2(0, len * 0.5f), Fc(new Vector4(1, 1, 1, 1), a), w);
		dl.AddCircleFilled(c, len * 0.5f, Fc(cc, a * 0.25f)); dl.AddCircleFilled(c, len * 0.18f, Fc(new Vector4(1, 1, 1, 1), a));
	}
	private void FxStars(Vector2 p, int n, FxEl C, float speed)
	{
		for (int i = 0; i < n; i++) { double ang = FxRnd.NextDouble() * Math.PI * 2; float v = speed * (0.3f + Rf() * 0.8f); _fxParts.Add(new FxPart { K = "twinkle", P = p, V = new Vector2((float)Math.Cos(ang) * v, (float)Math.Sin(ang) * v), Life = 0.6f + Rf() * 0.5f, G = 0, R = 4 + Rf() * 6, Col = C.Spark[i % C.Spark.Length] }); }
	}
	private void FxDust(Vector2 p, FxEl C) => _fxParts.Add(new FxPart { K = "pollen", P = p, V = new Vector2((Rf() - 0.5f) * 10, 6 + Rf() * 10), Life = 1.6f + Rf() * 1.2f, G = 8, R = 0.9f + Rf() * 1.2f, Ph = Rf() * 6, Col = C.Spark[1] });
	// 🌙 Moon board: silver moonlight on the edge, stars twinkling along it, a small crescent gliding, moon dust
	private void FxBoardMoon(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { d = ((d % total) + total) % total; for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		float pulse = 0.6f + 0.4f * (float)Math.Sin(t * 0.9 + (top ? 0 : 1.6));
		var el4 = edge.ToList();
		FxLine(dl, el4, Fc(C.Glow2, 0.09f * pulse), 16); FxLine(dl, el4, Fc(C.Glow, 0.16f * pulse), 8); FxLine(dl, el4, Fc(C.Glow, 0.7f), 2.2f); FxLine(dl, el4, Fc(C.Core, 0.9f), 0.9f);
		int k = 0;
		for (float d = 18; d < total; d += 34, k++) { var (p, n) = At(d); float tw = MathF.Pow(Math.Max(0, (float)Math.Sin(t * (1.3 + (k % 5) * 0.35) + k * 1.7)), 4); if (tw > 0.02f) FxTwinkle(dl, p + n * 5, 3 + 7 * tw, C, tw); }
		var (mp, mn) = At((float)(t * 22 + (top ? 0 : total / 2))); FxCrescent(dl, mp + mn * 2, 7, -0.5f + (float)Math.Sin(t * 0.6) * 0.2f, C, 0.95f);
		if (FxN(0.14f) > 0) { var (p, n) = At(Rf() * total); FxDust(p + n * 4, C); }
	}

	// ---------- ☀️ sun (website SdFx.html – same numbers) ----------
	private static void FxRays(ImDrawListPtr dl, Vector2 c, float r0, float r1, int n, float rot, FxEl C, float a, float w = 1)
	{
		for (int i = 0; i < n; i++)
		{
			float ang = rot + i * MathF.PI * 2 / n, len = i % 2 == 1 ? r1 * 0.62f : r1, wd = w * (i % 2 == 1 ? 0.07f : 0.1f);
			Vector2 d = new(MathF.Cos(ang), MathF.Sin(ang)), p0 = c + new Vector2(MathF.Cos(ang - wd), MathF.Sin(ang - wd)) * r0, p1 = c + new Vector2(MathF.Cos(ang + wd), MathF.Sin(ang + wd)) * r0;
			dl.AddTriangleFilled(p0, c + d * len, p1, Fc(C.Glow2, a * 0.35f));
			dl.AddTriangleFilled(p0, c + d * (r0 + (len - r0) * 0.55f), p1, Fc(C.Glow, a * 0.6f));
			dl.AddTriangleFilled(p0, c + d * (r0 + (len - r0) * 0.25f), p1, Fc(C.Core, a * 0.8f));
		}
	}
	private static void FxSunOrb(ImDrawListPtr dl, Vector2 c, float R, FxEl C, float a, double t)
	{
		FxRays(dl, c, R * 0.6f, R * 2.4f, 12, (float)(t * 1.2), C, a * 0.8f);
		FxGlowBall(dl, c, R * 2.2f, C, a * 0.4f);
		FxGlowBall(dl, c, R, C, a);
	}
	private void FxGold(Vector2 p, FxEl C) => _fxParts.Add(new FxPart { K = "pollen", P = p, V = new Vector2((Rf() - 0.5f) * 14, -14 - Rf() * 18), Life = 1.2f + Rf(), G = -10, R = 1 + Rf() * 1.4f, Ph = Rf() * 6, Col = C.Spark[2] });
	// ☀️ Sun board: a golden edge with rays shining outwards, light glints running along, gold dust
	private void FxBoardSun(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { d = ((d % total) + total) % total; for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		float pulse = 0.65f + 0.35f * (float)Math.Sin(t * 1.8 + (top ? 0 : 1.4));
		var el4 = edge.ToList();
		FxLine(dl, el4, Fc(C.Glow2, 0.1f * pulse), 14); FxLine(dl, el4, Fc(C.Glow, 0.2f * pulse), 7); FxLine(dl, el4, Fc(C.Glow, 0.8f), 2.4f); FxLine(dl, el4, Fc(C.Core, 0.9f), 1);
		for (float d = 8; d < total; d += 16)
		{
			var (p, n) = At(d); float len = 5 + 7 * Math.Max(0, (float)Math.Sin(t * 2.6 + d * 0.09)) + 3 * (float)Math.Sin(t * 1.1 + d * 0.03);
			if (len <= 1) continue;
			dl.AddLine(p, p + n * len * 0.5f, Fc(C.Core, 0.8f), 2); dl.AddLine(p + n * len * 0.5f, p + n * len, Fc(C.Glow, 0.4f), 2);
		}
		for (int k = 0; k < 2; k++) { var (p, _) = At((float)(t * 70 + k * total / 2 + (top ? 0 : total / 4))); FxRays(dl, p, 2, 13, 8, (float)(t * 2 + k), C, 0.85f, 1.2f); FxGlowBall(dl, p, 9, C, 0.6f); }
		if (FxN(0.15f) > 0) { var (p, n) = At(Rf() * total); FxGold(p + n * 6, C); }
	}

	// ---------- 🌱 nature (website SdFx.html – same numbers) ----------
	private void FxLeaves(Vector2 p, int n, FxEl C, float speed)
	{
		for (int i = 0; i < n; i++)
		{
			double ang = -Math.PI / 2 + (FxRnd.NextDouble() - 0.5) * 3; float v = speed * (0.3f + Rf() * 0.8f); bool petal = Rf() < 0.3f;
			_fxParts.Add(new FxPart { K = "leaf", P = p, V = new Vector2((float)Math.Cos(ang) * v, (float)Math.Sin(ang) * v), Life = 1 + Rf() * 0.7f, G = 260, R = (petal ? 2.6f : 3.5f) + Rf() * 3, Ph = Rf() * 6, Rot = Rf() * 6, Vr = (Rf() - 0.5f) * 12, Col = petal ? C.Petal[i % C.Petal.Length] : C.Leaf[i % C.Leaf.Length] });
		}
	}
	private void FxPollen(Vector2 p, FxEl C) => _fxParts.Add(new FxPart { K = "pollen", P = p, V = new Vector2((Rf() - 0.5f) * 16, -8 - Rf() * 14), Life = 1.4f + Rf() * 1.2f, G = -10, R = 1.2f + Rf() * 1.4f, Ph = Rf() * 6, Col = C.Spark[3] });
	private static void FxLeafShape(ImDrawListPtr dl, Vector2 c, float r, float rot, Vector4 col, float a)
	{
		Vector2 ax = new((float)Math.Cos(rot), (float)Math.Sin(rot)), ay = new(-ax.Y, ax.X);
		const int n = 8; var pts = new Vector2[n * 2];
		for (int i = 0; i < n; i++) { float u = -1 + 2f * i / (n - 1), w = (1 - u * u) * 0.32f; pts[i] = c + ax * (u * r) + ay * (w * r); pts[n * 2 - 1 - i] = c + ax * (u * r) - ay * (w * r); }
		uint cc = Fc(col, a);
		for (int i = 0; i < n * 2; i++) dl.AddTriangleFilled(c, pts[i], pts[(i + 1) % (n * 2)], cc);
		dl.AddLine(c - ax * r * 0.8f, c + ax * r * 0.8f, Fc(new Vector4(0.92f, 1, 0.84f, 1), a * 0.6f), Math.Max(0.5f, r * 0.12f));
	}
	private static void FxBlossom(ImDrawListPtr dl, Vector2 c, float r, float rot, FxEl C, float a)
	{
		for (int i = 0; i < 5; i++) { double ang = rot + Math.PI * 2 / 5 * i; var d = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang)); dl.AddCircleFilled(c + d * r * 0.5f, r * 0.36f, Fc(C.Petal[i % C.Petal.Length], a)); }
		dl.AddCircleFilled(c, r * 0.28f, Fc(Hex("#ffe680"), a));
	}
	// a vine along points: glow, dark outer, light core, thorns + leaves (grow 0..1 = how far the leaves are out)
	private static void FxVine(ImDrawListPtr dl, List<Vector2> pts, float wd, FxEl C, double t, float grow, bool thorns)
	{
		FxLine(dl, pts, Fc(C.Glow, 0.18f), wd * 2.4f);
		FxLine(dl, pts, Fc(C.Dark, 0.95f), wd);
		FxLine(dl, pts, Fc(C.Glow2, 0.95f), wd * 0.45f);
		FxLine(dl, pts, Fc(C.Core, 0.8f), wd * 0.16f);
		for (int i = 3; i < pts.Count; i += 3)
		{
			Vector2 d = pts[i] - pts[i - 1]; float L = Math.Max(1e-3f, d.Length()); d /= L;
			float side = (i / 3) % 2 == 1 ? 1 : -1; var nrm = new Vector2(-d.Y, d.X) * side;
			if (thorns) dl.AddTriangleFilled(pts[i] + d * wd * 0.35f, pts[i] - d * wd * 0.35f, pts[i] + nrm * wd * 1.1f, Fc(C.Dark, 1));
			float g = Math.Clamp(grow * pts.Count / i - 0.2f, 0, 1); if (g <= 0) continue;
			float sway = (float)Math.Sin(t * 2.2 + i) * 0.3f, r = wd * 1.5f * g, ang = (float)Math.Atan2(d.Y, d.X);
			FxLeafShape(dl, pts[i] + nrm * r * 0.9f, r, ang + side * (0.9f + sway), C.Leaf[i % C.Leaf.Length], 0.95f);
		}
	}
	// 🌱 Nature board: a swaying vine with leaves and blossoms around the edge, fireflies
	private void FxBoardNature(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		float O(float d) => (float)Math.Sin(d * 0.035 + t * 0.9 + (top ? 0 : 2)) * 3.5f;
		var pts = new List<Vector2>();
		for (float d = 0; d <= total; d += 9) { var (p, n) = At(d); pts.Add(p + n * O(d)); }
		FxVine(dl, pts, 4.2f, C, t, 1, false);
		int k = 0;
		for (float d = 60; d < total; d += 140, k++) { var (p, n) = At(d); float s = 1 + 0.12f * (float)Math.Sin(t * 2 + k); FxBlossom(dl, p + n * (O(d) + 3), 5.5f * s, (float)(t * 0.3) + k, C, 0.95f); }
		if (FxN(0.12f) > 0) { var (p, n) = At(Rf() * total); FxPollen(p + n * 8, C); }
	}

	// ---------- 💧 water (website SdFx.html – same numbers) ----------
	private void FxDrops(Vector2 p, int n, FxEl C, float speed, bool up)
	{
		for (int i = 0; i < n; i++)
		{
			double ang = up ? -Math.PI / 2 + (FxRnd.NextDouble() - 0.5) * 2.4 : FxRnd.NextDouble() * Math.PI * 2; float v = speed * (0.35f + Rf() * 0.8f);
			_fxParts.Add(new FxPart { K = "drop", P = p, V = new Vector2((float)Math.Cos(ang) * v, (float)Math.Sin(ang) * v), Life = 0.5f + Rf() * 0.45f, G = 1500, R = 1.2f + Rf() * 2, Col = C.Spark[i % C.Spark.Length] });
		}
	}
	private void FxBubble(Vector2 p, FxEl C, float r = 0) => _fxParts.Add(new FxPart { K = "bubble", P = p, V = new Vector2((Rf() - 0.5f) * 20, -20 - Rf() * 30), Life = 0.9f + Rf() * 0.8f, G = -60, R = r > 0 ? r : 1.5f + Rf() * 2.5f, Col = C.Glow, Ph = Rf() * 6 });
	private static void FxEllipse(ImDrawListPtr dl, Vector2 c, float rx, float ry, uint col, float th)
	{
		const int n = 40; Vector2 prev = c + new Vector2(rx, 0);
		for (int i = 1; i <= n; i++) { double a = Math.PI * 2 * i / n; var p = c + new Vector2((float)Math.Cos(a) * rx, (float)Math.Sin(a) * ry); dl.AddLine(prev, p, col, th); prev = p; }
	}
	private static void FxRipples(ImDrawListPtr dl, Vector2 c, float R, float q, FxEl C)
	{
		for (int i = 0; i < 3; i++)
		{
			float qq = q - i * 0.16f; if (qq <= 0 || qq >= 1) continue;
			float rx = R * (0.2f + qq), ry = rx * 0.62f;
			FxEllipse(dl, c, rx, ry, Fc(C.Glow2, (1 - qq) * 0.25f), 9 * (1 - qq) + 2);
			FxEllipse(dl, c, rx, ry, Fc(i > 0 ? C.Glow : C.Core, (1 - qq) * 0.85f), 3 * (1 - qq) + 0.8f);
		}
	}
	// the water jet: a curved stream from a to b; returns the head
	private static Vector2 FxJet(ImDrawListPtr dl, Vector2 ac, Vector2 bc, float head, float tail, double t, FxEl C, float wd, float bend)
	{
		Vector2 m = (ac + bc) / 2 + new Vector2(bend, 0);
		var pts = new List<Vector2>();
		for (int i = 0; i <= 24; i++)
		{
			float q = tail + (head - tail) * i / 24f, u = 1 - q;
			var p = u * u * ac + 2 * u * q * m + q * q * bc;
			pts.Add(p + new Vector2((float)Math.Sin(q * 30 - t * 22) * wd * 0.12f, 0));
		}
		FxLine(dl, pts, Fc(C.Glow2, 0.14f), wd * 2.6f);
		FxLine(dl, pts, Fc(C.Glow, 0.45f), wd * 1.5f);
		FxLine(dl, pts, Fc(C.Glow, 0.85f), wd * 0.75f);
		FxLine(dl, pts, Fc(C.Core, 0.95f), wd * 0.3f);
		// flowing highlights
		float off = (float)(t * 260 % (wd * 2.4f));
		for (int i = 0; i < pts.Count - 1; i++)
		{
			float d = i * Vector2.Distance(pts[0], pts[^1]) / 24f + off;
			if (d % (wd * 2.4f) < wd * 0.6f) dl.AddLine(pts[i], pts[i + 1], Fc(new Vector4(1, 1, 1, 1), 0.9f), wd * 0.22f);
		}
		return pts[^1];
	}
	// 💧 Water board: a wave running around the edge, foam on the crests, bubbles rising
	private void FxBoardWater(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, FxEl C, double t)
	{
		float pad = 6, x0 = B.Min.X - pad, x1 = B.Max.X + pad, ym = (B.Min.Y + B.Max.Y) / 2, yE = top ? B.Min.Y - pad : B.Max.Y + pad;
		var edge = new[] { new Vector2(x0, ym), new Vector2(x0, yE), new Vector2(x1, yE), new Vector2(x1, ym) };
		var nrm = new[] { new Vector2(-1, 0), new Vector2(0, top ? -1 : 1), new Vector2(1, 0) };
		var seg = new float[3]; float total = 0;
		for (int i = 0; i < 3; i++) { seg[i] = Vector2.Distance(edge[i], edge[i + 1]); total += seg[i]; }
		(Vector2 P, Vector2 N) At(float d) { for (int i = 0; i < 3; i++) { if (d <= seg[i]) return (Vector2.Lerp(edge[i], edge[i + 1], d / Math.Max(1, seg[i])), nrm[i]); d -= seg[i]; } return (edge[3], nrm[2]); }
		List<Vector2> Wave(float ph, float amp, float sp)
		{
			var pts = new List<Vector2>();
			for (float d = 0; d <= total; d += 6) { var (p, n) = At(d); float o = (float)(Math.Sin(d * 0.045 - t * sp + ph) * amp + Math.Sin(d * 0.11 + t * sp * 0.6 + ph) * amp * 0.35); pts.Add(p + n * o); }
			return pts;
		}
		var w1 = Wave(top ? 0 : 1.3f, 3.2f, 3); var w2 = Wave(top ? 2.2f : 3.5f, 2.4f, -2.2f);
		FxLine(dl, w1, Fc(C.Glow2, 0.1f), 14); FxLine(dl, w1, Fc(C.Glow, 0.16f), 7); FxLine(dl, w2, Fc(C.Glow, 0.45f), 1.4f); FxLine(dl, w1, Fc(C.Glow, 0.75f), 2.4f); FxLine(dl, w1, Fc(C.Core, 0.8f), 0.9f);
		for (int k = 0; k < 6; k++)
		{
			float d = (float)((t * 90 + k * total / 6 + (top ? 0 : 40)) % total); var (p, n) = At(d); float o = (float)Math.Sin(d * 0.045 - t * 3 + (top ? 0 : 1.3)) * 3.2f;
			dl.AddCircleFilled(p + n * o, 5, Fc(C.Core, 0.25f)); dl.AddCircleFilled(p + n * o, 2.2f, Fc(new Vector4(1, 1, 1, 1), 0.85f));
		}
		if (FxN(0.18f) > 0) { var (p, n) = At(Rf() * total); FxBubble(p + n * 4, C); }
	}

	// ✨ Blaze + Nova: pick the element board (venuekit.club sdBoardSet; the server sends "nova" = may pick a board)
	private void DrawBoardPicker()
	{
		if (_sd == null || !_sd.Nova) return;
		ImGui.TextColored(new Vector4(0.79f, 0.61f, 1f, 1f), "Your element board:");
		foreach (var (id, label) in new[] { ("", "None"), ("electricity", "Electricity"), ("fire", "Fire"), ("water", "Water"), ("nature", "Nature"), ("sun", "Sun"), ("moon", "Moon"), ("anomaly", "Anomaly") }.Where(x => x.Item1 == "" || _sd.Boards.Contains(x.Item1)))
		{
			ImGui.SameLine();
			bool on = _sd.Board == id;
			if (on) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.35f, 0.3f, 0.6f, 1));
			if (ImGui.SmallButton(label + "##board" + id) && !_busy) Run(async () => { var r = await Sd("sdBoardSet", id); await Services.Framework.RunOnFrameworkThread(() => { if (_sd != null) _sd.Board = J.Str(r, "board"); }); });
			if (on) ImGui.PopStyleColor();
		}
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Both players see it around your side of the field – and your attacks get the effects of their element.");
	}
}
