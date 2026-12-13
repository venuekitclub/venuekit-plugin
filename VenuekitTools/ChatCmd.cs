using Dalamud.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace VenuekitTools;

// Chat commands in every client language: shouts are written with English commands (/sh, /yell …).
// On a German, French or Japanese client the plugin looks the command up in the game's own command list
// (English and client language side by side) and uses the client's command if the English one is not known there.
internal static class ChatCmd
{
	private static readonly Dictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

	public static string Local(string msg)
	{
		if (string.IsNullOrEmpty(msg) || msg[0] != '/') return msg;
		try
		{
			if (Services.ClientState.ClientLanguage == ClientLanguage.English) return msg;
			int sp = msg.IndexOf(' ');
			string cmd = sp < 0 ? msg : msg[..sp], rest = sp < 0 ? "" : msg[sp..];
			string loc;
			lock (Cache) { if (!Cache.TryGetValue(cmd, out loc!)) { loc = Find(cmd); Cache[cmd] = loc; } }
			return loc + rest;
		}
		catch (Exception e) { Services.Log.Warning("command language: " + e.Message); return msg; }
	}

	private static string Find(string cmd)
	{
		var en = Services.Data.GetExcelSheet<TextCommand>(ClientLanguage.English);
		var cl = Services.Data.GetExcelSheet<TextCommand>();
		foreach (var r in en)
		{
			var names = Names(r);
			if (!names.Any(n => n.Equals(cmd, StringComparison.OrdinalIgnoreCase))) continue;
			if (!cl.TryGetRow(r.RowId, out var c)) return cmd;
			if (Names(c).Any(n => n.Equals(cmd, StringComparison.OrdinalIgnoreCase))) return cmd;   // the client knows the English command
			bool isShort = r.ShortCommand.ExtractText().Equals(cmd, StringComparison.OrdinalIgnoreCase) || r.ShortAlias.ExtractText().Equals(cmd, StringComparison.OrdinalIgnoreCase);
			string pick = isShort ? c.ShortCommand.ExtractText() : "";
			if (pick == "") pick = c.Command.ExtractText();
			return pick != "" ? pick : cmd;
		}
		return cmd;
	}
	private static List<string> Names(TextCommand r) =>
		new[] { r.Command.ExtractText(), r.ShortCommand.ExtractText(), r.Alias.ExtractText(), r.ShortAlias.ExtractText() }.Where(s => s != "").ToList();
}
