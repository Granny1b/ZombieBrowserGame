using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Admin;
using Game.Admin.UI;
using Game.Core;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Net;
using Game.Player;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UI;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace Game.Tests.Admin
{
    /// <summary>
    /// ADR 045 on the screen: the pages Weapons, World and Server, the list of what somebody carries, and the strip with the
    /// news. What the server makes of the requests is in <see cref="AdminWeaponsTests"/>.
    /// </summary>
    public sealed class AdminPagesTests
    {
        private const string Rifle = "weapon.ar_carbine", Axe = "weapon.melee_fireaxe";

        private sealed class Link : IAdminLink
        {
            public readonly List<AdminRequest> Sent = new List<AdminRequest>();

            public AdminRequest Last => Sent[Sent.Count - 1];

            public void Send(in AdminRequest request) => Sent.Add(request);
        }

        private sealed class Setting : IWorldSetting
        {
            public WorldSettingId Id { get; set; }
            public string Name => "Weather profile";
            public IReadOnlyList<string> Choices { get; } = new[] { "Clear", "Mist" };
            public int Current => 0;
            public IReadOnlyList<(string Name, byte Value)> Extras { get; } = new[] { ("100 %", (byte)100), ("75 %", (byte)75) };
            public bool TakesTime => true;
            public string Now => "Now: changing to Mist at 100 %, there in 600 s.";
            public string Decides => "It is held until you let the server decide.";
            public string Note => "Only the look changes: zombies see and hear as always.";
        }

        private WeaponCatalog _build, _activeBefore;
        private GameObject _hud;
        private Link _link;
        private AdminPanel _panel;
        private NewsHud _news;
        private RectTransform _over;
        private float _time;

        [SetUp]
        public void SetUp()
        {
            _activeBefore = WeaponCatalog.Active;
            _build = PublishedCatalog.Copy(ItemContentGenerator.LoadItems().Weapons);
            foreach (var weapon in _build.Weapons.Where(w => StarterWeaponsGenerator.WeaponIds.Contains(w.Id)))
            {
                StarterWeaponsGenerator.FillWeapon(weapon, weapon.Id); // the owner's own numbers may be anything
            }

            RunningWeapons.Begin(_build, ItemContent.ProblemsWith);
            AdminPanel.Draft.Clear();
            _time = 0f; // an answer is waited for by the real clock
            GameScreens.Close(GameScreens.Current, false);
            _hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            _hud.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace; // else Unity gives it the size of a window
            ((RectTransform)_hud.transform).sizeDelta = new Vector2(1920f, 1080f); // the HUD is always 1080 units high
            _link = new Link();
            ClientAdmin.Local.Link = _link;
            ClientAdmin.Local.Clear();
            ClientNews.Local.Clear();
            ClientPlayers.Apply(new List<RosterEntry> { new RosterEntry { ClientId = 1, Name = "Anna", Flags = RosterFlags.Admin } });
            MakePanel();
        }

        private void MakePanel()
        {
            _over = Layer("Over");
            var context = new HudContext { Under = Layer("Under"), Over = _over, Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), Icon = Icon };
            _panel = new AdminPanel(ClientAdmin.Local);
            _panel.Build(context);
            _news = new NewsHud(ClientNews.Local);
            _news.Build(context);
        }

        /// <summary>The picture on this PC, as the HUD finds it; a clean checkout has none.</summary>
        private static Sprite Icon(string id)
        {
            var entry = AssetRegistry.Resolve(id, null, AssetRegistry.LocalOverride);
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<Image>(out var image) ? image.sprite : null;
        }

        [TearDown]
        public void TearDown()
        {
            _panel.Dispose();
            ClientPlayers.Clear();
            ClientNews.Local.Clear();
            ClientAdmin.Local.Link = null;
            ClientAdmin.Local.Clear();
            AdminPanel.Draft.Clear();
            Object.DestroyImmediate(_hud);
            PlayerInputSampler.CloseScreens();
            var used = WeaponCatalog.Active;
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_activeBefore);
            _ = ItemContent.Active; // lets go of these numbers while they exist: once destroyed they look like "none", and the next test would get them
            if (used != null && used != _build)
            {
                PublishedCatalog.Drop(used);
            }

            PublishedCatalog.Drop(_build);
        }

        private RectTransform Layer(string name)
        {
            var layer = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            layer.SetParent(_hud.transform, false);
            HudBuilder.Stretch(layer, 0f);
            return layer;
        }

        // ------------------------------------------------------------------ helpers

        private void Frame(float seconds = 0.5f)
        {
            var frame = new HudFrame(null, null, true, true, Time.unscaledTime + (_time += seconds));
            _panel.Update(frame);
            _news.Update(frame);
        }

        private Transform Page(string name) => _over.GetComponentsInChildren<Transform>(true).First(t => t.name == name);

        /// <summary>The first one with this text that a mouse could reach.</summary>
        private Button ButtonOf(string text, Transform on = null) => (on != null ? on : _over).GetComponentsInChildren<Button>()
            .FirstOrDefault(b => b.GetComponentInChildren<Text>().text == text) ?? throw new AssertionException($"there is no button \"{text}\"");

        private void Press(string text)
        {
            var button = ButtonOf(text);
            Assert.That(button.interactable, text);
            button.onClick.Invoke();
            Frame();
        }

        private string Shown(string on = null) =>
            string.Join("\n", (on != null ? Page(on) : _over).GetComponentsInChildren<Text>().Select(t => t.text));

        private static int Index(string id) => Array.FindIndex(WeaponCatalog.Active.Weapons, w => w.Id == id);

        private static WeaponDefinition Weapon(string id) => WeaponCatalog.Active.Weapons[Index(id)];

        private static WeaponNumber Number(byte key) => WeaponTuning.Find(key);

        private Transform Line(byte key, string weapon) => Page("Numbers").Cast<Transform>()
            .First(t => t.gameObject.activeSelf && t.name == "Number" && t.GetComponentInChildren<Text>().text == Number(key).NameOn(Weapon(weapon)));

        private void Tell(Action<AdminMessage> fill, AdminAnswer answer = AdminAnswer.Done)
        {
            var message = new AdminMessage();
            message.Answers.Add((_link.Last.Number, answer));
            fill(message);
            ClientAdmin.Local.Apply(message);
            Frame();
        }

        private void TellVersions(long running, long asked, long newest, AdminAnswer answer = AdminAnswer.Done) => Tell(message =>
        {
            (message.HasVersions, message.Running, message.Asked, message.Newest) = (true, running, asked, newest);
            for (var id = newest; id > 0 && id > newest - AdminLimits.Versions; id--)
            {
                message.Versions.Add(new AdminVersion { Id = id, PublishedAt = 1798100000 + id * 3600 });
            }
        }, answer);

        /// <summary>The page Weapons of a server that can take new numbers. This test plays the build's: version 0.</summary>
        private void OpenWeapons(string weapon = Rifle)
        {
            if (!_panel.IsOpen)
            {
                _panel.Open();
                Frame();
            }

            Press("Weapons");
            Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.Versions));
            TellVersions(0, WeaponVersionLoader.Latest, 0);
            Press(WeaponWords.Name(Weapon(weapon)));
        }

        // ------------------------------------------------------------------ weapons

        [Test]
        public void ANumber_IsChanged_Published_AndAskedOnceMore()
        {
            OpenWeapons();
            var damage = Weapon(Rifle).DamageCentiHp;
            var line = Line(WeaponTuning.Damage, Rifle);
            Assert.That(ButtonOf("Use these numbers").interactable, Is.False, "nothing is changed");
            ButtonOf("+", line).onClick.Invoke();
            Frame();
            Frame(); // the slow part comes after a pause
            var field = line.GetComponentInChildren<UiTextField>();
            var number = Number(WeaponTuning.Damage);
            Assert.That(field.text, Is.EqualTo(number.Bare(damage + number.Step)));
            Assert.That(Shown("Numbers"), Does.Contain("now " + number.Bare(damage)).And.Contain("With your changes: ").And.Contain("1 change on 1 weapon"));

            field.onEndEdit.Invoke("nonsense");
            Frame();
            Assert.That(field.text, Is.EqualTo(number.Bare(damage + number.Step)));
            field.onEndEdit.Invoke("30,5");
            Frame();
            Assert.That(field.text, Is.EqualTo("30.5"));

            Press(WeaponWords.Name(Weapon(Axe)));
            ButtonOf("-", Line(WeaponTuning.Rate, Axe)).onClick.Invoke();
            Frame();
            Assert.That(Shown(), Does.Contain("2 changes on 2 weapons"));

            var sent = _link.Sent.Count;
            Press("Use these numbers");
            Assert.That(_link.Sent.Count, Is.EqualTo(sent), "one more question");
            Assert.That(Shown("Question"), Does.Contain(AdminWords.RestartMeans).And.Contain($"from {number.Bare(damage)} to 30.5"));
            Press("No, leave it");
            Assert.That(_link.Sent.Count, Is.EqualTo(sent));
            Press("restart after 10 s");
            Press("Use these numbers");
            Press("Yes, use them and restart");
            var request = _link.Last;
            Assert.That((request.Action, request.Seconds, request.Seen), Is.EqualTo((AdminAction.Publish, (byte)30, 0L)));
            Assert.That(request.Changes.Select(c => (c.Weapon, c.Number)), Is.EqualTo(new[] { (Index(Rifle), WeaponTuning.Damage), (Index(Axe), WeaponTuning.Rate) }));
            Assert.That(request.Changes[0].Value, Is.EqualTo(3050));
            Assert.That(Weapon(Rifle).DamageCentiHp, Is.EqualTo(damage), "the game still plays the old ones");
            Assert.That(ButtonOf("Use these numbers").interactable, Is.False, "not twice");

            Tell(message =>
            {
                (message.HasReport, message.ReportOf) = (true, request.Number);
                message.Problems.Add("Carbine: it kills <b>too</b> fast.");
            }, AdminAnswer.BadNumbers);
            Assert.That(Shown("Weapons page"), Does.Contain("Carbine: it kills <b>too</b> fast."));
            Assert.That(AdminPanel.Draft.Changes.Count, Is.EqualTo(2), "to put it right");
            Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.Versions), "it looks again");

            TellVersions(0, WeaponVersionLoader.Latest, 0);
            Press("Use these numbers");
            Press("Yes, use them and restart");
            request = _link.Last;
            Tell(message => (message.HasReport, message.ReportOf, message.Published) = (true, request.Number, 13));
            Assert.That(AdminPanel.Draft.Changes, Is.Empty);
            Assert.That(Shown("Weapons page"), Does.Contain("Version 13 is saved."));
        }

        [Test]
        public void AConnectionLostWhilePublishing_DoesNotLockThePage()
        {
            OpenWeapons();
            ButtonOf("+", Line(WeaponTuning.Damage, Rifle)).onClick.Invoke();
            Frame();
            Press("Use these numbers");
            Press("Yes, use them and restart");
            ClientPlayers.Clear();
            Frame();
            ClientPlayers.Apply(new List<RosterEntry> { new RosterEntry { ClientId = 2, Name = "Anna", Flags = RosterFlags.Admin } });
            Frame();
            OpenWeapons();
            Assert.That(Shown("Weapons page"), Does.Contain("It may have worked all the same"));
            Assert.That(ButtonOf("Use these numbers").interactable);
        }

        [Test]
        public void WhatWasSaidAboutARestart_GoesWithIt()
        {
            OpenWeapons();
            ButtonOf("+", Line(WeaponTuning.Damage, Rifle)).onClick.Invoke();
            Frame();
            Press("Use these numbers");
            Press("Yes, use them and restart");
            var request = _link.Last;
            Tell(message => (message.HasReport, message.ReportOf, message.Published) = (true, request.Number, 13));
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.RestartForWeapons, Seconds = 60 }, Time.unscaledTime + _time);
            Frame();
            Assert.That(Shown("Weapons page"), Does.Contain("Version 13 is saved."));
            ClientNews.Local.Clear();
            Frame();
            Assert.That(Shown("Weapons page"), Does.Not.Contain("Version 13 is saved."));
        }

        /// <summary>What the page shows is what is sent: one number can push another one that was changed before.</summary>
        [Test]
        public void ANumberPushedByAnother_IsSentAsItIsShown()
        {
            OpenWeapons();
            var (full, lowest) = (Number(WeaponTuning.FullDamageTo), Number(WeaponTuning.FarFrom));
            Line(WeaponTuning.FarFrom, Rifle).GetComponentInChildren<UiTextField>().onEndEdit.Invoke(lowest.Bare(lowest.Get(Weapon(Rifle)) + lowest.Step));
            Frame();
            Line(WeaponTuning.FullDamageTo, Rifle).GetComponentInChildren<UiTextField>().onEndEdit.Invoke(full.Bare(lowest.Get(Weapon(Rifle)) + 20 * full.Step));
            Frame();
            ButtonOf("-", Line(WeaponTuning.FarFrom, Rifle)).onClick.Invoke();
            Frame();
            foreach (var change in AdminPanel.Draft.Changes)
            {
                var number = WeaponTuning.Find(change.Number);
                Assert.That(change.Value, Is.EqualTo(WeaponTuning.Value(Index(Rifle), AdminPanel.Draft.Changes, number)), number.Name);
                Assert.That(Line(change.Number, Rifle).GetComponentInChildren<UiTextField>().text, Is.EqualTo(number.Bare(change.Value)), number.Name);
            }
        }

        [Test]
        public void ADoubleClick_IsNoYes()
        {
            OpenWeapons();
            ButtonOf("+", Line(WeaponTuning.Damage, Rifle)).onClick.Invoke();
            Frame();
            ButtonOf("Use these numbers").onClick.Invoke();
            var sent = _link.Sent.Count;
            ButtonOf("Yes, use them and restart").onClick.Invoke();
            Assert.That(_link.Sent.Count, Is.EqualTo(sent));
        }

        [Test]
        public void WhatIsNotSent_OutlivesThePanel_AndANewHud()
        {
            OpenWeapons();
            ButtonOf("+", Line(WeaponTuning.Magazine, Rifle)).onClick.Invoke();
            Frame();
            GameScreens.Close(_panel, false); // as the HUD does when the admin dies
            OpenWeapons();
            Assert.That(Shown("Numbers"), Does.Contain("1 change on 1 weapon"));

            _panel.Dispose();
            MakePanel();
            OpenWeapons();
            Assert.That(Shown("Numbers"), Does.Contain("1 change on 1 weapon"));
            Press("Back to the running numbers");
            Assert.That(AdminPanel.Draft.Changes, Is.Empty);
            Assert.That(ButtonOf("Forget all changes").interactable, Is.False);
        }

        [Test]
        public void ANumberBackToTheRunningOne_IsNoChange_AndTheLimitsHold()
        {
            OpenWeapons();
            var line = Line(WeaponTuning.Damage, Rifle);
            ButtonOf("+", line).onClick.Invoke();
            ButtonOf("-", line).onClick.Invoke();
            Assert.That(AdminPanel.Draft.Changes, Is.Empty);
            line.GetComponentInChildren<UiTextField>().onEndEdit.Invoke("999999");
            Frame();
            Frame();
            Assert.That(AdminPanel.Draft.Changes.Single().Value, Is.EqualTo(Number(WeaponTuning.Damage).Max));
            Assert.That(Shown("Numbers"), Does.Contain("This does not work: with the other numbers of this weapon it can be "));
        }

        [Test]
        public void WhenTheServerPlaysNewNumbers_WhatIsTheSameNow_IsNoChange()
        {
            OpenWeapons();
            var number = Number(WeaponTuning.Damage);
            AdminPanel.Draft.Set(Index(Rifle), number, Weapon(Rifle).DamageCentiHp + 100);
            AdminPanel.Draft.Set(Index(Axe), number, Weapon(Axe).DamageCentiHp + 100);
            var next = PublishedCatalog.Copy(_build);
            next.FindWeapon(Rifle).DamageCentiHp += 100;
            WeaponCatalog.SetActive(next);
            Frame();
            Assert.That(AdminPanel.Draft.Changes.Select(c => c.Weapon), Is.EqualTo(new[] { Index(Axe) }));
        }

        /// <summary>D2: said before anybody types.</summary>
        [Test]
        public void AServerThatCannotTakeNewNumbers_SaysSo_AndWhy()
        {
            OpenWeapons();
            ButtonOf("+", Line(WeaponTuning.Damage, Rifle)).onClick.Invoke();
            Frame();
            Assert.That(ButtonOf("Use these numbers").interactable);

            Press("Weapons");
            Assert.That(Shown("Weapons page"), Does.Contain("New numbers").Or.Contain("plays"), "it asks again");
            TellVersions(12, 12, 14);
            Assert.That(Shown("Weapons page"), Does.Contain(AdminWords.Of(AdminAnswer.NotLatest)));
            Assert.That(ButtonOf("Use these numbers").interactable, Is.False);
            Assert.That(Line(WeaponTuning.Damage, Rifle).GetComponentInChildren<UiTextField>().interactable, Is.False);

            Press("Weapons");
            TellVersions(0, 0, -1, AdminAnswer.NoAccounts);
            Assert.That(Shown("Weapons page"), Does.Contain(AdminWords.Of(AdminAnswer.NoAccounts)));

            Press("Weapons");
            TellVersions(12, WeaponVersionLoader.Latest, 14);
            Assert.That(Shown("Weapons page"), Does.Contain("Start it again first"));
            Assert.That(ButtonOf("Use these numbers").interactable, Is.False);
            Press("Go to the restart");
            Assert.That(Shown(), Does.Contain("Restart the server"));

            Press("Weapons");
            TellVersions(14, WeaponVersionLoader.Latest, 14);
            Assert.That(ButtonOf("Use these numbers").interactable);
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Restart, Seconds = 60 }, Time.unscaledTime + _time);
            Frame();
            Assert.That(ButtonOf("Use these numbers").interactable, Is.False, "a restart is planned");
        }

        [Test]
        public void AnOlderVersion_CanComeBack()
        {
            OpenWeapons();
            Press("Weapons");
            TellVersions(14, WeaponVersionLoader.Latest, 14);
            Press("Older versions");
            Assert.That(ButtonOf("Go back to version 14").interactable, Is.False, "it plays now");
            Assert.That(Shown("Versions"), Does.Contain("Version 5").And.Not.Contain("Version 4\n"), "the newest ten");
            Press("Go back to version 9");
            Assert.That(Shown("Question"), Does.Contain(AdminWords.RestartMeans));
            Press("Yes, go back and restart");
            Assert.That((_link.Last.Action, _link.Last.Version, _link.Last.Seconds), Is.EqualTo((AdminAction.BackTo, 9L, (byte)10)));
            Press("Back to the numbers");
            Assert.That(Shown("Weapons page"), Does.Contain("Use these numbers"));
        }

        [Test]
        public void EveryNumberOfEveryWeapon_HasALine() =>
            Assert.That(WeaponCatalog.Active.Weapons.Max(w => WeaponTuning.On(w).Count), Is.LessThanOrEqualTo(2 * AdminPanel.NumbersPerColumn));

        // ------------------------------------------------------------------ world, server, bag

        [Test]
        public void ACrateWithAnyThing_IsFoundByName_AndTheAmountHasLimits()
        {
            _panel.Open();
            Frame();
            Press("Things");
            Assert.That(ButtonOf("Drop this crate").interactable, Is.False, "nothing is chosen");
            var content = ItemContent.Active;
            var item = content.Catalog.IndexOf("ammo.9mm");
            var (name, stack) = (content.NameOf(item), content.Catalog[item].MaxStack);
            var search = Page("Search").GetComponent<UiTextField>();
            search.text = "no such thing";
            Assert.That(Shown("Things page"), Does.Contain("Nothing has such a name."));
            search.text = "  " + name.Substring(1).ToUpperInvariant();
            Press(name);
            Press("Drop this crate");
            Assert.That((_link.Last.Action, _link.Last.Item, _link.Last.Amount), Is.EqualTo((AdminAction.ItemCrate, (ushort)item, (ushort)stack)));

            var amount = Page("Amount");
            ButtonOf("+", amount).onClick.Invoke();
            Press("Drop this crate");
            Assert.That(_link.Last.Amount, Is.EqualTo(2 * stack));
            amount.GetComponentInChildren<UiTextField>().onEndEdit.Invoke("99999");
            Press("Drop this crate");
            Assert.That(_link.Last.Amount, Is.EqualTo(AdminLimits.CrateStacks * stack));
            amount.GetComponentInChildren<UiTextField>().onEndEdit.Invoke("-5");
            Press("Drop this crate");
            Assert.That(_link.Last.Amount, Is.EqualTo(1));

            Press("within 25 m");
            Press("Remove the zombies near me");
            Assert.That((_link.Last.Action, _link.Last.Metres), Is.EqualTo((AdminAction.RemoveZombies, (byte)50)));
        }

        [Test]
        public void ThePageServer_WritesToEverybody_AndStartsAgain()
        {
            _panel.Open();
            Frame();
            Press("Server");
            var field = Page("Message").GetComponent<UiTextField>();
            var sent = _link.Sent.Count;
            Press("Send to everybody");
            Assert.That(_link.Sent.Count, Is.EqualTo(sent), "nothing to say");
            field.text = "Hello <b>all</b>";
            Press("Send to everybody");
            Assert.That((_link.Last.Action, _link.Last.Text), Is.EqualTo((AdminAction.Say, "Hello <b>all</b>")));
            Tell(_ => { }, AdminAnswer.TooMany);
            Assert.That(field.text, Is.Not.Empty, "it was not sent");
            Press("Send to everybody");
            Tell(_ => { });
            Assert.That(field.text, Is.Empty);

            Assert.That(ButtonOf("Stop the countdown").interactable, Is.False);
            Press("in 10 seconds");
            Press("in 30 seconds");
            Press("Restart the server");
            Assert.That(Shown("Question"), Does.Contain("60 seconds").And.Contain(AdminWords.RestartMeans));
            Press("Yes, restart it");
            Assert.That((_link.Last.Action, _link.Last.Seconds), Is.EqualTo((AdminAction.Restart, (byte)60)));
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Restart, Seconds = 60 }, Time.unscaledTime + _time);
            Frame(9.5f);
            Assert.That(Shown("Server page"), Does.Match("The server starts again in 5[01] s\\."));
            Assert.That(ButtonOf("Restart the server").interactable, Is.False);
            Press("Stop the countdown");
            Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.StopRestart));
        }

        private static AdminBan Ban(int n, bool isMute = false, string names = "Bob, Bobby") => new AdminBan
        {
            Account = new Guid(n, 0, 0, new byte[8]), IsMute = isMute, Names = names, Reason = "He shot <i>friends</i>", Until = 1800000000, GivenAt = 1798000000,
        };

        [Test]
        public void ABan_IsListed_AndEndedAfterOneMoreQuestion()
        {
            _panel.Open();
            Frame();
            Press("Server");
            Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.Bans));
            Tell(message =>
            {
                (message.HasBans, message.MoreBans) = (true, true);
                message.Bans.AddRange(new[] { Ban(7), Ban(8, true, string.Empty) });
            });
            Assert.That(Shown("Server page"), Does.Contain("Bob, Bobby").And.Contain("Banned until " + AdminWords.Time(1800000000)).And.Contain("He shot <i>friends</i>")
                .And.Contain("(an account without a character)").And.Contain("No chat until").And.Contain("There are more."));
            Press("End it");
            Assert.That(Shown("Question"), Does.Contain("End the ban of Bob, Bobby?"));
            Press("Yes, end it");
            Assert.That((_link.Last.Action, _link.Last.Account, _link.Last.On), Is.EqualTo((AdminAction.EndBan, Ban(7).Account, true)));
            Tell(_ => { });
            Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.Bans), "what is left");
            Tell(message => message.HasBans = true);
            Assert.That(Shown("Server page"), Does.Contain("There are none.").And.Not.Contain("Bob"));
            Press("Ask again");
            Tell(_ => { }, AdminAnswer.NoAccounts);
            Assert.That(Shown("Server page"), Does.Contain("This server has no accounts."));
        }

        private static readonly AdminPlayerInfo Bob = new AdminPlayerInfo
        {
            Character = new Guid(5, 0, 0, new byte[8]), Name = "Bob <b>x</b>", Flags = AdminPlayerFlags.Alive, Health = 80,
        };

        private void ChooseBob()
        {
            var message = new AdminMessage { HasPlayers = true };
            message.Players.Add(new AdminPlayerInfo { Character = new Guid(6, 0, 0, new byte[8]), Name = "Cora", Flags = AdminPlayerFlags.Alive });
            message.Players.Add(Bob);
            ClientAdmin.Local.Apply(message);
            Frame();
            Press(Bob.Name);
        }

        private void TellBag(Guid of) => Tell(message =>
        {
            var catalog = ItemContent.Active.Catalog;
            var rifle = catalog.IndexOf(Rifle);
            var parts = default(WeaponParts);
            for (var i = 0; i < catalog.Count; i++)
            {
                if (catalog[i].PartNumber > 0 && catalog[i].PartWeaponIds.Contains(Rifle))
                {
                    parts = parts.With(catalog[i].PartPlace, catalog[i].PartNumber);
                }
            }

            (message.HasBag, message.BagOf) = (true, of);
            message.Bag.Add(new CarriedItem(InventoryPlace.Equipment, (int)EquipSlot.Primary, rifle, 1, 17, catalog[rifle].MaxDurability, parts));
            for (var i = 0; i < 20; i++)
            {
                message.Bag.Add(new CarriedItem(InventoryPlace.Backpack, i, i, catalog[i].MaxStack, 0, catalog[i].MaxDurability / 2, default));
            }
        });

        [Test]
        public void WhatSomebodyCarries_IsShownByName()
        {
            _panel.Open();
            Frame();
            Assert.That(ButtonOf("Look in the backpack").interactable, Is.False);
            ChooseBob();
            Press("Look in the backpack");
            Assert.That((_link.Last.Action, _link.Last.Player), Is.EqualTo((AdminAction.Bag, Bob.Character)));
            TellBag(Bob.Character);
            var content = ItemContent.Active;
            Assert.That(Shown("Bag"), Does.Contain($"What {Bob.Name} carries").And.Contain("Weapon 1").And.Contain(content.NameOf(content.Catalog.IndexOf(Rifle)))
                .And.Contain("17 rounds in it").And.Contain("In the pack"));
            var part = content.Parts.Attachments.Last(a => content.Catalog.IndexOf(a.Id) is var i && i >= 0 && content.Catalog[i].PartWeaponIds.Contains(Rifle));
            Assert.That(Shown("Bag"), Does.Contain(part.DisplayName));
            Press("Cora");
            Assert.That(Page("Bag").gameObject.activeSelf, Is.False);
            Press("Look in the backpack");
            TellBag(Bob.Character);
            Assert.That(Page("Bag").gameObject.activeSelf, Is.False, "that is not Cora's");
        }

        // ------------------------------------------------------------------ the strip for everybody

        [Test]
        public void TheNews_AreForEverybody_AndTakeNoClicks()
        {
            ClientPlayers.Clear();
            Frame();
            Assert.That(Page("News").gameObject.activeSelf, Is.False);
            float Now() => Time.unscaledTime + _time;
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Message, Text = "Hi <b>all</b>" }, Now());
            Frame(1f);
            Assert.That(Shown("News"), Is.EqualTo("Message from an admin: Hi <b>all</b>"));
            Assert.That(Page("News").GetComponentsInChildren<Text>().All(t => !t.supportRichText));
            Assert.That(Page("News").GetComponent<GraphicRaycaster>().enabled, Is.False);
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.RestartForWeapons, Seconds = 30 }, Now());
            Frame(1.5f);
            Assert.That(Shown("News"), Does.StartWith("The server starts again in 29 s with new weapon numbers.").And.Contain("Hi"));
            Frame(NewsHud.LineSeconds);
            Assert.That(Shown("News"), Does.Contain("in 17 s").And.Not.Contain("Hi"));
            Frame(60f);
            Assert.That(Shown("News"), Does.StartWith("The server starts again now"));
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.RestartStopped }, Now());
            Frame(1f);
            Assert.That(Shown("News"), Does.Contain("was stopped"));
            Frame(NewsHud.LineSeconds);
            Assert.That(Page("News").gameObject.activeSelf, Is.False);
        }

        [Test]
        public void NothingIsAllocated_WhileThePanelIsClosed()
        {
            _panel.Open();
            Frame();
            Press("Weapons");
            GameScreens.Close(_panel, false);
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Restart, Seconds = 60 }, Time.unscaledTime + _time);
            for (var i = 0; i < 20; i++)
            {
                Frame(20f); // the notice of the closed panel is gone too
            }

            var frame = new HudFrame(null, null, true, true, Time.unscaledTime + _time);
            void Run()
            {
                for (var i = 0; i < 100; i++)
                {
                    _panel.Update(frame);
                    _news.Update(frame);
                }
            }

            var isClean = false;
            for (var i = 0; i < 5 && !isClean; i++) // another thread of the editor may allocate at the same moment
            {
                isClean = !new AllocatingGCMemoryConstraint().ApplyTo((TestDelegate)Run).IsSuccess;
            }

            Assert.That(isClean);
        }

        // ------------------------------------------------------------------ does it fit

        private sealed class Box
        {
            public Transform Of;
            public Rect Place;
            public string Name;
        }

        /// <summary>
        /// Nothing lies on something else, nothing sticks out of the panel, and no words are cut off. The canvas of the HUD is
        /// always 1080 units high, so 1280x720 and 1920x1080 are the same page, only drawn larger.
        /// </summary>
        private void AssertFits(string what, Transform on)
        {
            Canvas.ForceUpdateCanvases();
            var panel = PlaceOf((RectTransform)Page("Panel"));
            foreach (var group in on.GetComponentsInChildren<RectTransform>().Where(IsSeen).GroupBy(ListOf))
            {
                var boxes = group.Select(BoxOf).Where(b => b.Place.width > 0f && b.Place.height > 0f).ToList();
                for (var i = 0; i < boxes.Count; i++)
                {
                    Assert.That(boxes[i].Place.xMin >= panel.xMin && boxes[i].Place.xMax <= panel.xMax, $"{what}: {boxes[i].Name} sticks out: {boxes[i].Place} of {panel}");
                    if (group.Key == null)
                    {
                        Assert.That(boxes[i].Place.yMin >= panel.yMin && boxes[i].Place.yMax <= panel.yMax, $"{what}: {boxes[i].Name} sticks out: {boxes[i].Place} of {panel}");
                    }

                    for (var k = i + 1; k < boxes.Count; k++)
                    {
                        if (!boxes[k].Of.IsChildOf(boxes[i].Of) && !boxes[i].Of.IsChildOf(boxes[k].Of))
                        {
                            Assert.That(boxes[i].Place.Overlaps(boxes[k].Place), Is.False, $"{what}: {boxes[i].Name} {boxes[i].Place} lies on {boxes[k].Name} {boxes[k].Place}");
                        }
                    }
                }
            }

            foreach (var text in on.GetComponentsInChildren<Text>().Where(t => t.resizeTextForBestFit && t.text.Length > 0))
            {
                var size = text.rectTransform.rect.size;
                var generator = new TextGenerator();
                generator.Populate(text.text, text.GetGenerationSettings(size));
                Assert.That(generator.characterCountVisible, Is.GreaterThanOrEqualTo(text.text.Length), $"{what}: cut off: {text.text}");
                Assert.That(generator.fontSizeUsedForBestFit, Is.GreaterThanOrEqualTo(12), $"{what}: too small to read: {text.text}");
            }
        }

        private static bool IsSeen(RectTransform rect) =>
            rect.TryGetComponent<Text>(out var text) && text.text.Length > 0 && !rect.GetComponentInParent<InputField>() ||
            rect.TryGetComponent<Selectable>(out _) && !rect.GetComponent<Scrollbar>() || rect.TryGetComponent<ScrollRect>(out _) ||
            rect.name == "Icon" && rect.GetComponent<Image>().enabled;

        /// <summary>The list it is in: lines outside its window are not seen, so only their width and each other matter.</summary>
        private static Transform ListOf(RectTransform rect) => rect.parent.GetComponentInParent<ScrollRect>() is { } list ? list.transform : null;

        private static Rect PlaceOf(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            return Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
        }

        private static Box BoxOf(RectTransform rect)
        {
            var place = PlaceOf(rect);
            if (!rect.TryGetComponent<Text>(out var text))
            {
                return new Box { Of = rect, Place = place, Name = rect.name };
            }

            // What is drawn of the words, not their box.
            var isBox = text.horizontalOverflow == HorizontalWrapMode.Wrap;
            var wide = isBox ? Mathf.Min(text.preferredWidth, place.width) : text.preferredWidth;
            var high = isBox ? Mathf.Min(text.preferredHeight, place.height) : text.preferredHeight * 0.8f; // the space between lines
            var column = (int)text.alignment % 3;
            var x = column == 0 ? place.xMin : column == 1 ? place.center.x - wide * 0.5f : place.xMax - wide;
            var y = (int)text.alignment < 3 ? place.yMax - high : place.center.y - high * 0.5f;
            return new Box { Of = rect, Place = new Rect(x, y, wide, high), Name = "\"" + text.text + "\"" };
        }

        /// <summary>Every state of every page, with the longest words there can be.</summary>
        private void VisitAll(Action<string, Transform> look)
        {
            var settings = Enum.GetValues(typeof(WorldSettingId)).Cast<WorldSettingId>().Select(id => new Setting { Id = id }).ToList();
            settings.ForEach(WorldSettings.Add); // as many as there are
            try
            {
                ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Message, Text = new string('W', 40) + " " + string.Concat(Enumerable.Repeat("All of you: ", 9)) }, Time.unscaledTime);
                _panel.Open();
                Frame();
                ChooseBob();
                look("players", Page("Players page"));
                Press("Look in the backpack");
                TellBag(Bob.Character);
                look("bag", Page("Bag"));

                foreach (var weapon in WeaponCatalog.Active.Weapons)
                {
                    OpenWeapons(weapon.Id);
                    foreach (var number in WeaponTuning.On(weapon))
                    {
                        ButtonOf("+", Line(number.Key, weapon.Id)).onClick.Invoke();
                    }

                    Frame();
                    Frame();
                    look("weapon " + weapon.Id, Page("Weapons page"));
                }

                Press("Use these numbers");
                look("question", Page("Card"));
                Press("Yes, use them and restart");
                var number2 = _link.Last.Number;
                Tell(message =>
                {
                    (message.HasReport, message.ReportOf) = (true, number2);
                    for (var i = 0; i < AdminLimits.Problems; i++)
                    {
                        message.Problems.Add("Bolt-action rifle: one magazine is not enough to kill a player at 120 m. Make the magazine larger or the damage higher.");
                    }
                }, AdminAnswer.BadNumbers);
                TellVersions(1234, WeaponVersionLoader.Latest, 1240);
                look("refused", Page("Weapons page"));
                Press("Older versions");
                look("versions", Page("Weapons page"));
                Press("Weapons");
                TellVersions(12, 12, 14);
                look("fixed version", Page("Weapons page"));

                Press("World");
                look("world", Page("World page"));
                Press("Things");
                Press(ItemContent.Active.NameOf(0));
                look("things", Page("Things page"));
                Press("Server");
                Tell(message =>
                {
                    (message.HasBans, message.MoreBans) = (true, true);
                    message.Bans.AddRange(Enumerable.Range(0, 30).Select(i => Ban(i, i % 3 == 1, i == 1 ? string.Empty : i == 2 ? new string('W', 20) + ", " + new string('M', 20) + ", " + new string('Q', 20) : "Bob, Bobby")));
                    var ban = message.Bans[2];
                    ban.Reason = string.Concat(Enumerable.Repeat("He shot his friends. ", 5)).Substring(0, 100);
                    message.Bans[2] = ban;
                });
                Page("Message").GetComponent<UiTextField>().text = "We start the server again soon";
                look("server", Page("Server page"));
                ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.RestartForWeapons, Seconds = 60 }, Time.unscaledTime + _time);
                ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Message, Text = string.Concat(Enumerable.Repeat("Take what you need and wait. ", 6)).Substring(0, 160) }, Time.unscaledTime + _time);
                Frame();
                look("countdown", Page("Server page"));
                look("news", Page("News"));
            }
            finally
            {
                settings.ForEach(WorldSettings.Remove);
            }
        }

        [Test]
        public void EveryPage_Fits() => VisitAll((what, on) =>
        {
            if (what != "news")
            {
                AssertFits(what, on);
                return;
            }

            Canvas.ForceUpdateCanvases();
            Assert.That(PlaceOf((RectTransform)Page("Strip")).yMin, Is.GreaterThanOrEqualTo(PlaceOf(ButtonOf("Players").GetComponent<RectTransform>()).yMax), "not on the panel's own buttons");
        });

        /// <summary>Seen in a browser: the line stood on the scale of the compass, and neither could be read.</summary>
        [Test]
        public void TheNews_AndTheCompass_AreNeverOnEachOther()
        {
            const float signsEnd = 118f, compassEnds = 76f;
            var strip = (RectTransform)Page("Strip");
            ClientNews.Local.Apply(new ServerNews { Kind = ServerNewsKind.Message, Text = "Hi" }, Time.unscaledTime + _time);
            Frame();
            Assert.That(-strip.anchoredPosition.y, Is.GreaterThan(signsEnd), "while playing: under the compass");
            var screen = new object();
            PlayerInputSampler.SetScreen(screen, true);
            try
            {
                Frame();
                var top = -strip.anchoredPosition.y;
                Assert.That(top, Is.LessThan(12f), "with a screen open: over all of it");
                Assert.That(top + strip.sizeDelta.y, Is.GreaterThan(compassEnds).And.LessThan(100f));
                Assert.That(strip.GetComponent<Image>().color.a, Is.EqualTo(1f));
            }
            finally
            {
                PlayerInputSampler.SetScreen(screen, false);
            }

            Frame();
            Assert.That(-strip.anchoredPosition.y, Is.GreaterThan(signsEnd));
        }

        [Test]
        public void TheTabs_AndTheFrame_Fit()
        {
            _panel.Open();
            Frame();
            var boxes = Page("Panel").Cast<Transform>().Where(t => t.gameObject.activeSelf && IsSeen((RectTransform)t)).Select(t => BoxOf((RectTransform)t)).ToList();
            Assert.That(boxes.Count, Is.GreaterThanOrEqualTo(6));
            for (var i = 0; i < boxes.Count; i++)
            {
                for (var k = i + 1; k < boxes.Count; k++)
                {
                    Assert.That(boxes[i].Place.Overlaps(boxes[k].Place), Is.False, $"{boxes[i].Name} lies on {boxes[k].Name}");
                }
            }
        }

        /// <summary>For a person to look at: ZGZ_ADMIN_PICTURES=folder, and a graphics card (no -nographics).</summary>
        [Test]
        public void Pictures()
        {
            var folder = Environment.GetEnvironmentVariable("ZGZ_ADMIN_PICTURES");
            if (string.IsNullOrEmpty(folder) || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Assert.Ignore("Only when somebody wants the pictures: ZGZ_ADMIN_PICTURES=folder, without -nographics.");
            }

            var camera = new GameObject("Pictures", typeof(Camera)).GetComponent<Camera>();
            try
            {
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.3f, 0.36f, 0.3f);
                camera.orthographic = true;
                camera.orthographicSize = 540f;
                camera.transform.position = new Vector3(0f, 0f, -100f);
                VisitAll((what, _) =>
                {
                    foreach (var (width, height) in new[] { (1920, 1080), (1280, 720) })
                    {
                        var screen = new RenderTexture(width, height, 24);
                        camera.targetTexture = screen;
                        Canvas.ForceUpdateCanvases();
                        camera.Render();
                        RenderTexture.active = screen;
                        var picture = new Texture2D(width, height, TextureFormat.RGB24, false);
                        picture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        RenderTexture.active = null;
                        Directory.CreateDirectory(folder);
                        File.WriteAllBytes(Path.Combine(folder, $"{what.Replace(' ', '-')}-{height}.png"), picture.EncodeToPNG());
                        camera.targetTexture = null;
                        Object.DestroyImmediate(picture);
                        Object.DestroyImmediate(screen);
                    }
                });
            }
            finally
            {
                Object.DestroyImmediate(camera.gameObject);
            }
        }
    }
}
