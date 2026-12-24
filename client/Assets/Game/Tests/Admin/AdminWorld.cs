using System;
using System.Collections.Generic;
using Game.Admin;
using Game.Inventory;
using Game.Net;
using UnityEngine;

namespace Game.Tests.Admin
{
    /// <summary>A small world with bodies that stand where they are put.</summary>
    internal sealed class AdminWorld : IAdminWorld
    {
        public readonly Dictionary<int, AdminBody> Bodies = new Dictionary<int, AdminBody>(); // by entity id
        public readonly List<string> Done = new List<string>();
        public bool HasRoom = true;
        public bool HasZombies { get; set; } = true;
        public int Zombies; // how many still fit; 0 = all
        public bool Throws;

        public bool TryGetBody(PlayerRecord player, out AdminBody body) => Bodies.TryGetValue(player.EntityId, out body);

        public bool Heal(PlayerRecord player)
        {
            if (Throws)
            {
                throw new InvalidOperationException("test");
            }

            Done.Add($"heal {player.Name}");
            return true;
        }

        public bool TryGround(float x, float z, out Vector3 feet)
        {
            feet = new Vector3(x, 5f, z);
            return HasRoom;
        }

        public bool TryBeside(Vector3 feet, out Vector3 place)
        {
            place = feet + Vector3.right;
            return HasRoom;
        }

        public Vector3 StartOf(PlayerRecord player) => new Vector3(1f, 2f, 3f);

        public bool IsFalling(Vector3 feet) => feet.y < -50f;

        public bool Teleport(PlayerRecord player, Vector3 feet)
        {
            var body = Bodies[player.EntityId];
            body.Feet = feet;
            Bodies[player.EntityId] = body;
            Done.Add($"teleport {player.Name}");
            return true;
        }

        public bool TrySpawnZombie(int kind, Vector3 feet, float yaw)
        {
            Done.Add("zombie");
            return HasRoom && (Zombies == 0 || --Zombies > 0);
        }

        public string ZombieName(int kind) => kind == 0 ? "Infected" : null;

        public bool DropCrate(PlayerRecord player, AdminCrate crate)
        {
            Done.Add($"crate {crate.Name}");
            return true;
        }

        public WorldSettingResult WorldAnswer;

        public WorldSettingResult SetWorld(in WorldSettingRequest request, out string what)
        {
            what = $"world {request.Setting} {request.Value}";
            Done.Add(what);
            return WorldAnswer;
        }

        public void Kick(int clientId) => Done.Add($"kick {clientId}");

        public IShooterRecords Records { get; set; }

        public int ZombiesNear = 3;

        public int RemoveZombies(Vector3 place, float metres)
        {
            Done.Add($"remove {metres}");
            return ZombiesNear;
        }

        /// <summary>Two items: number 0 stacks to 30, number 1 does not.</summary>
        public string ItemId(int item, out int stack)
        {
            stack = item == 0 ? 30 : 1;
            return item == 0 ? "ammo.test" : item == 1 ? "weapon.test" : null;
        }

        public readonly List<CarriedItem> Carried = new List<CarriedItem>();

        public bool TryLook(PlayerRecord player, List<CarriedItem> into)
        {
            Done.Add($"look {player.Name}");
            into.AddRange(Carried);
            return true;
        }

        /// <summary>Everything but a running countdown; Planned = fine.</summary>
        public RestartAnswer Trouble;

        public float? RestartIn;

        public RestartAnswer MayRestart() => Trouble != RestartAnswer.Planned ? Trouble : RestartIn.HasValue ? RestartAnswer.AlreadyPlanned : RestartAnswer.Planned;

        public RestartAnswer TryRestart(float seconds)
        {
            var answer = MayRestart();
            if (answer == RestartAnswer.Planned && !ServerRestart.IsChoice(seconds))
            {
                return RestartAnswer.WrongTime;
            }

            if (answer == RestartAnswer.Planned)
            {
                RestartIn = seconds;
                Done.Add($"restart {seconds}");
            }

            return answer;
        }

        public bool StopRestart()
        {
            var was = RestartIn.HasValue;
            RestartIn = null;
            if (was)
            {
                Done.Add("stop");
            }

            return was;
        }

        public bool TryGetRestart(out float secondsLeft)
        {
            secondsLeft = RestartIn ?? 0f;
            return RestartIn.HasValue;
        }
    }

    /// <summary>Numbers as a test wants them.</summary>
    internal sealed class AdminRecords : IShooterRecords
    {
        public readonly Dictionary<Guid, ShooterNumbers> Numbers = new Dictionary<Guid, ShooterNumbers>();
        public readonly Dictionary<Guid, OddSigns> Signs = new Dictionary<Guid, OddSigns>(); // once each
        public int Judged;

        public bool TryGetNumbers(Guid account, out ShooterNumbers numbers) => Numbers.TryGetValue(account, out numbers);

        public void CountKill(int entityId) => throw new NotSupportedException();

        public void CountThrottled(int entityId, int ticks) => throw new NotSupportedException();

        public OddSigns Judge(Guid account, uint tick, out ShooterNumbers recent)
        {
            Judged++;
            Numbers.TryGetValue(account, out recent);
            return Signs.Remove(account, out var signs) ? signs : OddSigns.None;
        }
    }

    /// <summary>The API: keeps what it was asked and answers when the test says so.</summary>
    internal sealed class AdminApi : IRunApi
    {
        public readonly List<(string Route, object Body, Action<int, object, string> Answer)> Asked =
            new List<(string, object, Action<int, object, string>)>();

        public void Get<T>(string route, Action<int, T, string> answer) where T : class => Post(route, null, answer);

        public void Post<T>(string route, object body, Action<int, T, string> answer) where T : class =>
            Asked.Add((route, body, (status, result, code) => answer(status, (T)result, code)));

        /// <summary>What the API says to a refusal, for the next answers.</summary>
        public string Text = string.Empty;

        public void Ask<T>(string route, object body, Action<RunAnswer<T>> answer) where T : class =>
            Asked.Add((route, body, (status, result, code) => answer(new RunAnswer<T>(status, (T)result, code, status >= 200 && status < 300 ? string.Empty : Text))));
    }
}
