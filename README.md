# Jobs & Gigs 1.0

A free single-player script mod for Grand Theft Auto V Enhanced (Story Mode). Not affiliated with or endorsed by Rockstar Games.

Fifteen jobs around Los Santos and Blaine County for Michael, Franklin and Trevor. Two of them start from your phone, and the rest start when you get in the right vehicle. It only uses the game's own vehicles, clothes and places, and there is nothing to buy or keep up with.

## Requirements

Install these yourself first. The mod never bundles them.

| What | Why | Where to get it |
|---|---|---|
| **GTA V Enhanced**, Story Mode | The game | Steam, Epic or the Rockstar Games Launcher |
| **BattlEye off** | Script mods can't load with it on | Rockstar Games Launcher > Settings > GTA V Enhanced, or add `-nobattleye` to the launch options |
| **Script Hook V** | Loads script mods into the game | http://www.dev-c.com/gtav/scripthookv/ |
| **Script Hook V .NET Enhanced** | Runs .NET script mods like this one | https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases |
| **LemonUI** (the SHVDN3 build, 2.2 or later) | The game-style menus | https://github.com/LemonUIbyLemon/LemonUI/releases |
| **iFruitAddon2** (3.x) | The Jobs contact on your phone (optional: without it, set `MenuKey` in the INI) | https://github.com/Bob74/iFruitAddon2/releases |
| **.NET Framework 4.8** | Needed by Script Hook V .NET (already on most Windows 10 and 11 PCs) | https://dotnet.microsoft.com/download/dotnet-framework/net48 |
| **Visual C++ Redistributable** (x64, latest) | Needed by Script Hook V .NET (already on most PCs) | https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist |

After a GTA V update, wait for Script Hook V to update before playing or reporting bugs.

Playing on the older Legacy edition? It should work but hasn't been tested there yet. Use the Script Hook V .NET nightly build instead: https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases

## Install

As with any mod, back up your saves first (`Documents/Rockstar Games/GTAV Enhanced/Profiles`). Jobs & Gigs never touches GTA's own saves, but a backup costs nothing.

1. Install everything in Requirements
2. Copy the contents of this zip's `scripts` folder into `<GTA V>\scripts\`: `JobsAndGigs.dll`, `JobsAndGigs.ini` and the `JobsAndGigs` folder
3. Start Story Mode and call **Jobs** on your phone

Your ratings and settings are saved in `Documents\Jobs & Gigs`, outside the game folder, so reinstalling never wipes them.

## The jobs

Start these from the **Jobs** contact on your phone:

- **Food Delivery (Lukewarm):** pick up orders from restaurants and get them to the door while they're still hot, by car, by bike or on foot
- **Rideshare (Strangr):** drive passengers in your own car and pick up people who wave you down; some want speed, some want a smooth ride, and a few run off without paying

Get in the right vehicle and hold the button to start these:

- **Trucking:** haul fuel, containers, timber and freight from the Port of Los Santos with any semi truck
- **Courier:** carry parcels from a parcel truck to the door; some are fragile
- **Tow Truck:** hook up broken-down and badly parked cars and take them in
- **Paramedic:** help people who are hurt, were in a car crash or collapsed, then reach the hospital fast without crashing
- **Firefighter:** put out burning cars, dumpsters and houses before the fire grows
- **Bus Driver:** drive a city or airport route and keep your passengers comfortable
- **Garbage Collector:** collect trash bags around a neighborhood and load them into the truck
- **Cash Transit:** collect cash from businesses and get it to the bank, sometimes with robbers on your tail; you can also keep the money, if you can live with the police and a week without that job
- **Chauffeur:** drive a picky VIP between hotels, clubs and sights in a stretch limo
- **Vigilante:** chase down one suspect after another in a police car; they flee by car, by motorcycle or on foot, may steal a car to get away, and get tougher and pay more until one escapes
- **Roadside Mechanic:** fix flat tires, dead batteries and overheated engines in a utility truck
- **Air Cargo:** fly a small plane from a country airfield, drop crates on target and land again
- **Paper Route:** ride a bicycle past houses in Vespucci or Davis and throw a paper at each door

Not sure where to find a vehicle? **Jobs > Find Work** lists every vehicle job and sets a route to where its vehicle waits.

## Pay, ratings and uniforms

- Pay is at Story Mode scale: simple jobs pay least, and the risky or skilled ones pay most
- Good work earns tips and bonuses such as Still Hot, Smooth Ride, Punctual and Night Rush
- Each character has a rating for every job, and a high rating brings better tips
- Almost every job has its own uniform for Michael, Franklin and Trevor, which goes on when your shift starts and comes off when it ends
- You can wear your own clothes for any job instead, or turn the uniforms off under **Jobs > Settings**
- Cancel a job or go off duty whenever you like with no penalty

## Controls

| What | Controller | Keyboard |
|---|---|---|
| Open the Jobs menu | Call Jobs on your phone | Call Jobs on your phone, or the `MenuKey` you set in the INI |
| Start a vehicle job or take an offer | Hold D-pad Right | Hold E |
| Pick up, deliver or use something | D-pad Right | E |
| Unhitch a trailer | Hold D-pad Right | Hold H |

Ignoring a start prompt does nothing, and the prompts can be turned off in the settings.

## Settings

The everyday ones are in the game under **Jobs > Settings**. Everything else is in `scripts\JobsAndGigs.ini`, with each line explained in the file: pay, offer timing, switching single jobs off, robbery chance and more.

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

## With Fronts & Rivals

Made to run side by side with [Fronts & Rivals](https://github.com/RetchERez/GTAV_FrontsAndRivals), and tested with both installed:

- Each has its own phone contact, menu, keys and save folder, and the two menus never open on top of each other
- Jobs leave out stops right next to a gang front, so a delivery never walks you into a crew's line of fire
- Your bodyguards and called-in crew can ride along, and jobs wait for a free seat when they fill the car
- With Fronts & Rivals 4.0 or later, front crews keep the peace while you're on a job (attacking one fails it), and place names show in the owning crew's color

## Uninstall

Delete `JobsAndGigs.dll`, `JobsAndGigs.ini` and the `scripts\JobsAndGigs` folder. Your ratings stay in `Documents\Jobs & Gigs`; delete that too for a clean slate.

## How this was made

Designed, directed and playtested by Retch. The code, data and documentation were written with Claude, an AI assistant from Anthropic.

Thanks to the makers of Script Hook V, Script Hook V .NET Enhanced, LemonUI and iFruitAddon2.

If something goes wrong, `scripts\JobsAndGigs\JobsAndGigs.log` records what happened; include it with any bug report.
