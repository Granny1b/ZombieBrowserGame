using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Contracts.Content;
using Game.DevTools.WeaponCreator;
using Game.Inventory.Editor;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>Publishing and getting back the weapon numbers in the editor (ADR 040).</summary>
    public sealed class PublishWindowTests
    {
        private const string Rifle = "weapon.ar_carbine";
        private const string Token = "a-token-only-for-this-test-0123456789";

        private WeaponCatalog _mine;

        /// <summary>A copy: a test must not change the owner's weapons.</summary>
        [SetUp]
        public void Begin() => _mine = PublishedCatalog.Copy(ItemContentGenerator.LoadItems().Weapons);

        [TearDown]
        public void End() => PublishedCatalog.Drop(_mine);

        private ContentSnapshotResponse Published(Action<WeaponCatalog> edit = null, long id = 7) => PublishedWeaponsTests.Changed(_mine, edit ?? (_ => { }), id);

        // ------------------------------------------------------------------ the list of differences

        [Test]
        public void NothingChanged_IsAnEmptyList() => Assert.That(ContentDifferences.Between(Published(), ContentDifferences.Mine(_mine)), Is.Empty);

        [Test]
        public void EveryFieldThatIsPublished_IsInTheList_InWords()
        {
            var unknown = new List<string>();
            foreach (var type in new[] { typeof(WeaponDefinitionDto), typeof(AmmoDefinitionDto), typeof(CombatRulesDto) })
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.Name != "id"))
                {
                    var (from, to) = (ContentDifferences.Mine(_mine), ContentDifferences.Mine(_mine));
                    object target = type == typeof(WeaponDefinitionDto) ? to.weapons[0] : type == typeof(AmmoDefinitionDto) ? to.ammo[0] : (object)to.rules;
                    field.SetValue(target, Other(field.GetValue(target), field.FieldType));
                    var found = ContentDifferences.Between(from, to);
                    if (found.Count != 1 || found[0].What == field.Name)
                    {
                        unknown.Add($"{type.Name}.{field.Name}: {string.Join("; ", found)}");
                    }
                }
            }

            Assert.That(unknown, Is.Empty);
        }

        private static object Other(object value, Type type) =>
            type == typeof(int) ? (int)value + 10
            : type == typeof(bool) ? !(bool)value
            : type == typeof(string) ? "other"
            : type == typeof(string[]) ? new[] { "other" }
            : type == typeof(int[]) ? new[] { 123 }
            : type == typeof(FalloffKeyDto[]) ? new[] { new FalloffKeyDto { distanceCm = 1, multiplierPermille = 1 } }
            : type == typeof(PelletOffsetDto[]) ? new[] { new PelletOffsetDto { xPermille = 1, yPermille = 1 } }
            : type == typeof(RecoilKickDto[]) ? (object)new[] { new RecoilKickDto { pitchMillideg = 1, yawMillideg = 1 } }
            : throw new NotSupportedException($"{type}: a new kind of field needs words in ContentDifferences");

        [Test]
        public void ANumber_IsSaidWithItsUnit()
        {
            _mine.FindWeapon(Rifle).ReloadTacticalMs = 2500;
            var published = Published(c => c.FindWeapon(Rifle).ReloadTacticalMs = 2100);
            var line = ContentDifferences.Between(published, ContentDifferences.Mine(_mine)).Single();
            Assert.That(line.ToString(), Is.EqualTo($"{_mine.FindWeapon(Rifle).DisplayName}: Reload 2.1 s -> 2.5 s"));
            Assert.That(line.Arrives, Is.EqualTo(ContentDifference.When.WithTheVersion));
        }

        [Test]
        public void WhatTheRunningGameRefuses_IsMarkedAsNeedingABuildFirst()
        {
            // The words in the window and the check in the game must say the same about every field of a weapon.
            var build = _mine.Weapons[0];
            foreach (var field in typeof(WeaponDefinitionDto).GetFields().Where(f => f.Name != "id"))
            {
                var (from, to) = (ContentDifferences.Mine(_mine), ContentDifferences.Mine(_mine));
                field.SetValue(to.weapons[0], Other(field.GetValue(to.weapons[0]), field.FieldType));
                var isRefused = PublishedCatalog.WhatNeedsABuild(build, to.weapons[0]).Any();
                var says = ContentDifferences.Between(from, to).Single().Arrives;
                Assert.That(says == ContentDifference.When.BuildFirst, Is.EqualTo(isRefused), field.Name);
            }
        }

        // ------------------------------------------------------------------ what stops a publish

        [Test]
        public void TheOwnersWeapons_CanBePublished() => Assert.That(ContentChange.WhyNotPublish(_mine, null), Is.Empty);

        [Test]
        public void ABrokenNumber_StopsIt_InPlainWords()
        {
            _mine.FindWeapon(Rifle).MagazineSize = 0;
            var why = ContentChange.WhyNotPublish(_mine, null);
            Assert.That(why, Is.Not.Empty);
            Assert.That(string.Join("\n", why), Does.Contain(_mine.FindWeapon(Rifle).DisplayName).And.Not.Contain("weapon.ar"));
        }

        [Test]
        public void AWeaponThatIsGoneOrMoved_StopsIt_ANewOneAtTheEndDoesNot()
        {
            var published = Published();
            _mine.Weapons = _mine.Weapons.Reverse().ToArray();
            Assert.That(string.Join("\n", ContentChange.WhyNotPublish(_mine, published)), Does.Contain("another order"));

            _mine.Weapons = _mine.Weapons.Reverse().ToArray();
            published.weapons = published.weapons.Append(new WeaponDefinitionDto { id = "weapon.gone" }).ToArray();
            Assert.That(string.Join("\n", ContentChange.WhyNotPublish(_mine, published)), Does.Contain("weapon.gone"));

            published.weapons = published.weapons.Take(3).ToArray();
            Assert.That(ContentChange.WhyNotPublish(_mine, published), Is.Empty);
        }

        [TestCase("http://localhost:8001", true)]
        [TestCase("http://127.0.0.1:8001", true)]
        [TestCase("https://example.org", true)]
        [TestCase("http://example.org:8000", false)]
        [TestCase("example.org", false)]
        [TestCase("", false)]
        public void ThePassword_NeverGoesOverAnOpenConnection(string address, bool isFine) =>
            Assert.That(PublishSettings.AddressProblem(address) == null, Is.EqualTo(isFine));

        [Test]
        public void AnEmailAddress_IsNoName()
        {
            Assert.That(PublishSettings.NameProblem("somebody@example.org"), Is.Not.Null);
            Assert.That(PublishSettings.NameProblem("owner"), Is.Null);
        }

        // ------------------------------------------------------------------ getting a version back

        [Test]
        public void Pull_PutsTheNumbersIn_AndUndoTakesThemOut()
        {
            var before = _mine.ComputeHash();
            var version = Published(c =>
            {
                c.FindWeapon(Rifle).MagazineSize++;
                c.FindWeapon(Rifle).DisplayName = "Other";
                c.Ammo[0].DamagePermille++;
                c.Rules.DeathScreenMs += 1000;
            });
            var name = _mine.FindWeapon(Rifle).DisplayName;

            Assert.That(ContentChange.Pull(_mine, version), Is.Empty);

            Assert.That(StableHash.Format(_mine.ComputeHash()), Is.EqualTo(version.version.contentHash));
            Assert.That(_mine.FindWeapon(Rifle).DisplayName, Is.EqualTo(name));
            Assert.That(_mine.PublishedVersion, Is.EqualTo(7));
            Undo.PerformUndo();
            Assert.That(_mine.ComputeHash(), Is.EqualTo(before));
        }

        [Test]
        public void PullOfAVersionWithAnUnknownWeapon_ChangesNothing()
        {
            var before = _mine.ComputeHash();
            var version = Published(c => c.FindWeapon(Rifle).MagazineSize++);
            version.weapons[0].id = "weapon.unknown";
            Assert.That(ContentChange.Pull(_mine, version), Is.Not.Empty);
            Assert.That(_mine.ComputeHash(), Is.EqualTo(before));
        }

        // ------------------------------------------------------------------ the calls

        private sealed class Handler : HttpMessageHandler
        {
            public HttpStatusCode Status = HttpStatusCode.OK;
            public string Body = "";
            public string Route, Sent, Bearer;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                (Route, Bearer) = (request.RequestUri.AbsolutePath, request.Headers.Authorization?.ToString());
                Sent = request.Content != null ? await request.Content.ReadAsStringAsync().ConfigureAwait(false) : null;
                return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
            }
        }

        private static T Wait<T>(Func<Task<T>> call) => Task.Run(call).GetAwaiter().GetResult();

        [Test]
        public void Publish_SendsEverything_WithThePasswordInTheHeaderOnly()
        {
            var handler = new Handler { Status = HttpStatusCode.Created, Body = "{\"version\":{\"id\":8,\"contentHash\":\"00000000\"}}" };
            using var api = new ContentPublisher("http://localhost:1", handler);
            var answer = Wait(() => api.Publish(WeaponContentMapper.ToPublishRequest(_mine, "why", "owner"), Token));

            Assert.That(answer.Value.version.id, Is.EqualTo(8));
            Assert.That(handler.Route, Is.EqualTo("/api/admin/content/weapons"));
            Assert.That(handler.Bearer, Is.EqualTo("Bearer " + Token));
            Assert.That(handler.Sent, Does.Not.Contain(Token));
            Assert.That(JsonUtility.FromJson<PublishContentRequest>(handler.Sent).weapons, Has.Length.EqualTo(_mine.Weapons.Length));
            Wait(() => api.Latest());
            Assert.That(handler.Bearer, Is.Null, "reading needs no password");
        }

        [TestCase(401, "{}", "password")]
        [TestCase(503, "{}", "switched off")]
        [TestCase(409, "{\"error\":\"x\",\"latestVersionId\":9}", "version 9")]
        [TestCase(404, "", "tunnel")]
        [TestCase(500, "<html>", "500")]
        public void WhatGoesWrong_IsSaidInPlainWords(int status, string body, string says)
        {
            using var api = new ContentPublisher("http://localhost:1", new Handler { Status = (HttpStatusCode)status, Body = body });
            var answer = Wait(() => api.Publish(WeaponContentMapper.ToPublishRequest(_mine, "why", "owner"), Token));
            Assert.That(answer.Value, Is.Null);
            Assert.That(answer.Problem, Does.Contain(says).And.Not.Contain(Token));
        }

        [Test]
        public void NothingPublishedYet_IsNotAMissingProxy()
        {
            using var api = new ContentPublisher("http://localhost:1", new Handler { Status = HttpStatusCode.NotFound, Body = "{\"error\":\"none\"}" });
            Assert.That(Wait(() => api.Latest()).IsNotThere, Is.True);
            using var proxy = new ContentPublisher("http://localhost:1", new Handler { Status = HttpStatusCode.NotFound });
            Assert.That(Wait(() => proxy.Latest()).IsNotThere, Is.False);
        }

        [Test]
        public void TheProjectRemembersTheVersion_WithoutAnEmailAddress()
        {
            ContentChange.Remember(_mine, new ContentVersionDto { id = 9, contentHash = StableHash.Format(_mine.ComputeHash()), publishedBy = "a@b.c", notes = "n" });
            Assert.That(_mine.PublishedVersion, Is.EqualTo(9));
            Assert.That(_mine.Manifest.PublishedBy, Is.Empty);
            _mine.FindWeapon(Rifle).MagazineSize++;
            Assert.That(_mine.PublishedVersion, Is.Zero, "changed since");
        }

        [Test]
        public void TheWindow_OpensWithoutAnAnswerFromAnywhere()
        {
            var window = ScriptableObject.CreateInstance<PublishWindow>();
            try
            {
                typeof(PublishWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(window.rootVisualElement.childCount, Is.GreaterThan(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }
    }
}
