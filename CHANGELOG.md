# Changelog

## 1.1.0 (2026-12-16)

A player found Firefighter awkward to start, and its first call ended after about 10 seconds. 1.1 fixes that and reworks every job to play like the game's own odd jobs.

### Fixed

- Firefighter: the game put small fires out by itself, which ended the call; flames now keep burning until you spray them
- Food Delivery uniform no longer includes a cap
- A bike helmet stays on when a uniform goes on or comes off, and is never saved as a hat
- Switching character takes the uniform off the one you leave
- Vehicles you keep after a job get a normal plate, and the vehicle you're sitting in is no longer deleted when the mod clears up
- Saves keep working in a Documents folder synced by OneDrive
- Language and save loading recover more safely from a bad file

### Starting work

- Vehicle jobs: the start prompt stays up while you sit in the work vehicle; hold the button and the first call comes a few seconds later
- Every vehicle job call is taken straight away, with no second button hold
- Food Delivery and Rideshare offers are taken with one press instead of a hold
- Find Work puts a blip on the parked work vehicle and leads the GPS to it; if you're already in it, Find Work starts the shift
- A "Jobs & Gigs loaded" line in the feed once per game session, saying how to open the menu
- Without the phone add-on, the first tip names the keys that open Jobs
- Starting a story mission or switching character ends the shift, as the game's own odd jobs do

### On the job

- Objectives at the bottom of the screen, with the target named in the game's colors
- Ground markers at pickups, doors and drop-offs, in the game's own style
- Blips in the game's colors: yellow destinations, blue people and work vehicles, red fires and suspects; new blips flash for 10 seconds
- Leaving the vehicle between stops shows "Get back in the vehicle" with a blip on it, instead of a silent timer; the call ends only if you stay far from it for two minutes
- A wanted level hides the destination and shows "Lose the cops" until you do; no new calls while you're wanted
- A "passed" screen with fare, tip and total when a job is done
- Time limits follow the GPS route and are generous; there is no "hurry up" on a call that is only running long
- Paper Route shows a timer for the full tip; it turns red with the game's beeps near the end
- Lateness costs tips or pay, not the job; only a call left far too long ends, after a warning
- Tow Truck and Trucking: lateness cuts the pay in three steps, each with its own message
- Out of the work vehicle between calls: a warning and a blip after a minute, and the shift ends after three

### Jobs

- Firefighter: real spraying with the water cannon or an extinguisher; flames don't light again under you or the truck
- Firefighter: four kinds of call (burning cars, a burning car crash, dumpsters, and a house fire with a resident to rescue); burning cars never blow up on you
- Firefighter: full pay for about 2 minutes past a normal drive to the fire, then 10% less a minute, never below half
- Paramedic: only the drives are timed; treating the patient at the scene has no clock
- Vigilante: suspects drive normally until they notice you; a long fight or a suspect with their hands up no longer counts as an escape
- Cash Transit: fighting off robbers doesn't bring the police; if time runs out on the way to the bank, you're paid for the cash collected
- Rideshare: passengers walk over and get in the way the game's taxi fares do, speak in their own voices, and lateness costs only the tip
- Food Delivery: walk into the marker at the door to hand the order over
- Paper Route: the full tip within 5 minutes plus 1 minute per house; throws that land near the porch count
- Tow Truck: a car on its side or roof is set back on its wheels after a few seconds
- Bus Driver, Garbage Collector and Chauffeur: passengers, bags and clients are in place before you come into view

### Settings

- Settings changed in the game are shared by Michael, Franklin and Trevor
- Language: choose with Left and Right, then press Enter to apply; Japanese, Korean and Chinese are only listed when the game runs in that language

### Languages

- All new text in all 14 languages

## 1.0.0 (2026-12-14)

First release.

### Jobs

- Food Delivery (Lukewarm) and Rideshare (Strangr), started from the Jobs contact on your phone
- Trucking, Courier, Tow Truck, Paramedic, Firefighter, Bus Driver, Garbage Collector, Cash Transit, Chauffeur, Vigilante, Roadside Mechanic, Air Cargo and Paper Route, started by getting in the right vehicle
- Find Work lists every vehicle job and sets a route to where its vehicle waits

### Features

- Playable as Michael, Franklin and Trevor, each with their own ratings
- Uniforms for each job, or your own clothes if you prefer
- Pay, tips, ratings and bonuses such as Still Hot and Punctual
- Job info bars in the game's own style
- Only the game's own vehicles, clothes and places; nothing to buy
- Saves kept in Documents\Jobs & Gigs, outside the game folder
- Works side by side with Fronts & Rivals
- 14 languages
