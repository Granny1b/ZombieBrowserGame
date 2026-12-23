using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.UI;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Launch options, the texts a player reads, and the bodies of a clean clone.</summary>
    public sealed class ZombieClientTests
    {
        [Test]
        public void LaunchOptions_TheLastWins_AndNonsenseIsReported()
        {
            var warnings = new List<string>();
            var none = ZombieLaunchOptions.Parse(new[] { "game", "-batchmode" }, _ => null, warnings);
            Assert.That(none.Count, Is.EqualTo(0));
            Assert.That(ZombieLaunchOptions.Parse(new[] { "game" }, n => n == "GAMESERVER_ZOMBIES" ? "12" : null).Count, Is.EqualTo(12));
            var o = ZombieLaunchOptions.Parse(new[] { "-zombies", "5", "-zombieArea", "12.5", "-zombies", "30", "-zombieRespawn", "0" }, _ => "7", warnings);
            Assert.That((o.Count, o.AreaM, o.RefillPerS), Is.EqualTo((30, 12.5f, 0f)));
            Assert.That(warnings, Is.Empty);
            Assert.That(ZombieLaunchOptions.Parse(new[] { "-zombies", "-4" }, null, warnings).Count, Is.EqualTo(0));
            Assert.That(ZombieLaunchOptions.Parse(new[] { "-zombies", "99999" }, null, warnings).Count, Is.EqualTo(0));
            Assert.That(warnings.Count, Is.EqualTo(2));
        }

        [Test]
        public void LaunchOptions_HowFastDeadOnesAreReplaced()
        {
            float Rate(params string[] args) => ZombieLaunchOptions.Parse(args, null).RefillPerS;
            Assert.That(Rate(), Is.EqualTo(6f));
            Assert.That(Rate("-zombieRefill", "10"), Is.EqualTo(10f));
            Assert.That(Rate("-zombieRefill", "0"), Is.EqualTo(0f));
            Assert.That(Rate("-zombieRespawn", "2"), Is.EqualTo(0.5f));
            Assert.That(Rate("-zombieRespawn", "2", "-zombieRefill", "8"), Is.EqualTo(8f));
            Assert.That(Rate("-zombieRefill", "31"), Is.EqualTo(6f), "more than one per tick is refused");
        }

        [Test]
        public void TheRefill_IsEven_NeverMoreThanOnePerTick_AndKeepsNoStore([Values(0.5f, 6f, 10f, 30f)] float perSecond)
        {
            var refill = new ZombieRefill();
            int Added(int ticks, int alive)
            {
                var added = 0;
                for (var i = 0; i < ticks; i++) added += refill.Due(alive, 100, perSecond) ? 1 : 0;
                return added;
            }

            Assert.That(Added(600, 20), Is.EqualTo((int)(perSecond * 20f)));
            Assert.That(Added(600, 100), Is.EqualTo(0), "full");
            Assert.That(Added(600, 101), Is.EqualTo(0), "an admin put more there");
            Assert.That(Added(30, 99), Is.EqualTo((int)perSecond), "no burst after a quiet time");
        }

        [Test]
        public void LaunchOptions_HowManyAPlayerIsSent()
        {
            var warnings = new List<string>();
            Assert.That(ZombieLaunchOptions.Parse(new[] { "game" }, null, warnings).Rules, Is.EqualTo(ZombieCrowdRules.Default));
            Assert.That((ZombieCrowdRules.Default.MaxPerClient, ZombieCrowdRules.Default.MaxEntersPerUpdate), Is.EqualTo((40, 8)));
            var rules = ZombieLaunchOptions.Parse(new[] { "-zombiesPerClient", "60", "-zombieEntersPerUpdate", "12" }, null, warnings).Rules;
            Assert.That((rules.MaxPerClient, rules.MaxEntersPerUpdate), Is.EqualTo((60, 12)));
            Assert.That(warnings, Is.Empty);
            Assert.That(ZombieLaunchOptions.Parse(new[] { "-zombiesPerClient", "81" }, null, warnings).Rules.MaxPerClient, Is.EqualTo(40));
            Assert.That(warnings.Count, Is.EqualTo(1));
        }

        [Test]
        public void TheHud_NamesTheZombie()
        {
            var feed = new KillFeedLine { KillerClientId = KillFeed.ZombieClientId, VictimClientId = 3, WeaponIndex = -1 };
            Assert.That(HudText.KillFeedText(feed, 1, null), Is.EqualTo("Zombie killed Player 3"));
            Assert.That(HudText.KillFeedText(feed, 3, null), Is.EqualTo("Zombie killed You"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = KillFeed.ZombieClientId }), Does.StartWith("Killed by a zombie"));
            Assert.That(HudText.DeathLine(new LocalDeathInfo { KillerClientId = -1 }), Does.StartWith("You died"));
        }

        [Test]
        public void TheGreyBoxBody_ShowsWhatCanBeHit_AndIsReused()
        {
            var world = new ZombieTestWorld();
            var root = new GameObject("views").transform;
            try
            {
                var index = world.Spawn(new Vector3(0f, 0f, 5f));
                world.Step(3);
                world.Crowd.Advance(new ViewTime(world.Tick - 1, 0f));
                world.Crowd.TryGet(index, out var ghost);
                var view = new GreyBoxZombieView(root, null);
                view.Show(ghost);
                int Visible() => root.GetComponentsInChildren<MeshRenderer>().Length;
                Assert.That(Visible(), Is.EqualTo(ZombieAnatomy.Count));
                var top = root.GetComponentsInChildren<MeshRenderer>().Max(r => r.bounds.max.y);
                Assert.That(top, Is.InRange(1.5f, 2f));

                world.Hit(index, ZombiePart.ThighL, 60);
                world.Step(6);
                world.Crowd.Advance(new ViewTime(world.Tick - 1, 0f));
                view.Place(ghost, new ZombieDraw { Distance = 5f, FullMotion = true });
                Assert.That(Visible(), Is.EqualTo(ZombieAnatomy.Count - 3));
                Assert.That(root.GetComponentsInChildren<MeshRenderer>().Max(r => r.bounds.max.y), Is.LessThan(0.9f), "it crawls");
                view.Hide();
                Assert.That(Visible(), Is.EqualTo(0));
            }
            finally
            {
                Object.DestroyImmediate(root.gameObject);
                world.Dispose();
            }
        }

        [Test]
        public void ANewOne_AppearsOnlyWhereNobodySeesIt()
        {
            var place = new Vector3(5000f, 0f, 5000f); // away from what other tests left
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                wall.layer = Game.Net.GameLayers.Level;
                wall.transform.position = place + new Vector3(0f, 0f, 30f);
                wall.transform.localScale = new Vector3(10f, 6f, 1f);
                Physics.SyncTransforms();
                bool Seen(float x, float z) => ZombieSpawnRules.InView(place, place + new Vector3(x, 0f, z), Game.Net.GameLayers.LevelMask);
                Assert.That(Seen(0f, 60f), Is.False, "behind the wall");
                Assert.That(Seen(60f, 0f), Is.True);
                Assert.That(Seen(130f, 0f), Is.False, "no client is sent one that far away");
                wall.transform.localScale = new Vector3(10f, 2.4f, 1f); // up to 1.2 m
                Physics.SyncTransforms();
                Assert.That(Seen(0f, 60f), Is.True, "the head shows over it");
            }
            finally
            {
                Object.DestroyImmediate(wall);
            }
        }

        [Test]
        public void TheEarliestEnterTick_IsWhatAShotWithoutADrawnZombieMustStayBefore()
        {
            var world = new ZombieTestWorld();
            Assert.That(world.Crowd.EarliestEnterTick, Is.EqualTo(uint.MaxValue));
            world.Spawn(new Vector3(0f, 0f, 5f));
            world.Step();
            Assert.That(world.Crowd.EarliestEnterTick, Is.EqualTo(world.Tick));
            Assert.That(world.Server.CanHit(ZombieTestWorld.Client, CrowdIds.First, new ViewTime(world.Tick - 1, 0f)), Is.False);
            world.Dispose();
        }
    }
}
