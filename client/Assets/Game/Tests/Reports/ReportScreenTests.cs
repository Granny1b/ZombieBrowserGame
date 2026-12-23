using System;
using System.Collections.Generic;
using System.Linq;
using Game.Account;
using Game.Chat.UI;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Reports;
using Game.Core;
using Game.Net;
using Game.Player;
using Game.Reports;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.Tests.Reports
{
    /// <summary>F8 (ADR 041): no picture without the key, nothing sent that the player has not seen.</summary>
    public sealed class ReportScreenTests : IApiHttp, ILoginStore
    {
        private static readonly byte[] Jpg = { 0xFF, 0xD8, 1, 2, 3 };

        private readonly List<(string Route, object Body, Action<int, string> Answer)> _sent =
            new List<(string, object, Action<int, string>)>();

        private AccountClient _account;
        private ReportScreen _screen;
        private Action _taken;
        private Action<byte[], Texture2D> _ready;
        private int _pictures;
        private string _token = string.Empty;

        void IApiHttp.Get(string route, string bearer, Action<int, string> answer) => _sent.Add((route, null, answer));

        void IApiHttp.Post(string route, string bearer, object body, Action<int, string> answer, float seconds)
        {
            Assert.That(seconds, Is.EqualTo(route == ApiRoutes.Reports ? ReportScreen.UploadSeconds : ApiHttp.TimeoutSeconds), route);
            _sent.Add((route, body, answer));
        }

        string ILoginStore.Read() => _token;

        void ILoginStore.Write(string refreshToken) => _token = refreshToken;

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _pictures = 0;
            _account = new AccountClient(this, this, "1");
            _screen = new GameObject("Report").AddComponent<ReportScreen>();
            _screen.Use(_account, () => null, (taken, ready) =>
            {
                _pictures++;
                (_taken, _ready) = (taken, ready);
            });
        }

        [TearDown]
        public void TearDown()
        {
            _screen.Step(false, true); // in the editor nobody calls OnDestroy
            Object.DestroyImmediate(_screen.gameObject);
            foreach (var events in Resources.FindObjectsOfTypeAll<EventSystem>())
            {
                Object.DestroyImmediate(events.gameObject);
            }

            AccountMenu.Report = null;
            PlayerInputSampler.CloseScreens();
        }

        private void LogIn()
        {
            _account.LogIn("Sam", "a long password", _ => { });
            Answer(200, new AuthResponse { accountId = "a1", name = "Sam", accessToken = "x", refreshToken = "y" });
        }

        private void Answer(int status, object body)
        {
            var call = _sent[0];
            _sent.RemoveAt(0);
            call.Answer(status, JsonUtility.ToJson(body));
        }

        private void Press() => _screen.Step(true, false);

        /// <summary>F8, and the picture is there.</summary>
        private void Open()
        {
            Press();
            _taken();
            _ready(Jpg, new Texture2D(16, 9));
        }

        private Button Find(string name) => _screen.GetComponentsInChildren<Button>().Single(b => b.name == name);

        private void Write(string text) => _screen.GetComponentInChildren<UiTextField>().text = text;

        private bool Says(string text) => _screen.GetComponentsInChildren<Text>().Any(t => t.text.Contains(text));

        [Test]
        public void WithoutTheKeyOrALogin_NoPictureIsTaken()
        {
            Press();
            _screen.Open(null);
            Assert.That(_pictures, Is.Zero, "not logged in: nobody would take it");
            LogIn();
            _screen.Step(false, true);
            _screen.Step(false, false);
            Assert.That(_pictures, Is.Zero);
            Press();
            Assert.That(_pictures, Is.EqualTo(1));
            Press();
            Assert.That(_pictures, Is.EqualTo(1), "one at a time");
            Assert.That(_screen.IsOpen, Is.False, "the picture first: the screen must not be in it");
            _taken();
            Assert.That(_screen.IsOpen, Is.True);
            Press();
            Assert.That(_pictures, Is.EqualTo(1));
            Assert.That(_sent, Is.Empty, "nothing leaves this computer by itself");
        }

        [Test]
        public void WhileSomebodyTypes_TheKeyDoesNothing()
        {
            LogIn();
            PlayerInputSampler.SetTyping(this, true);
            Press();
            PlayerInputSampler.SetTyping(this, false);
            Press(); // the same frame: that key was still for the text
            Assert.That(_pictures, Is.Zero);
        }

        [Test]
        public void TheReport_HasTheTextAndThePictureThePlayerSaw()
        {
            LogIn();
            Press();
            _taken();
            Write("The door at bob@example.org is stuck");
            Find("Send").onClick.Invoke();
            Assert.That(_sent, Is.Empty, "the picture is not to be seen yet");
            Assert.That(Find("Send").interactable, Is.False);
            _ready(Jpg, new Texture2D(16, 9));
            Assert.That(_screen.GetComponentInChildren<RawImage>().texture, Is.Not.Null);
            Assert.That(Says(ReportScreen.About), Is.True);
            Find("Send").onClick.Invoke();
            Find("Send").onClick.Invoke();
            Assert.That(_sent.Count, Is.EqualTo(1));
            Assert.That(_sent[0].Route, Is.EqualTo(ApiRoutes.Reports));
            var request = (ReportRequest)_sent[0].Body;
            Assert.That(request.text, Is.EqualTo("The door at [e-mail] is stuck"));
            Assert.That(Convert.FromBase64String(request.picture), Is.EqualTo(Jpg));
            Assert.That(request.build, Does.Contain(Application.version));
            Assert.That(request.contentHash, Is.EqualTo(StableHash.Format(SharedContent.Hash)));
            Answer(201, new ReportResponse { id = "r1" });
            Assert.That(Says(ReportScreen.Thanks), Is.True);
            _screen.Step(false, true);
            Assert.That(_screen.IsOpen, Is.False);
            Open();
            Assert.That(_screen.GetComponentInChildren<UiTextField>().text, Is.Empty);
        }

        [Test]
        public void WithoutTheTick_NoPictureIsSent()
        {
            LogIn();
            Press();
            _taken();
            Find("Picture").onClick.Invoke();
            Assert.That(Find("Send").interactable, Is.True, "nothing to wait for");
            _ready(Jpg, new Texture2D(16, 9));
            Assert.That(Says("The picture is not sent."), Is.True);
            Write("No picture of this");
            Find("Send").onClick.Invoke();
            Assert.That(((ReportRequest)_sent[0].Body).picture, Is.Empty);
        }

        [Test]
        public void APictureThatFailed_OrIsTooLarge_IsNotSent([Values(true, false)] bool isTooLarge)
        {
            LogIn();
            Press();
            _taken();
            _ready(isTooLarge ? new byte[ReportRules.MaxPictureBytes + 1] : null, isTooLarge ? new Texture2D(16, 9) : null);
            Assert.That(Says("There is no picture."), Is.True);
            Write("Still a report");
            Find("Send").onClick.Invoke();
            Assert.That(((ReportRequest)_sent[0].Body).picture, Is.Empty);
        }

        [Test]
        public void WithoutAWord_NothingIsSent()
        {
            LogIn();
            Open();
            Write("  \n ");
            Find("Send").onClick.Invoke();
            Assert.That(_sent, Is.Empty);
            Assert.That(Says("Write in a sentence"), Is.True);
        }

        [Test]
        public void WhatWasWritten_StaysWhenItDidNotArrive_AndWhenTheScreenIsClosed()
        {
            LogIn();
            Open();
            Write("The map is black");
            Find("Send").onClick.Invoke();
            Answer(429, new ApiErrorResponse { code = ApiErrorCodes.TooManyRequests });
            Assert.That(Says("Try again later."), Is.True);
            Find("Send").onClick.Invoke();
            var id = ((ReportRequest)_sent[0].Body).id;
            Assert.That(Guid.Parse(id), Is.Not.EqualTo(Guid.Empty));
            _sent[0].Answer(0, string.Empty);
            _sent.Clear();
            Assert.That(Says(ReportScreen.TryWithout), Is.True);
            Assert.That(Find("Send").interactable, Is.True);
            Find("Picture").onClick.Invoke();
            Find("Send").onClick.Invoke();
            Assert.That((((ReportRequest)_sent[0].Body).id, ((ReportRequest)_sent[0].Body).picture), Is.EqualTo((id, string.Empty)), "still the same report");
            _sent[0].Answer(0, string.Empty);
            _sent.Clear();
            Assert.That(Says(ReportScreen.TryWithout), Is.False, "there was none");
            Assert.That(Says("No answer"), Is.True);
            _screen.Step(false, true);
            Assert.That(PlayerInputSampler.ScreenOpen, Is.False);
            Open();
            Assert.That(_screen.GetComponentInChildren<UiTextField>().text, Is.EqualTo("The map is black"));
            Find("Send").onClick.Invoke();
            Assert.That(((ReportRequest)_sent[0].Body).id, Is.Not.EqualTo(id), "another picture: another report");
        }

        [Test]
        public void ALatePicture_IsNotForTheNextReport()
        {
            LogIn();
            Press();
            _taken();
            var late = _ready;
            _screen.Step(false, true);
            Press();
            _taken();
            var texture = new Texture2D(16, 9);
            late(Jpg, texture);
            Assert.That(texture == null, Is.True, "thrown away");
            Assert.That(Find("Send").interactable, Is.False);
        }

        [Test]
        public void TheChatAndThePausePage_AreNotInThePicture()
        {
            LogIn();
            var hud = new GameObject("Hud", typeof(RectTransform)).AddComponent<GameHud>();
            var chats = new[] { "Under", "Over" }.Select(name =>
            {
                var layer = new GameObject(name, typeof(RectTransform));
                layer.transform.SetParent(hud.transform, false);
                var chat = new GameObject(nameof(ChatPart), typeof(RectTransform));
                chat.transform.SetParent(layer.transform, false);
                return chat;
            }).ToArray();
            var page = new GameObject("Page");
            try
            {
                _screen.Open(page);
                Assert.That(chats.Append(page).Select(o => o.GetComponent<CanvasGroup>().alpha), Is.All.EqualTo(0f));
                _taken();
                Assert.That(chats.Append(page).Select(o => o.GetComponent<CanvasGroup>().alpha), Is.All.EqualTo(1f));
            }
            finally
            {
                Object.DestroyImmediate(hud.gameObject);
                Object.DestroyImmediate(page);
            }
        }

        [Test]
        public void EscapeInTheReport_LeavesTheSettingsUnderItOpen()
        {
            LogIn();
            SettingsScreen.Open();
            var settings = Resources.FindObjectsOfTypeAll<SettingsScreen>().Single();
            try
            {
                Open();
                settings.Step(true);
                _screen.Step(false, true);
                Assert.That((_screen.IsOpen, SettingsScreen.IsOpen), Is.EqualTo((false, true)));
                settings.Step(true);
                Assert.That(SettingsScreen.IsOpen, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(settings.gameObject);
            }
        }

        [Test]
        public void TheText_HasAsManyCharactersAsTheApiTakes()
        {
            LogIn();
            Open();
            Assert.That(_screen.GetComponentInChildren<UiTextField>().characterLimit, Is.EqualTo(ReportRules.MaxTextLength));
            Write(string.Concat(Enumerable.Repeat("a@b.co ", 142)));
            Find("Send").onClick.Invoke();
            Assert.That(((ReportRequest)_sent[0].Body).text.Length, Is.LessThanOrEqualTo(ReportRules.MaxTextLength));
        }

        [TestCase(1920, 1080, 1280, 720)]
        [TestCase(3840, 2160, 1280, 720)]
        [TestCase(1000, 600, 1000, 600)]
        [TestCase(3440, 1440, 1280, 536)]
        [TestCase(1080, 1920, 405, 720)]
        [TestCase(5000, 1, 1280, 1)]
        public void ThePicture_IsAsLargeAsAllowed_AndKeepsItsShape(int width, int height, int wide, int high) =>
            Assert.That(ReportPicture.SizeOf(width, height), Is.EqualTo(new Vector2Int(wide, high)));

        /// <summary>The worst picture there is still fits at the lowest quality, and the biggest report into the API's limit.</summary>
        [Test]
        public void EvenTheWorstPicture_Fits()
        {
            var texture = new Texture2D(ReportPicture.Width, ReportPicture.Height, TextureFormat.RGBA32, false);
            var random = new System.Random(41);
            var noise = new byte[ReportPicture.Width * ReportPicture.Height * 4];
            random.NextBytes(noise);
            texture.LoadRawTextureData(noise);
            var jpg = texture.EncodeToJPG(20);
            Object.DestroyImmediate(texture);
            Debug.Log($"noise at quality 20: {jpg.Length / 1024} KB");
            var request = ReportFacts.With(new ReportRequest { log = new string('"', ReportRules.MaxLogLength) }, new string('"', 1000), new byte[ReportRules.MaxPictureBytes]);
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(JsonUtility.ToJson(request)), Is.LessThan(ReportRules.MaxBodyBytes));
            Assert.That(ReportPicture.Fits(jpg), Is.True);
        }

        [TestCase("Chrome 131.0.0.0", "Chrome 131")]
        [TestCase("Firefox 133.0", "Firefox 133")]
        [TestCase("Safari", "Safari")]
        public void TheBrowsersNumber_IsNotTakenForAnAddress(string name, string sent)
        {
            Assert.That(ReportFacts.Browser(name), Is.EqualTo(sent));
            Assert.That(ReportCleaner.Clean(sent), Is.EqualTo(sent));
        }
    }
}
