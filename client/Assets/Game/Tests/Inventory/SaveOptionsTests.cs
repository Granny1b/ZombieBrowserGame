using System.Collections.Generic;
using NUnit.Framework;

namespace Game.Inventory.Tests
{
    public sealed class SaveOptionsTests
    {
        private static SaveOptions Read(string version, out string problem)
        {
            var values = new Dictionary<string, string>
            {
                [SaveOptions.UrlVariable] = "http://api:8080",
                [SaveOptions.TokenVariable] = new string('t', 32),
                [SaveOptions.ContentVersionVariable] = version,
            };
            return SaveOptions.FromEnvironment(name => values.TryGetValue(name, out var value) ? value : null, out problem);
        }

        [TestCase(null, 0L)]
        [TestCase("", 0L)]
        [TestCase("0", 0L)]
        [TestCase(" 12 ", 12L)]
        [TestCase("latest", Weapons.WeaponVersionLoader.Latest)]
        public void ContentVersion_IsRead(string text, long expected)
        {
            Assert.AreEqual(expected, Read(text, out var problem).ContentVersion);
            Assert.IsNull(problem);
        }

        /// <summary>A typing mistake must not start a server with other numbers than the owner asked for.</summary>
        [TestCase("-1")]
        [TestCase("newest")]
        [TestCase("1.5")]
        public void ContentVersion_ThatIsNoNumber_IsAProblem(string text)
        {
            Read(text, out var problem);
            StringAssert.Contains(SaveOptions.ContentVersionVariable, problem);
        }
    }
}
