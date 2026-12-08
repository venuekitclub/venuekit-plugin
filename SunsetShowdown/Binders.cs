using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// ====================== BINDER MODELS (gs/Binders.js bindData_) ======================
internal sealed class BinderCover
{
	public string Bg = "midnight", Img = "", Sub = "";
	public CardPos Pos = new();
	public bool Title = true;

	public static BinderCover Parse(JsonElement e)
	{
		var c = new BinderCover();
		if (e.ValueKind != JsonValueKind.Object) return c;
		c.Bg = J.Str(e, "bg", "midnight"); c.Img = J.Str(e, "img"); c.Sub = J.Str(e, "sub");
		c.Title = !(e.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.False);
		if (e.TryGetProperty("pos", out var p) && p.ValueKind == JsonValueKind.Object) c.Pos = new CardPos { X = J.Num(p, "x"), Y = J.Num(p, "y"), Z = J.Num(p, "z", 100) };
		return c;
	}
	public BinderCover Copy() => new() { Bg = Bg, Img = Img, Sub = Sub, Title = Title, Pos = new CardPos { X = Pos.X, Y = Pos.Y, Z = Pos.Z } };
	public object Out() => new { bg = Bg, img = Img, sub = Sub, title = Title, pos = new { x = Pos.X, y = Pos.Y, z = Pos.Z } };
}

internal sealed class Binder
{
	public string Id = "", Name = "";
	public BinderCover Cover = new();
	public List<string[]> Pages = new();
	public bool Public;

	public static Binder Parse(JsonElement e)
	{
		var b = new Binder { Id = J.Str(e, "id"), Name = J.Str(e, "name"), Public = J.Bool(e, "public") };
		if (e.TryGetProperty("cover", out var c)) b.Cover = BinderCover.Parse(c);
		if (e.TryGetProperty("pages", out var ps) && ps.ValueKind == JsonValueKind.Array)
			foreach (var pg in ps.EnumerateArray())
			{
				var a = new string[9];
				int i = 0;
				if (pg.ValueKind == JsonValueKind.Array)
					foreach (var r in pg.EnumerateArray()) { if (i >= 9) break; a[i++] = r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : ""; }
				for (; i < 9; i++) a[i] = "";
				b.Pages.Add(a);
			}
		if (b.Pages.Count == 0) b.Pages.Add(Empty());
		return b;
	}
	public static string[] Empty() => Enumerable.Repeat("", 9).ToArray();
	public Binder Copy() => new() { Id = Id, Name = Name, Public = Public, Cover = Cover.Copy(), Pages = Pages.Select(p => (string[])p.Clone()).ToList() };
}

internal sealed class SetBinder
{
	public string Venue = "", Id = "", Name = "", RewardText = "";
	public BinderCover Cover = new();
	public List<string> Cards = new();
	public int Have, Total;
	public Card? Reward;
	public bool Mystery, Claimed;

	public static SetBinder Parse(JsonElement e)
	{
		var b = new SetBinder { Venue = J.Str(e, "venue"), Id = J.Str(e, "id"), Name = J.Str(e, "name"), Have = J.Int(e, "have"), Total = J.Int(e, "total"), Claimed = J.Bool(e, "claimed") };
		if (e.TryGetProperty("cover", out var c)) b.Cover = BinderCover.Parse(c);
		if (e.TryGetProperty("cards", out var cs) && cs.ValueKind == JsonValueKind.Array)
			foreach (var x in cs.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) b.Cards.Add(x.GetString() ?? "");
		if (e.TryGetProperty("reward", out var r) && r.ValueKind == JsonValueKind.Object)
		{
			b.RewardText = J.Str(r, "text");
			if (r.TryGetProperty("card", out var rc) && rc.ValueKind == JsonValueKind.Object)
			{
				if (J.Bool(rc, "mystery")) b.Mystery = true;
				else b.Reward = Card.Parse(rc);
			}
		}
		return b;
	}
}

internal sealed class BindersData
{
	public List<Binder> Binders = new();
	public List<SetBinder> Sets = new();
	public bool Anim, Plus;
	public int Max = 5, Free = 5, PagesMax = 30;
	public string Shop = "";
	public List<string> Xmas = new();   // Christmas covers unlocked in the advent calendar

	public static BindersData Parse(JsonElement r)
	{
		var d = new BindersData { Anim = J.Bool(r, "anim"), Plus = J.Bool(r, "plus"), Max = Math.Max(1, J.Int(r, "max")), Free = J.Int(r, "free"), PagesMax = Math.Max(1, J.Int(r, "pagesMax")), Shop = J.Str(r, "shop") };
		if (r.TryGetProperty("binders", out var bs) && bs.ValueKind == JsonValueKind.Array) foreach (var b in bs.EnumerateArray()) d.Binders.Add(Binder.Parse(b));
		if (r.TryGetProperty("xmas", out var xs) && xs.ValueKind == JsonValueKind.Array) foreach (var x in xs.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) d.Xmas.Add(x.GetString() ?? "");
		if (r.TryGetProperty("sets", out var ss) && ss.ValueKind == JsonValueKind.Array) foreach (var s in ss.EnumerateArray()) d.Sets.Add(SetBinder.Parse(s));
		return d;
	}
}

// ====================== BINDERS TAB ======================
// Own binders: look through the pages, make and edit them (drag cards from your collection into the pockets).
// Set binders of the venues: progress and reward. Same rules as on the website – the server checks everything.
public sealed partial class Plugin
{
	private static readonly string[] Covers = { "midnight", "ice", "ember", "gold", "rose", "forest", "galaxy", "leather" };
	private static readonly string[] CoversAnim = { "aurora", "starfall", "prism", "inferno" };
	private static readonly string[] CoversXmas = { "candycane", "gingerbread", "snownight" };

	private BindersData? _bd;
	private DateTime _bdAt = DateTime.MinValue;
	private bool _bdLoading;
	private string _bSel = "";          // binder id, "set:<venue>|<id>" or "new"
	private int _bPage;
	private Binder? _ed;                // the binder being edited (a copy)
	private int _edPocket = -1;         // selected pocket on the page (edit)
	private string _trayVenue = "";
	private bool _trayLeft;             // tray: only cards that are still free
	private string _drag = "";          // card ref being dragged
	private int _dragFrom = -1;         // pocket it came from (-1 = the collection)
	private int _hoverPocket = -1;
	private bool _delAsk;

	private void LoadBinders() => Run(async () =>
	{
		await Services.Framework.RunOnFrameworkThread(() => _bdLoading = true);
		try
		{
			var d = BindersData.Parse(await Sd("bindersData"));
			await Services.Framework.RunOnFrameworkThread(() => { _bd = d; _bdAt = DateTime.UtcNow; });
		}
		finally { _bdLoading = false; }
	});

	// a card of the album by its ref "venue|cardId"
	private (Card c, Venue v)? FindCard(string r)
	{
		if (string.IsNullOrEmpty(r) || _album == null) return null;
		int k = r.IndexOf('|');
		if (k < 1) return null;
		string slug = r[..k], id = r[(k + 1)..];
		var v = _album.Venues.FirstOrDefault(x => x.Slug == slug);
		if (v == null) return null;
		var c = v.Cards.FirstOrDefault(x => x.Id == id) ?? v.Secret.FirstOrDefault(x => x.Id == id);
		if (c != null && !c.Signed && v.Secret.Any(x => x.Id == id && x.Signed)) c = c.AsSigned();   // you have a signed copy → the binder shows it signed
		return c == null ? null : (c, v);
	}
	private static int Owned(Card c) => c.Locked ? 0 : Math.Max(1, c.Count);
	private int Used(string r) => _ed == null ? 0 : _ed.Pages.Sum(p => p.Count(x => x == r));

	private void DrawBinders()
	{
		var a = _album;
		if (a == null) { ImGui.TextColored(Muted, "Loading your album..."); return; }
		if (!a.Binders) { ImGui.Spacing(); ImGui.TextColored(Muted, "Binders are not open for your venues yet."); return; }
		if (_bd == null || DateTime.UtcNow - _bdAt > TimeSpan.FromMinutes(5)) { if (!_busy && !_bdLoading) LoadBinders(); }
		var d = _bd;
		if (d == null) { ImGui.TextColored(Muted, _busy || _bdLoading ? "Loading your binders..." : "Your binders could not be loaded."); if (!_busy && !_bdLoading && ImGui.SmallButton("Try again")) LoadBinders(); return; }

		ImGui.BeginChild("##blist", new Vector2(220, 0));
		DrawBinderList(d);
		ImGui.EndChild();
		ImGui.SameLine();
		ImGui.BeginChild("##bview", new Vector2(0, 0));
		if (_ed != null) DrawBinderEditor(d);
		else if (_bSel.StartsWith("set:")) { var s = d.Sets.FirstOrDefault(x => "set:" + x.Venue + "|" + x.Id == _bSel); if (s != null) DrawSetBinder(s); else _bSel = ""; }
		else
		{
			var b = d.Binders.FirstOrDefault(x => x.Id == _bSel) ?? d.Binders.FirstOrDefault();
			if (b != null) { if (b.Id != _bSel) { _bSel = b.Id; _bPage = 0; } DrawBinderView(b); }
			else
			{
				ImGui.Spacing();
				ImGui.TextColored(Muted, "No binders yet. Make your first one and put your favourite cards in it!");
				if (ImGui.Button("+ New binder")) NewBinder();
			}
		}
		ImGui.EndChild();
	}

	private void NewBinder()
	{
		_ed = new Binder { Name = "My binder", Pages = new() { Binder.Empty() } };
		_bSel = "new"; _bPage = 0; _edPocket = 0; _delAsk = false;
	}

	// ---------- list on the left ----------
	private void DrawBinderList(BindersData d)
	{
		ImGui.TextColored(Ice, "My binders");
		ImGui.SameLine();
		ImGui.TextColored(Muted, $"{d.Binders.Count}/{d.Max}");
		bool full = d.Binders.Count >= d.Max;
		if (full) ImGui.BeginDisabled();
		if (ImGui.SmallButton("+ New binder") && _ed == null) NewBinder();
		if (full) ImGui.EndDisabled();
		if (full && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
			ImGui.SetTooltip(d.Max > d.Free ? $"You reached the maximum of {d.Max} binders." : $"You have {d.Free} binders – more come with Binder Plus or a Blaze / Nova supporter badge (venuekit.club/cards).");
		ImGui.Spacing();
		foreach (var b in d.Binders)
			if (ListRow("b" + b.Id, b.Cover, b.Name, b.Pages.Sum(p => p.Count(x => x != "")) + " cards", _ed == null ? _bSel == b.Id : _ed.Id == b.Id, true))
			{
				if (_ed != null) continue;   // finish editing first
				_bSel = b.Id; _bPage = 0; _delAsk = false;
			}
		if (d.Sets.Count > 0)
		{
			ImGui.Spacing();
			ImGui.TextColored(Fire, "Venue set binders");
			foreach (var s in d.Sets)
			{
				string vn = _album?.Venues.FirstOrDefault(v => v.Slug == s.Venue)?.Name ?? s.Venue;
				if (ListRow("s" + s.Venue + s.Id, s.Cover, s.Name, $"{vn} · {s.Have}/{s.Total}" + (s.Claimed ? " ✓" : ""), _bSel == "set:" + s.Venue + "|" + s.Id, false) && _ed == null)
				{ _bSel = "set:" + s.Venue + "|" + s.Id; _bPage = 0; }
			}
		}
	}

	private bool ListRow(string id, BinderCover cv, string name, string sub, bool sel, bool mine)
	{
		float w = ImGui.GetContentRegionAvail().X, h = 54;
		Vector2 p = ImGui.GetCursorScreenPos();
		bool click = ImGui.InvisibleButton("##row" + id, new Vector2(w, h));
		bool hov = ImGui.IsItemHovered();
		var dl = ImGui.GetWindowDrawList();
		if (sel || hov) dl.AddRectFilled(p, p + new Vector2(w, h), CardArt.U(new Vector4(1, 1, 1, sel ? 0.09f : 0.05f)), 6);
		DrawCover(dl, cv, "", p + new Vector2(4, 4), new Vector2(34, 46), Time);
		Vector2 after = ImGui.GetCursorScreenPos();
		ImGui.SetCursorScreenPos(p + new Vector2(46, 8));
		string nm = CardArt.Fit(name, ImGui.GetFontSize(), w - 52);
		if (mine) SupDraw.Colored(nm, _album?.Sup, new Vector4(1, 1, 1, 1), Time); else ImGui.TextUnformatted(nm);
		ImGui.SetCursorScreenPos(p + new Vector2(46, 8 + ImGui.GetTextLineHeightWithSpacing()));
		ImGui.TextColored(Muted, CardArt.Fit(sub, ImGui.GetFontSize(), w - 52));
		ImGui.SetCursorScreenPos(after);
		return click;
	}

	// ---------- look through an own binder ----------
	private void DrawBinderView(Binder b)
	{
		DrawCover(ImGui.GetWindowDrawList(), b.Cover, b.Name, ImGui.GetCursorScreenPos(), new Vector2(36, 48), Time);
		ImGui.Dummy(new Vector2(36, 48));
		ImGui.SameLine();
		ImGui.BeginGroup();
		SupDraw.Colored(b.Name, _album?.Sup, Ice, Time);
		ImGui.TextColored(Muted, $"{b.Pages.Count} page{(b.Pages.Count == 1 ? "" : "s")} · {b.Pages.Sum(p => p.Count(x => x != ""))} cards" + (b.Public ? " · shared" : ""));
		if (ImGui.SmallButton("Edit")) { _ed = b.Copy(); _edPocket = FirstEmpty(_ed.Pages[Math.Clamp(_bPage, 0, _ed.Pages.Count - 1)]); _delAsk = false; }
		ImGui.SameLine();
		if (!_delAsk) { if (ImGui.SmallButton("Delete")) _delAsk = true; }
		else
		{
			ImGui.TextColored(Fire, "Delete this binder?");
			ImGui.SameLine();
			if (ImGui.SmallButton("Yes, delete") && !_busy) DeleteBinder(b.Id);
			ImGui.SameLine();
			if (ImGui.SmallButton("No")) _delAsk = false;
		}
		if (b.Public) { ImGui.SameLine(); if (ImGui.SmallButton("Open the shared page")) OpenUrl(_cfg.BaseUrl + "/cards?b=" + Uri.EscapeDataString(b.Id)); }
		ImGui.EndGroup();
		_bPage = Math.Clamp(_bPage, 0, b.Pages.Count - 1);
		PageNav(b.Pages.Count, false);
		DrawPocketPage(b.Pages[_bPage], ImGui.GetContentRegionAvail().Y, false);
	}

	private static int FirstEmpty(string[] page) { int i = Array.IndexOf(page, ""); return i < 0 ? 0 : i; }

	private void PageNav(int pages, bool edit)
	{
		if (pages > 1 || edit)
		{
			if (_bPage <= 0) ImGui.BeginDisabled();
			if (ImGui.ArrowButton("##bprev", ImGuiDir.Left)) { _bPage--; _edPocket = 0; }
			if (_bPage <= 0) ImGui.EndDisabled();
			ImGui.SameLine();
			ImGui.TextUnformatted($"Page {_bPage + 1} / {pages}");
			ImGui.SameLine();
			if (_bPage >= pages - 1) ImGui.BeginDisabled();
			if (ImGui.ArrowButton("##bnext", ImGuiDir.Right)) { _bPage++; _edPocket = 0; }
			if (_bPage >= pages - 1) ImGui.EndDisabled();
		}
		else ImGui.Spacing();
	}

	// a page of 3×3 pockets; refs = card refs ("" = empty pocket). Returns nothing – clicks open the big view / edit.
	private void DrawPocketPage(string[] refs, float height, bool edit, Func<int, (Card c, Venue v)?>? cardAt = null, Func<int, string>? emptyLabel = null)
	{
		float gap = 10, avail = ImGui.GetContentRegionAvail().X;
		float w = Math.Min((avail - gap * 2 - 16) / 3, (height - gap * 2 - 20) / 3 / CardArt.Ratio);
		w = Math.Clamp(w, 50, 220);
		float h = w * CardArt.Ratio;
		Vector2 o = ImGui.GetCursorScreenPos() + new Vector2(Math.Max(0, (avail - (w * 3 + gap * 2)) / 2), 6);
		var dl = ImGui.GetWindowDrawList();
		// the binder page itself
		dl.AddRectFilled(o - new Vector2(8, 8), o + new Vector2(w * 3 + gap * 2 + 8, h * 3 + gap * 2 + 8), CardArt.U(new Vector4(0.07f, 0.08f, 0.11f, 1)), 10);
		var opts = new CardArt.Opts { Stats = _cfg.ShowStats, Skills = _album?.Skills, Time = Time };
		if (edit) _hoverPocket = -1;
		for (int i = 0; i < 9; i++)
		{
			Vector2 p = o + new Vector2(i % 3 * (w + gap), i / 3 * (h + gap));
			ImGui.SetCursorScreenPos(p);
			ImGui.InvisibleButton("##pk" + i, new Vector2(w, h));
			bool hov = ImGui.IsMouseHoveringRect(p, p + new Vector2(w, h));
			var cv = cardAt != null ? cardAt(i) : FindCard(refs[i]);
			bool dragged = edit && _drag != "" && _dragFrom == i;
			if (cv != null && !dragged)
			{
				opts.Hover = hov && _drag == "";
				CardArt.Draw(dl, _tex, cv.Value.c, cv.Value.v, p, w, opts);
				if (cardAt != null && cv.Value.c.Locked) dl.AddRectFilled(p, p + new Vector2(w, h), CardArt.U(new Vector4(0.03f, 0.04f, 0.06f, 0.72f)), w * 0.045f);
			}
			else
			{
				dl.AddRectFilled(p, p + new Vector2(w, h), CardArt.U(new Vector4(1, 1, 1, 0.035f)), w * 0.045f);
				dl.AddRect(p, p + new Vector2(w, h), CardArt.U(new Vector4(1, 1, 1, 0.12f)), w * 0.045f, ImDrawFlags.None, 1f);
				string lbl = emptyLabel?.Invoke(i) ?? (edit ? "+" : "");
				if (lbl != "") CardArt.Text(dl, p + new Vector2(w, h) / 2 - new Vector2(CardArt.TextW(lbl, 16) / 2, 8), 16, new Vector4(1, 1, 1, 0.3f), lbl);
			}
			if (!edit)
			{
				if (cv != null && !cv.Value.c.Locked && ImGui.IsItemClicked()) { _big = cv; _bigOpen = true; }
				continue;
			}
			// edit: select, drag, drop, right-click empties
			if (hov) _hoverPocket = i;
			if (i == _edPocket || (hov && _drag != ""))
				dl.AddRect(p - new Vector2(3, 3), p + new Vector2(w + 3, h + 3), CardArt.U(_drag != "" ? Fire : Ice), w * 0.05f, ImDrawFlags.None, 2.5f);
			if (_drag == "" && refs[i] != "" && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 6)) { _drag = refs[i]; _dragFrom = i; }
			if (ImGui.IsItemClicked()) _edPocket = i;
			if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { refs[i] = ""; _edPocket = i; }
			if (hov && _drag == "" && refs[i] != "") ImGui.SetTooltip("Drag to move · right-click to take the card out");
		}
		ImGui.SetCursorScreenPos(o + new Vector2(0, h * 3 + gap * 2 + 14));
		ImGui.Dummy(new Vector2(1, 1));
		// mouse wheel turns the pages (not while editing – the collection below scrolls)
		if (!edit && ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel != 0 && _bSelPages > 1)
			_bPage = Math.Clamp(_bPage - Math.Sign(ImGui.GetIO().MouseWheel), 0, _bSelPages - 1);
	}
	private int _bSelPages => _bSel.StartsWith("set:") ? (int)Math.Ceiling((_bd?.Sets.FirstOrDefault(x => "set:" + x.Venue + "|" + x.Id == _bSel)?.Cards.Count ?? 0) / 9.0)
		: _bd?.Binders.FirstOrDefault(x => x.Id == _bSel)?.Pages.Count ?? 0;

	// ---------- a venue's set binder ----------
	private void DrawSetBinder(SetBinder s)
	{
		var v = _album?.Venues.FirstOrDefault(x => x.Slug == s.Venue);
		DrawCover(ImGui.GetWindowDrawList(), s.Cover, s.Name, ImGui.GetCursorScreenPos(), new Vector2(36, 48), Time);
		ImGui.Dummy(new Vector2(36, 48));
		ImGui.SameLine();
		ImGui.BeginGroup();
		ImGui.TextColored(Fire, s.Name);
		ImGui.TextColored(Muted, (v?.Name ?? s.Venue) + " · set binder – the pockets fill with the cards you own");
		ImGui.ProgressBar(s.Total > 0 ? (float)s.Have / s.Total : 0, new Vector2(Math.Min(300, ImGui.GetContentRegionAvail().X), 0), $"{s.Have} of {s.Total}");
		ImGui.EndGroup();
		// reward
		string reward = s.Mystery ? "a surprise card" : s.Reward != null ? "the card \"" + s.Reward.Name + "\"" : "";
		if (s.RewardText != "") reward += (reward != "" ? " + " : "") + "a message from the venue";
		if (reward != "")
		{
			if (s.Claimed) ImGui.TextColored(Good, "✓ Reward collected: " + reward);
			else if (s.Have >= s.Total && s.Total > 0)
			{
				ImGui.TextColored(Good, "Full! Your reward: " + reward);
				ImGui.SameLine();
				if (ImGui.Button(_busy ? "Collecting..." : "Collect reward") && !_busy) ClaimSet(s);
			}
			else ImGui.TextColored(Muted, "Reward when it is full: " + reward);
		}
		if (s.Claimed && s.RewardText != "") { ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(260, ImGui.GetContentRegionAvail().X - 10)); ImGui.TextColored(Ice, "“" + s.RewardText + "”"); ImGui.PopTextWrapPos(); }
		int pages = Math.Max(1, (int)Math.Ceiling(s.Cards.Count / 9.0));
		_bPage = Math.Clamp(_bPage, 0, pages - 1);
		PageNav(pages, false);
		var refs = Enumerable.Range(0, 9).Select(i => _bPage * 9 + i < s.Cards.Count ? s.Venue + "|" + s.Cards[_bPage * 9 + i] : "").ToArray();
		DrawPocketPage(refs, ImGui.GetContentRegionAvail().Y, false,
			i => refs[i] == "" ? null : FindCard(refs[i]),
			i => { var c = FindCard(refs[i]); return refs[i] == "" ? "" : c == null ? "?" : "#" + c.Value.c.Number; });
	}

	// ---------- make / edit ----------
	private void DrawBinderEditor(BindersData d)
	{
		var b = _ed!;
		ImGui.TextColored(Ice, b.Id == "" ? "New binder" : "Edit binder");
		ImGui.SameLine();
		bool saving = _busy;
		if (ImGui.Button(saving ? "Saving..." : "Save") && !saving) SaveBinder(b);
		ImGui.SameLine();
		if (ImGui.Button("Cancel")) { _ed = null; _drag = ""; if (_bSel == "new") _bSel = ""; return; }

		// name, cover, sharing
		DrawCover(ImGui.GetWindowDrawList(), b.Cover, b.Name, ImGui.GetCursorScreenPos(), new Vector2(66, 88), Time);
		ImGui.Dummy(new Vector2(66, 88));
		ImGui.SameLine();
		ImGui.BeginGroup();
		ImGui.SetNextItemWidth(Math.Min(260, ImGui.GetContentRegionAvail().X));
		ImGui.InputTextWithHint("##bname", "Name of the binder", ref b.Name, 40);
		CoverSwatches(b.Cover, Covers, true);
		ImGui.SameLine();
		ImGui.TextColored(Muted, "·");
		ImGui.SameLine();
		CoverSwatches(b.Cover, CoversAnim, d.Anim);
		if (d.Xmas.Count > 0) { ImGui.SameLine(); ImGui.TextColored(Muted, "·"); ImGui.SameLine(); CoverSwatches(b.Cover, CoversXmas, true, d.Xmas); }
		ImGui.Checkbox("Name on the cover", ref b.Cover.Title);
		ImGui.SameLine();
		ImGui.SetNextItemWidth(Math.Min(200, Math.Max(80, ImGui.GetContentRegionAvail().X - 10)));
		ImGui.InputTextWithHint("##bsub", "small line (optional)", ref b.Cover.Sub, 60);
		ImGui.Checkbox("Shared (anyone with the link can look at it)", ref b.Public);
		if (b.Cover.Img != "") { ImGui.SameLine(); ImGui.TextColored(Muted, "· own cover picture (change it on venuekit.club)"); }
		ImGui.EndGroup();

		// pages
		_bPage = Math.Clamp(_bPage, 0, b.Pages.Count - 1);
		PageNav(b.Pages.Count, true);
		ImGui.SameLine();
		if (b.Pages.Count >= d.PagesMax) ImGui.BeginDisabled();
		if (ImGui.SmallButton("+ Page")) { b.Pages.Insert(_bPage + 1, Binder.Empty()); _bPage++; _edPocket = 0; }
		if (b.Pages.Count >= d.PagesMax) ImGui.EndDisabled();
		ImGui.SameLine();
		if (b.Pages.Count <= 1) ImGui.BeginDisabled();
		if (ImGui.SmallButton("− Remove this page")) { b.Pages.RemoveAt(_bPage); _bPage = Math.Max(0, _bPage - 1); _edPocket = 0; }
		if (b.Pages.Count <= 1) ImGui.EndDisabled();
		ImGui.SameLine();
		ImGui.TextColored(Muted, "Drag cards into the pockets – or click a pocket, then a card.");

		var page = b.Pages[_bPage];
		float total = ImGui.GetContentRegionAvail().Y;
		DrawPocketPage(page, Math.Max(220, total * 0.55f), true);
		DrawTray(page, Math.Max(120, ImGui.GetContentRegionAvail().Y));

		// dragging: the card follows the mouse; let go over a pocket = put it there
		if (_drag != "")
		{
			var cv = FindCard(_drag);
			if (cv != null)
			{
				float w = 70;
				var fg = ImGui.GetForegroundDrawList();
				CardArt.Draw(fg, _tex, cv.Value.c, cv.Value.v, ImGui.GetMousePos() - new Vector2(w / 2, w * CardArt.Ratio / 2), w, new CardArt.Opts { Time = Time, Desc = false });
			}
			if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
			{
				if (_hoverPocket >= 0)
				{
					if (_dragFrom >= 0) (page[_dragFrom], page[_hoverPocket]) = (page[_hoverPocket], page[_dragFrom]);   // move / swap on the page
					else if (cv != null && Owned(cv.Value.c) - Used(_drag) > 0) page[_hoverPocket] = _drag;
					else if (cv != null) _status = "You have no more copies of this card free.";
					_edPocket = _hoverPocket;
				}
				else if (_dragFrom >= 0) page[_dragFrom] = "";   // dragged out of the page = taken out
				_drag = ""; _dragFrom = -1;
			}
		}
	}

	private void CoverSwatches(BinderCover cv, string[] list, bool onAll, List<string>? unlocked = null)
	{
		var dl = ImGui.GetWindowDrawList();
		for (int i = 0; i < list.Length; i++)
		{
			if (i > 0) ImGui.SameLine(0, 4);
			bool on = onAll && (unlocked == null || unlocked.Contains(list[i]));
			Vector2 p = ImGui.GetCursorScreenPos();
			if (!on) ImGui.BeginDisabled();
			bool click = ImGui.InvisibleButton("##sw" + list[i], new Vector2(20, 26));
			if (!on) ImGui.EndDisabled();
			DrawCover(dl, new BinderCover { Bg = list[i] }, "", p, new Vector2(20, 26), Time);
			if (!on) dl.AddRectFilled(p, p + new Vector2(20, 26), CardArt.U(new Vector4(0, 0, 0, 0.55f)), 3);
			if (cv.Bg == list[i]) dl.AddRect(p - new Vector2(2, 2), p + new Vector2(22, 28), CardArt.U(Ice), 4, ImDrawFlags.None, 2);
			if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(char.ToUpper(list[i][0]) + list[i][1..] + (on ? "" : unlocked != null ? " · behind a door of the advent calendar" : " · animated covers come with the Nova supporter badge"));
			if (click && on) cv.Bg = list[i];
		}
	}

	// your collection under the page: drag from here, or click = into the selected pocket
	private void DrawTray(string[] page, float height)
	{
		var a = _album!;
		var vs = a.Venues.Where(v => v.Cards.Concat(v.Secret).Any(c => Owned(c) > 0)).ToList();
		if (vs.Count == 0) { ImGui.TextColored(Muted, "You have no cards yet."); return; }
		var v = vs.FirstOrDefault(x => x.Slug == _trayVenue) ?? vs[0];
		_trayVenue = v.Slug;
		ImGui.SetNextItemWidth(240);
		if (ImGui.BeginCombo("##trayv", v.Name != "" ? v.Name : v.Slug))
		{
			foreach (var x in vs) if (ImGui.Selectable((x.Name != "" ? x.Name : x.Slug) + "##tv" + x.Slug, x == v)) _trayVenue = x.Slug;
			ImGui.EndCombo();
		}
		ImGui.SameLine();
		ImGui.Checkbox("Only cards that are still free", ref _trayLeft);
		var cards = v.Cards.Concat(v.Secret).Where(c => Owned(c) > 0).ToList();
		ImGui.BeginChild("##tray", new Vector2(0, Math.Max(100, height - ImGui.GetFrameHeightWithSpacing() - 4)));
		float w = 74, gap = 8, avail = ImGui.GetContentRegionAvail().X;
		int cols = Math.Max(1, (int)((avail + gap) / (w + gap)));
		var dl = ImGui.GetWindowDrawList();
		var opts = new CardArt.Opts { Time = Time, Desc = false };
		ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap + 6));
		int n = 0;
		foreach (var c in cards)
		{
			string r = v.Slug + "|" + c.Id;
			int left = Owned(c) - Used(r);
			if (_trayLeft && left <= 0) continue;
			if (n++ % cols != 0) ImGui.SameLine();
			ImGui.InvisibleButton("##tc" + r, new Vector2(w, w * CardArt.Ratio));
			if (!ImGui.IsItemVisible()) continue;
			Vector2 p = ImGui.GetItemRectMin();
			bool hov = ImGui.IsItemHovered();
			opts.Hover = hov && _drag == "" && left > 0;
			CardArt.Draw(dl, _tex, c, v, opts.Hover ? p - new Vector2(0, 2) : p, w, opts);
			if (left <= 0) dl.AddRectFilled(p, p + new Vector2(w, w * CardArt.Ratio), CardArt.U(new Vector4(0.02f, 0.03f, 0.05f, 0.7f)), w * 0.045f);
			// copies still free
			string cnt = left + "/" + Owned(c);
			Vector2 cp = p + new Vector2(w - CardArt.TextW(cnt, 12) - 8, -6);
			dl.AddRectFilled(cp - new Vector2(4, 1), cp + new Vector2(CardArt.TextW(cnt, 12) + 4, 14), CardArt.U(left > 0 ? new Vector4(0.91f, 0.93f, 0.96f, 1) : new Vector4(0.3f, 0.32f, 0.36f, 1)), 7);
			CardArt.Text(dl, cp, 12, new Vector4(0.04f, 0.05f, 0.08f, 1), cnt);
			if (hov && _drag == "") ImGui.SetTooltip(c.Name + (left > 0 ? "" : " – all your copies are in this binder"));
			if (left > 0 && _drag == "" && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 6)) { _drag = r; _dragFrom = -1; }
			if (left > 0 && ImGui.IsItemClicked())
			{
				int at = _edPocket >= 0 && _edPocket < 9 ? _edPocket : FirstEmpty(page);
				page[at] = r;
				// next empty pocket on the page
				int nx = Array.FindIndex(page, at + 1 < 9 ? at + 1 : 0, x => x == "");
				if (nx < 0) nx = Array.IndexOf(page, "");
				_edPocket = nx < 0 ? at : nx;
			}
		}
		ImGui.PopStyleVar();
		if (n == 0) ImGui.TextColored(Muted, "All your cards of this venue are in the binder.");
		ImGui.EndChild();
	}

	// ---------- server ----------
	private void SaveBinder(Binder b)
	{
		if (b.Name.Trim() == "") { _status = "Please give your binder a name."; return; }
		// empty pages at the end are not saved
		var pages = b.Pages.Select(p => p.ToArray()).ToList();
		while (pages.Count > 1 && pages[^1].All(x => x == "")) pages.RemoveAt(pages.Count - 1);
		var send = new { id = b.Id, name = b.Name.Trim(), cover = b.Cover.Out(), pages = pages, @public = b.Public };
		Run(async () =>
		{
			JsonElement r = await Sd("binderSave", send);
			var d = BindersData.Parse(r);
			string id = J.Str(r, "saved");
			await Services.Framework.RunOnFrameworkThread(() => { _bd = d; _bdAt = DateTime.UtcNow; _ed = null; _drag = ""; _bSel = id != "" ? id : b.Id; });
			Services.Chat.Print("[Sunset Showdown] Binder \"" + b.Name.Trim() + "\" saved.");
		});
	}

	private void DeleteBinder(string id) => Run(async () =>
	{
		var d = BindersData.Parse(await Sd("binderDelete", id));
		await Services.Framework.RunOnFrameworkThread(() => { _bd = d; _bdAt = DateTime.UtcNow; _bSel = ""; _delAsk = false; });
	});

	private void ClaimSet(SetBinder s) => Run(async () =>
	{
		JsonElement r = await Sd("binderClaim", s.Venue, s.Id);
		var d = BindersData.Parse(r);
		Card? card = r.TryGetProperty("card", out var c) && c.ValueKind == JsonValueKind.Object ? Card.Parse(c) : null;
		await Services.Framework.RunOnFrameworkThread(() => { _bd = d; _bdAt = DateTime.UtcNow; });
		Services.Chat.Print("[Sunset Showdown] Set binder \"" + s.Name + "\" complete!" + (card != null ? " New card: " + card.Name : ""));
		try { await LoadAlbumNow(); } catch (Exception e) { Services.Log.Info("album after claim: " + e.Message); }
		if (card != null)
			await Services.Framework.RunOnFrameworkThread(() =>
			{
				var v = _album?.Venues.FirstOrDefault(x => x.Slug == s.Venue);
				if (v != null) { _big = (card, v); _bigOpen = true; }
			});
	});

	// ====================== COVERS (like CardRender.html .cv-*) ======================
	private static Vector4 C(string hex) => CardArt.Hex(hex) ?? new Vector4(0.1f, 0.1f, 0.15f, 1);

	private void DrawCover(ImDrawListPtr dl, BinderCover cv, string name, Vector2 a, Vector2 size, double t)
	{
		Vector2 b = a + size;
		float r = Math.Max(2, size.X * 0.06f);
		dl.PushClipRect(a, b, true);
		uint U(Vector4 c) => CardArt.U(c);
		void Grad(Vector4 c1, Vector4 c2) => dl.AddRectFilledMultiColor(a, b, U(c1), U(CardArt.Mix(c1, c2, 0.5f)), U(c2), U(CardArt.Mix(c1, c2, 0.5f)));
		float ft = (float)t;
		switch (cv.Bg)
		{
			case "ice": Grad(C("#5fd3ff"), C("#1c5f9e")); break;
			case "ember": Grad(C("#ff9a3d"), C("#a8240f")); break;
			case "gold": Grad(C("#f7d774"), C("#a8741a")); break;
			case "rose": Grad(C("#ff9ecb"), C("#9b2f63")); break;
			case "forest": Grad(C("#6fcf8b"), C("#1d5b3a")); break;
			case "leather":
				Grad(C("#7a4a2a"), C("#3a2214"));
				for (float x = -size.Y; x < size.X; x += 5) dl.AddLine(new Vector2(a.X + x, b.Y), new Vector2(a.X + x + size.Y, a.Y), U(new Vector4(1, 1, 1, 0.03f)), 2);
				break;
			case "galaxy":
				dl.AddRectFilled(a, b, U(C("#140c2e")));
				Glow(dl, a + size * new Vector2(0.3f, 0.2f), size.X * 0.55f, C("#b56cff"));
				Glow(dl, a + size * new Vector2(0.75f, 0.7f), size.X * 0.5f, C("#3fd0ff"));
				break;
			case "aurora":
			{
				Vector4[] pal = { C("#0b3d4a"), C("#1fd1a5"), C("#3a7bff"), C("#9b4dff") };
				Vector4 P(float k) { k = (k % 1f + 1f) % 1f * pal.Length; int i = (int)k; return CardArt.Mix(pal[i % pal.Length], pal[(i + 1) % pal.Length], k - i); }
				float s = ft / 12f;
				dl.AddRectFilledMultiColor(a, b, U(P(s)), U(P(s + 0.25f)), U(P(s + 0.5f)), U(P(s + 0.75f)));
				Shine(dl, a, size, ft);
				break;
			}
			case "prism":
			{
				Vector4 P(float k) => CardArt.Mix(CardArt.HueColor(k), new Vector4(1, 1, 1, 1), 0.25f);
				float s = ft / 8f;
				dl.AddRectFilledMultiColor(a, b, U(P(s)), U(P(s + 0.17f)), U(P(s + 0.33f)), U(P(s + 0.5f)));
				Shine(dl, a, size, ft);
				break;
			}
			case "starfall":
				dl.AddRectFilledMultiColor(a, b, U(C("#0a0a1e")), U(C("#0a0a1e")), U(C("#3b2a7a")), U(C("#3b2a7a")));
				for (int i = 0; i < 22; i++)
				{
					float x = (i * 0.618034f) % 1f, sp = 0.04f + (i % 5) * 0.012f;
					float y = ((i * 0.381966f) + ft * sp) % 1f;
					float tw = 0.55f + 0.45f * (float)Math.Sin(ft * 2.3f + i);
					dl.AddCircleFilled(a + size * new Vector2(x, y), Math.Max(0.6f, size.X * (i % 4 == 0 ? 0.012f : 0.007f)), U(new Vector4(1, 0.97f, 0.9f, tw)));
				}
				Shine(dl, a, size, ft);
				break;
			case "inferno":
			{
				float f = 0.5f + 0.5f * (float)Math.Sin(ft * 2.0f);
				Vector4 bot = CardArt.Mix(C("#ff7a2f"), C("#ffd36a"), f * 0.6f);
				dl.AddRectFilledMultiColor(a, b, U(C("#2a0a06")), U(C("#2a0a06")), U(bot), U(bot));
				Glow(dl, new Vector2((a.X + b.X) / 2, b.Y + size.Y * 0.05f), size.X * (0.7f + 0.08f * f), C("#ffd36a"));
				for (int i = 0; i < 10; i++)
				{
					float x = (i * 0.618034f) % 1f, y = 1f - ((ft * (0.08f + (i % 3) * 0.03f) + i * 0.27f) % 1f);
					dl.AddCircleFilled(a + size * new Vector2(x, y), Math.Max(0.6f, size.X * 0.01f), U(new Vector4(1, 0.75f, 0.35f, y)));
				}
				Shine(dl, a, size, ft);
				break;
			}
			case "candycane":
				dl.AddRectFilled(a, b, U(C("#ffffff")));
				for (float x = -size.Y; x < size.X; x += size.X * 0.28f)
				{
					float w = size.X * 0.12f;
					dl.AddQuadFilled(new Vector2(a.X + x, b.Y), new Vector2(a.X + x + w, b.Y), new Vector2(a.X + x + w + size.Y, a.Y), new Vector2(a.X + x + size.Y, a.Y), U(C("#e8344a")));
					dl.AddQuadFilled(new Vector2(a.X + x + w * 1.4f, b.Y), new Vector2(a.X + x + w * 1.75f, b.Y), new Vector2(a.X + x + w * 1.75f + size.Y, a.Y), new Vector2(a.X + x + w * 1.4f + size.Y, a.Y), U(C("#2f9d5b")));
				}
				break;
			case "gingerbread":
				Grad(C("#c9874a"), C("#7a4320"));
				for (float x = a.X + size.X * 0.22f; x < b.X; x += size.X * 0.24f) dl.AddLine(new Vector2(x, a.Y), new Vector2(x, b.Y), U(new Vector4(1, 1, 1, 0.5f)), Math.Max(1, size.X * 0.02f));
				foreach (var (fx, fy) in new[] { (0.2f, 0.18f), (0.78f, 0.3f), (0.35f, 0.72f), (0.82f, 0.82f) }) dl.AddCircleFilled(a + size * new Vector2(fx, fy), Math.Max(1, size.X * 0.03f), U(new Vector4(1, 1, 1, 1)));
				break;
			case "snownight":
				dl.AddRectFilledMultiColor(a, b, U(C("#0b1430")), U(C("#0b1430")), U(C("#3d5c9a")), U(C("#3d5c9a")));
				foreach (var (fx, fy) in new[] { (0.15f, 0.2f), (0.6f, 0.12f), (0.85f, 0.38f), (0.35f, 0.45f), (0.72f, 0.62f), (0.5f, 0.3f) }) dl.AddCircleFilled(a + size * new Vector2(fx, fy), Math.Max(0.8f, size.X * 0.015f), U(new Vector4(1, 1, 1, 0.9f)));
				dl.AddCircleFilled(new Vector2(a.X + size.X * 0.3f, b.Y + size.Y * 0.18f), size.X * 0.55f, U(C("#f4f8ff")));
				dl.AddCircleFilled(new Vector2(a.X + size.X * 0.9f, b.Y + size.Y * 0.22f), size.X * 0.5f, U(C("#e3ecff")));
				break;
			default: Grad(C("#1d2440"), C("#0b0e1a")); break;
		}
		if (cv.Img != "")
		{
			CardArt.Picture(dl, _tex, cv.Img, cv.Pos, a, b, 0, ImDrawFlags.None, quiet: true);
			Vector2 m = new(a.X, a.Y + size.Y * 0.45f);
			dl.AddRectFilledMultiColor(m, b, 0, 0, U(new Vector4(0, 0, 0, 0.7f)), U(new Vector4(0, 0, 0, 0.7f)));
		}
		// spine
		float sw = Math.Max(3, size.X * 0.07f);
		dl.AddRectFilledMultiColor(a, new Vector2(a.X + sw, b.Y), U(new Vector4(0, 0, 0, 0.45f)), U(new Vector4(1, 1, 1, 0.1f)), U(new Vector4(1, 1, 1, 0.1f)), U(new Vector4(0, 0, 0, 0.45f)));
		// name + small line at the bottom
		if (size.X >= 60 && (cv.Title && name != "" || cv.Sub != ""))
		{
			float fs = Math.Clamp(size.X * 0.13f, 11, 30), ss = fs * 0.75f, pad = sw + size.X * 0.07f;
			var lines = cv.Title && name != "" ? CardArt.Wrap(name, fs, size.X - pad - 6, 3) : new List<string>();
			float y = b.Y - size.X * 0.08f - (cv.Sub != "" ? ss + 3 : 0) - lines.Count * (fs + 2);
			foreach (var l in lines) { CardArt.Text(dl, new Vector2(a.X + pad, y), fs, new Vector4(1, 1, 1, 1), l, true); y += fs + 2; }
			if (cv.Sub != "") CardArt.Text(dl, new Vector2(a.X + pad, y + 3), ss, new Vector4(1, 1, 1, 0.9f), CardArt.Fit(cv.Sub, ss, size.X - pad - 6), true);
		}
		dl.PopClipRect();
		dl.AddRect(a, b, U(new Vector4(1, 1, 1, 0.1f)), r, ImDrawFlags.None, 1);
	}

	private static void Glow(ImDrawListPtr dl, Vector2 c, float rad, Vector4 col)
	{
		for (int i = 6; i >= 1; i--) dl.AddCircleFilled(c, rad * i / 6f, CardArt.U(new Vector4(col.X, col.Y, col.Z, 0.09f)));
	}

	// the light that runs over the animated covers now and then
	private static void Shine(ImDrawListPtr dl, Vector2 a, Vector2 size, float t)
	{
		float k = (t % 4.5f) / 4.5f;
		if (k > 0.6f) return;
		float x = a.X + size.X * (1.5f - k / 0.6f * 2.1f), w = size.X * 0.25f;
		uint c = CardArt.U(new Vector4(1, 1, 1, 0.18f));
		dl.AddQuadFilled(new Vector2(x, a.Y), new Vector2(x + w, a.Y), new Vector2(x + w - size.Y * 0.3f, a.Y + size.Y), new Vector2(x - size.Y * 0.3f, a.Y + size.Y), c);
	}
}
