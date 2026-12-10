Town Walls (Meitou)
===================

Closes the gaps in the walls of the big towns, gives the towns that have hardly any wall a new ring with gates, and gives each town's walls,
old and new, a shade of their own so you can tell one town's walls from the next.

What it does
- Gaps closed: where a town's own wall stops and starts again, the gap is filled with the same wall (same piece, same height), following the
  old wall line. Where a building stands in the way, the new wall goes round it; where that is not possible a short opening stays.
- New rings: Black Desert City, Bad Teeth, Brink, The Hub, Shark and Squin had little or no outer wall. They get a ring 20 m
  outside their buildings in their faction's style (United Cities and Tech Hunters: Defensive Wall II; Holy Nation and Skeletons: Defensive
  Wall III; Shek, Hub, Mongrel, Fish Isle: Makeshift Wall; Swampers: Swamp Fence).
- Gates: real gate buildings on the open sides (and towards neighbouring towns), standing level on the ground. They start open and
  unlocked. Like the game's own gates, a town's gate guards may live in them. Where no gate can stand level, a 6 m opening is left
  instead, so no town is ever shut in. Each gate has a name from where it stands ("Brink north gate (west)").
- Gates at night (setting): like the town's own gates (their guards may lock them at night, the default), always open, or shut and locked
  from sunset to sunrise.
- Shut gates when raiders come (setting, off by default): when a hostile army marches on a walled town, the town closes and locks its new
  gates while the army is within 200 m of the town or attacking it, and opens them again when the attack is over. Raiders then have to break
  the gates. A message says so when you are there. Gates you own are never touched.
- Gate labels (setting): hold the highlight key (Alt) and each new gate near the camera shows its name and whether it is open, shut or
  locked, and why ("raid", "night"). Shown through walls and buildings, so you can find the way in.
- Shades: each town gets one shade from a soft palette of 12 (sand, slate, moss, rust, ...), different from the towns around it. It tints the
  wall pieces of the town, old and new, and nothing else. Or the shades follow the ruling faction (setting): a town's walls take its
  faction's shade (Holy Nation ice, Shek rust, United Cities sand, ...) and change when the town changes hands.
- Burnt walls (setting): when most of a town's buildings lie in ruins, its walls look scorched and dark, and clean again once it is rebuilt.
- Missing wall collision: some mods' walls and buildings name their collision file at a path Meitou does not search, so people walk through
  them. Town Walls looks such a file up by name in your enabled mods, as the original game does (setting "Find missing wall collision"). Of
  several files with that name it takes the one in the matching folders. The navmesh near your start position, which Meitou builds before
  code mods start, is built again once such files are found.
- A look at your world: once the game shows the world, Town Walls counts its pieces in your world and finds new wall pieces that stand
  inside buildings other mods placed (mods that rebuild these towns), naming the building and the file that placed it. See the console.

Settings: Esc > Settings > Mods > Town Walls. On Meitou 0.20.1 and later the page has sections (Gates, Collision, Shade of each town) and
hides what does not apply; older games show one list. Your choices are kept by the game (meitou.user.json), also across updates.

Console (Insert, or Ctrl + backquote): townwalls status | near <x> <z> | towns | gates [town] | open|shut|auto <town|all> | conflicts | collision
- gates: every new gate with its state. open / shut: opens (or shuts and locks) a town's new gates and holds them so; auto: back to the
  settings. The hold is saved with the game.
- conflicts: new pieces standing in other mods' buildings. Meitou's level editor can clear a piece by its key.
F10 rows: the wall piece at the screen centre (to the whole length of a wall section), the nearest new gate, and the status.

Towns: gaps closed in Drifter's Last, Heng, Sho-Battai, Mourn, Blister Hill, Clownsteady, Catun, Stack, Black Scratch, Mongrel and
Fish Isle. New rings: see above. Shade only: Heft and Stoat (already closed), Admag (its one gap is a cliff path), Bark and Flats Lagoon
(the open side is water), World's End (a ring there shut the town in on the walking map). 853 new pieces in all: about 740 wall
sections, 90 joints and 18 gates, with 26 openings.

How it was made
The walls were placed by a program, then checked with Meitou's own code: every piece keeps 1 m from every other building's collision, no
piece floats above the ground or sinks in more than a third of its height, and on Meitou's own walking map every town can still be
reached from 8 points round it, and 17 of the 18 gates are walked straight through.

Install
- Subscribe on the Workshop (or put the TownWalls folder in Kenshi\mods), then enable TownWalls in the Meitou launcher.
- Works with new games and existing saves (the new walls appear when you load).

Compatibility
- Meitou only (0.17.3 and later). The map part is made against the base game: mods that rebuild these towns (move or add buildings) may put
  a building where a new wall stands; "townwalls conflicts" in the console lists them.
- Town Colours and other mods that colour buildings: no conflict (walls are left alone by Town Colours).
- Removing the mod: Meitou places town buildings from the map files, not from saves, so the walls go with the mod; a save made with it keeps
  only harmless entries for them.

Version 0.2.0 (2026-11-16): gate settings (night, raids), gate names and Alt labels, console gate orders, shades by ruling faction, burnt walls
in ruined towns, the look at your world (count and conflicts), a settings page with sections on newer games. Fixes: a shade switched off now
leaves the walls at once (it stayed on walls already drawn); the collision search no longer holds up loading on long mod lists, picks the
right file among same-named ones, applies the whole session as set at start, and repairs the navmesh built before it started; "near" measures
to the whole wall section; the shade work skips shadow passes.
Version 0.1.0 (2026-11-16): first release.
