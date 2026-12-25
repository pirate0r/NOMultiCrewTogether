# NOMultiCrewTogether

One of you flies. The others work the turrets, fire the weapons, run the jammers, or if the pilot bails out, take the stick.

[Download](https://github.com/pirate0r/NOMultiCrewTogether/releases) · [How to play](GUIDE.md) · [Source](source) · [Report a bug](https://github.com/pirate0r/NOMultiCrewTogether/issues)

> **Early test build.** Expect bugs.

## What you can do

- **Up to four people in one aircraft, one per seat.** It works with all multi-seat aircraft in the base game: Cricket, Compass, Vagrant, Ibis, Chicane, Tarantula, Medusa, Darkreach, Mercator and Alkyon.
- **Drop the Hammer...heads.** The copilot and loadmaster can each remotely pilot the UCAV from before the drop.
- **Loadmaster.** The pilot can hand the cargo to a crew member in the loadmaster slot. Their turret camera shows about where a load with parachutes will land, with a live feed from the cargo bay.
- **Work the turrets from your seat,** with a camera view. Your hits count, and your kills pay you. The self-destructive Ibis 40mm GMG is still in as a bug/feature.
- **Crew Resource Management.** The pilot hands out weapons, cargo, countermeasures, radar, jamming and even the stick, and can take them back.
- **Crew get custom wheels.** The Radial Menu and Weapon Wheel work from your seat, and only show what you can use right now. The Radial Menu also gets two extras for crew: turret camera and change seat.
- **Medusa back seaters can play too.** The big glowing green screens now show the radar, or a live map you can zoom and drag. They can't fly from the back but they can comment on your flying, deploy your weapons and countermeasures.
- **Share targets with your crew.** Double tap their seat number to send. They press target select to accept.
- **Save the aircraft.** If the pilot is killed or ejects, the copilot takes over... seamlessly.
- **Want to get out?** Individually eject from your own seat, or jump out of the door with a parachute, in optional first person perspective.
- **Flying alone?** Switch on **Crew in empty seats** in the options and the game's own crew sit in the seats without a player. The pilot can eject each of them in flight.
- **It's not you, it's them.** Every crew member has an Eject button next to their name. Easier than a text.

![A Medusa back seat with the map on the big screen](images/medusa-map.jpg)

## Quick start with friends

1. Install the mod. You, your friends and the host all need it.
2. The pilot spawns a multi-seat aircraft and waits on the ground.
3. Everyone else presses **F5**, opens **Join a crew** and presses **Ask to join**.
4. The pilot presses **Home** to let them in.
5. The pilot presses **F5**, opens **Manage crew** and hands out jobs.
6. Take off. Crew pick a turret with the game's weapon keys and press **K** for its camera.

**[How to play](GUIDE.md)** walks through a first flight, every seat and every aircraft.

## Install

### With NOMM

[NOMM](https://github.com/Combat787/NOMM) is the Nuclear Option Mod Manager. It installs BepInEx for you. Not yet available on NOMM but hopefully soon™. Until then, you add it from a file.

1. Install NOMM from its [latest release](https://github.com/Combat787/NOMM/releases/latest).
2. Download `NOMultiCrewTogether.dll` from this mod's [releases](https://github.com/pirate0r/NOMultiCrewTogether/releases).
3. In NOMM's library, open the menu, choose **Add from File** and pick the DLL.

### By hand

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in your Nuclear Option folder.
2. Download `NOMultiCrewTogether.dll` from this mod's [releases](https://github.com/pirate0r/NOMultiCrewTogether/releases).
3. Put it in `BepInEx/plugins/NOMultiCrewTogether/`.

## Good to know

- The host and everyone who wants to crew together need the same version of the mod.
- If the host has the mod, players without it can still join and fly as normal, but can't crew or be crewed with.
- If the host doesn't have the mod, nobody in that match can multicrew. If the host's version is different, only players with matching versions can crew up.
- You join on the ground at a friendly airfield. In flight, the only way out is to eject.
- There's no built-in voice chat yet.
- Testing of modded aircraft is ongoing.
- Compatibility with other mods is not guaranteed.

## Compatibility

You can use the mods in this table alongside NOMultiCrewTogether, with some limits. If a feature clashes with another mod, NOMultiCrewTogether usually turns off its own and leaves the other mod alone. For some clashes, a message in the game tells you why.

These combinations haven't been tested in the game. The table is based on each mod's code.

| Mod | What happens with both installed | What you can do |
|---|---|---|
| BOTE | Crew who have BOTE lose the live picture of their locked target. Instead of a blank screen, you'll have a selection of combat watercraft to admire. The other screens, HUD and targeting camera view (K) stay on, and the pilot isn't affected. | Nothing yet, except playing without BOTE. |
| WT Mouse Aim | The copilot can't be handed flight controls while mouse aim is on for them or the pilot. If it's switched on while the copilot flies, the controls go back to the pilot. The copilot's stick is hidden in their cockpit meanwhile, though some aircraft may still show it. A copilot can still take over from a lost pilot. | Both turn mouse aim off (F10 by default) before the copilot flies. |
| NOAutopilot | Nothing is lost, but both mods use Home and End. While its speed hold is on, Home also switches it between Mach and true airspeed, and End toggles its afterburner and airbrake limits. | Change the keys in either mod, or accept and deny in the crew window. |
| NO_EjectFirstPerson | Its first-person view is used when you eject or get out, and NOMultiCrewTogether's stays off. You start out looking straight ahead and can't switch to the outside view, and head trackers like TrackIR don't move the view. Ejecting itself isn't affected. | To use NOMultiCrewTogether's view, set `Enabled` to `false` in that mod's config, or remove it. The first-person switch in NOMultiCrewTogether's options doesn't change that mod. |
| visible_copilots | In aircraft with players in them, NOMultiCrewTogether decides which bodies show. You see everyone in a seat. Empty seats stay empty, unless you switch on **Crew in empty seats** in NOMultiCrewTogether's options. Only the look is affected. | Nothing needed. You don't need it to see your crew, because NOMultiCrewTogether already shows them. |

**Not compatible: other multicrew mods (Meteez's Multicrew and SimpleWSO).** Only use one crew mod at a time. They control the same turrets, weapons and cockpit camera. NOMultiCrewTogether shows a warning if one of them is also installed, but doesn't switch anything off.

For BOTE and WT Mouse Aim, a compatibility add-on is planned to make both mods functional, but it will only be released with the blessing of the respective mod developer.

The message a mod triggers also stays in the crew window for as long as it applies.

## When something doesn't work

**A message says that you, the host or a pilot has an old or newer version.**  
You, the host and whoever you crew with need matching versions. Whoever has the old one updates it, and the same version always matches.

**A message says the host or a pilot doesn't seem to have the mod.**  
Their copy of it didn't answer. They need it installed too, on a version that matches yours.

**You can't join an aircraft.**  
Check that it's on the ground at a friendly airfield, has a free seat, and that its pilot has the mod.

**The crew window says the game has changed.**  
A game update broke the parts it names. The rest should still work. Look for a newer version of the mod.

**A key does nothing or does two things.**  
Look under Keys in the crew window for a clash.

**Something else.**  
[Open an issue](https://github.com/pirate0r/NOMultiCrewTogether/issues) with:

- the mod's version
- the aircraft, your seat, and whether you were the host
- what you expected and what happened
- `BepInEx/LogOutput.log`, from the host as well if you can get it

## License

© 2026 Pirate0r. Free to use, change and share for non-commercial purposes under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). Ask me first for anything commercial. Nuclear Option and everything from it shown here belong to Shockfront Studios.
