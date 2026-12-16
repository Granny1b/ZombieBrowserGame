# Animation quality standard (weapons, third person)

What an animation must reach before its status is PASSED. The limits live in code once, `AnimationLimits.cs`
(`client/Assets/Game/Scripts/DevTools/Editor/`); change this document, with the reason, before a limit.
Lengths are for a 1.8 m character, samples are taken at 60 Hz.

## 1. The owner's limits (mandatory)

| Criterion | Limit | How it is measured |
|---|---|---|
| Right hand on the weapon | 3 mm | palm to the weapon's grip point |
| Left hand while it should hold | 5 mm | palm to the support point |
| Hand rotation error | 5 degrees | palm against the hold point |
| Hand drifting along the weapon | 3 mm | spread of the palm in the weapon's space while it holds |
| Weapon and hand through each other | none significant | skinned hand points inside the weapon mesh, see section 2 |
| Wrist and elbow in range | 100% of samples | see section 2 |
| Elbow flips | 0 | see section 2 |
| Fingers touching the weapon | 95% of contact samples | palm, thumb, index and fingers against the weapon's surface |
| Planted foot sliding | 15 mm per planted phase | toe in world space while it is down |
| Idle loop seam | 2 mm / 2 degrees | pose before and after the body clip restarts |
| Weapon through the body | none visible | weapon points inside the skinned body (hands excluded) |
| Snapping | none | see section 2 |
| Missing clips, bones, errors in the log | 0 | counted during the recording |

## 2. Words made measurable

The owner's text leaves these to the rig. They were set before tuning and have not been widened since.

| Word | Limit | Reason |
|---|---|---|
| "significant" weapon in body | 10 mm | the jacket is drawn as a hard surface; a shouldered stock presses cloth in by about that much |
| "significant" hand in weapon | 8 mm | one finger of the rig is about 25 mm thick and has flat facets |
| a finger touches | skin at most 6 mm away | same facets |
| wrist range | 70 flexion, 70 extension, 25 radial, 40 ulnar | human range, slightly inside the published values (reference library) |
| forearm roll | 90 either way | the published range is about 80; measured against a half-way position defined by the elbow, so 90 also covers the part the shoulder gives |
| elbow bend | 30 to 172 | never folded shut, never locked |
| elbow flip | over 25 degrees round the shoulder-wrist line in one frame | |
| snap | 30 mm or 15 degrees off the path the two frames before predict | recoil and axe strikes are fast on purpose and excluded |

**What is not counted, and why**
- *A left arm that is not holding anything* (a pistol sprint) plays the body clip's own motion capture. Its quick reversals are
  real motion, so they are not snaps. While the arm takes hold or lets go, the part of the clip's swing that shows through (the share of
  the arm the clip still has) is subtracted before the hand is judged; whatever our own blend adds still counts.
- *Hands during a reload*: contact is only demanded in the moments the hand is meant to hold something.
- *Recoil and strikes*: the fast part is excluded from "snap" only. Clipping, contact and joints are still measured in it.

**Exception, decided by the owner (2026-12-16): the sniper's stock may touch the right arm.** Its stock is longer than the room between
forearm and upper arm, so on the way to the back and from it the stock has to cross the arm, whichever way the elbow goes (36 to 41 mm
in twelve different tries). It is still measured and reported on its own (`StockInArmMm`), and more than 45 mm fails. Everything else of
the body (chest, head, left arm, legs) keeps the 10 mm limit for the sniper too. Code: `AnimationLimits.StockMayTouchArm`.

**Changes to the way of measuring** (none widens a limit; each is here because it changed a result)
- *Iteration 7:* `equip` starts with the weapon in its holster. It used to start from a raised weapon, which the game never does.
- *Iteration 7:* below 5% of our own pose the left arm counts as the clip's (it was 0.1%). It was 10% in iterations 10 to 17 and went back to
  5% when the subtraction above replaced it.
- *Iteration 18:* the subtraction above. Without it the two pistols' `start_run_sprint_stop` read 34 to 46 mm, most of it
  at a moment the sprint clip alone measures 42 to 45 mm.
- *Iteration 22:* the pictures of iterations 1 to 21 drew the **body one frame behind its weapon** (Unity skins once per frame, the tool
  rendered before that), so fast moves looked like a hand leaving the weapon. Only the pictures were wrong: the measurements skin the
  mesh themselves.

- *Iteration 23:* the right hand's error counts only while it holds; a shot's own frame is not a snap (iteration log).
- *Iteration 26:* the elbow's turn is now taken round the shoulder-wrist line, as the table above always said. It used to include the turn of
  the line itself, so a fast swing of a whole arm counted as a flip. The limit is unchanged.
- *Iteration 26:* the weapon and the body are compared in every frame (60 Hz), before in every fifth. This is stricter: it found short
  touches the earlier runs had missed.

## 3. Score

Eight categories, 0 to 100, weights: hands 25, arm anatomy 20, attachment 15, posture 10, timing 10, clipping 10, gameplay
camera 5, transitions and technical 5. A measured category has 100 at zero error and 90 at its limit. Posture and the gameplay look
can only be judged from pictures. Where both a number and a look exist, **the lower one counts**.

PASSED needs all of: every mandatory number inside its limit, total at least 95, no category under 90, pictures looked at, and no open
critical or major defect. A good score never excuses a failed number. `BLOCKED` means a documented technical limit stands
in the way; it is never reported as passed.

Other states: NOT STARTED, ANALYZING, IMPROVING (looked at, not accepted), VALIDATING (measured, not looked at), REGRESSION.

## 4. How to run it

```
Unity.exe -batchmode -projectPath client -buildTarget Win64 -standaloneBuildSubtarget Player
  -executeMethod Game.DevTools.AnimationReview.AnimationReview.RunFromCommandLine
  -reviewOut AnimationReview/<name> [-reviewWeapons a,b] [-reviewStates a,b] [-reviewPictures on|off]
  [-reviewKeys 0.1,0.2,...]   (pictures at these seconds instead of the six moments)
```

It writes `measurements.json`, one CSV trace per animation and two contact sheets: `__body.jpg` (front, rear, left, right, gameplay
camera) and `__close.jpg` (front 3/4, rear 3/4, right hand, left hand, upper body), with six moments per moving animation. The folder is
git-ignored because the pictures show paid art.

**Re-validate everything** after a change to the arm solver, a hold profile, a hand fit, the character, the animator generator
or a locomotion clip: they are shared. A change to one weapon's entry needs only that weapon.
