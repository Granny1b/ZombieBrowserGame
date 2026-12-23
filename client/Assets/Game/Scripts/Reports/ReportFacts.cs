using System;
using Game.Account;
using Game.Contracts.Reports;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Reports
{
    /// <summary>What goes with the sentence of a bug report. The API cleans and checks all of it again.</summary>
    internal static class ReportFacts
    {
        /// <summary>How it is right now, without the text and the picture.</summary>
        public static ReportRequest Now(AccountClient account, ClientJoin join, float framesPerSecond)
        {
            var isIn = join != null && join.Step == JoinStep.Joined;
            var map = isIn && MapInfo.Active != null ? MapInfo.Active.MapId : string.Empty;
            var at = isIn && NetServices.LocalPlayer != null ? NetServices.LocalPlayer.position : Vector3.zero;
            return new ReportRequest
            {
                id = Guid.NewGuid().ToString(), // sent again after a lost answer, it is still one report
                characterId = isIn ? account.Playing : string.Empty,
                serverId = isIn ? account.ServerId : string.Empty,
                mapId = map,
                x = at.x,
                y = at.y,
                z = at.z,
                build = Build,
                contentHash = StableHash.Format(SharedContent.Hash),
                device = ReportCleaner.Clean(Device),
                framesPerSecond = framesPerSecond,
                log = LogRing.Active != null ? LogRing.Active.Text(ReportRules.MaxLogLength) : string.Empty,
                picture = string.Empty,
            };
        }

        /// <summary>The build's own id is the same for everybody who loaded it.</summary>
        private static string Build =>
            Application.buildGUID.Length >= 8 ? $"{GameInfo.Describe()} {Application.buildGUID.Substring(0, 8)}" : GameInfo.Describe();

        // In a browser "deviceModel" is its name and number ("Chrome 131.0.0.0").
        private static string Device =>
            $"{SystemInfo.graphicsDeviceName}; {(Application.platform == RuntimePlatform.WebGLPlayer ? Browser(SystemInfo.deviceModel) : SystemInfo.deviceModel)}, {SystemInfo.operatingSystem}; {Screen.width} x {Screen.height}, picture {GameSettings.Active.Picture}";

        /// <summary>Only the first number: "131.0.0.0" looks like an address and would be cleaned away.</summary>
        internal static string Browser(string name)
        {
            var dot = name.IndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        /// <summary>What is sent: the text cleaned, the picture only when the player lets it go.</summary>
        public static ReportRequest With(ReportRequest facts, string text, byte[] picture)
        {
            facts.text = ReportCleaner.Clean(text.Trim());
            if (facts.text.Length > ReportRules.MaxTextLength)
            {
                facts.text = facts.text.Substring(0, ReportRules.MaxTextLength); // a placeholder can be longer than what it hides
            }

            facts.picture = picture != null ? Convert.ToBase64String(picture) : string.Empty;
            return facts;
        }
    }
}
