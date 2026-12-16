# Jobs & Gigs 1.1.0

Fifteen jobs for GTA V Enhanced Story Mode, for Michael, Franklin and Trevor. 1.1 makes every job play like the game's own odd jobs: get in, and the work comes to you.

**Made with AI:** designed, directed and playtested by Retch. The code, data and documentation were written with Claude, an AI assistant from Anthropic.

## Why 1.1

A player found Firefighter awkward to start, and its first call ended after about 10 seconds because the game put the fire out by itself. That's fixed, and every job was reworked around how the game runs its own odd jobs.

## Highlights

- **Faster start:** sit in the work vehicle and hold the button; the prompt stays while you sit, and the first call comes a few seconds later and is taken straight away
- **Find Work:** a blip on the parked work vehicle and a GPS route to it
- **Native look:** objectives at the bottom of the screen, ground markers at pickups, doors and drop-offs, blips in the game's colors, and a "passed" screen with fare, tip and total
- **No silent fails:** "Get back in the vehicle" with a blip, and "Lose the cops" while wanted, instead of hidden timers
- **Fair timing:** lateness costs tips or pay, not the job; Tow Truck and Trucking cut the pay in steps
- **Firefighter:** real spraying; flames don't light again under you; burning cars, crash fires, dumpsters and house fires; full pay for about 2 minutes past the drive, then less, never below half
- **Paramedic:** only the drives are timed
- **Vigilante:** suspects drive normally until they notice you; a long fight no longer counts as an escape
- **Cash Transit:** robbers don't bring the police; if time runs out on the way to the bank, you're paid for what you collected
- **Rideshare:** passengers board the way the game's taxi fares do and speak; being late costs only the tip
- **Food Delivery:** walk into the marker at the door to hand the order over
- **Paper Route:** the full tip within 5 minutes plus 1 per house, and near misses count
- **Settings shared** by all three characters; the language applies when you press Enter
- **Fixes:** helmet and uniform fixes, normal plates on vehicles you keep, saves that keep working in a OneDrive-synced Documents folder, the shift ends when a story mission starts
- All new text in 14 languages

The full list is in [CHANGELOG.md](https://github.com/RetchERez/GTAV_JobsAndGigs/blob/main/CHANGELOG.md).

## With Fronts & Rivals

Made to run side by side with [Fronts & Rivals](https://www.nexusmods.com/gta5enhanced/mods/2085), and tested with both installed:

- Separate phone contacts, menus, keys and save folders; the two menus never open on top of each other
- Jobs leave out stops right next to a gang front, so crews don't open fire on a delivery
- Bodyguards and called-in crew can ride along
- With Fronts & Rivals 4.0 or later, front crews keep the peace while you're on a job, and place names show in the owning crew's color

## Download

`JobsAndGigs-1.1.0.zip` below. Copy the contents of its `scripts` folder into your GTA V `scripts` folder, then call **Jobs** on your phone or get in a work vehicle.

**Updating from 1.0:** copy the new files over the old ones. Ratings and settings carry over, and your 1.0 `JobsAndGigs.ini` still works.

## Requirements

- GTA V Enhanced, Story Mode, BattlEye off
- [Script Hook V](http://www.dev-c.com/gtav/scripthookv/)
- [Script Hook V .NET Enhanced](https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases)
- [LemonUI](https://github.com/LemonUIbyLemon/LemonUI/releases) (SHVDN3 build, 2.2 or later)
- [iFruitAddon2](https://github.com/Bob74/iFruitAddon2/releases) (optional, adds the Jobs contact to your phone; without it, J or RB + D-pad Down opens the Jobs menu)

## Known issues

- Not compatible with other mods that add jobs (yet), since both would hand out the same kind of work
- Not yet tested on the Legacy edition (it should work with the Legacy requirements)

## Reporting a problem

Open an issue with `scripts/JobsAndGigs/JobsAndGigs.log` attached and say what you were doing when it happened.

Single-player only: it switches itself off in GTA Online. Free. Not affiliated with Rockstar Games.
