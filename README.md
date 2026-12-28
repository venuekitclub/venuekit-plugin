# Venuekit plugins for FFXIV (Dalamud)

This repository has three plugins for [venuekit.club](https://venuekit.club):

- **Venuekit** (`Venuekit/`) – the in-game companion for venue staff
- **Sunset Showdown** (`SunsetShowdown/`) – your trading card album in the game (`/showdown`): connect it with a code from your album on venuekit.club/cards, see your cards, open booster packs
- **Gift Exchange** (`GiftExchange/`) – Secret Santa for your group (`/gift`): collect the gifts, draw (nobody gets their own), hand them out. Everything stays on your PC.
- **Venuekit Tools** (`VenuekitTools/`) – optional automation add-on for the Venuekit plugin (`/vktools`): pay staff with one click, send the shout plan by itself. Only works where the venue owner switched it on. Automation is against the Square Enix terms of service – use at your own risk.

## Venuekit (staff)

- `/venuekit` or `/vk` – open the Venuekit window
- **Connect** once with a code from the website (*My profile → Make a connect code*)
- **Venue location** – owners and managers stand inside the venue and press *Set this place as our venue*
- **Guest counter** – while you are at the venue during opening hours the plugin counts the players it sees
  and sends **only the number** to Venuekit, never names. Names are kept on your PC only as salted hashes
  (to count every guest once) and are reset every night. Members of your venue are not counted.

The plugins never send chat messages by themselves: a shout (Venuekit) or a /random (Sunset Showdown) is only posted when you click the button.

## Install
1. In-game: `/xlsettings` → **Experimental** → **Custom Plugin Repositories**
2. Add `https://raw.githubusercontent.com/venuekitclub/venuekit-plugin/main/repo.json`, tick the box, save
3. `/xlplugins` → search **Venuekit**, **Sunset Showdown**, **Gift Exchange** or **Venuekit Tools** → install
4. Venuekit: type `/vk` and enter your connect code. Sunset Showdown: type `/showdown` and enter the code from your album.

## License
GNU GPL v3 (see `LICENSE`). The Venuekit website and server are separate and not part of this repository.

Sunset Showdown uses [Pictomancy](https://github.com/sourpuh/ffxiv_pictomancy) by sourpuh (AGPL-3.0-or-later) for the optional world view of matches.

Use of third-party tools is at your own risk and not supported by Square Enix.
