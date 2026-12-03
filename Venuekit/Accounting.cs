using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json;

namespace Venuekit;

// ====================== ACCOUNTING (owner only – same as Payroll → Accounting on venuekit.club) ======================
// The account balance, this month's income / expenses / payouts, the year by month – and quick entries.
public sealed partial class Plugin
{
	private sealed class AccEntry { public string type = "", id = "", date = "", category = "", note = "", by = ""; public double amount, balance; }
	private sealed class AccMonth
	{
		public string month = "", title = "", currency = "", today = "";
		public double balance, opening;
		public List<string> categories = new();
		public List<AccEntry> entries = new();
		public List<(string cat, double sum)> summary = new();
		public List<(string month, double inc, double outg)> byMonth = new();
	}

	private AccMonth? _acc;
	private string _accSlug = "";
	private DateTime _accAt = DateTime.MinValue;
	private string _accCat = "", _accAmt = "", _accNote = "", _accDate = "", _accDel = "";

	private bool CanAcc() { Link? v = Viewed; return v != null && L(v).info?.canAcc == true; }

	private static AccMonth ParseAcc(JsonElement r)
	{
		double N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
		var a = new AccMonth { month = Str(r, "month"), title = Str(r, "title"), currency = Str(r, "currency"), today = Str(r, "today"), balance = N(r, "balance"), opening = N(r, "opening") };
		if (r.TryGetProperty("categories", out var cs) && cs.ValueKind == JsonValueKind.Array) foreach (var c in cs.EnumerateArray()) a.categories.Add(c.GetString() ?? "");
		if (r.TryGetProperty("entries", out var es) && es.ValueKind == JsonValueKind.Array)
			foreach (var x in es.EnumerateArray())
				a.entries.Add(new AccEntry { type = Str(x, "type"), id = Str(x, "id"), date = Str(x, "date"), category = Str(x, "category"), note = Str(x, "note"), by = Str(x, "by"), amount = N(x, "amount"), balance = N(x, "balance") });
		if (r.TryGetProperty("summary", out var sm) && sm.ValueKind == JsonValueKind.Object)
			foreach (var p in sm.EnumerateObject()) a.summary.Add((p.Name, p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetDouble() : 0));
		if (r.TryGetProperty("byMonth", out var bm) && bm.ValueKind == JsonValueKind.Object)
			foreach (var p in bm.EnumerateObject().OrderBy(p => p.Name)) a.byMonth.Add((p.Name, N(p.Value, "in"), N(p.Value, "out")));
		return a;
	}

	private static string ShiftMonth(string m, int d)
	{
		if (!DateTime.TryParseExact(m + "-01", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var t)) return "";
		return t.AddMonths(d).ToString("yyyy-MM");
	}

	private void LoadAcc(Link l, string month)
	{
		_accSlug = l.Slug; _accAt = DateTime.UtcNow;
		Run(async () =>
		{
			var a = ParseAcc(await _api.Call("plugStaffAccounting", l.Slug, l.Key, month));
			await Services.Framework.RunOnFrameworkThread(() => { _acc = a; if (_accDate == "") _accDate = a.today; });
		});
	}

	private void AddAcc(Link l)
	{
		var a = _acc;
		if (a == null) return;
		string amt = _accAmt.Replace(".", "").Replace(",", "").Replace("'", "").Replace(" ", "").Trim();
		if (!long.TryParse(amt, out long n) || n == 0) { _status = "Please enter an amount (with − in front for expenses)."; return; }
		var d = new { date = _accDate != "" ? _accDate : a.today, category = _accCat != "" ? _accCat : a.categories.FirstOrDefault() ?? "", amount = n, note = _accNote.Trim() };
		Run(async () =>
		{
			var r = ParseAcc(await _api.Call("plugStaffAccAdd", l.Slug, l.Key, a.month, d));
			await Services.Framework.RunOnFrameworkThread(() => { _acc = r; _accAmt = ""; _accNote = ""; _status = ""; });
		});
	}

	private void DelAcc(Link l, string id)
	{
		var a = _acc;
		if (a == null) return;
		Run(async () =>
		{
			var r = ParseAcc(await _api.Call("plugStaffAccDel", l.Slug, l.Key, a.month, id));
			await Services.Framework.RunOnFrameworkThread(() => { _acc = r; _accDel = ""; });
		});
	}

	private static Vector4 Red => new(1f, 0.45f, 0.45f, 1f);
	private static Vector4 Sign(double v) => v < 0 ? Red : v > 0 ? Good : Muted;

	private void DrawAccounting()
	{
		Link? l = Viewed;
		if (l == null) return;
		if (_accSlug != l.Slug) { _acc = null; _accDate = ""; LoadAcc(l, ""); }
		else if (_acc != null && !_busy && DateTime.UtcNow - _accAt > TimeSpan.FromSeconds(60)) LoadAcc(l, _acc.month);   // stays in sync with the website
		var a = _acc;
		if (a == null) { ImGui.TextColored(Muted, _busy ? "Loading..." : "Could not load the accounting."); if (!_busy && ImGui.SmallButton("Try again##acc0")) LoadAcc(l, ""); return; }
		string cur = a.currency;

		// balance – big and always on top
		ImGui.TextColored(Muted, "Account balance now");
		ImGui.SetWindowFontScale(1.6f);
		ImGui.TextColored(a.balance < 0 ? Red : Ice, Gil(a.balance, cur));
		ImGui.SetWindowFontScale(1f);

		// month
		if (_busy) ImGui.BeginDisabled();
		if (ImGui.SmallButton("<##am")) LoadAcc(l, ShiftMonth(a.month, -1));
		ImGui.SameLine();
		ImGui.TextColored(Ice, a.title);
		ImGui.SameLine();
		if (ImGui.SmallButton(">##an")) LoadAcc(l, ShiftMonth(a.month, 1));
		ImGui.SameLine();
		if (ImGui.SmallButton("Refresh##ar")) LoadAcc(l, a.month);
		if (_busy) ImGui.EndDisabled();

		// add income or expense
		ImGui.Spacing();
		ImGui.TextColored(Ice, "Add income or expense");
		if (_accCat == "" || !a.categories.Contains(_accCat)) _accCat = a.categories.FirstOrDefault() ?? "";
		ImGui.SetNextItemWidth(110);
		if (ImGui.BeginCombo("##acat", _accCat))
		{
			foreach (var c in a.categories) if (ImGui.Selectable(c, c == _accCat)) _accCat = c;
			ImGui.EndCombo();
		}
		ImGui.SameLine();
		ImGui.SetNextItemWidth(130);
		ImGui.InputTextWithHint("##aamt", "Amount (− = expense)", ref _accAmt, 16);
		ImGui.SameLine();
		ImGui.SetNextItemWidth(90);
		ImGui.InputTextWithHint("##adate", "yyyy-mm-dd", ref _accDate, 10);
		ImGui.SetNextItemWidth(WrapW - 60);
		ImGui.InputTextWithHint("##anote", "Note (optional)", ref _accNote, 200);
		ImGui.SameLine();
		if (_busy) ImGui.BeginDisabled();
		if (ImGui.Button("Add##aadd")) AddAcc(l);
		if (_busy) ImGui.EndDisabled();

		// this month
		ImGui.Spacing();
		ImGui.TextColored(Ice, "This month");
		ImGui.SameLine();
		ImGui.TextColored(Muted, "· opening balance " + Gil(a.opening, cur));
		foreach (var (cat, sum) in a.summary)
		{
			ImGui.Text(cat);
			ImGui.SameLine(160);
			ImGui.TextColored(Sign(sum), (sum > 0 ? "+" : "") + Gil(sum, cur));
		}
		double net = a.summary.Sum(x => x.sum);
		ImGui.TextColored(Muted, "Result");
		ImGui.SameLine(160);
		ImGui.TextColored(Sign(net), (net > 0 ? "+" : "") + Gil(net, cur));

		// the year by month
		if (a.byMonth.Count > 0 && ImGui.CollapsingHeader(a.month[..4] + " by month##ay"))
			foreach (var (m, inc, outg) in a.byMonth)
			{
				ImGui.TextColored(m == a.month ? Ice : Muted, m);
				ImGui.SameLine(80);
				ImGui.TextColored(Good, "+" + Gil(inc, cur));
				ImGui.SameLine(220);
				ImGui.TextColored(Red, Gil(outg, cur));
			}

		// entries (newest first)
		ImGui.Spacing();
		ImGui.TextColored(Ice, "Entries");
		if (a.entries.Count == 0) ImGui.TextColored(Muted, "No entries this month.");
		int n = 0;
		foreach (var e in a.entries)
		{
			ImGui.TextColored(Muted, e.date.Length >= 10 ? e.date[5..] : e.date);
			ImGui.SameLine();
			ImGui.Text(e.category);
			ImGui.SameLine();
			ImGui.TextColored(e.amount < 0 ? Red : Good, (e.amount > 0 ? "+" : "") + Gil(e.amount, cur));
			ImGui.SameLine();
			ImGui.TextColored(Muted, "= " + Gil(e.balance, cur));
			if (e.type == "income" && e.id != "")
			{
				ImGui.SameLine();
				if (_busy) ImGui.BeginDisabled();
				if (_accDel != e.id) { if (ImGui.SmallButton("x##ad" + n)) _accDel = e.id; if (ImGui.IsItemHovered()) ImGui.SetTooltip("Delete this entry"); }
				else
				{
					if (ImGui.SmallButton("Delete##ady" + n)) DelAcc(l, e.id);
					ImGui.SameLine();
					if (ImGui.SmallButton("Keep##adn" + n)) _accDel = "";
				}
				if (_busy) ImGui.EndDisabled();
			}
			if (e.note != "" || e.by != "")
			{
				ImGui.Indent(16);
				ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW);
				ImGui.TextColored(Muted, e.note + (e.note != "" && e.by != "" ? " · " : "") + (e.by != "" ? "by " + e.by : ""));
				ImGui.PopTextWrapPos();
				ImGui.Unindent(16);
			}
			n++;
		}
		ImGui.Spacing();
		Wrapped(Muted, "Same accounting as on venuekit.club (Payroll > Accounting). Payouts appear here by themselves when you mark them paid; gil your staff receive in trades at the venue is added by their plugins.");
	}
}
