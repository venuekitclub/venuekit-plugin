using Dalamud.Game.ClientState.Objects.SubKinds;
using System.Numerics;
using System.Text.Json;

namespace SunsetShowdown;

// 🏆 Watching tournament matches in the game (Settings → "Watch tournament matches nearby", ON by default).
//  • venuekit.club sends the running tournament matches with the two players' character hashes (sdpPoll → "live")
//  • the plugin compares them with the players around you – only here, on your PC: no names or hashes of others are sent
//  • when both players of a match stand nearby, their cards float in front of them (World.cs), with all effects and rolls
//  • nothing secret: planned skills and switches only show when the lanes are fought (sdpWatch)
// Your own match always comes first.
public sealed partial class Plugin
{
	private List<(string Id, string A, string B, string T)> _tLive = new();
	private string _watchId = "";
	private Game? _watch;
	private DateTime _watchAt = DateTime.MinValue, _watchScanAt = DateTime.MinValue;
	private bool _watchBusy;
	private ulong _watchA, _watchB;
	private readonly Dictionary<ulong, (string Key, string Hash)> _hashOf = new();

	private bool OwnMatchRunning => _gameId != "" && _game != null && _game.Status != "done";

	private static List<(string, string, string, string)> ParseLive(JsonElement r)
	{
		var l = new List<(string, string, string, string)>();
		if (r.TryGetProperty("live", out var lv) && lv.ValueKind == JsonValueKind.Array)
			foreach (var x in lv.EnumerateArray()) if (x.ValueKind == JsonValueKind.Object) l.Add((J.Str(x, "id"), J.Str(x, "a"), J.Str(x, "b"), J.Str(x, "t")));
		return l;
	}

	// every frame (framework thread): find a live tournament match nearby, keep its view fresh
	private void WatchTick()
	{
		if (!_cfg.WatchTournaments || !Connected || _tLive.Count == 0 || OwnMatchRunning) { WatchStop(); return; }
		var me = Services.ObjectTable.LocalPlayer;
		if (me == null) { WatchStop(); return; }
		var now = DateTime.UtcNow;
		if (now >= _watchScanAt)
		{
			_watchScanAt = now + TimeSpan.FromSeconds(1);
			var found = new Dictionary<string, IPlayerCharacter>();
			var seen = new HashSet<ulong>();
			foreach (var o in Services.ObjectTable)
			{
				if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
				if (Vector3.Distance(pc.Position, me.Position) > 45) continue;
				string w = pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
				if (w == "") continue;
				string k = pc.Name.TextValue + "@" + w;
				seen.Add(pc.GameObjectId);
				if (!_hashOf.TryGetValue(pc.GameObjectId, out var hk) || hk.Key != k) { hk = (k, CharHash(pc.Name.TextValue, w)); _hashOf[pc.GameObjectId] = hk; }
				found[hk.Hash] = pc;
			}
			foreach (var id in _hashOf.Keys.Where(x => !seen.Contains(x)).ToList()) _hashOf.Remove(id);
			string myHash = _myName != "" && _myWorld != "" ? CharHash(_myName, _myWorld) : "";
			(string Id, IPlayerCharacter A, IPlayerCharacter B)? best = null; float bd = float.MaxValue;
			foreach (var m in _tLive)
			{
				if (m.A == myHash || m.B == myHash) continue;   // you play it yourself
				if (!found.TryGetValue(m.A, out var a) || !found.TryGetValue(m.B, out var b)) continue;
				float d = Vector3.Distance((a.Position + b.Position) / 2, me.Position);
				if (d < bd) { bd = d; best = (m.Id, a, b); }
			}
			if (best == null) { WatchStop(); return; }
			if (_watchId != best.Value.Id) { _watchId = best.Value.Id; _watch = null; _watchAt = DateTime.MinValue; }
			_watchA = best.Value.A.GameObjectId; _watchB = best.Value.B.GameObjectId;
		}
		if (_watchId != "" && !_watchBusy && now - _watchAt > TimeSpan.FromSeconds(2))
		{
			_watchBusy = true; _watchAt = now;
			string id = _watchId, key = _cfg.Key;
			_ = Task.Run(async () =>
			{
				try
				{
					var g = Game.Parse(await _api.Call("sdpWatch", key, id));
					await Services.Framework.RunOnFrameworkThread(() => { if (_watchId == id) _watch = g; });
				}
				catch (Api.ApiException e)
				{
					// over or not watchable (any more): forget it until the next list
					await Services.Framework.RunOnFrameworkThread(() => { if (e.Auth) { Dropped(e.Message); return; } _tLive.RemoveAll(x => x.Id == id); if (_watchId == id) WatchStop(); });
				}
				catch (Exception e) { Services.Log.Info("watch: " + e.Message); }
				finally { _watchBusy = false; }
			});
		}
	}

	private void WatchStop() { _watchId = ""; _watch = null; _watchA = _watchB = 0; }

	// the two players of the watched match (null when one of them is gone)
	private (IPlayerCharacter A, IPlayerCharacter B)? WatchChars()
	{
		if (_watch == null || _watchA == 0 || _watchB == 0) return null;
		IPlayerCharacter? a = null, b = null;
		foreach (var o in Services.ObjectTable)
		{
			if (o is not IPlayerCharacter pc) continue;
			if (pc.GameObjectId == _watchA) a = pc; else if (pc.GameObjectId == _watchB) b = pc;
		}
		return a != null && b != null ? (a, b) : null;
	}
}
