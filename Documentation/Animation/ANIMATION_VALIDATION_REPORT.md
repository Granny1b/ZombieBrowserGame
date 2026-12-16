# Validation report (2026-12-16, version 28)

**Every measured limit is met by all 207 animations. No animation is PASSED yet:** that also needs a score of 95 or more and no open major
defect, judged by eye, and the best animation scores 93 out of 100. Status of all 207 in the register: IMPROVING.

Numbers: one run of all animations on the final code, 60 samples a second. Looks: four independent looks at the pictures, the last one at
version 27. What was changed after that look was measured again and seen by the author, but not judged again by somebody else.

## Measured

| Criterion | Limit | First version, worst | Now, worst |
|---|---|---|---|
| Right hand on the weapon | 3 mm | 21.4 mm | 0.0 mm |
| Left hand while it holds | 5 mm | 58.2 mm | 0.6 mm |
| Hand rotation error | 5 degrees | 0.0 | 0.0 |
| Hand drifting along the weapon | 3 mm | 54.6 mm | 0.6 mm |
| Fingers touching | 95% | 0% | 100% |
| Hand inside the weapon | 8 mm | 23.6 mm | 7.7 mm |
| Weapon inside the body | 10 mm | 130.7 mm | 9.99 mm |
| Sniper's stock in the right arm (owner's exception) | 45 mm | not measured apart | 39.3 mm |
| Wrists and elbows in range | 100% | 0% | 100% |
| Elbow flips, all animations | 0 | 26 | 0 |
| Planted foot sliding | 15 mm | 250.7 mm | 12.1 mm |
| Idle loop seam | 2 mm / 2 degrees | 0.05 mm / 0.0 | 0.05 mm / 0.0 |
| Snaps, all animations | 0 | 495 | 0 |
| Missing clips or bones, errors | 0 | 0 | 0 |

"Weapon inside the body" is at its limit: the motions were changed until they fitted, so there is no room to spare.

## Judged by eye (version 27, one reviewer per weapon, serious findings checked by two more)

| Weapon | Animations | Mean | Lowest | Highest | Major defects | of those untouched since |
|---|---|---|---|---|---|---|
| ar_carbine | 30 | 89.3 | 77.0 (put away) | 92.2 | 6 | 1 |
| ar_battle | 30 | 89.9 | 84.0 (switch) | 92.5 | 8 | 5 |
| sniper_bolt | 30 | 90.3 | 82.7 (put away) | 93.0 | 5 | 3 |
| shotgun_pump | 29 | 89.3 | 80.9 (put away) | 92.1 | 7 | 5 |
| pistol_light | 30 | 89.9 | 82.6 (switch) | 92.9 | 6 | 4 |
| pistol_heavy | 30 | 89.8 | 84.5 (switch) | 92.2 | 5 | 1 |
| melee_fireaxe | 28 | 89.2 | 84.0 (draw) | 91.6 | 3 | 0 |

No critical defects. Scores of different looks are not comparable to a point: other eyes, same pictures. The third look gave the sniper a mean
of 91.8, the fourth 90.3, with nearly the same poses.

## Open defects
**Major, not solved**
1. **The upper arm beside the head while a long gun goes over the shoulder** (put away, draw, and switches to and from long guns, about 0.2 s).
   The hand has to get behind the neck, and the wrist limits then decide where the elbow is. Three other elbow directions were measured and
   looked the same. The next thing to try is another way for the gun to hang, not another arm.
2. **Battle rifle, firing:** the butt slides back beside the shoulder instead of pushing into it.
3. **Light pistol:** looking far down the body bows more than somebody aiming would; the knee comes near the ground in a crouched side step (a
   step of the bought walk clip); the elbow is high while it goes to the hip.

**Changed after the last look, not judged again:** the axe on the hip (it still leans about 20 degrees in side steps, before 30 to 45), the way
the long gun hangs and moves on the back, the holstered pistol's grip.

**Minor, on nearly every animation:** thumb and index finger have a gap on the rifles; the left index finger is straight under the fore-end;
standing still looks a little stiff; the run with the axe moves the upper body little; nothing visible holds the carried weapons (no belt or sling).

## Why 95 is not near
Three causes are the model, not the motion: a hand with one block for three fingers, no twist bones in the forearm, and no belts or slings on the
character. The rest would need recorded clips for the whole body, as the axe swing now has, for idle, putting away and reloading. The owner's clip
packs were tried for the reloads and putting away: with our guns and grip they were no better than the present motions, so they are not used.

## Not checked
- The motions with a real player's hands on mouse and keyboard over a real connection. The pictures of the web game come from a script and bots
  on one PC.
- A remote player's draw and put-away share one clock on the client, from the weapon index alone. That path is seen in the web pictures only,
  not measured.

Register with every score and defect: [animation_quality_results.json](animation_quality_results.json).
