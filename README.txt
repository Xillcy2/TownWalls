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
- Shut gates when raiders come (setting, off by default): when a hostile army marches on a town the game counts as walled, the town closes
  and locks its new gates while the army is within 200 m of the town or attacking it, and opens them again when the attack is over. Raiders
  then have to break the gates. Walled means a new gate stands between walled ground and the outside (Bad Teeth's new ring); towns whose new
  ring has openings (The Hub, Shark, Black Desert City, Brink) are left as they are, since an army would walk round the gates. A town stays
  shut until the attack is over, even if a breach opens it. A message says so when you are there. Gates you own are never touched.
- Breakable walls (setting, on): the full-length sections of the new walls (Defensive Wall II, III and IV, Makeshift Wall and Swamp Fence:
  260 of the 853 new pieces, the ones the game has rubble for) can be broken by the town's enemies: blows in a fight next to them, or raiders
  smashing a way in. Only a character whose faction is hostile to the town's ruler does damage; a brawl between friends does not chip the
  wall. A broken section shows the game's own rubble and leaves a gap anyone can walk through; a message says so when you are there. The
  short pieces, joints and gates do not break (no rubble art); a gate's door can be bashed in, as in the game.
- Rebuilding (setting "Rebuild after", 2 game days): a town rebuilds a broken or damaged wall section or repairs a broken new gate after the timer, once
  an army is no longer attacking, a faction holds the town and it does not lie in ruins. Wall rebuilding waits until your squad leaves the area.
  A gate can be repaired with your squad nearby if the doorway is clear, then follows the gate settings. An option repairs the game's own gates of these towns too (off by default: the game never repairs a town gate).
- Faction banners (setting, on): supported factions hang their own banners at evenly spaced points along uninterrupted wall runs.
  United Cities, Holy Nation, Shek Kingdom, Swampers and Traders Guild have banners. The banner changes with the town's ruler.
  Walls remove their banners when broken, and ruined or unowned towns display none. This feature uses the base game's art.
- Gate labels (setting): hold the highlight key (Alt) and each new gate near the camera shows its name and whether it is open, shut or
  locked, and why ("raid", "night"). Shown through walls and buildings, so you can find the way in.
- Shades: each town gets one shade from a soft palette of 12 (sand, slate, moss, rust, ...), different from the towns around it. It tints the
  wall pieces of the town, old and new, and nothing else. Or the shades follow the ruling faction (setting): a town's walls take its
  faction's shade (Holy Nation ice, Shek rust, United Cities sand, ...) and change when the town changes hands.
- Burnt walls (setting): when most of a town's buildings lie in ruins, its walls look scorched and dark, and clean again once it is rebuilt.
- A look at your world: once the game shows the world, Town Walls counts its pieces in your world and finds new wall pieces that stand
  inside buildings other mods placed (mods that rebuild these towns), naming the building and the file that placed it. See the console.

Settings: Esc > Settings > Mods > Town Walls. The page has sections (Gates, Walls, Shade of each town) and hides what does not apply. Your
choices are kept by the game (meitou.user.json), also across updates.

Console (Insert, or Ctrl + backquote): townwalls status | near <x> <z> | towns | gates [town] | walls [town] | open|shut|auto <town|all> |
conflicts
- towns: each town's pieces, how many break, and whether it counts as walled now.
- gates: every new gate with its state, its repair time and its gate codes. open / shut: opens (or shuts and locks) a town's new gates and
  holds them so; auto: back to the settings. The hold is saved with the game.
- walls: the broken and damaged sections, how long ago, and when they are rebuilt (or what they wait for).
- Test orders: break <piece key | x z> breaks a section at once, gatebreak <town|all> breaks a town's loaded new gates, hurry <town|all>
  makes the broken things of a town due now (the rule above still decides).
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
- Requires Meitou 0.57.0 or newer (built and tested on 0.57.0).
- The map part is made against the base game: mods that rebuild these towns (move or add buildings) may put a building where a new wall
  stands; "townwalls conflicts" in the console lists them.
- Town Colours and other mods that colour buildings: no conflict (walls are left alone by Town Colours).
- Removing the mod: Meitou places town buildings from the map files, not from saves, so the walls go with the mod; a save made with it keeps
  only harmless entries for them. What broke is kept in the mod's own save data only: without the mod (or with breakable walls off) every
  wall is whole.

Version 0.5.2: made for Meitou 0.57.0. The game's new replay recording reads the list of buildings in a way this mod did not follow, so placing
a building, or buying some houses, could crash the game. Fixed. Needs Meitou 0.57.0 or newer.

Version 0.5.1: made for Meitou 0.48.0. Newer versions of the game changed two calls this mod uses, so walls that raiders break did not show as
broken and the check for other map mods did not run. Both work again. Needs Meitou 0.48.0 or newer.

Version 0.5.0: faction banners on original and new walls for the supported owners, clear-doorway gate repairs and close checks,
perimeter state in the Alt gate labels, and preservation of 0.2.0 gate orders when the mod save is loaded. The map geometry is unchanged.
Version 0.4.0 (2026-11-25): for Meitou 0.23.1 and newer (built and tested on 0.23.1). On Meitou 0.23 the breakable walls, the gate keeping
(night, raids, repair) and the Alt gate labels had stopped with the game's needs-an-update notice; they work again. The setting "Find missing
wall collision" is gone: Meitou itself finds those collision files by name (Town Walls found none it missed on a 749-mod list). A save made
with Town Walls 0.2.0 keeps the walls; the mod's own gate holds start fresh.
Version 0.3.1 (2026-11-23): works with Meitou 0.22.2-nightly.20261123, where the guards lock and open gates through their own AI goals:
the gate settings (Always open, Shut at night, raid lockdown, console open and shut) again keep them from locking or opening a new gate
against the setting (0.3.0 switched that part off there). Nothing changes on older games.
Version 0.3.0 (2026-11-17): breakable walls (the town's enemies can break the full-length sections of the new walls; rubble and a gap you
can walk through), towns rebuild them and repair broken new gates 2 game days later while none of your people are there, the raid lockdown
acts only in towns the game counts as walled, the console shows gate codes and broken walls. Old saves load (nothing is broken in them).
Version 0.2.0 (2026-11-16): gate settings (night, raids), gate names and Alt labels, console gate orders, shades by ruling faction, burnt walls
in ruined towns, the look at your world (count and conflicts), a settings page with sections on newer games. Fixes: a shade switched off now
leaves the walls at once (it stayed on walls already drawn); the collision search no longer holds up loading on long mod lists, picks the
right file among same-named ones, applies the whole session as set at start, and repairs the navmesh built before it started; "near" measures
to the whole wall section; the shade work skips shadow passes.
Version 0.1.0 (2026-11-16): first release.
