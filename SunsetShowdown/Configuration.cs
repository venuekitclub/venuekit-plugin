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

	// (old) /random rolls – since 0.5.0 venuekit.club rolls, kept so old settings still load
	public bool HideOtherRolls = true;

	// Venuekit chat: translate other people's messages into my language
	public bool ChatTranslate = true;

	// 🌍 matches in the game world (World.cs) – a test, off by default
	public bool WorldCards = false;
	public bool WorldFixed = false;
	public bool WorldControls = true;   // skills, Fight and chat next to the cards in the world
	public float WorldSize = 1f;
	public float WorldHeight = 0f;
	public bool WatchTournaments = true;
	public bool Sfx = true;            // 🔊 sound effects of the world view (Sfx.cs) – follow the game's sound-effects volume
	public float SfxVolume = 0.5f;   // 🏆 tournament matches nearby (Watch.cs) – on by default
}
