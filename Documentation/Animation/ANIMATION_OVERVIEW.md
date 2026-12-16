# Weapon animation: overview

How a player holds, aims, fires and reloads, and where to change it. Decisions: ADR 005 (W11, W14, W18, W19).

| Document | What it answers |
|---|---|
| [ANIMATION_QUALITY_STANDARD.md](ANIMATION_QUALITY_STANDARD.md) | What an animation must reach, and how it is measured |
| [ANIMATION_AUDIT.md](ANIMATION_AUDIT.md) | What was wrong at the start |
| [ANIMATION_ITERATION_LOG.md](ANIMATION_ITERATION_LOG.md) | What was changed, and what it did to the numbers |
| [ANIMATION_VALIDATION_REPORT.md](ANIMATION_VALIDATION_REPORT.md) | The result, with what is not accepted |
| [ANIMATION_PERFORMANCE_REPORT.md](ANIMATION_PERFORMANCE_REPORT.md) | What it costs |
| [ANIMATION_REFERENCE_LIBRARY.md](ANIMATION_REFERENCE_LIBRARY.md) | Sources |
| [animation_quality_results.json](animation_quality_results.json) | Status and score per animation |

## How a frame is made
1. **Body clip.** The Animator plays Base Locomotion (`PlayerLocomotion.controller`, generated; standing and crouched are one blend).
2. **Chest and head.** `PlayerAnimationDriver.SetStance` turns the chest into the weapon and tilts the head to the sights.
3. **Weapon pose.** `WeaponPoseModel` (pure code, no Unity scene) decides where the weapon is and what each hand does, from what the player
   is doing: phase, aim, sprint, crouch, speed, shots. The owner follows the simulated weapon exactly; other players' weapons run on their
   own clock from the three things the network already sends (weapon, fired, reloading). **No bones or poses are sent.**
4. **Recorded swing** (`BodyMotion`, only where the owner's clip was recorded). During an axe swing the back, the head, the hips and the way
   of the axe follow a recording of a bought clip, and the left foot steps into the blow when the player stands. The timing is still the
   server's: wind-up, blow and recovery are stretched to the weapon's own values. Without the recording the swing goes through three poses
   in `WeaponVisualsGenerator.cs`.
5. **Hands.** `ArmIk` puts both palms on the weapon after the Animator, so a hand is never a frame late. Finger shapes come with the hold.

None of it changes a shot: the server never runs it, and the fire request starts at the eye.

## Where to change what
| You want to change | Edit |
|---|---|
| How a kind of weapon is held, aimed, carried or lowered | the hold profiles in `WeaponVisualsGenerator.cs` |
| One weapon only (longer stock, other reload) | its entry there: `HoldOffset`, `AdsOffset`, `SprintPath`, `OwnPoses` |
| How hands sit on a model | run the fitter: `Tools > Animation > Fit Hands`, it writes `WeaponHandFits.cs` |
| Timing of a reload, the path of a hand | the key tables in `WeaponPoseModel.cs` |
| The axe swing | the times and shares in `LocalMotionSetup.cs`, then `Tools > Setup > Add Weapon Models To Local Registry` (records again) |
| Human joint limits | `JointRanges.cs` (review and fitter share them) |
| Feet that slide | `FootPlanter` |
| Where carried weapons hang, how the axe gives way to the leg, from how far they are drawn | constants at the top of `PlayerWeaponView`, `StowPosition`/`StowEuler` in the hold profiles |

Afterwards run the review (standard, section 4). A new weapon needs a placeholder entry, an entry for its model, a hand fit and a review.

## Limits of this setup
- One finger block for middle, ring and little finger, and no twist bones: the character decides that, not the animation.
- No SMG exists in the catalog or in the packs, so that category is not covered.
- The heavy pistol is drawn as a revolver and the pump shotgun as a lever-action without a stock, because those are the models we own.
