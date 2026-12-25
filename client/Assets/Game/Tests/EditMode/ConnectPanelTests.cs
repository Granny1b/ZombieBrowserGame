using System.Reflection;
using Game.Player;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>A click captures the mouse everywhere except over the connect panel that is drawn now.</summary>
    public sealed class ConnectPanelTests
    {
        private const float Height = 600f;

        [SetUp]
        [TearDown]
        public void Clear() => PlayerInputSampler.CloseScreens();

        /// <summary>A place on the picture as the eye counts, from the top left; the mouse counts from the bottom.</summary>
        private static bool IsForThePanel(float right, float down) => PlayerInputSampler.IsOverPanel(new Vector2(right, Height - down), Height);

        [Test]
        public void WithoutAPanel_EveryClickIsForTheGame()
        {
            PlayerInputSampler.PanelArea = NetConnectPanel.Area(false, true);
            Assert.That(IsForThePanel(20f, 50f), Is.False);
            Assert.That(IsForThePanel(0f, 0f), Is.False);
            Assert.That(IsForThePanel(20f, Height), Is.False);
        }

        [Test]
        public void OnlyWhereThePanelIsDrawn_AClickIsForThePanel()
        {
            PlayerInputSampler.PanelArea = NetConnectPanel.Area(true, false);
            Assert.That(IsForThePanel(20f, 50f), "its Settings button");
            Assert.That(IsForThePanel(20f, 20f), Is.False, "above it");
            Assert.That(IsForThePanel(20f, 110f), Is.False, "below the small panel of a player");
            Assert.That(IsForThePanel(335f, 50f), Is.False, "right of it");
            Assert.That(IsForThePanel(20f, Height - 50f), Is.False, "the bottom of the picture is not the top");

            PlayerInputSampler.PanelArea = NetConnectPanel.Area(true, true);
            Assert.That(IsForThePanel(20f, 110f), "the address and the buttons of a developer");
        }

        /// <summary>Called by hand: Unity calls neither outside play mode.</summary>
        [TestCase("OnGUI")]
        [TestCase("OnDisable")]
        public void APanelThatIsHiddenOrGone_LeavesNothingBehind(string message)
        {
            var screen = new object();
            var panel = new GameObject("panel").AddComponent<NetConnectPanel>();
            try
            {
                PlayerInputSampler.SetScreen(screen, true); // hides it
                PlayerInputSampler.PanelArea = NetConnectPanel.Area(true, true);
                Assert.That(IsForThePanel(20f, 50f));
                var method = typeof(NetConnectPanel).GetMethod(message, BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(method, Is.Not.Null);
                method.Invoke(panel, null);
                Assert.That(IsForThePanel(20f, 50f), Is.False);
            }
            finally
            {
                PlayerInputSampler.SetScreen(screen, false);
                Object.DestroyImmediate(panel.gameObject);
            }
        }
    }
}
