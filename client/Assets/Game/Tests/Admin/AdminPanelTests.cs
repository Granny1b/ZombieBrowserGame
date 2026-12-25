using System;
using System.Collections.Generic;
using System.Linq;
using Game.Admin;
using Game.Admin.Editor;
using Game.Admin.Server;
using Game.Admin.UI;
using Game.Net;
using Game.Player;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.Tests.Admin
{
    public sealed class AdminPanelTests
    {
        private sealed class Link : IAdminLink
        {
            public AdminRequest Last;
            public int Count;

            public void Send(in AdminRequest request)
            {
                Last = request;
                Count++;
            }
        }

        private GameObject _hud;
        private Link _link;
        private AdminPanel _panel;
        private RectTransform _over;

        [SetUp]
        public void SetUp()
        {
            GameScreens.Close(GameScreens.Current, false);
            _hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            _over = Layer("Over");
            _link = new Link();
            ClientAdmin.Local.Link = _link;
            ClientAdmin.Local.Clear();
            _panel = new AdminPanel(ClientAdmin.Local);
            _panel.Build(new HudContext { Under = Layer("Under"), Over = _over, Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") });
        }

        [TearDown]
        public void TearDown()
        {
            _panel.Dispose();
            ClientPlayers.Clear();
            ClientAdmin.Local.Link = null;
            ClientAdmin.Local.Clear();
            Object.DestroyImmediate(_hud);
            PlayerInputSampler.CloseScreens();
        }

        private RectTransform Layer(string name)
        {
            var layer = new GameObject(name, typeof(RectTransform));
            layer.transform.SetParent(_hud.transform, false);
            return (RectTransform)layer.transform;
        }

        private static void MakeAdmin(bool isAdmin) => ClientPlayers.Apply(new List<RosterEntry>
        {
            new RosterEntry { ClientId = 1, Name = "Anna", Flags = isAdmin ? RosterFlags.Admin : RosterFlags.None },
        });

        private float _time;

        private void Frame(float seconds = 0.01f) => _panel.Update(new HudFrame(null, null, true, true, Time.unscaledTime + (_time += seconds)));

        private Button ButtonOf(string text) => _over.GetComponentsInChildren<Button>(true).First(b => b.GetComponentInChildren<Text>(true).text == text);

        private static AdminPlayerInfo Player(string name, AdminPlayerFlags flags) => new AdminPlayerInfo
        {
            Character = new Guid(name.GetHashCode(), 0, 0, new byte[8]), Name = name, Flags = flags, Health = 80, X = 5, Z = -6,
        };

        [Test]
        public void ThePanel_SendsWhatWasClicked_AboutTheChosenPlayer()
        {
            MakeAdmin(true);
            _panel.Open();
            Assert.That(_panel.IsOpen && _link.Last.Action == AdminAction.Watch && _link.Last.On);
            var message = new AdminMessage { HasPlayers = true };
            var bob = Player("Bob <b>x</b>", AdminPlayerFlags.Alive);
            message.Players.AddRange(new[] { Player("Zoe", AdminPlayerFlags.Alive | AdminPlayerFlags.Admin | AdminPlayerFlags.Self), bob, Player("Al", AdminPlayerFlags.Left) });
            ClientAdmin.Local.Apply(message);
            Frame();
            Assert.That(ButtonOf("Bring here").interactable, Is.False, "nobody is chosen");

            ButtonOf(bob.Name).onClick.Invoke();
            ButtonOf("Bring here").onClick.Invoke();
            Assert.That((_link.Last.Action, _link.Last.Player), Is.EqualTo((AdminAction.Bring, bob.Character)));

            var sent = _link.Count;
            ButtonOf("Ban").onClick.Invoke();
            Assert.That(_link.Count, Is.EqualTo(sent), "a ban wants two clicks");
            Frame();
            ButtonOf("Sure?").onClick.Invoke();
            Assert.That(_link.Count, Is.EqualTo(sent), "and not a double click");
            ButtonOf("Al").onClick.Invoke();
            Frame(0.5f);
            Assert.That(_over.GetComponentsInChildren<Text>(true).Any(t => t.text == "Sure?"), Is.False, "it was about Bob");
            ButtonOf(bob.Name).onClick.Invoke();
            ButtonOf("Ban").onClick.Invoke();
            Frame(0.5f);
            ButtonOf("Sure?").onClick.Invoke();
            Assert.That((_link.Last.Action, _link.Last.Player, _link.Last.Minutes), Is.EqualTo((AdminAction.Ban, bob.Character, 10)));

            ButtonOf("Al").onClick.Invoke();
            Assert.That(ButtonOf("Bring here").interactable, Is.False, "has left");
            Assert.That(ButtonOf("Mute").interactable);
            ButtonOf("Zoe").onClick.Invoke();
            Assert.That(ButtonOf("Mute").interactable, Is.False, "an admin");
        }

        private string Shown() => string.Join("\n", _over.GetComponentsInChildren<Text>().Select(t => t.text));

        /// <summary>ADR 042: of whom the panel shows, and of nobody else.</summary>
        [Test]
        public void TheNumbers_AreShownForTheChosenPlayer_AndFit()
        {
            MakeAdmin(true);
            _panel.Open();
            var (bob, cora) = (Player("Bob", AdminPlayerFlags.Alive | AdminPlayerFlags.Odd), Player("Cora", AdminPlayerFlags.Alive));
            var message = new AdminMessage { HasPlayers = true };
            message.Players.AddRange(new[] { bob, cora });
            ClientAdmin.Local.Apply(message);
            Frame();
            Assert.That(Shown(), Does.Contain("80 %, look").And.Not.Contain("Since the server started"));

            ButtonOf("Bob").onClick.Invoke();
            Assert.That((_link.Last.Action, _link.Last.Player), Is.EqualTo((AdminAction.Look, bob.Character)));
            message.NumbersOf = bob.Character;
            message.Numbers = new ShooterNumbers
            {
                Shots = 1234567, Refused = 123456, WrongDirection = 12345, NotFired = 12345, LateView = 12345, Throttled = 12345 * 30, PlayerHits = 123456,
                Headshots = 123456, HitCentimetres = 123456L * 29900, Kills = 12345,
            };
            ClientAdmin.Local.Apply(message);
            Frame();
            Assert.That(Shown(), Does.Contain("Since the server started: 1,234,567 shots").And.Contain("Look at this player"));
            foreach (var text in _over.GetComponentsInChildren<Text>().Where(t => t.fontSize == 19 && t.text.Length > 0))
            {
                Assert.That(text.preferredWidth, Is.InRange(100f, 980f), text.text);
            }

            ButtonOf("Cora").onClick.Invoke();
            Assert.That(Shown(), Does.Not.Contain("Since the server started"), "those were Bob's");
            _panel.OnClosed();
            var sent = _link.Count;
            _panel.Open();
            Assert.That(_link.Count - sent, Is.EqualTo(2));
            Assert.That((_link.Last.Action, _link.Last.Player), Is.EqualTo((AdminAction.Look, cora.Character)));
        }

        private sealed class Setting : IWorldSetting
        {
            public WorldSettingId Id => WorldSettingId.Weather;
            public string Name => "Weather";
            public IReadOnlyList<string> Choices { get; } = new[] { "Clear", "Mist" };
            public int Current => 0;
            public IReadOnlyList<(string Name, byte Value)> Extras { get; } = new[] { ("100 %", (byte)100), ("75 %", (byte)75) };
            public bool TakesTime => true;
            public string Now => "Now: changing to Mist at 100 %, there in 600 s.";
            public string Decides => "It is held until you let the server decide.";
            public string Note => "Only the look changes.";
        }

        /// <summary>ADR 044 W8.</summary>
        [Test]
        public void ThePageWorld_ShowsEverySetting_AndSendsWhatWasChosen()
        {
            var setting = new Setting();
            WorldSettings.Add(setting);
            try
            {
                MakeAdmin(true);
                _panel.Open();
                Frame();
                Assert.That(Shown(), Does.Contain("Bring here").And.Not.Contain("Automatic"));
                ButtonOf("World").onClick.Invoke();
                Frame();
                Assert.That(Shown(), Does.Contain(setting.Now).And.Contain(setting.Decides).And.Contain(setting.Note).And.Not.Contain("Bring here"));
                ButtonOf("Clear").onClick.Invoke();
                ButtonOf("100 %").onClick.Invoke();
                ButtonOf("Change").onClick.Invoke();
                Assert.That(_link.Last.Action, Is.EqualTo(AdminAction.World));
                Assert.That(_link.Last.World, Is.EqualTo(new WorldSettingRequest { Value = 1, Strength = 75, Seconds = 30 }));
                ButtonOf("Automatic").onClick.Invoke();
                Assert.That(_link.Last.World.Automatic);
                foreach (var text in _over.GetComponentsInChildren<Text>().Where(t => t.transform.parent.name == "World page"))
                {
                    Assert.That(text.preferredWidth, Is.LessThan(1480f), text.text);
                }

                ButtonOf("Players").onClick.Invoke();
                Assert.That(Shown(), Does.Contain("Bring here"));
            }
            finally
            {
                WorldSettings.Remove(setting);
            }
        }

        [Test]
        public void NoLineMovesUnderTheMouse_WhenSomebodyComes()
        {
            MakeAdmin(true);
            _panel.Open();
            var message = new AdminMessage { HasPlayers = true };
            message.Players.AddRange(new[] { Player("Bob", AdminPlayerFlags.Alive), Player("Cora", AdminPlayerFlags.Alive) });
            ClientAdmin.Local.Apply(message);
            Frame();
            message.Players.Insert(0, Player("Al", AdminPlayerFlags.Alive));
            ClientAdmin.Local.Apply(message);
            Frame();
            var names = _over.GetComponentsInChildren<Button>().Select(b => b.GetComponentInChildren<Text>().text).Take(3);
            Assert.That(names, Is.EqualTo(new[] { "Bob", "Cora", "Al" }));
        }

        [Test]
        public void WhenTheRoleGoes_ThePanelCloses()
        {
            MakeAdmin(true);
            _panel.Open();
            Frame();
            Assert.That(_panel.IsOpen);
            ClientAdmin.Local.Apply(new AdminMessage { GodMode = true });
            MakeAdmin(false);
            Frame();
            Assert.That(_panel.IsOpen, Is.False);
            Assert.That(ClientAdmin.Local.GodMode, Is.False);
            Assert.That(_link.Last.Action == AdminAction.Watch && !_link.Last.On);
        }

        [Test]
        public void TheMapAction_IsForAdmins_AndAsksForThePlace()
        {
            var action = new AdminMapAction();
            MakeAdmin(false);
            Assert.That(action.IsOffered, Is.False);
            MakeAdmin(true);
            Assert.That(action.IsOffered);
            action.Run(12f, -34f);
            Assert.That((_link.Last.Action, _link.Last.X, _link.Last.Z), Is.EqualTo((AdminAction.TeleportToPlace, 12f, -34f)));
        }

        [Test]
        public void EveryAnswer_HasItsOwnWords()
        {
            var words = Enum.GetValues(typeof(AdminAnswer)).Cast<AdminAnswer>().Select(AdminWords.Of).ToArray();
            Assert.That(words, Is.Unique);
            Assert.That(AdminWords.Times.Last().Minutes, Is.EqualTo(AdminServer.MaxMinutes));
            Assert.That(AdminWords.Of(AdminAnswer.NotThisRun, AdminAction.Mute), Does.Contain("the mute or unmute command"));
            Assert.That(AdminWords.Of(AdminAnswer.NotThisRun, AdminAction.Ban), Does.Contain("the ban or unban command"));
            Assert.That(AdminWords.Of(AdminAnswer.NotThisRun, AdminAction.EndBan), Does.Contain("is an admin now"));
            Assert.That(AdminWords.Of(AdminAnswer.Nothing, AdminAction.RemoveZombies), Does.Contain("no zombies"));
            Assert.That(AdminWords.Of(AdminAnswer.Nothing, AdminAction.StopRestart), Does.Contain("no countdown"));
            Assert.That(AdminWords.Of(AdminAnswer.Dead, AdminAction.Bag), Does.Contain("on the body"));
            Assert.That(AdminWords.Of(AdminAnswer.Done, AdminAction.Ban), Is.EqualTo(AdminWords.Of(AdminAnswer.Done)));
        }

        [Test]
        public void TheCrates_HoldOnlyThingsThatExist()
        {
            var crates = AdminCrates.Load();
            Assert.That(crates, Is.Not.Null, "Tools > Setup > Create Admin Content");
            Assert.That(crates.Crates, Is.Not.Empty);
            Assert.That(AdminContent.Problems(crates), Is.Empty);
            Assert.That(crates.Validate(_ => false), Is.Not.Empty);
        }
    }
}
