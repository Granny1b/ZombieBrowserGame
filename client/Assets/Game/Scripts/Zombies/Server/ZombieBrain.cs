using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>
    /// The minimal AI and movement of ADR 006 Z5: idle, wander, chase the nearest visible player, attack. It decides at a
    /// keyframe and gives the zombie its next one. It walks straight where it can and along a path (<see cref="IZombiePaths"/>)
    /// where something is in the way. Shots draw it (<see cref="Hear"/>), and so does whoever hits it. When it leaves a player it
    /// sees for another one: <see cref="Turns"/>. It never goes into a safe zone (<see cref="MapInfo.IsSafe"/>) and neither
    /// picks nor follows with its eyes a player who is <see cref="ZombiePrey.Ignored"/>; a blow under way still lands on them
    /// and their shots are still heard (the damage rules decide what a blow does).
    /// </summary>
    internal sealed class ZombieBrain
    {
        private const float EyeHeight = 1.5f;
        private const float CrawlEyeHeight = 0.45f;
        private const float MaxPush = 0.8f;

        /// <summary>One that turns more than this takes short steps.</summary>
        private const float StraightDegrees = 6f;
        private const float AttackHeight = 1.5f;

        /// <summary>It stops walking at this share of its reach, so the next attack lands.</summary>
        private const float StopShare = 0.7f;
        private const float StartShare = 0.85f;
        private const int MaxSightRays = 3;

        /// <summary>Another player is clearly nearer at less than this share of the distance: between the two it does not swing.</summary>
        private const float ClearlyNearer = 0.6f;
        private const int StuckDecisions = 5;

        /// <summary>Paths asked for in one tick, over the whole crowd: whoever waits keeps walking on its old one.</summary>
        private const int PathsPerTick = 6;
        private const float CornerReached = 0.3f;
        private const uint RepathTicks = 12;
        private const uint NoPathTicks = 30; // a search that finds nothing is the dearest of all
        private const uint PathAgeTicks = 90;

        // How long a wanderer keeps the answer to "can it walk straight there?": yes, and no.
        private const uint StraightTicks = 30;
        private const uint NotStraightTicks = 6;

        private readonly IZombieLevel _level;
        private readonly ZombieTimings _timings;
        private readonly ZombieGrid _grid;
        private int[] _near = System.Array.Empty<int>();
        private int _pathsLeft;
        private bool _detail;

        public ZombieBrain(IZombieLevel level, ZombieTimings timings, ZombieGrid grid)
        {
            _grid = grid;
            _level = level;
            _timings = timings;
        }

        /// <summary>Null: it walks straight and slides along walls.</summary>
        public IZombiePaths Paths { get; set; }

        /// <summary><see cref="ZombieCrowdRules.FastRateM"/>.</summary>
        public float FastRateM { get; set; } = NetInterest.CrowdFastRateDistance;

        /// <summary><see cref="ZombieCrowdRules.RareRateM"/>.</summary>
        public float RareRateM { get; set; } = NetInterest.CrowdRareRateDistance;

        public void Begin(int capacity) => _near = new int[capacity];

        public void BeginTick()
        {
            _pathsLeft = PathsPerTick;
            _detail = _timings.Detail;
        }

        /// <summary>A sound by <paramref name="entityId"/> at <paramref name="place"/>: it goes there, unless it sees a player.</summary>
        public static void Hear(ZombieInstance z, int entityId, Vector3 place, uint tick, bool atOnce)
        {
            if (z.Heard && z.HeardFrom == entityId)
            {
                z.HeardAt = place; // still turning its head: to the newest sound
                if (atOnce) z.HeardTick = tick;
                return;
            }

            if (z.Heard && !atOnce && z.HeardTick <= tick)
            {
                return; // it is about to react to a hit or an earlier sound
            }

            if (atOnce)
            {
                z.HeardTick = tick;
            }
            else if (!z.Heard) // more noise while it waits neither puts it off nor hurries it
            {
                z.HeardTick = tick + (uint)(z.Next01() * CombatUnits.MsToTicks(z.Settings.HearingDelayMs));
            }

            z.Heard = true;
            z.HeardFrom = entityId;
            z.HeardAt = place;
        }

        public void Decide(ZombieInstance z, uint tick, ZombieInstance[] all, List<ZombiePrey> players,
            List<ZombieEvent> events, ref ZombieServerStats stats)
        {
            stats.Decisions++;
            var settings = z.Settings;
            z.From = z.To;
            z.From.Tick = tick;
            var feet = z.From.Position;

            var busy = tick < z.BusyUntil;
            var speed = 0f;
            var heading = z.Yaw;
            var limit = float.PositiveInfinity;
            var running = false;
            if (!busy)
            {
                var clock = _detail ? ZombieTimings.Now : 0L;
                var visible = FindTarget(z, feet, tick, players);
                if (_detail) _timings.Add(ZombiePhase.Sight, clock);
                if (z.Target >= 0)
                {
                    running = Chase(z, feet, visible, tick, events, ref stats, ref speed, ref heading, ref limit);
                    busy = z.Attacking;
                }
                else
                {
                    Wander(z, feet, tick, ref stats, ref speed, ref heading, ref limit);
                }
            }

            // Only idle ones save: whoever is after a player, or could see one, moves and reacts as fast as ever.
            var rate = Rate(z, NearestDistance(feet, players), speed, heading, limit);
            var dt = ZombieKey.Interval(rate) * NetworkTimings.ServerTickInterval;
            var step = Vector3.zero;
            if (!busy)
            {
                // Turn first, then walk where it looks: a zombie never walks sideways.
                var turn = ZombieAnatomy.Crawling(z.Loss) ? settings.CrawlTurnDegreesPerS : settings.TurnDegreesPerS;
                z.Yaw = Mathf.Repeat(Mathf.MoveTowardsAngle(z.Yaw, heading, turn * dt), 360f);
                if (speed > 0f)
                {
                    var off = Mathf.Abs(Mathf.DeltaAngle(z.Yaw, heading));
                    speed *= Mathf.Clamp01((100f - off) / 60f);
                    var radians = z.Yaw * Mathf.Deg2Rad;
                    step = new Vector3(Mathf.Sin(radians), 0f, Mathf.Cos(radians)) * Mathf.Min(speed * dt, limit);
                }

                if (ZombieAnatomy.CanMove(z.Loss))
                {
                    var clock = _detail ? ZombieTimings.Now : 0L;
                    step += Push(z, feet, speed > 0f, all) * dt;
                    if (_detail) _timings.Add(ZombiePhase.Push, clock);
                }
            }

            var to = feet;
            if (step.sqrMagnitude > 1e-6f)
            {
                var clock = _detail ? ZombieTimings.Now : 0L;
                // A long step in two halves: the ground under it may rise by more than one step's height.
                var parts = rate == ZombieKeyFlags.Rare ? 2 : 1;
                for (var part = 0; part < parts; part++)
                {
                    to = ZombieMotor.MoveOnGrid(_level, to, step / parts, settings.BodyRadiusCm * 0.01f, settings.BodyHeightCm * 0.01f,
                        settings.StepHeightCm * 0.01f);
                }

                if (_detail) _timings.Add(ZombiePhase.Move, clock);
                if (MapInfo.IsSafe(to) && !MapInfo.IsSafe(feet))
                {
                    to = feet; // the paths lead round a safe zone, but it also walks without one
                }

                z.Stuck = speed > 0f && (to - feet).sqrMagnitude < step.sqrMagnitude * 0.04f ? z.Stuck + 1 : 0;
            }

            var next = new ZombieKey { Feet = PoseQuantization.ToGrid(to), Yaw = ZombieKey.PackYaw(z.Yaw) };
            if (z.Target >= 0) next.Flags |= ZombieKeyFlags.Alert;
            if (speed > 0f && next.Feet != z.To.Feet)
            {
                next.Flags |= ZombieKeyFlags.Moving;
                if (running) next.Flags |= ZombieKeyFlags.Running;
            }

            if (next.Feet != z.To.Feet || next.Yaw != z.To.Yaw) next.Flags |= rate;
            if (next.SameAs(z.To))
            {
                return; // nothing to say: it stays as it is, and the client keeps drawing that
            }

            next.Tick = tick + (uint)ZombieKey.Interval(next.Flags);
            z.Step = next.Feet - z.To.Feet;
            z.KeepsYaw = next.Yaw == z.To.Yaw;
            z.To = next;
            z.Moved = true;
        }

        /// <summary>
        /// How long the next segment is. Straight on, a long one looks exactly like several short ones, also through a scope; a
        /// turn and the last step to a corner do not, so an idle zombie always takes those in short ones.
        /// </summary>
        private ZombieKeyFlags Rate(ZombieInstance z, float nearest, float speed, float heading, float limit)
        {
            if (z.Target >= 0)
            {
                return nearest > NetInterest.CrowdGridCellSize ? ZombieKeyFlags.Far : ZombieKeyFlags.None;
            }

            var fast = Mathf.Min(NetInterest.CrowdGridCellSize, Mathf.Max(FastRateM, z.Settings.SightCm * 0.01f));
            if (nearest <= fast || speed > 0f && Mathf.Abs(Mathf.DeltaAngle(z.Yaw, heading)) > StraightDegrees)
            {
                return ZombieKeyFlags.None;
            }

            if (nearest > RareRateM && Fits(ZombieKeyFlags.Rare, speed, limit))
            {
                return ZombieKeyFlags.Rare;
            }

            return Fits(ZombieKeyFlags.Far, speed, limit) ? ZombieKeyFlags.Far : ZombieKeyFlags.None;
        }

        /// <summary>Whether it still walks at the end of a segment this long.</summary>
        private static bool Fits(ZombieKeyFlags rate, float speed, float limit) =>
            speed * ZombieKey.Interval(rate) * NetworkTimings.ServerTickInterval <= limit;

        /// <summary>The tick an attack hits: whoever stepped out of its reach or arc dodged it.</summary>
        public bool Impact(ZombieInstance z, uint tick, List<ZombiePrey> players, IShotResultSink damage)
        {
            z.Attacking = false;
            if (!TryFind(players, z.AttackTarget, out var prey)) // a blow under way lands also on who is no prey now: the damage rules decide
            {
                return false;
            }

            ZombieKey.Sample(z.From, z.To, tick, out var feet, out var yaw, out _);
            var attack = z.Settings.Attack(z.Loss);
            var way = prey.Feet - feet;
            var height = Mathf.Abs(way.y);
            way.y = 0f;
            var distance = way.magnitude;
            if (height >= AttackHeight || distance > attack.ReachCm * 0.01f ||
                (distance > 0.3f && Mathf.Abs(Mathf.DeltaAngle(yaw, ZombieDamage.YawTo(way))) > attack.ArcDegrees * 0.5f) ||
                _level.Blocked(Eye(feet, z.Loss), Chest(prey)))
            {
                return false;
            }

            damage?.OnHit(new ShotHit
            {
                AttackerId = CrowdIds.ToEntity(z.Index),
                AttackerClientId = KillFeed.ZombieClientId,
                VictimId = prey.EntityId,
                Region = HitboxRegion.Torso,
                DistanceCm = Mathf.RoundToInt(distance * 100f),
                Kind = ShotKind.Melee,
                InputTick = tick,
                ShotServerTick = tick,
                WeaponIndex = -1,
                AmmoKey = -1,
                Origin = Eye(feet, z.Loss),
                VictimFeet = prey.Feet,
            }, new WeaponSettings
            {
                DamageCentiHp = attack.DamageCentiHp, HeadPermille = 1000, TorsoPermille = 1000, LegsPermille = 1000,
                AmmoDamagePermille = 1000, PelletCount = 1,
            });
            return true;
        }

        /// <summary>Towards the player, or an attack when it is close enough. True when it runs.</summary>
        private bool Chase(ZombieInstance z, Vector3 feet, bool visible, uint tick, List<ZombieEvent> events,
            ref ZombieServerStats stats, ref float speed, ref float heading, ref float limit)
        {
            z.State = ZombieState.Chase;
            var settings = z.Settings;
            var attack = z.Settings.Attack(z.Loss);
            var reach = attack.ReachCm * 0.01f;
            var way = z.TargetFeet - feet;
            var height = Mathf.Abs(way.y);
            way.y = 0f;
            var distance = way.magnitude;
            if (distance > 0.05f)
            {
                heading = ZombieDamage.YawTo(way);
            }

            if (visible && height < AttackHeight && distance <= reach * StartShare && tick >= z.NextAttack &&
                Mathf.Abs(Mathf.DeltaAngle(z.Yaw, heading)) <= attack.ArcDegrees * 0.4f)
            {
                z.State = ZombieState.Attack;
                z.Attacking = true;
                z.AttackTarget = z.Target;
                z.AttackImpact = tick + (uint)Mathf.Max(1, CombatUnits.MsToTicks(attack.WindupMs));
                z.BusyUntil = tick + (uint)CombatUnits.MsToTicks(attack.CommitMs);
                z.NextAttack = tick + (uint)CombatUnits.MsToTicks(attack.CooldownMs);
                stats.AttacksStarted++;
                events.Add(new ZombieEvent
                {
                    Index = z.Index, Kind = ZombieEventKind.Attack, Tick = tick, ShooterClientId = -1,
                    Direction = ZombieKey.PackYaw(z.Yaw),
                    Data = (byte)((z.AttackCount++ & 127) | ((z.NextRandom() & 1u) != 0u ? 128 : 0)),
                });
                return false;
            }

            limit = Mathf.Max(0f, distance - (visible ? reach * StopShare : 0.4f));
            if (limit <= 0.05f && height < AttackHeight)
            {
                if (!visible && z.TargetSeen + (uint)CombatUnits.MsToTicks(settings.TrackMs) < tick)
                {
                    Forget(z); // it reached the place where it last saw or heard the player
                }

                return false;
            }

            if (!Steer(z, feet, z.TargetFeet, tick, ref stats, ref heading, ref limit))
            {
                return false; // as near as it can get
            }

            speed = settings.SpeedCmPerS(z.Loss, true) * 0.01f;
            return speed > 0f;
        }

        private void Wander(ZombieInstance z, Vector3 feet, uint tick, ref ZombieServerStats stats, ref float speed, ref float heading,
            ref float limit)
        {
            var settings = z.Settings;
            z.State = ZombieState.Idle;
            if (!z.HasGoal)
            {
                if (z.Lurks || tick < z.PauseUntil || settings.WanderRadiusCm <= 0 || !ZombieAnatomy.CanMove(z.Loss))
                {
                    return;
                }

                var angle = z.Next01() * 2f * Mathf.PI;
                var radius = Mathf.Sqrt(z.Next01()) * settings.WanderRadiusCm * 0.01f;
                z.Goal = z.Home + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * radius;
                if (MapInfo.IsSafe(z.Goal))
                {
                    return; // another one at its next decision
                }

                z.HasGoal = true;
                z.Stuck = 0;
            }

            var way = z.Goal - feet;
            way.y = 0f;
            if (way.sqrMagnitude < 0.36f || z.Stuck > StuckDecisions)
            {
                z.HasGoal = false;
                z.PauseUntil = tick + (uint)CombatUnits.MsToTicks(settings.WanderPauseMinMs +
                    (int)(z.Next01() * (settings.WanderPauseMaxMs - settings.WanderPauseMinMs)));
                return;
            }

            z.State = ZombieState.Wander;
            heading = ZombieDamage.YawTo(way);
            limit = way.magnitude;
            if (!Steer(z, feet, z.Goal, tick, ref stats, ref heading, ref limit))
            {
                z.Stuck = StuckDecisions + 1; // not from here: another goal next time
                return;
            }

            speed = settings.SpeedCmPerS(z.Loss, false) * 0.01f;
        }

        /// <summary>
        /// Turns <paramref name="heading"/> (towards <paramref name="goal"/>) to the next corner of the way there when it cannot
        /// walk straight. False when it stands at the end of a way that gets no nearer.
        /// </summary>
        private bool Steer(ZombieInstance z, Vector3 feet, Vector3 goal, uint tick, ref ZombieServerStats stats, ref float heading,
            ref float limit)
        {
            if (Paths == null)
            {
                return true;
            }

            var clock = _detail ? ZombieTimings.Now : 0L;
            var may = FindWay(z, feet, goal, tick, ref stats, ref heading, ref limit);
            if (_detail) _timings.Add(ZombiePhase.Paths, clock);
            return may;
        }

        private bool FindWay(ZombieInstance z, Vector3 feet, Vector3 goal, uint tick, ref ZombieServerStats stats, ref float heading,
            ref float limit)
        {
            if (z.Stuck <= StuckDecisions && Straight(z, feet, goal, tick, ref stats))
            {
                z.CornerCount = 0;
                return true;
            }

            while (z.Corner < z.CornerCount && Flat(z.Corners[z.Corner] - feet) < CornerReached * CornerReached)
            {
                z.Corner++;
            }

            var age = tick - z.PathTick;
            var moved = Flat(goal - z.PathGoal) > 1f || Mathf.Abs(goal.y - z.PathGoal.y) > 1f;
            var ended = z.Corner >= z.CornerCount;
            var nearly = ended && (z.PathCut || Flat(goal - z.PathGoal) > CornerReached * CornerReached);
            var wants = tick >= z.NextPath &&
                        (moved || nearly || z.CornerCount == 0 || age >= PathAgeTicks || z.Stuck > StuckDecisions);
            if (wants && _pathsLeft == 0)
            {
                stats.PathsWaited++;
            }
            else if (wants)
            {
                _pathsLeft--;
                stats.PathSearches++;
                z.CornerCount = Paths.Find(feet, goal, z.Corners);
                z.PathCut = z.CornerCount == z.Corners.Length;
                z.NextPath = tick + (z.CornerCount == 0 ? NoPathTicks : RepathTicks);
                moved = false;
                z.Corner = 0;
                z.PathGoal = goal;
                z.PathTick = tick;
                z.Stuck = 0;
                while (z.Corner < z.CornerCount && Flat(z.Corners[z.Corner] - feet) < CornerReached * CornerReached)
                {
                    z.Corner++;
                }

                ended = z.Corner >= z.CornerCount;
            }

            if (ended)
            {
                return z.CornerCount == 0 || moved; // no way known (yet): straight on; else it is as near as it gets
            }

            var way = z.Corners[z.Corner] - feet;
            way.y = 0f;
            heading = ZombieDamage.YawTo(way);
            limit = Mathf.Max(0.05f, way.magnitude);
            return true;
        }

        /// <summary>
        /// <see cref="IZombiePaths.Straight"/>, asked again only when the answer can have changed: it is most of what a walking
        /// zombie costs, and from a way that was free every place further on it is free too (ADR 025). One that no longer gets on
        /// asks at once, and one that is after somebody asks every time: its reactions must not suffer.
        /// </summary>
        private bool Straight(ZombieInstance z, Vector3 feet, Vector3 goal, uint tick, ref ZombieServerStats stats)
        {
            var age = tick - z.StraightTick;
            if (z.Target < 0 && z.StraightKnown && z.Stuck == 0 && age <= (z.StraightFree ? StraightTicks : NotStraightTicks) &&
                Flat(goal - z.StraightGoal) < 1f && Mathf.Abs(goal.y - z.StraightGoal.y) < 0.5f)
            {
                return z.StraightFree;
            }

            stats.StraightChecks++;
            z.StraightKnown = true;
            z.StraightTick = tick;
            z.StraightGoal = goal;
            return z.StraightFree = Paths.Straight(feet, goal);
        }

        private static float Flat(Vector3 way) => way.x * way.x + way.z * way.z;

        private static void Forget(ZombieInstance z)
        {
            z.Target = -1;
            z.HasGoal = false;
            z.CornerCount = 0;
        }

        private static void See(ZombieInstance z, in ZombiePrey prey, uint tick)
        {
            z.Target = prey.EntityId;
            z.TargetFeet = prey.Feet;
            z.TargetSeen = tick;
            z.GiveUpAt = tick + (uint)CombatUnits.MsToTicks(z.Settings.LoseTargetMs);
            z.Heard = false; // what it sees beats what it hears
            z.Lurks = false;
        }

        /// <summary>Goes to a sound: it does not know where the player went from there.</summary>
        private static void Follow(ZombieInstance z, uint tick)
        {
            z.Heard = false;
            z.Lurks = false;
            z.Target = z.HeardFrom;
            z.TargetFeet = z.HeardAt;
            var settings = z.Settings;
            z.TargetSeen = tick - (uint)CombatUnits.MsToTicks(settings.TrackMs) - 1u;
            // Time for a way one and a half times as long as the straight line.
            var seconds = Mathf.Sqrt(Flat(z.TargetFeet - z.To.Position)) * 1.5f / Mathf.Max(0.2f, settings.SpeedCmPerS(z.Loss, true) * 0.01f);
            z.GiveUpAt = tick + (uint)(CombatUnits.MsToTicks(settings.LoseTargetMs) + seconds * NetworkTimings.ServerTickRate);
        }

        /// <summary>Keeps or picks the target; true when it sees it now.</summary>
        private bool FindTarget(ZombieInstance z, Vector3 feet, uint tick, List<ZombiePrey> players)
        {
            var settings = z.Settings;
            var hitBy = z.HitBy;
            z.HitBy = -1;
            if (z.Target >= 0)
            {
                var tracking = tick - z.TargetSeen <= (uint)CombatUnits.MsToTicks(settings.TrackMs);
                if (!TryFind(players, z.Target, out var current) || current.Ignored && tracking)
                {
                    Forget(z); // dead, gone, or no prey any more while it followed it with its eyes
                }
                else if (current.Ignored)
                {
                    // Only heard, or out of sight for a while: it goes on to the last place it knew, but neither sees nor
                    // follows who is no prey now.
                    if (tick >= z.GiveUpAt) Forget(z);
                }
                else if (Sees(z, feet, current, 1.2f, 360f))
                {
                    See(z, Turns(z, feet, current, hitBy, tick, players, out var other) ? other : current, tick);
                    return true;
                }
                else if (tick < z.GiveUpAt)
                {
                    if (tracking)
                    {
                        z.TargetFeet = current.Feet;
                    }
                }
                else
                {
                    Forget(z);
                }
            }

            if (z.Heard && tick >= z.HeardTick)
            {
                if (TryFind(players, z.HeardFrom, out _) && !MapInfo.IsSafe(z.HeardAt)) Follow(z, tick); // heard also from who is no prey
                else z.Heard = false;
            }

            // The nearest first, and only a few rays: whoever is hidden behind them waits for the next decision.
            var range = settings.SightCm * 0.01f;
            var nearer = -1f;
            for (var ray = 0; ray < MaxSightRays; ray++)
            {
                var best = range * range;
                var found = -1;
                for (var i = 0; i < players.Count; i++)
                {
                    if (players[i].Ignored)
                    {
                        continue;
                    }

                    var distance = (players[i].Feet - feet).sqrMagnitude;
                    if (distance > nearer && distance <= best)
                    {
                        best = distance;
                        found = i;
                    }
                }

                if (found < 0)
                {
                    return false;
                }

                nearer = best;
                if (Sees(z, feet, players[found], 1f, settings.SightDegrees))
                {
                    See(z, players[found], tick);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether it leaves <paramref name="current"/>, whom it sees, for another player it sees: for who hit it
        /// (<paramref name="hitBy"/>), or for the nearest who is clearly nearer. At most one ray, and none without such a player.
        /// <para>Two who hit it in turn must not keep it running to and fro. After a hit turned it, it stays with that player for
        /// as long as it takes to run about as far as it sees; until then only somebody clearly nearer gets it, so each change
        /// brings it closer to its prey. And a hit from afar never takes it off somebody clearly nearer. That holds for who is on
        /// its level: whoever stands high up may be out of its reach, and must not keep it from the others, also not by a hit.</para>
        /// </summary>
        private bool Turns(ZombieInstance z, Vector3 feet, in ZombiePrey current, int hitBy, uint tick, List<ZombiePrey> players,
            out ZombiePrey other)
        {
            var free = tick >= z.HoldUntil || current.EntityId != z.HoldFor;
            var high = !OnLevel(feet, current);
            if (hitBy != current.EntityId && TryFind(players, hitBy, out other) && !other.Ignored &&
                (IsNearer(feet, other, current, free) || (free || high && OnLevel(feet, other)) && !IsNearer(feet, current, other, false)))
            {
                if (!Sees(z, feet, other, 1.2f, 360f))
                {
                    return false;
                }

                z.HoldFor = other.EntityId;
                z.HoldUntil = tick + (uint)CombatUnits.MsToTicks(z.Settings.LoseTargetMs);
                return true;
            }

            // The nearest, or the one after those it has looked for in vain, so that they do not hide the others.
            other = default;
            var beyond = -1f;
            for (var skip = z.Hidden; skip >= 0; skip--)
            {
                var best = float.PositiveInfinity;
                var found = -1;
                for (var i = 0; i < players.Count; i++)
                {
                    if (players[i].Ignored || !IsNearer(feet, players[i], current, free && high))
                    {
                        continue;
                    }

                    var distance = (players[i].Feet - feet).sqrMagnitude;
                    if (distance > beyond && distance < best)
                    {
                        best = distance;
                        found = i;
                    }
                }

                if (found < 0)
                {
                    z.Hidden = 0;
                    return false;
                }

                (beyond, other) = (best, players[found]);
            }

            var seen = Sees(z, feet, other, 1f, z.Settings.SightDegrees);
            z.Hidden = seen ? 0 : z.Hidden + 1;
            return seen;
        }

        /// <summary>Whether <paramref name="a"/> is clearly nearer than <paramref name="b"/>, and on its level unless any height will do.</summary>
        private static bool IsNearer(Vector3 feet, in ZombiePrey a, in ZombiePrey b, bool anyHeight) =>
            (a.Feet - feet).sqrMagnitude < (b.Feet - feet).sqrMagnitude * (ClearlyNearer * ClearlyNearer) &&
            (anyHeight || OnLevel(feet, a));

        private static bool OnLevel(Vector3 feet, in ZombiePrey prey) => Mathf.Abs(prey.Feet.y - feet.y) < AttackHeight;

        private bool Sees(ZombieInstance z, Vector3 feet, in ZombiePrey prey, float rangeScale, float degrees)
        {
            var way = prey.Feet - feet;
            var range = z.Settings.SightCm * 0.01f * rangeScale;
            var distance = way.sqrMagnitude;
            if (distance > range * range)
            {
                return false;
            }

            var notice = z.Settings.NoticeCm * 0.01f;
            var inView = degrees >= 360f || distance <= notice * notice ||
                         Mathf.Abs(Mathf.DeltaAngle(z.Yaw, ZombieDamage.YawTo(way))) <= degrees * 0.5f;
            return inView && !_level.Blocked(Eye(feet, z.Loss), Chest(prey));
        }

        /// <summary>Away from zombies that stand too close, m/s. A standing one only gives way when they really overlap.</summary>
        private Vector3 Push(ZombieInstance z, Vector3 feet, bool walking, ZombieInstance[] all)
        {
            var radius = z.Settings.SeparationCm * 0.01f * (walking ? 1f : 0.6f);
            var sum = Vector3.zero;
            if (radius <= 0f)
            {
                return sum;
            }

            var count = _grid.Near(feet, radius, _near);
            for (var n = 0; n < count; n++)
            {
                var other = all[_near[n]];
                if (other == z || !other.Alive)
                {
                    continue;
                }

                var way = feet - other.To.Position;
                var distance = way.x * way.x + way.z * way.z;
                if (distance >= radius * radius || Mathf.Abs(way.y) > 1.5f)
                {
                    continue;
                }

                distance = Mathf.Sqrt(distance);
                way.y = 0f;
                if (distance > 1e-3f)
                {
                    way /= distance;
                }
                else
                {
                    var angle = z.Index * 2.399963f; // on the same spot: a direction per index, so they always part
                    way = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
                }

                sum += way * (1f - distance / radius);
            }

            return Vector3.ClampMagnitude(sum, 1f) * MaxPush;
        }

        private static float NearestDistance(Vector3 feet, List<ZombiePrey> players)
        {
            var best = float.PositiveInfinity;
            for (var i = 0; i < players.Count; i++)
            {
                var way = players[i].Feet - feet;
                best = Mathf.Min(best, way.x * way.x + way.z * way.z);
            }

            return Mathf.Sqrt(best);
        }

        /// <summary>False when it is dead or gone; also true for who is <see cref="ZombiePrey.Ignored"/> now (ADR 017 A5).</summary>
        private static bool TryFind(List<ZombiePrey> players, int entityId, out ZombiePrey prey)
        {
            for (var i = 0; i < players.Count; i++)
            {
                if (players[i].EntityId == entityId)
                {
                    prey = players[i];
                    return true;
                }
            }

            prey = default;
            return false;
        }

        private static Vector3 Eye(Vector3 feet, LimbLoss loss) =>
            feet + Vector3.up * (ZombieAnatomy.Crawling(loss) ? CrawlEyeHeight : EyeHeight);

        private static Vector3 Chest(in ZombiePrey prey) => prey.Feet + Vector3.up * (prey.Crouched ? 0.7f : 1.2f);
    }
}
