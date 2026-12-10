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
		["sun"] = ("Sun", Hex("#ff2d6f")!.Value),
		["nature"] = ("Nature", Hex("#8dff4f")!.Value),
		["fire"] = ("Fire", Hex("#ff2f2f")!.Value),
		["moon"] = ("Moon", Hex("#2f7bff")!.Value),
		["water"] = ("Water", Hex("#22e6ff")!.Value),
		["electricity"] = ("Electricity", Hex("#ffd23a")!.Value),
		["anomaly"] = ("Anomaly", Hex("#c34dff")!.Value),
		// cards from before the renaming
		["life"] = ("Nature", Hex("#8dff4f")!.Value), ["light"] = ("Fire", Hex("#ff2f2f")!.Value), ["wave"] = ("Water", Hex("#22e6ff")!.Value), ["earth"] = ("Electricity", Hex("#ffd23a")!.Value),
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
	internal static Vector4 A(Vector4 c, float a) => new(c.X, c.Y, c.Z, c.W * a);
	internal static uint U(Vector4 c) => ImGui.GetColorU32(c);
	internal static Vector4 Mix(Vector4 a, Vector4 b, float t) => a + (b - a) * t;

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
	internal static void Text(ImDrawListPtr dl, Vector2 p, float size, Vector4 col, string s, bool shadow = false)
	{
		if (string.IsNullOrEmpty(s)) return;
		if (shadow) dl.AddText(ImGui.GetFont(), size, p + new Vector2(1, 1), U(new Vector4(0, 0, 0, 0.75f * col.W)), s);
		dl.AddText(ImGui.GetFont(), size, p, U(col), s);
	}

	// the picture: covers the box, then moved (x / y in % of the box) and zoomed (z in %) like on the website
	internal static void Picture(ImDrawListPtr dl, Textures tex, string src, CardPos pos, Vector2 a, Vector2 b, float rounding, ImDrawFlags corners, Vector2? clipA = null, Vector2? clipB = null, bool quiet = false)
	{
		var t = tex.Get(src);
		if (t == null)
		{
			if (quiet) return;
			Vector2 c = (a + b) / 2;
			Text(dl, c - new Vector2(TextW(tex.Failed(src) ? "x" : "...", 14) / 2, 7), 14, Muted, tex.Failed(src) ? "x" : "...");
			return;
		}
		float bw = b.X - a.X, bh = b.Y - a.Y, iw = Math.Max(1, t.Width), ih = Math.Max(1, t.Height);
		float s = Math.Max(bw / iw, bh / ih) * Math.Clamp(pos.Z, 50, 300) / 100f;
		Vector2 size = new(iw * s, ih * s);
		Vector2 center = (a + b) / 2 + new Vector2(pos.X / 100f * bw, pos.Y / 100f * bh);
		Vector2 r0 = center - size / 2, r1 = center + size / 2;
		// only the part inside the box (or the clip box) – as UVs, so the corners can stay rounded
		Vector2 ca = clipA ?? a, cb = clipB ?? b;
		Vector2 q0 = Vector2.Max(r0, ca), q1 = Vector2.Min(r1, cb);
		if (q1.X <= q0.X || q1.Y <= q0.Y) return;
		Vector2 uv0 = (q0 - r0) / size, uv1 = (q1 - r0) / size;
		bool full = q0 == a && q1 == b;
		dl.AddImageRounded(t.Handle, q0, q1, uv0, uv1, U(new Vector4(1, 1, 1, 1)), full ? rounding : 0, full ? corners : ImDrawFlags.None);
	}

	// how far a wiggle card shows its 2nd picture (0 → 1): follows the mouse over the card (left = picture 1,
	// right = picture 2), otherwise it flips by itself now and then – like on the website
	public static float Wiggle(Card c, Vector2 a, float w, Opts o)
	{
		if (o.Hover)
		{
			float px = (ImGui.GetMousePos().X - a.X) / Math.Max(1, w);
			return Math.Clamp((px - 0.3f) / 0.4f, 0, 1);
		}
		double t = ((o.Time + (c.Number * 1.7) % 6) % 8) / 8;
		return (float)(t < 0.38 ? 0 : t < 0.5 ? (t - 0.38) / 0.12 : t < 0.88 ? 1 : 1 - (t - 0.88) / 0.12);
	}

	// the card picture with its extras: wiggle (2nd picture through fine stripes) or pop-out (cut-out picture over the frame)
	private static void Art(ImDrawListPtr dl, Textures tex, Card c, CardPos pos, Vector2 a, Vector2 b, float rounding, ImDrawFlags corners, Vector2 cardA, Vector2 cardB, float w, Opts o)
	{
		Picture(dl, tex, c.Image, pos, a, b, rounding, corners);
		Extra(dl, tex, c, pos, a, b, rounding, corners, cardA, cardB, w, o);
		Signature(dl, tex, c, a, b, o);
	}

	// signed cards: the signature in shiny gold over the lower part of the picture, slightly tilted (like on the website)
	private static void Signature(ImDrawListPtr dl, Textures tex, Card c, Vector2 a, Vector2 b, Opts o)
	{
		if (!c.Signed || !System.Text.RegularExpressions.Regex.IsMatch(c.Signature, "^/blob/[a-f0-9]{32}$")) return;
		var t = tex.GetShape(c.Signature);
		if (t == null) return;
		float bw = b.X - a.X, bh = b.Y - a.Y;
		Vector2 r0 = new(a.X + bw * 0.08f, b.Y - bh * 0.04f - bh * 0.42f), r1 = new(b.X - bw * 0.05f, b.Y - bh * 0.04f);
		float rw = r1.X - r0.X, rh = r1.Y - r0.Y, s = Math.Min(rw / Math.Max(1, t.Width), rh / Math.Max(1, t.Height));
		Vector2 half = new(t.Width * s / 2, t.Height * s / 2), ctr = (r0 + r1) / 2;
		double ang = -7 * Math.PI / 180;
		float cs = (float)Math.Cos(ang), sn = (float)Math.Sin(ang);
		Vector2 Rot(Vector2 d) => ctr + new Vector2(d.X * cs - d.Y * sn, d.X * sn + d.Y * cs);
		Vector2 p1 = Rot(new(-half.X, -half.Y)), p2 = Rot(new(half.X, -half.Y)), p3 = Rot(new(half.X, half.Y)), p4 = Rot(new(-half.X, half.Y));
		Vector2 sh = new(1, 1.5f);
		dl.AddImageQuad(t.Handle, p1 + sh, p2 + sh, p3 + sh, p4 + sh, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), U(new Vector4(0, 0, 0, 0.75f)));
		// gold that shimmers over time
		float k = 0.5f + 0.5f * (float)Math.Sin(o.Time * 1.3 + c.Number);
		Vector4 gold = Mix(Hex("#e0a531")!.Value, Hex("#fff3c4")!.Value, k);
		dl.AddImageQuad(t.Handle, p1, p2, p3, p4, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), U(gold));
	}

	private static void Extra(ImDrawListPtr dl, Textures tex, Card c, CardPos pos, Vector2 a, Vector2 b, float rounding, ImDrawFlags corners, Vector2 cardA, Vector2 cardB, float w, Opts o)
	{
		if (c.Image2 == "") return;
		if (c.Pop)
		{
			// same position + zoom as the picture, but only cut off at the card edge
			Picture(dl, tex, c.Image2, pos, a, b, 0, ImDrawFlags.None, cardA, cardB, true);
			return;
		}
		float k = Wiggle(c, cardA, w, o);
		if (k <= 0.02f) return;
		var p2 = c.Pos2 ?? pos;
		if (k >= 0.98f) { Picture(dl, tex, c.Image2, p2, a, b, rounding, corners, null, null, true); return; }
		float per = Math.Max(4f, w / 70f), vis = per * k;
		for (float x = a.X; x < b.X; x += per)
			Picture(dl, tex, c.Image2, p2, a, b, 0, ImDrawFlags.None, new Vector2(x, a.Y), new Vector2(Math.Min(b.X, x + vis), b.Y), true);
	}

	public sealed class Opts
	{
		public bool Stats;          // Sunset Showdown view (like on the website: element, ATK/HP, name, skill)
		public Dictionary<string, SkillInfo>? Skills;
		public int? Hp;             // current health in a match
		public bool Hover;
		public bool Desc = true;
		public bool Classic;        // the old card layout (else every card has the Showdown layout, like on the website)
		public double Time;
	}

	// a whole card at a (top left), width w
	public static void Draw(ImDrawListPtr dl, Textures tex, Card c, Venue v, Vector2 a, float w, Opts o)
	{
		float h = w * Ratio, r = w * 0.06f, pad = w * 0.05f;
		Vector2 b = a + new Vector2(w, h);
		Vector4 rc = RarityColor(c.Rarity);
		if (o.Hover) dl.AddRect(a - new Vector2(3, 3), b + new Vector2(3, 3), U(A(rc, 0.45f)), r + 3, ImDrawFlags.None, 3);

		if (!c.Locked && !o.Classic) { DrawSd(dl, tex, c, v, a, w, o, !(o.Stats && c.Sd != null && c.Sd.Atk > 0 && !c.Effect)); return; }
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
			Art(dl, tex, c, c.Pos, a, b, r, ImDrawFlags.RoundCornersAll, a, b, w, o);
			// dark fades at the top and bottom so the texts stay readable
			dl.AddRectFilledMultiColor(a, new Vector2(b.X, a.Y + h * 0.2f), U(new(0, 0, 0, 0.7f)), U(new(0, 0, 0, 0.7f)), U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0)));
			dl.AddRectFilledMultiColor(new Vector2(a.X, b.Y - h * 0.22f), b, U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0)), U(new(0, 0, 0, 0.8f)), U(new(0, 0, 0, 0.8f)));
			fg = new Vector4(0.97f, 0.97f, 1f, 1f); fg2 = A(fg, 0.75f);
		}
		// name + rarity gem
		float gem = w * 0.036f;
		bool vk = VkRank.On(c);
		Text(dl, new Vector2(a.X + pad, a.Y + pad * 0.8f), nameS, (vk ? VkRank.NameColor(c, o.Time) : null) ?? fg, Fit(c.Name, nameS, w - pad * 3 - gem * 2), c.Full || vk);
		if (vk) rc = VkRank.LabelColor(c, o.Time);
		dl.AddCircleFilled(new Vector2(b.X - pad - gem, a.Y + pad * 0.8f + nameS / 2), gem, U(rc));
		dl.AddCircle(new Vector2(b.X - pad - gem, a.Y + pad * 0.8f + nameS / 2), gem, U(new Vector4(1, 1, 1, 0.6f)), 0, 1);

		float artTop = a.Y + pad + nameS * 1.35f, artBot = artTop + h * 0.5f;
		if (!c.Full)
		{
			Vector2 aa = new(a.X + pad, artTop), ab = new(b.X - pad, artBot);
			dl.AddRectFilled(aa, ab, U(new Vector4(0, 0, 0, 0.35f)), w * 0.03f);
			if (c.Win && c.Image2 == "") { Picture(dl, tex, c.Image, c.Pos, a, new Vector2(b.X, a.Y + (b.Y - a.Y) * 0.66f), 0, ImDrawFlags.None, aa, ab); Signature(dl, tex, c, aa, ab, o); }   // the Showdown picture through the window
			else Art(dl, tex, c, c.Pos, aa, ab, w * 0.03f, ImDrawFlags.RoundCornersAll, a, b, w, o);
			dl.AddRect(aa, ab, U(A(rc, 0.7f)), w * 0.03f, ImDrawFlags.None, Math.Max(1f, w * 0.01f));
			// description
			if (o.Desc && w >= 120 && c.Desc != "")
			{
				float ds = w * 0.066f, y = artBot + pad * 0.7f;
				int maxL = Math.Max(1, (int)((b.Y - footH - pad * 0.5f - y) / (ds * 1.2f)));
				foreach (string line in Wrap(PlainDesc(c.Desc), ds, w - pad * 2.4f, maxL)) { Text(dl, new Vector2(a.X + pad * 1.2f, y), ds, fg2, line); y += ds * 1.2f; }
			}
		}
		// foot: venue · rarity #n/total
		string no = (vk ? VkRank.Label(c) : RarityName(c.Rarity)) + (c.Rarity == "secret" || c.Signed ? "" : " · #" + (c.Number > 0 ? c.Number.ToString() : "?") + (c.Total > 0 ? "/" + c.Total : ""));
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
		if (vk) VkRank.Overlay(dl, c, a, w, o.Time);   // rank effect of an official Venuekit card
		dl.PopClipRect();

		// frame
		if (vk) VkRank.Frame(dl, c, a, b, r, w, o.Time);
		else {
		Vector4 frame = c.Finish == "gold" ? new Vector4(1f, 0.82f, 0.35f, 1f) : c.Finish == "rainbow" ? HueColor((float)o.Time * 0.2f) : rc;
		dl.AddRect(a, b, U(frame), r, ImDrawFlags.None, Math.Max(1.5f, w * 0.022f));
		if (c.Rarity == "legendary" || c.Rarity == "secret")
		{
			float p = 0.5f + 0.5f * (float)Math.Sin(o.Time * 2.4 + c.Number);
			dl.AddRect(a - new Vector2(1, 1), b + new Vector2(1, 1), U(A(frame, 0.25f + 0.3f * p)), r + 1, ImDrawFlags.None, 2);
		}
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

	private static readonly Dictionary<string, string> Kinds = new() { ["passive"] = "PASSIVE", ["active"] = "ONCE PER ROUND", ["reactive"] = "REACTIVE" };

	// the Sunset Showdown view of a player card (gs/CardRender.html vkSdCardHtml): picture fills the card,
	// element + archetype top left, ATK | HP top right, big name + title, skill box, venue + rarity in the footer
	// card text: [word](https://link) shows just the word (links are clickable on the website)
	private static string PlainDesc(string t) => System.Text.RegularExpressions.Regex.Replace(t ?? "", @"\[([^\]\[]{1,40})\]\((https://[^\s()<>""]{3,200})\)", "$1");

	// a card that only has a position for the old layout: the same visible part of the picture in the Showdown picture box
	// (boxes in card widths: old layout x .05 y .178 w .9 h .7 · Showdown x 0 y 0 w 1 h .924)
	private static CardPos ConvPos(Textures tex, Card c)
	{
		var t = tex.Get(c.Image);
		if (t == null) return c.Pos;
		float ar = Math.Max(1, t.Width) / (float)Math.Max(1, t.Height);
		float nx = 0.05f, ny = 0.178f, nw = 0.9f, nh = 0.7f, sw = 1f, sh = 0.924f;
		float Cov(float W, float H) => ar > W / H ? H * ar : W;
		float pz = Math.Clamp(c.Pos.Z, 50, 300) / 100f;
		float z = Math.Max(1f, pz * Cov(nw, nh) / Cov(sw, sh));
		float dw = Cov(sw, sh) * z, dh = dw / ar;
		float cx = nx + nw / 2 + c.Pos.X / 100f * nw, cy = ny + nh / 2 + c.Pos.Y / 100f * nh;
		float mx = Math.Max(0, (dw - sw) / 2), my = Math.Max(0, (dh - sh) / 2);
		float ox = Math.Clamp(cx - sw / 2, -mx, mx), oy = Math.Clamp(cy - sh / 2, -my, my);
		return new CardPos { X = ox / sw * 100f, Y = oy / sh * 100f, Z = z * 100f };
	}

	// uni = the normal view of every card: same layout, Clash numbers instead of ATK / HP, the short text instead of the skill
	private static void DrawSd(ImDrawListPtr dl, Textures tex, Card c, Venue v, Vector2 a, float w, Opts o, bool uni = false)
	{
		float h = w * Ratio, r = w * 0.06f;
		Vector2 b = a + new Vector2(w, h);
		var sd = c.Sd ?? new SdStats();
		bool hasEl = c.Sd != null && c.Sd.El != "";
		var (elName, ec) = Elements.TryGetValue(sd.El, out var e) ? e : Elements["anomaly"];
		Vector4 rc = RarityColor(c.Rarity), white = new(1, 1, 1, 1), bgc = new(0.024f, 0.031f, 0.047f, 1f);
		if (uni && !hasEl) ec = rc;
		bool fa = c.Full;
		if (o.Hover) dl.AddRect(a - new Vector2(3, 3), b + new Vector2(3, 3), U(A(ec, 0.5f)), r + 3, ImDrawFlags.None, 3);
		dl.AddRectFilled(a, b, U(ThemeBg(c.Theme, v) * new Vector4(0.6f, 0.6f, 0.6f, 1f) + new Vector4(0, 0, 0, 0.4f)), r);
		dl.PushClipRect(a, b, true);
		var pos = c.SdPos ?? c.Pos;
		if (uni && !fa && !c.Win && c.SdPos == null) pos = ConvPos(tex, c);
		if (fa)
		{
			Art(dl, tex, c, pos, a, b, r, ImDrawFlags.RoundCornersAll, a, b, w, o);
			Fade(dl, a, b, 0f, 0.18f, A(bgc, 0.65f), A(bgc, 0f));
			Fade(dl, a, b, 0.6f, 1f, A(bgc, 0f), A(bgc, 0.8f));
		}
		else
		{
			Vector2 ab = new(b.X, a.Y + h * 0.66f);
			Art(dl, tex, c, pos, a, ab, r, ImDrawFlags.RoundCornersTop, a, b, w, o);
			Fade(dl, a, b, 0f, 0.66f * 0.28f, A(bgc, 0.7f), A(bgc, 0f));
			// the picture fades into the card below
			Vector4 under = ThemeBg(c.Theme, v) * new Vector4(0.6f, 0.6f, 0.6f, 1f) + new Vector4(0, 0, 0, 0.4f);
			Fade(dl, a, b, 0.66f * 0.62f, 0.66f, A(under, 0f), under);
		}
		float pad = w * 0.035f;
		// ---- top left: element orb + name + archetype (normal view: only the orb)
		if (uni)
		{
			if (hasEl)
			{
				float orb = w * 0.11f; Vector2 oc = a + new Vector2(pad + orb / 2 + w * 0.01f, pad + orb / 2 + w * 0.01f);
				dl.AddCircleFilled(oc, orb / 2 + w * 0.02f, U(A(ec, 0.18f)));
				dl.AddCircleFilled(oc, orb / 2, U(Mix(new Vector4(0.043f, 0.059f, 0.09f, 1f), ec, 0.4f)));
				dl.AddCircle(oc, orb / 2, U(ec), 0, Math.Max(1f, w * 0.008f));
				dl.AddCircleFilled(oc, orb * 0.16f, U(ec));
			}
		}
		else
		{
			float orb = w * 0.11f, es = w * 0.042f, ars = w * 0.036f;
			string en = elName.ToUpperInvariant(), an = Archetypes.TryGetValue(sd.Arch, out var arn) ? arn : "";
			float tw = Math.Max(TextW(en, es), an != "" ? TextW(an, ars) : 0);
			float maxW = w * 0.56f;
			Vector2 p0 = a + new Vector2(pad, pad), p1 = p0 + new Vector2(Math.Min(maxW, orb + w * 0.075f + tw), orb + w * 0.02f);
			dl.AddRectFilled(p0, p1, U(new Vector4(0.024f, 0.035f, 0.063f, 0.75f)), (p1.Y - p0.Y) / 2);
			dl.AddRect(p0, p1, U(A(ec, 0.6f)), (p1.Y - p0.Y) / 2, ImDrawFlags.None, 1);
			Vector2 oc = p0 + new Vector2(w * 0.01f + orb / 2, (p1.Y - p0.Y) / 2);
			dl.AddCircleFilled(oc, orb / 2 + w * 0.02f, U(A(ec, 0.18f)));
			dl.AddCircleFilled(oc, orb / 2, U(Mix(new Vector4(0.043f, 0.059f, 0.09f, 1f), ec, 0.4f)));
			dl.AddCircle(oc, orb / 2, U(ec), 0, Math.Max(1f, w * 0.008f));
			dl.AddCircleFilled(oc, orb * 0.16f, U(ec));
			float tx = oc.X + orb / 2 + w * 0.02f, room = p1.X - tx - w * 0.015f;
			if (an != "")
			{
				Text(dl, new Vector2(tx, oc.Y - es * 1.0f), es, white, Fit(en, es, room));
				Text(dl, new Vector2(tx, oc.Y + es * 0.05f), ars, new Vector4(0.95f, 0.96f, 0.98f, 0.82f), Fit(an, ars, room));
			}
			else Text(dl, new Vector2(tx, oc.Y - es / 2), es, white, Fit(en, es, room));
		}
		// ---- top right: Clash numbers (normal view) or ATK | HP
		if (uni)
		{
			if (c.V != null && o.Desc && o.Hover)   // only on mouse-over, so the picture stays free
			{
				float vb = w * 0.24f, ns2 = w * 0.07f;
				Vector2 p0 = new(b.X - pad - vb, a.Y + pad), p1 = p0 + new Vector2(vb, vb), m = (p0 + p1) / 2;
				dl.AddRectFilled(p0, p1, U(new Vector4(0.024f, 0.035f, 0.063f, 0.78f)), w * 0.035f);
				dl.AddRect(p0, p1, U(new Vector4(1, 1, 1, 0.25f)), w * 0.035f, ImDrawFlags.None, 1);
				string N(int i) => c.V[i] >= 10 ? "A" : c.V[i].ToString();
				var spots = new[] { new Vector2(0, -0.3f), new Vector2(0.3f, 0), new Vector2(0, 0.3f), new Vector2(-0.3f, 0) };
				for (int i = 0; i < 4; i++) { string t = N(i); Text(dl, m + spots[i] * vb - new Vector2(TextW(t, ns2) / 2, ns2 / 2), ns2, white, t, true); }
			}
		}
		else
		{
			float ls = w * 0.028f, ns = w * 0.064f;
			string atk = sd.Atk.ToString(), hp = (o.Hp != null ? Math.Max(0, o.Hp.Value) : sd.Hp).ToString();
			float c1 = Math.Max(TextW(atk, ns), TextW("ATK", ls)) + w * 0.036f, c2 = Math.Max(TextW(hp, ns), TextW("HP", ls)) + w * 0.036f;
			float bw = c1 + c2 + w * 0.024f, bh = ls * 1.25f + ns + w * 0.03f;
			Vector2 p0 = new(b.X - pad - bw, a.Y + pad), p1 = p0 + new Vector2(bw, bh);
			dl.AddRectFilled(p0, p1, U(new Vector4(0.024f, 0.035f, 0.063f, 0.78f)), w * 0.035f);
			dl.AddRect(p0, p1, U(A(ec, 0.6f)), w * 0.035f, ImDrawFlags.None, 1);
			Vector4 lc = Mix(ec, white, 0.3f);
			float x1 = p0.X + w * 0.012f, y = p0.Y + w * 0.012f;
			Text(dl, new Vector2(x1 + c1 / 2 - TextW("ATK", ls) / 2, y), ls, lc, "ATK");
			Text(dl, new Vector2(x1 + c1 / 2 - TextW(atk, ns) / 2, y + ls * 1.2f), ns, white, atk);
			dl.AddLine(new Vector2(x1 + c1, y), new Vector2(x1 + c1, p1.Y - w * 0.012f), U(new Vector4(1, 1, 1, 0.22f)), 1);
			Text(dl, new Vector2(x1 + c1 + c2 / 2 - TextW("HP", ls) / 2, y), ls, lc, "HP");
			Text(dl, new Vector2(x1 + c1 + c2 / 2 - TextW(hp, ns) / 2, y + ls * 1.2f), ns, white, hp);
			if (o.Hp != null && sd.Hp > 0)
			{
				float k = Math.Clamp((float)o.Hp.Value / sd.Hp, 0, 1);
				Vector2 h0 = new(p0.X + w * 0.03f, p1.Y + w * 0.006f), h1 = new(p1.X - w * 0.03f, h0.Y + w * 0.016f);
				dl.AddRectFilled(h0, h1, U(new Vector4(0, 0, 0, 0.6f)), 9);
				if (k > 0) dl.AddRectFilled(h0, new Vector2(h0.X + (h1.X - h0.X) * k, h1.Y), U(k > 0.5f ? new Vector4(0.31f, 0.88f, 0.43f, 1) : k > 0.25f ? new Vector4(1f, 0.82f, 0.23f, 1) : new Vector4(1f, 0.3f, 0.43f, 1)), 9);
			}
		}
		// ---- bottom part (from the foot upwards): foot, skill box, name + title
		float fs = w * 0.05f, footH = fs * 1.6f + (c.Gposer != "" ? fs * 1.1f : 0);
		float yb = b.Y - footH - w * 0.055f;
		SkillInfo? sk = null;
		if (o.Skills != null && sd.Sk != "") o.Skills.TryGetValue(sd.Sk, out sk);
		bool showSk = !uni && sk != null && (!fa || o.Hover) && w >= 110;
		// normal view: the short text in a box like the skill (full art: on mouse-over)
		if (uni && o.Desc && c.Desc != "" && (!fa || o.Hover) && w >= 140)
		{
			float ts = w * 0.036f, mx = w * 0.045f, inner = w - mx * 2 - w * 0.07f;
			var lines = Wrap(PlainDesc(c.Desc), ts, inner, 4);
			float bh = w * 0.04f + lines.Count * ts * 1.3f;
			Vector2 s0 = new(a.X + mx, yb - bh), s1 = new(b.X - mx, yb);
			dl.AddRectFilled(s0, s1, U(new Vector4(0.024f, 0.035f, 0.063f, 0.82f)), w * 0.035f);
			dl.AddRect(s0, s1, U(A(ec, 0.55f)), w * 0.035f, ImDrawFlags.None, 1);
			float y = s0.Y + w * 0.02f;
			foreach (var l in lines) { Text(dl, new Vector2((s0.X + s1.X) / 2 - TextW(l, ts) / 2, y), ts, new Vector4(0.95f, 0.96f, 0.98f, 0.85f), l); y += ts * 1.3f; }
			yb = s0.Y - w * 0.025f;
		}
		if (showSk)
		{
			float sn = w * 0.052f, ks = w * 0.032f, ts = w * 0.036f, mx = w * 0.045f, inner = w - mx * 2 - w * 0.07f;
			string kind = Kinds.TryGetValue(sk!.Kind, out var kn) ? kn : sk.Kind.ToUpperInvariant();
			string text = System.Text.RegularExpressions.Regex.Replace(sk.Text, @"^(Once per round|Every round):\s*", "");
			var lines = w >= 160 ? Wrap(text, ts, inner, w >= 260 ? 5 : 3) : new List<string>();
			float bh = w * 0.022f + sn * 1.15f + ks * 1.3f + lines.Count * ts * 1.3f + w * 0.026f;
			Vector2 s0 = new(a.X + mx, yb - bh), s1 = new(b.X - mx, yb);
			dl.AddRectFilled(s0, s1, U(new Vector4(0.024f, 0.035f, 0.063f, 0.82f)), w * 0.035f);
			dl.AddRect(s0, s1, U(A(ec, 0.55f)), w * 0.035f, ImDrawFlags.None, 1);
			float y = s0.Y + w * 0.022f;
			string nm = Fit(sk.Name, sn, inner);
			Text(dl, new Vector2((s0.X + s1.X) / 2 - TextW(nm, sn) / 2, y), sn, white, nm); y += sn * 1.15f;
			Text(dl, new Vector2((s0.X + s1.X) / 2 - TextW(kind, ks) / 2, y), ks, new Vector4(1, 1, 1, 0.65f), kind); y += ks * 1.3f;
			foreach (var l in lines) { Text(dl, new Vector2((s0.X + s1.X) / 2 - TextW(l, ts) / 2, y), ts, new Vector4(0.95f, 0.96f, 0.98f, 0.85f), l); y += ts * 1.3f; }
			yb = s0.Y - w * 0.025f;
		}
		{
			float ts = w * 0.045f;
			if (c.SdTitle != "")
			{
				string t = Fit(c.SdTitle, ts, w * 0.92f);
				Text(dl, new Vector2(a.X + w / 2 - TextW(t, ts) / 2, yb - ts * 1.1f), ts, new Vector4(0.95f, 0.96f, 0.98f, 0.9f), t, true);
				yb -= ts * 1.15f;
			}
			float ns = w * 0.1f, nw = TextW(c.Name, ns);
			if (nw > w * 0.92f) { ns *= w * 0.92f / nw; nw = TextW(c.Name, ns); }
			Vector2 np = new(a.X + w / 2 - nw / 2, yb - ns * 1.1f);
			// glow in the element colour, then the name
			for (int i = 0; i < 4; i++)
			{
				var d = new Vector2(i % 2 == 0 ? -1 : 1, i < 2 ? -1 : 1) * Math.Max(1f, w * 0.006f);
				dl.AddText(ImGui.GetFont(), ns, np + d, U(A(ec, 0.45f)), c.Name);
			}
			dl.AddText(ImGui.GetFont(), ns, np + new Vector2(0, Math.Max(1f, w * 0.008f)), U(new Vector4(0, 0, 0, 0.8f)), c.Name);
			Vector4 nc = (VkRank.On(c) ? VkRank.NameColor(c, o.Time) : null) ?? (c.Rarity == "secret" ? HueColor((float)o.Time * 0.15f) : white);
			dl.AddText(ImGui.GetFont(), ns, np, U(nc), c.Name);
		}
		// ---- foot
		{
			float y = b.Y - footH - w * 0.04f;
			string no = (VkRank.On(c) ? VkRank.Label(c) : RarityName(c.Rarity)).ToUpperInvariant() + (c.Rarity == "secret" || c.Signed ? "" : " · #" + (c.Number > 0 ? c.Number.ToString() : "?") + (c.Total > 0 ? "/" + c.Total : ""));
			float nw = TextW(no, fs);
			Text(dl, new Vector2(b.X - pad - nw, y + fs * 0.3f), fs, VkRank.On(c) ? VkRank.LabelColor(c, o.Time) : rc, no, true);
			float lx = a.X + pad;
			var logo = tex.Get(v.Logo);
			if (logo != null)
			{
				float ls = fs * 1.5f;
				dl.AddImage(logo.Handle, new Vector2(lx, y + fs * 0.05f), new Vector2(lx + ls, y + fs * 0.05f + ls));
				lx += ls + w * 0.015f;
			}
			Text(dl, new Vector2(lx, y + fs * 0.3f), fs, new Vector4(0.95f, 0.96f, 0.98f, 0.75f), Fit(v.Name, fs, b.X - pad - nw - lx - w * 0.02f), true);
			if (c.Gposer != "")
			{
				float gs = fs * 0.8f;
				string gp = Fit(c.Gposer, gs, w * 0.5f);
				Text(dl, new Vector2(b.X - pad - TextW(gp, gs), y + fs * 1.55f), gs, new Vector4(0.95f, 0.96f, 0.98f, 0.6f), gp, true);
			}
		}
		// shine of special finishes
		if (c.Finish != "normal" && c.Finish != "fullart")
		{
			float per = 4.5f, ph = (float)(((o.Time + c.Number * 0.77) % per) / per);
			float bx = a.X - w * 0.6f + ph * w * 2.2f, bw2 = w * 0.22f;
			Vector4 tint = FinishTint(c.Finish, (float)o.Time + c.Number);
			uint t0 = U(A(tint, 0f)), t1 = U(A(tint, 0.3f));
			dl.AddRectFilledMultiColor(new Vector2(bx - bw2, a.Y), new Vector2(bx, b.Y), t0, t1, t1, t0);
			dl.AddRectFilledMultiColor(new Vector2(bx, a.Y), new Vector2(bx + bw2, b.Y), t1, t0, t0, t1);
		}
		if (VkRank.On(c)) VkRank.Overlay(dl, c, a, w, o.Time);   // rank effect of an official Venuekit card
		dl.PopClipRect();
		// frame: rarity outside (rank frame for Venuekit cards), element line + glow inside
		if (VkRank.On(c)) VkRank.Frame(dl, c, a, b, r, w, o.Time);
		else dl.AddRect(a, b, U(c.Finish == "gold" ? new Vector4(1f, 0.82f, 0.35f, 1f) : Mix(rc, new Vector4(0.75f, 0.78f, 0.82f, 1f), c.Rarity == "common" ? 0.6f : 0f)), r, ImDrawFlags.None, Math.Max(2f, w * 0.03f));
		float ins = Math.Max(2f, w * 0.03f);
		dl.AddRect(a + new Vector2(ins, ins), b - new Vector2(ins, ins), U(ec), r - ins * 0.6f, ImDrawFlags.None, Math.Max(1f, w * 0.012f));
		dl.AddRect(a + new Vector2(ins * 1.8f, ins * 1.8f), b - new Vector2(ins * 1.8f, ins * 1.8f), U(A(ec, 0.25f)), r - ins, ImDrawFlags.None, Math.Max(1f, w * 0.02f));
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
	}

	// a vertical fade between two heights (fractions of the card)
	private static void Fade(ImDrawListPtr dl, Vector2 a, Vector2 b, float f0, float f1, Vector4 c0, Vector4 c1)
	{
		float h = b.Y - a.Y;
		uint u0 = U(c0), u1 = U(c1);
		dl.AddRectFilledMultiColor(new Vector2(a.X, a.Y + h * f0), new Vector2(b.X, a.Y + h * f1), u0, u0, u1, u1);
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
