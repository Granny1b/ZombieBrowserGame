# Animation reference library

What the work leans on, and how far. Nothing was copied from another game.

## Clips in use

| Source | Used for | Licence |
|---|---|---|
| Synty ANIMATION Base Locomotion (Polygon, masculine) | walking, running, sprinting, crouching, jumping, landing | owned by the project owner; stays on the owner's PC, never in git |
| Human Melee Animations (Kevin Iglesias, Unity Asset Store), one clip | the body and the way of the axe in the swing | bought by the project owner; the clip and the recording made from it stay on the owner's PC, never in git |
| Our own code (`WeaponPoseModel`, `ArmIk`, `FootPlanter`) | every other weapon motion: hold, aim, recoil, reload, draw; the grip, the arms and the timing of the swing; the whole swing where the clip is missing | ours |

Looked at on our own character and not used: the rifle, sniper, pistol and shotgun reloads and put-aways of Opsive's Third Person Controller
(only the left hand moves, the body stays stiff: no better than ours), three other two-handed swings of the melee pack (a jump, a spin and a
blow into the ground) and its pole-arm swings (the left hand leaves the shaft). Mixamo was not used.

## Human joint ranges

Published values differ a little; our limits sit at or inside them.
- [Wrist motion in a measured population](https://pmc.ncbi.nlm.nih.gov/articles/PMC9218764/table/T1): found in a search for normal wrist range.
- [MIT stretching reference, citing Kurz](https://web.mit.edu/tkd/stretch/stretching_8.html): wrist flexion 80 to 90, extension 70, ulnar deviation 30 to 50 degrees.
- [AAOS normal values, study cards](https://brainscape.com/flashcards/aaos-normal-values-8291725/packs/13631830): flexion 80, extension 70, radial 20, pronation and supination 80 degrees. A secondary source: the AAOS book itself was not read.

Our radial limit (25) and forearm roll limit (90) are above the 20 and 80 of that last list. Radial deviation in a measured group averaged
about 29. The roll difference is explained in the quality standard.

## Handling a weapon

Read as search summaries, not as full manuals.
- [Low ready](https://www.shootingillustrated.com/articles/2018/9/11/skills-check-low-capacity-reloading-drills): muzzle down, butt still in the shoulder. Our "ready" pose follows the same idea, held higher for a readable silhouette.
- [Magazine change](https://inside.safariland.com/?p=32992): the rifle stays at the shoulder and turns to show the magazine well while the support hand goes to the pouch. Our rifle reload does this.
- [Carbine stance](https://watch.sobtactical.com/new-releases/videos/carbine-stance-fundamentals): mobile, a little forward, balanced.

## Procedural weapon motion

- [Godwalker's procedural animation](https://joshhirshfield.substack.com/p/procedural-animation-techniques-in): recoil split into weapon kick, weapon turn and body turn. Ours is split the same way.
- [CryEngine procedural weapon animation](https://cryengine.com/docs/static/engines/cryengine-3/categories/1114113/pages/1605638): recoil as a spring.

## Feet

- [Perceptual thresholds for foot slipping](https://core.ac.uk/works/153922345): sliding becomes visible above a threshold, and a moving camera hides some of it. The paper's numbers were not checked; our 15 mm is the owner's.

## Not available
No picture or video of the reference game was used as a pose reference.
