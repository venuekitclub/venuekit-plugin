using Dalamud.Configuration;

namespace SunsetShowdown;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
	public int Version { get; set; } = 1;
	public string BaseUrl = "https://venuekit.club";

	// the album this plugin is connected to (the key is secret – it is never shown)
	public string Key = "";
	public string Name = "";
	public string Char = "";

	// album view
	public float CardWidth = 130;
	public bool ShowStats = false;      // Sunset Showdown values on the cards
	public string LastVenue = "";

	// during my own match: other players' /random lines are hidden in my chat (only on my screen)
	public bool HideOtherRolls = true;
}
