using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// Venuekit supporter badges (venuekit.club, gs/Supporter.js) – purely cosmetic:
//  spark: badge · blaze: glowing badge + own name colour · nova: animated badge + gradient name with shimmer
internal sealed class Sup
{
	public string Tier = "";
	public string Vk = "";          // Venuekit team role (e.g. "Owner") – a crown before the name
	public Vector4? C1, C2;
	public bool Xmas;               // event badge Christmas 2026 (advent calendar) – after the name

	// { t, c, c2 } (other players) or { tier, active, color, color2 } (own album)
	public static Sup? Parse(JsonElement e, string key)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out var s) || s.ValueKind != JsonValueKind.Object) return null;
		string t = J.Str(s, "t"), vk = J.Str(s, "vk");
		bool xm = s.TryGetProperty("ev", out var ev) && ev.ValueKind == JsonValueKind.Array && ev.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "xmas26");
		if (t == "" && J.Bool(s, "active")) t = J.Str(s, "tier");
		if (t != "spark" && t != "blaze" && t != "nova") { if (vk == "" && !xm) return null; t = ""; }
		return new Sup { Tier = t, Vk = vk, Xmas = xm, C1 = CardArt.Hex(J.Str(s, "c") != "" ? J.Str(s, "c") : J.Str(s, "color")), C2 = CardArt.Hex(J.Str(s, "c2") != "" ? J.Str(s, "c2") : J.Str(s, "color2")) };
	}
}

internal static class SupDraw
{
	private static readonly Vector4 Ice = new(0.5f, 0.86f, 1f, 1f), Fire = new(1f, 0.48f, 0.18f, 1f), Lilac = new(0.79f, 0.61f, 1f, 1f), Dark = new(0.06f, 0.07f, 0.1f, 1f);
	private static uint U(Vector4 c) => ImGui.GetColorU32(c);

	// the badge at the current cursor (size = text height), then SameLine
	public static void Badge(string tier, double time)
	{
		float s = ImGui.GetTextLineHeight();
		ImGui.Dummy(new Vector2(s, s));
		var dl = ImGui.GetWindowDrawList();
		Vector2 c = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
		float r = s * 0.46f;
		if (tier == "spark")
		{
			dl.AddCircleFilled(c, r, U(Dark));
			dl.AddCircle(c, r, U(Ice), 0, Math.Max(1.2f, s * 0.08f));
			Star(dl, c, r * 0.72f, r * 0.2f, 4, 0, Ice);
		}
		else if (tier == "blaze")
		{
			dl.AddCircleFilled(c, r * 1.25f, U(new Vector4(Fire.X, Fire.Y, Fire.Z, 0.18f)));
			var hex = new Vector2[6];
			for (int i = 0; i < 6; i++) { double a = Math.PI / 3 * i - Math.PI / 2; hex[i] = c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * r; }
			for (int i = 0; i < 6; i++) dl.AddTriangleFilled(c, hex[i], hex[(i + 1) % 6], U(new Vector4(0.12f, 0.07f, 0.06f, 1)));
			for (int i = 0; i < 6; i++) dl.AddLine(hex[i], hex[(i + 1) % 6], U(Fire), Math.Max(1.2f, s * 0.08f));
			// flame
			dl.AddCircleFilled(c + new Vector2(0, r * 0.22f), r * 0.36f, U(Fire));
			dl.AddTriangleFilled(c + new Vector2(-r * 0.34f, r * 0.12f), c + new Vector2(r * 0.34f, r * 0.12f), c + new Vector2(0, -r * 0.62f), U(Fire));
			dl.AddCircleFilled(c + new Vector2(0, r * 0.28f), r * 0.16f, U(new Vector4(1f, 0.85f, 0.45f, 1)));
		}
		else if (tier == "nova")
		{
			float p = 0.5f + 0.5f * (float)Math.Sin(time * 2.4);
			dl.AddCircleFilled(c, r * (1.2f + 0.15f * p), U(new Vector4(Lilac.X, Lilac.Y, Lilac.Z, 0.2f + 0.15f * p)));
			Star(dl, c, r * (1f + 0.06f * p), r * 0.5f, 6, (float)(time * 0.6), Lilac, true);
			dl.AddCircleFilled(c, r * 0.32f, U(Mix(Ice, Fire, p)));
			dl.AddCircleFilled(c, r * 0.13f, U(new Vector4(1, 1, 1, 0.9f)));
		}
		ImGui.SameLine(0, s * 0.3f);
	}

	private static Vector4 Mix(Vector4 a, Vector4 b, float t) => a + (b - a) * t;

	private static void Star(ImDrawListPtr dl, Vector2 c, float ro, float ri, int n, float rot, Vector4 col, bool outline = false)
	{
		var pts = new Vector2[n * 2];
		for (int i = 0; i < n * 2; i++) { double a = Math.PI / n * i - Math.PI / 2 + rot; float rr = i % 2 == 0 ? ro : ri; pts[i] = c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * rr; }
		for (int i = 0; i < n * 2; i++) dl.AddTriangleFilled(c, pts[i], pts[(i + 1) % (n * 2)], U(outline ? new Vector4(0.09f, 0.06f, 0.13f, 1) : col));
		if (outline) for (int i = 0; i < n * 2; i++) dl.AddLine(pts[i], pts[(i + 1) % (n * 2)], U(Mix(Ice, Fire, (float)i / (n * 2))), 1.4f);
	}

	// name with badge and colour; fallback = colour without a badge
	public static void Name(string name, Sup? sup, Vector4 fallback, double time)
	{
		if (sup == null) { ImGui.TextColored(fallback, name); return; }
		if (sup.Vk != "") Team(sup, time);
		if (sup.Tier != "") Badge(sup.Tier, time);
		Colored(name, sup, fallback, time);
		if (sup.Xmas) { ImGui.SameLine(0, 4); XmasBadge(time); }
	}

	// Christmas 2026 (advent calendar): a little tree with a star in a golden ring – like on the website
	public static void XmasBadge(double time)
	{
		float s = ImGui.GetTextLineHeight();
		ImGui.Dummy(new Vector2(s, s));
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Christmas 2026 · advent calendar");
		var dl = ImGui.GetWindowDrawList();
		Vector2 a = ImGui.GetItemRectMin(), c = a + new Vector2(s / 2, s / 2);
		float k = s / 100f;
		Vector2 P(float x, float y) => a + new Vector2(x, y) * k;
		var gold = new Vector4(1f, 0.83f, 0.42f, 1f);
		dl.AddCircleFilled(c, s * 0.46f, U(new Vector4(0.23f, 0.05f, 0.09f, 1)));
		dl.AddCircle(c, s * 0.46f, U(gold), 24, Math.Max(1, 6 * k));
		dl.AddTriangleFilled(P(50, 22), P(32, 48), P(68, 48), U(new Vector4(0.18f, 0.62f, 0.36f, 1)));
		dl.AddTriangleFilled(P(50, 36), P(26, 68), P(74, 68), U(new Vector4(0.18f, 0.62f, 0.36f, 1)));
		dl.AddRectFilled(P(45, 68), P(55, 77), U(new Vector4(0.48f, 0.29f, 0.14f, 1)));
		float tw = 0.75f + 0.25f * (float)Math.Sin(time * 3);
		dl.AddCircleFilled(P(50, 19), 5.5f * k, U(new Vector4(gold.X, gold.Y, gold.Z, tw)));
		dl.AddCircleFilled(P(44, 45), 3 * k, U(new Vector4(1f, 0.35f, 0.43f, 1))); dl.AddCircleFilled(P(57, 55), 3 * k, U(new Vector4(1f, 0.35f, 0.43f, 1))); dl.AddCircleFilled(P(60, 64), 3 * k, U(new Vector4(0.5f, 0.86f, 1f, 1)));
	}

	// Venuekit team: the Venuekit logo in the person's own colours, with a shimmer running over it (website: SupportRender vkLogoSvg)
	public static void Team(Sup sup, double time)
	{
		float s = ImGui.GetTextLineHeight();
		ImGui.Dummy(new Vector2(s * 1.04f, s));
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Venuekit · " + sup.Vk);
		var dl = ImGui.GetWindowDrawList();
		Vector2 a = ImGui.GetItemRectMin();
		Logo(dl, a, s, sup.C1 ?? Ice, sup.C2 ?? Lilac, time);
		ImGui.SameLine(0, s * 0.3f);
	}

	// the logo in a box of size s (100 × 96 units), c1 → c2 from top-left to bottom-right
	public static void Logo(ImDrawListPtr dl, Vector2 a, float s, Vector4 c1, Vector4 c2, double time)
	{
		float k = s / 100f;
		Vector2 P(float x, float y) => a + new Vector2(x, y + 2) * k;
		Vector4 G(float x, float y) => Mix(c1, c2, Math.Clamp((x + y) / 196f, 0, 1));
		// the shimmer: a bright band moving from left to right every 3.2 s
		float sx = (float)((time % 3.2) / 3.2 * 1.8 - 0.4) * 130f - 20f;
		Vector4 Sh(float x, float y) { float d = Math.Abs((x + y * 0.6f) - sx) / 18f; float w = Math.Max(0, 1 - d); return Mix(G(x, y), new Vector4(1, 1, 1, 1), w * 0.85f); }
		uint C(float x, float y, float al = 1) { var v = Sh(x, y); return U(new Vector4(v.X, v.Y, v.Z, al)); }
		float th = Math.Max(1.2f, 7.5f * k);
		// glow
		dl.AddCircleFilled(P(50, 48), 52 * k, U(new Vector4(c1.X, c1.Y, c1.Z, 0.10f + 0.05f * (float)Math.Sin(time * 2))));
		// light cones
		dl.AddTriangleFilled(P(27, 25), P(15, 50), P(39, 50), C(27, 40, 0.3f));
		dl.AddTriangleFilled(P(50, 17.5f), P(35, 44), P(65, 44), C(50, 34, 0.3f));
		dl.AddTriangleFilled(P(73, 25), P(61, 50), P(85, 50), C(73, 40, 0.3f));
		// roof (hexagon top)
		dl.AddLine(P(6, 47), P(6, 23), C(6, 35), th);
		dl.AddLine(P(6, 23), P(50, 4.5f), C(28, 14), th);
		dl.AddLine(P(50, 4.5f), P(94, 23), C(72, 14), th);
		dl.AddLine(P(94, 23), P(94, 47), C(94, 35), th);
		dl.AddCircleFilled(P(6, 23), th * 0.5f, C(6, 23)); dl.AddCircleFilled(P(50, 4.5f), th * 0.5f, C(50, 4.5f)); dl.AddCircleFilled(P(94, 23), th * 0.5f, C(94, 23));
		// V
		dl.AddQuadFilled(P(2.5f, 50), P(22, 50), P(50, 82.5f), P(40.5f, 93), C(25, 68));
		dl.AddQuadFilled(P(50, 82.5f), P(78, 50), P(97.5f, 50), P(59.5f, 93), C(75, 68));
		dl.AddTriangleFilled(P(40.5f, 93), P(50, 82.5f), P(59.5f, 93), C(50, 90));
		// spotlights + equalizer bars
		dl.AddCircleFilled(P(27, 25), 4.2f * k, C(27, 25)); dl.AddCircleFilled(P(50, 17.5f), 4.6f * k, C(50, 17.5f)); dl.AddCircleFilled(P(73, 25), 4.2f * k, C(73, 25));
		foreach (var (bx, by) in new[] { (30f, 45f), (38f, 50f), (46f, 41f), (53.5f, 34f), (61f, 46f), (69f, 41f) })
			dl.AddRectFilled(P(bx - 2.4f, by), P(bx + 2.4f, 59), C(bx, (by + 59) / 2), 2.4f * k);
	}

	// any text in the supporter's colour, no badge (binder names)
	public static void Colored(string name, Sup? sup, Vector4 fallback, double time)
	{
		if (sup == null) { ImGui.TextColored(fallback, name); return; }
		if (sup.Tier == "blaze" && sup.C1 != null) { Outlined(name, sup.C1.Value); return; }
		if (sup.Tier != "nova") { ImGui.TextColored(fallback, name); return; }
		// gradient that moves along the letters (shimmer)
		Vector4 a = sup.C1 ?? Ice, b = sup.C2 ?? Lilac;
		var dl = ImGui.GetWindowDrawList();
		Vector2 p = ImGui.GetCursorScreenPos();
		Vector2 size = ImGui.CalcTextSize(name);
		float x = p.X;
		for (int i = 0; i < name.Length; i++)
		{
			string ch = name[i].ToString();
			if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length) { ch = name.Substring(i, 2); i++; }
			float k = (float)(0.5 + 0.5 * Math.Sin((x - p.X) / Math.Max(1, size.X) * Math.PI * 2 - time * 2.2));
			var col = Mix(a, b, k);
			dl.AddText(p + new Vector2(x - p.X + 1, 1), U(new Vector4(0, 0, 0, 0.8f)), ch);
			dl.AddText(new Vector2(x, p.Y), U(col), ch);
			x += ImGui.CalcTextSize(ch).X;
		}
		ImGui.Dummy(size);
	}

	private static void Outlined(string text, Vector4 col)
	{
		var dl = ImGui.GetWindowDrawList();
		Vector2 p = ImGui.GetCursorScreenPos();
		dl.AddText(p + new Vector2(1, 1), U(new Vector4(0, 0, 0, 0.85f)), text);
		dl.AddText(p + new Vector2(-1, 0), U(new Vector4(0, 0, 0, 0.5f)), text);
		dl.AddText(p, U(col), text);
		ImGui.Dummy(ImGui.CalcTextSize(text));
	}
}
