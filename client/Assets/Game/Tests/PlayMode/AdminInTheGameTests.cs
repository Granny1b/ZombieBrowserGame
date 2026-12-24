#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Admin;
using Game.Net;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    /// <summary>
    /// The new requests of an admin (ADR 045) in the whole game, as server and client on the grey box: through the netcode, the
    /// rules, and what the adapter asks of the other features. In the editor everybody is an admin, and nothing is saved, so
    /// publishing and the restart can only be refused here.
    /// </summary>
    public sealed class AdminInTheGameTests
    {
        private const string Scene = "Assets/Game/Scenes/GreyBox.unity";
        private const ushort Port = 7982, UdpPort = 7983;

        private readonly HashSet<GameObject> _notMine = new HashSet<GameObject>();
        private WeaponCatalog _catalogBefore;
        private (int Rate, SimulationMode Physics) _before; // FishNet sets both and leaves them
        private AdminAnswer? _answer;
        private ushort _number;

        [UnityTest]
        [Timeout(120000)]
        public IEnumerator EveryNewRequest_IsAnswered()
        {
            _catalogBefore = WeaponCatalog.Active;
            _before = (Application.targetFrameRate, Physics.simulationMode);
            _notMine.UnionWith(OneSetOfNumbersTests.Lasting());
            LogAssert.ignoreFailingMessages = true; // without a screen and bought art there are warnings that are not the subject
            EditorSceneManager.LoadSceneInPlayMode(Scene, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            OneSetOfNumbersTests.InstallFeatures();
            yield return null;
            yield return null;
            Assert.That(NetServices.Session.StartHost(new ServerStartOptions { Port = Port, UdpPort = UdpPort, StatsIntervalSeconds = 0f }), Is.True);
            for (var until = Time.realtimeSinceStartup + 30f; NetServices.LocalPlayer == null && Time.realtimeSinceStartup < until;)
            {
                yield return null;
            }

            Assert.That(NetServices.LocalPlayer, Is.Not.Null, "nobody spawned");
            yield return new WaitForSecondsRealtime(1f);
            var admin = ClientAdmin.Local;
            admin.Answered += OnAnswer;
            try
            {
                yield return Ask(new AdminRequest { Action = AdminAction.Bag }, AdminAnswer.Done);
                Assert.That(admin.Bag.Items, Is.Not.Empty, "the starter kit");
                Assert.That(admin.Bag.Items.All(i => i.Amount > 0));
                var weapons = admin.Bag.Items.Count;

                yield return Ask(new AdminRequest { Action = AdminAction.ItemCrate, Item = (ushort)admin.Bag.Items[0].Item, Amount = 1 }, AdminAnswer.Done);
                yield return Ask(new AdminRequest { Action = AdminAction.ItemCrate, Item = 60000, Amount = 1 }, AdminAnswer.Wrong);
                yield return Ask(new AdminRequest { Action = AdminAction.Bag }, AdminAnswer.Done);
                Assert.That(admin.Bag.Items.Count, Is.EqualTo(weapons), "a look takes and gives nothing, and the crate is on the ground");

                yield return Ask(new AdminRequest { Action = AdminAction.Say, Text = "hello <b>all</b>" }, AdminAnswer.Done);
                Assert.That(ClientNews.Local.Line.Text, Is.EqualTo("hello <b>all</b>"));
                yield return Ask(new AdminRequest { Action = AdminAction.RemoveZombies, Metres = 50 },
                    CrowdServices.Server == null ? AdminAnswer.NoZombies : AdminAnswer.Nothing);

                yield return Ask(new AdminRequest { Action = AdminAction.Versions }, AdminAnswer.NoAccounts);
                Assert.That((admin.Versions.Running, admin.Versions.Asked, admin.Versions.Newest), Is.EqualTo((0L, 0L, -1L)));
                yield return Ask(new AdminRequest { Action = AdminAction.Bans }, AdminAnswer.NoAccounts);
                yield return Ask(new AdminRequest { Action = AdminAction.Publish, Seconds = 10, Changes = new[] { new WeaponChange(0, 1, 2000) } }, AdminAnswer.NoAccounts);
                yield return Ask(new AdminRequest { Action = AdminAction.Restart, Seconds = 10 }, AdminAnswer.NoRestart);
                yield return Ask(new AdminRequest { Action = AdminAction.StopRestart }, AdminAnswer.Nothing);
                Assert.That(ClientNews.Local.IsRestarting, Is.False);
            }
            finally
            {
                admin.Answered -= OnAnswer;
            }
        }

        private void OnAnswer(ushort number, AdminAnswer answer)
        {
            if (number == _number)
            {
                _answer = answer;
            }
        }

        private IEnumerator Ask(AdminRequest request, AdminAnswer expected)
        {
            yield return new WaitForSecondsRealtime(0.25f); // not too often
            _answer = null;
            _number = ClientAdmin.Local.Send(request);
            for (var until = Time.realtimeSinceStartup + 10f; !_answer.HasValue && Time.realtimeSinceStartup < until;)
            {
                yield return null;
            }

            Assert.That(_answer, Is.EqualTo(expected), request.Action.ToString());
        }

        [UnityTearDown]
        public IEnumerator Stop()
        {
            NetServices.Session?.StopClient();
            NetServices.Session?.StopServer();
            yield return new WaitForSecondsRealtime(0.5f);
            var old = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(SceneManager.CreateScene("After " + nameof(AdminInTheGameTests)));
            yield return SceneManager.UnloadSceneAsync(old);
            foreach (var mine in OneSetOfNumbersTests.Lasting().Where(o => !_notMine.Contains(o)))
            {
                Object.Destroy(mine);
            }

            yield return null;
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_catalogBefore);
            (Application.targetFrameRate, Physics.simulationMode) = _before;
        }
    }
}
#endif
