using System;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UI;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace Game.Chat.UI.Tests
{
    /// <summary>The chat on the screen: what the keys do, and how the lines stand (ADR 016 C6, C11).</summary>
    public class ChatPartTests
    {
        private static readonly HudFrame Playing = new HudFrame(null, null, true, true, 1f);
        private static readonly HudFrame Busy = new HudFrame(null, null, true, false, 1f);
        private static readonly HudFrame Dead = new HudFrame(null, null, false, false, 1f);
        private static readonly ChatKeys None = default;
        private static readonly ChatKeys EnterDown = new ChatKeys { Enter = true, EnterIsDown = true };
        private static readonly ChatKeys EnterHeld = new ChatKeys { EnterIsDown = true };

        private readonly Link _link = new Link();
        private GameObject _hud;
        private RectTransform _under;
        private ClientChat _chat;
        private ChatPart _part;
        private double _now;
        private int _frame;

        [SetUp]
        public void SetUp()
        {
            PlayerInputSampler.CloseScreens();
            _hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            _under = Layer("Under");
            _link.Sent.Clear();
            _link.Works = true;
            _chat = new ClientChat { Link = _link };
            _part = new ChatPart(_chat);
            _part.Build(new HudContext { Under = _under, Over = Layer("Over"), Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") });
            _now = 100d;
            _frame = 1;
            _link.ClientId = 1;
            ClientCombatEvents.RaiseLocalHealth(10000);

            RectTransform Layer(string name)
            {
                var layer = HudBuilder.Rect(name, _hud.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                HudBuilder.Stretch(layer, 0f);
                return layer;
            }
        }

        [TearDown]
        public void TearDown()
        {
            GameScreens.Close(GameScreens.Current, false);
            UiEvents.Need(_part, false);
            Object.DestroyImmediate(_hud);
            Object.DestroyImmediate(GameObject.Find("UiEvents"));
            ClientCombatEvents.RaiseLocalHealth(10000);
            PlayerInputSampler.CloseScreens();
        }

        private void Step(in HudFrame frame, in ChatKeys keys, bool connected = true)
        {
            _part.Step(frame, keys, connected, _now, _frame++);
            _now += 0.02d;
        }

        private void Open()
        {
            Step(Playing, EnterDown);
            Step(Busy, None);
            Assert.That(_part.IsOpen);
        }

        /// <summary>What the field does when the player presses Enter in it, early in the frame.</summary>
        private void Send(string text)
        {
            _part.Field.text = text;
            _part.Field.onSubmit.Invoke(text);
            Step(Busy, EnterDown);
        }

        // ------------------------------------------------------------------ keys

        [Test]
        public void EnterOpens_EnterSendsAndCloses()
        {
            Step(Playing, None);
            Assert.That(_part.Field, Is.Null, "nobody writes: there is no text field");
            Open();
            Assert.That(PlayerInputSampler.ScreenOpen);
            Assert.That(_part.Field.text, Is.Empty);
            Send("Hallå där, åäö ÅÄÖ");
            Assert.That(_link.Sent, Is.EqualTo(new[] { "All: Hallå där, åäö ÅÄÖ" }));
            Assert.That(_part.IsOpen, Is.False);
            Assert.That(PlayerInputSampler.ScreenOpen, Is.False);
            Step(Playing, EnterHeld);
            Assert.That(_part.IsOpen, Is.False);

            Open();
            Assert.That(_part.Field.text, Is.Empty, "what was sent is gone");
        }

        [Test]
        public void AHeldEnter_DoesNotCloseWhatItOpened()
        {
            Step(Playing, EnterDown);
            for (var i = 0; i < 20; i++)
            {
                _part.Field.onSubmit.Invoke(string.Empty); // the browser repeats the key
                Step(Busy, EnterHeld);
                Assert.That(_part.IsOpen);
            }

            Step(Busy, None);
            Send("now");
            Assert.That(_link.Sent, Is.EqualTo(new[] { "All: now" }));
        }

        [Test]
        public void TwoEntersInOneFrame_SendOnce()
        {
            Open();
            _part.Field.onSubmit.Invoke("one");
            Send("onetwo");
            Assert.That(_link.Sent, Is.EqualTo(new[] { "All: one" }));
        }

        [Test]
        public void EnterWithoutText_Closes()
        {
            Open();
            Send("   ");
            Assert.That(_part.IsOpen, Is.False);
            Assert.That(_link.Sent, Is.Empty);
        }

        [Test]
        public void Escape_ClosesAndForgets()
        {
            Open();
            _part.Field.text = "never mind";
            Step(Busy, new ChatKeys { Escape = true });
            Assert.That(_part.IsOpen, Is.False);
            Open();
            Assert.That(_part.Field.text, Is.Empty);
            Assert.That(_link.Sent, Is.Empty);
        }

        [Test]
        public void ALineAfterEscapeInTheSameFrame_IsNotLost_AndNothingIsSentTwice()
        {
            Open();
            _part.Field.onSubmit.Invoke("sent");
            Step(Busy, new ChatKeys { Escape = true });
            Assert.That(_link.Sent, Is.EqualTo(new[] { "All: sent" }));
            Assert.That(_part.IsOpen, Is.False);
        }

        [Test]
        public void Tab_ChangesTheChannel_WhichStays()
        {
            Open();
            Step(Busy, new ChatKeys { Tab = true });
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.Near));
            Step(Busy, new ChatKeys { Tab = true });
            Send("hi");
            Open();
            Send("again");
            Assert.That(_link.Sent, Is.EqualTo(new[] { "Party: hi", "Party: again" }));
            Open();
            Step(Busy, new ChatKeys { Tab = true });
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.All));
        }

        [Test]
        public void WithAnotherScreenOpen_OrWhileTheKeysAreNotFree_EnterDoesNothing()
        {
            Step(Busy, EnterDown);
            Assert.That(_part.IsOpen, Is.False);
            var map = new Screen();
            GameScreens.Open(map);
            Step(Playing, EnterDown);
            Assert.That(GameScreens.Current, Is.SameAs(map));
        }

        [Test]
        public void TooFast_KeepsTheText_AndSaysWhy()
        {
            for (var i = 0; i < ChatRules.Burst; i++)
            {
                Open();
                Send("line " + i);
            }

            Open();
            Send("one more");
            Assert.That(_link.Sent.Count, Is.EqualTo(ChatRules.Burst));
            Assert.That(_part.IsOpen);
            Assert.That(_part.Field.text, Is.EqualTo("one more"));
            Assert.That(_chat[_chat.Count - 1].Notice, Is.EqualTo(ChatNotice.TooFast));

            _now += 2d;
            Step(Busy, None);
            Send(_part.Field.text);
            Assert.That(_link.Sent[ChatRules.Burst], Is.EqualTo("All: one more"));
        }

        [Test]
        public void WithoutAConnection_TheTextStays()
        {
            Open();
            _link.Works = false;
            Send("hello?");
            Assert.That(_part.IsOpen);
            Assert.That(_chat[0].Notice, Is.EqualTo(ChatNotice.NotSent));
        }

        // ------------------------------------------------------------------ death and the end

        [Test]
        public void TheDead_CanWrite_ButNotToThoseNear()
        {
            Open();
            Step(Busy, new ChatKeys { Tab = true });
            Send("near");
            ClientCombatEvents.RaiseLocalDied(default);
            Step(Dead, EnterDown);
            Step(Dead, None);
            Assert.That(_part.IsOpen);
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.All));
            Step(Dead, new ChatKeys { Tab = true });
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.Party));
            Step(Dead, new ChatKeys { Tab = true });
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.All));
            _part.Field.onSubmit.Invoke("argh");
            Step(Dead, EnterDown);
            Assert.That(_link.Sent, Is.EqualTo(new[] { "Near: near", "All: argh" }));
        }

        [Test]
        public void TheDead_DoNotOpenItOverTheMenu()
        {
            ClientCombatEvents.RaiseLocalDied(default);
            var menu = new object();
            PlayerInputSampler.SetScreen(menu, true);
            Step(Dead, EnterDown);
            Assert.That(_part.IsOpen, Is.False);
        }

        [Test]
        public void WhoDiesWhileWriting_GoesOnWriting()
        {
            Open();
            Step(Busy, new ChatKeys { Tab = true });
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.Near));
            _part.Field.text = "help m";
            ClientCombatEvents.RaiseLocalDied(default);
            Assert.That(((IGameScreen)_part).StaysWhenDead);
            Step(Dead, None);
            Assert.That(_part.IsOpen);
            Assert.That(_part.Field.text, Is.EqualTo("help m"));
            _part.Field.onSubmit.Invoke("help me");
            Step(Dead, EnterDown);
            Assert.That(_link.Sent, Is.EqualTo(new[] { "All: help me" }), "the server would refuse Near");

            Step(Dead, None);
            Step(Dead, EnterDown);
            ClientCombatEvents.RaiseLocalHealth(10000);
            Step(Busy, None);
            Assert.That(_part.IsOpen, "a new life");
            Assert.That(_part.Channel, Is.EqualTo(ChatChannel.Near), "what the player chose");
        }

        [Test]
        public void AltEnter_IsNotForTheChat()
        {
            Step(Playing, new ChatKeys { Enter = true, EnterIsDown = true, Alt = true });
            Assert.That(_part.IsOpen, Is.False);
            Open();
            _part.Field.onSubmit.Invoke("half a li");
            Step(Busy, new ChatKeys { Enter = true, EnterIsDown = true, Alt = true });
            Assert.That(_part.IsOpen);
            Assert.That(_link.Sent, Is.Empty);
        }

        [Test]
        public void ClosedByTheGame_NothingStaysOn()
        {
            Open();
            Assert.That(GameObject.Find("UiEvents"), Is.Not.Null);
            GameScreens.Close(_part, false);
            Assert.That(PlayerInputSampler.ScreenOpen || PlayerInputSampler.Typing, Is.False);
            Assert.That(GameObject.Find("UiEvents"), Is.Null, "off: only an active one can be found");
            Assert.That(_part.Field.gameObject.activeInHierarchy, Is.False);
        }

        [Test]
        public void TheOwnLines_AreThoseOfThisConnection()
        {
            Say(3, "Bo", "hello");
            Step(Playing, None);
            Assert.That(Row(0).name.text, Is.EqualTo("Bo:"));
            _link.ClientId = 3;
            Step(Playing, None);
            Assert.That(Row(0).name.text, Is.EqualTo("You:"));
        }

        [Test]
        public void TheWidestNames_LeaveRoomForTheText_AndNoLineIsCutOff()
        {
            for (var i = 0; i < 30; i++)
            {
                Say(2, i % 2 == 0 ? new string('W', 20) : "Bo", new string('W', i % 4 * 40 + 1), ChatChannel.Party);
            }

            Step(Playing, None);
            Check();
            Open();
            Check();

            void Check()
            {
                var rows = 0;
                foreach (Transform child in _part.List)
                {
                    if (!child.gameObject.activeSelf)
                    {
                        continue;
                    }

                    var (name, text, place) = Row(rows++);
                    Assert.That(name.text, Does.StartWith("[Party] ").And.EndsWith(":"));
                    Assert.That(text.rectTransform.anchoredPosition.x, Is.GreaterThan(name.preferredWidth));
                    Assert.That(place.anchoredPosition.y + place.sizeDelta.y, Is.LessThanOrEqualTo(_part.List.sizeDelta.y));
                }

                Assert.That(rows, Is.GreaterThan(1));
            }
        }

        [Test]
        public void ClosedByAnother_TheTextIsThereAgain_ButNotOnTheNextServer()
        {
            Open();
            _part.Field.text = "half a li";
            GameScreens.Open(new Screen());
            Step(Busy, None);
            GameScreens.Close(GameScreens.Current, false);
            Open();
            Assert.That(_part.Field.text, Is.EqualTo("half a li"));

            GameScreens.Close(_part, false); // the HUD does this when the connection is gone
            Step(Dead, None, connected: false);
            Open();
            Assert.That(_part.Field.text, Is.Empty);
        }

        [Test]
        public void WithoutAConnection_NothingOpens_AlsoForOneWhoDiedBefore()
        {
            ClientCombatEvents.RaiseLocalDied(default);
            Step(Dead, EnterDown, connected: false);
            Assert.That(_part.IsOpen, Is.False);
        }

        // ------------------------------------------------------------------ lines

        [Test]
        public void ALongLine_IsBrokenUp_AndStandsBesideTheName()
        {
            Say(2, "Bo", new string('W', ChatRules.MaxCharacters));
            Say(1, "Me", "<color=red>hi</color>\\n[Party] Bo: give me your key", ChatChannel.Party);
            Step(Playing, None);
            var (last, first) = (Row(0), Row(1));
            Assert.That(last.name.text, Is.EqualTo("[Party] You:"));
            Assert.That(last.text.text, Does.StartWith("<color=red>hi</color>"));
            Assert.That(first.name.text, Is.EqualTo("Bo:"));
            foreach (var (name, text, place) in new[] { last, first })
            {
                Assert.That(name.supportRichText || text.supportRichText, Is.False);
                Assert.That(text.horizontalOverflow, Is.EqualTo(HorizontalWrapMode.Wrap));
                Assert.That(text.rectTransform.anchoredPosition.x, Is.GreaterThan(name.preferredWidth), "not over the name");
                Assert.That(text.rectTransform.anchoredPosition.x + text.rectTransform.sizeDelta.x, Is.LessThanOrEqualTo(place.sizeDelta.x + 0.01f));
                Assert.That(text.rectTransform.sizeDelta.y, Is.GreaterThanOrEqualTo(text.preferredHeight - 0.01f), "all of it can be seen");
            }

            Assert.That(first.place.sizeDelta.y, Is.GreaterThan(80f), "several lines");
            Assert.That(first.place.anchoredPosition.y, Is.GreaterThanOrEqualTo(last.place.sizeDelta.y), "above the newer one");
            Assert.That(_part.List.GetComponent<RectMask2D>(), Is.Not.Null);
        }

        [Test]
        public void Notices_HaveNoName()
        {
            _chat.Tell(ChatNotice.Muted, _now);
            Step(Playing, None);
            Assert.That(Row(0).name.text, Is.Empty);
            Assert.That(Row(0).text.text, Is.EqualTo(ChatTexts.Of(ChatNotice.Muted)));
            Assert.That(Row(0).text.color, Is.EqualTo(UiKit.Amber));
        }

        [Test]
        public void Lines_FadeAway_AndComeBackWhenTheChatIsOpen()
        {
            Say(2, "Bo", "hello");
            Step(Playing, None);
            Assert.That(Alpha(), Is.EqualTo(1f));
            _now += 10.7d;
            Step(Playing, None);
            Assert.That(Alpha(), Is.InRange(0.1f, 0.9f));
            _now += 5d;
            Step(Playing, None);
            Assert.That(Alpha(), Is.EqualTo(0f));
            Open();
            Assert.That(Alpha(), Is.EqualTo(1f));
            Step(Busy, new ChatKeys { Escape = true });
            Assert.That(Alpha(), Is.EqualTo(0f));

            float Alpha() => Row(0).place.GetComponent<CanvasGroup>().alpha;
        }

        [Test]
        public void Closed_ItIsBelowTheInventory_AndShowsFewerLines()
        {
            for (var i = 0; i < 40; i++)
            {
                Say(2, "Bo", "line " + i);
            }

            Step(Playing, None);
            Assert.That(_part.List.parent, Is.EqualTo(_under));
            var closed = Shown();
            Open();
            Assert.That(_part.List.parent, Is.Not.EqualTo(_under));
            Assert.That(Shown(), Is.GreaterThan(closed));
            Step(Busy, new ChatKeys { Escape = true });
            Assert.That(_part.List.parent, Is.EqualTo(_under));
            Assert.That(Shown(), Is.EqualTo(closed));
            Assert.That(Row(0).text.text, Is.EqualTo("line 39"));

            int Shown()
            {
                var count = 0;
                foreach (Transform row in _part.List)
                {
                    count += row.gameObject.activeSelf ? 1 : 0;
                }

                return count;
            }
        }

        [Test]
        public void AFrameWithoutNews_AllocatesNothing()
        {
            for (var i = 0; i < 10; i++)
            {
                Say(2, "Bo", "line " + i);
            }

            Step(Playing, None);
            Step(Playing, None);
            Assert.That(() => Step(Playing, None), ConstraintExtensions.AllocatingGCMemory(Is.Not));
            _now += 10.5d; // fading
            Assert.That(() => Step(Playing, None), ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        private void Say(int writer, string name, string text, ChatChannel channel = ChatChannel.All)
        {
            var message = new ChatMessage { Channel = channel, Writer = writer };
            message.SetText(text);
            _chat.Apply(message, name, _now);
        }

        private (Text name, Text text, RectTransform place) Row(int fromBottom)
        {
            var row = _part.List.GetChild(fromBottom);
            return (row.Find("Name").GetComponent<Text>(), row.Find("Text").GetComponent<Text>(), (RectTransform)row);
        }

        private sealed class Link : IChatLink
        {
            public readonly System.Collections.Generic.List<string> Sent = new System.Collections.Generic.List<string>();
            public bool Works;

            public int ClientId { get; set; }

            public bool Send(ChatMessage message)
            {
                if (Works)
                {
                    Sent.Add(message.Channel + ": " + message.TextString());
                }

                return Works;
            }
        }

        private sealed class Screen : IGameScreen
        {
            public void OnClosed()
            {
            }
        }
    }
}
