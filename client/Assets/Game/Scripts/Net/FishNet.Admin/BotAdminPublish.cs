#if !UNITY_WEBGL || UNITY_EDITOR // no bots in a browser
using System;
using System.Collections;
using Game.Admin;
using Game.Weapons;
using UnityEngine;

namespace Game.Net.FishNet.Admin
{
    /// <summary>
    /// A bot that does once what the page "Weapons" does (<c>-botAdminPublish</c>, ADR 045): it starts and stops a countdown,
    /// changes one number, waits until the server is back, looks whether the number is in use, and goes back to the version
    /// before. One line in the log for each step, <c>[Bot] publish ...</c>. It really publishes two versions and restarts the
    /// server twice: only for a server of one's own that something starts again.
    /// </summary>
    internal sealed class BotAdminPublish : MonoBehaviour
    {
        private const float StartSeconds = 6f, AnswerSeconds = 60f, BackSeconds = 240f, AgainSeconds = 10f;
        private const byte Countdown = 10;

        private ushort _number;
        private AdminAnswer? _answer;
        private bool _isRefused;

        public static void AddTo(GameObject host)
        {
            var isAsked = Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, "-botAdminPublish", StringComparison.OrdinalIgnoreCase));
            if (isAsked && BotAim.IsBot)
            {
                host.AddComponent<BotAdminPublish>();
            }
        }

        private void OnEnable() => ClientAdmin.Local.Answered += OnAnswer;

        private void OnDisable() => ClientAdmin.Local.Answered -= OnAnswer;

        private void OnAnswer(ushort number, AdminAnswer answer)
        {
            if (number == _number)
            {
                _answer = answer;
            }
        }

        private static void Say(string what) => Debug.Log($"[Bot] publish {what}");

        private IEnumerator Start()
        {
            yield return new WaitUntil(() => NetServices.LocalPlayer != null);
            yield return new WaitForSecondsRealtime(StartSeconds);

            yield return Ask("1: versions", new AdminRequest { Action = AdminAction.Versions });
            if (_isRefused)
            {
                yield break;
            }

            var versions = ClientAdmin.Local.Versions;
            var before = RunningWeapons.Version;
            Say($"1: the server plays version {versions?.Running}, was asked for {versions?.Asked}, the newest is {versions?.Newest}; this bot plays {before}");

            yield return Ask("2: countdown", new AdminRequest { Action = AdminAction.Restart, Seconds = 60 });
            if (_isRefused)
            {
                yield break;
            }

            yield return new WaitForSecondsRealtime(1f);
            var isTold = ClientNews.Local.TryGetRestart(Time.unscaledTime, out var left);
            yield return Ask("2: stop", new AdminRequest { Action = AdminAction.StopRestart });
            yield return new WaitForSecondsRealtime(1f);
            Say($"2: countdown {(isTold && left > 50 && !ClientNews.Local.IsRestarting && !_isRefused ? "OK" : "WRONG")}: {left} s left when it was stopped");
            if (_isRefused)
            {
                yield break; // else the server would end in the middle of the next steps
            }

            if (!TryChoose(out var weapon, out var number, out var old, out var other))
            {
                Say("3: FAILED: no weapon has a number that can change");
                yield break;
            }

            var id = WeaponCatalog.Active.Weapons[weapon].Id;
            Say($"3: {id}, {number.Name}: {number.Show(old)} -> {number.Show(other)}");
            yield return Ask("3: publish", Change(weapon, number, other));
            if (_isRefused)
            {
                yield break;
            }

            var made = ClientAdmin.Local.Report?.Published ?? 0;
            yield return WaitForOther(before);
            var now = Now(id, number);
            Say($"4: back with version {RunningWeapons.Version} (made {made}): {number.Show(now)} {(now == other && RunningWeapons.Version == made ? "OK" : "WRONG")}");
            if (RunningWeapons.Version == before)
            {
                yield break;
            }

            // Nothing was published before: then there is no version to go back to, only a number.
            yield return Ask("5: go back", before > 0
                ? new AdminRequest { Action = AdminAction.BackTo, Version = before, Seen = RunningWeapons.Version, Seconds = Countdown }
                : Change(weapon, number, old));
            if (_isRefused)
            {
                yield break;
            }

            var changed = RunningWeapons.Version;
            yield return WaitForOther(changed);
            now = Now(id, number);
            Say($"6: back with version {RunningWeapons.Version}: {number.Show(now)} {(now == old && RunningWeapons.Version != changed ? "OK" : "WRONG")}; done");
        }

        private static AdminRequest Change(int weapon, WeaponNumber number, int value) => new AdminRequest
        {
            Action = AdminAction.Publish, Seen = RunningWeapons.Version, Seconds = Countdown, Changes = new[] { new WeaponChange(weapon, number.Key, value) },
        };

        private static int Now(string id, WeaponNumber number)
        {
            var weapon = WeaponCatalog.Active != null ? WeaponCatalog.Active.FindWeapon(id) : null;
            return weapon != null ? number.Get(weapon) : 0;
        }

        /// <summary>The first weapon whose damage can go one step up or down.</summary>
        private static bool TryChoose(out int weapon, out WeaponNumber number, out int old, out int other)
        {
            number = WeaponTuning.Find(WeaponTuning.Damage);
            var weapons = WeaponCatalog.Active.Weapons;
            for (weapon = 0; weapon < weapons.Length; weapon++)
            {
                old = number.Get(weapons[weapon]);
                var (min, max) = WeaponTuning.Room(weapon, Array.Empty<WeaponChange>(), number);
                other = old + number.Step <= max ? old + number.Step : old - number.Step;
                if (other >= min && other <= max)
                {
                    return true;
                }
            }

            (weapon, old, other) = (-1, 0, 0);
            return false;
        }

        /// <summary>Sends it and waits. A server that has just started, or saves right now, is asked again a few times.</summary>
        private IEnumerator Ask(string step, AdminRequest request)
        {
            _isRefused = true;
            for (var i = 0; i < 10; i++)
            {
                _answer = null;
                _number = ClientAdmin.Local.Send(request);
                var end = Time.unscaledTime + AnswerSeconds;
                yield return new WaitUntil(() => _answer.HasValue || Time.unscaledTime > end);
                _isRefused = _answer != AdminAnswer.Done;
                if (_answer != AdminAnswer.TooSoon && _answer != AdminAnswer.NotSaving)
                {
                    break;
                }

                yield return new WaitForSecondsRealtime(AgainSeconds);
            }

            var report = ClientAdmin.Local.Report;
            var why = _isRefused && report != null && report.Number == _number ? " " + string.Join(" ", report.Problems) : string.Empty;
            Say($"{step}: {(_answer.HasValue ? _answer.Value.ToString() : "no answer")}{why}{(_isRefused ? " FAILED" : string.Empty)}");
        }

        private static IEnumerator WaitForOther(long version)
        {
            var end = Time.unscaledTime + BackSeconds;
            yield return new WaitUntil(() => RunningWeapons.Version != version && NetServices.LocalPlayer != null || Time.unscaledTime > end);
            yield return new WaitForSecondsRealtime(StartSeconds);
        }
    }
}
#endif
