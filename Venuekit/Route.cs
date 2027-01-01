using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Ipc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;

namespace Venuekit;

// 🌍 Shout route: shoutrunners travel over other worlds and shout for the venue.
// The owner sets worlds, cities, text and the minutes between two shouts on venuekit.club (Plugin → Shout route).
// One click travels to a stop – through the plugin Lifestream (NightmareXIV), which does the world / data center visit
// and the teleport. One click shouts. Nothing is ever sent by itself.
// Every shout is logged on venuekit.club before it goes out, so two runners never shout in the same place too often.
public sealed partial class Plugin
{
	private sealed class RouteStop { public string world = "", dc = ""; }
	private sealed class RoutePlace { public string key = "", name = ""; public uint tt; public int gate; }
	private sealed class RouteLog { public string world = "", place = "", by = ""; public long at; public bool me; }
	private sealed class RouteInfo
	{
		public List<RouteStop> stops = new();
		public List<RoutePlace> places = new();
		public List<RouteLog> log = new();
		public string text = "", home = "";
		public int gap = 30;
	}

	private RouteInfo? _route;
	private string _routeSlug = "", _routeMsg = "";
	private DateTime _routeAt = DateTime.MinValue;
	private bool _routeLoading;
	// travelling: 0 = idle, 1 = world visit, 2 = teleport in the world, 3 = arrived
	private int _goStep;
	private string _goWorld = "", _goPlace = "";
	private DateTime _goStarted, _goNext;

	// ---------- Lifestream (optional) ----------
	private ICallGateSubscriber<bool>? _lsBusy;
	private ICallGateSubscriber<string, bool>? _lsCrossDc, _lsSameDc;
	private ICallGateSubscriber<string, bool, string, bool, int?, bool?, bool?, object>? _lsTravel;
	private ICallGateSubscriber<uint, byte, bool>? _lsTeleport;
	private void LsInit()
	{
		if (_lsBusy != null) return;
		var pi = Services.PluginInterface;
		_lsBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
		_lsCrossDc = pi.GetIpcSubscriber<string, bool>("Lifestream.CanVisitCrossDC");
		_lsSameDc = pi.GetIpcSubscriber<string, bool>("Lifestream.CanVisitSameDC");
		_lsTravel = pi.GetIpcSubscriber<string, bool, string, bool, int?, bool?, bool?, object>("Lifestream.TPAndChangeWorld");
		_lsTeleport = pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
	}
	private bool LsThere()
	{
		LsInit();
		try { _lsBusy!.InvokeFunc(); return true; } catch { return false; }
	}
	private bool LsBusy() { try { return _lsBusy!.InvokeFunc(); } catch { return false; } }

	private static string CurWorld() => Services.ObjectTable.LocalPlayer?.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "";
	private static uint CurTerr() => Services.ClientState.TerritoryType;
	private static uint AetheryteFor(uint territory)
	{
		try
		{
			var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>();
			foreach (var a in sheet) if (a.IsAetheryte && a.Territory.RowId == territory) return a.RowId;
		}
		catch (Exception e) { Services.Log.Warning("aetheryte: " + e.Message); }
		return 0;
	}

	private RoutePlace? Place(string key) => _route?.places.FirstOrDefault(p => p.key == key);
	private RouteLog? LastShout(string world, string place) => _route?.log.Where(x => x.world == world && x.place == place).OrderByDescending(x => x.at).FirstOrDefault();
	private long WaitLeft(string world, string place)
	{
		var last = LastShout(world, place);
		if (last == null || _route == null) return 0;
		return Math.Max(0, last.at + _route.gap * 60 - Now);
	}
	// the next stop in the owner's order whose last shout is long enough ago
	private (string world, string place)? NextStop()
	{
		if (_route == null) return null;
		foreach (var s in _route.stops)
			foreach (var p in _route.places)
				if (WaitLeft(s.world, p.key) == 0) return (s.world, p.key);
		return null;
	}

	private void LoadRoute(Link l)
	{
		if (_routeLoading) return;
		_routeLoading = true;
		_routeAt = DateTime.UtcNow;
		Task.Run(async () =>
		{
			try
			{
				JsonElement r = await _api.Call("plugStaffRoute", l.Slug, l.Key);
				_route = r.TryGetProperty("route", out var ro) && ro.ValueKind == JsonValueKind.Object ? ParseRoute(ro) : null;
				_routeSlug = l.Slug;
				_routeMsg = _route == null ? "The shout route is switched off for this venue." : "";
			}
			catch (Exception e) { _routeMsg = e.Message; }
			finally { _routeLoading = false; }
		});
	}
	private static RouteInfo ParseRoute(JsonElement r)
	{
		var ri = new RouteInfo { text = Str(r, "text"), home = Str(r, "home"), gap = (int)Math.Max(10, Num(r, "gap")) };
		if (r.TryGetProperty("stops", out var st) && st.ValueKind == JsonValueKind.Array)
			foreach (var s in st.EnumerateArray()) ri.stops.Add(new RouteStop { world = Str(s, "world"), dc = Str(s, "dc") });
		if (r.TryGetProperty("places", out var pl) && pl.ValueKind == JsonValueKind.Array)
			foreach (var p in pl.EnumerateArray()) ri.places.Add(new RoutePlace { key = Str(p, "key"), name = Str(p, "name"), tt = (uint)Num(p, "tt"), gate = (int)Num(p, "gate") });
		ParseRouteLog(r, ri);
		return ri;
	}
	private static void ParseRouteLog(JsonElement r, RouteInfo ri)
	{
		if (!r.TryGetProperty("log", out var lg) || lg.ValueKind != JsonValueKind.Array) return;
		// built aside and swapped in one go: the window reads the log every frame (a list filled while it is drawn crashed the window)
		var list = new List<RouteLog>();
		foreach (var x in lg.EnumerateArray()) list.Add(new RouteLog { world = Str(x, "world"), place = Str(x, "place"), by = Str(x, "by"), at = (long)Num(x, "at"), me = Bool(x, "me") });
		ri.log = list;
	}

	// ---------- travel (only after a click) ----------
	private void Go(string world, string place)
	{
		var p = Place(place);
		if (p == null) return;
		if (!LsThere()) { _routeMsg = "Please install the plugin Lifestream first."; return; }
		if (LsBusy()) { _routeMsg = "Lifestream is busy – wait a moment."; return; }
		_goWorld = world; _goPlace = place; _goStarted = DateTime.UtcNow; _goNext = DateTime.UtcNow;
		_routeMsg = "";
		if (!world.Equals(CurWorld(), StringComparison.OrdinalIgnoreCase))
		{
			bool cross = false, same = false;
			try { cross = _lsCrossDc!.InvokeFunc(world); same = _lsSameDc!.InvokeFunc(world); } catch { }
			if (!cross && !same) { _routeMsg = $"Lifestream can not travel to {world} from here (for other data centers: Lifestream settings → allow Data Center travel)."; _goStep = 0; return; }
			try { _lsTravel!.InvokeAction(world, cross && !same, null!, true, p.gate > 0 ? p.gate : null, false, false); }
			catch (Exception e) { _routeMsg = "Lifestream: " + e.Message; _goStep = 0; return; }
			_goStep = 1;
			_goNext = DateTime.UtcNow.AddSeconds(3);
		}
		else _goStep = 2;
	}
	private void GoHome()
	{
		string w = _route?.home ?? "";
		if (w == "") w = Services.ObjectTable.LocalPlayer?.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
		if (w == "" || w.Equals(CurWorld(), StringComparison.OrdinalIgnoreCase)) return;
		if (!LsThere()) { _routeMsg = "Please install the plugin Lifestream first."; return; }
		bool cross = false, same = false;
		try { cross = _lsCrossDc!.InvokeFunc(w); same = _lsSameDc!.InvokeFunc(w); } catch { }
		try { _lsTravel!.InvokeAction(w, cross && !same, null!, true, null, false, false); } catch (Exception e) { _routeMsg = "Lifestream: " + e.Message; }
		_goStep = 0;
	}
	// called every frame (OnUpdate): follows the travel until you stand in the city
	private void RouteTick()
	{
		if (_goStep == 0 || _goStep == 3 || DateTime.UtcNow < _goNext) return;
		_goNext = DateTime.UtcNow.AddSeconds(1);
		if (DateTime.UtcNow - _goStarted > TimeSpan.FromMinutes(15)) { _goStep = 0; _routeMsg = "Travelling took too long – try again."; return; }
		if (Services.ObjectTable.LocalPlayer == null || LsBusy()) return;
		var p = Place(_goPlace);
		if (p == null) { _goStep = 0; return; }
		if (_goStep == 1)
		{
			if (!_goWorld.Equals(CurWorld(), StringComparison.OrdinalIgnoreCase)) return;   // still on the way (queue, loading)
			_goStep = 2;
			_goNext = DateTime.UtcNow.AddSeconds(3);      // let the area finish loading
			return;
		}
		if (_goStep == 2)
		{
			if (CurTerr() == p.tt) { Arrived(p); return; }
			{
				uint ae = AetheryteFor(p.tt);
				if (ae == 0) { _goStep = 0; _routeMsg = $"No aetheryte found for {p.name}."; return; }
				bool ok = false;
				try { ok = _lsTeleport!.InvokeFunc(ae, 0); } catch (Exception e) { _routeMsg = "Lifestream: " + e.Message; }
				if (!ok) { _goStep = 0; _routeMsg = $"Could not teleport to {p.name} (attuned? enough gil?)."; return; }
				_goStep = 4;     // waiting for the teleport
				_goNext = DateTime.UtcNow.AddSeconds(4);
			}
			return;
		}
		if (_goStep == 4 && CurTerr() == p.tt) Arrived(p);
	}
	private void Arrived(RoutePlace p)
	{
		_goStep = 3;
		PlaySound();
		Services.Chat.Print($"[Venuekit] Arrived on {_goWorld} – {p.name}. Your shout is ready in the Route tab (/vk route).");
		_open = true; _tab = 8;
	}

	private void RouteShout(Link l, string world, string place)
	{
		if (_route == null || _busy) return;
		string text = _route.text;
		if (!ShoutOk(text)) { _routeMsg = "This shout can not be sent by the plugin – please copy it."; return; }
		Run(async () =>
		{
			// logged first: if somebody else was faster, nothing is sent
			JsonElement r = await _api.Call("plugStaffRouteMark", l.Slug, l.Key, world, place);
			if (_route != null) ParseRouteLog(r, _route);
			await Services.Framework.RunOnFrameworkThread(() => SendShout(text));
			_goStep = 0;
			_routeMsg = "";
		});
	}

	// ---------- the tab ----------
	private void DrawRoute()
	{
		Link? l = Viewed;
		if (l == null) return;
		if ((_routeSlug != l.Slug || DateTime.UtcNow - _routeAt > TimeSpan.FromSeconds(60)) && !_routeLoading) LoadRoute(l);
		if (_route == null || _routeSlug != l.Slug) { ImGui.TextColored(Muted, _routeLoading ? "Loading..." : (_routeMsg != "" ? _routeMsg : "No shout route.")); return; }
		bool ls = LsThere();
		string cw = CurWorld();
		uint tt = CurTerr();
		if (!ls) Wrapped(Fire, "Travelling needs the free plugin Lifestream (by NightmareXIV). Without it you can still travel yourself and shout here.");

		// status line
		if (_goStep == 1) ImGui.TextColored(Ice, $"Travelling to {_goWorld} ...");
		else if (_goStep == 2 || _goStep == 4) ImGui.TextColored(Ice, $"Teleporting to {Place(_goPlace)?.name} ...");
		else ImGui.TextColored(Muted, $"You are on {cw}.");
		if (_goStep != 0 && _goStep != 3) { ImGui.SameLine(); if (ImGui.SmallButton("Stop")) _goStep = 0; }
		if (_routeMsg != "") Wrapped(Fire, _routeMsg);

		// the shout of right now: where you stand is a stop of the route
		var here = _route.places.FirstOrDefault(p => p.tt == tt);
		bool onRoute = here != null && _route.stops.Any(s => s.world.Equals(cw, StringComparison.OrdinalIgnoreCase));
		ImGui.Spacing();
		if (onRoute)
		{
			string w = _route.stops.First(s => s.world.Equals(cw, StringComparison.OrdinalIgnoreCase)).world;
			long left = WaitLeft(w, here!.key);
			ImGui.TextColored(Good, $"{w} – {here.name}");
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + WrapW);
			ImGui.TextUnformatted(_route.text);
			ImGui.PopTextWrapPos();
			if (left > 0) { var last = LastShout(w, here.key); ImGui.TextColored(Muted, $"{last?.by} shouted here {(Now - (last?.at ?? Now)) / 60} min ago – next shout in {(left + 59) / 60} min."); }
			else
			{
				if (_busy) ImGui.BeginDisabled();
				if (ImGui.Button("Shout" + ShoutCount(_route.text) + "##rsh")) RouteShout(l, w, here.key);
				if (_busy) ImGui.EndDisabled();
			}
		}
		else Wrapped(Muted, "Stand in one of the route's cities on a route world – then the shout button shows up here.");

		ImGui.Spacing();
		var next = NextStop();
		if (next != null)
		{
			bool can = ls && (_goStep == 0 || _goStep == 3) && !(next.Value.world.Equals(cw, StringComparison.OrdinalIgnoreCase) && Place(next.Value.place)?.tt == tt);
			if (!can) ImGui.BeginDisabled();
			if (ImGui.Button($"Travel to the next stop: {next.Value.world} – {Place(next.Value.place)?.name}")) Go(next.Value.world, next.Value.place);
			if (!can) ImGui.EndDisabled();
		}
		else ImGui.TextColored(Good, "Every stop has been shouted at – well done!");
		string home = _route.home != "" ? _route.home : (Services.ObjectTable.LocalPlayer?.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
		if (home != "" && !home.Equals(cw, StringComparison.OrdinalIgnoreCase) && ls)
		{
			ImGui.SameLine();
			if (ImGui.SmallButton("Back to " + home)) GoHome();
		}

		// all stops
		ImGui.Spacing();
		ImGui.Separator();
		string dc = "";
		int n = 0;
		foreach (var s in _route.stops)
		{
			if (s.dc != dc) { dc = s.dc; ImGui.TextColored(Ice, dc); }
			foreach (var p in _route.places)
			{
				var last = LastShout(s.world, p.key);
				long left = WaitLeft(s.world, p.key);
				ImGui.Text($"  {s.world}" + (_route.places.Count > 1 ? " · " + p.name : ""));
				ImGui.SameLine();
				if (last != null) ImGui.TextColored(left > 0 ? Good : Muted, $"{(left > 0 ? "✓ " : "")}{last.by}, {(Now - last.at) / 60} min ago");
				else ImGui.TextColored(Fire, "not yet");
				bool there = s.world.Equals(cw, StringComparison.OrdinalIgnoreCase) && p.tt == tt;
				if (ls && !there && (_goStep == 0 || _goStep == 3))
				{
					ImGui.SameLine();
					if (ImGui.SmallButton("Go##rgo" + n)) Go(s.world, p.key);
				}
				n++;
			}
		}
		ImGui.Spacing();
		Wrapped(Muted, $"Your owner sets the route on venuekit.club (Plugin → Shout route). Every place gets one shout every {_route.gap} minutes – the list shows everybody's shouts tonight, so you never shout where a colleague just was.");
	}
}
