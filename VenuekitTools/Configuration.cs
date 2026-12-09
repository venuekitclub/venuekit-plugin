using Dalamud.Configuration;

namespace VenuekitTools;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
	public int Version { get; set; } = 1;
	public string View = "";                      // the venue shown in the window
	public bool PressTrade = true;                // press "Trade" and confirm by itself (else you press it yourself)
	public List<string> ShoutsDone = new();       // "<slug>|<night>|<id>|<due>"
	public Dictionary<string, long> LastShout = new();   // slug → unix time of the last shout sent
	public string PauseNight = "";                // "<slug>|<night>": shouts paused for this night
}
