using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Game.Net;
using Game.Weather;
using Game.Weather.Server;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.Weather
{
    /// <summary>The server's clock and what an admin may do with it (ADR 048 D3, D5), and the map's weather profiles (D4).</summary>
    public sealed class DayServiceTests
    {
        private const uint Second = NetworkTimings.ServerTickRate;

        private readonly List<Object> _made = new List<Object>();
        private double _real;
        private DayProfile _day;

        [SetUp]
        public void SetUp()
        {
            _real = 5000.0;
            _day = Make<DayProfile>();
        }

        [TearDown]
        public void TearDown()
        {
            _made.ForEach(Object.DestroyImmediate);
            _made.Clear();
        }

        private T Make<T>() where T : ScriptableObject
        {
            var made = ScriptableObject.CreateInstance<T>();
            _made.Add(made);
            return made;
        }

        private DayService Service(string arguments = "-time auto", uint tick = 300)
        {
            var service = new DayService(_day, DayLaunchOptions.Parse(arguments.Split(' ')), () => _real);
            service.Tick(tick);
            return service;
        }

        private static WorldSettingResult Set(DayService service, WorldSettingId id, int value, byte extra = DayChoices.GoesOn, int seconds = 10, bool automatic = false) =>
            Set(service, id, value, out _, extra, seconds, automatic);

        private static WorldSettingResult Set(DayService service, WorldSettingId id, int value, out string what, byte extra = DayChoices.GoesOn, int seconds = 10, bool automatic = false) =>
            service.Controls.Single(control => control.Id == id).Set(
                new WorldSettingRequest { Setting = id, Value = (ushort)value, Strength = extra, Seconds = (ushort)seconds, Automatic = automatic }, out what);

        [Test]
        public void WithoutTheOption_NothingIsSaid_AndNothingCanBeChanged()
        {
            var service = Service("game");
            Assert.That((service.Mode, service.State.Revision), Is.EqualTo((WeatherMode.Off, (ushort)0)));
            foreach (var control in service.Controls)
            {
                Assert.That(Set(service, control.Id, 1), Is.EqualTo(WorldSettingResult.Off), control.Id.ToString());
            }
        }

        [Test]
        public void ByItself_ItFollowsTheRealClock_AndARestartGoesOn()
        {
            var first = Service();
            var tick = 300 + 25 * 60 * Second;
            _real += 25;
            first.Tick(tick);
            var second = Service(tick: 7);
            Assert.That(DayStateTests.Apart(first.State.At(tick), second.State.At(7)), Is.LessThan(0.1));
            Assert.That(first.State.Held, Is.False);
            Assert.That(first.State.Revision, Is.EqualTo(1), "nothing is sent while it runs");
        }

        [Test]
        public void AFixedTime_StandsStill_UntilAnAdminLetsGo()
        {
            var service = Service("-time 21:30");
            Assert.That(service.State.At(999999), Is.EqualTo(21.5 * 60).Within(0.05));
            Assert.That(service.State.Held && !service.State.Runs);
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 0, seconds: 60, automatic: true), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(!service.State.Held && service.State.Runs);
            var there = 300 + 60 * Second;
            _real += 1;
            Assert.That(DayStateTests.Apart(service.State.At(there), Service(tick: there).State.At(there)), Is.LessThan(0.1), "it is where the real clock has it");
        }

        [Test]
        public void AnAdmin_SetsTheTime_AndItGoesOnOrStandsStill()
        {
            var service = Service();
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 23, out var what, seconds: 20), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(what, Is.EqualTo("time of day 23:00 over 20 s, going on from there"));
            Assert.That(service.State.Held && service.State.Runs);
            Assert.That(service.State.At(300 + 20 * Second), Is.EqualTo(23 * 60).Within(0.05));
            Assert.That(service.State.At(300 + 80 * Second), Is.EqualTo(23 * 60 + 30).Within(0.05), "600 minutes of night in 20");
            service.Tick(300 + Second);
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 12, out what, DayChoices.StandsStill, 0), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(what, Does.Contain("over 2 s, standing still"));
            Assert.That(service.State.At(900000), Is.EqualTo(12 * 60).Within(0.05));
        }

        [Test]
        public void AnAdmin_ChangesTheLengths_AndTheLightAtNight_AndTheSettingsComeBack()
        {
            var service = Service("-time auto -dayMinutes 40 -nightMinutes 25 -nightLight 90");
            var tick = 300u;
            var time = service.State.At(tick);
            Assert.That(Set(service, WorldSettingId.LightMinutes, 9), Is.EqualTo(WorldSettingResult.Done));
            Assert.That((service.State.LightMinutes, service.State.NightMinutes), Is.EqualTo((DayChoices.LightMinutes[9], (ushort)25)));
            Assert.That(service.State.At(tick), Is.EqualTo(time).Within(0.05));
            service.Tick(tick += Second);
            Assert.That(Set(service, WorldSettingId.NightMinutes, 0), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(service.State.NightMinutes, Is.EqualTo(5));
            service.Tick(tick += Second);
            Assert.That(Set(service, WorldSettingId.NightLight, 4), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(service.State.NightLight, Is.EqualTo(200));
            foreach (var id in new[] { WorldSettingId.LightMinutes, WorldSettingId.NightMinutes, WorldSettingId.NightLight })
            {
                service.Tick(tick += Second);
                Assert.That(Set(service, id, 0, automatic: true), Is.EqualTo(WorldSettingResult.Done));
            }

            Assert.That((service.State.LightMinutes, service.State.NightMinutes, service.State.NightLight), Is.EqualTo(((ushort)40, (ushort)25, (byte)90)));
        }

        [Test]
        public void WhatIsWrong_ChangesNothing_AndOneChangeASecond()
        {
            var service = Service();
            var before = service.State;
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 24), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 3, 2), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 3, seconds: 601), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.TimeOfDay, 3, seconds: 601, automatic: true), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.LightMinutes, 10), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.NightMinutes, 10), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(Set(service, WorldSettingId.NightLight, 5), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(service.Controls[0].Set(new WorldSettingRequest { Setting = WorldSettingId.Weather }, out _), Is.EqualTo(WorldSettingResult.Wrong));
            Assert.That(service.State, Is.EqualTo(before));
            Assert.That(Set(service, WorldSettingId.NightLight, 0), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(Set(service, WorldSettingId.LightMinutes, 0), Is.EqualTo(WorldSettingResult.TooSoon));
        }

        [Test]
        public void ThePanel_BeginsAtTheHourThatStands()
        {
            var day = new ClientDay();
            var time = day.Settings.Single(setting => setting.Id == WorldSettingId.TimeOfDay);
            for (var hour = 0; hour < 24; hour++)
            {
                day.Apply(DayState.None.MoveTo(0, hour * 60d, 0, false, true));
                Assert.That(time.Current, Is.EqualTo(hour));
                Assert.That(time.Now, Does.Contain($"{hour:00}:00"));
            }
        }

        [Test]
        public void AMapWithoutADay_HasNone()
        {
            LogAssert.Expect(LogType.Warning, new Regex("has no day"));
            Assert.That(new DayService(null, DayLaunchOptions.Parse(new[] { "-time", "auto" }), () => 0).Mode, Is.EqualTo(WeatherMode.Off));
        }

        [Test]
        public void TheStats_AreJson()
        {
            var json = new StringBuilder();
            Service("-time 7:05").AppendJson(json);
            Assert.That(json.ToString(), Is.EqualTo("{\"mode\":\"fixed\",\"time\":\"07:05\",\"runs\":false,\"held\":true,\"light\":60,\"night\":20}"));
        }

        [Test]
        public void TheLaunchOptions_TakeWhatTheyKnow_AndNameTheRest()
        {
            var warnings = new List<string>();
            string Env(string name) => name switch { "GAMESERVER_TIME" => " auto ", "GAMESERVER_DAY_MINUTES" => "90", "GAMESERVER_NIGHT_MINUTES" => "", "GAMESERVER_NIGHT_LIGHT" => "120", _ => null };
            var options = DayLaunchOptions.Parse(new[] { "game", "-DAYMINUTES", "30" }, warnings, Env);
            Assert.That((options.Mode, options.LightMinutes, options.NightMinutes, options.NightLight), Is.EqualTo((WeatherMode.Auto, 30, 20, 120)));
            Assert.That(DayLaunchOptions.Parse(new[] { "-time", "off" }, warnings, Env).Mode, Is.EqualTo(WeatherMode.Off), "the option counts more");
            Assert.That(DayLaunchOptions.Parse(new[] { "-time", "9" }, warnings).Minutes, Is.EqualTo(540));
            Assert.That(warnings, Is.Empty);
            var wrong = DayLaunchOptions.Parse(new[] { "-time", "25:00", "-dayMinutes", "0", "-nightLight", "20", "-nightMinutes" }, warnings);
            Assert.That((wrong.Mode, wrong.LightMinutes, wrong.NightLight, warnings.Count), Is.EqualTo((WeatherMode.Off, 60, 100, 4)));
        }

        // ------------------------------------------------------------------ weather profiles

        private WeatherService Weather(string arguments, out WeatherCatalog catalog)
        {
            catalog = WeatherCatalog.Load();
            var service = new WeatherService(catalog, catalog.PlansOf("aldervale"), WeatherLaunchOptions.Parse(arguments.Split(' ')), 3);
            service.Tick(0);
            return service;
        }

        [Test]
        public void AProfile_IsChosenByTheServersSettings_OrTheFirstOne()
        {
            var service = Weather("-weather auto -weatherProfile stormy", out var catalog);
            Assert.That(catalog.PlansOf("aldervale")[service.State.Plan].Id, Is.EqualTo("stormy"));
            Assert.That(catalog.Kinds[service.State.To].Rain, Is.GreaterThan(0f), "a stormy server starts with rain");
            LogAssert.Expect(LogType.Warning, new Regex("no such plan"));
            Assert.That(Weather("-weather auto -weatherProfile nonsense", out _).State.Plan, Is.Zero);
        }

        [Test]
        public void AnAdmin_ChoosesAProfile_AndTheServerGoesOnByIt()
        {
            var service = Weather("-weather overcast", out var catalog); // held
            var plans = catalog.PlansOf("aldervale");
            var winter = plans.FindIndex(plan => plan.Id == "winter");
            var request = new WorldSettingRequest { Setting = WorldSettingId.WeatherProfile, Value = (ushort)winter, Seconds = 30 };
            Assert.That(service.Profiles.Set(request, out var what), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(what, Is.EqualTo("weather profile winter: weather.snow over 30 s"));
            Assert.That((service.State.Plan, service.State.Held), Is.EqualTo(((byte)winter, false)));
            var seen = new HashSet<int>();
            for (var second = 1u; second < 24 * 3600; second++)
            {
                service.Tick(second * Second);
                seen.Add(service.State.To);
                Assert.That(service.State.Plan, Is.EqualTo(winter));
            }

            Assert.That(seen.Select(kind => catalog.Kinds[kind]), Is.EquivalentTo(plans[winter].Turns.Select(turn => turn.Weather)));
            // A kind that only another profile has can still be ordered by hand.
            var storm = catalog.IndexOf("storm");
            Assert.That(plans[winter].Has(catalog.Kinds[storm]), Is.False);
            Assert.That(service.Set(new WorldSettingRequest { Value = (ushort)storm, Strength = 100, Seconds = 5 }, out _), Is.EqualTo(WorldSettingResult.Done));

            service.Tick(25 * 3600 * Second);
            request.Value = (ushort)plans.Count;
            Assert.That(service.Profiles.Set(request, out _), Is.EqualTo(WorldSettingResult.Wrong));
            (request.Automatic, request.Seconds) = (true, 5);
            Assert.That(service.Profiles.Set(request, out _), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(service.State.Plan, Is.Zero, "the one of the settings");
        }

        [Test]
        public void WithoutWeather_AProfileCannotBeChosen() =>
            Assert.That(Weather("-weather off", out _).Profiles.Set(new WorldSettingRequest { Setting = WorldSettingId.WeatherProfile }, out _), Is.EqualTo(WorldSettingResult.Off));
    }
}
