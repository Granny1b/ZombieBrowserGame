using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Transporting;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server only: every <see cref="ServerStartOptions.StatsIntervalSeconds"/> (<c>-statsInterval</c>) one JSON line on
    /// stdout, for load tests and the M3/M4 numbers. Grep for <c>{"type":"server-stats"</c>. Fields:
    /// <list type="bullet">
    /// <item><c>players</c>, <c>dummies</c>, <c>clients</c>, <c>objects</c> (all spawned network objects).</item>
    /// <item><c>tickMs</c>: cost of each server tick (incoming data, simulation, physics, outgoing data) as p50/p99/max/mean
    /// over the interval; <c>ticksPerS</c>: ticks actually run per second (30 when keeping up).</item>
    /// <item><c>net</c>: transport payload bytes and messages per second, all clients; <c>perClient</c>: the same per client
    /// plus its player position and how many objects it observes (<c>sees</c>, interest management).</item>
    /// <item><c>gc</c>: managed allocation per second and gen-0 collections in the interval. In editor/Development builds the
    /// allocation comes from the profiler counter "GC Allocated In Frame" (<c>"allocSource":"profiler"</c>); release
    /// builds do not have that counter and Unity's Mono does not implement <c>GC.GetAllocatedBytesForCurrentThread</c>,
    /// so there it is estimated from Mono heap growth sampled every frame (<c>"heapGrowth"</c>, a lower bound);
    /// <c>memMB</c>: Mono heap used/reserved and Unity's total allocated/reserved memory.</item>
    /// <item><c>fire</c>: shot validation totals since start (see <c>HitValidationService</c>): <c>claimed</c> shots carried
    /// the client's debug claim, and only those count in <c>clientHits</c>/<c>confirmed</c>/<c>clientOnly</c>/<c>serverOnly</c>/
    /// <c>mismatched</c>; <c>verdicts</c> counts every shot by <see cref="FireVerdict"/> (ADR 005 round 1).</item>
    /// <item><c>perClient[].inputQueue</c>: that client's player's input-queue depth over the interval (histogram from
    /// depth 0, p50/p99/max) and the input ticks never simulated, in the interval and since its spawn
    /// (<see cref="InputQueueStats"/>, ADR 005 round 1).</item>
    /// <item><c>inputFallbackTicks</c>: player ticks the server simulated without the client's input since start
    /// (<see cref="FishNetPredictedMotor.ServerFallbackTicks"/>, ADR 003 D8).</item>
    /// <item><c>reconcile</c>: owner reconciles the server built since start (<c>built</c>), their mean and largest
    /// payload in bytes (<c>meanB</c>, <c>maxB</c>: <see cref="MotorStateCodec"/>, 33 on the ground, 37 in the air, 66-70
    /// vaulting, armed +3 or +8; FishNet's RPC header comes on top), how many carried the vault block (ADR 003 step S13)
    /// and the weapon timer block (ADR 005 round 1).</item>
    /// <item><c>weapons</c>: shots the server's own weapon steps produced and WeaponInventory messages sent since start
    /// (ADR 005 round 1; no per-shot log lines).</item>
    /// <item><c>fire.rewindUs</c>, <c>arrivalUs</c>, <c>chordUs</c>: the cost of a shot, of a shot that has to wait for its input
    /// and of one tick of a projectile, microseconds in the interval (<see cref="ShotTimes"/>).</item>
    /// <item><c>zombies</c> and <c>perClient[].zombies</c>: the crowd (<c>FishNetZombies</c>, ADR 025).</item>
    /// <item>Sections of features that install themselves, last (<see cref="AddPart"/>): <c>survival</c> (ADR 023).</item>
    /// </list>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetServerStats : MonoBehaviour
    {
        private readonly StatsWindow _line = new StatsWindow(); // since the last line
        private readonly ServerStatus _status = new ServerStatus(); // the same samples, since the API was last told (ADR 036)
        private readonly Dictionary<int, TrafficTotals> _lastPerClient = new Dictionary<int, TrafficTotals>();
        private readonly Dictionary<int, int> _observed = new Dictionary<int, int>();
        private readonly StringBuilder _json = new StringBuilder(2048);

        private FishNetSession _session;
        private ServerManager _serverManager;
        private TimeManager _timeManager;
        private FishNetCountingMultipass _multipass;
        private FishNetLoadDummies _dummies;
        private FishNetPlayerSpawner _spawner;

        private long _tickStart = -1; // Stopwatch timestamp of the open tick measurement
        private Func<ServerStatus.Counts> _count;
        private int _lastGen0Collections;
        private ProfilerRecorder _allocRecorder;
        private bool _allocRecorderStarted;
        private long _allocatedBytes; // in the current interval
        private long _lastMonoUsed;

        private static CultureInfo C => CultureInfo.InvariantCulture;

        // Sections of features that install themselves (ADR 014), in the order they were added.
        private static readonly List<(string Name, Action<StringBuilder> Append)> Parts =
            new List<(string Name, Action<StringBuilder> Append)>();

        private static readonly HashSet<string> BrokenParts = new HashSet<string>(); // told once each

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Parts.Clear();
            BrokenParts.Clear();
        }

        /// <summary>
        /// A feature's own section of the line: <paramref name="append"/> writes one JSON value (usually an object) after
        /// <c>"name":</c>. A section that throws is left out of that line. Added again under the same name, it replaces the
        /// old one.
        /// </summary>
        public static void AddPart(string name, Action<StringBuilder> append)
        {
            if (string.IsNullOrEmpty(name) || append == null)
            {
                return;
            }

            RemovePart(name);
            Parts.Add((name, append));
        }

        public static void RemovePart(string name)
        {
            for (var i = Parts.Count - 1; i >= 0; i--)
            {
                if (Parts[i].Name == name)
                {
                    Parts.RemoveAt(i);
                }
            }
        }

        /// <summary>The features' sections; what one of them wrote before it threw is taken out again.</summary>
        public static void AppendParts(StringBuilder j)
        {
            for (var i = 0; i < Parts.Count; i++)
            {
                var (name, append) = Parts[i];
                var mark = j.Length;
                try
                {
                    j.Append(",\"").Append(name).Append("\":");
                    append(j);
                }
                catch (Exception wrong)
                {
                    j.Length = mark;
                    if (BrokenParts.Add(name))
                    {
                        Debug.LogException(wrong);
                    }
                }
            }
        }

        private void Awake()
        {
            // From the object: NetworkManager's properties are only set in its own Awake.
            _session = GetComponent<FishNetSession>();
            _serverManager = GetComponent<ServerManager>();
            _timeManager = GetComponent<TimeManager>();
            _multipass = GetComponent<FishNetCountingMultipass>();
            _dummies = GetComponent<FishNetLoadDummies>();
            _spawner = GetComponent<FishNetPlayerSpawner>();
            _count = Count;
        }

        private void OnEnable()
        {
            if (_timeManager != null)
            {
                _timeManager.OnPreTick += OnPreTick;
                _timeManager.OnTick += OnTick;
            }

            if (_multipass != null)
            {
                _multipass.ServerOutgoingIterated += OnServerOutgoingIterated;
            }

            if (_serverManager != null)
            {
                _serverManager.OnServerConnectionState += OnServerConnectionState;
            }

            if (Debug.isDebugBuild && !_allocRecorderStarted)
            {
                _allocRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
                _allocRecorderStarted = true;
            }
        }

        private void OnDisable()
        {
            if (_timeManager != null)
            {
                _timeManager.OnPreTick -= OnPreTick;
                _timeManager.OnTick -= OnTick;
            }

            if (_multipass != null)
            {
                _multipass.ServerOutgoingIterated -= OnServerOutgoingIterated;
            }

            if (_serverManager != null)
            {
                _serverManager.OnServerConnectionState -= OnServerConnectionState;
            }

            if (_allocRecorderStarted)
            {
                _allocRecorder.Dispose();
                _allocRecorderStarted = false;
            }
        }

        private bool UseAllocRecorder => _allocRecorderStarted && _allocRecorder.Valid;

        /// <summary>Adds this frame's managed allocation to the interval (see the class summary for the sources).</summary>
        private void SampleAllocation()
        {
            if (UseAllocRecorder)
            {
                _allocatedBytes += _allocRecorder.LastValue;
                return;
            }

            var used = Profiler.GetMonoUsedSizeLong();
            if (used > _lastMonoUsed)
            {
                _allocatedBytes += used - _lastMonoUsed; // drops are collections, not negative allocation
            }

            _lastMonoUsed = used;
        }

        private void OnServerConnectionState(ServerConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Started)
            {
                _status.Restart(Time.realtimeSinceStartup, Totals);
                StartInterval(); // Multipass reports each transport; restarting twice at start-up is harmless
            }
        }

        // ------------------------------------------------------------------ tick cost: OnPreTick .. server outgoing done

        private void OnPreTick()
        {
            if (!_serverManager.Started)
            {
                return;
            }

            CloseTick(); // the previous tick of this frame had no outgoing iteration
            _tickStart = Stopwatch.GetTimestamp();
        }

        private void OnTick()
        {
            if (_serverManager.Started)
            {
                _line.Ticks++;
                _status.Window.Ticks++;
            }
        }

        private void OnServerOutgoingIterated() => CloseTick();

        private void CloseTick()
        {
            if (_tickStart < 0)
            {
                return;
            }

            var ms = (float)((Stopwatch.GetTimestamp() - _tickStart) * 1000d / Stopwatch.Frequency);
            _line.TickMs.Add(ms);
            _status.Window.TickMs.Add(ms);
            _tickStart = -1;
        }

        // ------------------------------------------------------------------ interval line

        private void StartInterval()
        {
            _line.Restart(Time.realtimeSinceStartup, Totals);
            _lastPerClient.Clear();
            if (_multipass != null)
            {
                foreach (var pair in _multipass.PerClientTotals)
                {
                    _lastPerClient[pair.Key] = pair.Value;
                }
            }

            _allocatedBytes = 0;
            _lastMonoUsed = Profiler.GetMonoUsedSizeLong();
            _lastGen0Collections = GC.CollectionCount(0);
        }

        private void Update()
        {
            if (_serverManager != null && _serverManager.Started)
            {
                SampleAllocation();
                _status.Tick(Time.realtimeSinceStartup, Totals, PlayerServices.RunApi, _count);
            }

            var interval = _session != null ? _session.ServerOptions.StatsIntervalSeconds : 0f;
            if (interval <= 0f || _serverManager == null || !_serverManager.Started ||
                _line.Seconds(Time.realtimeSinceStartup) < interval)
            {
                return;
            }

            Debug.Log(BuildLine(Time.realtimeSinceStartup));
            StartInterval();
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                motor.InputQueue.ResetInterval();
            }
        }

        private TrafficTotals Totals => _multipass != null ? _multipass.ServerTotals : default;

        private static ServerStatus.Counts Count() => new ServerStatus.Counts
        {
            Players = PlayerServices.Directory.All.Count, // who holds a place, as the guard counts
            Places = FishNetGuard.MaxPlayers,
            Zombies = CrowdServices.Server?.Alive ?? 0,
            SavesWaiting = FishNetInventory.Server?.SavesWaiting ?? 0,
        };

        private string BuildLine(float now)
        {
            var seconds = _line.Seconds(now);
            // Players and load dummies, and how many objects each client observes.
            var players = 0;
            _observed.Clear();
            foreach (var networkObject in _serverManager.Objects.Spawned.Values)
            {
                if (networkObject.Owner.IsValid)
                {
                    players++;
                }

                foreach (var observer in networkObject.Observers)
                {
                    _observed.TryGetValue(observer.ClientId, out var count);
                    _observed[observer.ClientId] = count + 1;
                }
            }

            var tick = _line.TickMs.Summarize();
            var net = _line.Traffic(Totals, now);
            var allocated = _allocatedBytes;

            var j = _json.Clear();
            j.Append("{\"type\":\"server-stats\",\"serverId\":").Append(_session.ServerOptions.ServerId)
                .Append(",\"uptimeS\":").Append(F(Time.realtimeSinceStartup, "0.0"))
                .Append(",\"tick\":").Append(_timeManager.Tick)
                .Append(",\"intervalS\":").Append(F(seconds, "0.00"))
                .Append(",\"clients\":").Append(_serverManager.Clients.Count)
                .Append(",\"players\":").Append(players)
                .Append(",\"dummies\":").Append(_dummies != null ? _dummies.Count : 0)
                .Append(",\"objects\":").Append(_serverManager.Objects.Spawned.Count)
                .Append(",\"ticksPerS\":").Append(F(_line.Ticks / seconds, "0.0"))
                .Append(",\"tickMs\":{\"p50\":").Append(F(tick.P50, "0.000"))
                .Append(",\"p99\":").Append(F(tick.P99, "0.000"))
                .Append(",\"max\":").Append(F(tick.Max, "0.000"))
                .Append(",\"mean\":").Append(F(tick.Mean, "0.000"))
                .Append(",\"n\":").Append(tick.Count).Append('}');
            AppendRates(j.Append(",\"net\":"), net);

            j.Append(",\"perClient\":[");
            var first = true;
            foreach (var client in _serverManager.Clients.Values)
            {
                j.Append(first ? "" : ",").Append("{\"id\":").Append(client.ClientId);
                first = false;
                var player = client.FirstObject;
                if (player != null)
                {
                    var p = player.transform.position;
                    j.Append(",\"pos\":[").Append(F(p.x, "0.0")).Append(',').Append(F(p.y, "0.0")).Append(',')
                        .Append(F(p.z, "0.0")).Append(']');
                }

                _observed.TryGetValue(client.ClientId, out var sees);
                j.Append(",\"sees\":").Append(sees);
                var motor = player != null ? player.GetComponent<FishNetPredictedMotor>() : null;
                if (motor != null)
                {
                    motor.InputQueue.AppendJson(j.Append(",\"inputQueue\":"));
                }

                if (_multipass != null && _multipass.PerClientTotals.TryGetValue(client.ClientId, out var totals))
                {
                    _lastPerClient.TryGetValue(client.ClientId, out var previous);
                    AppendRates(j.Append(",\"net\":"), TrafficTotals.Rate(previous, totals, seconds));
                }

                CrowdServices.Server?.AppendClientJson(client.ClientId, j);

                j.Append('}');
            }

            j.Append("],\"gc\":{\"allocKBPerS\":").Append(F(allocated / 1024f / seconds, "0.0"))
                .Append(",\"allocSource\":\"").Append(UseAllocRecorder ? "profiler" : "heapGrowth").Append('"')
                .Append(",\"gen0\":").Append(GC.CollectionCount(0) - _lastGen0Collections)
                .Append("},\"memMB\":{\"monoUsed\":").Append(Mb(Profiler.GetMonoUsedSizeLong()))
                .Append(",\"monoHeap\":").Append(Mb(Profiler.GetMonoHeapSizeLong()))
                .Append(",\"unityAllocated\":").Append(Mb(Profiler.GetTotalAllocatedMemoryLong()))
                .Append(",\"unityReserved\":").Append(Mb(Profiler.GetTotalReservedMemoryLong())).Append('}')
                .Append(",\"inputFallbackTicks\":").Append(FishNetPredictedMotor.ServerFallbackTicks);

            var reconciles = FishNetPredictedMotor.ServerReconciles;
            j.Append(",\"reconcile\":{\"built\":").Append(reconciles)
                .Append(",\"meanB\":").Append(F(reconciles > 0 ? (float)((double)FishNetPredictedMotor.ServerReconcileBytes / reconciles) : 0f, "0.00"))
                .Append(",\"maxB\":").Append(FishNetPredictedMotor.ServerReconcileMaxBytes)
                .Append(",\"vaultBlocks\":").Append(FishNetPredictedMotor.ServerReconcileVaultBlocks)
                .Append(",\"weaponTimerBlocks\":").Append(FishNetPredictedMotor.ServerReconcileWeaponTimerBlocks)
                .Append(",\"dead\":").Append(FishNetPredictedMotor.ServerReconcilesDead).Append('}')
                .Append(",\"weapons\":{\"shots\":").Append(FishNetPredictedMotor.ServerShotsProduced)
                .Append(",\"swings\":").Append(FishNetPredictedMotor.ServerSwingsStarted)
                .Append(",\"inventoryMsgs\":").Append(FishNetPredictedMotor.ServerInventoryMessages).Append('}');
            if (_spawner != null)
            {
                // Dev weapon requests (bots' -botWeapon): honoured only with -allowDevLoadout; ignored ones only counted.
                var gate = _spawner.DevLoadout;
                j.Append(",\"devLoadout\":{\"allowed\":").Append(gate.Allowed ? "true" : "false")
                    .Append(",\"accepted\":").Append(gate.Accepted)
                    .Append(",\"ignored\":").Append(gate.Ignored).Append('}');
            }

            var hitValidation = NetServices.HitValidation;
            if (hitValidation != null)
            {
                var fire = hitValidation.Stats;
                j.Append(",\"fire\":{\"shots\":").Append(fire.Shots)
                    .Append(",\"rejected\":").Append(fire.Rejected)
                    .Append(",\"claimed\":").Append(fire.Claimed)
                    .Append(",\"clientHits\":").Append(fire.ClientHits)
                    .Append(",\"serverHits\":").Append(fire.ServerHits)
                    .Append(",\"confirmed\":").Append(fire.Confirmed)
                    .Append(",\"clientOnly\":").Append(fire.ClientOnly)
                    .Append(",\"serverOnly\":").Append(fire.ServerOnly)
                    .Append(",\"mismatched\":").Append(fire.Mismatched)
                    .Append(",\"blocked\":").Append(fire.Blocked)
                    .Append(",\"directionRejected\":").Append(fire.DirectionRejected)
                    .Append(",\"directionMissed\":").Append(fire.DirectionMissed)
                    .Append(",\"timedOut\":").Append(fire.TimedOut)
                    .Append(",\"inputTickRejected\":").Append(fire.InputTickRejected)
                    .Append(",\"buffered\":").Append(fire.Buffered)
                    .Append(",\"bufferedTicksMax\":").Append(fire.BufferedTicksMax)
                    .Append(",\"rewindUsMean\":").Append(F((float)fire.RewindMicrosecondsMean, "0.0"))
                    .Append(",\"rewindUsMax\":").Append(F((float)fire.RewindMicrosecondsMax, "0.0"))
                    .Append(",\"viewTimeSuspect\":").Append(fire.ViewTimeSuspect);
                ShotTimes.Rewind.TakeJson(j.Append(",\"rewindUs\":"), "0.0");
                ShotTimes.Arrival.TakeJson(j.Append(",\"arrivalUs\":"), "0.0");
                ShotTimes.Chord.TakeJson(j.Append(",\"chordUs\":"), "0.0");
                j
                    .Append(",\"outOfRange\":").Append(fire.OutOfRange)
                    .Append(",\"pellets\":").Append(fire.Pellets)
                    .Append(",\"pelletHits\":").Append(fire.PelletHits)
                    .Append(",\"sinkHits\":").Append(fire.SinkHits)
                    .Append(",\"projectiles\":{\"launched\":").Append(fire.ProjectilesLaunched)
                    .Append(",\"hits\":").Append(fire.ProjectileHits)
                    .Append(",\"levelHits\":").Append(fire.ProjectileLevelHits)
                    .Append(",\"expired\":").Append(fire.ProjectilesExpired)
                    .Append(",\"inFlight\":").Append(hitValidation.ProjectilesInFlight)
                    .Append(",\"chords\":").Append(fire.ProjectileChords)
                    .Append(",\"chordUsMean\":").Append(F((float)fire.ProjectileMicrosecondsMean, "0.0"))
                    .Append(",\"chordUsMax\":").Append(F((float)fire.ProjectileMicrosecondsMax, "0.0")).Append('}')
                    .Append(",\"melee\":{\"swings\":").Append(fire.MeleeSwings)
                    .Append(",\"sweeps\":").Append(fire.MeleeSweeps)
                    .Append(",\"hits\":").Append(fire.MeleeHits)
                    .Append(",\"sweepUsMean\":").Append(F((float)fire.MeleeMicrosecondsMean, "0.0"))
                    .Append(",\"sweepUsMax\":").Append(F((float)fire.MeleeMicrosecondsMax, "0.0")).Append('}')
                    .Append(",\"verdicts\":{");
                for (var v = 0; v < FireVerdictCounts.VerdictCount; v++)
                {
                    var verdict = (FireVerdict)v;
                    j.Append(v > 0 ? "," : string.Empty).Append('"').Append(FireVerdictCounts.Key(verdict)).Append("\":")
                        .Append(fire.Verdicts.Get(verdict));
                }

                j.Append("}}");
            }

            var damage = NetServices.Damage;
            if (damage != null)
            {
                var d = damage.Stats;
                j.Append(",\"damage\":{\"hits\":").Append(d.Hits)
                    .Append(",\"events\":").Append(d.Events)
                    .Append(",\"deaths\":").Append(d.Deaths)
                    .Append(",\"tradeDeaths\":").Append(d.TradeDeaths)
                    .Append(",\"hitsOnDead\":").Append(d.HitsOnDead)
                    .Append(",\"hitsOnUnknown\":").Append(d.HitsOnUnknown)
                    .Append(",\"zeroDamage\":").Append(d.ZeroDamage)
                    .Append(",\"refused\":").Append(d.Refused)
                    .Append(",\"overflow\":").Append(d.Overflow)
                    .Append(",\"hp\":").Append(F((float)(d.DamageCentiHp / 100d), "0.0"))
                    .Append(",\"batchMax\":").Append(d.BatchMax).Append('}');
            }

            CrowdServices.Server?.AppendJson(j.Append(",\"zombies\":"));
            FishNetInventory.AppendJson(j);
            AppendParts(j);
            return j.Append('}').ToString();
        }

        private static void AppendRates(StringBuilder j, in NetTrafficRates r) =>
            j.Append("{\"inBps\":").Append(F(r.BytesInPerSecond, "0"))
                .Append(",\"outBps\":").Append(F(r.BytesOutPerSecond, "0"))
                .Append(",\"inMsgPerS\":").Append(F(r.PacketsInPerSecond, "0.0"))
                .Append(",\"outMsgPerS\":").Append(F(r.PacketsOutPerSecond, "0.0")).Append('}');

        private static string F(float value, string format) => value.ToString(format, C);
        private static string Mb(long bytes) => (bytes / (1024d * 1024d)).ToString("0.0", C);
    }
}
