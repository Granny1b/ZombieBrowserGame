using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Game.Contracts.GameServer;
using Game.Net;
using Game.Weapons;
using UnityEngine;

namespace Game.Admin.Server
{
    /// <summary>
    /// Weapon numbers from inside the game (ADR 045), the restart that brings them, the lines for everybody and the list of
    /// bans. A version never changes while a server runs (ADR 040): it is checked, stored by the API, and played after the
    /// restart. Everything that can refuse does so before anybody is disturbed.
    /// </summary>
    public sealed partial class AdminServer
    {
        /// <summary>A line of the log names so many changed numbers; the version has them all.</summary>
        private const int LoggedChanges = 40;

        /// <summary>One wish to publish, from the click to the answer. There is only one at a time.</summary>
        private sealed class Publishing
        {
            public ushort Number;
            public Guid Character, Account;
            public string Who;
            public float Seconds;
            public IRunApi Api;
        }

        private readonly List<ServerNews> _news = new List<ServerNews>(); // of this tick
        private readonly HashSet<int> _toldOfRestart = new HashSet<int>(); // client ids
        private Publishing _publishing;
        private bool _hasRestart, _isForWeapons;
        private float _restartIn;
        private long _ofBuild; // the version with the numbers of this build that this server stored itself; 0 = none

        private void EndWeapons()
        {
            _news.Clear();
            _toldOfRestart.Clear();
            _publishing = null;
            _hasRestart = _isForWeapons = false;
            _ofBuild = 0;
        }

        // ------------------------------------------------------------------ versions

        private AdminAnswer? AskVersions(PlayerRecord sender, ushort number)
        {
            var api = _api();
            if (api == null)
            {
                AdminOf(sender).Parts.Add(message => PutVersions(message, null));
                return AdminAnswer.NoAccounts;
            }

            var (players, character) = (_players, sender.Character);
            api.GetVersions(answer =>
            {
                if (_players == players)
                {
                    Tell(character, number, answer.Ok ? AdminAnswer.Done : Refusal(answer), message => PutVersions(message, answer.Value));
                }
            });
            return null;
        }

        /// <param name="list">Null = the API did not say; what this server plays is known all the same.</param>
        private void PutVersions(AdminMessage message, ContentVersionListResponse list)
        {
            message.HasVersions = true;
            var newest = list?.LatestId() ?? -1;
            // The version this server stored with its own numbers is what it plays, though it started before that version was there.
            var running = _ofBuild != 0 && newest == _ofBuild ? _ofBuild : RunningWeapons.Version;
            (message.Running, message.Asked, message.Newest) = (running, RunningWeapons.Asked, newest);
            message.Versions.Clear();
            message.Versions.AddRange((list?.versions ?? Array.Empty<ContentVersionDto>()).OrderByDescending(v => v.id).Take(AdminLimits.Versions)
                .Select(v => new AdminVersion { Id = v.id, PublishedAt = Unix(v.publishedAt) }));
        }

        private static long Unix(string iso) =>
            DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeSeconds() : 0;

        // ------------------------------------------------------------------ publish

        /// <summary>
        /// Changed numbers, or those of an older version. First everything this server knows by itself, then the newest version
        /// of the API, then the API stores it, and only then the countdown starts.
        /// </summary>
        private AdminAnswer? Publish(PlayerRecord sender, in AdminRequest request)
        {
            var api = _api();
            if (api == null)
            {
                return AdminAnswer.NoAccounts;
            }

            if (RunningWeapons.Asked != WeaponVersionLoader.Latest)
            {
                return AdminAnswer.NotLatest;
            }

            if (_publishing != null)
            {
                return AdminAnswer.Busy;
            }

            var isBack = request.Action == AdminAction.BackTo;
            var changes = request.Changes ?? Array.Empty<WeaponChange>();
            if (!ServerRestart.IsChoice(request.Seconds) || (isBack ? request.Version <= 0 : changes.Length < 1 || changes.Length > AdminLimits.Changes))
            {
                return AdminAnswer.Wrong;
            }

            var may = _world.MayRestart();
            if (may != RestartAnswer.Planned)
            {
                return Of(may);
            }

            if (request.Seen != RunningWeapons.Version)
            {
                return AdminAnswer.Outdated;
            }

            PublishContentRequest content = null;
            if (!isBack)
            {
                var problems = new List<string>();
                content = WeaponPublishing.FromChanges(changes, problems);
                if (content == null)
                {
                    AdminOf(sender).Parts.Add(Report(request.Number, 0, problems));
                    return AdminAnswer.BadNumbers;
                }
            }

            var one = _publishing = new Publishing
            {
                Number = request.Number, Character = sender.Character, Account = sender.Account, Who = AdminText.Who(sender), Seconds = request.Seconds, Api = api,
            };
            var version = request.Version;
            Ask<ContentVersionListResponse>(one, api.GetVersions, answer =>
            {
                var latest = answer.Ok ? answer.Value.LatestId() : 0;
                if (!answer.Ok)
                {
                    Refuse(one, answer);
                }
                else if (latest != RunningWeapons.Version && (latest == 0 || latest != _ofBuild))
                {
                    Finish(one, AdminAnswer.Outdated); // publishing the running numbers would undo the newer ones
                }
                else if (content != null && latest == 0)
                {
                    // Nothing was ever published: without this version nobody could go back to the numbers of the build.
                    Store(one, WeaponPublishing.OfBuild(), false, first =>
                    {
                        Debug.Log($"{LogTag} {one.Who}: the weapon numbers of the build are version {first} now");
                        _ofBuild = first;
                        content.baseVersionId = first;
                        Store(one, content, false, PublishedAs(one, content));
                    });
                }
                else if (content != null)
                {
                    content.baseVersionId = latest;
                    Store(one, content, false, PublishedAs(one, content));
                }
                else
                {
                    Ask<ContentSnapshotResponse>(one, then => api.GetVersion(version, then), old => GoBack(one, version, old));
                }
            });
            return null;
        }

        private void GoBack(Publishing one, long version, in RunAnswer<ContentSnapshotResponse> old)
        {
            var problems = new List<string>();
            if (old.Status == 404)
            {
                problems.Add($"There is no version {version}.");
                Finish(one, AdminAnswer.BadNumbers, 0, problems);
            }
            else if (!old.Ok)
            {
                Refuse(one, old);
            }
            else if (WeaponPublishing.BackTo(old.Value, problems) is { } content)
            {
                Store(one, content, false, PublishedAs(one, content));
            }
            else
            {
                Finish(one, AdminAnswer.BadNumbers, 0, problems);
            }
        }

        /// <param name="isAgain">
        /// No answer the first time, so it may be stored already. The same content twice makes only one version, and the API
        /// checks the admin itself: it is asked again without looking here first, else a stored version would be called refused.
        /// </param>
        /// <param name="stored">Gets the number of the version.</param>
        private void Store(Publishing one, PublishContentRequest content, bool isAgain, Action<long> stored)
        {
            // The API took its time: the role, the connection or the restart may be gone since the click.
            if (!isAgain && (!_players.TryGetCharacter(one.Character, out var still) || still.ClientId < 0 || !IsAdmin(still)))
            {
                Finish(one, AdminAnswer.Refused);
                return;
            }

            var may = _world.MayRestart();
            if (!isAgain && may != RestartAnswer.Planned)
            {
                Finish(one, Of(may));
                return;
            }

            Ask<PublishContentResponse>(one, then => one.Api.PublishWeapons(one.Account, content, then), answer =>
            {
                if (answer.Status == 0 && !isAgain)
                {
                    Store(one, content, true, stored);
                }
                else if (answer.Ok)
                {
                    stored(answer.Value.version?.id ?? 0);
                }
                else if (isAgain && answer.Code == ApiErrorCodes.NotAllowed)
                {
                    Finish(one, AdminAnswer.NoAnswer); // the admin has left: this says nothing about the first time
                }
                else
                {
                    Refuse(one, answer);
                }
            });
        }

        private Action<long> PublishedAs(Publishing one, PublishContentRequest content)
        {
            var changes = WeaponPublishing.WhatChanges(content);
            return version => Published(one, changes, version);
        }

        /// <summary>Stored: from here on it happens, also when the admin has left.</summary>
        private void Published(Publishing one, List<ContentDifference> changes, long version)
        {
            var more = changes.Count > LoggedChanges ? $"; and {changes.Count - LoggedChanges} more" : string.Empty;
            Debug.Log($"{LogTag} {one.Who}: publishes version {version} of the weapon numbers (before: {RunningWeapons.Version}): " +
                      AdminText.Clean(string.Join("; ", changes.Take(LoggedChanges)), int.MaxValue) + more);
            var restart = _world.TryRestart(one.Seconds);
            _isForWeapons |= restart == RestartAnswer.Planned || restart == RestartAnswer.AlreadyPlanned;
            if (restart == RestartAnswer.Planned)
            {
                Debug.Log($"{LogTag} {one.Who}: the server starts again in {one.Seconds:0} s");
                Finish(one, AdminAnswer.Done, version);
                return;
            }

            Debug.LogWarning($"{LogTag} no restart now ({restart}): version {version} is played after the next one");
            Finish(one, AdminAnswer.Later, version);
        }

        /// <summary>
        /// Asks the API and goes on with the answer. Nobody else can publish meanwhile, so whatever goes wrong here has to end
        /// this one; and an answer that comes after the server stopped finds nothing to do.
        /// </summary>
        private void Ask<T>(Publishing one, Action<Action<RunAnswer<T>>> ask, Action<RunAnswer<T>> then)
            where T : class
        {
            ask(answer =>
            {
                if (_publishing != one)
                {
                    return;
                }

                try
                {
                    then(answer);
                }
                catch (Exception wrong)
                {
                    Debug.LogException(wrong);
                    if (_publishing == one)
                    {
                        Finish(one, AdminAnswer.Wrong);
                    }
                }
            });
        }

        private void Refuse<T>(Publishing one, in RunAnswer<T> answer)
            where T : class
        {
            var why = answer.Text.Length > 0 ? new List<string> { answer.Text } : null;
            Finish(one, answer.Status == 400 ? AdminAnswer.BadNumbers : Refusal(answer), 0, why);
        }

        private void Finish(Publishing one, AdminAnswer answer, long version = 0, List<string> problems = null)
        {
            _publishing = null;
            if (version == 0)
            {
                Debug.LogWarning($"{LogTag} {one.Who}: did not publish weapon numbers: {answer}" +
                                 (answer == AdminAnswer.NoAnswer ? " (they may be stored all the same)" : string.Empty) +
                                 (problems != null ? ". " + AdminText.Clean(string.Join(" ", problems), 500) : string.Empty));
            }

            Tell(one.Character, one.Number, answer, Report(one.Number, version, problems));
        }

        private static Action<AdminMessage> Report(ushort number, long version, List<string> problems) => message =>
        {
            (message.HasReport, message.ReportOf, message.Published) = (true, number, version);
            message.Problems.Clear();
            message.Problems.AddRange((problems ?? new List<string>()).Take(AdminLimits.Problems).Select(p => AdminText.Clean(p, AdminCodec.MaxProblemLength)));
        };

        private static AdminAnswer Refusal<T>(in RunAnswer<T> answer)
            where T : class =>
            answer.IsTooOld ? AdminAnswer.OldApi
            : answer.Code == ApiErrorCodes.ContentOutdated ? AdminAnswer.Outdated
            : answer.Status == 0 || answer.Status >= 200 && answer.Status < 300 ? AdminAnswer.NoAnswer // a yes that cannot be read is none
            : AdminAnswer.Refused;

        // ------------------------------------------------------------------ restart

        private static AdminAnswer Of(RestartAnswer answer) => answer switch
        {
            RestartAnswer.Planned => AdminAnswer.Done,
            RestartAnswer.AlreadyPlanned => AdminAnswer.RestartPlanned,
            RestartAnswer.NotThisServer => AdminAnswer.NoRestart,
            RestartAnswer.Ending => AdminAnswer.Ending,
            RestartAnswer.NotSaving => AdminAnswer.NotSaving,
            RestartAnswer.TooSoon => AdminAnswer.TooSoon,
            _ => AdminAnswer.Wrong,
        };

        private AdminAnswer Restart(PlayerRecord sender, int seconds)
        {
            if (_publishing != null)
            {
                return AdminAnswer.Busy; // that one brings its own
            }

            var answer = _world.TryRestart(seconds);
            return answer == RestartAnswer.Planned ? Log(sender, $"the server starts again in {seconds} s") : Of(answer);
        }

        private AdminAnswer StopRestart(PlayerRecord sender)
        {
            if (!_world.StopRestart())
            {
                return AdminAnswer.Nothing;
            }

            _news.Add(new ServerNews { Kind = ServerNewsKind.RestartStopped });
            _toldOfRestart.Clear(); // a new countdown is news again, also in this very tick
            _isForWeapons = false;
            return Log(sender, "stops the countdown to the restart");
        }

        /// <summary>The countdown is the server's own: here it is only looked at, so it does not matter who started or ended it.</summary>
        private void WatchRestart()
        {
            _hasRestart = _world.TryGetRestart(out _restartIn);
            if (!_hasRestart)
            {
                _toldOfRestart.Clear();
                _isForWeapons = false;
            }
        }

        // ------------------------------------------------------------------ lines for everybody

        /// <summary>The text is a person's own words: it is shown, and never goes into a log.</summary>
        private AdminAnswer Say(PlayerRecord sender, string text)
        {
            var clean = AdminText.Clean(text, AdminLimits.MessageLength);
            if (clean.Length == 0)
            {
                return AdminAnswer.Wrong;
            }

            _news.Add(new ServerNews { Kind = ServerNewsKind.Message, Text = clean });
            return Log(sender, $"writes a line to everybody ({clean.Length} characters)");
        }

        public void ComposeNews(int clientId, List<ServerNews> into)
        {
            into.Clear();
            if (_players == null)
            {
                return;
            }

            into.AddRange(_news);
            if (_hasRestart && _toldOfRestart.Add(clientId))
            {
                into.Add(new ServerNews
                {
                    Kind = _isForWeapons ? ServerNewsKind.RestartForWeapons : ServerNewsKind.Restart, Seconds = (byte)Mathf.Clamp(Mathf.CeilToInt(_restartIn), 0, byte.MaxValue),
                });
            }
        }

        // ------------------------------------------------------------------ the list of bans

        private AdminAnswer? AskBans(PlayerRecord sender, ushort number)
        {
            var api = _api();
            if (api == null)
            {
                return AdminAnswer.NoAccounts;
            }

            Log(sender, "reads the list of bans");
            var (players, character) = (_players, sender.Character);
            api.GetBans(sender.Account, answer =>
            {
                if (_players != players)
                {
                    return;
                }

                if (answer.Ok)
                {
                    Tell(character, number, AdminAnswer.Done, message => PutBans(message, answer.Value));
                }
                else
                {
                    Tell(character, number, Refusal(answer));
                }
            });
            return null;
        }

        private static void PutBans(AdminMessage message, BanListResponse list)
        {
            (message.HasBans, message.MoreBans) = (true, list.more);
            message.Bans.Clear();
            foreach (var ban in list.bans ?? Array.Empty<BanDto>())
            {
                if (Guid.TryParse(ban.accountId, out var account) && (ban.action == ModerationActions.Ban || ban.action == ModerationActions.Mute))
                {
                    message.Bans.Add(new AdminBan
                    {
                        Account = account, IsMute = ban.action == ModerationActions.Mute, Until = Unix(ban.until), GivenAt = Unix(ban.givenAt),
                        Names = AdminText.Clean(string.Join(", ", ban.characterNames ?? Array.Empty<string>()), AdminCodec.MaxBanNamesLength),
                        Reason = AdminText.Clean(ban.reason, AdminCodec.MaxBanReasonLength),
                    });
                }
            }
        }
    }
}
