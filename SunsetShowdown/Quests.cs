using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// ====================== WEEKLY QUESTS ======================
// 3 quests a week (easy / medium / hard), counted on venuekit.club at the end of every match against another player.
// Rewards: the official Venuekit cards; duplicates turn into Stardust, Stardust buys a missing card.
internal sealed class QuestItem { public string Id = "", Tier = "", Text = ""; public int N, V; public bool Done; }
internal sealed class QuestCard { public string Id = "", Name = "", Rar = ""; public bool Owned; }
internal sealed class QuestData
{
	public int OppMax = 5, BdEasy = 5, BdMed = 10, BdHard = 20;
	public bool Ready; public int Min, Have, PerWeek, Unlocked, Claimed, Claimable, Dust; public long Ends; public string ElWeek = "";
	public List<QuestItem> Quests = new(); public List<QuestCard> Cards = new(); public Dictionary<string, int> Cost = new();
	public static QuestData Parse(JsonElement r)
	{
		var d = new QuestData
		{
			Ready = J.Bool(r, "ready"), Min = J.Int(r, "min"), Have = J.Int(r, "have"), PerWeek = J.Int(r, "perWeek"), Unlocked = J.Int(r, "unlocked"),
			Claimed = J.Int(r, "claimed"), Claimable = J.Int(r, "claimable"), Dust = J.Int(r, "dust"), Ends = (long)J.Num(r, "ends"), ElWeek = J.Str(r, "elWeek"),
		};
		if (r.TryGetProperty("quests", out var qs) && qs.ValueKind == JsonValueKind.Array)
			foreach (var q in qs.EnumerateArray()) d.Quests.Add(new QuestItem { Id = J.Str(q, "id"), Tier = J.Str(q, "tier"), Text = J.Str(q, "text"), N = J.Int(q, "n"), V = J.Int(q, "v"), Done = J.Bool(q, "done") });
		if (r.TryGetProperty("cards", out var cs) && cs.ValueKind == JsonValueKind.Array)
			foreach (var c in cs.EnumerateArray()) d.Cards.Add(new QuestCard { Id = J.Str(c, "id"), Name = J.Str(c, "name"), Rar = J.Str(c, "vkr"), Owned = J.Bool(c, "owned") });
		d.OppMax = Math.Max(1, J.Int(r, "oppMax"));
		if (r.TryGetProperty("betaDust", out var bd) && bd.ValueKind == JsonValueKind.Object) { d.BdEasy = J.Int(bd, "easy"); d.BdMed = J.Int(bd, "medium"); d.BdHard = J.Int(bd, "hard"); }
		if (r.TryGetProperty("cost", out var co) && co.ValueKind == JsonValueKind.Object)
			foreach (var p in co.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) d.Cost[p.Name] = p.Value.GetInt32();
		return d;
	}
}

public sealed partial class Plugin
{
	private QuestData? _quests;
	private DateTime _questsAt = DateTime.MinValue;
	private bool _questsBusy;
	private string _questMsg = "";
	private static readonly Vector4 QEasy = new(0.5f, 0.86f, 1f, 1f), QMed = new(1f, 0.69f, 0.44f, 1f), QHard = new(0.83f, 0.69f, 1f, 1f);

	private void LoadQuests()
	{
		if (_questsBusy) return;
		_questsBusy = true; _questsAt = DateTime.UtcNow;
		Task.Run(async () =>
		{
			try { var d = QuestData.Parse(await Sd("sdQuests")); await Services.Framework.RunOnFrameworkThread(() => _quests = d); }
			catch (Exception e) { Services.Log.Info("quests: " + e.Message); }
			finally { _questsBusy = false; }
		});
	}

	private static string ElName(string k) => k switch { "electricity" => "Electricity", "fire" => "Fire", "water" => "Water", "nature" => "Nature", "sun" => "Sun", "moon" => "Moon", "anomaly" => "Anomaly", _ => k };
	private static string Left(long ends)
	{
		long s = Math.Max(0, ends - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60;
		return d > 0 ? $"{d}d {h}h" : h > 0 ? $"{h}h {m}m" : $"{m}m";
	}

	private void QuestAction(string fn, params object?[] args) => Run(async () =>
	{
		var r = await Sd(fn, args);
		string name = r.TryGetProperty("card", out var c) ? J.Str(c, "name") : "";
		string msg = J.Bool(r, "dup") ? $"Duplicate {name} – +{J.Int(r, "dust")} Stardust." : $"New Venuekit card: {name}! It's in your album.";
		var d = r.TryGetProperty("quests", out var q) ? QuestData.Parse(q) : null;
		await Services.Framework.RunOnFrameworkThread(() => { _questMsg = msg; if (d != null) _quests = d; _album = null; });
	});

	private void DrawQuests()
	{
		if ((_quests == null && DateTime.UtcNow - _questsAt > TimeSpan.FromSeconds(30)) || DateTime.UtcNow - _questsAt > TimeSpan.FromMinutes(2)) LoadQuests();
		var q = _quests;
		if (q == null) return;
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Fire, "Weekly quests");
		ImGui.SameLine();
		ImGui.TextColored(Muted, "· new quests in " + Left(q.Ends));
		ImGui.SameLine();
		ImGui.TextColored(QHard, $"· {q.Dust} Stardust");
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stardust: you get it for duplicate Venuekit cards – trade it for a card you are missing.");
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(300, ImGui.GetContentRegionAvail().X - 10));
		ImGui.TextColored(Muted, "Play against other players and earn the official Venuekit cards. Matches against the computer don't count.");
		ImGui.TextColored(Muted, "(?) How matches count");
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("- Only matches against other players count, never against the computer.\n" + (q.Ready ? $"- At most {q.OppMax} matches against the same opponent count per week.\n" : $"- Until the start, every match against a player counts. Then: at most {q.OppMax} matches against the same opponent per week.\n") + "- If you give up, the match does not count for you.\n- If someone gives up before round 3, it counts for nobody.\n- New quests every Monday at 00:00 UTC.");
		if (!q.Ready)
		{
			ImGui.TextColored(new Vector4(1f, 0.75f, 0.3f, 1f), $"Coming soon – the rewards start when there are {q.Min} Venuekit cards ({q.Have} so far). Your progress already counts!");
			ImGui.TextColored(new Vector4(0.8f, 0.65f, 1f, 1f), $"Thank you for testing: until the start, every finished quest gives you Stardust – easy {q.BdEasy}, medium {q.BdMed}, hard {q.BdHard}.");
			ImGui.TextColored(Muted, "Supporters: design your own card on venuekit.club/cards (album tab \"Your Venuekit card\").");
		}
		ImGui.PopTextWrapPos();
		if (ImGui.BeginTable("quests", 3, ImGuiTableFlags.SizingFixedFit))
		{
			ImGui.TableSetupColumn("t", ImGuiTableColumnFlags.WidthFixed, 60);
			ImGui.TableSetupColumn("q", ImGuiTableColumnFlags.WidthStretch);
			ImGui.TableSetupColumn("n", ImGuiTableColumnFlags.WidthFixed, 50);
			foreach (var x in q.Quests)
			{
				ImGui.TableNextRow();
				ImGui.TableNextColumn();
				ImGui.TextColored(x.Tier == "easy" ? QEasy : x.Tier == "medium" ? QMed : QHard, x.Tier == "easy" ? "EASY" : x.Tier == "medium" ? "MEDIUM" : "HARD");
				ImGui.TableNextColumn();
				string text = x.Id == "elweek" ? $"Win a match with a {ElName(q.ElWeek)} card (element of the week)" : x.Text;
				if (x.Done) ImGui.TextColored(Good, "[done] " + text); else ImGui.TextUnformatted(text);
				if (x.Done) ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.24f, 0.86f, 0.59f, 1f));
				ImGui.ProgressBar(x.N > 0 ? (float)x.V / x.N : 0, new Vector2(-1, 5), "");
				if (x.Done) ImGui.PopStyleColor();
				ImGui.TableNextColumn();
				ImGui.TextUnformatted($"{x.V} / {x.N}");
			}
			ImGui.EndTable();
		}
		if (!q.Ready) return;
		ImGui.TextColored(Muted, $"This week: {q.PerWeek} Venuekit card(s) – {q.Unlocked} unlocked, {q.Claimed} claimed");
		if (q.Claimable > 0)
		{
			ImGui.SameLine();
			if (ImGui.Button("Claim your card" + (q.Claimable > 1 ? $" ({q.Claimable})" : "")) && !_busy) QuestAction("sdQuestClaim");
		}
		if (_questMsg != "") ImGui.TextColored(Good, _questMsg);
		var miss = q.Cards.Where(c => !c.Owned).ToList();
		if (ImGui.CollapsingHeader($"Trade Stardust for a card ({q.Cards.Count - miss.Count} of {q.Cards.Count} collected)##sqcraft"))
		{
			if (miss.Count == 0) ImGui.TextColored(Muted, "You have all Venuekit cards – congratulations!");
			foreach (var c in miss)
			{
				int cost = q.Cost.TryGetValue(c.Rar, out int v) ? v : 0;
				ImGui.TextColored(c.Rar == "nova" ? QMed : c.Rar == "blaze" ? Fire : QEasy, c.Rar.ToUpperInvariant());
				ImGui.SameLine(70);
				ImGui.TextUnformatted(c.Name);
				ImGui.SameLine(260);
				bool can = q.Dust >= cost;
				if (!can) ImGui.BeginDisabled();
				if (ImGui.SmallButton($"{cost} Stardust##sq{c.Id}") && !_busy) QuestAction("sdQuestCraft", c.Id);
				if (!can) ImGui.EndDisabled();
			}
		}
	}
}
