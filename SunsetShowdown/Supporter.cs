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

	// { t, c, c2 } (other players) or { tier, active, color, color2 } (own album)
	public static Sup? Parse(JsonElement e, string key)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out var s) || s.ValueKind != JsonValueKind.Object) return null;
		string t = J.Str(s, "t"), vk = J.Str(s, "vk");
		if (t == "" && J.Bool(s, "active")) t = J.Str(s, "tier");
		if (t != "spark" && t != "blaze" && t != "nova") { if (vk == "") return null; t = ""; }
		return new Sup { Tier = t, Vk = vk, C1 = CardArt.Hex(J.Str(s, "c") != "" ? J.Str(s, "c") : J.Str(s, "color")), C2 = CardArt.Hex(J.Str(s, "c2") != "" ? J.Str(s, "c2") : J.Str(s, "color2")) };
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
	}

	// Venuekit team: shield with a crown in the person's own colours
	public static void Team(Sup sup, double time)
	{
		float s = ImGui.GetTextLineHeight();
		ImGui.Dummy(new Vector2(s, s));
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Venuekit · " + sup.Vk);
		var dl = ImGui.GetWindowDrawList();
		Vector2 a = ImGui.GetItemRectMin(), c = (a + ImGui.GetItemRectMax()) / 2;
		float r = s * 0.5f;
		Vector4 c1 = sup.C1 ?? Ice, c2 = sup.C2 ?? Lilac;
		float p = 0.5f + 0.5f * (float)Math.Sin(time * 2);
		dl.AddCircleFilled(c, r * 1.15f, U(new Vector4(c1.X, c1.Y, c1.Z, 0.12f + 0.1f * p)));
		// shield
		Vector2[] sh = { c + new Vector2(0, -r * 0.95f), c + new Vector2(r * 0.8f, -r * 0.6f), c + new Vector2(r * 0.8f, r * 0.05f), c + new Vector2(0, r * 0.95f), c + new Vector2(-r * 0.8f, r * 0.05f), c + new Vector2(-r * 0.8f, -r * 0.6f) };
		for (int i = 0; i < sh.Length; i++) dl.AddTriangleFilled(c, sh[i], sh[(i + 1) % sh.Length], U(new Vector4(0.07f, 0.05f, 0.11f, 1)));
		for (int i = 0; i < sh.Length; i++) dl.AddLine(sh[i], sh[(i + 1) % sh.Length], U(Mix(c1, c2, (float)i / sh.Length)), Math.Max(1.1f, s * 0.07f));
		// crown
		Vector2 b0 = c + new Vector2(-r * 0.48f, r * 0.32f), b1 = c + new Vector2(r * 0.48f, r * 0.32f);
		Vector2 t0 = c + new Vector2(-r * 0.55f, -r * 0.3f), t1 = c + new Vector2(0, -r * 0.48f), t2 = c + new Vector2(r * 0.55f, -r * 0.3f), m0 = c + new Vector2(-r * 0.24f, -r * 0.02f), m1 = c + new Vector2(r * 0.24f, -r * 0.02f);
		uint cc = U(Mix(c1, c2, p));
		dl.AddTriangleFilled(b0, b1, c + new Vector2(0, -r * 0.05f), cc);
		dl.AddTriangleFilled(b0, t0, m0, cc); dl.AddTriangleFilled(b0, m0, c + new Vector2(0, r * 0.32f), cc);
		dl.AddTriangleFilled(m0, t1, m1, cc); dl.AddTriangleFilled(b1, m1, t2, cc); dl.AddTriangleFilled(b1, c + new Vector2(0, r * 0.32f), m1, cc);
		dl.AddCircleFilled(t1, r * 0.1f, U(new Vector4(1, 1, 1, 0.95f)));
		ImGui.SameLine(0, s * 0.3f);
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
