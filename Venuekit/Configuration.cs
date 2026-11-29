using Dalamud.Configuration;

namespace Venuekit;

// one connected venue (made with a one-time code from that venue's website; the key is never shown)
[Serializable]
internal sealed class Link
{
	public string Key = "";
	public string Slug = "";
	public string Venue = "";
	public string Me = "";
	// guest counter of this venue
	public string CountNight = "";      // the night the hashes below belong to
	public List<string> Seen = new();   // salted hashes – never names
	public int Sent = -1;               // last number sent for CountNight
	// stamps: hashes of the guests already reported tonight
	public string StampNight = "";
	public List<string> StampDone = new();
	// gil received in trades tonight (partner names stay on this PC – only totals per category go to Venuekit)
	public string IncomeNight = "";
	public List<IncomeEntry> Income = new();
	public string IncomeSent = "";
}

[Serializable]
internal sealed class IncomeEntry
{
	public long At;
	public long Amount;
	public string Partner = "";
	public string Cat = "";        // payroll category, "" = ignore
	public bool TipIncluded;
	public long Tip;
}

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
	public int Version { get; set; } = 3;
	public string BaseUrl = "https://venuekit.club";

	// all venues this staff member works for
	public List<Link> Links = new();

	// version 2 (one venue) – moved into Links on start
	public string Key = "";
	public string Slug = "";
	public string Venue = "";
	public string Me = "";
	public string CountNight = "";
	public List<string> Seen = new();
	public int Sent = -1;

	// guest counter
	public bool CountGuests = true;
	public string Salt = "";            // random per install – names are only kept as salted hashes

	// shout reminders
	public bool ShoutSound = true;
	public List<string> ShoutsDone = new();   // "<slug>|<night>|<id>|<due>"

	// door helper (names stay on this PC, in memory only)
	public bool DoorHelper = true;
	public bool DoorChat = false;              // also print "New guest: …" in your own chat log (only you see it)

	// bar income
	public string IncomeDefault = "Bar";

	// raffle
	public int RaffleMax = 999;
	public string RaffleAnnounce = "/sh Raffle time! Type /random {max} now – the highest roll wins!";
	public string RaffleWinner = "/sh Congratulations {name} – you won the raffle with a {roll}!";
}
