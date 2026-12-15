using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.ContextMenu;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;

namespace Venuekit;

// 🎁 hand out a booster pack: right-click a guest → "Give a booster pack (Venuekit)" → a small window → only on your click
// the plugin gets a new single-use code from venuekit.club and sends it as /tell, or copies it. The guest's name never goes to the server.
// Who may: the owner ticks it on venuekit.club → Plugin → "Give boosters" (owner and managers always may).
public sealed partial class Plugin
{
	private string _boostName = "", _boostWorld = "", _boostCode = "", _boostUrl = "", _boostMsg = "", _boostSlug = "";
	private bool _boostOpen;
	private int _boostCount = 1;
	private List<string> _boostCodes = new();

	// the venues you may give boosters for. Works everywhere (not only inside the venue): the venue you stand in first,
	// then the one whose ward / garden you are in, then the others
	private List<Link> BoostLinks()
	{
		var all = _cfg.Links.Where(l => L(l).info?.canBooster == true).ToList();
		var first = Active ?? DoorLink;
		if (first != null && all.Remove(first)) all.Insert(0, first);
		return all;
	}

	private void OnMenu(IMenuOpenedArgs args)
	{
		try
		{
			if (args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault t) return;
			var links = BoostLinks();
			if (links.Count == 0) return;
			string name = t.TargetName ?? "", world = t.TargetHomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (name == "" || world == "") return;
			args.AddMenuItem(new MenuItem
			{
				Name = "Give a booster pack",
				PrefixChar = 'V',
				OnClicked = _ => { _boostName = name; _boostWorld = world; _boostCode = ""; _boostUrl = ""; _boostMsg = ""; _boostCodes = new(); _boostCount = 1; _boostSlug = links[0].Slug; _boostOpen = true; },
			});
		}
		catch (Exception e) { Services.Log.Info("menu: " + e.Message); }
	}

	private void BoosterGet(Action<List<string>, string, string> then)
	{
		var l = BoostLinks().FirstOrDefault(x => x.Slug == _boostSlug) ?? BoostLinks().FirstOrDefault();
		if (l == null) { _boostMsg = "Your venue has not allowed you to give booster packs."; return; }
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffBooster", l.Slug, l.Key, _boostCount);
			string code = r.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "", url = r.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
			string venue = r.TryGetProperty("venue", out var v) ? v.GetString() ?? "" : "", pack = r.TryGetProperty("pack", out var pk) ? pk.GetString() ?? "" : "";
			var codes = new List<string>();
			if (r.TryGetProperty("codes", out var cs) && cs.ValueKind == JsonValueKind.Array) foreach (var x in cs.EnumerateArray()) codes.Add(x.GetString() ?? "");
			if (codes.Count == 0 && code != "") codes.Add(code);
			await Services.Framework.RunOnFrameworkThread(() => { _boostCode = code; _boostUrl = url; _boostCodes = codes; then(codes, venue, pack); });
		});
	}

	private void DrawBooster()
	{
		if (!_boostOpen) return;
		ImGui.SetNextWindowSize(new Vector2(380, 0), ImGuiCond.Appearing);
		if (!ImGui.Begin("Give a booster pack###vk-booster", ref _boostOpen, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)) { ImGui.End(); return; }
		ImGui.TextUnformatted($"For {_boostName} @ {_boostWorld}");
		var links = BoostLinks();
		if (links.Count > 1 && _boostCode == "")
		{   // several venues: pick which one the pack is from
			ImGui.SetNextItemWidth(220);
			var cur = links.FirstOrDefault(x => x.Slug == _boostSlug) ?? links[0];
			if (ImGui.BeginCombo("From##bvenue", L(cur).info?.venue ?? cur.Slug))
			{
				foreach (var x in links) if (ImGui.Selectable((L(x).info?.venue ?? x.Slug) + "##bv" + x.Slug, x.Slug == cur.Slug)) _boostSlug = x.Slug;
				ImGui.EndCombo();
			}
		}
		ImGui.TextColored(new Vector4(0.65f, 0.65f, 0.7f, 1f), "One booster pack – the pack your venue chose on venuekit.club. The code works once.");
		ImGui.Spacing();
		if (_boostCode == "")
		{
			// how many packs this guest gets – one code each, one /tell each (a few seconds apart, so the game sends them all)
			ImGui.SetNextItemWidth(110);
			if (ImGui.InputInt("Packs##bcount", ref _boostCount)) _boostCount = Math.Clamp(_boostCount, 1, 100);
			ImGui.SameLine(); ImGui.TextColored(new Vector4(0.65f, 0.65f, 0.7f, 1f), "(1–100)");
			if (_busy) ImGui.BeginDisabled();
			if (ImGui.Button("Send the code as /tell"))
				BoosterGet((codes, venue, pack) =>
				{
					string to = $"/tell {_boostName}@{_boostWorld} ";
					string what = pack != "" && !pack.Equals("Base pack", StringComparison.OrdinalIgnoreCase) ? $"\"{pack}\" booster pack" : "booster pack";
					string from = venue != "" ? venue : "us";
					var msgs = new List<string>();
					if (codes.Count == 1) msgs.Add(to + $"A {what} for you from {from}! Your code: {codes[0]} – open it at venuekit.club/cards");
					else
					{
						// one message with the pack, then the codes – 5 per message, "1/2", "2/2" … if there are more than 5
						string name = pack != "" && !pack.Equals("Base pack", StringComparison.OrdinalIgnoreCase) ? $"\"{pack}\"" : "Booster pack";
						msgs.Add(to + $"{name} ×{codes.Count} for you from {from} – open them at https://venuekit.club/cards – here are your codes:");
						int parts = (codes.Count + 4) / 5;
						for (int i = 0; i < parts; i++)
							msgs.Add(to + (parts > 1 ? $"({i + 1}/{parts}) " : "") + string.Join(" / ", codes.Skip(i * 5).Take(5)));
					}
					string who = _boostName;
					_boostMsg = codes.Count == 1 ? "Sent to " + who + "." : $"Sending {codes.Count} codes to {who} …";
					Task.Run(async () =>
					{
						for (int i = 0; i < msgs.Count; i++)
						{
							if (i > 0) await Task.Delay(2500);              // a little pause – the game drops chat messages that come too fast
							string m = msgs[i];
							await Services.Framework.RunOnFrameworkThread(() => SendOne(m));
						}
						if (msgs.Count > 1) _boostMsg = $"Sent {msgs.Count} codes to {who}.";
					});
				});
			ImGui.SameLine();
			if (ImGui.Button("Only copy the code"))
				BoosterGet((codes, venue, pack) => { ImGui.SetClipboardText(string.Join(" ", codes)); _boostMsg = codes.Count == 1 ? "Copied – paste it where you like." : $"{codes.Count} codes copied – paste them where you like."; });
			if (_busy) ImGui.EndDisabled();
		}
		else
		{
			ImGui.TextColored(new Vector4(1f, 0.8f, 0.35f, 1f), (_boostCodes.Count > 1 ? "Codes: " : "Code: ") + string.Join("  ", _boostCodes.Count > 0 ? _boostCodes : new List<string> { _boostCode }));
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy")) { ImGui.SetClipboardText(string.Join(" ", _boostCodes.Count > 0 ? _boostCodes : new List<string> { _boostCode })); _boostMsg = "Copied."; }
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy link")) { ImGui.SetClipboardText(_boostUrl); _boostMsg = "Link copied."; }
		}
		if (_boostMsg != "") ImGui.TextColored(new Vector4(0.45f, 0.9f, 0.55f, 1f), _boostMsg);
		if (_status != "" && _boostCode == "") ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), _status);
		ImGui.End();
	}
}
