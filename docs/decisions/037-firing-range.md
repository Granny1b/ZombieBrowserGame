# ADR 037: The firing range

| | |
|---|---|
| **Status** | Accepted (the plan's brief for this thread, `docs/wave-3.md`) |
| **Date** | 2026-12-23 |
| **Roadmap item** | Phase 3 "Firing range" (ADR 005, W17) |
| **Builds on** | ADR 005 (weapons), ADR 006 (the crowd's place in the server), ADR 012 (Try it) |
| **Guide for the owner** | `docs/guides/models-and-weapons.md` |

## Context

The Weapon Creator shows what a weapon should do, from `TtkModel`. Nothing showed what it does in the hands: how many shots of a real burst hit, where the recoil takes them, how much of a shotgun's load arrives. ADR 005 left the shotgun's pellet shares untested "until the range".

## Decisions

**R1. A button "Firing range" beside "Try it"** in the Weapon Creator. It is the same start (`TryWeapon`: grey box, host, the weapon through the dev loadout) plus one flag in the editor's `SessionState`, kept by `FiringRange.Wanted`. The range builds itself when play starts and is gone with it. Nothing is in a scene or a prefab.

**R2. The targets are a small crowd of their own, not bots.** `FiringRangeTargets` stands in the place of the zombies (`ICrowdServer`, `ICrowdView`). A shot at a target takes the game's whole way: weapon step, fire request, rewind, hit shapes of a player (a pose with body 0), spread, `DamageService`, hit marker. The targets only listen: they wrap `ResultSink` and `Armor`, and put both back when the server stops.

This differs from W17, which chose bots on marks because server dummies would have needed a new kind of entity. Since ADR 006 that place exists. Bots would need a player build that is as new as the weapon, a launcher and one process per target; the click would take minutes. What bots would add is missing here: network delay, and targets that crouch or run. The panel says the first.

**R3. An assembly that no build has.** Everything is in `Game.FiringRange` with the define constraint `UNITY_EDITOR`. It is not an Editor assembly, because components of those cannot be added in play mode. A test asks Unity's list of player assemblies.

**R4. Measured beside paper.** The panel shows shots, hits, parts of the body, pellets, damage, damage per second and the last kill. "Damage" is the health a target really lost, and the damage per second on paper is counted the same way. "On paper" is `TtkModel` with every shot in the body, for the same weapon, the real distance and the same armour. The settings come with each shot, so parts on a weapon show up without a change here.

**R5. The recoil trace** draws each shot of the newest spray beside where the weapon's recoil alone would have put it. The gap between the two is the player's mouse.

**R6. Armour: none, light, heavy (key J).** Light is the weakest vest and helmet of the item list. Heavy is the strongest tier the combat rules want weapons judged against (`ArmorPreviewTiersPermille`); no such item exists, and the panel calls it a test value. Armour on a target does not wear out.

**R7. What the range changes on its host while it runs,** in memory only: no zombies (switched off until the targets stand, because both install themselves in no promised order), kill feed off (it knows players only), the start places moved to the firing line, and a crate of rounds emptied into the backpack when few are left (`IInventoryServer.DropCrate`, the way of mission rewards).

**R8. Rules of the targets.** A dead one stands up after 2 s. One that was hit and left alone for 5 s is whole again, or the next kill would look too fast. Another weapon or key K starts everything over; a shot fired before that moment, also a bolt still in the air, hurts but is not counted, and the target is whole again a tick later. Neighbours stand far apart, so pellets that pass a near target do not start the clock of the one behind it.

## Checked

- `Game.Tests.FiringRange`: for every gun in the catalog, every fire mode, all six distances and all armours, a burst through the real weapon step, shot check, damage service and targets needs exactly the shots and the time of `TtkModel`. Where the magazine does not kill, the model says so too or the target is out of range. No committed number is pinned.
- Real runs as host in the editor, played by a script through the game's own input: 
  - carbine and bolt-action rifle, 6 targets with 3 armours each, held against the recoil: 36 of 36 kills with the shots and the time of the paper (carbine without armour 6 shots and 0.43 s up to 54 m, 8 and 0.60 s at 154 m; the rifle 2 and 1.33 s);
  - carbine without holding against it: 73 shots do not kill at 50 m, and the trace climbs 5.1 degrees in 16 shots, as the pattern says (5.25);
  - with 20 zombies set, once in the normal order and once with their server already running before the range arrived: the range switches them off, 6 of 6 targets die as on paper both times (carbine, no armour);
  - the spare rounds never ran out; no exception, no refused shot.
- After play mode git is clean.
- The full EditMode run: 2383 of 2383.

## Finding: the shotgun is weaker than its tables say

300 steady shots at the chest per distance, through the server's own spread and shot check (`ThePelletsThatArrive_GetFewerWithTheDistance` prints this for every weapon with pellets). "Assumed" is what the Weapon Creator's charts and the rule checks used until this finding, "worked out" what they use now:

| Pump shotgun | 5 m | 10 m | 15 m | 25 m | 50 m |
|---|---|---|---|---|---|
| aiming | 100 % | 36 % | 26 % | 15 % | 3 % |
| from the hip | 79 % | 28 % | 21 % | 8 % | 2 % |
| assumed | 100 % | 75 % | 61 % | 33 % | 13 % |
| worked out, aiming | 100 % | 36 % | 27 % | 15 % | 4 % |

Fights were never affected by the assumed numbers, only what the tools promised.

**R9. The share is worked out, not typed in** (2026-12-23). `PelletModel.HitPermille` fires 200 aimed shots with the weapon's own spread (`SpreadModel`) at the hitboxes of a standing player, always the same ones. The balance rules, the Weapon Creator, the weapon inspector and the range's "on paper" use it, so the next shotgun is right by itself; a test compares it with the shots of the range (within 4 points). The old shares stay in the combat rules, unused, because the content hash and the published content cover them. No weapon changed, and the hash is the same.

What followed from it:

- On 2026-12-15 the 2 shots at 10 m were decided with assumed shares of 75 %; measured on the firing range it is 36 %, so the gun does not reach the decided 2 shots at 10 m: it needs 3 (1733 ms). Whether it gets less spread is open with the owner. The row in ADR 005 stays as decided, with a note.
- The Weapon Creator's start "Double barrel" kills with its 2 shells up to 9 m, not 12 m: its good range is 9 m now. No weapon in the game was made from it.

On paper only, for the owner's choice (body, no armour; shots, and the time from the first to the last):

| Aimed spread | 5 m | 7 m | 10 m | 15 m | 25 m |
|---|---|---|---|---|---|
| 3.0 degrees (now) | 1 | 2, 0.87 s | 3, 1.73 s | 5, 3.43 s | 12, more than a magazine |
| 2.5 degrees | 1 | 1 | 2, 0.87 s | 4, 2.6 s | 10, more than a magazine |

2.5 degrees is about the widest that gives 2 shots at 10 m (52 % arrive, 49.2 % are needed). It would also make one shot enough at 7 m.

## Not checked

- Nobody has played it by hand yet. The keys J and K were not pressed on a real keyboard: the script called what they call.
- Targets that crouch or move, and shooting with network delay: not part of the range.

## Consequences

- The range runs in the editor only. For a test with delay, use a server and bots as before.
- `ICrowdServer` has one more user. New members need a default body, or the range stops compiling.
