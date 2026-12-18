using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Game.Player;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// What other features hang on to (ADR 014): parts of the HUD, the one open screen, the F key, markers, and text fields.
    /// </summary>
    public class HudPartsTests
    {
        private static readonly HudFrame Alive = new HudFrame(null, null, true, true, 1f);

        private readonly List<Object> _created = new List<Object>();
        private RectTransform _under;
        private RectTransform _over;

        [SetUp]
        public void SetUp()
        {
            ClearAll();
            var hud = Track(new GameObject("HUD", typeof(RectTransform), typeof(Canvas)));
            _under = HudPartList.Layer("Under", (RectTransform)hud.transform);
            _over = HudPartList.Layer("Over", (RectTransform)hud.transform);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _created.Clear();
            ClearAll();
        }

        private static void ClearAll()
        {
            HudParts.Clear();
            GameScreens.Clear();
            Interactions.Clear();
            HudMarkers.Clear();
            MapActions.Clear();
            UiEvents.Clear();
            PlayerInputSampler.CloseScreens();
        }

        // ------------------------------------------------------------------ parts

        [Test]
        public void TheHud_HasAPlaceBelowAndAboveTheInventory()
        {
            var part = new Part();
            HudParts.Register(() => part);
            var hud = Track(new GameObject("GameHud")).AddComponent<GameHud>();
            hud.Build(null);
            var root = hud.transform;
            Assert.That(root.Find("Under").GetSiblingIndex(), Is.LessThan(root.Find("Inventory").GetSiblingIndex()));
            Assert.That(root.Find("Over").GetSiblingIndex(), Is.GreaterThan(root.Find("Inventory").GetSiblingIndex()));
            Assert.That(root.Find("Over").GetSiblingIndex(), Is.LessThan(root.Find("Damage0").GetSiblingIndex()));
            Assert.That(part.Context.Under.parent, Is.EqualTo(root.Find("Under")));
            Assert.That(part.Context.Over.parent, Is.EqualTo(root.Find("Over")));
            Assert.That(part.Context.Font, Is.Not.Null);
            Assert.That(part.Context.Icon("icon.nothing"), Is.Null);
            part.Dispose();
        }

        [Test]
        public void APartThatThrows_IsLoggedOnceHiddenAndOff_AndTheOthersGoOn()
        {
            var first = new Part();
            var broken = new Part { OnUpdate = () => throw new InvalidOperationException("boom") };
            var last = new Part();
            var parts = List(first, broken, last);
            Assert.That(parts.Count, Is.EqualTo(3));

            LogAssert.Expect(LogType.Error, new Regex("Part is switched off.*boom"));
            parts.Update(Alive);
            parts.Update(Alive);
            Assert.That((first.Updates, broken.Updates, last.Updates), Is.EqualTo((2, 1, 2)));
            Assert.That(broken.Disposed, Is.EqualTo(1));
            Assert.That(broken.Context.Under.gameObject.activeSelf || broken.Context.Over.gameObject.activeSelf, Is.False);
            Assert.That(first.Context.Over.gameObject.activeSelf);

            parts.Dispose();
            Assert.That((first.Disposed, broken.Disposed, last.Disposed), Is.EqualTo((1, 1, 1)));
        }

        [Test]
        public void APartThatCannotBeBuilt_IsLeftOut()
        {
            var broken = new Part { OnBuild = () => throw new InvalidOperationException("boom") };
            var good = new Part();
            LogAssert.Expect(LogType.Error, new Regex("a part is switched off.*nobody"));
            LogAssert.Expect(LogType.Error, new Regex("Part is switched off.*boom"));
            var parts = new HudPartList(new Func<IHudPart>[] { () => throw new InvalidOperationException("nobody"), () => broken, () => good },
                _under, _over, null, null);
            parts.Update(Alive);
            Assert.That((parts.Count, broken.Updates, good.Updates), Is.EqualTo((1, 0, 1)));
        }

        [Test]
        public void APartThatThrows_DoesNotLeaveItsScreenOpen()
        {
            var screen = new Screen();
            var parts = List(new Part
            {
                OnUpdate = () =>
                {
                    GameScreens.Open(screen);
                    throw new InvalidOperationException("boom");
                },
            });
            LogAssert.Expect(LogType.Error, new Regex("boom"));
            parts.Update(Alive);
            Assert.That(GameScreens.Current, Is.Null);
            Assert.That(PlayerInputSampler.ScreenOpen, Is.False, "else the player could never look around again");
            Assert.That(screen.Closed, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ screens

        [Test]
        public void OneScreenAtATime()
        {
            var map = new Screen();
            var chat = new Screen();
            GameScreens.Open(map);
            GameScreens.Open(map);
            Assert.That(((IGameScreen)map).StaysWhenDead, Is.False, "unless it says so");
            Assert.That(GameScreens.Current, Is.SameAs(map));
            Assert.That(PlayerInputSampler.ScreenOpen);

            GameScreens.Open(chat);
            Assert.That(GameScreens.Current, Is.SameAs(chat));
            Assert.That((map.Closed, chat.Closed), Is.EqualTo((1, 0)));
            GameScreens.Close(map, false);
            Assert.That(GameScreens.Current, Is.SameAs(chat), "only the open one can be closed");
            Assert.That(PlayerInputSampler.ScreenOpen);

            GameScreens.Close(chat, false);
            GameScreens.Close(chat, false);
            GameScreens.Close(null, false);
            Assert.That(GameScreens.Current, Is.Null);
            Assert.That(PlayerInputSampler.ScreenOpen, Is.False);
            Assert.That((map.Closed, chat.Closed), Is.EqualTo((1, 1)));
        }

        [Test]
        public void AScreenThatClosesUnderTheMenu_LeavesTheMenuOpen()
        {
            var menu = new object();
            var map = new Screen();
            GameScreens.Open(map);
            PlayerInputSampler.SetScreen(menu, true);
            GameScreens.Close(map, true);
            Assert.That(PlayerInputSampler.ScreenOpen);
            Assert.That(Cursor.lockState, Is.Not.EqualTo(CursorLockMode.Locked));
        }

        [Test]
        public void AScreenThatThrowsWhenItCloses_DoesNotStopTheNextOne()
        {
            var broken = new Screen { OnClose = () => throw new InvalidOperationException("boom") };
            var next = new Screen();
            GameScreens.Open(broken);
            LogAssert.Expect(LogType.Exception, new Regex("boom"));
            GameScreens.Open(next);
            Assert.That(GameScreens.Current, Is.SameAs(next));
        }

        // ------------------------------------------------------------------ the F key

        [Test]
        public void TheKeyF_GoesToLootFirst_ThenToTheNearest_ThenItIsFree()
        {
            var chest = new Use { Metres = 2f, Prompt = "chest" };
            var giver = new Use { Metres = 1f, Prompt = "giver" };
            Interactions.Register(chest);
            Interactions.Register(giver);

            Assert.That(Interactions.Find(true, Alive, out var prompt), Is.Null, "something on the ground takes it");
            Assert.That(prompt, Is.Empty);
            Assert.That(chest.Asked, Is.EqualTo(0));

            Assert.That(Interactions.Find(false, Alive, out prompt), Is.SameAs(giver));
            Assert.That(prompt, Is.EqualTo("giver"));
            giver.Metres = 3f;
            Assert.That(Interactions.Find(false, Alive, out prompt), Is.SameAs(chest));

            chest.Offers = giver.Offers = false;
            Assert.That(Interactions.Find(false, Alive, out prompt), Is.Null, "free for a mission");
            Assert.That(prompt, Is.Empty);

            chest.Offers = true;
            Assert.That(Interactions.Find(false, new HudFrame(null, null, false, false, 1f), out _), Is.Null, "dead");
        }

        [Test]
        public void APartSwitchedOff_NoLongerGetsTheKeyF_NorDrawsMarkers()
        {
            var broken = new UsablePart();
            var parts = new HudPartList(new Func<IHudPart>[] { () => broken }, _under, _over, null, null);
            Assert.That(Interactions.Find(false, Alive, out _), Is.SameAs(broken));

            LogAssert.Expect(LogType.Error, new Regex("UsablePart is switched off.*boom"));
            broken.Throws = true;
            parts.Update(Alive);
            Assert.That(Interactions.Find(false, Alive, out var prompt), Is.Null, "a part that is off does not answer F");
            Assert.That(prompt, Is.Empty);
            var markers = new List<HudMarker>();
            HudMarkers.Collect(markers);
            Assert.That(markers, Is.Empty);
        }

        [Test]
        public void AnInteractionThatThrows_IsNotAskedAgain()
        {
            Interactions.Register(new Use { OnAsked = () => throw new InvalidOperationException("boom") });
            var good = new Use { Metres = 1f, Prompt = "good" };
            Interactions.Register(good);
            LogAssert.Expect(LogType.Error, new Regex("Use is switched off.*boom"));
            Assert.That(Interactions.Find(false, Alive, out _), Is.SameAs(good));
            Assert.That(Interactions.Find(false, Alive, out _), Is.SameAs(good));
        }

        // ------------------------------------------------------------------ markers and the map

        [Test]
        public void Markers_ComeFromEverySource_AndOneThatThrowsIsTakenOut()
        {
            var a = new Source { Label = "a" };
            var b = new Source { Label = "b" };
            HudMarkers.Add(a);
            HudMarkers.Add(new Source());
            HudMarkers.Add(b);
            HudMarkers.Add(b);
            var markers = new List<HudMarker> { new HudMarker { Label = "old" } };
            LogAssert.Expect(LogType.Error, new Regex("Source are switched off"));
            HudMarkers.Collect(markers);
            Assert.That(markers.ConvertAll(m => m.Label), Is.EqualTo(new[] { "a", "b" }));

            HudMarkers.Remove(a);
            HudMarkers.Collect(markers);
            Assert.That(markers.ConvertAll(m => m.Label), Is.EqualTo(new[] { "b" }));
            HudMarkers.Remove(b);
            HudMarkers.Collect(markers);
            Assert.That(markers, Is.Empty);
            Assert.That(MapActions.All, Is.Empty);
        }

        // ------------------------------------------------------------------ typing

        [Test]
        public void WhileSomebodyTypes_WasdAreLetters()
        {
            var sampler = Track(new GameObject("input")).AddComponent<PlayerInputSampler>();
            var (one, two) = (new object(), new object());
            GameScreens.Open(new Screen());
            Assert.That(sampler.WalksWithKeys, "with a screen open the player can walk");
            PlayerInputSampler.SetTyping(one, true);
            PlayerInputSampler.SetTyping(two, true);
            PlayerInputSampler.SetTyping(one, false);
            Assert.That(PlayerInputSampler.Typing, "the other field still has the focus");
            Assert.That(sampler.WalksWithKeys, Is.False);

            PlayerInputSampler.SetTyping(two, false);
            Assert.That(PlayerInputSampler.Typing, Is.False);
            Assert.That(sampler.WalksWithKeys);
            Assert.That(PlayerInputSampler.TypedThisFrame, "the Escape that ended it does not close the screen as well");

            PlayerInputSampler.SetTyping(one, true);
            PlayerInputSampler.CloseScreens();
            Assert.That(PlayerInputSampler.Typing || PlayerInputSampler.TypedThisFrame, Is.False);
        }

        [Test]
        public void AFieldThatIsHidden_DoesNotTypeAnyMore()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var field = UiKit.Field("Line", _over, "Say something", "abc", 120, font);
            Assert.That(field.text, Is.EqualTo("abc"));
            Assert.That(field.characterLimit, Is.EqualTo(120));
            field.SetTyping(true);
            Assert.That(PlayerInputSampler.Typing);
            _over.gameObject.SetActive(false); // the player died: its screen is closed
            Assert.That(PlayerInputSampler.Typing, Is.False);

            _over.gameObject.SetActive(true);
            field.SetTyping(true);
            Object.DestroyImmediate(field.gameObject);
            Assert.That(PlayerInputSampler.Typing, Is.False);
        }

        [Test]
        public void AFieldTells_WhatWasSent()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var field = UiKit.Field("Line", _over, string.Empty, "hello", 120, font);
            var sent = string.Empty;
            field.Submitted += text => sent = text;
            field.SetTyping(true);
            field.onSubmit.Invoke(field.text);
            field.onEndEdit.Invoke(field.text);
            Assert.That(sent, Is.EqualTo("hello"));
            Assert.That(PlayerInputSampler.Typing, Is.False);
        }

        // ------------------------------------------------------------------ buttons

        [Test]
        public void TheEventSystem_IsOnWhileAnybodyNeedsIt_AndThereIsOneOnly()
        {
            var (menu, chat) = (new object(), new object());
            UiEvents.Need(menu, false);
            Assert.That(GameObject.Find("UiEvents"), Is.Null, "nobody needed it yet");
            UiEvents.Need(chat, true);
            var events = Track(GameObject.Find("UiEvents"));
            Assert.That(events, Is.Not.Null);
            Assert.That(events.GetComponent<EventSystem>().sendNavigationEvents, Is.False);

            UiEvents.Need(menu, true);
            UiEvents.Need(menu, true);
            UiEvents.Need(menu, false);
            Assert.That(UiEvents.IsOn, "the menu closed, the chat is still open");
            Assert.That(GameObject.Find("UiEvents"), Is.SameAs(events));
            UiEvents.Need(chat, false);
            Assert.That(UiEvents.IsOn, Is.False, "off during play");
            UiEvents.Need(chat, true);
            Assert.That(events.activeSelf, "the same one again");
        }

        [Test]
        public void ACanvas_OnTheHudKeepsItsScale_AndOneAloneHasItsOwn()
        {
            var onHud = UiKit.Canvas("Panel", 20, _over);
            Assert.That(onHud.sortingOrder, Is.EqualTo(20));
            Assert.That(onHud.GetComponent<GraphicRaycaster>(), Is.Not.Null);
            Assert.That(onHud.GetComponent<CanvasScaler>(), Is.Null);

            var alone = UiKit.Canvas("Menu", 50, Track(new GameObject("Owner")).transform);
            Assert.That(alone.sortingOrder, Is.EqualTo(50));
            Assert.That(alone.GetComponent<GraphicRaycaster>(), Is.Not.Null);
            Assert.That(alone.GetComponent<CanvasScaler>().screenMatchMode, Is.EqualTo(CanvasScaler.ScreenMatchMode.Expand));
        }

        [Test]
        public void AButton_DoesWhatItSays()
        {
            var pressed = 0;
            var button = UiKit.Button("Invite", _over, UiKit.Main, null, () => pressed++);
            Assert.That(button.image.raycastTarget);
            button.onClick.Invoke();
            Assert.That(pressed, Is.EqualTo(1));
            Assert.That(UiKit.Button("Kick", _over, UiKit.Plain, null, () => pressed++, false).interactable, Is.False);
        }

        // ------------------------------------------------------------------ fixtures

        private T Track<T>(T made) where T : Object
        {
            _created.Add(made);
            return made;
        }

        private HudPartList List(params Part[] parts) =>
            new HudPartList(Array.ConvertAll<Part, Func<IHudPart>>(parts, p => () => p), _under, _over, null, null);

        private sealed class Part : IHudPart
        {
            public Action OnBuild;
            public Action OnUpdate;
            public HudContext Context;
            public int Updates;
            public int Disposed;

            public void Build(HudContext context)
            {
                Context = context;
                OnBuild?.Invoke();
            }

            public void Update(in HudFrame frame)
            {
                Updates++;
                OnUpdate?.Invoke();
            }

            public void Dispose() => Disposed++;
        }

        private sealed class Screen : IGameScreen
        {
            public Action OnClose;
            public int Closed;

            public void OnClosed()
            {
                Closed++;
                OnClose?.Invoke();
            }
        }

        /// <summary>Like the trade screen: a part that registers itself for the F key and the compass when it is built.</summary>
        private sealed class UsablePart : IHudPart, IInteraction, IMarkerSource
        {
            public bool Throws;

            public void Build(HudContext context)
            {
                Interactions.Register(this);
                HudMarkers.Add(this);
            }

            public void Update(in HudFrame frame)
            {
                if (Throws)
                {
                    throw new InvalidOperationException("boom");
                }
            }

            public void Dispose()
            {
            }

            public bool TryOffer(in HudFrame frame, out string prompt, out float metres)
            {
                (prompt, metres) = ("use", 1f);
                return true;
            }

            public void Press(in HudFrame frame)
            {
            }

            public void AddMarkers(List<HudMarker> into) => into.Add(new HudMarker { Label = "here" });
        }

        private sealed class Use : IInteraction
        {
            public bool Offers = true;
            public float Metres;
            public string Prompt;
            public Action OnAsked;
            public int Asked;

            public bool TryOffer(in HudFrame frame, out string prompt, out float metres)
            {
                Asked++;
                prompt = Prompt;
                metres = Metres;
                OnAsked?.Invoke();
                return Offers;
            }

            public void Press(in HudFrame frame)
            {
            }
        }

        private sealed class Source : IMarkerSource
        {
            public string Label;

            public void AddMarkers(List<HudMarker> into) =>
                into.Add(new HudMarker { Label = Label ?? throw new InvalidOperationException("boom") });
        }
    }
}
