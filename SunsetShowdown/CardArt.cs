using Dalamud.Bindings.ImGui;
using System.Globalization;
using System.Numerics;

namespace SunsetShowdown;

// Draws a trading card with ImGui (close to the card on venuekit.club: picture with position + zoom,
// rarity frame, theme colour, shine for special finishes, number, venue).
internal static class CardArt
{
	public static readonly Vector4 Ice = new(0.55f, 0.85f, 1f, 1f), Fire = new(1f, 0.6f, 0.25f, 1f), Muted = new(0.65f, 0.65f, 0.7f, 1f), Good = new(0.45f, 0.9f, 0.55f, 1f);
	public const float Ratio = 1.4f;

	public static readonly string[] Rarities = { "common", "uncommon", "rare", "epic", "legendary", "secret" };
	public static string RarityName(string r) => r switch
	{
		"uncommon" => "Uncommon", "rare" => "Rare", "epic" => "Epic", "legendary" => "Legendary", "secret" => "Secret rare", _ => "Common",
	};
	public static Vector4 RarityColor(string r) => r switch
	{
		"uncommon" => new(0.35f, 0.85f, 0.5f, 1f),
		"rare" => new(0.25f, 0.7f, 1f, 1f),
		"epic" => new(0.72f, 0.42f, 1f, 1f),
		"legendary" => new(1f, 0.78f, 0.25f, 1f),
		"secret" => new(1f, 0.45f, 0.75f, 1f),
		_ => new(0.62f, 0.64f, 0.68f, 1f),
	};
	public static string FinishName(string f) => f switch
	{
		"holo" => "Holo", "reverse" => "Reverse holo", "diamond" => "Diamond", "gold" => "Gold", "galaxy" => "Galaxy", "rainbow" => "Rainbow", "etched" => "Etched", _ => "Normal",
	};
	public static readonly Dictionary<string, (string name, Vector4 col)> Elements = new()
	{
		["sun"] = ("Sun", new(1f, 0.8f, 0.2f, 1f)),
		["nature"] = ("Nature", new(0.37f, 0.82f, 0.41f, 1f)),
		["fire"] = ("Fire", new(1f, 0.42f, 0.24f, 1f)),
		["moon"] = ("Moon", new(0.72f, 0.65f, 1f, 1f)),
		["water"] = ("Water", new(0.25f, 0.71f, 1f, 1f)),
		["electricity"] = ("Electricity", new(1f, 0.88f, 0.3f, 1f)),
		["anomaly"] = ("Anomaly", new(0.88f, 0.36f, 1f, 1f)),
	};
	public static readonly Dictionary<string, string> Archetypes = new()
	{
		["glass"] = "Glass Cannon", ["mage"] = "Mage", ["balanced"] = "Balanced", ["bruiser"] = "Bruiser", ["tank"] = "Tank",
	};

	public static Vector4? Hex(string s)
	{
		s = (s ?? "").Trim().TrimStart('#');
		if (s.Length == 3) s = string.Concat(s.Select(ch => new string(ch, 2)));
		if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return null;
		return new Vector4(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f, 1f);
	}
	private static Vector4 A(Vector4 c, float a) => new(c.X, c.Y, c.Z, c.W * a);
	private static uint U(Vector4 c) => ImGui.GetColorU32(c);
	private static Vector4 Mix(Vector4 a, Vector4 b, float t) => a + (b - a) * t;

	private static Vector4 ThemeBg(string theme, Venue v) => theme switch
	{
		"midnight" => new(0.06f, 0.07f, 0.2f, 1f),
		"sunset" => new(0.25f, 0.1f, 0.17f, 1f),
		"ocean" => new(0.05f, 0.16f, 0.24f, 1f),
		"forest" => new(0.06f, 0.17f, 0.1f, 1f),
		"royal" => new(0.17f, 0.09f, 0.26f, 1f),
		"crimson" => new(0.24f, 0.05f, 0.08f, 1f),
		"light" => new(0.9f, 0.9f, 0.93f, 1f),
		"venue" => Mix(Hex(v.Primary) ?? new(0.08f, 0.09f, 0.11f, 1f), new(0, 0, 0, 1), 0.55f),
		_ => new(0.08f, 0.09f, 0.11f, 1f),
	};

	public static Vector4 HueColor(float h, float a = 1f)
	{
		h = (h % 1f + 1f) % 1f * 6f;
		float x = 1f - Math.Abs(h % 2f - 1f);
		Vector3 c = h < 1 ? new(1, x, 0) : h < 2 ? new(x, 1, 0) : h < 3 ? new(0, 1, x) : h < 4 ? new(0, x, 1) : h < 5 ? new(x, 0, 1) : new(1, 0, x);
		return new Vector4(c.X, c.Y, c.Z, a);
	}
	private static Vector4 FinishTint(string f, float t) => f switch
	{
		"holo" => new(0.6f, 1f, 1f, 1f),
		"reverse" => new(1f, 0.7f, 0.95f, 1f),
		"diamond" => new(0.9f, 0.97f, 1f, 1f),
		"gold" => new(1f, 0.85f, 0.4f, 1f),
		"galaxy" => new(0.75f, 0.55f, 1f, 1f),
		"rainbow" => HueColor(t * 0.25f),
		"etched" => new(0.85f, 0.85f, 0.9f, 1f),
		_ => new(1, 1, 1, 1),
	};

	// ---------- text helpers (font size in pixels) ----------
	public static float TextW(string s, float size) => ImGui.CalcTextSize(s).X * size / Math.Max(1f, ImGui.GetFontSize());
	public static string Fit(string s, float size, float maxW)
	{
		if (TextW(s, size) <= maxW) return s;
		while (s.Length > 1 && TextW(s + "...", size) > maxW) s = s[..^1];
		return s.TrimEnd() + "...";
	}
	public static List<string> Wrap(string s, float size, float maxW, int maxLines)
	{
		var lines = new List<string>();
		foreach (string para in (s ?? "").Replace("\r", "").Split('\n'))
		{
			string cur = "";
			foreach (string w in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				string t = cur == "" ? w : cur + " " + w;
				if (TextW(t, size) <= maxW || cur == "") cur = t;
				else { lines.Add(cur); cur = w; }
				if (lines.Count >= maxLines) break;
			}
			if (lines.Count >= maxLines) break;
			if (cur != "") lines.Add(cur);
		}
		if (lines.Count > maxLines) lines.RemoveRange(maxLines, lines.Count - maxLines);
		if (lines.Count == maxLines) lines[^1] = Fit(lines[^1], size, maxW);
		return lines;
	}
	private static void Text(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string s, bool shadow = false)
	{
		if (string.IsNullOrEmpty(s)) return;
		if (shadow) dl.AddText(ImGui.GetFont(), size, p + new Vector2(1, 1), U(new Vector4(0, 0, 0, 0.75f * col.W)), s);
		dl.AddText(ImGui.GetFont(), size, p, U(col), s);
	}

	// the picture: covers the box, then moved (x / y in % of the box) and zoomed (z in %) like on the website
	private static void Picture(ImDrawListPtr dl, Textures tex, string src, CardPos pos, Vector2 a, Vector2 b, float rounding, ImDrawFlags corners)
	{
		var t = tex.Get(src);
		if (t == null)
		{
			Vector2 c = (a + b) / 2;
			Text(dl, c - new Vector2(TextW(tex.Failed(src) ? "x" : "...", 14) / 2, 7), 14, Muted, tex.Failed(src) ? "x" : "...");
			return;
		}
		float bw = b.X - a.X, bh = b.Y - a.Y, iw = Math.Max(1, t.Width), ih = Math.Max(1, t.Height);
		float s = Math.Max(bw / iw, bh / ih) * Math.Clamp(pos.Z, 50, 300) / 100f;
		Vector2 size = new(iw * s, ih * s);
		Vector2 center = (a + b) / 2 + new Vector2(pos.X / 100f * bw, pos.Y / 100f * bh);
		Vector2 r0 = center - size / 2, r1 = center + size / 2;
		// only the part inside the box – as UVs, so the corners can stay rounded
		Vector2 q0 = Vector2.Max(r0, a), q1 = Vector2.Min(r1, b);
		if (q1.X <= q0.X || q1.Y <= q0.Y) return;
		Vector2 uv0 = (q0 - r0) / size, uv1 = (q1 - r0) / size;
		bool full = q0 == a && q1 == b;
		dl.AddImageRounded(t.Handle, q0, q1, uv0, uv1, U(new Vector4(1, 1, 1, 1)), full ? rounding : 0, full ? corners : ImDrawFlags.None);
	}

	public sealed class Opts
	{
		public bool Stats;          // Sunset Showdown values
		public bool Hover;
		public bool Desc = true;
		public double Time;
	}

	// a whole card at a (top left), width w
	public static void Draw(ImDrawListPtr dl, Textures tex, Card c, Venue v, Vector2 a, float w, Opts o)
	{
		float h = w * Ratio, r = w * 0.06f, pad = w * 0.05f;
		Vector2 b = a + new Vector2(w, h);
		Vector4 rc = RarityColor(c.Rarity);
		if (o.Hover) dl.AddRect(a - new Vector2(3, 3), b + new Vector2(3, 3), U(A(rc, 0.45f)), r + 3, ImDrawFlags.None, 3);

		if (c.Locked)
		{
			dl.AddRectFilled(a, b, U(new Vector4(0.07f, 0.075f, 0.09f, 1f)), r);
			dl.AddRect(a, b, U(A(rc, 0.35f)), r, ImDrawFlags.None, Math.Max(1.5f, w * 0.018f));
			float qs = w * 0.42f;
			Text(dl, new Vector2(a.X + w / 2 - TextW("?", qs) / 2, a.Y + h * 0.3f), qs, A(rc, 0.5f), "?");
			string n = "#" + c.Number + " / " + c.Total;
			float ns = w * 0.085f;
			Text(dl, new Vector2(a.X + w / 2 - TextW(n, ns) / 2, a.Y + h * 0.68f), ns, Muted, n);
			if (c.Limit > 0) { string l = c.SoldOut ? "Sold out" : "Limited · " + c.Limit; Text(dl, new Vector2(a.X + w / 2 - TextW(l, ns) / 2, a.Y + pad), ns, Fire, l); }
			return;
		}

		Vector4 bg = ThemeBg(c.Theme, v);
		bool light = c.Theme == "light";
		Vector4 fg = light ? new Vector4(0.1f, 0.1f, 0.14f, 1f) : new Vector4(0.96f, 0.96f, 0.98f, 1f), fg2 = A(fg, 0.7f);
		dl.AddRectFilled(a, b, U(bg), r);
		dl.PushClipRect(a, b, true);

		float nameS = w * 0.095f, footS = w * 0.058f, footH = footS * 1.9f;
		if (c.Full)
		{
			Picture(dl, tex, c.Image, c.Pos, a, b, r, ImDrawFlags.RoundCornersAll);
			// dark fades at the top and bottom so the texts stay readable
			dl.AddRectFilledMultiColor(a, new Vector2(b.X, a.Y + h * 0.2f), U(new(0, 0, 0, 0.7f)), U(new(0, 0, 0, 0.7f)), U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0)));
			dl.AddRectFilledMultiColor(new Vector2(a.X, b.Y - h * 0.22f), b, U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0.8f)), U(new(0, 0, 0, 0.8f)));
			fg = new Vector4(0.97f, 0.97f, 1f, 1f); fg2 = A(fg, 0.75f);
		}
		// name + rarity gem
		float gem = w * 0.036f;
		Text(dl, new Vector2(a.X + pad, a.Y + pad * 0.8f), nameS, fg, Fit(c.Name, nameS, w - pad * 3 - gem * 2), c.Full);
		dl.AddCircleFilled(new Vector2(b.X - pad - gem, a.Y + pad * 0.8f + nameS / 2), gem, U(rc));
		dl.AddCircle(new Vector2(b.X - pad - gem, a.Y + pad * 0.8f + nameS / 2), gem, U(new Vector4(1, 1, 1, 0.6f)), 0, 1);

		float artTop = a.Y + pad + nameS * 1.35f, artBot = artTop + h * 0.5f;
		if (!c.Full)
		{
			Vector2 aa = new(a.X + pad, artTop), ab = new(b.X - pad, artBot);
			dl.AddRectFilled(aa, ab, U(new Vector4(0, 0, 0, 0.35f)), w * 0.03f);
			Picture(dl, tex, c.Image, c.Pos, aa, ab, w * 0.03f, ImDrawFlags.RoundCornersAll);
			dl.AddRect(aa, ab, U(A(rc, 0.7f)), w * 0.03f, ImDrawFlags.None, Math.Max(1f, w * 0.01f));
			// description
			if (o.Desc && w >= 120 && c.Desc != "")
			{
				float ds = w * 0.066f, y = artBot + pad * 0.7f;
				int maxL = Math.Max(1, (int)((b.Y - footH - pad * 0.5f - y) / (ds * 1.2f)));
				foreach (string line in Wrap(c.Desc, ds, w - pad * 2.4f, maxL)) { Text(dl, new Vector2(a.X + pad * 1.2f, y), ds, fg2, line); y += ds * 1.2f; }
			}
		}
		// Sunset Showdown values
		if (o.Stats && c.Sd != null && c.Sd.Atk > 0)
		{
			float ss = w * 0.075f, y0 = c.Full ? a.Y + pad + nameS * 1.4f : artTop + pad * 0.4f;
			if (Elements.TryGetValue(c.Sd.El, out var el))
			{
				string en = el.name;
				float ew = TextW(en, ss) + ss * 1.3f;
				Vector2 e0 = new(a.X + pad * 1.4f, y0), e1 = e0 + new Vector2(ew, ss * 1.35f);
				dl.AddRectFilled(e0, e1, U(new Vector4(0, 0, 0, 0.7f)), ss * 0.6f);
				dl.AddCircleFilled(e0 + new Vector2(ss * 0.6f, ss * 0.67f), ss * 0.32f, U(el.col));
				Text(dl, e0 + new Vector2(ss * 1.1f, ss * 0.15f), ss, el.col, en);
			}
			string st = "ATK " + c.Sd.Atk + "   HP " + c.Sd.Hp;
			float sw = TextW(st, ss) + ss;
			float yb = c.Full ? b.Y - footH - ss * 2.2f : artBot - ss * 1.6f - pad * 0.3f;
			Vector2 s0 = new(a.X + w / 2 - sw / 2, yb);
			dl.AddRectFilled(s0, s0 + new Vector2(sw, ss * 1.35f), U(new Vector4(0, 0, 0, 0.75f)), ss * 0.6f);
			Text(dl, s0 + new Vector2(ss * 0.5f, ss * 0.15f), ss, new Vector4(1, 1, 1, 1), st);
		}
		// foot: venue · rarity #n/total
		string no = RarityName(c.Rarity) + (c.Rarity == "secret" || c.Signed ? "" : " · #" + (c.Number > 0 ? c.Number.ToString() : "?") + (c.Total > 0 ? "/" + c.Total : ""));
		float nw = TextW(no, footS);
		Text(dl, new Vector2(b.X - pad - nw, b.Y - footH + footS * 0.35f), footS, A(rc, 1f), no, c.Full);
		Text(dl, new Vector2(a.X + pad, b.Y - footH + footS * 0.35f), footS, fg2, Fit(v.Name, footS, w - pad * 3 - nw), c.Full);

		// shine of special finishes
		if (c.Finish != "normal" && c.Finish != "fullart")
		{
			float per = 4.5f, ph = (float)(((o.Time + c.Number * 0.77) % per) / per);
			float bx = a.X - w * 0.6f + ph * w * 2.2f, bw2 = w * 0.22f;
			Vector4 tint = FinishTint(c.Finish, (float)o.Time + c.Number);
			uint t0 = U(A(tint, 0f)), t1 = U(A(tint, c.Finish == "diamond" || c.Finish == "etched" ? 0.28f : 0.38f));
			dl.AddRectFilledMultiColor(new Vector2(bx - bw2, a.Y), new Vector2(bx, b.Y), t0, t1, t1, t0);
			dl.AddRectFilledMultiColor(new Vector2(bx, a.Y), new Vector2(bx + bw2, b.Y), t1, t0, t0, t1);
		}
		dl.PopClipRect();

		// frame
		Vector4 frame = c.Finish == "gold" ? new Vector4(1f, 0.82f, 0.35f, 1f) : c.Finish == "rainbow" ? HueColor((float)o.Time * 0.2f) : rc;
		dl.AddRect(a, b, U(frame), r, ImDrawFlags.None, Math.Max(1.5f, w * 0.022f));
		if (c.Rarity == "legendary" || c.Rarity == "secret")
		{
			float p = 0.5f + 0.5f * (float)Math.Sin(o.Time * 2.4 + c.Number);
			dl.AddRect(a - new Vector2(1, 1), b + new Vector2(1, 1), U(A(frame, 0.25f + 0.3f * p)), r + 1, ImDrawFlags.None, 2);
		}

		// badges
		float bs = Math.Max(11f, w * 0.08f);
		if (c.Count > 1)
		{
			string cnt = "x" + c.Count;
			float cw = TextW(cnt, bs) + bs * 0.9f;
			Vector2 c0 = new(b.X - cw + w * 0.02f, a.Y - bs * 0.45f);
			dl.AddRectFilled(c0, c0 + new Vector2(cw, bs * 1.4f), U(new Vector4(0.1f, 0.1f, 0.14f, 0.95f)), bs * 0.7f);
			dl.AddRect(c0, c0 + new Vector2(cw, bs * 1.4f), U(Ice), bs * 0.7f, ImDrawFlags.None, 1);
			Text(dl, c0 + new Vector2(bs * 0.45f, bs * 0.2f), bs, Ice, cnt);
		}
		if (c.IsNew)
		{
			float nw2 = TextW("NEW", bs) + bs * 0.9f;
			Vector2 n0 = new(a.X - w * 0.02f, a.Y - bs * 0.45f);
			dl.AddRectFilled(n0, n0 + new Vector2(nw2, bs * 1.4f), U(Fire), bs * 0.7f);
			Text(dl, n0 + new Vector2(bs * 0.45f, bs * 0.2f), bs, new Vector4(0.1f, 0.05f, 0, 1), "NEW");
		}
		int sn = c.Serial > 0 ? c.Serial : c.Serials.Count > 0 ? c.Serials[0] : 0;
		string tag = c.Signed ? "Signed" : c.Limit > 0 ? (sn > 0 ? "#" + sn + "/" + c.Limit : "LIMITED " + c.Limit) : "";
		if (tag != "" && w >= 100)
		{
			float ts = w * 0.06f, tw = TextW(tag, ts) + ts;
			Vector2 t0p = new(b.X - pad - tw, (c.Full ? a.Y + pad + nameS * 1.4f : artTop + pad * 0.4f));
			dl.AddRectFilled(t0p, t0p + new Vector2(tw, ts * 1.4f), U(new Vector4(0, 0, 0, 0.75f)), ts * 0.5f);
			Text(dl, t0p + new Vector2(ts * 0.5f, ts * 0.2f), ts, c.Signed ? Fire : new Vector4(1f, 0.85f, 0.4f, 1f), tag);
		}
	}

	// the back of a card (booster pack opening)
	public static void Back(ImDrawListPtr dl, Textures tex, Venue v, string packColor, Vector2 a, float w, float squeeze, double time)
	{
		float h = w * Ratio, r = w * 0.06f;
		float cw = w * Math.Max(0.02f, squeeze);
		Vector2 a2 = new(a.X + (w - cw) / 2, a.Y), b2 = new(a2.X + cw, a.Y + h);
		Vector4 pc = Hex(packColor) ?? Hex(v.Primary) ?? Ice;
		dl.AddRectFilled(a2, b2, U(new Vector4(0.06f, 0.06f, 0.1f, 1f)), r);
		dl.PushClipRect(a2, b2, true);
		for (float x = -h; x < w; x += w * 0.14f)
			dl.AddLine(new Vector2(a2.X + x * squeeze, b2.Y), new Vector2(a2.X + (x + h * 0.7f) * squeeze, a2.Y), U(A(pc, 0.12f)), Math.Max(1f, w * 0.03f * squeeze));
		if (squeeze > 0.6f)
		{
			var logo = tex.Get(v.Logo);
			float ls = w * 0.45f * squeeze;
			Vector2 c = (a2 + b2) / 2;
			if (logo != null)
			{
				float lw = logo.Width >= logo.Height ? ls : ls * logo.Width / Math.Max(1, logo.Height), lh = logo.Height >= logo.Width ? ls : ls * logo.Height / Math.Max(1, logo.Width);
				dl.AddImage(logo.Handle, c - new Vector2(lw, lh) / 2, c + new Vector2(lw, lh) / 2);
			}
			else
			{
				float ts = w * 0.1f;
				string n = Fit(v.Name, ts, cw * 0.85f);
				Text(dl, c - new Vector2(TextW(n, ts) / 2, ts / 2), ts, pc, n);
			}
		}
		dl.PopClipRect();
		float p = 0.5f + 0.5f * (float)Math.Sin(time * 3);
		dl.AddRect(a2, b2, U(A(pc, 0.7f + 0.3f * p)), r, ImDrawFlags.None, Math.Max(1.5f, w * 0.025f));
	}

	// glow behind a freshly revealed rare card
	public static void Burst(ImDrawListPtr dl, Card c, Vector2 a, float w, float age)
	{
		if (age > 1.6f || Array.IndexOf(Rarities, c.Rarity) < 3) return;
		float h = w * Ratio, k = 1f - age / 1.6f;
		Vector4 rc = RarityColor(c.Rarity);
		Vector2 ctr = a + new Vector2(w / 2, h / 2);
		for (int i = 0; i < 4; i++)
		{
			float grow = (1 - k) * w * 0.35f + i * 6;
			dl.AddRect(a - new Vector2(grow, grow), a + new Vector2(w, h) + new Vector2(grow, grow), U(A(rc, k * (0.5f - i * 0.1f))), w * 0.08f + grow, ImDrawFlags.None, 3);
		}
		for (int i = 0; i < 12; i++)
		{
			double ang = i / 12.0 * Math.PI * 2 + age;
			float len = w * (0.6f + (1 - k) * 0.5f);
			dl.AddLine(ctr + new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang)) * w * 0.3f, ctr + new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang)) * len, U(A(rc, k * 0.35f)), 2);
		}
	}
}
