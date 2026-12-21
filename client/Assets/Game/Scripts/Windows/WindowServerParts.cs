using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Windows
{
    /// <summary>
    /// Server: the windows' state (ADR 024 W5, W11). Gets every attack's air through <see cref="IShotPassSink"/>; alone switches
    /// the pane colliders while it runs. Only server builds and the editor have it (<see cref="WindowServerFactory"/>).
    /// </summary>
    public interface IWindowServer : IShotPassSink
    {
        int Count { get; }

        /// <summary>One bit per window, by index.</summary>
        ulong Broken { get; }

        /// <summary>Goes up with every break and repair: a client that got another number gets a message.</summary>
        int Version { get; }

        /// <summary>Once per server tick: repairs, a slice at a time. <paramref name="players"/> are living players' feet.</summary>
        void Tick(uint tick, IReadOnlyList<Vector3> players);

        void AppendJson(StringBuilder json);

        /// <summary>The server stops: every pane whole again, as in the scene.</summary>
        void End();
    }

    /// <summary>Makes the window service by its type name; null in client builds.</summary>
    public static class WindowServerFactory
    {
        public const string TypeName = "Game.Windows.Server.WindowService, Game.Windows.Server";

        /// <param name="noise">Who, where, how far (metres): zombies hear a break (ADR 024 Q4). May be null.</param>
        /// <param name="now">Seconds, never backwards.</param>
        public static IWindowServer Create(BreakableWindow[] windows, WindowCatalog catalog, WindowLaunchOptions options,
            Func<double> now, Action<int, Vector3, float> noise)
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IWindowServer)Activator.CreateInstance(type, windows, catalog, options, now, noise) : null;
        }
    }

    /// <summary>
    /// Server: <c>-windows off</c> (nothing breaks) and <c>-windowRepair S</c> (a test: broken windows come back after S
    /// seconds even with players near). The last occurrence wins.
    /// </summary>
    public struct WindowLaunchOptions
    {
        public bool Off;

        /// <summary>0 = the catalog's rules.</summary>
        public float RepairSeconds;

        public static WindowLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = new WindowLaunchOptions();
            for (var i = 0; i < args.Count; i++)
            {
                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                if (string.Equals(args[i], "-windows", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(next, "off", StringComparison.OrdinalIgnoreCase))
                    {
                        options.Off = true;
                    }
                    else if (string.Equals(next, "on", StringComparison.OrdinalIgnoreCase))
                    {
                        options.Off = false;
                    }
                    else
                    {
                        warnings?.Add($"-windows '{next}' is not on or off; it is ignored");
                    }
                }
                else if (string.Equals(args[i], "-windowRepair", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0f &&
                        seconds <= 86400f)
                    {
                        options.RepairSeconds = seconds;
                    }
                    else
                    {
                        warnings?.Add($"-windowRepair '{next}' is not a number of seconds from 0 to 86400; it is ignored");
                    }
                }
            }

            return options;
        }
    }
}
