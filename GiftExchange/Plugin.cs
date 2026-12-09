using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System.Numerics;
using System.Security.Cryptography;

namespace GiftExchange;

// Gift Exchange (Secret Santa) – /gift
//  • the host collects the gifts: person + item (name from the target or the right-click menu)
//  • draw: every gift goes to a random person who also gave one – never their own (a derangement)
//  • hand out: who gets what, target the person, tick off, copy the list
// Everything stays on this PC (plugin settings). No server, no chat messages.

internal sealed class Services
{
	[PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
	[PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
	[PluginService] public static IChatGui Chat { get; private set; } = null!;
	[PluginService] public static IPluginLog Log { get; private set; } = null!;
	[PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
	[PluginService] public static ITargetManager TargetManager { get; private set; } = null!;
	[PluginService] public static IContextMenu ContextMenu { get; private set; } = null!;
}

[Serializable]
public sealed class Gift
{
	public string Name = "";      // who gave it
	public string World = "";
	public string Item = "";
	public int To = -1;           // index of the person who gets it (after the draw)
	public bool Given;            // handed over
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
	public int Version { get; set; } = 1;
	public string Title = "Gift Exchange";
	public List<Gift> Gifts = new();
	public bool Drawn;
	public string DrawnAt = "";
	public bool ShowResult = true;
}

public sealed class Plugin : IDalamudPlugin
{
	private static readonly string[] Commands = { "/gift", "/giftexchange" };
	private static readonly Vector4 Red = new(1f, 0.45f, 0.45f, 1), Green = new(0.45f, 0.95f, 0.6f, 1), Gold = new(1f, 0.82f, 0.4f, 1), Muted = new(0.65f, 0.67f, 0.72f, 1);

	private readonly Configuration _cfg;
	private bool _open;
	private string _name = "", _world = "", _item = "", _msg = "";
	private int _edit = -1;

	public Plugin(IDalamudPluginInterface pi)
	{
		pi.Create<Services>();
		Configuration? c = null;
		try { c = pi.GetPluginConfig() as Configuration; } catch (Exception e) { Services.Log.Warning("Settings could not be read: " + e.Message); }
		_cfg = c ?? new Configuration();
		foreach (string cmd in Commands)
			Services.CommandManager.AddHandler(cmd, new CommandInfo((_, _) => _open = !_open) { HelpMessage = "Open the gift exchange (Secret Santa).", ShowInHelp = cmd == "/gift" });
		Services.PluginInterface.UiBuilder.Draw += Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi += Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi += Toggle;
		Services.ContextMenu.OnMenuOpened += OnMenu;
	}

	public void Dispose()
	{
		Services.ContextMenu.OnMenuOpened -= OnMenu;
		Services.PluginInterface.UiBuilder.Draw -= Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi -= Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
		foreach (string cmd in Commands) Services.CommandManager.RemoveHandler(cmd);
	}

	private void Toggle() => _open = !_open;
	private void Save() { try { Services.PluginInterface.SavePluginConfig(_cfg); } catch (Exception e) { Services.Log.Warning("save: " + e.Message); } }
	private static string Who(Gift g) => g.World != "" ? g.Name + " @ " + g.World : g.Name;
	private int Find(string name, string world) => _cfg.Gifts.FindIndex(g => g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) && (world == "" || g.World == "" || g.World.Equals(world.Trim(), StringComparison.OrdinalIgnoreCase)));

	// right-click a player → take their name
	private void OnMenu(IMenuOpenedArgs args)
	{
		try
		{
			if (args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault t) return;
			string name = t.TargetName ?? "", world = t.TargetHomeWorld.ValueNullable?.Name.ExtractText() ?? "";
			if (name == "") return;
			args.AddMenuItem(new MenuItem
			{
				Name = "Add to Gift Exchange",
				PrefixChar = 'G',
				OnClicked = _ => { _name = name; _world = world; _open = true; _msg = $"{name} – now type the item and press Add."; },
			});
		}
		catch (Exception e) { Services.Log.Info("menu: " + e.Message); }
	}

	private void UseTarget()
	{
		if (Services.TargetManager.Target is IPlayerCharacter pc)
		{
			_name = pc.Name.TextValue; _world = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? ""; _msg = "";
		}
		else _msg = "Target a player first.";
	}

	// target a player by name (if they are near) – for the trade
	private void TargetPerson(Gift g)
	{
		foreach (var o in Services.ObjectTable)
			if (o is IPlayerCharacter pc && pc.Name.TextValue.Equals(g.Name, StringComparison.OrdinalIgnoreCase) && (g.World == "" || (pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "") == g.World))
			{ Services.TargetManager.Target = pc; _msg = ""; return; }
		_msg = $"{g.Name} is not near you.";
	}

	// every gift to someone else: shuffle until nobody gets their own gift (needs at least 2 people)
	private void DrawLots()
	{
		int n = _cfg.Gifts.Count;
		if (n < 2) { _msg = "You need at least 2 people."; return; }
		var p = Enumerable.Range(0, n).ToArray();
		for (int tries = 0; tries < 1000; tries++)
		{
			for (int i = n - 1; i > 0; i--) { int j = RandomNumberGenerator.GetInt32(i + 1); (p[i], p[j]) = (p[j], p[i]); }
			if (Enumerable.Range(0, n).All(i => p[i] != i)) break;
		}
		for (int i = 0; i < n; i++) { _cfg.Gifts[i].To = p[i]; _cfg.Gifts[i].Given = false; }
		_cfg.Drawn = true; _cfg.DrawnAt = DateTime.Now.ToString("dd.MM. HH:mm");
		_msg = "Drawn! Nobody gets their own gift.";
		Save();
	}

	private void Draw()
	{
		if (!_open) return;
		ImGui.SetNextWindowSize(new Vector2(620, 560), ImGuiCond.FirstUseEver);
		if (!ImGui.Begin("Gift Exchange###giftexchange", ref _open)) { ImGui.End(); return; }
		try { DrawBody(); }
		catch (Exception e) { Services.Log.Warning("draw: " + e.Message); }
		ImGui.End();
	}

	private void DrawBody()
	{
		string title = _cfg.Title;
		ImGui.SetNextItemWidth(260);
		if (ImGui.InputText("##title", ref title, 60)) { _cfg.Title = title; Save(); }
		ImGui.SameLine();
		ImGui.TextColored(Muted, $"{_cfg.Gifts.Count} gifts" + (_cfg.Drawn ? $" · drawn {_cfg.DrawnAt}" : ""));
		ImGui.Separator();

		// ---------- collect ----------
		if (!_cfg.Drawn)
		{
			ImGui.TextColored(Gold, "Add a gift");
			ImGui.SetNextItemWidth(170); ImGui.InputTextWithHint("##name", "Name", ref _name, 40);
			ImGui.SameLine(); ImGui.SetNextItemWidth(100); ImGui.InputTextWithHint("##world", "World", ref _world, 30);
			ImGui.SameLine(); if (ImGui.Button("Use target")) UseTarget();
			ImGui.SetNextItemWidth(380);
			bool enter = ImGui.InputTextWithHint("##item", "Item they gave you", ref _item, 100, ImGuiInputTextFlags.EnterReturnsTrue);
			ImGui.SameLine();
			if ((ImGui.Button(_edit >= 0 ? "Save" : "Add") || enter) && _name.Trim() != "")
			{
				int dup = Find(_name, _world);
				if (dup >= 0 && dup != _edit) _msg = $"{_name.Trim()} is on the list already (one gift per person).";
				else
				{
					var g = _edit >= 0 ? _cfg.Gifts[_edit] : new Gift();
					g.Name = _name.Trim(); g.World = _world.Trim(); g.Item = _item.Trim() == "" ? "(gift)" : _item.Trim();
					if (_edit < 0) _cfg.Gifts.Add(g);
					_msg = _edit >= 0 ? "Saved." : $"Added: {g.Item} from {g.Name}.";
					_name = ""; _world = ""; _item = ""; _edit = -1;
					Save();
				}
			}
			if (_edit >= 0) { ImGui.SameLine(); if (ImGui.Button("Cancel")) { _edit = -1; _name = ""; _world = ""; _item = ""; } }
			if (_msg != "") ImGui.TextColored(Muted, _msg);
			ImGui.Spacing();
		}

		// ---------- list ----------
		if (_cfg.Gifts.Count == 0) ImGui.TextColored(Muted, "No gifts yet – target or right-click a player to add them.");
		else if (!_cfg.Drawn)
		{
			if (ImGui.BeginTable("##gifts", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY, new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y - 60))))
			{
				ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 26);
				ImGui.TableSetupColumn("From");
				ImGui.TableSetupColumn("Gift");
				ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 110);
				ImGui.TableHeadersRow();
				for (int i = 0; i < _cfg.Gifts.Count; i++)
				{
					var g = _cfg.Gifts[i];
					ImGui.TableNextRow();
					ImGui.TableNextColumn(); ImGui.TextColored(Muted, (i + 1).ToString());
					ImGui.TableNextColumn(); ImGui.TextUnformatted(Who(g));
					ImGui.TableNextColumn(); ImGui.TextUnformatted(g.Item);
					ImGui.TableNextColumn();
					if (ImGui.SmallButton("Edit##e" + i)) { _edit = i; _name = g.Name; _world = g.World; _item = g.Item; }
					ImGui.SameLine();
					if (ImGui.SmallButton("Remove##r" + i)) ImGui.OpenPopup("rm" + i);
					if (ImGui.BeginPopup("rm" + i))
					{
						ImGui.TextUnformatted($"Remove {g.Name} and their gift?");
						if (ImGui.Button("Yes, remove")) { _cfg.Gifts.RemoveAt(i); _edit = -1; Save(); ImGui.CloseCurrentPopup(); ImGui.EndPopup(); break; }
						ImGui.SameLine(); if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
						ImGui.EndPopup();
					}
				}
				ImGui.EndTable();
			}
			ImGui.Spacing();
			ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.62f, 0.18f, 0.2f, 1));
			if (ImGui.Button("Draw – give every gift to someone else", new Vector2(-1, 0))) ImGui.OpenPopup("draw");
			ImGui.PopStyleColor();
			if (ImGui.BeginPopup("draw"))
			{
				ImGui.TextUnformatted($"Draw now for {_cfg.Gifts.Count} people? The list is locked after the draw.");
				if (ImGui.Button("Yes, draw")) { DrawLots(); ImGui.CloseCurrentPopup(); }
				ImGui.SameLine(); if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
				ImGui.EndPopup();
			}
		}

		// ---------- result: hand out ----------
		if (_cfg.Drawn)
		{
			int done = _cfg.Gifts.Count(g => g.Given);
			ImGui.TextColored(Green, $"Hand out the gifts – {done} of {_cfg.Gifts.Count} done");
			ImGui.SameLine();
			bool show = _cfg.ShowResult;
			if (ImGui.Checkbox("Show who gets what", ref show)) { _cfg.ShowResult = show; Save(); }
			if (_msg != "") ImGui.TextColored(Muted, _msg);
			if (ImGui.BeginTable("##out", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY, new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y - 60))))
			{
				ImGui.TableSetupColumn("Done", ImGuiTableColumnFlags.WidthFixed, 40);
				ImGui.TableSetupColumn("Gift (from)");
				ImGui.TableSetupColumn("Goes to");
				ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 60);
				ImGui.TableHeadersRow();
				// sorted by who gets it – easier to hand out person by person
				foreach (int i in Enumerable.Range(0, _cfg.Gifts.Count).OrderBy(i => _cfg.Gifts[i].To >= 0 && _cfg.Gifts[i].To < _cfg.Gifts.Count ? _cfg.Gifts[_cfg.Gifts[i].To].Name : ""))
				{
					var g = _cfg.Gifts[i];
					var to = g.To >= 0 && g.To < _cfg.Gifts.Count ? _cfg.Gifts[g.To] : null;
					ImGui.TableNextRow();
					ImGui.TableNextColumn();
					bool given = g.Given;
					if (ImGui.Checkbox("##g" + i, ref given)) { g.Given = given; Save(); }
					ImGui.TableNextColumn();
					ImGui.TextColored(g.Given ? Muted : new Vector4(1, 1, 1, 1), g.Item);
					ImGui.SameLine(); ImGui.TextColored(Muted, "(" + g.Name + ")");
					ImGui.TableNextColumn();
					if (!_cfg.ShowResult) ImGui.TextColored(Muted, "hidden");
					else if (to != null) ImGui.TextColored(g.Given ? Muted : Gold, Who(to));
					ImGui.TableNextColumn();
					if (to != null && ImGui.SmallButton("Target##t" + i)) TargetPerson(to);
				}
				ImGui.EndTable();
			}
			ImGui.Spacing();
			if (ImGui.Button("Copy list")) { ImGui.SetClipboardText(string.Join("\n", _cfg.Gifts.Where(g => g.To >= 0 && g.To < _cfg.Gifts.Count).OrderBy(g => _cfg.Gifts[g.To].Name).Select(g => $"{Who(_cfg.Gifts[g.To])} gets {g.Item} (from {g.Name})"))); _msg = "List copied."; }
			ImGui.SameLine();
			if (ImGui.Button("Draw again")) ImGui.OpenPopup("redraw");
			if (ImGui.BeginPopup("redraw"))
			{
				ImGui.TextUnformatted("Draw again? The ticks are reset.");
				if (ImGui.Button("Yes, draw again")) { DrawLots(); ImGui.CloseCurrentPopup(); }
				ImGui.SameLine(); if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
				ImGui.EndPopup();
			}
			ImGui.SameLine();
			if (ImGui.Button("Back to the list")) ImGui.OpenPopup("unlock");
			if (ImGui.BeginPopup("unlock"))
			{
				ImGui.TextUnformatted("Go back to the list (add or change gifts)? You draw again afterwards.");
				if (ImGui.Button("Yes, back")) { _cfg.Drawn = false; foreach (var g in _cfg.Gifts) { g.To = -1; g.Given = false; } _msg = ""; Save(); ImGui.CloseCurrentPopup(); }
				ImGui.SameLine(); if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
				ImGui.EndPopup();
			}
		}

		// ---------- start over ----------
		if (_cfg.Gifts.Count > 0)
		{
			if (_cfg.Drawn) ImGui.SameLine(0, 24); else ImGui.Spacing();
			if (ImGui.Button("New exchange")) ImGui.OpenPopup("new");
			if (ImGui.BeginPopup("new"))
			{
				ImGui.TextColored(Red, "Start a new exchange? The whole list is cleared.");
				if (ImGui.Button("Yes, clear everything")) { _cfg.Gifts.Clear(); _cfg.Drawn = false; _cfg.DrawnAt = ""; _msg = ""; _edit = -1; Save(); ImGui.CloseCurrentPopup(); }
				ImGui.SameLine(); if (ImGui.Button("No")) ImGui.CloseCurrentPopup();
				ImGui.EndPopup();
			}
		}
	}
}
