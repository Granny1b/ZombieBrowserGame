using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Game.Core;
using Game.Net;
using Game.Player;
using Game.UI;
using Game.Weather;
using Game.Zombies;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Game.DevTools
{
    /// <summary>
    /// The common benchmark (ADR 027): <c>?bench=...</c> in the page address puts the camera at a fixed place, shows a fixed
    /// crowd there without a server, measures each case of the <see cref="BenchPlan"/> and writes one
    /// <c>[Bench] result {json}</c> line for it. <c>tools/bench/run.mjs</c> reads them; a person sees the table on the page.
    /// </summary>
    public sealed class Bench : MonoBehaviour
    {
        private const float EyeHeight = 2.2f;
        private const float LookDown = 5f;

        private readonly List<FrameSummary> _results = new List<FrameSummary>();
        private BenchCrowd _crowd;
        private Camera _camera;
        private BenchTable _table;

        /// <summary>What the page address asks for, or null.</summary>
        public static BenchPlan Requested { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Read()
        {
            Requested = null;
            if (FrameLog.Allowed)
            {
                Requested = BenchPlan.Parse(Application.absoluteURL, out var problem);
                if (problem != null) Debug.LogError($"[Bench] {problem}");
                if (Requested != null) GameSettings.UseUnsaved(new GameSettings { picture = (int)Requested.Picture });
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (Requested == null)
            {
                return;
            }

            // Before its Start: no connection, no menu, no crowd of the game's own.
            if (NetServices.Session is Component session)
            {
                session.gameObject.SetActive(false);
            }

            NetServices.Join = null;
            new GameObject(nameof(Bench)).AddComponent<Bench>();
        }

        private IEnumerator Start()
        {
            _camera = Camera.main;
            if (_camera == null || MapInfo.Active == null || MapInfo.Active.MapId != BenchPlan.Map || ZombieCatalog.Active == null)
            {
                Debug.LogError("[Bench] this build has no map with places for the benchmark; build it with -map aldervale");
                yield break;
            }

            if (_camera.TryGetComponent<ThirdPersonCameraRig>(out var rig)) rig.enabled = false;
            var panel = FindAnyObjectByType<NetConnectPanel>(); // it draws while nothing is connected
            if (panel != null) Destroy(panel.gameObject);
            Physics.simulationMode = SimulationMode.Script; // Unity's own steps: the game has none, FishNet does them
            Override(Requested);
            yield return null;
            Debug.Log($"[Bench] ready {Requested.Cases.Count} cases, {SystemInfo.graphicsDeviceName}, {Screen.width}x{Screen.height}, {Describe()}");
            foreach (var which in Requested.Cases)
            {
                Place(which);
                if (_crowd.Zombies != which.Zombies)
                {
                    // The map has changed there. Fewer zombies would look like a faster game.
                    Debug.LogError($"[Bench] {which.Name}: there is room for {_crowd.Zombies} zombies only; no number from this case");
                    continue;
                }

                yield return new WaitForSecondsRealtime(Requested.SettleSeconds);
                FrameLog.Take(which.Name); // forget what settling cost
                Debug.Log($"[Bench] measuring {which.Name}: {_crowd.Zombies} zombies");
                yield return new WaitForSecondsRealtime(Requested.Seconds);
                var result = FrameLog.Take(which.Name);
                _results.Add(result);
                Debug.Log($"[Bench] {which.Name}: {result}");
                Debug.Log($"[Bench] result {JsonUtility.ToJson(result)}");
                yield return new WaitForSecondsRealtime(1f); // the script takes its picture now
            }

            if (Requested.Physics) yield return MeasurePhysics();

            Debug.Log("[Bench] done");
            _table = gameObject.AddComponent<BenchTable>(); // only now: drawing it costs time
            _table.Results = _results;
        }

        /// <summary>
        /// What one physics step and one update of moved bodies cost on this map. A client does both 30 times a second and
        /// again for every step it repeats after a word from the server (finding webgl-7).
        /// </summary>
        private static IEnumerator MeasurePhysics()
        {
            const int rounds = 300;
            var bodies = new List<Transform>();
            for (var i = 0; i < 20; i++) // the other players' bodies, the only colliders that move on a client
            {
                var body = new GameObject("Bench body", typeof(CapsuleCollider)) { layer = GameLayers.Player };
                body.transform.position = Camera.main.transform.position + new Vector3(i % 5 * 2f, 0f, i / 5 * 2f);
                bodies.Add(body.transform);
            }

            var clock = new System.Diagnostics.Stopwatch();
            double sync = 0d, step = 0d;
            for (var i = 0; i < rounds; i++)
            {
                foreach (var body in bodies) body.position += new Vector3(i % 2 == 0 ? 0.1f : -0.1f, 0f, 0f);
                clock.Restart();
                Physics.SyncTransforms();
                sync += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                Physics.Simulate(1f / NetworkTimings.ServerTickRate);
                step += clock.Elapsed.TotalMilliseconds;
                if (i % 10 == 9) yield return null;
            }

            foreach (var body in bodies) Destroy(body.gameObject);
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "[Bench] physics: one step {0:F4} ms, one update of 20 moved bodies {1:F4} ms", step / rounds, sync / rounds));
        }

        private static string Describe()
        {
            var pipeline = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            return $"picture {GameSettings.Active.Picture}, pipeline {(pipeline != null ? pipeline.name : "none")}, scale {(pipeline != null ? pipeline.renderScale : 1f):0.##}, shadows to {(pipeline != null ? pipeline.shadowDistance : 0f):0} m, " +
                   $"detail bias {QualitySettings.lodBias:0.##}, weather {Requested.Weather ?? "clear"}, time {(Requested.Time.HasValue ? DayState.Words(Requested.Time.Value * 60d) : "the map's own")}, {(Debug.isDebugBuild ? "development" : "release")} build";
        }

        private static void Override(BenchPlan plan)
        {
            if (plan.Weather != null)
            {
                var catalog = WeatherCatalog.Load();
                var kind = catalog != null ? catalog.IndexOf(plan.Weather) : -1;
                if (kind < 0) Debug.LogError($"[Bench] there is no weather '{plan.Weather}'; it is clear");
                else ClientWeather.Local.Apply(WeatherState.AllClear.Next(0, (byte)kind, WeatherState.Whole, 0, true, new float[catalog.Kinds.Count]));
            }

            if (plan.Time.HasValue)
            {
                ClientDay.Local.Apply(DayState.None.MoveTo(0, plan.Time.Value * 60d, 0, runs: false, held: true));
            }

            if (plan.DetailBias.HasValue) QualitySettings.lodBias = plan.DetailBias.Value;
            if (plan.ShadowDistance.HasValue && QualitySettings.renderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                pipeline.shadowDistance = plan.ShadowDistance.Value;
            }
        }

        private void Place(in BenchCase which)
        {
            _crowd?.Dispose();
            // From the terrain up, not from the sky down: the mall has a roof.
            var at = new Vector3(which.X, 0f, which.Z);
            var terrain = Terrain.activeTerrain;
            if (terrain != null) at.y = terrain.transform.position.y + terrain.SampleHeight(at);
            var floor = Ground(at, 2f, 4f) ?? at;
            _camera.transform.SetPositionAndRotation(floor + Vector3.up * EyeHeight, Quaternion.Euler(LookDown, which.Yaw, 0f));
            _crowd = new BenchCrowd(ZombieCatalog.Active, floor, which.Yaw, which.Zombies, which.Players, place => Ground(place, 1.5f, 4f));
        }

        private void LateUpdate() => _crowd?.Step(Time.deltaTime);

        private void OnDestroy() => _crowd?.Dispose();

        private static Vector3? Ground(Vector3 at, float above, float reach) =>
            Physics.Raycast(at + Vector3.up * above, Vector3.down, out var hit, reach, GameLayers.LevelMask, QueryTriggerInteraction.Ignore)
                ? hit.point
                : (Vector3?)null;
    }

    /// <summary>The numbers on the page, for a person who measures a computer without the script.</summary>
    internal sealed class BenchTable : MonoBehaviour
    {
        public List<FrameSummary> Results;
        private GUIStyle _style;

        private void OnGUI()
        {
            _style ??= new GUIStyle(GUI.skin.label) { fontSize = 20, normal = { textColor = Color.white } };
            GUI.Box(new Rect(20f, 20f, 860f, 80f + 30f * Results.Count), GUIContent.none);
            GUI.Label(new Rect(40f, 28f, 820f, 30f), $"Work per frame in ms (16.7 = 60 pictures per second)   {SystemInfo.graphicsDeviceName}", _style);
            Row(58f, "place:zombies:players", "mean", "95%", "99%", "pictures/s", "draws");
            for (var i = 0; i < Results.Count; i++)
            {
                var r = Results[i];
                Row(88f + 30f * i, r.name, Number(r.busyMean), Number(r.busyP95), Number(r.busyP99), r.fps.ToString("0"), r.draws.ToString("0"));
            }
        }

        private static string Number(float ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

        private void Row(float y, params string[] cells)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                GUI.Label(new Rect(i == 0 ? 40f : 180f + 110f * i, y, i == 0 ? 240f : 110f, 30f), cells[i], _style);
            }
        }
    }
}
