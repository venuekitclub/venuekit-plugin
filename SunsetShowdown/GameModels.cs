using System.Text.Json;

namespace SunsetShowdown;

// A Sunset Showdown match as venuekit.club sends it (gs/Showdown.js sdView_) – always from my side: "mine" = me.
internal sealed class Fighter
{
	public string Ref = "", Name = "", El = "", Sk = "", Arch = "";
	public int Atk, Max, Hp, AtkNow, Stacks, Ab, Rb;
	public bool Burn, Shield, Silenced;
	public int Dot;   // Cauterize burn rounds left
	public Card? Card;
	public Venue Venue = new();
	public bool Alive => Hp > 0;

	public static Fighter? Parse(JsonElement c)
	{
		if (c.ValueKind != JsonValueKind.Object) return null;
		var f = new Fighter
		{
			Ref = J.Str(c, "ref"), Name = J.Str(c, "name"), El = J.Str(c, "el"), Sk = J.Str(c, "sk"), Arch = J.Str(c, "arch"),
			Atk = J.Int(c, "atk"), Max = J.Int(c, "max"), Hp = J.Int(c, "hp"), AtkNow = J.Int(c, "atkNow"),
			Stacks = J.Int(c, "stacks"), Ab = J.Int(c, "ab"), Rb = J.Int(c, "rb"),
			Burn = J.Truthy(c, "burn"), Dot = J.Int(c, "dot"), Shield = J.Truthy(c, "shield"), Silenced = J.Bool(c, "silenced"),
		};
		if (c.TryGetProperty("card", out var cc) && cc.ValueKind == JsonValueKind.Object && !J.Bool(cc, "gone"))
		{
			f.Card = Card.Parse(cc);
			if (cc.TryGetProperty("venue", out var v)) f.Venue = VenueInfo.Of(v);
		}
		f.Card ??= new Card { Name = f.Name };
		// the card as it fights right now: current attack, max HP of this match
		f.Card.Sd = new SdStats { Atk = f.AtkNow > 0 ? f.AtkNow : f.Atk, Hp = f.Max, El = f.El, Sk = f.Sk, Arch = f.Arch };
		f.Card.Count = 0; f.Card.IsNew = false;
		return f;
	}
}

// one entry of the battle log
internal sealed class Ev
{
	public string T = "", S = "", Win = "", Ca = "", Cb = "", Ko = "", Text = "", Card = "", Sk = "", Name = "";
	public int L = -1, N, A, B, Dmg, Allin, Back;
	public bool Nosw, Bonus;
	public int SpFrom = -1, SpTo = -1; public string SpTs = "", SpEl = "";
	public int BbFrom = -1; public List<int> BbTo = new(); public string BbEl = "";   // Boom Burst: fireballs from lane → enemy lanes   // splash (Chain Lightning …): from lane → lane, target side

	public static Ev Parse(JsonElement e) => new()
	{
		T = J.Str(e, "t"), S = J.Str(e, "s"), Win = J.Str(e, "win"), Ca = J.Str(e, "ca"), Cb = J.Str(e, "cb"), Ko = J.Str(e, "ko"),
		Text = J.Str(e, "text"), Card = J.Str(e, "card"), Sk = J.Str(e, "sk"), Name = J.Str(e, "name"),
		L = e.TryGetProperty("l", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : -1,
		N = J.Int(e, "n"), A = J.Int(e, "a"), B = J.Int(e, "b"), Dmg = J.Int(e, "dmg"), Allin = J.Int(e, "allin"), Back = J.Int(e, "back"),
		Nosw = J.Truthy(e, "nosw"), Bonus = J.Truthy(e, "bonus"),
		SpFrom = e.TryGetProperty("sp", out var sp) && sp.ValueKind == JsonValueKind.Object ? J.Int(sp, "from") : -1,
		SpTo = e.TryGetProperty("sp", out var sp2) && sp2.ValueKind == JsonValueKind.Object ? J.Int(sp2, "to") : -1,
		SpTs = e.TryGetProperty("sp", out var sp3) && sp3.ValueKind == JsonValueKind.Object ? J.Str(sp3, "ts") : "",
		SpEl = e.TryGetProperty("sp", out var sp4) && sp4.ValueKind == JsonValueKind.Object ? J.Str(sp4, "el") : "",
	};
	public static List<Ev> List(JsonElement r, string k)
	{
		var l = new List<Ev>();
		if (r.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array) foreach (var e in a.EnumerateArray()) if (e.ValueKind == JsonValueKind.Object)
		{
			var x = Parse(e);
			if (e.TryGetProperty("bb", out var bb) && bb.ValueKind == JsonValueKind.Object)
			{
				x.BbFrom = J.Int(bb, "from"); x.BbEl = J.Str(bb, "el");
				if (bb.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.Array) foreach (var n in to.EnumerateArray()) if (n.ValueKind == JsonValueKind.Number) x.BbTo.Add(n.GetInt32());
			}
			l.Add(x);
		}
		return l;
	}
}

// one line of the match chat: a message or a roll of the server (gs/Showdown.js sdChatOut_)
internal sealed class ChatMsg
{
	public long T; public string From = "", M = "", Sys = "", Who = "";
	public int Roll, Max, Lane; public bool Rr;
}

internal sealed class Game
{
	public string Id = "", Mode = "", Status = "", Phase = "", MeName = "", OppName = "", Winner = "", GaveUp = "", Declined = "", Moon = "";
	public string Tour = "";   // 🏆 a tournament match watched (sdpWatch)
	public bool Watch;
	public string FieldName = "", FieldText = "", OppFieldName = "", OppFieldText = "";
	public bool Ai, Picked, OppPicked, Ready, OppReady, Waiting, OppGame, OldRules;
	public int V, Round, Lane = -1, Max, ReactLeft;
	public Sup? MeSup, OppSup;
	public string MeBoard = "", OppBoard = "";   // Nova element board (✨ Fx.cs)
	public bool MeFx, OppFx;                      // Nova: attack effects
	public int? RollMe, RollOpp, EffMe, EffOpp;
	public int[]? Sw, OppSw;
	public Dictionary<int, int> Plan = new();
	public List<Fighter?> Mine = new(), Theirs = new();
	public List<Ev> Cur = new(), Last = new(), Log = new();
	public List<ChatMsg> Chat = new();

	public static Game Parse(JsonElement r)
	{
		var g = new Game
		{
			Id = J.Str(r, "id"), Mode = J.Str(r, "mode"), Status = J.Str(r, "status"), Phase = J.Str(r, "phase"),
			Winner = J.Str(r, "winner"), GaveUp = J.Str(r, "gaveUp"), Declined = J.Str(r, "declined"), Moon = J.Str(r, "moon"),
			Ai = J.Bool(r, "ai"), Picked = J.Bool(r, "picked"), OppPicked = J.Bool(r, "oppPicked"), Ready = J.Bool(r, "ready"), OppReady = J.Bool(r, "oppReady"),
			Waiting = J.Bool(r, "waiting"), OppGame = J.Bool(r, "oppGame"), OldRules = J.Bool(r, "oldRules"), Tour = J.Str(r, "tour"), Watch = J.Bool(r, "watch"),
			V = J.Int(r, "v"), Round = J.Int(r, "round"), Max = J.Int(r, "max"), ReactLeft = J.Int(r, "reactLeft"),
		};
		if (r.TryGetProperty("lane", out var ln) && ln.ValueKind == JsonValueKind.Number) g.Lane = ln.GetInt32();
		if (r.TryGetProperty("me", out var me)) { g.MeName = J.Str(me, "name"); g.MeSup = Sup.Parse(me, "sup"); g.MeBoard = J.Str(me, "board"); g.MeFx = J.Bool(me, "fx"); }
		if (r.TryGetProperty("opp", out var op)) { g.OppName = J.Str(op, "name"); g.OppSup = Sup.Parse(op, "sup"); g.OppBoard = J.Str(op, "board"); g.OppFx = J.Bool(op, "fx"); }
		if (r.TryGetProperty("field", out var fi) && fi.ValueKind == JsonValueKind.Object) { g.FieldName = J.Str(fi, "name"); g.FieldText = J.Str(fi, "text"); }
		if (r.TryGetProperty("oppField", out var of) && of.ValueKind == JsonValueKind.Object) { g.OppFieldName = J.Str(of, "name"); g.OppFieldText = J.Str(of, "text"); }
		g.Sw = Pair(r, "sw"); g.OppSw = Pair(r, "oppSw");
		if (r.TryGetProperty("plan", out var pl) && pl.ValueKind == JsonValueKind.Object)
			foreach (var p in pl.EnumerateObject())
				if (int.TryParse(p.Name, out int L) && p.Value.ValueKind == JsonValueKind.Object) g.Plan[L] = J.Int(p.Value, "t");
		if (r.TryGetProperty("mine", out var m) && m.ValueKind == JsonValueKind.Array) foreach (var c in m.EnumerateArray()) g.Mine.Add(Fighter.Parse(c));
		if (r.TryGetProperty("theirs", out var t) && t.ValueKind == JsonValueKind.Array) foreach (var c in t.EnumerateArray()) g.Theirs.Add(Fighter.Parse(c));
		if (r.TryGetProperty("rolls", out var ro) && ro.ValueKind == JsonValueKind.Object)
		{
			g.RollMe = NInt(ro, "me"); g.RollOpp = NInt(ro, "opp"); g.EffMe = NInt(ro, "meEff"); g.EffOpp = NInt(ro, "oppEff");
		}
		g.Cur = Ev.List(r, "cur"); g.Last = Ev.List(r, "last"); g.Log = Ev.List(r, "log");
		g.Chat = ChatList(r);
		return g;
	}
	public static List<ChatMsg> ChatList(JsonElement r)
	{
		var l = new List<ChatMsg>();
		if (r.TryGetProperty("chat", out var ch) && ch.ValueKind == JsonValueKind.Array)
			foreach (var x in ch.EnumerateArray())
				if (x.ValueKind == JsonValueKind.Object)
					l.Add(new ChatMsg { T = J.Int(x, "t"), From = J.Str(x, "from"), M = J.Str(x, "m"), Sys = J.Str(x, "sys"), Who = J.Str(x, "who"), Roll = J.Int(x, "roll"), Max = J.Int(x, "max"), Lane = J.Int(x, "lane"), Rr = J.Truthy(x, "rr") });
		return l;
	}
	private static int[]? Pair(JsonElement r, string k)
	{
		if (!r.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array) return null;
		var l = a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray();
		return l.Length == 2 ? l : null;
	}
	private static int? NInt(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
	public Fighter? MineAt(int L) => L >= 0 && L < Mine.Count ? Mine[L] : null;
	public Fighter? TheirsAt(int L) => L >= 0 && L < Theirs.Count ? Theirs[L] : null;
}

internal sealed class GameRow { public string Id = "", Mode = "", Status = "", Opp = "", OppId = "", Declined = ""; public bool Mine; public bool? Won; }
internal sealed class Deck { public int Slot; public string Name = "", Field = ""; public List<string> Cards = new(); }

internal sealed class SdData
{
	public List<GameRow> Games = new();
	public List<Deck> Decks = new();
	public bool Nova; public string Board = ""; public List<string> Boards = new();   // ✨ Nova element board

	public static SdData Parse(JsonElement r)
	{
		var d = new SdData();
		if (r.TryGetProperty("games", out var gs) && gs.ValueKind == JsonValueKind.Array)
			foreach (var g in gs.EnumerateArray())
				d.Games.Add(new GameRow
				{
					Id = J.Str(g, "id"), Mode = J.Str(g, "mode"), Status = J.Str(g, "status"), Opp = J.Str(g, "opp"), OppId = J.Str(g, "oppId"), Mine = J.Bool(g, "mine"), Declined = J.Str(g, "declined"),
					Won = g.TryGetProperty("won", out var w) && (w.ValueKind == JsonValueKind.True || w.ValueKind == JsonValueKind.False) ? w.GetBoolean() : null,
				});
		if (r.TryGetProperty("decks", out var ds) && ds.ValueKind == JsonValueKind.Array)
			foreach (var x in ds.EnumerateArray())
			{
				var k = new Deck { Slot = J.Int(x, "slot"), Name = J.Str(x, "name"), Field = J.Str(x, "field") };
				if (x.TryGetProperty("cards", out var cs) && cs.ValueKind == JsonValueKind.Array) foreach (var c in cs.EnumerateArray()) if (c.ValueKind == JsonValueKind.String) k.Cards.Add(c.GetString() ?? "");
				d.Decks.Add(k);
			}
		d.Nova = J.Bool(r, "nova"); d.Board = J.Str(r, "board");
		if (r.TryGetProperty("boards", out var bs) && bs.ValueKind == JsonValueKind.Array) foreach (var b in bs.EnumerateArray()) if (b.ValueKind == JsonValueKind.String) d.Boards.Add(b.GetString() ?? "");
		return d;
	}
}
