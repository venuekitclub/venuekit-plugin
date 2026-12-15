using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.ContextMenu;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Venuekit;

// 🎁 hand out a booster pack: right-click a guest → "Give a booster pack (Venuekit)" → a small window → only on your click
// the plugin gets a new single-use code from venuekit.club and sends it as /tell, or copies it. The guest's name never goes to the server.
// Who may: the owner ticks it on venuekit.club → Plugin → "Give boosters" (owner and managers always may).
public sealed partial class Plugin
{
	private string _boostName = "", _boostWorld = "", _boostCode = "", _boostUrl = "", _boostMsg = "", _boostSlug = "";
	private bool _boostOpen;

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
				OnClicked = _ => { _boostName = name; _boostWorld = world; _boostCode = ""; _boostUrl = ""; _boostMsg = ""; _boostSlug = links[0].Slug; _boostOpen = true; },
			});
		}
		catch (Exception e) { Services.Log.Info("menu: " + e.Message); }
	}

	private void BoosterGet(Action<string, string, string> then)
	{
		var l = BoostLinks().FirstOrDefault(x => x.Slug == _boostSlug) ?? BoostLinks().FirstOrDefault();
		if (l == null) { _boostMsg = "Your venue has not allowed you to give booster packs."; return; }
		Run(async () =>
		{
			JsonElement r = await _api.Call("plugStaffBooster", l.Slug, l.Key);
			string code = r.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "", url = r.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
			string venue = r.TryGetProperty("venue", out var v) ? v.GetString() ?? "" : "", pack = r.TryGetProperty("pack", out var pk) ? pk.GetString() ?? "" : "";
			await Services.Framework.RunOnFrameworkThread(() => { _boostCode = code; _boostUrl = url; then(code, venue, pack); });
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
			if (_busy) ImGui.BeginDisabled();
			if (ImGui.Button("Send the code as /tell"))
				BoosterGet((code, venue, pack) =>
				{
					string to = $"/tell {_boostName}@{_boostWorld} ";
					string what = pack != "" && !pack.Equals("Base pack", StringComparison.OrdinalIgnoreCase) ? $"a \"{pack}\" booster pack" : "a booster pack";
					SendOne(to + $"{char.ToUpper(what[0]) + what[1..]} for you from {(venue != "" ? venue : "us")}! Your code: {code} – open it at venuekit.club/cards");
					_boostMsg = "Sent to " + _boostName + ".";
				});
			ImGui.SameLine();
			if (ImGui.Button("Only copy the code"))
				BoosterGet((code, venue, pack) => { ImGui.SetClipboardText(code); _boostMsg = "Copied – paste it where you like."; });
			if (_busy) ImGui.EndDisabled();
		}
		else
		{
			ImGui.TextColored(new Vector4(1f, 0.8f, 0.35f, 1f), "Code: " + _boostCode);
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy")) { ImGui.SetClipboardText(_boostCode); _boostMsg = "Copied."; }
			ImGui.SameLine();
			if (ImGui.SmallButton("Copy link")) { ImGui.SetClipboardText(_boostUrl); _boostMsg = "Link copied."; }
		}
		if (_boostMsg != "") ImGui.TextColored(new Vector4(0.45f, 0.9f, 0.55f, 1f), _boostMsg);
		if (_status != "" && _boostCode == "") ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), _status);
		ImGui.End();
	}
}
