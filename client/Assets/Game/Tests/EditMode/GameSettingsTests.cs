using System.Linq;
using System.Reflection;
using Game.Core;
using Game.Player;
using Game.UI;
using Game.Zombies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace Game.Tests.EditMode
{
    /// <summary>The player's settings (ADR 035): what is stored, its limits, and what the picture levels do.</summary>
    public sealed class GameSettingsTests
    {
        [SetUp]
        public void SetUp() => GameSettings.UseUnsaved(new GameSettings());

        [TearDown]
        public void TearDown()
        {
            PictureSettings.End();
            foreach (var screen in Resources.FindObjectsOfTypeAll<SettingsScreen>()) Object.DestroyImmediate(screen.gameObject);
            foreach (var events in Resources.FindObjectsOfTypeAll<EventSystem>()) Object.DestroyImmediate(events.gameObject);
            UiEvents.Clear();
            PlayerInputSampler.CloseScreens();
            GameSettings.UseUnsaved(new GameSettings());
        }

        [Test]
        public void WhatIsStored_ComesBack()
        {
            var text = new GameSettings
            {
                mouseSpeed = 2.5f, scopeSpeed = 0.4f, invert = true, volume = 0.35f, picture = 2, sharpness = 85, screenEffects = false, showFrameRate = true, vsync = true,
            }.ToString();
            Assert.That(GameSettings.Parse(text).ToString(), Is.EqualTo(text));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not json")]
        [TestCase("{\"mouseSpeed\":")]
        [TestCase("[1,2]")]
        [TestCase("null")]
        [TestCase("{}")]
        [TestCase("{\"version\":0}")]
        public void ABrokenOrEmptyText_GivesTheDefaults(string text) =>
            Assert.That(GameSettings.Parse(text).ToString(), Is.EqualTo(new GameSettings().ToString()));

        [Test]
        public void ATextOfANewerGame_KeepsWhatThisOneKnows()
        {
            var settings = GameSettings.Parse("{\"version\":7,\"mouseSpeed\":2,\"picture\":9,\"smell\":3}");
            Assert.That((settings.version, settings.mouseSpeed, settings.Picture), Is.EqualTo((GameSettings.CurrentVersion, 2f, PictureLevel.Medium)));
        }

        [Test]
        public void AValueOfAnotherKind_IsWithinTheLimits()
        {
            var settings = GameSettings.Parse("{\"mouseSpeed\":\"fast\",\"volume\":[],\"picture\":\"best\",\"invert\":7}");
            Assert.That(settings.mouseSpeed, Is.InRange(GameSettings.SpeedLeast, GameSettings.SpeedMost));
            Assert.That(settings.volume, Is.InRange(0f, 1f));
        }

        [Test]
        public void EveryValue_StaysWithinItsLimits()
        {
            var low = GameSettings.Parse("{\"mouseSpeed\":-3,\"scopeSpeed\":0,\"volume\":-1,\"sharpness\":5,\"picture\":-1}");
            Assert.That((low.mouseSpeed, low.scopeSpeed, low.volume, low.sharpness, low.Picture), Is.EqualTo((0.1f, 0.1f, 0f, 60, PictureLevel.Medium)));
            var high = GameSettings.Parse("{\"mouseSpeed\":1e30,\"scopeSpeed\":99,\"volume\":7,\"sharpness\":500}");
            Assert.That((high.mouseSpeed, high.scopeSpeed, high.volume, high.sharpness), Is.EqualTo((4f, 4f, 1f, 100)));
            GameSettings.Change(s => s.mouseSpeed = float.NaN);
            Assert.That(GameSettings.Active.mouseSpeed, Is.EqualTo(1f));
        }

        [Test]
        public void AChange_IsTold_AndResetTakesItBack()
        {
            var told = 0;
            void Count() => told++;
            GameSettings.Changed += Count;
            GameSettings.Change(s => s.volume = 0.5f);
            Assert.That(GameSettings.Active.LoudnessOf(SoundGroup.Effects), Is.EqualTo(0.25f).Within(1e-4f));
            GameSettings.Reset();
            GameSettings.Changed -= Count;
            Assert.That(told, Is.EqualTo(2));
            Assert.That(GameSettings.Active.ToString(), Is.EqualTo(new GameSettings().ToString()));
            Assert.That(GameSettings.Active.LoudnessOf(SoundGroup.Effects), Is.EqualTo(1f));
        }

        [Test]
        public void TheScope_HasItsOwnMouseSpeed_OnTopOfTheOther()
        {
            var settings = new GameSettings { mouseSpeed = 2f, scopeSpeed = 0.5f };
            Assert.That(settings.SpeedAt(0f), Is.EqualTo(2f));
            Assert.That(settings.SpeedAt(1f), Is.EqualTo(1f));
            Assert.That(new GameSettings().SpeedAt(0.3f), Is.EqualTo(1f), "the default is exactly the game's own");
        }

        [TestCase(3f, false, -3f)]
        [TestCase(-3f, false, 3f)]
        [TestCase(3f, true, 3f)]
        [TestCase(-3f, true, -3f)]
        public void TheMouse_LooksTheOtherWayUp_OnlyWhenAskedTo(float mouseUp, bool invert, float pitch) =>
            Assert.That(PlayerInputSampler.PitchFrom(mouseUp, invert), Is.EqualTo(pitch), "the pitch counts down as positive");

        [Test]
        public void Medium_IsTheBuildsPicture_AndTheOthersDiffer()
        {
            var build = new PictureValues { RenderScale = 0.8f, DetailBias = 2f, ShadowMap = 2048 };
            Assert.That(PictureValues.Of(new GameSettings(), build), Is.EqualTo(build));
            var low = PictureValues.Of(new GameSettings { picture = 0 }, build);
            var high = PictureValues.Of(new GameSettings { picture = 2 }, build);
            Assert.That(low.RenderScale < 0.8f && low.DetailBias < 2f && low.ShadowMap == 1024);
            Assert.That(high.RenderScale > 0.8f && high.DetailBias > 2f && high.ShadowMap == 4096);
            Assert.That(PictureValues.Of(new GameSettings { picture = 0, sharpness = 90 }, build).RenderScale, Is.EqualTo(0.9f).Within(1e-5f), "the player's own sharpness counts");
        }

        [Test]
        public void TheBuildsRenderSettings_AreNeverWrittenTo_AndComeBack()
        {
            var build = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
            Assume.That(build, Is.Not.Null);
            var (before, bias) = (EditorJsonUtility.ToJson(build), QualitySettings.lodBias);
            PictureSettings.Begin();
            Assert.That(QualitySettings.renderPipeline, Is.SameAs(build), "nothing is copied for the defaults");
            GameSettings.Change(s => s.picture = (int)PictureLevel.Low);
            var used = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
            Assert.That(used, Is.Not.SameAs(build));
            Assert.That(used.renderScale, Is.LessThan(build.renderScale));
            Assert.That(used.shadowDistance, Is.EqualTo(build.shadowDistance), "or the sun shines through walls");
            Assert.That(used.supportsMainLightShadows, Is.True);
            Assert.That(QualitySettings.lodBias, Is.LessThan(bias));
            GameSettings.Reset();
            Assert.That(QualitySettings.renderPipeline, Is.SameAs(build));
            Assert.That(QualitySettings.lodBias, Is.EqualTo(bias));
            GameSettings.Change(s => s.picture = (int)PictureLevel.High);
            PictureSettings.End();
            Assert.That(QualitySettings.renderPipeline, Is.SameAs(build));
            Assert.That(QualitySettings.lodBias, Is.EqualTo(bias));
            Assert.That(EditorJsonUtility.ToJson(build), Is.EqualTo(before));
        }

        [Test]
        public void Zombies_CostLessOnLow_ButThoseNextToThePlayerMoveInFull()
        {
            var medium = ZombieLookSettings.Active;
            var text = EditorJsonUtility.ToJson(medium);
            GameSettings.Change(s => s.picture = (int)PictureLevel.Low);
            var low = ZombieLookSettings.Active;
            Assert.That(low, Is.SameAs(ZombieLookSettings.Active), "one copy, not one per frame");
            Assert.That(low.FullMotionCount, Is.InRange(4, medium.FullMotionCount - 1));
            Assert.That(low.FullMotionDistance, Is.GreaterThan(12f));
            Assert.That(low.BakesPerFrame < medium.BakesPerFrame && low.ShadowCount < medium.ShadowCount && low.DetailDistances[0] < medium.DetailDistances[0]);
            GameSettings.Change(s => s.picture = (int)PictureLevel.High);
            Assert.That(ZombieLookSettings.Active.FullMotionCount, Is.GreaterThan(medium.FullMotionCount));
            GameSettings.Reset();
            Assert.That(ZombieLookSettings.Active, Is.SameAs(medium));
            Assert.That(EditorJsonUtility.ToJson(medium), Is.EqualTo(text), "the asset is not touched");
        }

        [Test]
        public void ThePage_ChangesWhatItSays()
        {
            SettingsScreen.Open();
            Assert.That(SettingsScreen.IsOpen && SettingsScreen.HasEscape && PlayerInputSampler.ScreenOpen, Is.True);
            Page<Slider>("Mouse speed").value = 25;
            Page<Slider>("Volume").value = 0;
            Page<Button>("Mouse up looks down").onClick.Invoke();
            Page<Button>("Screen effects").onClick.Invoke();
            Page<Button>("Low").onClick.Invoke();
            var now = GameSettings.Active;
            Assert.That((now.mouseSpeed, now.volume, now.invert, now.screenEffects, now.Picture), Is.EqualTo((2.5f, 0f, true, false, PictureLevel.Low)));
            Page<Slider>("Sharpness").value = 18;
            Assert.That(now.sharpness, Is.EqualTo(90));
            Page<Button>("Medium").onClick.Invoke();
            Assert.That(now.sharpness, Is.EqualTo(0), "each level has its own");
            Page<Button>("Reset").onClick.Invoke();
            Assert.That(GameSettings.Active.ToString(), Is.EqualTo(new GameSettings().ToString()));
            Assert.That(Page<Slider>("Mouse speed").value, Is.EqualTo(10f));
            Page<Button>("Back").onClick.Invoke();
            Assert.That(SettingsScreen.IsOpen || PlayerInputSampler.ScreenOpen, Is.False);
            Assert.That(SettingsScreen.HasEscape, Is.True, "still in this frame: the pause menu must not take it too");
        }

        [Test]
        public void TheFullScreenButton_SaysWhatWasAsked_ThenWhatIsTrue()
        {
            SettingsScreen.Open();
            var page = Resources.FindObjectsOfTypeAll<SettingsScreen>().Single();
            var words = new System.Func<string>(() => Page<Button>("Full screen").GetComponentInChildren<Text>().text);
            var before = words();
            var after = before == "On" ? "Off" : "On";
            page.Window(before != "On"); // Alt+Enter
            Assert.That(words(), Is.EqualTo(after));
            page.Window(before == "On");
            Assert.That(words(), Is.EqualTo(before));
        }

        [Test]
        public void TheVolume_DoesNotDecideWhichSoundIsHeard()
        {
            var type = typeof(GameAudio).Assembly.GetType("Game.Core.GameAudioHost");
            var host = new GameObject("Audio").AddComponent(type);
            try
            {
                const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                if (host.transform.childCount == 0) type.GetMethod("Awake", any).Invoke(host, null);
                var begin = type.GetMethod("Begin", any);
                object Play(float volume) => begin.Invoke(host, new object[] { null, null, Vector3.zero, null, true, volume, 1f, 1f, 50f, 0, 0f });
                GameSettings.Change(s => s.volume = 0.1f);
                for (var i = 0; i < GameAudio.VoiceCount; i++) Play(0.8f);
                Assert.That(Play(0.3f), Is.EqualTo(default(GameAudio.Voice)), "all voices are louder than this one");
                Assert.That(Play(1f), Is.Not.EqualTo(default(GameAudio.Voice)));
            }
            finally
            {
                Object.DestroyImmediate(host.gameObject);
            }
        }

        private static T Page<T>(string name)
            where T : Component => Resources.FindObjectsOfTypeAll<T>().Single(c => c.name == name && c.gameObject.activeInHierarchy);
    }
}
