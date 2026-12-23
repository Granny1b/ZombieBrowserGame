using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Core;
using NUnit.Framework;

namespace Game.Tests.Reports
{
    /// <summary>A report's upload may take longer than any other call (ADR 041): every call has its own time limit.</summary>
    public sealed class ApiHttpTimeTests
    {
        private const int ServerWaitsMs = 1500;

        [TestCase(0.3f, 0)]
        [TestCase(20f, 200)]
        public void ACall_WaitsAsLongAsItWasGiven(float seconds, int expected)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var http = new ApiHttp($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
            try
            {
                Task.Run(() =>
                {
                    using var client = listener.AcceptTcpClient();
                    var stream = client.GetStream();
                    stream.Read(new byte[4096], 0, 4096);
                    Thread.Sleep(ServerWaitsMs);
                    var answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                    stream.Write(answer, 0, answer.Length);
                });
                var status = -1;
                http.Post("/api/slow", null, null, (code, _) => status = code, seconds);
                var clock = Stopwatch.StartNew();
                while (status < 0 && clock.Elapsed.TotalSeconds < 15)
                {
                    http.Tick();
                    Thread.Sleep(10);
                }

                Assert.That(status, Is.EqualTo(expected));
                Assert.That(clock.ElapsedMilliseconds, expected == 0 ? Is.LessThan(ServerWaitsMs) : (NUnit.Framework.Constraints.IResolveConstraint)Is.GreaterThanOrEqualTo(ServerWaitsMs - 100));
            }
            finally
            {
                http.Close();
                listener.Stop();
            }
        }
    }
}
