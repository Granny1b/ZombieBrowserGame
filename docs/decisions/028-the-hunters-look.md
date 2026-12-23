# ADR 028: The Hunter's look

| | |
|---|---|
| **Status** | Proposed: it is accepted when the lead merges it |
| **State** | Built on `claude/hunter-look-dcf231`, 2026-12-22 and 23, see "Slices" |
| **Date** | 2026-12-22 |
| **Deciders** | Project owner. Draft and build by Claude Code (thread `hunter-look`) |
| **Roadmap item** | Phase 7 look and feel |
| **Supersedes / superseded by** | Adds to [ADR 005](005-weapons-and-combat.md) (the pose model stays and is the fallback) and [ADR 003](003-player-movement.md) (animation) |

## Context

ChatGPT, the project's artist, finished new art for the player character on 21 and 22 December 2026: worn helmet and vest (whole and broken), three fitted backpacks, a harness, a leg holster, and a reference for how the Hunter draws, holsters, aims, fires, reloads, looks up and down and steps to the side. The art is bought or made from bought art, so it stays in the git-ignored folders of the owner's PC. The game used none of it: a player in a helmet looked like one without, and weapons hung in the air beside the hip.

## What does not change

Everything here is a picture. Timings, fire permission, hit boxes, the motor state on the wire and prediction are as before. The stages of the weapon state (server) stay the clock; every motion is a share of the stage it belongs to. A clean clone without the art looks and works as before: the pose model of ADR 005 poses the weapons.

## Decisions

### H1. What is worn goes over the wire as one number, and only when it changes

The server packs helmet, armour and backpack into a `uint` (`WornItems.Pack`): 8 bits per piece, the item's place in the shared item catalog (255 = nothing), and for helmet and armour one bit "broken" (durability 0). It is a `SyncVar` of the player next to `_carried`, so it costs 4 bytes when somebody changes clothes and nothing otherwise. Clients turn it back into item ids with the same catalog. A number that does not fit the catalog shows nothing, instead of the wrong thing.

The server builds the number from the equipment slots where it already says which weapons are carried (`InventoryServer.ShowOnBody`): it only reads. A hit that leaves a vest whole gives the same number, so nothing is sent; the hit that breaks it changes one bit. "Broken" is the same test as for the protection: there is an item, and its durability is 0. Who joins later gets the number with the player's spawn message. That message is 4 bytes longer, so server and web page must match: `SharedContent` part `worn`, and an old page is told to reload.

**A dead player keeps the look it died in.** At death the items move to the body on the ground, so the server says "wears nothing" at once. The picture ignores that while the player is dead: else helmet and vest would vanish in the middle of the fall. The next life is a new player object and shows what it really has. The same holds for the harness and the holster. The limit: somebody who first comes near **after** the death never saw the look, and sees the body without gear.

### H2. One asset per character says what its gear looks like

`WearSet` (asset id `wear.<character id>`) holds the pieces by item id, whole and broken, with their bone; `TransferSet` (`moves.<character id>`) holds the paths of each weapon between body and hands. Both are made by `LocalWearSetup` from the art by name, and live only in the local registry override. Committed code knows ids, names and numbers. No `WearSet` = no gear shown, no `TransferSet` = the old motion. The pieces fit one body mesh only (`WearSet.FitsBody`): a player model with another body gets no gear and the old motion, and keeps its own hat and pack.

The vest is another skinned mesh with the same bones in the place of the body's own, not a second mesh on top: no more draw calls and nothing pokes through.

### H3. Weapons hang on fitted mounts

Each backpack, the harness and the holster carry a point per weapon (`Stow_<weapon>`). The back has room for one long gun and the axe, as the art is fitted; the long gun shown is the last one that was in the hands, else the primary one. The harness is only shown without a backpack and with something to carry.

### H4. Motion as numbers, not as clips

The artist's arm motion comes as clips and as the formulas they were made with. The game uses the formulas (`WeaponHandling`, `WeaponTransfer`): our solver has to put the hands on the weapon in any case, so it would overwrite the arms of a clip, and a formula follows every look angle, crouch and server time. That also keeps the download small. The slow side and back steps are clips (`Hunter_Stand_*`, `Hunter_Crouch_*`), because there the feet are the point.

Where two motions meet (a reload broken off, a weapon change in the middle of a shot, the end of a sprint) the weapon and both hands go on from where they were seen and join the new motion within 0.1 to 0.3 s ("seam"). A hand that stays on the weapon keeps its place on the weapon meanwhile.

### H4b. The long guns take a way of their own past a vest

The artist's path was checked against bones, not against the skin of a vest, and says so. Played as it is, the stock goes 55 to 75 mm into the chest. `TransferSet.LongGunWay` adds to it: off the back the rear hangs beside the forearm, then the gun crosses the chest with the muzzle low to the left, and comes up to the shoulder from there. The left hand turns about the fore-end meanwhile, as a hand does. Its numbers were found by trying some hundred ways against the animation review's own measurements (carbine, and the sniper with its longer stock). They are data of the local asset, set by `LocalWearSetup`, not code.

A hand that holds nothing yet and goes to the next weapon blends its joints, not its palm in space: from the axe behind the back to the holster the wrist would have bent 102° sideways (a wrist can 25°).

### H4c. Where the game leaves the artist's pose

- **The left hand holds the fore-end 10 to 13 cm further back** than the old fit, so that the arm reaches it at every look angle, as in the artist's poses. The place and the fingers are fitted per weapon by `HandFitter.FitSupportsFromCommandLine` and committed as numbers (`WeaponSupportFits`); it is run again only when a grip changes.
- **Looking far down the weapon comes lower and closer** than the artist has it. Held far out, the right forearm would have to roll up to 25° past what a forearm can.
- **From the hip the arms follow the look by 78 %**, else a stock goes into the upper arm.
- **The carry in a sprint stays the pose model's.** Between it and the new hold the weapon takes the pose model's own way round the elbow, and a little more time when no shot is due. When one is due it is as fast as before.

### H4d. Slow steps are a ring of their own in the blend tree

The six step clips (left, right, back; standing and crouched) are played at the 0.9 m/s they were made for, inside the walk ring and the crouch ring, and blend into those at higher speed. `LocalFootworkSetup` starts each clip where its feet go up and down with those of the clip outside it, else the two would cancel each other out. The controller says at which speed the ring is (`StepSpeed`, 0 without the clips), so the extra knee lift of the old crouched strafe fades out where the new clips play.

### H5. The back is bent once

The driver bends back, neck and head in the animation pass, the new motion bends them after it. `LookShare` splits one look between the two, so a change from one to the other never counts twice.

### H6. Nobody pays for what is not seen

The new motion runs only for bodies that are drawn, and only up to the last detail step of the weapon view: beyond 35 m (more through a scope) a player keeps the old pose model. Far away the gear drops its small parts with the model's own.

### H7. The game draws slim copies of the body meshes

A browser bends every vertex of a character on the processor. The artist's vest has half as many vertices again as the bare body (6562 against 4356), and that alone was all of the extra time (see "Measured"). `LocalWearSetup` therefore makes a local copy of the body and of both vests with only what the picture needs (`SlimMesh`): position, normal, one texture coordinate and the two strongest bones, 48 bytes a vertex instead of 88. Tangents go only when the material's normal map is flat everywhere on that mesh, which the setup looks up in the picture itself. Same triangles, same outline: in the animation review 0.03 % of the pixels differ visibly. The artist's files are not touched, and the wear set still recognises the body by the original mesh.

## Slices

| # | What | State |
|---|---|---|
| 1 | Helmet, vest and backpack are seen | Done |
| 2 | Weapons on fitted mounts | Done |
| 3 | Draw and holster | Done; what is not perfect: see "Draw and holster in numbers" |
| 4 | Aim, fire, reload, look up and down | Done; what is not perfect: see "Aim, fire and reload in numbers" |
| 5 | Side and back steps | Done |

## Draw and holster in numbers

The animation review now also looks at the way between body and hands: contact is measured against the place the hand is meant to have at that moment (`PlayerWeaponView.Holds`), and only while it holds. The limits are the same as for every other animation; they were not loosened, and some of these moves do not meet them for a few frames:

| | Within the limits | Over them, for a few frames of a fast move |
|---|---|---|
| Pistols | Putting the light one away | Drawing: 11 mm in the right elbow (limit 10). Putting the heavy one away: two frames 32 mm (limit 30) |
| Carbine, battle rifle, sniper, shotgun | Chest and vest on the way (55 to 75 mm before H4b), but for the battle rifle put away without a backpack: 41 mm in the upper back | 35 to 46 mm in the left upper arm or elbow while the left hand swings the gun round (limit 10), the left wrist up to 19° over, fingers up to 15 mm in the fore-end (limit 8) |
| Fire axe | Body | The right hand on its way behind the back (jumps up to 99 mm against 30), thumb 18 mm in the handle |

To the eye they look right from the front, the side and behind, see the pictures. A path drawn against the skin of the vest and the left arm would do better than more numbers: that is asked of the artist.

## Aim, fire and reload in numbers

All with helmet, vest and the large pack; the old motion was only ever checked without them, and met every limit so.

- Standing and crouched, aiming, looking up and down, firing, reloading, swinging, from a sprint into a shot: 64 of 67 animations are within every limit. Over: the light pistol's right wrist by 1° at the steepest look down, the sniper's right forearm by less than 1° there, and in the light pistol's reload from empty one frame of 33 mm (limit 30) and 10 mm of palm in the slide (limit 8).
- Starting and stopping a sprint: one to four frames of 31 to 44 mm for the left hand (limit 30) on all but the sniper; the battle rifle also 15 mm in the right elbow (limit 10) and 11 mm of finger in the fore-end.
- Firing and reloading on the run: the carbine's stock 18 mm in the thick vest, single frames of 31 to 37 mm. Running backwards: the carbine's stock 16 mm in the thick vest.
- The rest: walking sideways crouched with the battle rifle 11 mm in the right elbow (limit 10); the left hand on the battle rifle 6 mm off its place when a sprint starts or stops; the carbine reloaded on the run, left wrist 1° over.
- Slow steps (carbine, light pistol, axe; 11 states): all within the limits. The feet do not cross any more: on a slow step to the left the smallest gap between the toes went from 17 to 207 mm standing and from 25 to 276 mm crouched.

**The whole set at the end** (2026-12-23, seven weapons, 242 animations): 37 have a number over a limit with helmet, vest and large pack, 35 without any gear. The two more are the carbine's stock in the thick vest. 20 of the 37 are draw, holster and weapon change. None of them was over with the old motion, but the way between body and hands was not measured then.

## Measured

**Browser, 20 armed players 5 to 18 m away in the town, everybody with helmet, vest and large pack** (ADR 027's benchmark: ms of main-thread work per picture, 16.7 is what 60 pictures a second leave; one build with switches, so only the look differs; two runs of the same thing lie 1 to 2 % apart):

| | Full speed, mean | 95 % | Slowed 4x, mean | 95 % |
|---|---|---|---|---|
| Old look, no gear | 6.35 | 6.86 | 29.9 | 34.5 |
| All of this, artist's meshes as they are | 7.8 | | 36.0 | |
| **All of this, slim copies (H7)** | **5.24** | 5.80 | **25.1** | 29.6 |

So 20 players in full gear are now cheaper than 20 without were before. Where the time went, by piece (old motion, full speed): nothing worn 6.29, helmet 6.29, pack 6.37, **vest 7.55**, a slim vest 5.05. Draw calls 757 to 760, triangles 1156k to 1161k.

**The same without players** (40 zombies): 6.97 to 6.94 ms, slowed 40.4 both: no change.

**Script time of 20 players** (editor, ms per frame, old to new): near 0.45 to 0.61, far 0.445 to 0.49, not seen 0.095 to 0.097. Nothing is allocated.

**Download** (WebGL, compressed): 91.06 to 91.42 million bytes, +0.36 MB. The limit was 4.

**A reload that ends at any moment**: no hand moves more than 73 mm in a frame for any weapon (the test allows 90). Without the seam of H4 the shotgun of another player jumped 794 mm.

**Real run** (2026-12-23, server and clients built for Windows, town, 40 zombies, four bots, 3.5 minutes, 18 deaths; the starting kit was given helmet, vest and large pack for this run only). A second client joined 25 s after the first two and photographed the others twice a second: it saw their gear at once; the dead kept theirs; every new life showed its own; a helmet taken off and a small backpack found on the way showed too; weapons were in the hands. No errors in any log. Nobody was looking through a real browser in this run, and the picture was judged from stills, not from video.

## Left out

- **Planted quarter turns** (`TurnLeft90`, `TurnRight90`). The clips are made for a turn of exactly 90° over 0.93 s. A player with a mouse turns by any amount, at any speed, and back again. The feet go on stepping after the body as before (`FootPlanter`).
- The recorded axe swing and the carry in a sprint stay as they were.
