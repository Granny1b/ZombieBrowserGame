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
    /// <summary>The plan and what an admin may do with it (ADR 044 W3, W8), and the rules for kinds and plans (W9).</summary>
    public sealed class WeatherServiceTests
    {
        private const uint Second = NetworkTimings.ServerTickRate;

        private readonly List<Object> _made = new List<Object>();
        private WeatherCatalog _catalog;
        private WeatherPlan _plan;
        private WeatherDefinition _clear, _overcast, _mist, _storm;

        [SetUp]
        public void SetUp()
        {
            _clear = Kind("weather.clear", "Clear");
            _overcast = Kind("weather.overcast", "Overcast");
            _mist = Kind("weather.mist", "Mist");
            _storm = Kind("weather.storm", "Storm");
            _catalog = Make<WeatherCatalog>();
            _catalog.Kinds.AddRange(new[] { _clear, _overcast, _mist, _storm });
            _plan = Make<WeatherPlan>();
            _plan.MapId = "test";
            _plan.Turns.Add(new WeatherTurn { Weather = _clear, Weight = 6 });
            _plan.Turns.Add(new WeatherTurn { Weather = _overcast, Weight = 3 });
            _plan.Turns.Add(new WeatherTurn { Weather = _mist, Weight = 1 });
            _catalog.Plans.Add(_plan);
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

        private WeatherDefinition Kind(string id, string shown)
        {
            var kind = Make<WeatherDefinition>();
            (kind.Id, kind.DisplayName) = (id, shown);
            return kind;
        }

        private WeatherService Service(string arguments = "-weather auto", ulong seed = 7) =>
            new WeatherService(_catalog, _plan, WeatherLaunchOptions.Parse(arguments.Split(' ')), seed);

        /// <summary>Second by second, as the service looks at its plan; every new state once.</summary>
        private static List<WeatherState> Run(WeatherService service, uint from, int seconds)
        {
            var states = new List<WeatherState>();
            for (var i = 0; i < seconds; i++)
            {
                service.Tick(from + (uint)i * Second);
                if (states.Count == 0 || states[states.Count - 1].Revision != service.State.Revision)
                {
                    states.Add(service.State);
                }
            }

            return states;
        }

        private static WorldSettingRequest Ask(int kind, int strength = 100, int seconds = 10) => new WorldSettingRequest
        {
            Setting = WorldSettingId.Weather, Value = (ushort)kind, Strength = (byte)strength, Seconds = (ushort)seconds,
        };

        [Test]
        public void WithoutTheOption_ItIsAlwaysClear_AndNothingIsSent()
        {
            var service = new WeatherService(_catalog, _plan, WeatherLaunchOptions.Parse(new string[0]), 7);
            Run(service, 0, 7200);
            Assert.That(service.Mode, Is.EqualTo(WeatherMode.Off));
            Assert.That(service.State.Revision, Is.EqualTo(0));
            Assert.That(service.Set(Ask(1), out _), Is.EqualTo(WorldSettingResult.Off));
        }

        [Test]
        public void ItStartsWithTheFirstKind_AndStaysAsLongAsThePlanSays()
        {
            foreach (var turn in _plan.Turns) turn.NotAfter = new[] { turn.Weather }; // never the same again
            var states = Run(Service(), 0, 24 * 3600);
            Assert.That((states[0].To, states[0].LengthTicks), Is.EqualTo(((byte)0, (ushort)0)));
            Assert.That(states.Count, Is.InRange(24 * 60 / 42, 24 * 60 / 15 + 1));
            for (var i = 1; i < states.Count; i++)
            {
                var minutes = (states[i].StartTick - states[i - 1].StartTick) / (60f * Second);
                Assert.That(minutes, Is.InRange(15f, 40.1f));
                Assert.That(states[i].To, Is.Not.EqualTo(states[i - 1].To));
                Assert.That(states[i].LengthTicks, Is.EqualTo(120 * Second));
            }
        }

        [Test]
        public void TheSameSeed_MakesTheSameWeather_AndAnotherOneDoesNot()
        {
            var one = Run(Service(seed: 11), 0, 48 * 3600);
            Assert.That(Run(Service(seed: 11), 0, 48 * 3600), Is.EqualTo(one));
            Assert.That(Run(Service(seed: 12), 0, 48 * 3600), Is.Not.EqualTo(one));
            Assert.That(Run(Service("-weather auto -weatherSeed 11", 99), 0, 48 * 3600), Is.EqualTo(one));
        }

        [Test]
        public void EveryKind_ComesAsOftenAsItsWeight()
        {
            // Each stays one minute, so every minute is one draw.
            foreach (var turn in _plan.Turns) (turn.ShortestMinutes, turn.LongestMinutes) = (1f, 1f);
            _plan.ChangeSeconds = 5f;
            var service = Service();
            var counts = new int[4];
            const int draws = 10000;
            for (var i = 0; i <= draws; i++)
            {
                service.Tick((uint)i * (60 * Second + 1));
                counts[service.State.To]++;
            }

            Assert.That(counts[0] / (float)draws, Is.EqualTo(0.6f).Within(0.02f));
            Assert.That(counts[1] / (float)draws, Is.EqualTo(0.3f).Within(0.02f));
            Assert.That(counts[2] / (float)draws, Is.EqualTo(0.1f).Within(0.02f));
        }

        [Test]
        public void WhatMayNotFollow_NeverFollows()
        {
            _plan.Turns[2].NotAfter = new[] { _clear };
            var states = Run(Service("-weather auto -weatherFast 60"), 0, 24 * 3600);
            Assert.That(states.Count(s => s.To == 2), Is.GreaterThan(10));
            for (var i = 1; i < states.Count; i++)
            {
                Assert.That(states[i].To == 2 && states[i - 1].To == 0, Is.False);
            }
        }

        [Test]
        public void AFixedKind_StaysUntilAnAdminLetsGo()
        {
            var service = Service("-weather mist");
            Assert.That(Run(service, 0, 7200).Count, Is.EqualTo(1));
            Assert.That((service.State.To, service.State.Held), Is.EqualTo(((byte)2, true)));
            Assert.That(service.Set(new WorldSettingRequest { Automatic = true, Seconds = 30 }, out _), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(service.State.Held, Is.False);
            Assert.That(Run(service, 7200 * Second, 24 * 3600).Count, Is.GreaterThan(5));
        }

        [Test]
        public void AWordItDoesNotKnow_LeavesTheWeatherOff()
        {
            LogAssert.Expect(LogType.Warning, new Regex("no such weather"));
            Assert.That(Service("-weather of").Mode, Is.EqualTo(WeatherMode.Off));
        }

        [Test]
        public void AMapWithoutAPlan_HasNoWeather()
        {
            LogAssert.Expect(LogType.Warning, new Regex("no weather plan"));
            Assert.That(new WeatherService(_catalog, new List<WeatherPlan>(), WeatherLaunchOptions.Parse(new[] { "-weather", "auto" }), 1).Mode, Is.EqualTo(WeatherMode.Off));
        }

        [Test]
        public void AnAdmin_ChangesIt_AndItIsHeld()
        {
            var service = Service();
            Run(service, 0, 60);
            Assert.That(service.Set(Ask(1, 60, 20), out var what), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(what, Is.EqualTo("weather weather.overcast at 60 % over 20 s, held"));
            var state = service.State;
            Assert.That((state.To, state.ToShare, state.LengthTicks, state.Held), Is.EqualTo(((byte)1, (byte)153, (ushort)(20 * Second), true)));
            Run(service, 60 * Second, 6 * 3600);
            Assert.That(service.State, Is.EqualTo(state), "the plan leaves it alone");
        }

        [Test]
        public void WhatIsWrong_ChangesNothing()
        {
            var service = Service();
            Run(service, 0, 60);
            var before = service.State;
            var other = Ask(1);
            other.Setting = WorldSettingId.TimeOfDay;
            foreach (var request in new[] { Ask(4), Ask(65535), Ask(3), Ask(1, 0), Ask(1, 101), Ask(1, 50, 601), other })
            {
                Assert.That(service.Set(request, out _), Is.EqualTo(WorldSettingResult.Wrong), $"{request.Setting} {request.Value} {request.Strength} {request.Seconds}");
            }

            Assert.That(service.State, Is.EqualTo(before));
        }

        [Test]
        public void OneChangeASecond_AndNoneShorterThanTwo()
        {
            var service = Service();
            Run(service, 0, 60);
            Assert.That(service.Set(Ask(1, 100, 0), out _), Is.EqualTo(WorldSettingResult.Done));
            Assert.That(service.State.LengthTicks, Is.EqualTo(2 * Second));
            Assert.That(service.Set(Ask(2), out _), Is.EqualTo(WorldSettingResult.TooSoon));
            service.Tick(60 * Second);
            Assert.That(service.Set(Ask(2), out _), Is.EqualTo(WorldSettingResult.Done));
        }

        [Test]
        public void TheStats_AreJson()
        {
            var service = Service("-weather mist");
            service.Tick(5);
            var json = new StringBuilder();
            service.AppendJson(json);
            Assert.That(json.ToString(), Is.EqualTo("{\"mode\":\"fixed\",\"profile\":\"usual\",\"kind\":\"weather.mist\",\"held\":true,\"there\":1.00,\"changes\":1}"));
        }

        [Test]
        public void TheLaunchOptions_TakeWhatTheyKnow_AndNameTheRest()
        {
            var warnings = new List<string>();
            Assert.That(WeatherLaunchOptions.Parse(new[] { "-WEATHER", "Auto" }, warnings).Mode, Is.EqualTo(WeatherMode.Auto));
            Assert.That(WeatherLaunchOptions.Parse(new[] { "-weather", "mist", "-weather", "off" }, warnings).Mode, Is.EqualTo(WeatherMode.Off));
            Assert.That(warnings, Is.Empty);
            string Env(string name) => name == "GAMESERVER_WEATHER" ? " mist " : null;
            Assert.That(WeatherLaunchOptions.Parse(new[] { "game" }, warnings, Env).Kind, Is.EqualTo("mist"), "from the environment");
            Assert.That(WeatherLaunchOptions.Parse(new[] { "-weather", "off" }, warnings, Env).Mode, Is.EqualTo(WeatherMode.Off), "the option counts more");
            Assert.That(WeatherLaunchOptions.Parse(new[] { "game" }, warnings, _ => string.Empty).Mode, Is.EqualTo(WeatherMode.Off), "empty = off");
            var wrong = WeatherLaunchOptions.Parse(new[] { "-weather", "-port", "1", "-weatherSeed", "x", "-weatherFast", "0" }, warnings);
            Assert.That((wrong.Mode, wrong.Seed, wrong.Fast), Is.EqualTo((WeatherMode.Off, (ulong?)null, 1f)));
            Assert.That(warnings.Count, Is.EqualTo(3));
        }

        // ------------------------------------------------------------------ the rules for kinds and plans

        [Test]
        public void AGoodSet_HasNoProblems() => Assert.That(_catalog.Validate(), Is.Empty);

        [Test]
        public void FogThatHidesPlayers_IsRefused()
        {
            (_mist.OwnFog, _mist.FogStart, _mist.FogEnd) = (true, 15f, 190f);
            Assert.That(_catalog.Validate(), Is.Empty);
            _mist.FogEnd = 150f; // 54 % at 88 m, all of it at 160 m
            Assert.That(_catalog.Validate().Count, Is.EqualTo(2));
        }

        [Test]
        public void WhatIsWrongWithAKindOrAPlan_IsSaid()
        {
            _clear.SunScale = 0.9f;
            Assert.That(string.Join("\n", _catalog.Validate()), Does.Contain("must change nothing"));
            _clear.SunScale = 1f;
            _storm.AmbientScale = 0.8f;
            Assert.That(string.Join("\n", _catalog.Validate()), Does.Contain("unfair"));
            _storm.AmbientScale = 1f;
            foreach (var turn in _plan.Turns) turn.NotAfter = new[] { _mist };
            Assert.That(string.Join("\n", _catalog.Validate()), Does.Contain("nothing may come after Mist"));
        }

        [Test]
        public void TheJoinHash_KnowsTheOrder()
        {
            var before = WeatherCatalog.Hash(_catalog);
            _mist.SunScale = 0.5f;
            Assert.That(WeatherCatalog.Hash(_catalog), Is.EqualTo(before), "looks are not in it");
            (_catalog.Kinds[1], _catalog.Kinds[2]) = (_catalog.Kinds[2], _catalog.Kinds[1]);
            Assert.That(WeatherCatalog.Hash(_catalog), Is.Not.EqualTo(before));
        }
    }
}
