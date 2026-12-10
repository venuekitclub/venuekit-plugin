using System.Text.Json;

namespace SunsetShowdown;

// The album as venuekit.club sends it (gs/Cards.js cardsAlbum) – only what the plugin draws.
internal sealed class CardPos { public float X, Y, Z = 100; }

internal sealed class SdStats { public int Atk, Hp; public string El = "", Sk = "", Arch = ""; }

internal sealed class Card
{
	public Card AsSigned() { var c = (Card)MemberwiseClone(); c.Signed = true; return c; }   // binders: show the signed copy
	public string Id = "", Name = "", Desc = "", Image = "", Rarity = "common", Finish = "normal", Theme = "dark", Gposer = "", SignedBy = "";
	public CardPos Pos = new();
	public string Signature = "";     // /blob/… picture of the signature (signed cards)
	public string Image2 = "";        // 2nd picture: wiggle card, or pop-out (Pop)
	public bool Pop;
	public CardPos? Pos2;
	public CardPos? SdPos;           // own picture position for the Sunset Showdown view (null = use Pos)
	public bool Win;                 // one picture position for all views: the normal card shows the Showdown picture through its window
	public string SdTitle = "";
	public bool Full, Locked, SoldOut, Signed, IsNew;
	public int Number, Total, Count, Limit, Serial;
	public List<int> Serials = new();
	public List<string> Packs = new();
	public SdStats? Sd;
	public bool Effect;              // a Showdown effect card (item / field) – no ATK / HP
	public string FxKind = "", FxName = "", FxText = "";
	public int[]? V;                 // Venue Clash numbers (top, right, bottom, left)
	public string Vkr = "", Vkc1 = "", Vkc2 = "";   // official Venuekit card: rank (spark … dev) + the supporter's colours (VkRank.cs)

	public static Card Parse(JsonElement c)
	{
		var x = new Card
		{
			Id = J.Str(c, "id"), Name = J.Str(c, "name"), Desc = J.Str(c, "desc"), Image = J.Str(c, "image"),
			Rarity = J.Str(c, "rarity", "common"), Finish = J.Str(c, "finish", "normal"), Theme = J.Str(c, "theme", "dark"),
			Gposer = J.Str(c, "gposer"), SignedBy = J.Str(c, "signedBy"),
			Full = J.Bool(c, "full") || J.Str(c, "finish") == "fullart",
			Locked = J.Bool(c, "locked"), SoldOut = J.Bool(c, "soldOut"), Signed = J.Bool(c, "signed"), IsNew = J.Bool(c, "isNew"),
			Number = J.Int(c, "number"), Total = J.Int(c, "total"), Count = J.Int(c, "count"), Limit = J.Int(c, "limit"), Serial = J.Int(c, "serial"),
		};
		if (c.TryGetProperty("pos", out var p) && p.ValueKind == JsonValueKind.Object)
			x.Pos = new CardPos { X = J.Num(p, "x"), Y = J.Num(p, "y"), Z = J.Num(p, "z", 100) };
		x.Win = J.Bool(c, "win");
		if (c.TryGetProperty("sdPos", out var sp) && sp.ValueKind == JsonValueKind.Object)
		{
			var q = new CardPos { X = J.Num(sp, "x"), Y = J.Num(sp, "y"), Z = J.Num(sp, "z", 100) };
			if (q.X != 0 || q.Y != 0 || q.Z != 100) x.SdPos = q;
		}
		x.SdTitle = J.Str(c, "sdTitle");
		x.Vkr = J.Str(c, "vkr"); x.Vkc1 = J.Str(c, "vkc1"); x.Vkc2 = J.Str(c, "vkc2");
		if (c.TryGetProperty("v", out var cv) && cv.ValueKind == JsonValueKind.Array && cv.GetArrayLength() == 4) x.V = cv.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0).ToArray();
		x.Signature = J.Str(c, "signature");
		x.Image2 = J.Str(c, "image2"); x.Pop = J.Bool(c, "pop");
		if (c.TryGetProperty("pos2", out var p2) && p2.ValueKind == JsonValueKind.Object) x.Pos2 = new CardPos { X = J.Num(p2, "x"), Y = J.Num(p2, "y"), Z = J.Num(p2, "z", 100) };
		if (c.TryGetProperty("serials", out var s) && s.ValueKind == JsonValueKind.Array)
			foreach (var n in s.EnumerateArray()) if (n.ValueKind == JsonValueKind.Number) x.Serials.Add(n.GetInt32());
		if (c.TryGetProperty("packs", out var pk) && pk.ValueKind == JsonValueKind.Array)
			foreach (var n in pk.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) x.Packs.Add(n.GetString() ?? "");
		if (c.TryGetProperty("sd", out var sd) && sd.ValueKind == JsonValueKind.Object)
			x.Sd = new SdStats { Atk = J.Int(sd, "atk"), Hp = J.Int(sd, "hp"), El = J.Str(sd, "el"), Sk = J.Str(sd, "sk"), Arch = J.Str(sd, "arch") };
		x.Effect = c.TryGetProperty("sdFx", out var fx) && fx.ValueKind == JsonValueKind.Object;
		if (x.Effect) { x.FxKind = J.Str(fx, "kind"); x.FxName = J.Str(fx, "name"); x.FxText = J.Str(fx, "text"); }
		if (x.Rarity == "secret" || x.Signed) x.Number = Math.Max(x.Number, 0);
		return x;
	}
}

internal sealed class Pack { public string Id = "", Name = "", Color = ""; public int Total, Have; }

internal sealed class Venue
{
	public string Slug = "", Name = "", Logo = "", Primary = "", Accent = "";
	public bool Dj;
	public int Total, Have;
	public List<Pack> Packs = new();
	public List<Card> Cards = new();
	public List<Card> Secret = new();

	public static Venue Parse(JsonElement v)
	{
		var vi = v.TryGetProperty("venue", out var x) ? x : default;
		var o = new Venue
		{
			Slug = J.Str(vi, "slug"), Name = J.Str(vi, "name"), Logo = J.Str(vi, "logoUrl"), Primary = J.Str(vi, "colorPrimary"), Accent = J.Str(vi, "colorAccent"),
			Dj = J.Bool(vi, "dj"), Total = J.Int(v, "total"), Have = J.Int(v, "have"),
		};
		if (v.TryGetProperty("packs", out var ps) && ps.ValueKind == JsonValueKind.Array)
			foreach (var p in ps.EnumerateArray())
				o.Packs.Add(new Pack { Id = J.Str(p, "id"), Name = J.Str(p, "name"), Color = J.Str(p, "color"), Total = J.Int(p, "total"), Have = J.Int(p, "have") });
		if (v.TryGetProperty("cards", out var cs) && cs.ValueKind == JsonValueKind.Array)
			foreach (var c in cs.EnumerateArray()) o.Cards.Add(Card.Parse(c));
		if (v.TryGetProperty("secret", out var ss) && ss.ValueKind == JsonValueKind.Array)
			foreach (var c in ss.EnumerateArray()) o.Secret.Add(Card.Parse(c));
		return o;
	}
}

internal static class VenueInfo
{
	public static Venue Of(JsonElement v) => new() { Slug = J.Str(v, "slug"), Name = J.Str(v, "name"), Logo = J.Str(v, "logoUrl"), Primary = J.Str(v, "colorPrimary"), Accent = J.Str(v, "colorAccent"), Dj = J.Bool(v, "dj") };
}

internal sealed class InboxMsg { public string Id = "", At = "", Text = ""; public bool Read; }

internal sealed class SkillInfo { public string Name = "", Kind = "", Text = "", Target = ""; }

internal sealed class Album
{
	public string Name = "", CharName = "", CharWorld = "", Did = "";
	public bool NoDiscord, Showdown, Binders;
	public Sup? Sup;
	public List<Venue> Venues = new();
	public List<InboxMsg> Inbox = new();
	public Dictionary<string, SkillInfo> Skills = new();

	public static Album Parse(JsonElement r)
	{
		var a = new Album { Name = J.Str(r, "name"), Did = J.Str(r, "did"), NoDiscord = J.Bool(r, "noDiscord"), Showdown = J.Bool(r, "showdown"), Binders = J.Bool(r, "binders") };
		a.Sup = Sup.Parse(r, "sup");
		if (r.TryGetProperty("char", out var ch) && ch.ValueKind == JsonValueKind.Object) { a.CharName = J.Str(ch, "name"); a.CharWorld = J.Str(ch, "world"); }
		if (r.TryGetProperty("venues", out var vs) && vs.ValueKind == JsonValueKind.Array)
			foreach (var v in vs.EnumerateArray()) a.Venues.Add(Venue.Parse(v));
		if (r.TryGetProperty("inbox", out var ib) && ib.ValueKind == JsonValueKind.Array)
			foreach (var m in ib.EnumerateArray()) a.Inbox.Add(new InboxMsg { Id = J.Str(m, "id"), At = J.Str(m, "at"), Text = J.Str(m, "text"), Read = J.Bool(m, "read") });
		if (r.TryGetProperty("sdInfo", out var si) && si.ValueKind == JsonValueKind.Object && si.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
			foreach (var s in sk.EnumerateArray())
				a.Skills[J.Str(s, "id")] = new SkillInfo { Name = J.Str(s, "name"), Kind = J.Str(s, "kind"), Text = J.Str(s, "text"), Target = J.Str(s, "target") };
		return a;
	}
}

// an opened booster pack (gs/Cards.js cardsRedeem)
internal sealed class Opened
{
	public Venue Venue = new();
	public string PackName = "", PackColor = "";
	public bool Sd;                         // the venue shows this pack with Sunset Showdown values
	public List<Card> Cards = new();
	public List<double> Flipped = new();   // time each card was turned (0 = still face down)

	public static Opened Parse(JsonElement r)
	{
		var o = new Opened();
		if (r.TryGetProperty("venue", out var v)) o.Venue = new Venue { Slug = J.Str(v, "slug"), Name = J.Str(v, "name"), Logo = J.Str(v, "logoUrl"), Primary = J.Str(v, "colorPrimary"), Accent = J.Str(v, "colorAccent"), Dj = J.Bool(v, "dj") };
		if (r.TryGetProperty("pack", out var p)) { o.PackName = J.Str(p, "name"); o.PackColor = J.Str(p, "color"); }
		if (r.TryGetProperty("cards", out var cs) && cs.ValueKind == JsonValueKind.Array)
			foreach (var c in cs.EnumerateArray()) { o.Cards.Add(Card.Parse(c)); o.Flipped.Add(0); }
		return o;
	}
}

internal static class J
{
	public static string Str(JsonElement e, string k, string def = "") =>
		e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;
	// true, a non-zero number or a non-empty string
	public static bool Truthy(JsonElement e, string k)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return false;
		return v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.Number => v.TryGetDouble(out double d) && d != 0, JsonValueKind.String => (v.GetString() ?? "") != "", JsonValueKind.Object => true, JsonValueKind.Array => true, _ => false };
	}
	public static bool Bool(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
	public static int Int(JsonElement e, string k)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return 0;
		if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return (int)Math.Round(d);
		if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int i)) return i;
		return 0;
	}
	public static float Num(JsonElement e, string k, float def = 0)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return def;
		if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return (float)d;
		return def;
	}
}
