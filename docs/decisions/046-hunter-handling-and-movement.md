# ADR 046: The Hunter's handling and movement

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built 2026-12-24, not online yet |
| **Date** | 2026-12-24 |
| **Deciders** | Project owner ("also implement ChatGPT's most recent work"). Draft and build by Claude Code |
| **Roadmap item** | Phase 7 look and feel |
| **Supersedes / superseded by** | Adds to [ADR 028](028-the-hunters-look.md) (the look of the Hunter), [ADR 009](009-aim-sound-effects-and-senses.md) (camera feel) and [ADR 003](003-player-movement.md) (camera, animation) |

## Context

On 24 December 2026 ChatGPT, the project's artist, finished two deliveries for the player character:

- **Movement**: 47 clips. Slow walk forward and along the four diagonals, uphill and downhill, starts and stops, turns of 45, 135 and 180 degrees, two landings, braking out of a sprint (standing and crouched), and the weapon coming up after a sprint.
- **Handling**: 58 clips and one table of numbers (`Handling.json`). Every weapon kicks, settles and is held against the shoulder in its own way, has its own aiming camera, is folded in front of a wall and can be looked over; an empty magazine falls to the ground.

The clips are made from bought ones and stay on the owner's PC. The numbers and formulas are the artist's own and are committed.

## What does not change

Everything here is a picture. No shot goes anywhere else, no timing changes, nothing new goes over the network, and the server is not touched. A clean clone without the art plays as before. ADR 028 H4 holds: arms are posed by formulas (our solver would overwrite the arms of a clip), legs come from clips.

## Decisions

### K1. The numbers of a weapon's feel are in one place

`WeaponVisualDefinition.Feels` (`WeaponFeel`, one per model id; a weapon without one takes the first with the same hold). They start as the artist's values, are never hashed, and are changed in the Weapon Creator.

### K2. The camera takes its own picture of each weapon

Aiming distance, field of view, shoulder and time to aim come from the weapon's feel; crouched, during a reload and at a wall the camera stands a little farther back. The rig works on a copy of the settings; the asset is never written. A change of weapon while aiming is blended, never cut. During a change of shoulder the camera goes over the head, not through it.

- The camera is part of the aim: shots start their ray at it. All of this therefore goes into the rig's `Pose`, before the shot is resolved, and must stay inside `ShotRules.ParallaxRadius` (0.8 m) at every moment of a shoulder change, standing and crouched. A test looks at all of them.
- What a **shot** does to the camera (widening, push, roll) stays in `CameraFeel` and in the picture only, with the weapon's own numbers.
- Through a scope nothing changes.

### K3. Kick, shoulder and breath in the hands

`WeaponHandling` uses the weapon's feel: rise, push, the chest that gives way and turns, the small swing back, calmer when crouched, and the weapon's sway with the steps. What climbs under automatic fire is still only `RecoilModel`.

### K4. Out of a sprint

The artist's carry in a sprint and the way back to the aim replace the pose model's where they measure at least as well (ADR 028 kept the old carry). A shot that is due is never late because of it.

- **Built:** only the axe is carried as the artist has it. A gun carried that low bends the wrists too far and is in the vest, so the guns keep the carry they had.

### K5. In front of a wall the weapon is folded

When the level is closer than 1.7 m along the look, the weapon comes down and in, fully at 1.0 m (a bolt rifle 0.3 m earlier when crouched). The probe goes along the look, so a shot would hit that same wall. A shot raises the weapon at once and keeps it up for a moment: a fold never hides a shot. It is a picture and grants or refuses nothing.

- Through a scope of 2x or more the weapon stays up.
- `WeaponFeel.WallPitch` is the angle the muzzle really turns down. For the pistols and the bolt rifle it is about 20 degrees less than the artist's: with the artist's number our wrists do not reach the grips, and the bolt rifle's left elbow turns over.

### K6. Looking a weapon over

The key V, with a weapon at rest: 1.5 to 2.2 seconds. Any action, a hit, or a screen ends it at once. Only the player sees it: showing it to others would need a message, and nobody asked for one.

### K7. The empty magazine falls

Carbine, battle rifle and light pistol, reloaded from empty: a copy of the magazine falls where the reload lets go of it, bounces once and lies for some seconds. At most a handful at a time, from a pool, near the camera only, no physics bodies. Other players' magazines do not fall: the server tells others only that somebody reloads, not that the magazine was empty (a host knows it).

### K8. Steps

The slow ring of the blend tree (ADR 028 H4d) gets the forward walk and the four diagonals, each at the speed it was made for. Uphill and downhill are blended in by the slope under the feet. A landing is soft or hard by the speed of the fall. Starts, stops, braking and turns on the spot are used where they can follow a player who changes their mind at any moment; where they cannot, they are left out and the reason is written down here.

- **Built:** all eight slow directions, standing and crouched, each at its own speed; uphill and downhill, with the feet and hips on the slope; soft and hard landings; stops from a run (left or right foot) and the brake from a sprint, which can be left at any moment; a new order of the feet when turning on the spot.
- **Left out: the start clips.** The motor is at full speed after 0.12 s, the clip takes about 0.4 s and moves the feet 8 cm at most, so it would slide or hold the player back. This follows from the numbers; it was not tried.
- **Left out: the pivot clips and the artist's number of steps.** The body turns at once with the mouse, so more steps leave the legs twisted for longer. The artist's order (the foot on the turning side first) also measured worse: in a fast right turn of 135 degrees the feet came within 24 mm of each other instead of 202.
- **The hill** is felt with one ray in five frames, only by players who are drawn and within 30 m.

### K9. Limits

- The animation review (`AnimationLimits`) decides, and its limits are not loosened. Where the artist's pose measures worse than what the game has, the game keeps what it has.
- Nothing allocates per frame or per shot. 20 armed players in a browser may cost at most 5 % more time per picture than before.
- The page may grow by at most 2 MB.

Measured on 2026-12-24 in Chrome, the online version against this one, three runs each of three times 20 seconds, 20 armed bots fighting within a few metres:

| | Online | New |
|---|---|---|
| Work per picture | 6.53 ms | 6.57 ms |
| 95 % of the pictures below | 8.0 ms | 7.9 ms |
| Processor slowed four times | 50.9 ms | 50.2 ms |
| Size of the page | 83.9 MB | 84.2 MB |

The runs of one version lie about 10 % apart, so a difference this small says nothing. `tools/bench` cannot show this cost: its players stand still without weapons.

## Slices

| # | What | State |
|---|---|---|
| 1 | The numbers of a weapon's feel | Done |
| 2 | Legs (K8) | Done, without start and pivot clips |
| 3 | Hands (K3, K4, K5, pose of K6) | Done; the artist's sprint carry only for the axe |
| 4 | Camera, looking a weapon over, magazine, tool (K2, K6, K7, K1) | Done |
