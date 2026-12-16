# Iteration log

Passes = animations with every mandatory number inside its limit. Runs with fewer than 204 animations covered only what had changed. "Worst"
is the worst single animation of the run.

| Run | Passes | Weapon in body, worst | Joints in range, worst | Snaps, all | Left hand off, worst | Main change |
|---|---|---|---|---|---|---|
| baseline | 0 of 204 | 131 mm | 0% | 495 | 58 mm | the first version |
| 1 | 0 of 4 | 58 mm | 0% | 10 | 67 mm | arm built from the rest pose; first fitted hands |
| 2 | 2 of 10 | 31 mm | 50% | 35 | 0 mm | elbow directions; weapon further from the body |
| 3 | 3 of 6 | 0 mm | 93% | 63 | 0.3 mm | planted feet, weapon weight |
| 4 | 65 of 204 | 130 mm | 0% | 264 | 51 mm | all of it on every weapon |
| 5 | 8 of 22 | 43 mm | 88% | 14 | 17 mm | aim from the eye, crouch as a blend (two rifles only) |
| 6 | 146 of 204 | 47 mm | 61% | 76 | 18 mm | hands fitted with the whole arm, calmer reloads |
| 7 | 177 of 204 | 42 mm | 62% | 28 | 14 mm | a new weapon starts where the old grip was; softer free hand |
| 8 | 73 of 85 | 42 mm | 65% | 1 | 4.6 mm | bolt worked at the cheek; back in the axe swing |
| 9 | 183 of 204 | 42 mm | 88% | 17 | 4.6 mm | one sprint pose for all rifles: **worse for two of them, undone** |
| 10 | 86 of 90 | 32 mm | 97% | 8 | 4.6 mm | the long rifle gets its own carry and reload pose |
| 11 | 199 of 204 | 35 mm | 100% | 7 | 4.6 mm | two rounds shown instead of three, slower hands |
| 12 | 37 of 43 | 18 mm | 80% | 4 | 29 mm | own carry for the battle rifle: **worse, undone** |
| 13-20 | up to 11 of 12 | 10 mm | 100% | 0 | 4.6 mm | the path into and out of the carry, seven tries |
| 21 | 204 of 204 | 10 mm | 100% | 0 | 4.6 mm | the same, on everything |
| 22 | 204 of 204 | 10 mm | 100% | 0 | 4.6 mm | pictures corrected, no change to the game |

## What was learnt
- **Numbers first hid a wrong picture, then a picture hid a right number.** The fitter measured too few points until the pictures showed
  floating hands; later the pictures showed a hand off the axe that the numbers said was on it, and the pictures were wrong (standard, section 2).
- **One pose for all rifles does not work.** The long stock needs other room than the short ones. Forcing one pose cost two iterations.
- **A path, not a pose, clipped.** The last five failures were weapons swinging through the elbow between two good poses. Nudging either pose
  only moved the problem; choosing the way round the arm removed it.
- A movement that starts at full speed is a snap even when both ends are right (iterations 7 and 14).

## Changes to the measuring in iteration 23
Each one changes what a number means, so runs before and after are not compared on it.
- **The right hand is off the weapon on purpose** while it lets go of a weapon on the back, or reaches for one. Its error counts only while it
  holds. Before, the weapon never left the hand: it appeared and disappeared in it.
- **The frame of a shot is not a snap.** A recoil that starts in one frame is meant; everything after it is still checked.
- **A switch goes to a weapon of another slot**, with that weapon's own draw time. The tool had used the old weapon's time, so it measured a
  motion the game never plays.
- One frame at the start of a draw belonged to the wrong weapon, by rounding. Fixed.

## Tried and dropped in iteration 23
- Turning the free right hand in space between the grip and the hip sent the wrist through impossible angles. It is mixed joint by joint now.
- Hips lowered as far as the legs need in a crouched side step: the body bobbed by 8 cm. The slide had another cause: a step still under way
  when the clip had already put the foot down.
- Six different ways onto the back for the long rifle: all leave 35-39 mm of stock in the forearm (see the validation report, BLOCKED).
