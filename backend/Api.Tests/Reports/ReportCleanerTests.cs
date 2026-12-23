using System.Diagnostics;
using Game.Api.Reports;

namespace Game.Api.Tests.Reports;

/// <summary>What is taken out of a bug report before it is stored (ADR 041), and what must stay readable.</summary>
public sealed class ReportCleanerTests
{
    [Theory]
    // addresses
    [InlineData("connect to 203.0.113.7:7770 failed", "connect to [address] failed")]
    [InlineData("203.0.113.7", "[address]")]
    [InlineData("ip=203.0.113.7.", "ip=[address].")]
    [InlineData("host 203-0-113-7 is slow", "host [address] is slow")]
    [InlineData("from [2001:db8::ff00:42:8329]:443", "from [[address]]:443")]
    [InlineData("at ::1 and fe80::1", "at [address] and [address]")]
    [InlineData("2001:0db8:85a3:0000:0000:8a2e:0370:7334", "[address]")]
    [InlineData("::ffff:203.0.113.7", "[address]")]
    // web addresses and host names
    [InlineData("see https://example.org/a?b=c,d(e) now", "see [address] now")]
    [InlineData("url=wss://play.example.org/play/1", "url=[address]")]
    [InlineData("\"http://localhost:8001/api\"", "\"[address]\"")]
    [InlineData("go to www.example.com.", "go to [address]")]
    [InlineData("play.203-0-113-7.sslip.io/play/2 is down", "[address] is down")]
    [InlineData("EXAMPLE.COM", "[address]")]
    [InlineData("my_host.example.net:80", "[address]")]
    [InlineData("server zombie.box:7770", "server [address]")]
    // e-mails
    [InlineData("mail me: some.body+x@example.org, please", "mail me: [e-mail], please")]
    [InlineData("<a@b>", "<[e-mail]>")]
    [InlineData("店はplay.example.orgにある", "店は[address]にある")]
    // long random strings
    [InlineData("id 3f2504e0-4f89-11d3-9a0c-0305e82c3301 gone", "id [secret] gone")]
    [InlineData("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "[secret].[secret].[secret]")]
    [InlineData("AbCdEfGhIjKlMnOpQrStUvWxYz", "[secret]")]
    [InlineData("q2+Zb/8dKf3PzT0vXw9LmN7rYc1AeUhGj5SoQiB4Vk6=", "[secret]")]
    [InlineData("0123456789abcdef0123456789abcdef", "[secret]")]
    // said in words
    [InlineData("password=short", "password=[secret]")]
    [InlineData("Password: \"hunter2\" x", "Password: \"[secret]\" x")]
    [InlineData("Authorization: Bearer abc", "Authorization: Bearer [secret]")]
    [InlineData("ticket:abc", "ticket:[secret]")]
    [InlineData("{\"password\":\"hunter2\"}", "{\"password\":\"[secret]\"}")]
    [InlineData("{\"name\": \"Kim\", \"password\": \"hunter2, with (more)\", \"x\": 1}", "{\"name\": \"Kim\", \"password\": \"[secret]\", \"x\": 1}")]
    [InlineData("{\\\"password\\\":\\\"hunter2\\\"}", "{\\\"password\\\":\\\"[secret]\"}")]
    [InlineData("{\"refreshToken\":\"abc\"}", "{\"refreshToken\":\"[secret]\"}")]
    [InlineData("password = hunter2", "password = [secret]")]
    [InlineData("'password' : 'hunter2' x", "'password' : '[secret]' x")]
    [InlineData("password := hunter2 x", "password := [secret] x")]
    [InlineData("my Password =hunter2", "my Password =[secret]")]
    [InlineData("password: \"hunter2 without an end", "password: \"[secret] without an end")]
    [InlineData("bearer bearer Bearer abc def", "bearer bearer Bearer [secret] def")]
    // the name in a folder
    [InlineData("C:\\Users\\Some Body\\AppData\\x.log", "C:\\Users\\[name]\\AppData\\x.log")]
    [InlineData("/home/somebody/game", "/home/[name]/game")]
    [InlineData("in /Users/somebody", "in /Users/[name]")]
    public void WhatNobodyShouldSend_IsTakenOut(string text, string clean)
    {
        Assert.Equal(clean, ReportCleaner.Clean(text));
        Assert.Equal(clean, ReportCleaner.Clean(clean)); // the API cleans what the game has cleaned
    }

    [Theory]
    [InlineData("The door at 12:34:56 was open, 3.5 m away. Really?")]
    [InlineData("I fell through the floor near the mall (twice) :: help")]
    [InlineData("[Map] aldervale: 5321 colliders, build 0.4.1-dev")]
    [InlineData("Unity 6000.3.13f1, FishNet 4.7.5, ANGLE (NVIDIA, NVIDIA GeForce RTX 3090 (0x00002204) Direct3D11 vs_5_0 ps_5_0, D3D11)")]
    [InlineData("NullReferenceException: Object reference not set to an instance of an object.")]
    [InlineData("Game.Net.FishNet.FishNetPredictedMotor.Simulate (System.IO.Stream s) (at Assets/Game/Scripts/Net/FishNet/FishNetPredictedMotor.cs:1204)")]
    [InlineData("Dörren är låst på övervåningen, 店のドアが開かない。助けて")]
    [InlineData("SM_Chr_Hunter_Male_01_LOD0_2 weapon.pistol_light attachment.sight_red_dot ui.hud.field_kit")]
    [InlineData("the password field is too small, and the ticket was refused")]
    [InlineData("it says 'password' (again), but \"the ticket\" is fine = good")]
    [InlineData("{\"password\":\"\",\"name\":\"Kim\"}")]
    [InlineData("2026-12-23T14:05:06 frame 16.7 ms p99 33.4 ms")]
    [InlineData("")]
    public void WhatHelps_Stays(string text) => Assert.Equal(text, ReportCleaner.Clean(text));

    [Fact]
    public void Null_IsEmpty() => Assert.Equal("", ReportCleaner.Clean(null!));

    /// <summary>
    /// Texts made to be slow or to go too deep: each is as long as a report's log may be. On a very small stack, because a
    /// method that calls itself for every word once stopped the whole API here, and only now and then.
    /// </summary>
    [Fact]
    public void NoText_MakesItSlowOrTooDeep()
    {
        string[] pieces =
        [
            "a", "1.", "1-", ":", "a:", "://", "x://", "x:// ", "@", "a@", "users/", "/home/", "users\\ ", "password=", "password= ", "password ", "password\"", "password \\", "\"password\":\"", "pwd ='", "bearer ", "token:bearer ",
            "bearer \"", "a.", "/", "=", "-", "_", "a.b:1", "1:", "a/", "A1", "ab+/", "1.1.1.1", "1.1.1.1 ", "::", "a.com/", "a.com", "[", "\n", "ä", "ä1.1.1.1",
        ];
        var slowest = TimeSpan.Zero;
        Exception? wrong = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    foreach (var piece in pieces)
                    {
                        var clock = Stopwatch.StartNew();
                        ReportCleaner.Clean(string.Concat(Enumerable.Repeat(piece, 40_000 / piece.Length)));
                        ReportCleaner.Clean(string.Concat(Enumerable.Range(0, 100).Select(i => string.Concat(Enumerable.Repeat(piece, 390 / piece.Length)) + " ")));
                        slowest = clock.Elapsed > slowest ? clock.Elapsed : slowest;
                    }

                    var random = new Random(41);
                    for (var round = 0; round < 3_000; round++)
                    {
                        var text = string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => pieces[random.Next(pieces.Length)]));
                        ReportCleaner.Clean(text);
                    }
                }
                catch (Exception e)
                {
                    wrong = e;
                }
            },
            128 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(wrong);
        Assert.True(slowest < TimeSpan.FromSeconds(1), slowest.ToString());
    }

    /// <summary>The game cleans with the same rules: its file may differ only in the namespace.</summary>
    [Fact]
    public void TheGame_CleansWithTheSameFile()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "backend")))
        {
            root = Path.GetDirectoryName(root);
        }

        var client = Path.Combine(root!, "client", "Assets", "Game", "Scripts", "Reports", "ReportCleaner.cs");
        if (!File.Exists(client))
        {
            Assert.Skip("No client/ folder here (the VM).");
        }

        static string Text(string file) => File.ReadAllText(file).ReplaceLineEndings("\n");
        var api = Text(Path.Combine(root!, "backend", "Api", "Reports", "ReportCleaner.cs"));
        Assert.Equal(api.Replace("namespace Game.Api.Reports", "namespace Game.Reports", StringComparison.Ordinal), Text(client));
    }
}
