using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Net
{
    /// <summary>What this process does after start-up. Decided once, explicitly, by <see cref="LaunchOptions.Parse"/>.</summary>
    public enum LaunchMode : byte
    {
        /// <summary>Editor/desktop without arguments: the connect panel decides.</summary>
        Interactive = 0,

        /// <summary>Dedicated server (the Linux server build's default).</summary>
        Server = 1,

        /// <summary>A player client connecting to <see cref="LaunchOptions.ConnectUrl"/> (or, in WebGL, the page's server).</summary>
        Client = 2,

        /// <summary>A headless load-test client that drives its player with generated input (<c>-bot</c>).</summary>
        Bot = 3,
    }

    /// <summary>Settings for <see cref="INetworkSession.StartServer"/>.</summary>
    public sealed class ServerStartOptions
    {
        /// <summary>WebSocket (Bayou) port: browsers, the proxy route /play/&lt;id&gt; and bots use it.</summary>
        public const ushort DefaultPort = 7770;

        /// <summary>UDP (Tugboat) port for desktop clients.</summary>
        public const ushort DefaultUdpPort = 7771;

        public ushort Port = DefaultPort;
        public ushort UdpPort = DefaultUdpPort;
        public int ServerId = 1;

        /// <summary>Server-owned random-walking load dummies to spawn.</summary>
        public int Dummies;

        /// <summary>Seconds between server status/stats log lines (0 = off).</summary>
        public float StatsIntervalSeconds = 5f;
    }

    /// <summary>
    /// Start-up options from the command line, with environment variables as fallback (the game-server container
    /// passes both). Unknown arguments (Unity's own, like <c>-batchmode</c>) are ignored.
    /// <code>
    /// -server  -port 7770  -udpPort 7771  -serverId 1  -dummies 50  -statsInterval 5
    /// -connect ws://host:7770/play/1      (client)
    /// -bot -connect ws://gameserver-1:7770 [-strafe] [-botWeapon weapon.sniper_bolt] [-botSpeedhack]
    /// -api https://host                   (client/bot: the API, when it is not on the host of the /play/ address)
    /// -account name                       (bot: plays a saved character; password in ZGZ_PASSWORD)
    /// -allowDevLoadout                    (server: honour the bots' -botWeapon requests; off by default, never on a public server)
    /// -devAdmin                           (server: everybody is an admin, for tests; not on a server that saves characters)
    /// -devParty                           (server: everybody is in one party, for tests; not on a server that saves characters)
    /// -inputFallback repeat|stand|hold    (server: what a tick without input simulates, ADR 003 D8; default hold)
    /// -inputCatchUp auto|on|off|N         (server: run 1 extra queued input per tick while more than N (default 6) waited,
    ///                                      ADR 005 W22; off = one input per tick, FishNet's upstream behaviour; auto, the
    ///                                      default = on only with -inputFallback hold)
    /// -inputSlack N  -inputWindowSeconds S (server: the catch-up step budget: N slack steps (default 4, once per player),
    ///                                      a stall's credit expires after S seconds (1-10, default 2); always on)
    /// -replicateCap N                     (server, measurements only: FishNet's server input queue cap, default the scene's 15)
    /// -spawnNear x,z,radius               (server: players start here instead of at the map's spawn points, for tests)
    /// -fireLog off|rejected|all|N         (server: per-shot [Fire] lines; N = every rejection plus 1 in N shots; default off)
    /// -fireClaim on|off                   (client/bot: send the debug FireClaim with each shot; default on in the editor,
    ///                                      development builds and bots, off in release clients)
    /// env: GAMESERVER_PORT, GAMESERVER_UDP_PORT, GAMESERVER_ID, GAMESERVER_DUMMIES, GAMESERVER_STATS_INTERVAL, GAMESERVER_CONNECT
    /// </code>
    /// The mode is explicit: <c>-bot</c> wins, then <c>-server</c>, then <c>-connect</c>; without any of them the
    /// dedicated server build is a server and everything else is <see cref="LaunchMode.Interactive"/>.
    /// </summary>
    public sealed class LaunchOptions
    {
        public const string DefaultBotConnectUrl = "ws://localhost:7770";

        public LaunchMode Mode = LaunchMode.Interactive;
        public ServerStartOptions Server = new ServerStartOptions();

        /// <summary>Client/bot target address (see <see cref="NetEndpoint.TryParse"/>), or null.</summary>
        public string ConnectUrl;

        /// <summary>
        /// Client/bot (<c>-api https://host</c>): where the accounts are. Null = on the host of a <c>/play/&lt;id&gt;</c> address.
        /// </summary>
        public string ApiUrl;

        /// <summary>
        /// Bot (<c>-account &lt;name&gt;</c>, ADR 011): plays a saved character of this account, which it makes when there is none.
        /// The password is in the environment (<c>ZGZ_PASSWORD</c>).
        /// </summary>
        public string Account;

        /// <summary>Bot only: strafe left/right as a shooting target instead of walking around.</summary>
        public bool Strafe;

        /// <summary>
        /// Bot only (<c>-botWeapon &lt;id&gt;</c>, ADR 005 round 2): the weapon id (<c>weapon.sniper_bolt</c>, or without the
        /// <c>weapon.</c> prefix) the bot asks the server to put in its starter kit's matching slot and to start with; the bot
        /// then keeps that slot (no voluntary switches). Null = the plain starter kit with slot switches. The server decides
        /// (<c>DevLoadoutBroadcast</c>): only a server started with <see cref="AllowDevLoadout"/> (or an editor host) honours
        /// it, once per connection before its first spawn; otherwise, or for an unknown id, the plain kit is used.
        /// </summary>
        public string BotWeapon;

#if UNITY_EDITOR
        /// <summary>
        /// Key in the editor's <c>SessionState</c>: the weapon id the Weapon Creator's "Try it" wants in the player's hands. The
        /// same request as <see cref="BotWeapon"/>, sent by the player of the editor instead of a bot.
        /// </summary>
        public const string EditorWeaponKey = "ZombieGrandZ.TryWeapon";
#endif

        /// <summary>
        /// Bot only, a test of the server's input step budget (<c>-botSpeedhack</c>, ADR 005 W22): the bot ticks at twice
        /// the tick rate, so it sends two inputs per server tick, as a speed hack would (its own prediction runs at half
        /// steps and is corrected constantly). The server must run them at tick rate (<c>inputQueue.throttled</c>).
        /// </summary>
        public bool BotSpeedhack;

        /// <summary>
        /// Server (<c>-allowDevLoadout</c>, ADR 005 round 2): honour the dev weapon requests bots with <c>-botWeapon</c>
        /// send (<c>DevLoadoutBroadcast</c>). Off by default: without it the server ignores every such request (counted,
        /// one warning), so no client can pick its own loadout on a real server (root rule 1). Logged in the launch line.
        /// </summary>
        public bool AllowDevLoadout;

        /// <summary>Server (<c>-devAdmin</c>): everybody is an admin. Off on a server that saves characters.</summary>
        public bool DevAdmin;

        /// <summary>Server (<c>-devParty</c>): everybody is in the same party. Off on a server that saves characters.</summary>
        public bool DevParty;

        /// <summary>Set = the server saves characters: <c>SaveOptions.UrlVariable</c>, which this assembly cannot see.</summary>
        private const string SaveUrlVariable = "GAMESERVER_API_URL";

        /// <summary>The D8 default (owner decision ADR 005 W27, 2026-12-15, after the VM runs): hold.</summary>
        public const LostInputFallback DefaultInputFallback = LostInputFallback.Hold;

        /// <summary>
        /// Server: what a player's tick without input simulates (<c>-inputFallback repeat|stand|hold</c>, ADR 003 D8). Kept
        /// switchable so the correction counts can be compared under jitter (late inputs) and loss.
        /// </summary>
        public LostInputFallback InputFallback = DefaultInputFallback;

        /// <summary>
        /// Server: the bounded input catch-up and its step budget (ADR 005 W22; <c>-inputCatchUp</c>, <c>-inputSlack</c>,
        /// <c>-inputWindowSeconds</c>). Default auto (on only with <c>-inputFallback hold</c>, the D8 default), depth 6, slack 4, window 2 s; resolved against <see cref="InputFallback"/> by
        /// <see cref="Parse"/>; logged in the launch line.
        /// </summary>
        public InputCatchUpSettings InputCatchUp = InputCatchUpSettings.Default;

        /// <summary>
        /// Server, measurements only (<c>-replicateCap N</c>, 2-255): FishNet's server input queue cap
        /// (<c>PredictionManager.SetMaximumServerReplicates</c>); 0 = the scene's value (15). Logged in the launch line.
        /// </summary>
        public int ReplicateCap;

        /// <summary>Server: which shots get a <c>[Fire]</c> log line (<c>-fireLog</c>; default off, ADR 005 round 1).</summary>
        public FireLogPolicy FireLog = FireLogPolicy.Off;

        /// <summary>
        /// Server: <c>-zeroSpread</c> turns the server's spread cone off (every pellet on its authored pattern, every bullet
        /// on the client's ray; ADR 005 W6), for direction and hitbox measurements only. Never on in a match.
        /// </summary>
        public bool ZeroSpread;

        /// <summary>
        /// Server (<c>-spawnNear x,z,radius</c>, metres): players start and come back within this circle, or null for the
        /// map's own spawn points. For tests and small evenings, so that people meet.
        /// </summary>
        public (float X, float Z, float Radius)? SpawnNear;

        /// <summary>
        /// Client/bot: <c>-fireClaim on|off</c>, or null when not given (then <see cref="SendsFireClaims"/> decides by build
        /// type and mode).
        /// </summary>
        public bool? FireClaims;

        /// <summary>
        /// Whether this client sends the debug <see cref="FireClaim"/> (what it believes it hit, and its origin) with each
        /// shot: <see cref="FireClaims"/> when given, else on for bots and debug builds (editor, development builds).
        /// </summary>
        public bool SendsFireClaims(bool isDebugBuild) => FireClaims ?? (Mode == LaunchMode.Bot || isDebugBuild);

        /// <summary>Problems found while parsing (bad numbers); the defaults were kept.</summary>
        public readonly List<string> Warnings = new List<string>();

        public bool IsClientMode => Mode == LaunchMode.Client || Mode == LaunchMode.Bot;

        public static LaunchOptions Parse(IReadOnlyList<string> args, Func<string, string> getEnvironment,
            bool isDedicatedServerBuild)
        {
            args ??= Array.Empty<string>();
            getEnvironment ??= _ => null;
            var options = new LaunchOptions();

            var server = HasFlag(args, "-server");
            var bot = HasFlag(args, "-bot");
            options.Strafe = HasFlag(args, "-strafe");
            options.ZeroSpread = HasFlag(args, "-zeroSpread");
            options.AllowDevLoadout = HasFlag(args, "-allowDevLoadout");
            options.DevAdmin = HasFlag(args, "-devAdmin");
            options.DevParty = HasFlag(args, "-devParty");
            if ((options.DevAdmin || options.DevParty) && NullIfEmpty(getEnvironment(SaveUrlVariable)) != null)
            {
                options.DevAdmin = options.DevParty = false;
                options.Warnings.Add("-devAdmin and -devParty are ignored: this server saves characters");
            }

            options.BotWeapon = NormalizeWeaponId(Value(args, "-botWeapon"));
            options.BotSpeedhack = HasFlag(args, "-botSpeedhack");
            options.ConnectUrl = Value(args, "-connect") ?? NullIfEmpty(getEnvironment("GAMESERVER_CONNECT"));
            options.ApiUrl = Value(args, "-api");
            options.Account = Value(args, "-account");
            var connectArg = Value(args, "-connect") != null;

            var s = options.Server;
            s.Port = ReadUShort(options, args, getEnvironment, "-port", "GAMESERVER_PORT", s.Port);
            s.UdpPort = ReadUShort(options, args, getEnvironment, "-udpPort", "GAMESERVER_UDP_PORT", s.UdpPort);
            s.ServerId = ReadInt(options, args, getEnvironment, "-serverId", "GAMESERVER_ID", s.ServerId, 1);
            s.Dummies = ReadInt(options, args, getEnvironment, "-dummies", "GAMESERVER_DUMMIES", s.Dummies, 0);
            s.StatsIntervalSeconds = ReadFloat(options, args, getEnvironment, "-statsInterval",
                "GAMESERVER_STATS_INTERVAL", s.StatsIntervalSeconds);

            var fallback = Value(args, "-inputFallback");
            if (fallback != null)
            {
                if (string.Equals(fallback, "repeat", StringComparison.OrdinalIgnoreCase))
                {
                    options.InputFallback = LostInputFallback.Repeat;
                }
                else if (string.Equals(fallback, "stand", StringComparison.OrdinalIgnoreCase))
                {
                    options.InputFallback = LostInputFallback.Stand;
                }
                else if (string.Equals(fallback, "hold", StringComparison.OrdinalIgnoreCase))
                {
                    options.InputFallback = LostInputFallback.Hold;
                }
                else
                {
                    options.Warnings.Add($"-inputFallback: '{fallback}' is not repeat, stand or hold, using {FallbackName(options.InputFallback)}");
                }
            }

            ParseCatchUp(options, args);

            var near = Value(args, "-spawnNear");
            if (near != null && !TryParseCircle(near, out options.SpawnNear))
            {
                options.Warnings.Add($"-spawnNear: '{near}' is not x,z,radius in metres, using the map's spawn points");
            }

            var fireLog = Value(args, "-fireLog");
            if (fireLog != null)
            {
                if (!TryParseFireLog(fireLog, out options.FireLog))
                {
                    options.Warnings.Add($"-fireLog: '{fireLog}' is not off, rejected, all or a whole number >= 1, using off");
                }
            }

            var fireClaim = Value(args, "-fireClaim");
            if (fireClaim != null)
            {
                if (string.Equals(fireClaim, "on", StringComparison.OrdinalIgnoreCase))
                {
                    options.FireClaims = true;
                }
                else if (string.Equals(fireClaim, "off", StringComparison.OrdinalIgnoreCase))
                {
                    options.FireClaims = false;
                }
                else
                {
                    options.Warnings.Add($"-fireClaim: '{fireClaim}' is not on or off, using the build default");
                }
            }

            if (bot)
            {
                options.Mode = LaunchMode.Bot;
                options.ConnectUrl ??= DefaultBotConnectUrl;
            }
            else if (server)
            {
                options.Mode = LaunchMode.Server;
            }
            else if (connectArg)
            {
                options.Mode = LaunchMode.Client;
            }
            else
            {
                options.Mode = isDedicatedServerBuild ? LaunchMode.Server : LaunchMode.Interactive;
            }

            return options;
        }

        public string Describe()
        {
            switch (Mode)
            {
                case LaunchMode.Server:
                    return $"server id={Server.ServerId} port={Server.Port} udpPort={Server.UdpPort} " +
                           $"dummies={Server.Dummies} statsInterval={Server.StatsIntervalSeconds.ToString(CultureInfo.InvariantCulture)}s " +
                           $"inputFallback={FallbackName(InputFallback)} fireLog={FireLog}" +
                           (ZeroSpread ? " zeroSpread" : string.Empty) +
                           (AllowDevLoadout ? " allowDevLoadout" : string.Empty) +
                           (DevAdmin ? " devAdmin" : string.Empty) +
                           (DevParty ? " devParty" : string.Empty) +
                           (SpawnNear is { } n ? FormattableString.Invariant($" spawnNear={n.X},{n.Z},{n.Radius}") : string.Empty) +
                           " " + InputCatchUp.Describe() +
                           (ReplicateCap > 0 ? $" replicateCap={ReplicateCap}" : string.Empty);
                case LaunchMode.Bot:
                    return $"bot connect={ConnectUrl}{(Strafe ? " strafe" : string.Empty)}" +
                           (BotWeapon != null ? $" botWeapon={BotWeapon}" : string.Empty) +
                           (Account != null ? $" account={Account}" : string.Empty) +
                           (BotSpeedhack ? " botSpeedhack" : string.Empty);
                case LaunchMode.Client:
                    return $"client connect={ConnectUrl}";
                default:
                    return "interactive";
            }
        }

        private static void ParseCatchUp(LaunchOptions options, IReadOnlyList<string> args)
        {
            var catchUp = options.InputCatchUp;
            var mode = Value(args, "-inputCatchUp");
            if (mode != null)
            {
                if (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    catchUp.Auto = true;
                }
                else if (string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase))
                {
                    catchUp.Auto = false;
                    catchUp.Enabled = true;
                }
                else if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase))
                {
                    catchUp.Auto = false;
                    catchUp.Enabled = false;
                }
                else if (int.TryParse(mode, NumberStyles.None, CultureInfo.InvariantCulture, out var depth) && depth >= 1 &&
                         depth <= InputCatchUpSettings.MaxAboveDepth)
                {
                    catchUp.Auto = false;
                    catchUp.Enabled = true;
                    catchUp.AboveDepth = depth;
                }
                else
                {
                    options.Warnings.Add($"-inputCatchUp: '{mode}' is not auto, on, off or a depth 1-" +
                                         $"{InputCatchUpSettings.MaxAboveDepth}, using auto");
                }
            }

            var slack = Value(args, "-inputSlack");
            if (slack != null)
            {
                if (int.TryParse(slack, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
                    value <= InputCatchUpSettings.MaxSlack)
                {
                    catchUp.Slack = value;
                }
                else
                {
                    options.Warnings.Add($"-inputSlack: '{slack}' is not a whole number 0-{InputCatchUpSettings.MaxSlack}, " +
                                         $"using {InputCatchUpSettings.DefaultSlack}");
                }
            }

            var window = Value(args, "-inputWindowSeconds");
            if (window != null)
            {
                if (float.TryParse(window, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                    seconds >= InputCatchUpSettings.MinWindowSeconds && seconds <= InputCatchUpSettings.MaxWindowSeconds)
                {
                    catchUp.WindowSeconds = seconds;
                }
                else
                {
                    options.Warnings.Add($"-inputWindowSeconds: '{window}' is not a number of seconds " +
                                         $"{InputCatchUpSettings.MinWindowSeconds.ToString(CultureInfo.InvariantCulture)}-" +
                                         $"{InputCatchUpSettings.MaxWindowSeconds.ToString(CultureInfo.InvariantCulture)}, " +
                                         $"using {InputCatchUpSettings.DefaultWindowSeconds.ToString(CultureInfo.InvariantCulture)}");
                }
            }

            // Auto follows the D8 fallback (parsed before this): on only with hold (ADR 005 W22 results).
            options.InputCatchUp = catchUp.ForFallback(options.InputFallback);

            var cap = Value(args, "-replicateCap");
            if (cap != null)
            {
                if (int.TryParse(cap, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 2 && value <= 255)
                {
                    options.ReplicateCap = value;
                }
                else
                {
                    options.Warnings.Add($"-replicateCap: '{cap}' is not a whole number 2-255, using the scene's cap");
                }
            }
        }

        private static bool TryParseCircle(string text, out (float X, float Z, float Radius)? circle)
        {
            circle = null;
            var parts = text.Split(',');
            if (parts.Length != 3)
            {
                return false;
            }

            var numbers = new float[3];
            for (var i = 0; i < 3; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) ||
                    float.IsNaN(numbers[i]) || float.IsInfinity(numbers[i]))
                {
                    return false;
                }
            }

            if (numbers[2] <= 0f)
            {
                return false;
            }

            circle = (numbers[0], numbers[1], numbers[2]);
            return true;
        }

        /// <summary>A weapon id as the catalog spells it: <c>weapon.</c> added when missing; null for null or blank.</summary>
        public static string NormalizeWeaponId(string value)
        {
            value = NullIfEmpty(value);
            if (value == null)
            {
                return null;
            }

            return value.StartsWith("weapon.", StringComparison.OrdinalIgnoreCase) ? value : "weapon." + value;
        }

        /// <summary>Parses a <c>-fireLog</c> value: off, rejected, all, or N (every rejection plus one shot in N).</summary>
        public static bool TryParseFireLog(string value, out FireLogPolicy policy)
        {
            policy = FireLogPolicy.Off;
            if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(value, "rejected", StringComparison.OrdinalIgnoreCase))
            {
                policy.Mode = FireLogMode.Rejected;
                return true;
            }

            if (string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
            {
                policy = FireLogPolicy.All;
                return true;
            }

            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var every) && every >= 1)
            {
                policy = every == 1 ? FireLogPolicy.All : new FireLogPolicy { Mode = FireLogMode.Sampled, SampleEvery = every };
                return true;
            }

            return false;
        }

        /// <summary>The <c>-inputFallback</c> value of <paramref name="mode"/>.</summary>
        public static string FallbackName(LostInputFallback mode) =>
            mode == LostInputFallback.Stand ? "stand" : mode == LostInputFallback.Hold ? "hold" : "repeat";

        // ------------------------------------------------------------------ parsing helpers

        private static bool HasFlag(IReadOnlyList<string> args, string flag)
        {
            for (var i = 0; i < args.Count; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The argument after the last <paramref name="flag"/> that has one, or null. The last occurrence wins, so
        /// extra arguments appended by the container scripts (GAMESERVER_ARGS, BOT_ARGS) override their defaults.
        /// </summary>
        private static string Value(IReadOnlyList<string> args, string flag)
        {
            for (var i = args.Count - 2; i >= 0; i--)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return NullIfEmpty(args[i + 1]);
                }
            }

            return null;
        }

        private static string NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string Raw(IReadOnlyList<string> args, Func<string, string> env, string flag, string envName,
            out string source)
        {
            var value = Value(args, flag);
            source = flag;
            if (value != null)
            {
                return value;
            }

            source = envName;
            return NullIfEmpty(env(envName));
        }

        private static ushort ReadUShort(LaunchOptions o, IReadOnlyList<string> args, Func<string, string> env,
            string flag, string envName, ushort fallback)
        {
            var raw = Raw(args, env, flag, envName, out var source);
            if (raw == null)
            {
                return fallback;
            }

            if (ushort.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0)
            {
                return value;
            }

            o.Warnings.Add($"{source}: '{raw}' is not a valid port, using {fallback}");
            return fallback;
        }

        private static int ReadInt(LaunchOptions o, IReadOnlyList<string> args, Func<string, string> env,
            string flag, string envName, int fallback, int minimum)
        {
            var raw = Raw(args, env, flag, envName, out var source);
            if (raw == null)
            {
                return fallback;
            }

            if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= minimum)
            {
                return value;
            }

            o.Warnings.Add($"{source}: '{raw}' is not a whole number >= {minimum}, using {fallback}");
            return fallback;
        }

        private static float ReadFloat(LaunchOptions o, IReadOnlyList<string> args, Func<string, string> env,
            string flag, string envName, float fallback)
        {
            var raw = Raw(args, env, flag, envName, out var source);
            if (raw == null)
            {
                return fallback;
            }

            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0f &&
                !float.IsInfinity(value))
            {
                return value;
            }

            o.Warnings.Add($"{source}: '{raw}' is not a number of seconds >= 0, using {fallback}");
            return fallback;
        }
    }
}
