using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Windows;
using Game.Windows.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Windows
{
    /// <summary>
    /// ADR 024 W5, W11 against real physics: an attack's air breaks the whole panes it crosses (both of two in a row), once;
    /// a melee sweep breaks with its radius; zombies hear it; the service alone switches the colliders; a broken window comes
    /// back after the repair time only while nobody is near (unless the test option says so); <c>-windows off</c> breaks
    /// nothing; the join hash follows the windows.
    /// </summary>
    public sealed class WindowServiceTests
    {
        private readonly List<GameObject> _objects = new List<GameObject>();
        private WindowCatalog _catalog;
        private double _now;
        private readonly List<(int Who, Vector3 Where, float Metres)> _noises = new List<(int, Vector3, float)>();

        [SetUp]
        public void SetUp()
        {
            _catalog = ScriptableObject.CreateInstance<WindowCatalog>();
            _catalog.Variants.Add(WindowVariant.ShopDouble01());
            _catalog.Rules = new WindowRules { RepairSeconds = 900f, KeepAwayM = 60f };
            _now = 100d;
            _noises.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects)
            {
                Object.DestroyImmediate(o);
            }

            _objects.Clear();
            Object.DestroyImmediate(_catalog);
        }

        /// <summary>A window whose glass spans x -2.36..-0.14, y 0.68..1.97 at the given z, facing along z.</summary>
        private BreakableWindow Window(int index, float z)
        {
            var go = new GameObject("w" + index);
            _objects.Add(go);
            go.transform.position = new Vector3(0f, 0f, z);
            var window = go.AddComponent<BreakableWindow>();
            (window.Index, window.Id, window.Variant) = (index, $"test.w{index:00}", "glass.shop_double_01");
            var pane = new GameObject("Pane") { layer = GameLayers.Glass };
            pane.transform.SetParent(go.transform, false);
            window.Pane = pane.AddComponent<BoxCollider>();
            var variant = _catalog.Variants[0];
            (window.Pane.center, window.Pane.size) = (variant.Pane.Center, variant.Pane.Size);
            return window;
        }

        private WindowService Service(BreakableWindow[] windows, WindowLaunchOptions options = default)
        {
            Physics.SyncTransforms();
            return new WindowService(windows, _catalog, options, () => _now, (who, where, metres) => _noises.Add((who, where, metres)));
        }

        private static ShotPass Shot(float distance, ShotKind kind = ShotKind.Bullet, float radius = 0f, float x = -1.25f) => new ShotPass
        {
            Origin = new Vector3(x, 1.3f, -5f), Direction = Vector3.forward, Distance = distance, Radius = radius, ShooterId = 42,
            ShooterClientId = 3, Kind = kind,
        };

        [Test]
        public void ABullet_BreaksBothPanesItCrosses_Once_AndZombiesHearIt()
        {
            var windows = new[] { Window(0, 0f), Window(1, 3f) };
            var service = Service(windows);
            var version = service.Version;

            service.OnPass(Shot(20f));
            Assert.That(service.Broken, Is.EqualTo(0b11UL));
            Assert.That(windows[0].Pane.enabled || windows[1].Pane.enabled, Is.False, "the service switched both colliders off");
            Assert.That(service.Version, Is.EqualTo(version + 2));
            Assert.That(_noises, Has.Count.EqualTo(2));
            Assert.That(_noises[0].Who, Is.EqualTo(42));
            Assert.That(_noises[0].Metres, Is.EqualTo(15f));
            Assert.That(_noises[0].Where.y, Is.EqualTo(0f).Within(1e-4f), "at the foot of the window");

            service.OnPass(Shot(20f));
            Assert.That(service.Version, Is.EqualTo(version + 2), "crossing a broken pane changes nothing");
            Assert.That(_noises, Has.Count.EqualTo(2));
        }

        [Test]
        public void AShotThatStopsShort_OrPassesBeside_BreaksNothing()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows);
            service.OnPass(Shot(4.9f)); // stopped before the glass (a wall, a player)
            service.OnPass(Shot(20f, x: 1f)); // beside the window
            Assert.That(service.Broken, Is.Zero);
            Assert.That(windows[0].Pane.enabled, Is.True);
        }

        [Test]
        public void AMeleeSweep_BreaksWithItsRadius()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows);
            // The look passes 0.2 m beside the glass's edge (x = -0.14): a ray misses, the axe's 0.3 m sweep does not.
            service.OnPass(Shot(6f, ShotKind.Melee, 0f, 0.06f));
            Assert.That(service.Broken, Is.Zero);
            service.OnPass(Shot(6f, ShotKind.Melee, 0.3f, 0.06f));
            Assert.That(service.Broken, Is.EqualTo(1UL));
        }

        [Test]
        public void WindowsOff_NothingBreaks()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows, new WindowLaunchOptions { Off = true });
            service.OnPass(Shot(20f));
            Assert.That(service.Broken, Is.Zero);
            Assert.That(windows[0].Pane.enabled, Is.True);
        }

        [Test]
        public void Repair_AfterTheTime_OnlyWhileNobodyIsNear()
        {
            var windows = new[] { Window(0, 0f), Window(1, 30f) };
            var service = Service(windows);
            service.OnPass(Shot(6f));
            Assert.That(service.Broken, Is.EqualTo(1UL));

            var near = new List<Vector3> { new Vector3(10f, 0f, 40f) }; // 41 m from window 0
            var far = new List<Vector3> { new Vector3(100f, 0f, 0f) };
            _now += 899d;
            Tick(service, far, 4);
            Assert.That(service.Broken, Is.EqualTo(1UL), "not before the repair time");

            _now += 2d;
            Tick(service, near, 4);
            Assert.That(service.Broken, Is.EqualTo(1UL), "not while somebody is within 60 m");

            Tick(service, far, 4);
            Assert.That(service.Broken, Is.Zero);
            Assert.That(windows[0].Pane.enabled, Is.True);
        }

        [Test]
        public void TestRepairOption_RepairsWithPlayersNear()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows, new WindowLaunchOptions { RepairSeconds = 5f });
            service.OnPass(Shot(6f));
            _now += 5.5d;
            Tick(service, new List<Vector3> { Vector3.zero }, 2);
            Assert.That(service.Broken, Is.Zero);
        }

        [Test]
        public void End_MakesEveryPaneWholeAgain()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows);
            service.OnPass(Shot(6f));
            service.End();
            Assert.That(windows[0].Pane.enabled, Is.True);
            Assert.That(service.Broken, Is.Zero);
        }

        [Test]
        public void Stats_CountBreaksByKind_RepairsAndPasses()
        {
            var windows = new[] { Window(0, 0f) };
            var service = Service(windows);
            service.OnPass(Shot(6f, ShotKind.Pellets));
            service.OnPass(Shot(6f, ShotKind.Pellets));
            var json = new System.Text.StringBuilder();
            service.AppendJson(json);
            Assert.That(json.ToString(), Does.Contain("\"broken\":1").And.Contain("\"pellets\":1").And.Contain("\"passes\":2"));
        }

        [Test]
        public void TheClient_AtShutdown_SkipsPanesThatAreGone()
        {
            var windows = new[] { Window(0, 0f), Window(1, 3f) };
            var client = new WindowClient(windows, null);
            client.Apply(2, 0b11UL, 0UL);
            Object.DestroyImmediate(windows[0].Pane);
            Assert.That(() => client.Reset(), Throws.Nothing);
            Assert.That(windows[1].Pane.enabled, Is.True);
        }

        [Test]
        public void TheClient_FollowsTheServersWord_ButNotWhileAServerRunsHere()
        {
            var windows = new[] { Window(0, 0f), Window(1, 3f) };
            var client = new WindowClient(windows, null);
            Assert.That(client.Apply(2, 0b10UL, 0b10UL), Is.True);
            Assert.That(windows[0].Pane.enabled, Is.True);
            Assert.That(windows[1].Pane.enabled, Is.False, "a pure client: loot reach must agree with the server");
            Assert.That(client.Apply(3, 0, 0), Is.False, "another map");

            client.Reset();
            Assert.That(windows[1].Pane.enabled, Is.True);

            var service = Service(windows);
            client.OwnsColliders = false; // a host: the service switches them
            service.OnPass(Shot(20f));
            client.Apply(2, 0, 0); // an old message must not undo the server
            Assert.That(windows[0].Pane.enabled || windows[1].Pane.enabled, Is.False);
        }

        [Test]
        public void TheJoinHash_FollowsTheWindows()
        {
            var windows = new[] { Window(0, 0f), Window(1, 3f) };
            var hash = WindowSet.Hash(windows, _catalog);
            Assert.That(WindowSet.Hash(windows, _catalog), Is.EqualTo(hash));
            windows[1].transform.position += new Vector3(0.01f, 0f, 0f);
            Assert.That(WindowSet.Hash(windows, _catalog), Is.Not.EqualTo(hash), "moved 1 cm");
            windows[1].transform.position -= new Vector3(0.01f, 0f, 0f);
            _catalog.Variants[0].Pane.Size.y += 0.01f;
            Assert.That(WindowSet.Hash(windows, _catalog), Is.Not.EqualTo(hash), "another glass");
        }

        private static void Tick(WindowService service, List<Vector3> players, int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                service.Tick((uint)i, players);
            }
        }
    }
}
