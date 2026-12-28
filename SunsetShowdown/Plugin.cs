using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Client.UI;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SunsetShowdown;

// Sunset Showdown – the Venuekit trading cards in the game. /showdown or /ssd
//  • connect with a one-time code from the album on venuekit.club/cards (with or without Discord)
//  • album: every venue, every card with picture, rarity, finish – click for the big view
//  • booster packs: enter a code, turn the cards one by one
//  • binders: look through your binders, make and edit them, venue set binders
//  • inbox (albums without Discord)
// Everything (cards, packs, rules) comes from venuekit.club – the plugin only draws it.
// The plugin never sends chat messages by itself.
public sealed partial class Plugin : IDalamudPlugin
{
	private static readonly string[] Commands = { "/showdown", "/ssd" };

	private readonly Configuration _cfg;
	private readonly Api _api;
	private readonly Textures _tex;
	private readonly string _version;
	private bool _open;

	private volatile string _status = "";
	private volatile bool _busy;
	private string _code = "";            // connect code
	private string _packCode = "";        // booster code
	private int _tab = -1;                // tab to select on the next frame
	private bool _settings;

	private Album? _album;
	private DateTime _albumAt = DateTime.MinValue;
	private string _packFilter = "";
	private bool _onlyOwned;
	private Opened? _opened;
	private (Card c, Venue v)? _big;
	private bool _bigOpen;
	private bool _inboxSeen;

	public Plugin(IDalamudPluginInterface pi)
	{
		pi.Create<Services>();
		_version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
		Configuration? c = null;
		try { c = pi.GetPluginConfig() as Configuration; } catch (Exception e) { Services.Log.Warning("Settings could not be read: " + e.Message); }
		_cfg = c ?? new Configuration();
		_cfg.CardWidth = Math.Clamp(_cfg.CardWidth, 90, 200);
		_api = new Api(_cfg.BaseUrl, _version);
		_tex = new Textures(_cfg.BaseUrl, _version);
		foreach (string cmd in Commands)
			Services.CommandManager.AddHandler(cmd, new CommandInfo(OnCommand) { HelpMessage = "Open your Sunset Showdown album. /showdown play → the card game · /showdown CODE opens a booster pack.", ShowInHelp = cmd == "/showdown" });
		Services.PluginInterface.UiBuilder.Draw += Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi += Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi += Toggle;
		GameStart();
	}

	public void Dispose()
	{
		GameStop();
		WorldDispose();
		SfxDispose();
		Services.PluginInterface.UiBuilder.Draw -= Draw;
		Services.PluginInterface.UiBuilder.OpenMainUi -= Toggle;
		Services.PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
		foreach (string cmd in Commands) Services.CommandManager.RemoveHandler(cmd);
		_api.Dispose();
		_tex.Dispose();
	}

	private void Save() => Services.PluginInterface.SavePluginConfig(_cfg);
	private bool Connected => _cfg.Key != "";

	private void Toggle()
	{
		_open = !_open;
		if (_open) Opened_();
	}
	private void Opened_()
	{
		if (Connected && (_album == null || DateTime.UtcNow - _albumAt > TimeSpan.FromMinutes(2))) LoadAlbum();
	}

	private void OnCommand(string command, string args)
	{
		string a = args.Trim();
		if (a.Equals("play", StringComparison.OrdinalIgnoreCase)) { _open = true; _tab = 2; if (Connected && _album == null) LoadAlbum(); return; }
		if (a != "" && Regex.IsMatch(a, @"^[A-Za-z0-9-]{4,30}$") && Connected)
		{
			_open = true; _packCode = a.ToUpperInvariant(); _tab = 1;
			Redeem();
			return;
		}
		Toggle();
	}

	private void Run(Func<Task> job)
	{
		_busy = true;
		_status = "";
		_ = Task.Run(async () =>
		{
			try { await job(); }
			catch (Api.ApiException e) when (e.Auth) { await Services.Framework.RunOnFrameworkThread(() => Dropped(e.Message)); }
			catch (Exception e) { _status = e.Message; Services.Log.Warning(e.Message); }
			finally { _busy = false; }
		});
	}

	// the album login ended (new password, all plugins disconnected …)
	private void Dropped(string msg)
	{
		_cfg.Key = ""; _cfg.Name = ""; _cfg.Char = "";
		Save();
		_album = null; _opened = null; _big = null; _sd = null; _game = null; _gameId = ""; _pickFor = ""; _bd = null; _ed = null;
		_status = msg;
	}

	// ====================== SERVER ======================
	private void Pair()
	{
		string code = _code;
		Run(async () =>
		{
			JsonElement r = await _api.Call("sdpPair", code);
			string key = J.Str(r, "key"), name = J.Str(r, "name"), ch = "";
			if (r.TryGetProperty("char", out var c) && c.ValueKind == JsonValueKind.Object) ch = J.Str(c, "name") + " @ " + J.Str(c, "world");
			await Services.Framework.RunOnFrameworkThread(() =>
			{
				_cfg.Key = key; _cfg.Name = name; _cfg.Char = ch; _code = "";
				Save();
			});
			Services.Chat.Print("[Sunset Showdown] Connected with the album of " + name + ".");
			await LoadAlbumNow();
		});
	}

	private void LoadAlbum() => Run(LoadAlbumNow);
	private async Task LoadAlbumNow()
	{
		string key = _cfg.Key;
		if (key == "") return;
		JsonElement r = await _api.Call("sdpAlbum", key);
		var a = Album.Parse(r);
		await Services.Framework.RunOnFrameworkThread(() =>
		{
			_album = a; _albumAt = DateTime.UtcNow;
			if (a.Name != "" && a.Name != _cfg.Name) { _cfg.Name = a.Name; Save(); }
		});
	}

	private void Redeem()
	{
		string key = _cfg.Key, code = _packCode.Trim();
		if (code == "") return;
		Run(async () =>
		{
			JsonElement r = await _api.Call("sdpRedeem", key, code);
			var o = Opened.Parse(r);
			o.Sd = r.TryGetProperty("pack", out var p) && J.Str(p, "view") == "sd";
			await Services.Framework.RunOnFrameworkThread(() => { _opened = o; _packCode = ""; _tab = 1; _open = true; });
			try { await LoadAlbumNow(); } catch (Exception e) { Services.Log.Info("album after pack: " + e.Message); }
		});
	}

	private void Unlink()
	{
		string key = _cfg.Key;
		_cfg.Key = ""; _cfg.Name = ""; _cfg.Char = "";
		Save();
		_album = null; _opened = null; _big = null; _settings = false; _sd = null; _game = null; _gameId = ""; _pickFor = ""; _bd = null; _ed = null;
		_ = Task.Run(async () => { try { await _api.Call("sdpUnlink", key); } catch { } });
	}

	private void InboxRead()
	{
		string key = _cfg.Key;
		_ = Task.Run(async () => { try { await _api.Call("sdpInboxRead", key); } catch (Exception e) { Services.Log.Info("inbox: " + e.Message); } });
	}

	// ====================== WINDOWS ======================
	private static readonly Vector4 Ice = CardArt.Ice, Fire = CardArt.Fire, Muted = CardArt.Muted, Good = CardArt.Good;
	private static double Time => ImGui.GetTime();

	private void Draw()
	{
		DrawMain();
		DrawWorld();   // 🌍 optional: the match in the game world (World.cs) – catches its own errors
	}

	private void DrawMain()
	{
		DrawBig();
		DrawInvites();
		DrawQueueWindows();
		if (!_open) return;
		ImGui.SetNextWindowSize(new Vector2(780, 700), ImGuiCond.FirstUseEver);
		ImGui.SetNextWindowSizeConstraints(new Vector2(440, 380), new Vector2(1800, 1400));
		if (!ImGui.Begin("Sunset Showdown###sunset-showdown", ref _open))
		{
			ImGui.End();
			return;
		}
		if (!Connected) DrawConnect();
		else
		{
			DrawHeader();
			if (_settings) DrawSettings();
			if (ImGui.BeginTabBar("sdtabs"))
			{
				if (Tab("Album", 0)) { DrawAlbum(); ImGui.EndTabItem(); }
				if (Tab("Open a pack", 1)) { DrawPack(); ImGui.EndTabItem(); }
				if (ShowdownOn && Tab("Showdown", 2)) { DrawShowdown(); ImGui.EndTabItem(); }
				if (_album?.Binders == true && Tab("Binders", 4)) { DrawBinders(); ImGui.EndTabItem(); }
				if (ShowdownOn && Tab("Chat", 5)) { DrawGlobalChat(); ImGui.EndTabItem(); }
				var inbox = _album?.Inbox;
				if (inbox != null && inbox.Count > 0)
				{
					int unread = _inboxSeen ? 0 : inbox.Count(m => !m.Read);
					if (Tab(unread > 0 ? $"Inbox ({unread})###inbox" : "Inbox###inbox", 3)) { DrawInbox(); ImGui.EndTabItem(); }
				}
				ImGui.EndTabBar();
			}
			_tab = -1;
		}
		ImGui.End();
	}

	private bool Tab(string label, int n)
	{
		var flags = _tab == n ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
		return ImGui.BeginTabItem(label, flags);
	}

	private void Status()
	{
		string st = _status;
		if (st == "") return;
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(300, ImGui.GetContentRegionAvail().X));
		ImGui.TextColored(Fire, st);
		ImGui.PopTextWrapPos();
	}

	private void DrawConnect()
	{
		ImGui.TextColored(Fire, "Sunset Showdown");
		ImGui.TextColored(Muted, "Your Venuekit trading cards, right in the game.");
		ImGui.Spacing();
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 460);
		ImGui.TextUnformatted("1. Open venuekit.club/cards and log in to your album (with Discord or with your character).");
		ImGui.TextUnformatted("2. In the box \"Sunset Showdown in the game\", click \"Make a connect code\".");
		ImGui.TextUnformatted("3. Enter the code here:");
		ImGui.PopTextWrapPos();
		ImGui.SetNextItemWidth(160);
		bool enter = ImGui.InputTextWithHint("##code", "ABCD-1234", ref _code, 12, ImGuiInputTextFlags.EnterReturnsTrue);
		ImGui.SameLine();
		if ((ImGui.Button(_busy ? "Connecting..." : "Connect") || enter) && !_busy && _code.Trim() != "") Pair();
		ImGui.SameLine();
		if (ImGui.SmallButton("Open venuekit.club/cards")) OpenUrl(_cfg.BaseUrl + "/cards");
		ImGui.Spacing();
		ImGui.TextColored(Muted, "No album yet? Open a booster pack from a venue on venuekit.club/cards first.");
		Status();
	}

	private void DrawHeader()
	{
		var a = _album;
		float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
		ImGui.TextColored(Fire, "Sunset Showdown");
		ImGui.SameLine();
		string who = _cfg.Name + (a != null && a.CharName != "" ? "  ·  " + a.CharName + " @ " + a.CharWorld : _cfg.Char != "" ? "  ·  " + _cfg.Char : "");
		if (a?.Sup != null) { SupDraw.Name(_cfg.Name, a.Sup, Muted, Time); ImGui.SameLine(); ImGui.TextColored(Muted, who.Substring(Math.Min(who.Length, _cfg.Name.Length))); }
		else ImGui.TextColored(Muted, who);
		if (a != null)
		{
			int cards = a.Venues.Sum(v => v.Have), coll = a.Venues.Count;
			ImGui.SameLine();
			ImGui.TextColored(Muted, $"·  {coll} collection{(coll == 1 ? "" : "s")}, {cards} card{(cards == 1 ? "" : "s")}");
		}
		ImGui.SameLine();
		if (right - 150 > ImGui.GetCursorPosX() + 8) ImGui.SetCursorPosX(right - 150);
		if (ImGui.SmallButton(_busy ? "Loading..." : "Refresh") && !_busy) LoadAlbum();
		ImGui.SameLine();
		if (ImGui.SmallButton(_settings ? "Close settings" : "Settings")) _settings = !_settings;
		Status();
	}

	private void DrawSettings()
	{
		ImGui.Separator();
		ImGui.SetNextItemWidth(200);
		if (ImGui.SliderFloat("Card size", ref _cfg.CardWidth, 90, 200, "%.0f")) Save();
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Album, card picker and matches. In a match the cards also fit the window – make the window wider for bigger cards.");
		if (_album?.Showdown == true && ImGui.Checkbox("Show Sunset Showdown values on the cards", ref _cfg.ShowStats)) Save();
		if (_album?.Showdown == true)
		{
			if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only on your screen – your rolls and your opponent's rolls always show. Everyone else still sees all rolls.");
		}
		if (ShowdownOn) DrawWorldSettings();
		if (ImGui.SmallButton("Open my album on venuekit.club")) OpenUrl(_cfg.BaseUrl + "/cards");
		ImGui.SameLine();
		if (ImGui.SmallButton("Disconnect this plugin")) Unlink();
		ImGui.SameLine();
		ImGui.TextColored(Muted, "v" + _version);
		ImGui.Separator();
	}

	// ---------- album ----------
	private void DrawAlbum()
	{
		var a = _album;
		if (a == null) { ImGui.TextColored(Muted, _busy ? "Loading your album..." : "Your album could not be loaded."); if (!_busy && ImGui.SmallButton("Try again")) LoadAlbum(); return; }
		if (a.Venues.Count == 0)
		{
			ImGui.Spacing();
			ImGui.TextColored(Muted, "Your album is still empty – open your first pack!");
			if (ImGui.Button("Open a pack")) _tab = 1;
			return;
		}
		Venue v = a.Venues.FirstOrDefault(x => x.Slug == _cfg.LastVenue) ?? a.Venues[0];
		// venue picker
		DrawLogo(v.Logo, 22);
		ImGui.SetNextItemWidth(280);
		if (ImGui.BeginCombo("##venue", VenueLabel(v)))
		{
			foreach (var x in a.Venues)
			{
				DrawLogo(x.Logo, 16);
				if (ImGui.Selectable(VenueLabel(x) + "##v" + x.Slug, x == v)) { _cfg.LastVenue = x.Slug; _packFilter = ""; Save(); }
			}
			ImGui.EndCombo();
		}
		// pack filter
		Pack? pf = v.Packs.FirstOrDefault(p => p.Id == _packFilter);
		if (v.Packs.Count > 1)
		{
			ImGui.SameLine();
			ImGui.SetNextItemWidth(200);
			if (ImGui.BeginCombo("##pack", pf == null ? "All cards" : PackLabel(pf)))
			{
				if (ImGui.Selectable("All cards", pf == null)) _packFilter = "";
				foreach (var p in v.Packs) if (ImGui.Selectable(PackLabel(p) + "##p" + p.Id, p == pf)) _packFilter = p.Id;
				ImGui.EndCombo();
			}
		}
		ImGui.SameLine();
		ImGui.Checkbox("Only mine", ref _onlyOwned);

		var list = v.Cards.Where(c => pf == null || c.Packs.Contains(pf.Id) || (c.Packs.Count == 0 && pf.Id == "base")).ToList();
		int have = list.Count(c => !c.Locked), total = list.Count;
		ImGui.ProgressBar(total > 0 ? (float)have / total : 0, new Vector2(-1, 0), $"{have} of {total} collected");
		if (_onlyOwned) list = list.Where(c => !c.Locked).ToList();

		ImGui.BeginChild("##grid", new Vector2(0, 0));
		ImGui.Dummy(new Vector2(0, 8));
		Grid(list, v, "c");
		if (pf == null && v.Secret.Count > 0)
		{
			ImGui.Spacing();
			ImGui.TextColored(CardArt.RarityColor("secret"), "Secret rares");
			ImGui.SameLine();
			ImGui.TextColored(Muted, "secret & signed cards · not part of the numbering");
			ImGui.Dummy(new Vector2(0, 8));
			Grid(v.Secret, v, "s");
		}
		ImGui.EndChild();
	}

	private static string VenueLabel(Venue v) => (v.Name != "" ? v.Name : v.Slug) + (v.Dj ? " (DJ)" : "") + $"  {v.Have}/{v.Total}";
	private static string PackLabel(Pack p) => (p.Name != "" ? p.Name : "Pack") + (p.Total > 0 ? $"  {p.Have}/{p.Total}" : "");

	private void Grid(List<Card> list, Venue v, string id)
	{
		float w = _cfg.CardWidth, gap = 14;
		float avail = ImGui.GetContentRegionAvail().X;
		int cols = Math.Max(1, (int)((avail + gap) / (w + gap)));
		var o = new CardArt.Opts { Stats = _cfg.ShowStats, Skills = _album?.Skills, Time = Time };
		var dl = ImGui.GetWindowDrawList();
		ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap + 4));
		for (int i = 0; i < list.Count; i++)
		{
			var c = list[i];
			if (i % cols != 0) ImGui.SameLine();
			ImGui.InvisibleButton("##" + id + i, new Vector2(w, w * CardArt.Ratio));
			bool hov = ImGui.IsItemHovered();
			if (!ImGui.IsItemVisible()) continue;
			Vector2 p = ImGui.GetItemRectMin();
			o.Hover = hov && !c.Locked;
			CardArt.Draw(dl, _tex, c, v, o.Hover ? p - new Vector2(0, 3) : p, w, o);
			if (hov && c.Locked) ImGui.SetTooltip($"#{c.Number} – not collected yet ({CardArt.RarityName(c.Rarity)})");
			if (ImGui.IsItemClicked() && !c.Locked) { _big = (c, v); _bigOpen = true; }
		}
		ImGui.PopStyleVar();
	}

	// ---------- big card ----------
	private void DrawBig()
	{
		if (_big == null) return;
		if (!_bigOpen) { _big = null; return; }
		var (c, v) = _big.Value;
		ImGui.SetNextWindowSizeConstraints(new Vector2(560, 0), new Vector2(900, 1000));
		if (!ImGui.Begin(c.Name + "###sdbig", ref _bigOpen, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)) { ImGui.End(); return; }
		const float w = 300;
		ImGui.Dummy(new Vector2(w + 8, w * CardArt.Ratio + 8));
		Vector2 p = ImGui.GetItemRectMin() + new Vector2(4, 4);
		bool hov = ImGui.IsItemHovered();   // full art: the skill shows while the mouse is on the card (like on the website)
		CardArt.Draw(ImGui.GetWindowDrawList(), _tex, c, v, p, w, new CardArt.Opts { Stats = _cfg.ShowStats, Skills = _album?.Skills, Time = Time, Desc = true, Hover = hov });
		ImGui.SameLine();
		ImGui.BeginGroup();
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 250);
		ImGui.TextColored(CardArt.RarityColor(c.Rarity), CardArt.RarityName(c.Rarity) + (c.Rarity == "secret" || c.Signed ? "" : $"  ·  #{c.Number}/{c.Total}"));
		ImGui.TextColored(Muted, v.Name);
		ImGui.Spacing();
		if (c.Desc != "") { ImGui.TextUnformatted(c.Desc); ImGui.Spacing(); }
		ImGui.TextColored(Muted, "Finish: " + CardArt.FinishName(c.Finish) + (c.Full ? " · Full art" : ""));
		if (c.Count > 0) ImGui.TextColored(Muted, $"You have: {c.Count}");
		if (c.Limit > 0) ImGui.TextColored(Fire, $"Limited edition of {c.Limit}" + (c.Serials.Count > 0 ? " · yours: " + string.Join(", ", c.Serials.Select(s => "#" + s)) : ""));
		if (c.Signed) ImGui.TextColored(Fire, "Signed" + (c.SignedBy != "" ? " by " + c.SignedBy : ""));
		if (c.Gposer != "") ImGui.TextColored(Muted, "Picture: " + c.Gposer);
		if (c.Sd != null && c.Sd.Atk > 0 && _album?.Showdown == true)
		{
			ImGui.Spacing();
			ImGui.Separator();
			ImGui.TextColored(Fire, "Sunset Showdown");
			string el = CardArt.Elements.TryGetValue(c.Sd.El, out var e) ? e.name : c.Sd.El;
			if (CardArt.Elements.TryGetValue(c.Sd.El, out var ec)) ImGui.TextColored(ec.col, el + (CardArt.Archetypes.TryGetValue(c.Sd.Arch, out var ar) ? " · " + ar : ""));
			ImGui.TextUnformatted($"ATK {c.Sd.Atk}   ·   HP {c.Sd.Hp}");
			if (c.Sd.Sk != "" && _album.Skills.TryGetValue(c.Sd.Sk, out var sk))
			{
				ImGui.TextColored(Ice, sk.Name + (sk.Kind == "active" ? "  (once per round)" : sk.Kind != "" ? "  (" + sk.Kind + ")" : ""));
				ImGui.TextColored(Muted, sk.Text);
			}
		}
		ImGui.PopTextWrapPos();
		ImGui.EndGroup();
		ImGui.End();
	}

	// ---------- booster packs ----------
	private void DrawPack()
	{
		var o = _opened;
		if (o == null)
		{
			ImGui.Spacing();
			ImGui.TextUnformatted("Got a code from a venue? Enter it here and open the pack.");
			ImGui.SetNextItemWidth(220);
			bool enter = ImGui.InputTextWithHint("##pack", "e.g. AB7K-9QXM", ref _packCode, 30, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CharsUppercase);
			ImGui.SameLine();
			if ((ImGui.Button(_busy ? "Opening..." : "Open pack") || enter) && !_busy && _packCode.Trim() != "") Redeem();
			ImGui.TextColored(Muted, "Tip: /showdown CODE opens a pack right away.");
			Status();
			return;
		}
		DrawLogo(o.Venue.Logo, 22);
		ImGui.TextColored(CardArt.Hex(o.PackColor) ?? Ice, (o.PackName != "" ? o.PackName : "Booster pack") + "  ·  " + o.Venue.Name);
		int left = o.Flipped.Count(f => f == 0);
		ImGui.TextColored(Muted, left > 0 ? "Click a card to turn it." : $"{o.Cards.Count(c => c.IsNew)} new for your album!");

		int n = o.Cards.Count;
		float gap = 16, avail = ImGui.GetContentRegionAvail().X;
		int cols = Math.Min(n, 5);
		float w = Math.Clamp((avail - gap * (cols - 1)) / Math.Max(1, cols), 90, 200);
		cols = Math.Max(1, Math.Min(n, (int)((avail + gap) / (w + gap))));
		float rowW = cols * w + (cols - 1) * gap, x0 = ImGui.GetCursorPosX() + Math.Max(0, (avail - rowW) / 2);
		var dl = ImGui.GetWindowDrawList();
		var opts = new CardArt.Opts { Stats = _cfg.ShowStats || o.Sd, Skills = _album?.Skills, Time = Time };
		ImGui.Dummy(new Vector2(0, 12));
		ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap + 6));
		for (int i = 0; i < n; i++)
		{
			var c = o.Cards[i];
			if (i % cols == 0) ImGui.SetCursorPosX(x0); else ImGui.SameLine();
			ImGui.InvisibleButton("##pk" + i, new Vector2(w, w * CardArt.Ratio));
			bool hov = ImGui.IsItemHovered(), click = ImGui.IsItemClicked();
			Vector2 p = ImGui.GetItemRectMin();
			double f = o.Flipped[i];
			if (f == 0)
			{
				CardArt.Back(dl, _tex, o.Venue, o.PackColor, hov ? p - new Vector2(0, 4) : p, w, 1f, Time);
				if (click) Flip(o, i);
				continue;
			}
			float age = (float)(Time - f);
			const float turn = 0.4f;
			if (age < turn / 2)
			{
				CardArt.Back(dl, _tex, o.Venue, o.PackColor, p, w, (float)Math.Cos(Math.PI * age / turn), Time);
				continue;
			}
			CardArt.Burst(dl, c, p, w, age - turn / 2);
			if (age < turn)
			{
				float sq = (float)Math.Abs(Math.Cos(Math.PI * age / turn));
				dl.PushClipRect(new Vector2(p.X + w * (1 - sq) / 2, p.Y - 20), new Vector2(p.X + w * (1 + sq) / 2, p.Y + w * CardArt.Ratio + 20), true);
				CardArt.Draw(dl, _tex, c, o.Venue, p, w, opts);
				dl.PopClipRect();
				continue;
			}
			opts.Hover = hov;
			CardArt.Draw(dl, _tex, c, o.Venue, hov ? p - new Vector2(0, 3) : p, w, opts);
			if (click) { _big = (c, o.Venue); _bigOpen = true; }
		}
		ImGui.PopStyleVar();
		ImGui.Spacing();
		if (left > 0)
		{
			if (ImGui.Button("Turn all")) { for (int i = 0; i < n; i++) if (o.Flipped[i] == 0) { o.Flipped[i] = Time + i * 0.25; } }
		}
		else
		{
			if (ImGui.Button("Open another pack")) _opened = null;
			ImGui.SameLine();
			if (ImGui.Button("Show in my album")) { _cfg.LastVenue = o.Venue.Slug; _packFilter = ""; Save(); _opened = null; _tab = 0; }
		}
		Status();
	}

	private static void Flip(Opened o, int i)
	{
		o.Flipped[i] = Time;
		if (Array.IndexOf(CardArt.Rarities, o.Cards[i].Rarity) >= 3)
			try { UIGlobals.PlayChatSoundEffect(6); } catch (Exception e) { Services.Log.Info("sound: " + e.Message); }
	}

	// ---------- inbox ----------
	private void DrawInbox()
	{
		var a = _album;
		if (a == null) return;
		if (!_inboxSeen && a.Inbox.Any(m => !m.Read)) InboxRead();
		_inboxSeen = true;
		ImGui.BeginChild("##inbox", new Vector2(0, 0));
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(300, ImGui.GetContentRegionAvail().X - 10));
		foreach (var m in a.Inbox)
		{
			ImGui.TextColored(m.Read ? Muted : Ice, m.At);
			ImGui.TextUnformatted(m.Text.Replace("**", ""));
			ImGui.Separator();
		}
		ImGui.PopTextWrapPos();
		ImGui.EndChild();
	}

	// small venue logo in front of a name
	private void DrawLogo(string url, float size)
	{
		var t = _tex.Get(url);
		if (t == null) return;
		float w = t.Width >= t.Height ? size : size * t.Width / Math.Max(1, t.Height);
		float h = t.Height >= t.Width ? size : size * t.Height / Math.Max(1, t.Width);
		ImGui.Image(t.Handle, new Vector2(w, h));
		ImGui.SameLine();
	}

	private static void OpenUrl(string url)
	{
		try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
	}
}
