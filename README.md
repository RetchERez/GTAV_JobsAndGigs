# Jobs & Gigs 1.1

A free single-player script mod for Grand Theft Auto V Enhanced (Story Mode). Not affiliated with or endorsed by Rockstar Games.

Fifteen jobs around Los Santos and Blaine County for Michael, Franklin and Trevor. Two of them start from your phone, and the rest start from the right vehicle. It only uses the game's own vehicles, clothes and places, and there is nothing to buy or keep up with.

Version 1.1 makes every job play like the game's own odd jobs: calls come in seconds, the objective sits at the bottom of the screen, and running late costs you money instead of the job. The full list is in [CHANGELOG.md](CHANGELOG.md).

## Requirements

Install these yourself first. The mod never bundles them.

| What | Why | Where to get it |
|---|---|---|
| **GTA V Enhanced**, Story Mode | The game | Steam, Epic or the Rockstar Games Launcher |
| **BattlEye off** | Script mods can't load with it on | Rockstar Games Launcher > Settings > GTA V Enhanced, or add `-nobattleye` to the launch options |
| **Script Hook V** | Loads script mods into the game | http://www.dev-c.com/gtav/scripthookv/ |
| **Script Hook V .NET Enhanced** | Runs .NET script mods like this one | https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases |
| **LemonUI** (the SHVDN3 build, 2.2 or later) | The game-style menus | https://github.com/LemonUIbyLemon/LemonUI/releases |
| **iFruitAddon2** (3.x) | The Jobs contact on your phone (optional: without it, J or RB + D-pad Down opens the Jobs menu) | https://github.com/Bob74/iFruitAddon2/releases |
| **.NET Framework 4.8** | Needed by Script Hook V .NET (already on most Windows 10 and 11 PCs) | https://dotnet.microsoft.com/download/dotnet-framework/net48 |
| **Visual C++ Redistributable** (x64, latest) | Needed by Script Hook V .NET (already on most PCs) | https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist |

After a GTA V update, wait for Script Hook V to update before playing or reporting bugs.

Playing on the older Legacy edition? It should work but hasn't been tested there yet. Use the Script Hook V .NET nightly build instead: https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases

## Install

As with any mod, back up your saves first (`Documents/Rockstar Games/GTAV Enhanced/Profiles`). Jobs & Gigs never touches GTA's own saves, but a backup costs nothing.

1. Install everything in Requirements
2. Copy the contents of this zip's `scripts` folder into `<GTA V>\scripts\`: `JobsAndGigs.dll`, `JobsAndGigs.ini` and the `JobsAndGigs` folder
3. Start Story Mode; a "Jobs & Gigs loaded" line in the feed confirms it's running and says how to open it
4. Call **Jobs** on your phone, or get in a work vehicle

Your ratings and settings are saved in `Documents\Jobs & Gigs`, outside the game folder, so reinstalling never wipes them.

**Updating from 1.0:** copy the new files over the old ones. Ratings and settings carry over. Your 1.0 `JobsAndGigs.ini` still works; the new one has the same values with clearer notes.

## Starting work

**Phone jobs:** call **Jobs** and go on duty for Food Delivery or Rideshare. Offers arrive by text; press the button shown to take one.

**Vehicle jobs:** sit in the work vehicle and hold the button shown in the help box. The prompt stays up while you sit there, so there's no rush. The first call comes a few seconds later and is taken straight away, and more follow until you go off duty.

Not sure where to find a vehicle? **Jobs > Find Work** lists every vehicle job. Pick one and the GPS leads you to where its vehicle is parked, with a blip on the vehicle itself. If you're already sitting in it, Find Work starts the shift.

## The jobs

Start these from the **Jobs** contact on your phone:

- **Food Delivery (Lukewarm):** pick up orders from restaurants and get them to the door while they're still hot, by car, by bike or on foot; walk into the marker at the door to hand the order over
- **Rideshare (Strangr):** drive passengers in your own car and pick up people who wave you down; some want speed, some want a smooth ride, and a few run off without paying

Get in the right vehicle to start these:

- **Trucking:** haul fuel, containers, timber and freight from the Port of Los Santos with any semi truck
- **Courier:** carry parcels from a parcel truck to the door; some are fragile
- **Tow Truck:** hook up broken-down and badly parked cars and take them in
- **Paramedic:** help people who are hurt, were in a car crash or collapsed, then get them to the hospital fast without crashing
- **Firefighter:** put out burning cars, car crashes, dumpsters and house fires with the truck's water cannon or an extinguisher
- **Bus Driver:** drive a city or airport route and keep your passengers comfortable
- **Garbage Collector:** collect trash bags around a neighborhood and load them into the truck
- **Cash Transit:** collect cash from businesses and get it to the bank, sometimes with robbers on your tail; you can also keep the money, if you can live with the police and a week without that job
- **Chauffeur:** drive a picky VIP between hotels, clubs and sights in a stretch limo
- **Vigilante:** chase down one suspect after another in a police car; they flee by car, by motorcycle or on foot, may steal a car to get away, and get tougher and pay more until one escapes
- **Roadside Mechanic:** fix flat tires, dead batteries and overheated engines in a utility truck
- **Air Cargo:** fly a small plane from a country airfield, drop crates on target and land again
- **Paper Route:** ride a bicycle past houses in Vespucci or Davis and throw a paper at each door

## On the job

- The objective shows at the bottom of the screen, and the target has a blip in the game's own colors: yellow for where to go, blue for people and your vehicle, red for fires and suspects
- Pickups, doors and drop-offs have a marker on the ground, as in the game's own jobs
- Leave your vehicle on the way to a stop and you're told to get back in, with a blip on it; the call only ends if you stay far from it for two minutes
- With a wanted level, most jobs wait while you lose the cops, and no new calls come in until you do
- A finished job ends with a "passed" screen showing the fare, tip and total
- Running late costs tips or pay, not the job; only a call left far too long, after a warning, goes to someone else
- Starting a story mission or switching character ends your shift, as the game's own odd jobs do

## Pay, ratings and uniforms

- Pay is at Story Mode scale: simple jobs pay least, and the risky or skilled ones pay most
- Good work earns tips and bonuses such as Still Hot, Smooth Ride, Punctual and Night Rush
- Each character has a rating for every job, and a high rating brings better tips
- Almost every job has its own uniform for Michael, Franklin and Trevor, which goes on when your shift starts and comes off when it ends
- You can wear your own clothes for any job instead, or turn the uniforms off under **Jobs > Settings**
- Cancel a job or go off duty from the Jobs menu whenever you like, with no penalty

## Controls

| What | Controller | Keyboard |
|---|---|---|
| Open the Jobs menu | Call Jobs on your phone, or RB + D-pad Down (on by default without iFruitAddon2, or with `MenuButton=true`) | Call Jobs on your phone, or the `MenuKey` you set in the INI (J without iFruitAddon2) |
| Start a vehicle job | Hold D-pad Right | Hold E |
| Take a Food Delivery or Rideshare offer | D-pad Right | E |
| Pick up, deliver or use something | D-pad Right (some actions are held) | E (some actions are held) |
| Unhitch a trailer | Hold D-pad Right | Hold H |

The help box always shows the button for the next step. Ignoring a start prompt does nothing, and the prompts can be turned off in the settings.

## Settings

The everyday ones are in the game under **Jobs > Settings**, shared by all three characters:

- **Tips** and **Show Tips Again:** short first-time tips in the help box
- **Auto-Accept Offers:** take every Food Delivery and Rideshare offer automatically
- **Street Hails:** let people wave you down while on Rideshare duty
- **Job Icons on Map:** show the job bases on the map while you're off duty
- **Job Info Bars:** time, pay and tips bottom right during a job
- **NPC Voices:** passengers and customers speak in their own game voices
- **Vehicle Job Prompts:** the start prompt in a work vehicle
- **Work Uniforms** and **Wear My Own Clothes:** the job's uniform, or clothes you pick for it
- **Language:** choose one with Left and Right, then press Enter to apply it

Everything else is in `scripts\JobsAndGigs.ini`, with each line explained in the file: pay, call timing, switching single jobs off, robbery chance and more. A choice made in the game wins over the INI.

## Languages

English, French, German, Italian, Spanish, Mexican Spanish, Brazilian Portuguese, Polish, Russian, Turkish, Japanese, Korean, Simplified Chinese and Traditional Chinese.

- By default the mod uses the same language as the game; change it under **Jobs > Settings > Language**
- Turkish isn't one of GTA's own languages, so pick it there
- Japanese, Korean and Chinese only show when the game itself is set to that language
- Translations are machine-assisted; if a line reads wrong, please report it

## Compatibility

- Single-player only; the mod switches itself off if a GTA Online session starts
- It never changes story missions, characters or GTA V's own save files
- Jobs pause or stay off during story missions, Strangers and Freaks, minigames and Director Mode
- In a regular taxi the game's own taxi missions work as usual; any other car is for Rideshare
- Not compatible with other mods that add jobs (yet), since both would hand out the same kind of work

## With Fronts & Rivals

Made to run side by side with [Fronts & Rivals](https://www.nexusmods.com/gta5enhanced/mods/2085), and tested with both installed:

- Each has its own phone contact, menu, keys and save folder, and the two menus never open on top of each other
- Jobs leave out stops right next to a gang front, so a delivery never walks you into a crew's line of fire
- Your bodyguards and called-in crew can ride along, and jobs wait for a free seat when they fill the car
- With Fronts & Rivals 4.0 or later, front crews keep the peace while you're on a job (attacking one fails it), and place names show in the owning crew's color

## Uninstall

Delete `JobsAndGigs.dll`, `JobsAndGigs.ini` and the `scripts\JobsAndGigs` folder. Your ratings stay in `Documents\Jobs & Gigs`; delete that too for a clean slate.

## Reporting a problem

`scripts\JobsAndGigs\JobsAndGigs.log` records what happened. Open an issue with the log attached and say what you were doing when it went wrong.

## How this was made

Designed, directed and playtested by Retch. The code, data and documentation were written with Claude, an AI assistant from Anthropic.

Thanks to the makers of Script Hook V, Script Hook V .NET Enhanced, LemonUI and iFruitAddon2.
