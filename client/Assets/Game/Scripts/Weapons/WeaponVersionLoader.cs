using System;
using System.Collections.Generic;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Weapons
{
    public enum WeaponVersionResult
    {
        /// <summary>The game plays with that version now.</summary>
        Used,

        /// <summary>The API did not answer. Trying again helps. Nothing changed.</summary>
        NoAnswer,

        /// <summary>There is no such version, or this build cannot play it. Nothing changed.</summary>
        Refused,
    }

    /// <summary>
    /// Gets a published version of the weapon numbers from the API and puts it in use (ADR 040). A client does it before it
    /// connects, with the version its join ticket names; a server before it opens its port.
    /// </summary>
    public sealed class WeaponVersionLoader : IJoinContent
    {
        /// <summary>Whatever was published last; when nothing was, the numbers of the build. For a server only.</summary>
        public const long Latest = -1;

        private const string LogTag = "[Content]";

        private readonly IApiHttp _http;
        private int _question; // an answer to an earlier one is ignored

        public WeaponVersionLoader(IApiHttp http) => _http = http;

        public void Load(long version, Action<WeaponVersionResult> done)
        {
            var question = ++_question;
            if (version == RunningWeapons.Version)
            {
                done(WeaponVersionResult.Used); // a version never changes
                return;
            }

            if (version == 0)
            {
                RunningWeapons.UseBuild();
                Debug.Log($"{LogTag} weapon numbers: those of this build");
                done(WeaponVersionResult.Used);
                return;
            }

            _http.Get(version == Latest ? ApiRoutes.ContentVersionsLatest : ApiRoutes.ContentVersionWeaponsFor(version), string.Empty,
                (status, body) =>
                {
                    if (question == _question)
                    {
                        done(Take(version, status, body));
                    }
                });
        }

        /// <inheritdoc/>
        public void Cancel() => _question++;

        void IJoinContent.Prepare(long version, Action<JoinRefusal> ready) => Load(version, result => ready(result switch
        {
            WeaponVersionResult.Used => JoinRefusal.None,
            WeaponVersionResult.NoAnswer => JoinRefusal.NotReady,
            _ => JoinRefusal.OtherVersion,
        }));

        private static WeaponVersionResult Take(long version, int status, string body)
        {
            if (status == 404 && version == Latest && !string.IsNullOrEmpty(body))
            {
                RunningWeapons.UseBuild();
                Debug.Log($"{LogTag} nothing is published yet; weapon numbers: those of this build");
                return WeaponVersionResult.Used;
            }

            if (status == 404)
            {
                Debug.LogError($"{LogTag} there is no published version {Say(version)}");
                return WeaponVersionResult.Refused;
            }

            var snapshot = status == 200 ? ApiHttp.Read<ContentSnapshotResponse>(body) : null;
            if (snapshot == null)
            {
                Debug.LogWarning($"{LogTag} version {Say(version)} did not arrive (status {status})");
                return WeaponVersionResult.NoAnswer;
            }

            var problems = new List<string>();
            if (version != Latest && snapshot.version?.id != version)
            {
                problems.Add($"The answer is version {snapshot.version?.id}.");
            }

            if (problems.Count > 0 || !RunningWeapons.TryUse(snapshot, problems))
            {
                Debug.LogError($"{LogTag} version {Say(version)} cannot be played with this build:\n{string.Join("\n", problems)}");
                return WeaponVersionResult.Refused;
            }

            Debug.Log($"{LogTag} weapon numbers: published version {RunningWeapons.Version} ({snapshot.version.contentHash})");
            return WeaponVersionResult.Used;
        }

        private static string Say(long version) => version == Latest ? "(the latest)" : version.ToString();
    }
}
