# ADR 015: One shot takes a limb, helmets stop one shot, and soldiers wear armor

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner (the rules in "Asked for"). Design and implementation by Claude Code. |
| **Roadmap item** | Phase 6 "Variants via data" |
| **Supersedes / superseded by** | Replaces limb rules 2 to 4 of ADR 006 Z3 and the limb half of Z-Q2 for zombies that turn the new rule on. Narrows ADR 009 item 1: a headshot kills, unless a helmet takes it |

## Asked for

The shotgun should easily shoot off limbs. One shot in a leg or an arm should take that limb off. The hard rule that one headshot kills may change: military zombies are coming to the high tier zones, with helmets that survive one headshot, and with armor.

## Decision

1. **One shot, one limb.** A hit on an arm or a leg cuts it off where it was hit, when the hit deals at least `SeverMinCentiHp` (6 health). Every weapon in the game does so at every distance it reaches, except shotgun pellets beyond about 25 m. A weaker hit wears the part down as before.
2. **The shotgun.** The pellets of one blast count together. One pellet that is strong enough takes a limb (`PelletsToSeverLimb`), and a blast takes at most two (`MaxLimbsPerShot`). The limb the **centre pellet** hits always goes first: it is the one somebody aimed at. When it hit no limb, or one that is gone, the limb with the most pellets goes first. Each is cut at the highest place that was hit.
3. **Damage did not change.** A limb hit hurts the body as much as before. Only when a limb comes off is new, so a zombie does not die sooner from being shot in the leg.
4. **A helmet takes one shot** (`HelmetHits`). The first shot that meets the head breaks the helmet and does the head no harm. The next one kills. All pellets of one blast are one shot, so a blast never takes the helmet and kills through the head. Its other pellets still hurt body and limbs. This holds for every weapon, also the sniper and the axe.
5. **A vest weakens hits on the torso** (`BodyArmorPermille`), never on arms or legs. A weapon that goes through armor goes through the vest too, by the same formula as for players. So legs are the weak spot of a soldier.
6. **All of it is data**, on each `ZombieDefinition`. The defaults in code are the old rule, so an older definition behaves as before. `zombie.infected` turns the new rule on and has no helmet or vest.
7. **Three soldiers:** sentry (vest 40%), corpsman (vest 25%, fast) and breacher (vest 55%, more health, slow, hits hard). All have a helmet that takes one shot. They appear only in zones of risk 4 and 5, among ordinary zombies (ADR 014, `SpawnMinTier`, `SpawnWeight`): there about 56% are soldiers.
8. **What the player sees.** A shot that a helmet stops gives sparks instead of blood, its own sound and a steel blue hit marker. The helmet then falls off. The server decides; the shooter's sparks are only a picture.
9. **Network.** One bit in "enter" says that the helmet is gone (late joiners), one event says it comes off, and one bit in the confirmation says that the shot was blocked. No message got longer. `zombies.wire` is now part of the content check at joining, so a client with the old bytes is told to load the page again.

## Consequences

- Shooting a leg is now a strong move: the zombie crawls after one hit. That is what was asked for, and it makes ordinary zombies easier. If it is too easy, raise `SeverMinCentiHp` in the inspector; the table there shows what each weapon then needs.
- Definitions and wire changed: deploy server and browser game together.
- `ZombieDefinition` in the inspector shows shots per limb for every weapon at four distances, what helmet and vest do, and its share of the zombies in each zone.

## Not chosen

- **Higher limb damage** (`LimbBulletPermille`, `LimbPelletPermille`). It would also have raised the damage to the body.
- **Only the limb with the most pellets.** In the measurement the limb in the crosshair then stayed on now and then, because two others had caught more.
- **Helmets as health points.** Two pistol shots or one sniper shot: harder to read than "one shot".
- **A vest for arms and legs.** It would have taken away what makes a soldier beatable.

## Results (2026-12-17, owner's PC)

**Shots until the part is off**, for every weapon and every limb at 5, 15, 25 and 40 m (`ZombieLimbRuleTests`): one, for every weapon that fires one bullet, and for the axe at its reach. Before, it was one to four. Shotgun: one pellet at 5 and 15 m (before two to seven); at 25 and 40 m the pellets are too weak and it is worn down as before (3 to 11 and 7 to 25 pellets).

**The shotgun through the real hit check**, 30 blasts at each of five parts of a standing zombie from seven directions, how often the limb in the crosshair came off:

| | 3 m | 5 m | 10 m | 15 m | 20 m | 25 m | 40 m |
|---|---|---|---|---|---|---|---|
| From the hip | 100% | 99% | 81% | 49% | 34% | 17% | 0% |
| Aimed | 100% | 99% | 97% | 70% | 49% | 24% | 0% |
| Aimed, any limb | 100% | 100% | 100% | 99% | 91% | 50% | 0% |

**Server**, Linux build in WSL, grey box, 150 zombies, 8 shooting bots with mixed weapons, 100 s, no extra delay:

| | Tick p50 / p99 | Traffic per client | Limbs off / killed |
|---|---|---|---|
| Before (commit `82cf0a3`) | 1.43 / 1.92 ms | 56.0 kbit/s | 155 / 72 |
| New, ordinary zombies | 1.37 / 1.94 ms | 57.1 kbit/s | 327 / 96 |
| New, only sentries | 1.61 / 2.26 ms | 55.5 kbit/s | 250 / 52, 49 helmets lost |

No unreadable messages and no errors, apart from a closed socket while a server was shutting down.

**The finished code** (after the merge with the foundation and one review by two agents):

- The 8-bot run again, only sentries: tick 1.66 to 1.80 / 2.25 to 2.90 ms, 55 to 60 kbit/s per client. On the island map, 300 zombies, bots starting in Alder Crossing: 2.59 / 4.52 ms, 47.8 kbit/s, 17 helmets lost in 100 s, so soldiers do appear there. There is no run of the old code on the island to compare with.
- Full EditMode suite: 1442 of 1445 passed, 0 failed, 3 skipped.

**Browser**, WebGL build, grey box, headless Chrome with the local art, a player standing still, 150 zombies, 45 s, milliseconds of main thread per frame:

| | Median | 95% | 99% |
|---|---|---|---|
| No zombies | 1.5 | 5.0 | 5.7 |
| Ordinary zombies, whole | 2.9 | 8.8 | 10.2 |
| Sentries, whole | 2.9 to 4.0 | 10.7 to 20.7 | 11.8 to 23.7 |
| Ordinary zombies, 8 bots shooting limbs off | 5.4 to 5.7 | 12.6 to 14.5 | 15.7 to 16.8 |
| Sentries, 8 bots shooting limbs off | 4.1 to 4.9 | 14.6 to 17.0 | 19.9 to 20.0 |

Two numbers are two runs; they differ by up to two times, because other Unity programs ran on the same PC. **The target of ADR 006 (4 ms at 95%) is not shown to be met**: even the empty grey box was above it here. Nor is it shown how much this change costs, because the old browser version was not measured the same way. The rows with bots also hold the cost of eight more players. Measure again on a quiet PC, old against new, before judging.

Seen in the browser pictures: helmets and gear on the soldiers, crawling soldiers without legs, a helmet gone and a head off. Not seen: the sparks on a helmet and the blue marker of a stopped shot. Nobody has played it yet, and sounds were not listened to.

Gear smaller than 0.45 m (5 of 8 pieces on each soldier) is not drawn beyond 25 m, to save draw calls.
