using System.Collections.Generic;
using Game.Windows;
using NUnit.Framework;

namespace Game.Tests.Windows
{
    /// <summary>ADR 024 W10: the window message's bytes, and the server's launch options.</summary>
    public sealed class WindowCodecTests
    {
        [TestCase(0, 0UL, 0UL)]
        [TestCase(1, 1UL, 1UL)]
        [TestCase(8, 0b1010_0110UL, 0b0000_0100UL)]
        [TestCase(13, 0x1FFFUL, 0x1001UL)]
        [TestCase(64, ulong.MaxValue, 0x8000_0000_0000_0001UL)]
        public void RoundTrip(int count, ulong broken, ulong fresh)
        {
            var bytes = new byte[WindowCodec.MaxSize];
            var length = WindowCodec.Write(count, broken, fresh, bytes);
            Assert.That(length, Is.EqualTo(WindowCodec.Size(count)));
            Assert.That(WindowCodec.TryRead(bytes, length, out var c, out var b, out var f), Is.True);
            Assert.That((c, b, f), Is.EqualTo((count, broken, fresh)));
        }

        [Test]
        public void EightWindows_AreFourBytes()
        {
            Assert.That(WindowCodec.Size(8), Is.EqualTo(4));
        }

        [Test]
        public void Write_DropsBitsPastTheCount_AndFreshThatIsNotBroken()
        {
            var bytes = new byte[WindowCodec.MaxSize];
            var length = WindowCodec.Write(3, 0xFFUL, 0b1100UL | 0b001UL, bytes);
            Assert.That(WindowCodec.TryRead(bytes, length, out _, out var broken, out var fresh), Is.True);
            Assert.That(broken, Is.EqualTo(0b111UL));
            Assert.That(fresh, Is.EqualTo(0b101UL));
        }

        [Test]
        public void CorruptData_IsRefused_WithoutReadingPastTheLength()
        {
            var bytes = new byte[WindowCodec.MaxSize];
            var length = WindowCodec.Write(8, 0b11UL, 0b01UL, bytes);

            Assert.That(WindowCodec.TryRead(bytes, length - 1, out _, out _, out _), Is.False, "short");
            Assert.That(WindowCodec.TryRead(bytes, 1, out _, out _, out _), Is.False, "no count");
            Assert.That(WindowCodec.TryRead(null, 0, out _, out _, out _), Is.False);
            Assert.That(WindowCodec.TryRead(bytes, bytes.Length + 1, out _, out _, out _), Is.False, "longer than the buffer");

            var other = (byte[])bytes.Clone();
            other[0] = WindowCodec.Version + 1;
            Assert.That(WindowCodec.TryRead(other, length, out _, out _, out _), Is.False, "another version");

            other = (byte[])bytes.Clone();
            other[1] = 65;
            Assert.That(WindowCodec.TryRead(other, length, out _, out _, out _), Is.False, "more windows than fit");

            var five = new byte[WindowCodec.MaxSize];
            var fiveLength = WindowCodec.Write(5, 0, 0, five);
            five[2] = 0b1000_0000;
            Assert.That(WindowCodec.TryRead(five, fiveLength, out _, out _, out _), Is.False, "a bit past the count");

            other = (byte[])bytes.Clone();
            other[3] = 0b100; // fresh but not broken
            Assert.That(WindowCodec.TryRead(other, length, out _, out _, out _), Is.False);
        }

        [Test]
        public void LaunchOptions()
        {
            var warnings = new List<string>();
            var options = WindowLaunchOptions.Parse(new[] { "-windows", "off", "-windowRepair", "30" }, warnings);
            Assert.That(options.Off, Is.True);
            Assert.That(options.RepairSeconds, Is.EqualTo(30f));
            Assert.That(warnings, Is.Empty);

            options = WindowLaunchOptions.Parse(new[] { "-windows", "maybe", "-windowRepair", "-3" }, warnings);
            Assert.That(options.Off, Is.False);
            Assert.That(options.RepairSeconds, Is.Zero);
            Assert.That(warnings, Has.Count.EqualTo(2));

            Assert.That(WindowLaunchOptions.Parse(new string[0]).Off, Is.False);
        }
    }
}
