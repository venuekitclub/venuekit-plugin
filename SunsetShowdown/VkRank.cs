using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace SunsetShowdown;

// The official Venuekit cards (gs/VkCards.js): rank Spark / Blaze / Nova / Special / Dev.
// Same as on venuekit.club (CardRender.html vkrFxDraw): an animated rank frame and a moving effect over the card –
//   Spark: ice cracks from the corners with light racing along, ice crystals, frost · Blaze: magma veins, flames and embers from below
//   Nova: twinkling stars with light rays, nebula, shooting stars (in the supporter's colours) · Special: rainbow waves, crystal facets
//   Dev: light rays from below and aurora curtains in the owner's colours, a glint on the crown
internal static class VkRank
{
	private static readonly Dictionary<string, string> Labels = new() { ["spark"] = "Spark", ["blaze"] = "Blaze", ["nova"] = "Nova", ["special"] = "Special", ["dev"] = "Dev" };
	public static bool On(Card c) => Labels.ContainsKey(c.Vkr);
	public static string Label(Card c) => Labels.TryGetValue(c.Vkr, out var l) ? l : "";

	private static Vector4 H(string hex) => CardArt.Hex(hex) ?? new Vector4(1, 1, 1, 1);
	private static readonly Vector4 White = new(1, 1, 1, 1), IceA = H("#7fdcff"), IceB = H("#e8fbff"), IceC = H("#bff2ff");
	private static Vector4 C1(Card c) => CardArt.Hex(c.Vkc1) ?? IceA;
	private static Vector4 C2(Card c) => CardArt.Hex(c.Vkc2) ?? H("#c99bff");
	private static uint U(Vector4 c, float a) => ImGui.GetColorU32(new Vector4(c.X, c.Y, c.Z, Math.Clamp(c.W * a, 0, 1)));

	// the colour of the rank text in the card foot (animated for Nova / Special / Dev)
	public static Vector4 LabelColor(Card c, double t) => c.Vkr switch
	{
		"spark" => H("#9fe6ff"),
		"blaze" => H("#ff9a4d"),
		"nova" or "dev" => CardArt.Mix(C1(c), C2(c), 0.5f + 0.5f * (float)Math.Sin(t * 1.3)),
		"special" => CardArt.HueColor((float)t * 0.2f),
		_ => White,
	};
	// the name colour (Nova / Dev / Special shimmer like on the website, else null = normal)
	public static Vector4? NameColor(Card c, double t) => c.Vkr switch
	{
		"nova" or "dev" => CardArt.Mix(C1(c), C2(c), 0.5f + 0.5f * (float)Math.Sin(t * 1.25)),
		"special" => CardArt.Mix(CardArt.HueColor((float)t * 0.2f), White, 0.35f),
		_ => null,
	};

	// ---------- the animated rank frame ----------
	private static List<Vector2> RoundRect(Vector2 a, Vector2 b, float r, int arc)
	{
		var pts = new List<Vector2>();
		void Arc(Vector2 c, float a0) { for (int i = 0; i <= arc; i++) { float ang = a0 + i * MathF.PI / 2 / arc; pts.Add(c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r); } }
		void Line(Vector2 p, Vector2 q, int n) { for (int i = 1; i < n; i++) pts.Add(Vector2.Lerp(p, q, i / (float)n)); }
		Arc(new Vector2(a.X + r, a.Y + r), MathF.PI);
		Line(new Vector2(a.X + r, a.Y), new Vector2(b.X - r, a.Y), 10);
		Arc(new Vector2(b.X - r, a.Y + r), -MathF.PI / 2);
		Line(new Vector2(b.X, a.Y + r), new Vector2(b.X, b.Y - r), 14);
		Arc(new Vector2(b.X - r, b.Y - r), 0);
		Line(new Vector2(b.X - r, b.Y), new Vector2(a.X + r, b.Y), 10);
		Arc(new Vector2(a.X + r, b.Y - r), MathF.PI / 2);
		Line(new Vector2(a.X, b.Y - r), new Vector2(a.X, a.Y + r), 14);
		return pts;
	}
	private static Vector4 FrameCol(Card c, float u, Vector2 p, Vector2 a, float w, float h, double t)
	{
		float T = (float)t;
		switch (c.Vkr)
		{
			case "spark":
			{   // icy: white / light blue / deep blue bands drifting along
				float s = 0.5f + 0.5f * MathF.Sin(u * MathF.PI * 6 - T * 1.4f);
				return s < 0.5f ? CardArt.Mix(H("#3fa9e8"), H("#9fe6ff"), s * 2) : CardArt.Mix(H("#9fe6ff"), H("#f2fdff"), (s - 0.5f) * 2);
			}
			case "blaze":
			{   // hot at the bottom, glowing ember bands moving up
				float y = (p.Y - a.Y) / h, s = 0.5f + 0.5f * MathF.Sin(y * 9 + T * 2.6f + MathF.Sin(u * 20 + T * 3) * 0.6f);
				var hot = CardArt.Mix(H("#ff5a1f"), H("#ffb84d"), s);
				return CardArt.Mix(H("#5a1a0c"), hot, 0.45f + 0.55f * Math.Clamp(y * 1.2f, 0, 1) * (0.6f + 0.4f * s));
			}
			case "nova":
			{   // conic, spinning: own colour 1 → own colour 2 → sunset orange (with own colours: a mix of both instead – the orange looked red next to e.g. green)
				float q = ((u - T / 7f) % 1f + 1f) % 1f * 3f;
				Vector4 x = C1(c), y = C2(c), z = CardArt.Hex(c.Vkc1) != null ? CardArt.Mix(x, y, 0.5f) : H("#ff8a4d");
				return q < 1 ? CardArt.Mix(x, y, q) : q < 2 ? CardArt.Mix(y, z, q - 1) : CardArt.Mix(z, x, q - 2);
			}
			case "special": return CardArt.HueColor(u - T / 5f);
			case "dev":
			{   // own colours with a white light sweeping across
				var col = CardArt.Mix(C1(c), C2(c), 0.5f + 0.5f * MathF.Sin(u * MathF.PI * 4));
				float sweep = ((T / 4.5f) % 1f) * 3f - 1f, d = Math.Abs((p.X - a.X) / w + (p.Y - a.Y) / h * 0.3f - sweep);
				return CardArt.Mix(col, White, Math.Clamp(1 - d * 7, 0, 1) * 0.85f);
			}
		}
		return White;
	}
	public static void Frame(ImDrawListPtr dl, Card c, Vector2 a, Vector2 b, float r, float w, double t)
	{
		float h = b.Y - a.Y, th = Math.Max(2.5f, w * 0.034f);
		var pts = RoundRect(a + new Vector2(th / 2, th / 2), b - new Vector2(th / 2, th / 2), Math.Max(1, r - th / 2), 6);
		int n = pts.Count;
		// outer glow
		Vector4 glow = c.Vkr switch { "spark" => IceA, "blaze" => H("#ff6420"), "special" => CardArt.HueColor((float)t * 0.2f), _ => C1(c) };
		float gp = 0.75f + 0.25f * (float)Math.Sin(t * 2.2);
		dl.AddRect(a - new Vector2(2, 2), b + new Vector2(2, 2), U(glow, 0.22f * gp), r + 2, ImDrawFlags.None, 4);
		dl.AddRect(a - new Vector2(4, 4), b + new Vector2(4, 4), U(glow, 0.09f * gp), r + 4, ImDrawFlags.None, 4);
		for (int i = 0; i < n; i++)
		{
			Vector2 p = pts[i], q = pts[(i + 1) % n];
			var col = FrameCol(c, i / (float)n, (p + q) / 2, a, w, h, t);
			dl.AddLine(p, q, U(col, 1), th);
		}
		// fine light inner edge
		dl.AddRect(a + new Vector2(th, th), b - new Vector2(th, th), U(White, 0.18f), Math.Max(1, r - th), ImDrawFlags.None, 1);
	}

	// ---------- the moving effect over the card ----------
	private sealed class Crk { public List<Vector2> P = new(); public List<float> Cum = new(); public float L, Ph, Sp; }
	private sealed class Star { public float X, Y, R, F, Ph, Z, S; public Vector4 C; }
	private sealed class Part { public string K = ""; public float X, Y, Vx, Vy, S, Life, Age, Ph, Hue; public Vector4 C; }
	private sealed class St
	{
		public string K = ""; public double Last = -1; public Vector4 C1, C2;
		public List<Crk> Cr = new(); public List<Vector2> Tips = new();
		public List<Star> Stars = new(), Big = new(), Neb = new();
		public List<Vector2[]> Tri = new(); public List<(double at, float hue)> Fl = new();
		public float Shoot = 3, Glint = 2, Ph;
		public List<Part> P = new();
	}
	private static readonly Dictionary<string, St> States = new();
	private static readonly Random Rnd = new();
	private static float Rf() => (float)Rnd.NextDouble();

	// the same random sequence for a card every time (like vkrRnd on the website)
	private static Func<float> Seeded(string seed)
	{
		uint h = 2166136261;
		foreach (char ch in seed) h = (h ^ ch) * 16777619;
		return () =>
		{
			h += 0x6D2B79F5; uint x = h;
			x = (x ^ (x >> 15)) * (x | 1); x ^= x + (x ^ (x >> 7)) * (x | 61);
			return ((x ^ (x >> 14)) & 0xFFFFFFFF) / 4294967296f;
		};
	}
	private static void Crack(Func<float> R, float x, float y, float ang, float len, int depth, List<Crk> outl, float jit, List<Vector2>? tips)
	{
		int n = 6; float st = len / n; var c = new Crk(); c.P.Add(new Vector2(x, y));
		for (int i = 0; i < n; i++)
		{
			ang += (R() - 0.5f) * jit; x += MathF.Cos(ang * MathF.PI / 180) * st; y += MathF.Sin(ang * MathF.PI / 180) * st; c.P.Add(new Vector2(x, y));
			if (depth > 0 && R() < 0.35f) Crack(R, x, y, ang + (R() < 0.5f ? -1 : 1) * (28 + R() * 30), len * (0.35f + R() * 0.25f), depth - 1, outl, jit, tips);
		}
		c.Cum.Add(0); for (int i = 1; i < c.P.Count; i++) { c.L += Vector2.Distance(c.P[i], c.P[i - 1]); c.Cum.Add(c.L); }
		c.Ph = Rf() * 3; c.Sp = 0.35f + Rf() * 0.35f;
		outl.Add(c); tips?.Add(c.P[^1]);
	}
	private static Vector2 Along(Crk c, float f)
	{
		float d = f * c.L;
		for (int i = 1; i < c.P.Count; i++) if (d <= c.Cum[i]) { float k = (d - c.Cum[i - 1]) / Math.Max(1e-6f, c.Cum[i] - c.Cum[i - 1]); return Vector2.Lerp(c.P[i - 1], c.P[i], k); }
		return c.P[^1];
	}
	private static St Init(Card c)
	{
		var R = Seeded((c.Id != "" ? c.Id : c.Name) + c.Vkr);
		var S = new St { K = c.Vkr, C1 = C1(c), C2 = C2(c) };
		if (S.K == "spark")
		{
			foreach (var (x, y, a0) in new[] { (0f, 0f, 45f), (1f, 0f, 135f), (0f, 1.4f, -45f), (1f, 1.4f, -135f) }) Crack(R, x, y, a0 + (R() - 0.5f) * 24, 0.36f + R() * 0.16f, 2, S.Cr, 22, S.Tips);
			for (int i = 0; i < 4; i++) { bool l = i % 2 == 0; Crack(R, l ? 0 : 1, 0.2f + R(), (l ? 0 : 180) + (R() - 0.5f) * 50, 0.22f + R() * 0.16f, 1, S.Cr, 22, S.Tips); }
		}
		if (S.K == "blaze")
		{
			for (int i = 0; i < 5; i++) Crack(R, 0.08f + i * 0.21f + (R() - 0.5f) * 0.08f, 1.41f, -90 + (R() - 0.5f) * 46, 0.32f + R() * 0.2f, 1, S.Cr, 28, null);
			for (int i = 0; i < 4; i++) { bool l = i % 2 == 0; Crack(R, l ? -0.01f : 1.01f, 0.55f + R() * 0.8f, (l ? 0 : 180) + (R() - 0.5f) * 40, 0.18f + R() * 0.14f, 1, S.Cr, 28, null); }
		}
		if (S.K == "nova")
		{
			for (int i = 0; i < 70; i++) S.Stars.Add(new Star { X = R(), Y = R() * 1.4f, R = 0.3f + R() * R() * 1.4f, F = 0.6f + R() * 2.4f, Ph = R() * 7, Z = 0.2f + R() * 0.8f });
			for (int i = 0; i < 6; i++) S.Big.Add(new Star { X = 0.1f + R() * 0.8f, Y = 0.08f + R() * 1.24f, S = 0.6f + R() * 0.7f, F = 0.4f + R() * 0.6f, Ph = R() * 7, C = i % 2 == 1 ? S.C2 : S.C1 });
			for (int i = 0; i < 3; i++) S.Neb.Add(new Star { X = R(), Y = R() * 1.4f, R = 0.45f + R() * 0.3f, Ph = R() * 7, C = i == 1 ? S.C2 : S.C1 });
			S.Shoot = 2 + R() * 3;
		}
		if (S.K == "special")
		{
			int cols = 4, rows = 6; var g = new Vector2[rows + 1, cols + 1];
			for (int j = 0; j <= rows; j++) for (int i = 0; i <= cols; i++) g[j, i] = new Vector2(i / (float)cols + (i % cols != 0 ? (R() - 0.5f) * 0.12f : 0), j * 1.4f / rows + (j % rows != 0 ? (R() - 0.5f) * 0.12f : 0));
			for (int j = 0; j < rows; j++) for (int i = 0; i < cols; i++)
			{
				Vector2 a = g[j, i], b = g[j, i + 1], c2 = g[j + 1, i], d = g[j + 1, i + 1];
				if ((i + j) % 2 == 1) { S.Tri.Add(new[] { a, b, d }); S.Tri.Add(new[] { a, d, c2 }); } else { S.Tri.Add(new[] { a, b, c2 }); S.Tri.Add(new[] { b, d, c2 }); }
			}
			foreach (var _ in S.Tri) S.Fl.Add((-10, 0));
		}
		if (S.K == "dev") { S.Ph = R() * 10; S.Glint = 1 + R() * 2; }
		return S;
	}

	// a soft glowing dot (the website's glow sprite, built from rings)
	private static void Soft(ImDrawListPtr dl, Vector2 p, float rad, Vector4 col, float a)
	{
		if (rad < 0.5f || a <= 0.01f) return;
		dl.AddCircleFilled(p, rad, U(col, 0.07f * a), 16);
		dl.AddCircleFilled(p, rad * 0.72f, U(col, 0.13f * a), 16);
		dl.AddCircleFilled(p, rad * 0.48f, U(col, 0.24f * a), 14);
		dl.AddCircleFilled(p, rad * 0.26f, U(col, 0.45f * a), 12);
	}
	// a star with 4 light rays
	private static void Spike(ImDrawListPtr dl, Vector2 p, float len, float wd, Vector4 col, float a)
	{
		if (len < 0.5f || a <= 0.01f) return;
		Soft(dl, p, len * 0.55f, col, a);
		foreach (var d in new[] { new Vector2(1, 0), new Vector2(0, 1) })
		{
			dl.AddLine(p - d * len, p + d * len, U(col, 0.35f * a), wd);
			dl.AddLine(p - d * len * 0.55f, p + d * len * 0.55f, U(White, 0.85f * a), wd);
		}
		foreach (var d in new[] { new Vector2(1, 1), new Vector2(1, -1) }) dl.AddLine(p - d * len * 0.27f, p + d * len * 0.27f, U(col, 0.6f * a), wd * 0.7f);
		Soft(dl, p, len * 0.2f, White, a);
	}

	public static void Overlay(ImDrawListPtr dl, Card c, Vector2 a, float w, double t)
	{
		if (!On(c)) return;
		string key = (c.Id != "" ? c.Id : c.Name) + "|" + c.Vkr + "|" + c.Vkc1 + c.Vkc2;
		if (!States.TryGetValue(key, out var S)) { if (States.Count > 200) States.Clear(); States[key] = S = Init(c); }
		// one update per frame, even when the card is drawn twice (album + big view)
		float dt = S.Last < 0 || t == S.Last ? 0 : (float)Math.Clamp(t - S.Last, 0, 0.05);
		bool step = t != S.Last; S.Last = t;
		float h = w * CardArt.Ratio, k = w / 230f, T = (float)t;
		Vector2 P(float x, float y) => a + new Vector2(x * w, y * w);
		Vector2 b = a + new Vector2(w, h);
		void Add(Part p) { if (step && S.P.Count < 160) S.P.Add(p); }
		void Seg(Crk cr, int i, Vector4 col, float al, float wd) => dl.AddLine(P(cr.P[i - 1].X, cr.P[i - 1].Y), P(cr.P[i].X, cr.P[i].Y), U(col, al), Math.Max(0.6f, wd));

		if (S.K == "spark")
		{
			// frosted corners
			int ci = 0;
			foreach (var cp in new[] { a, new Vector2(b.X, a.Y), new Vector2(a.X, b.Y), b }) { Soft(dl, cp, w * 0.46f, IceB, 0.9f + 0.3f * MathF.Sin(T * 0.8f + ci)); ci++; }
			// cracks: glow + crisp core, fading inwards
			foreach (var cr in S.Cr) for (int i = 1; i < cr.P.Count; i++) { float f = 1 - (i - 1) / (float)(cr.P.Count - 1) * 0.75f; Seg(cr, i, IceA, 0.22f * f, 2.6f * k); Seg(cr, i, IceB, 0.6f * f, 0.8f * k); }
			// light pulses racing along
			foreach (var cr in S.Cr)
			{
				float f = (T * cr.Sp + cr.Ph) % 1.6f; if (f > 1) continue;
				Vector2? prev = null;
				for (int j = 0; j < 10; j++) { float ff = f - j * 0.02f; if (ff < 0) break; var q = Along(cr, ff); var pq = P(q.X, q.Y); if (prev != null) dl.AddLine(prev.Value, pq, U(j < 3 ? White : IceC, (1 - j / 10f) * 0.9f), Math.Max(0.6f, (1.6f - j * 0.12f) * k)); prev = pq; }
				var hq = Along(cr, f); Soft(dl, P(hq.X, hq.Y), 4.5f * k, IceB, 1);
			}
			// ice crystals at the tips
			for (int i = 0; i < S.Tips.Count; i += 3)
			{
				var q = P(S.Tips[i].X, S.Tips[i].Y); float al = 0.35f + 0.65f * Math.Max(0, MathF.Sin(T * 1.3f + i * 0.57f)), s = (3 + 2 * al) * k, rot = T * 0.3f + i;
				for (int m = 0; m < 3; m++)
				{
					float ang = rot + m * MathF.PI / 3; var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang)); var n = new Vector2(-d.Y, d.X);
					dl.AddLine(q - d * s, q + d * s, U(IceB, al), Math.Max(0.6f, 0.8f * k));
					foreach (float sg in new[] { 1f, -1f }) { var o = q + d * s * 0.55f * sg; dl.AddLine(o, o + (d * 0.25f * sg + n * 0.25f) * s, U(IceB, al), Math.Max(0.6f, 0.8f * k)); dl.AddLine(o, o + (d * 0.25f * sg - n * 0.25f) * s, U(IceB, al), Math.Max(0.6f, 0.8f * k)); }
				}
				Soft(dl, q, s * 1.6f, IceC, al);
			}
			// glitter flashes + cold mist at the bottom
			if (Rf() < dt * 3 && S.Cr.Count > 0) { var q = Along(S.Cr[Rnd.Next(S.Cr.Count)], Rf() * 0.6f); Add(new Part { K = "flash", X = q.X, Y = q.Y, Life = 0.5f }); }
			for (int i = 0; i < 3; i++) Soft(dl, new Vector2(a.X + ((T * 0.025f * (i + 1) + i * 0.37f) % 1.4f - 0.2f) * w, a.Y + h * (0.88f + 0.05f * MathF.Sin(T * 0.5f + i))), w * 0.4f, H("#bfefff"), 0.7f);
		}
		if (S.K == "blaze")
		{
			// heat from below
			float hb = 0.55f + 0.2f * MathF.Sin(T * 2.3f) + 0.1f * MathF.Sin(T * 5.1f);
			uint h0 = U(H("#ff3c14"), 0), h1 = U(H("#ff5a14"), 0.45f * hb);
			dl.AddRectFilledMultiColor(new Vector2(a.X, a.Y + h * 0.55f), b, h0, h0, h1, h1);
			// magma veins: hot at the edge, cooling inwards; a lava blob travelling in
			for (int ci = 0; ci < S.Cr.Count; ci++)
			{
				var cr = S.Cr[ci]; float pulse = 0.6f + 0.4f * MathF.Sin(T * 2 + ci * 1.3f);
				for (int i = 1; i < cr.P.Count; i++)
				{
					float f = MathF.Pow(1 - (i - 1) / (float)(cr.P.Count - 1), 1.3f);
					Seg(cr, i, H("#ff3214"), 0.3f * f * pulse, 7 * k * (0.5f + f * 0.7f));
					Seg(cr, i, H("#ff781e"), 0.9f * f * pulse, 2.4f * k * (0.4f + f * 0.8f));
					Seg(cr, i, H("#ffebaa"), 0.9f * f * pulse, 0.9f * k * (0.4f + f * 0.8f));
				}
				float pf = (T * cr.Sp * 0.8f + cr.Ph) % 1.3f;
				if (pf < 1) { var q = Along(cr, pf); Soft(dl, P(q.X, q.Y), 10 * k * (1 - pf * 0.6f), H("#ffd27a"), 1 - pf); }
			}
			// flames from the bottom edge (and low on the sides), embers rising
			float nf = dt * 60 * 2.6f;
			for (int i = 0; i < (int)Math.Ceiling(nf); i++)
			{
				if (Rf() > nf - i) break;
				float side = Rf(), px, py;
				if (side < 0.72f) { px = Rf(); py = 1.4f; } else { px = side < 0.86f ? 0 : 1; py = 1.05f + Rf() * 0.35f; }
				Add(new Part { K = "flame", X = px, Y = py, Vx = px == 0 ? 0.06f : px == 1 ? -0.06f : (Rf() - 0.5f) * 0.03f, Vy = -0.1f - Rf() * 0.12f, S = 0.032f + Rf() * 0.036f, Life = 0.4f + Rf() * 0.4f });
			}
			if (Rf() < dt * 6) Add(new Part { K = "ember", X = 0.1f + Rf() * 0.8f, Y = 1.38f, Vx = (Rf() - 0.5f) * 0.04f, Vy = -0.18f - Rf() * 0.16f, S = 0.006f + Rf() * 0.006f, Life = 1.6f + Rf() * 1.4f, Ph = Rf() * 6 });
		}
		if (S.K == "nova")
		{
			// nebula: a faint haze like on the website (there: 20 % on a screen layer) – ImGui paints it over the picture, so it stays very light
			for (int i = 0; i < S.Neb.Count; i++) { var n = S.Neb[i]; Soft(dl, P(n.X + 0.08f * MathF.Sin(T * 0.13f + n.Ph), n.Y + 0.08f * MathF.Cos(T * 0.11f + n.Ph)), n.R * w, n.C, 0.28f + 0.08f * MathF.Sin(T * 0.4f + i)); }
			foreach (var s in S.Stars)
			{
				float al = 0.25f + 0.75f * MathF.Pow(Math.Abs(MathF.Sin(T * s.F + s.Ph)), 3), rr = s.R * k * 1.4f;
				var p = P(s.X, s.Y);
				dl.AddCircleFilled(p, Math.Max(0.6f, rr), U(White, al), 8);
				if (rr > 1.2f) dl.AddCircleFilled(p, rr * 2.4f, U(White, al * 0.15f), 10);
			}
			foreach (var s in S.Big) { float al = 0.45f + 0.55f * MathF.Pow(Math.Max(0, MathF.Sin(T * s.F + s.Ph)), 2); Spike(dl, P(s.X, s.Y), (10 + 12 * al) * s.S * k, Math.Max(0.8f, 1.1f * k), s.C, al); }
			if (step) { S.Shoot -= dt; if (S.Shoot <= 0) { S.Shoot = 3.5f + Rf() * 4; Add(new Part { K = "shoot", X = 0.55f + Rf() * 0.5f, Y = Rf() * 0.6f, Life = 0.75f }); } }
		}
		if (S.K == "special")
		{
			// rainbow light waves gliding over the card
			for (int bnd = 0; bnd < 3; bnd++)
			{
				float bs = (0.3f + bnd * 0.42f) * w + MathF.Sin(T * 0.3f + bnd * 2) * w * 0.14f, amp = w * (0.09f + bnd * 0.03f), fq = 0.7f + bnd * 0.25f, sp = 0.6f + bnd * 0.2f;
				Vector2 prev = default;
				for (int i = 0; i <= 24; i++)
				{
					var q = new Vector2(a.X + i / 24f * w, a.Y + bs + MathF.Sin(i / 24f * fq * MathF.PI * 2 + T * sp) * amp);
					if (i > 0)
					{
						var col = CardArt.HueColor(i / 24f + T * 50 / 360f + bnd * 0.25f);
						dl.AddLine(prev, q, U(col, 0.06f), 40 * k); dl.AddLine(prev, q, U(col, 0.09f), 20 * k); dl.AddLine(prev, q, U(col, 0.14f), 7 * k);
					}
					prev = q;
				}
			}
			// crystal facets: fine edges, some flash up in a rainbow colour
			if (step && Rf() < dt * 4) S.Fl[Rnd.Next(S.Tri.Count)] = (t, Rf());
			for (int i = 0; i < S.Tri.Count; i++)
			{
				var tr = S.Tri[i]; Vector2 p0 = P(tr[0].X, tr[0].Y), p1 = P(tr[1].X, tr[1].Y), p2 = P(tr[2].X, tr[2].Y);
				float al = 1 - (float)(t - S.Fl[i].at) / 0.9f;
				if (al > 0)
				{
					var col = CardArt.Mix(CardArt.HueColor(S.Fl[i].hue), White, 0.3f);
					dl.AddTriangleFilled(p0, p1, p2, U(col, 0.22f * al));
					dl.AddTriangle(p0, p1, p2, U(CardArt.Mix(col, White, 0.4f), 0.8f * al), Math.Max(0.8f, k));
				}
				else dl.AddTriangle(p0, p1, p2, U(White, 0.1f), Math.Max(0.6f, 0.6f * k));
			}
			if (Rf() < dt * 2.2f) Add(new Part { K = "pspark", X = 0.08f + Rf() * 0.84f, Y = 0.08f + Rf() * 1.24f, Life = 0.9f, Hue = Rf() });
		}
		if (S.K == "dev")
		{
			// light rays from below, turning slowly
			Vector2 o = new(a.X + w / 2, a.Y + h * 1.08f); float rot = MathF.Sin(T * 0.15f) * 0.25f;
			for (int i = 0; i < 9; i++)
			{
				float ang = -MathF.PI / 2 + (i - 4) * 0.22f + rot, wd = 0.045f + 0.02f * MathF.Sin(T * 1.3f + i), al = 0.55f + 0.35f * MathF.Sin(T * 0.9f + i * 1.7f);
				Vector2 Dir(float an) => new(MathF.Cos(an), MathF.Sin(an));
				// near part brighter, far part fainter (no gradients in ImGui – two pieces)
				Vector2 m1 = o + Dir(ang - wd) * h * 0.55f, m2 = o + Dir(ang + wd) * h * 0.55f;
				dl.AddTriangleFilled(o, m1, m2, U(S.C1, 0.2f * al));
				dl.AddQuadFilled(m1, o + Dir(ang - wd) * h * 1.3f, o + Dir(ang + wd) * h * 1.3f, m2, U(S.C2, 0.06f * al));
			}
			// aurora curtains in the own colours
			foreach (var (col, yb, ph) in new[] { (S.C1, 0.2f, 0f), (S.C2, 0.34f, 2.1f) })
			{
				float step2 = Math.Max(2, 3f * k);
				for (float X = 0; X <= w; X += step2)
				{
					float u = X / w, y0 = h * (yb + 0.07f * MathF.Sin(u * 5 + T * 0.7f + ph + S.Ph) + 0.03f * MathF.Sin(u * 13 - T * 1.1f + ph)), hh = h * (0.22f + 0.08f * MathF.Sin(u * 7 + T * 0.9f + ph));
					float al = (0.24f + 0.2f * Math.Max(0, MathF.Sin(u * 9 + T * 1.6f + ph))) * 0.6f;
					Vector2 top = new(a.X + X, a.Y + y0 - hh), mid = new(a.X + X + step2, a.Y + y0 - hh * 0.25f), bot = new(a.X + X + step2, a.Y + y0 + hh * 0.06f);
					dl.AddRectFilledMultiColor(top, mid, U(col, 0), U(col, 0), U(col, al * 0.6f), U(col, al * 0.6f));
					dl.AddRectFilledMultiColor(new Vector2(top.X, mid.Y), bot, U(col, al * 0.6f), U(col, al * 0.6f), U(col, al), U(col, al));
				}
			}
			if (Rf() < dt * 5) Add(new Part { K = "mote", X = 0.05f + Rf() * 0.9f, Y = 1.4f, Vx = (Rf() - 0.5f) * 0.02f, Vy = -0.08f - Rf() * 0.1f, S = 0.008f + Rf() * 0.01f, Life = 2.5f + Rf() * 2, C = Rf() < 0.5f ? S.C1 : S.C2, Ph = Rf() * 6 });
			if (step) { S.Glint -= dt; if (S.Glint <= 0) { S.Glint = 2.5f + Rf() * 2; Add(new Part { K = "crown", Life = 0.8f }); } }
		}

		// particles
		if (step) { foreach (var q in S.P) q.Age += dt; S.P.RemoveAll(q => q.Age >= q.Life); }
		Vector4[] pal = { H("#fff3b8"), H("#ffc24a"), H("#ff7a1f"), H("#e0361a"), H("#5a2418") };
		foreach (var q in S.P)
		{
			float al = 1 - q.Age / q.Life;
			switch (q.K)
			{
				case "flame":
				{
					if (step) { q.Vy -= 0.25f * dt; q.X += q.Vx * dt; q.Y += q.Vy * dt; }
					float f = (1 - al) * (pal.Length - 1); int ci = Math.Min(pal.Length - 1, (int)f); bool smoke = ci == pal.Length - 1;
					float s = q.S * w * (0.5f + 0.8f * al) * (smoke ? 2.2f : 1.6f);
					Soft(dl, P(q.X, q.Y), s, pal[ci], (smoke ? 0.5f : 1.6f) * Math.Min(1, al * 2) * Math.Min(1, q.Age * 12));
					break;
				}
				case "ember":
				case "mote":
				{
					if (step) { q.X += (q.Vx + MathF.Sin((q.Age + q.Ph) * 3) * 0.02f) * dt; q.Y += q.Vy * dt; }
					float s = q.S * w * (q.K == "mote" ? 3 : 2.5f);
					var col = q.K == "mote" ? q.C : (q.Age % 0.4f < 0.2f ? H("#ffd060") : H("#ff9a2e"));
					var p = P(q.X, q.Y); float aa = Math.Min(1, al * 1.5f) * Math.Min(1, q.Age * 4);
					Soft(dl, p, s, col, aa * 1.4f); dl.AddCircleFilled(p, Math.Max(0.7f, s * 0.25f), U(col, aa), 8);
					break;
				}
				case "flash": { float e = MathF.Sin(al * MathF.PI); Spike(dl, P(q.X, q.Y), 9 * k * e, Math.Max(0.7f, 0.9f * k), H("#9fe6ff"), e); break; }
				case "pspark": { float e = MathF.Sin(al * MathF.PI); Spike(dl, P(q.X, q.Y), 11 * k * e, Math.Max(0.7f, k), CardArt.Mix(CardArt.HueColor(q.Hue), White, 0.25f), e); break; }
				case "crown": { float e = MathF.Sin(al * MathF.PI); Spike(dl, P(0.9f, 0.065f), 14 * k * e, Math.Max(0.8f, k), S.C1, e); break; }
				case "shoot":
				{
					float f = q.Age / q.Life; var p = P(q.X - f * 0.7f, q.Y + f * 0.45f); float L = 40 * k;
					for (int j = 0; j < 8; j++) { var p0 = p + new Vector2(L, -L * 0.64f) * (j / 8f); var p1 = p + new Vector2(L, -L * 0.64f) * ((j + 1) / 8f); dl.AddLine(p0, p1, U(White, al * (1 - j / 8f)), Math.Max(0.8f, 1.4f * k)); }
					Soft(dl, p, 5 * k, S.C1, 1.4f);
					break;
				}
			}
		}
	}
}
