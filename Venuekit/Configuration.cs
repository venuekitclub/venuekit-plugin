using Dalamud.Configuration;

namespace Venuekit;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
	public int Version { get; set; } = 2;
	public string BaseUrl = "https://venuekit.club";

	// link to a Venuekit member account (made with a one-time code from the website; the key is never shown)
	public string Key = "";
	public string Slug = "";
	public string Venue = "";
	public string Me = "";

	// guest counter
	public bool CountGuests = true;
	public string Salt = "";            // random per install – names are only kept as salted hashes
	public string CountNight = "";      // the night the hashes below belong to
	public List<string> Seen = new();
	public int Sent = -1;               // last number sent for CountNight
}
