using System;
using System.Collections.Generic;
using System.Linq;
using Game.Admin;
using Game.Admin.Server;
using Game.Net;
using Game.Net.Combat;
using Game.SafeZone;
using Game.Social;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.Admin
{
    /// <summary>
    /// The three damage rules together: party, safe zone with its edge setting on, and god mode. Whatever order they were added
    /// in, a hit counts for every rule only when all of them let it through, so every order gives the same game.
    /// </summary>
    public sealed class DamageRuleOrderTests
    {
        private static readonly Guid Red = new Guid("11111111-0000-4000-8000-000000000000");
        private static readonly Guid Blue = new Guid("22222222-0000-4000-8000-000000000000");
        private static readonly Vector3 In = new Vector3(3f, 0f, 0f);
        private static readonly Vector3 Out = new Vector3(40f, 0f, 0f);
        private const float EdgeSeconds = 10f;

        /// <summary>All six orders of party (P), safe zone (S) and admin (A).</summary>
        private static readonly string[] Orders = { "PSA", "PAS", "SPA", "SAP", "APS", "ASP" };

        private const int Ann = 1, Bo = 2, Cy = 3; // client ids; the body of each has the id + 100

        private readonly Dictionary<int, Vector3> _places = new Dictionary<int, Vector3>();
        private readonly Dictionary<int, PlayerRole> _roles = new Dictionary<int, PlayerRole>();
        private readonly List<IDamageRule> _rules = new List<IDamageRule>();
        private PlayerDirectory _players;
        private IPartyServer _party;
        private AdminServer _admin;
        private AdminCrates _crates;
        private MapInfo _map;
        private double _now;
        private uint _tick;
        private ushort _number;

        [SetUp]
        public void SetUp()
        {
            _map = new GameObject("Map").AddComponent<MapInfo>();
            _map.Zones = new[] { new MapZone { Id = "safe", Radius = 10f, IsSafe = true } };
            MapInfo.Active = _map;
            _players = PlayerServices.Directory; // the safe zone's rule asks this one
            _players.Clear();
            (_now, _tick, _number) = (100d, 1000u, 0);
            _places.Clear();
            _roles.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var rule in _rules)
            {
                DamageRules.Remove(rule);
            }

            _rules.Clear();
            _party?.End();
            _admin?.End();
            _players.Clear();
            MapInfo.Active = null;
            Object.DestroyImmediate(_map.gameObject);
            Object.DestroyImmediate(_crates);
        }

        private void Start(string order)
        {
            _party = PartyServerFactory.Create();
            var zone = SafeZoneRuleFactory.Create((int id, out Vector3 feet) => _places.TryGetValue(id, out feet), () => _now, EdgeSeconds);
            Assert.That(_party != null && zone != null, "the editor has the server's parts");
            _crates = ScriptableObject.CreateInstance<AdminCrates>();
            _admin = new AdminServer();

            ComeIn(Ann, "Ann", PlayerRole.Admin, Guid.Empty);
            ComeIn(Bo, "Bo", PlayerRole.Player, Red);
            ComeIn(Cy, "Cy", PlayerRole.Player, Guid.Empty);
            _party.Begin(_players);
            _admin.Begin(new AdminWorld(), _players, _crates, () => new AdminApi());
            foreach (var letter in order)
            {
                IDamageRule rule = letter == 'P' ? _party : letter == 'S' ? zone : _admin;
                _rules.Add(rule);
                DamageRules.Add(rule);
            }

            Run(10);
        }

        private static Guid Id(string name, int kind) => new Guid(name.GetHashCode(), (short)kind, 0, new byte[8]);

        private void ComeIn(int client, string name, PlayerRole role, Guid party)
        {
            _roles[client] = role;
            _players.Join(client, new PlayerIdentity(Id(name, 1), Id(name, 2), name, new PlayerStanding { Role = role, Party = party }));
            _players.SetBody(client + 100, client);
            _places[client + 100] = Out;
        }

        private void Party(int client, Guid party)
        {
            _players.TryGetClient(client, out var player);
            _players.SetStanding(player.Character, new PlayerStanding { Role = _roles[client], Party = party });
            Run(1);
        }

        private void GodMode(bool on)
        {
            Run(10); // not too often
            _admin.Receive(Ann, new AdminRequest { Number = ++_number, Action = AdminAction.GodMode, On = on });
            Run(1);
        }

        private void Run(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                _tick++;
                _now += 1d / NetworkTimings.ServerTickRate;
                _party.Tick(_tick);
                _admin.Tick(_tick);
            }
        }

        private void Stand(int client, Vector3 feet) => _places[client + 100] = feet;

        /// <summary>A shot from where the attacker stands at the victim where it stands.</summary>
        private bool Hurts(int attacker, int victim) => DamageRules.Allows(new ShotHit
        {
            AttackerId = attacker + 100, AttackerClientId = attacker, VictimId = victim + 100, Region = HitboxRegion.Torso,
            Kind = ShotKind.Bullet, Origin = _places[attacker + 100] + Vector3.up * 1.6f, VictimFeet = _places[victim + 100],
        });

        // ------------------------------------------------------------------ the three cases of the inspection, and one more

        /// <summary>A shot the zone refused was no fight: joining the party afterwards gives the full protection.</summary>
        private bool[] AStrangerShootsIntoTheZone_ThenJoinsAndStepsOut()
        {
            Stand(Bo, In);
            var into = Hurts(Cy, Bo);
            Party(Cy, Red);
            Stand(Bo, Out);
            return new[] { into, Hurts(Cy, Bo), Hurts(Bo, Cy) };
        }

        /// <summary>
        /// A shot god mode refused was no fight either, and the shooter has hurt nobody: the zone still protects them.
        /// </summary>
        private bool[] AGodIsShot_ThenJoinsTheShootersParty()
        {
            GodMode(true);
            var atGod = Hurts(Cy, Ann);
            Party(Ann, Blue);
            Party(Cy, Blue);
            GodMode(false);
            var (cyAtAnn, annAtCy) = (Hurts(Cy, Ann), Hurts(Ann, Cy));
            Stand(Cy, In);
            return new[] { atGod, cyAtAnn, annAtCy, Hurts(Bo, Cy) };
        }

        /// <summary>A hit everybody let through is a fight for the party and starts the edge timer of the zone.</summary>
        private bool[] AHitEverybodyAllows_CountsForEveryRule()
        {
            var first = Hurts(Cy, Bo);
            Party(Cy, Red);
            var inTheFight = Hurts(Bo, Cy);
            Party(Cy, Guid.Empty);
            Stand(Cy, In);
            var atTheEdge = Hurts(Bo, Cy);
            _now += EdgeSeconds;
            return new[] { first, inTheFight, atTheEdge, Hurts(Bo, Cy) };
        }

        /// <summary>The 10 s after a split refused it: the shooter hurt nobody and keeps the zone's protection.</summary>
        private bool[] AHitThePartyRefusesAfterASplit_StartsNoEdgeTimer()
        {
            Party(Cy, Red);
            Party(Cy, Guid.Empty);
            var justSplit = Hurts(Cy, Bo);
            Stand(Cy, In);
            return new[] { justSplit, Hurts(Ann, Cy) };
        }

        private static readonly (string Name, bool[] Expected)[] Cases =
        {
            (nameof(AStrangerShootsIntoTheZone_ThenJoinsAndStepsOut), new[] { false, false, false }),
            (nameof(AGodIsShot_ThenJoinsTheShootersParty), new[] { false, false, false, false }),
            (nameof(AHitEverybodyAllows_CountsForEveryRule), new[] { true, true, true, false }),
            (nameof(AHitThePartyRefusesAfterASplit_StartsNoEdgeTimer), new[] { false, false }),
        };

        private bool[] Play(string name) => name switch
        {
            nameof(AStrangerShootsIntoTheZone_ThenJoinsAndStepsOut) => AStrangerShootsIntoTheZone_ThenJoinsAndStepsOut(),
            nameof(AGodIsShot_ThenJoinsTheShootersParty) => AGodIsShot_ThenJoinsTheShootersParty(),
            nameof(AHitEverybodyAllows_CountsForEveryRule) => AHitEverybodyAllows_CountsForEveryRule(),
            _ => AHitThePartyRefusesAfterASplit_StartsNoEdgeTimer(),
        };

        [Test]
        public void EveryOrder_GivesTheSameGame([ValueSource(nameof(Orders))] string order, [Values(0, 1, 2, 3)] int game)
        {
            Start(order);
            var (name, expected) = Cases[game];
            Assert.That(Play(name), Is.EqualTo(expected), $"{name} with the rules in the order {order}");
        }

        [Test]
        public void TheOrdersAreAllSix() => Assert.That(Orders.Distinct().Count(o => o.OrderBy(c => c).SequenceEqual("APS")), Is.EqualTo(6));
    }
}
