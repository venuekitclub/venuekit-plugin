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

	// shout reminders
	public bool ShoutSound = true;
	public List<string> ShoutsDone = new();   // "<night>|<id>|<due>"

	// door helper (names stay on this PC, in memory only)
	public bool DoorHelper = true;
	public bool DoorChat = false;              // also print "New guest: …" in your own chat log (only you see it)
	public string Welcome = "Welcome to {venue}, {first}! Enjoy your night!";
	public List<string> WelcomeMore = new();  // more whispers after the first one (max 4)
	public int WelcomeMode = 0;                // 0 = whisper (/tell Name@World), 1 = /say, 2 = text as it is

	// raffle
	public int RaffleMax = 999;
	public string RaffleAnnounce = "/sh Raffle time! Type /random {max} now – the highest roll wins!";
	public string RaffleWinner = "/sh Congratulations {name} – you won the raffle with a {roll}!";

	// stamps via staff: hashes of the guests already reported tonight
	public string StampNight = "";
	public List<string> StampDone = new();
}
