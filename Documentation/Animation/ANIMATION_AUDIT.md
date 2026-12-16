# Animation audit (the start of the optimization, 2026-12-15)

State of commit `b73b640`: the first version of the weapon animation. Recorded with the review tool as `AnimationReview/baseline`.

## Rig
- One Synty Polygon humanoid, one skinned mesh, one Animator. Arm: upper 340 mm, lower 271 mm, palm 105 mm from the wrist.
- Hands have a thumb (3 bones), an index finger (4) and **one finger for the middle, ring and little finger together** (4). The other
  hand detail of a AAA rig does not exist here.
- **No twist bones** in the forearm or upper arm: a turned hand twists the sleeve at one joint.
- The Animation Rigging package is not installed and not needed: our two-bone arm runs after the Animator, so a hand never lags a frame
  behind the weapon.

## Content
- Seven weapons: `ar_carbine`, `ar_battle`, `pistol_light`, `pistol_heavy`, `shotgun_pump`, `sniper_bolt`, `melee_fireaxe`. Each also has a
  code-built stand-in for computers without the paid art.
- **There is no SMG** in the weapon catalog, nor a model of one in the imported packs, so that category cannot be covered.
- Two models are stand-ins for what the weapon is called: the heavy pistol (7 rounds) is drawn as a revolver, the pump shotgun as
  a lever-action without a stock.
- Attachment points (grip, support, muzzle, magazine, slide, bolt) are numbers per model in `WeaponVisuals.asset`.

## Animation
- Body: 2D blend trees of Base Locomotion clips (idle, walk, run, sprint, crouch in 8 directions), jump, fall, land, vault.
- Weapon: everything is procedural (`WeaponPoseModel`), driven by the weapon's simulated phase. Nothing is sent over the network for it.
- Covered: 29 or 30 states per gun, 25 for the axe, 204 animations in total.

## Measured defects: 0 of 204 passed

| Criterion | Failing |
|---|---|
| Right fingers do not fit the weapon | 204 |
| Hand inside the weapon (up to 24 mm) | 204 |
| Wrist or elbow outside human range | 202 |
| Left fingers do not fit | 197 |
| Planted feet slide | 94 |
| Weapon inside the body | 88 |
| Snapping | 50 |
| Elbow flips | 10 |
| Left hand off its place / drifting | 6 / 6 |
| Right hand off its place (axe swing, 21 mm) | 2 |

Seen in the pictures: fists closed through the grips, guns held too high with steep wrists, stiff upright upper body, weapon through the
face when crouched and aiming.

## Order of work
1. Arms and hands (they fail everywhere and are what the player sees most).
2. Feet.
3. Weapon through the body: aiming, crouching, carrying.
4. Snapping between states.
5. Reloads, the hardest motions.
6. Weight: lag, landing, recoil into the shoulder.

Nothing that existed was lost: the paid clips and models are untouched, and the first version is in git.
