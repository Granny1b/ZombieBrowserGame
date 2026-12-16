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

| 23 | 196 of 204 | 39 mm | 98% | 0 | 0.7 mm | drawn from and put away on the body; first independent look at the pictures |
| 24 | 201 of 204 | 39 mm | 100% | 0 | 0.7 mm | sniper loads from the side, last small clearances |
| 25 | 10 of 15 | 39 mm | 100% | 2 | 0 mm | everything carried hangs on the body; only draw, put-away and switch measured |
| 26 | 205 of 207 | 25 mm | 100% | 0 | 0.6 mm | bought axe swing (three new states); sniper closer to the shoulder; weapon against the body measured in every frame, not every fifth |
| 27 | **207 of 207** | 9.99 mm | 100% | 0 | 0.6 mm | what a third independent look found, below |
| 28 | **207 of 207** | 9.99 mm | 100% | 0 | 0.6 mm | what a fourth look found, below |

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

- **Putting away** was measured from a start the game never used (a weapon that had just come into the hands) until iteration 25. Those runs
  were kinder than the game.

## Iteration 26: a bought clip under our own hands
Three looks in a row called the axe swing stiff, and more hand tuning did not change that. So the approach changed: the body follows a
bought clip, our code keeps the hands, the aim and the timing.
- A clip cannot be used as it is. Its actor holds another shaft with the hands close together; with our grip, 33 cm apart, the left forearm
  was 53 degrees past its limit and the right hand 37 mm off the axe.
- `MotionFitter` moves the axe and the elbows as little as it takes until both arms are inside the limits, once, while the clip is recorded.
  Result: 0.8 degrees past the limit in one recorded frame, none in the game.
- Asking for everything at once ended in bad poses (forearm at 173 degrees). Coarse corrections first, finer ones later, smooth elbows last: that worked.
- The actor's hands go at about 30 m/s. At 60 frames a second the blow was two pictures, so it passes slower in the game.

## Iteration 27: what a third independent look found
Every number but two was inside its limit, and the reviewers still found 71 confirmed major defects, nearly all from four causes.
None of them was measured, because the tool only checked the weapon **in the hands**.
- **The axe on the hip went through the right leg** in wide steps and in the crouch. It now gives way: outward with the thigh, a third of
  the way to the front and back. Hanging it on the thigh itself was tried first; in a sprint the axe then stood out level.
- **The long gun on the back hid the aimed pistol** from the player's own camera. It hangs lower and nearer the middle of the back.
- **The left arm sat in the belly** when the axe is held ready. The axe is held 5 cm further out and the elbow points outward.
- **Not changed: the arm close to the head while a rifle goes over the shoulder.** Three elbow directions were measured and looked the same: the
  hand has to get behind the neck. **Not changed: the axe hidden by the player's own body when it hits**, seen from straight behind.
- **Refuted by numbers: "the scope drops away from the eye when aiming down".** Rifle and head turn as one; the distance is the same at
  57 degrees down as level.

## Iteration 28: two mistakes of iteration 27
A fourth look confirmed 40 major defects in the 207 animations (71 the time before). The largest groups were new, made by iteration 27:
- **The axe leaned 30 to 45 degrees out from the hip in side steps.** It followed the hips, which turn and tip in every side step. It now
  hangs down from the hip and takes only 30% of that turn; it still gives way to the leg.
- **The long gun moved 26 cm on the back with no hand on it** before it was taken and after it was let go. It now lies across the back, stock
  behind the head, which frees the view of an aimed pistol with a shorter way (19 cm, most of it backwards). It still moves by itself; the hand
  cannot reach the place where it hangs.
- **The holstered pistol pointed its grip sideways.** Turned 40 degrees round its barrel, so the grip points more to the back.
- **Still open: the upper arm beside the head** while a long gun goes over the shoulder (four weapons and the switches to them). The elbow's
  place follows from the wrist limits and the way the gun hangs, which is why three other elbow directions changed nothing. It lasts about 0.2 s.

## Tried and dropped in iteration 23
- Turning the free right hand in space between the grip and the hip sent the wrist through impossible angles. It is mixed joint by joint now.
- Hips lowered as far as the legs need in a crouched side step: the body bobbed by 8 cm. The slide had another cause: a step still under way
  when the clip had already put the foot down.
- Six different ways onto the back for the long rifle: all leave 35-39 mm of stock in the forearm. The owner accepted
  some contact for this one rifle (quality standard); with the stock beside the head it is now at most 45 mm, in the right arm only.
