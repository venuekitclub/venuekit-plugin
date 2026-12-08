using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace SunsetShowdown;

// ✨ Nova effects (venuekit.club gs/Showdown.js SD_BOARDS, website SdFx.html – same numbers):
//  • element board: a glowing frame around the side of the field of a Nova player (top = opponent, bottom = you)
//  • strike: when a Nova player's card wins a lane, lightning goes from the card to the card it hits
//  • splash: Chain Lightning / High Voltage – the lightning jumps from the hit card to the neighbouring cards
public sealed partial class Plugin
{
	private sealed class FxEl { public Vector4 Core, Glow, Glow2; public Vector4[] Spark = Array.Empty<Vector4>(); }
	private static readonly Dictionary<string, FxEl> FxEls = new()
	{
		["electricity"] = new FxEl { Core = new(1, 1, 1, 1), Glow = new(0.5f, 0.86f, 1f, 1), Glow2 = new(0.7f, 0.55f, 1f, 1),
			Spark = new[] { new Vector4(1, 1, 1, 1), new Vector4(0.75f, 0.95f, 1, 1), new Vector4(0.5f, 0.86f, 1, 1), new Vector4(0.79f, 0.66f, 1, 1) } },
	};
	private sealed class FxItem { public string K = "", El = ""; public int L, T; public string From = "", To = "", Row = ""; public double At, Dur; public bool Strong, Fired; public List<Vector2>? B; public List<List<Vector2>> Br = new(); public double Bt; }
	private sealed class FxPart { public Vector2 P, V; public float Life, Age, R; public Vector4 Col; }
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
		double now = Time; int i = 0;
		foreach (var e in lanes)
		{
			if (e.Win == "" || e.Nosw || e.Dmg <= 0) continue;
			bool meWon = e.Win == "A";
			bool fx = meWon ? g.MeFx : g.OppFx;
			var card = meWon ? g.MineAt(e.L) : g.TheirsAt(e.L);
			string el = card?.El ?? "";
			if (!fx || !FxEls.ContainsKey(el)) { i++; continue; }
			double d = i * 0.55;
			_fx.Add(new FxItem { K = "strike", L = e.L, From = meWon ? "me" : "opp", To = meWon ? "opp" : "me", El = el, At = now + d, Dur = 0.75, Strong = e.Dmg >= 200 });
			int j = 0;
			foreach (var x in ev.Where(x => x.SpFrom == e.L))
				_fx.Add(new FxItem { K = "splash", L = e.L, T = x.SpTo, Row = x.SpTs == "A" ? "me" : "opp", El = x.SpEl != "" ? x.SpEl : el, At = now + d + 0.32 + j++ * 0.12, Dur = 0.7 });
			i++;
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
	private void FxDraw(Game g)
	{
		if (_fxBoard == null) return;
		var dl = ImGui.GetWindowDrawList();
		double t = Time;
		var B = _fxBoard.Value;
		if (g.OppBoard != "") FxBoardDraw(dl, B, true, g.OppBoard, t);
		if (g.MeBoard != "") FxBoardDraw(dl, B, false, g.MeBoard, t);
		_fx.RemoveAll(f => t > f.At + f.Dur + 0.05);
		foreach (var f in _fx)
		{
			if (t < f.At) continue;
			float p = (float)((t - f.At) / f.Dur);
			var C = FxEls.TryGetValue(f.El, out var ce) ? ce : FxEls["electricity"];
			if (f.K == "strike")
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
		// sparks
		float dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0.001f, 0.05f);
		_fxParts.RemoveAll(q => (q.Age += dt) >= q.Life);
		foreach (var q in _fxParts)
		{
			q.V.Y += 520 * dt * 0.35f; q.V *= 0.985f; q.P += q.V * dt;
			float a = 1 - q.Age / q.Life;
			dl.AddCircleFilled(q.P, q.R * 2.6f * (0.6f + a * 0.6f), Fc(q.Col, a * 0.18f));
			dl.AddLine(q.P, q.P - q.V * 0.03f, Fc(q.Col, a * 0.6f), q.R * 0.8f);
			dl.AddCircleFilled(q.P, q.R * (0.6f + a * 0.6f), Fc(q.Col, a));
		}
	}

	// ⚡ Electricity board: glowing edge, two current pulses running along, crackling arcs
	private void FxBoardDraw(ImDrawListPtr dl, (Vector2 Min, Vector2 Max) B, bool top, string el, double t)
	{
		if (!FxEls.TryGetValue(el, out var C)) return;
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

	// ✨ Nova: pick the element board (venuekit.club sdBoardSet)
	private void DrawBoardPicker()
	{
		if (_sd == null || !_sd.Nova) return;
		ImGui.TextColored(new Vector4(0.79f, 0.61f, 1f, 1f), "Your Nova board:");
		foreach (var (id, label) in new[] { ("", "None"), ("electricity", "Electricity") }.Where(x => x.Item1 == "" || _sd.Boards.Contains(x.Item1)))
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
