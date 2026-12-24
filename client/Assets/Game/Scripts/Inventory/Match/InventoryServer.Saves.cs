using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Inventory.Server;
using Game.Net;
using Game.Persistence;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// Saved characters (ADR 011): who plays which one, and everything that happens goes to the API. Without
    /// <see cref="SaveOptions"/> none of this runs, and every player gets a new character that is gone with it.
    /// </summary>
    public sealed partial class InventoryServer
    {
        private const string SaveTag = "[Save]";

        private readonly Dictionary<int, JoinAttempt> _joins = new Dictionary<int, JoinAttempt>();
        private ISaveApi _api;
        private SaveLink _link;
        private SaveSessions _sessions;
        private HttpRunApi _runApi;
        private StandingPoll _standings;
        private bool _stopping;

        /// <summary>Tests put their own here before <see cref="Begin"/>.</summary>
        internal ISaveApi SaveApi { set => _api = value; }

        /// <summary>Tests turn this clock themselves.</summary>
        internal Func<double> Clock { get; set; } = () => Time.realtimeSinceStartupAsDouble;

        internal SaveLink Link => _link;

        public int SavesWaiting => _link != null ? (int)(_link.LastSeq - _link.StoredSeq) : 0;
        internal SaveSessions Sessions => _sessions;

        public Action<int, JoinRefusal> SendAway { get; set; }

        public SaveStatus Saving => _link == null ? SaveStatus.Off : _link.State switch
        {
            SaveState.Failed => SaveStatus.Failed,
            _ when _stopping => SaveStatus.Stalled,
            SaveState.Ready => SaveStatus.Ready,
            SaveState.Stalled => SaveStatus.Stalled,
            _ => SaveStatus.Starting,
        };

        public bool IsStoring => _link != null && !_stopping && _link.IsStoring;

        /// <summary>Before the world is made: the link is its journal.</summary>
        private void PrepareSaving(SaveOptions saving)
        {
            if (saving == null)
            {
                return;
            }

            if (_api == null)
            {
                _api = new HttpSaveApi(saving);
                PlayerServices.RunApi = _runApi = new HttpRunApi(saving, () => _link?.RunId);
            }

            _link = new SaveLink(_api);
            _link.Log += line =>
            {
                if (_link.State == SaveState.Failed)
                {
                    Debug.LogError($"{SaveTag} {line}");
                }
                else
                {
                    Debug.Log($"{SaveTag} {line}");
                }
            };
            _journal.Next = _link;
        }

        private void BeginSaving(SaveOptions saving)
        {
            if (saving == null)
            {
                return;
            }

            _link.World = _world;
            _sessions = new SaveSessions(_link, _world);
            _sessions.Problem += problem => Debug.LogError($"{SaveTag} {problem}");
            _sessions.TakenOver += old =>
            {
                _sessions.ClientGone(old);
                _joins.Remove(old.ClientId);
                Debug.Log($"{SaveTag} client {old.ClientId}: its character is played from another connection now");
                SendAway?.Invoke(old.ClientId, JoinRefusal.TakenOver);
            };
            _sessions.Unloading += ForgetHandles;
            if (PlayerServices.RunApi != null)
            {
                _standings = new StandingPoll(PlayerServices.RunApi, PlayerServices.Directory,
                    clientId => SendAway?.Invoke(clientId, JoinRefusal.Banned));
            }

            _link.Begin(saving.ServerId, saving.MapId, saving.Build, Clock(), saving.ContentVersion);
            Debug.Log($"{SaveTag} characters are saved at {saving.ApiUrl} (server {saving.ServerId}, map {saving.MapId})");
        }

        private void TickSaving()
        {
            if (_link == null)
            {
                return;
            }

            (_api as HttpSaveApi)?.Tick();
            _runApi?.Tick();
            var now = Clock();
            if (!_stopping)
            {
                _standings?.Tick(now);
            }

            foreach (var character in _characters.Values)
            {
                if (!character.Dead && _sessions.IsCheckpointDue(character.Session))
                {
                    SyncRounds(character); // also what was fired since the last reload
                    _sessions.Checkpoint(character.Session, PlaceOf(character.Player));
                }
            }

            _sessions.Tick(now); // right before the link: it needs the moment between two tickets
            _link.Tick(now);
        }

        // ------------------------------------------------------------------ joining

        public void Join(int clientId, string ticket, ulong page, bool automatic, Action<JoinRefusal> answer)
        {
            if (_link == null)
            {
                answer(JoinRefusal.None);
                return;
            }

            if (string.IsNullOrEmpty(ticket) || Saving != SaveStatus.Ready || _joins.ContainsKey(clientId))
            {
                answer(string.IsNullOrEmpty(ticket) ? JoinRefusal.LoginNeeded : JoinRefusal.NotReady);
                return;
            }

            var client = new JoinAttempt(clientId, page, automatic);
            _joins.Add(clientId, client);
            _sessions.Join(client, ticket, (session, code) =>
            {
                if (session != null)
                {
                    Debug.Log($"{SaveTag} client {clientId} plays character {session.Character}");
                }
                else
                {
                    _joins.Remove(clientId);
                    Debug.Log($"{SaveTag} client {clientId} was refused: {code}");
                }

                answer(session != null ? JoinRefusal.None : code switch
                {
                    ApiErrorCodes.InWorld => JoinRefusal.InWorld,
                    ApiErrorCodes.Banned => JoinRefusal.Banned,
                    ApiErrorCodes.RunEnded => JoinRefusal.NotReady,
                    SaveSessions.UnknownItems => JoinRefusal.UnknownItems,
                    SaveSessions.PlayedElsewhere => JoinRefusal.TakenOver,
                    _ => JoinRefusal.TicketRefused,
                });
            });
        }

        private CharacterSession SessionOf(int clientId) =>
            _joins.TryGetValue(clientId, out var client) ? _sessions.Of(client) : null;

        public bool TryGetIdentity(int clientId, out PlayerIdentity who)
        {
            var session = SessionOf(clientId);
            who = session != null
                ? new PlayerIdentity(session.Account, session.Character, session.Name, StandingPoll.Read(session.Standing))
                : default;
            return session != null;
        }

        public bool MaySpawn(int clientId) => _link == null || SessionOf(clientId) != null;

        public IInventoryPlayer StandingBody(int clientId) =>
            _link != null && SessionOf(clientId)?.Body is Character body ? body.Player : null;

        public bool TryGetPlace(int clientId, out Vector3 feet, out float yaw, out int healthCentiHp)
        {
            (feet, yaw, healthCentiHp) = (default, 0f, 0);
            if (_link == null || !(SessionOf(clientId)?.Place is { } place))
            {
                return false;
            }

            (feet, yaw, healthCentiHp) = (new Vector3(place.X, place.Y, place.Z), place.Yaw, place.HealthCentiHp);
            return true;
        }

        public bool TryGetNeeds(int clientId, out int food, out int water, out bool bleeding)
        {
            (food, water, bleeding) = (CharacterNeeds.Full, CharacterNeeds.Full, false);
            if (_link == null || !(SessionOf(clientId)?.Place is { HasNeeds: true } place))
            {
                return false;
            }

            (food, water, bleeding) = (place.Needs.Food, place.Needs.Water, place.Needs.Bleeding);
            return true;
        }

        public MissionProgressDto[] TakeMissions(int clientId) => _link != null ? SessionOf(clientId)?.TakeMissions() : null;

        public bool SaveMission(Guid character, MissionProgressDto progress) => SaveMission(character, progress, withCrate: false);

        private bool SaveMission(Guid character, MissionProgressDto progress, bool withCrate) =>
            _link != null && _sessions.IsHere(character) && _link.Mission(character, progress, withCrate);

        public SavedNeedsSource NeedsSource { get; set; }

        public Guid CharacterOf(int clientId) => _link != null ? SessionOf(clientId)?.Character ?? Guid.Empty : Guid.Empty;

        /// <summary>For a checkpoint and for when the body goes: with the needs the survival feature knows (ADR 023 S8).</summary>
        private CharacterPlace PlaceOf(IInventoryPlayer player) =>
            new CharacterPlace(player.Feet.x, player.Feet.y, player.Feet.z, player.Yaw, player.HealthCentiHp,
                _characters.TryGetValue(player, out var character) ? NeedsOf(character.Id) : null);

        /// <summary>Null when nobody knows them: then the API keeps what it has. A broken source costs the needs, not the save.</summary>
        private CharacterNeeds? NeedsOf(Guid character)
        {
            var source = NeedsSource;
            if (source == null)
            {
                return null;
            }

            try
            {
                return source(character, out var food, out var water, out var bleeding)
                    ? new CharacterNeeds(food, water, bleeding)
                    : (CharacterNeeds?)null;
            }
            catch (Exception problem)
            {
                Debug.LogError($"{SaveTag} the needs of character {character} could not be read: {problem}");
                return null;
            }
        }

        /// <summary>A saved character comes into its new object, with what it carries.</summary>
        private void Enter(Character character)
        {
            (_dropAt, _dropBy) = (character.Player.Feet, character.Id);
            foreach (var repair in _sessions.Enter(character.Session, character))
            {
                OnCommitted(repair);
            }

            foreach (var container in new[] { character.Items.Equipment, character.Items.Backpack })
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    if (!container[slot].IsEmpty)
                    {
                        character.Dirty.Add(new SlotAddress(container.Id, slot));
                    }
                }
            }

            ShowOnBody(character);
        }

        private void ForgetHandles(CharacterSession session)
        {
            ForgetHandles(_world.FindCharacter(session.Character));
        }

        private void ForgetHandles(CharacterInventory items)
        {
            foreach (var container in new[] { items.Equipment, items.Backpack, items.Stash?.Items })
            {
                for (var slot = 0; container != null && slot < container.SlotCount; slot++)
                {
                    if (!container[slot].IsEmpty && _handles.Remove(container[slot].Id, out var handle))
                    {
                        _items.Remove(handle);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ the end

        public bool Stop()
        {
            if (_link == null || _link.State == SaveState.Starting || _link.State == SaveState.Failed)
            {
                return true;
            }

            _stopping = true;
            foreach (var client in new List<JoinAttempt>(_joins.Values))
            {
                _sessions.ClientGone(client);
            }

            _joins.Clear();
            TickSaving();
            _link.Hurry();
            return _link.IsStored && _sessions.All.Count == 0;
        }

        public void End()
        {
            (_api as HttpSaveApi)?.Close();
            _api = null;
            _standings = null;
            if (_runApi != null)
            {
                _runApi.Close();
                if (ReferenceEquals(PlayerServices.RunApi, _runApi))
                {
                    PlayerServices.RunApi = null;
                }

                _runApi = null;
            }
        }

        private void AppendSaves(StringBuilder json)
        {
            if (_link != null)
            {
                json.AppendFormat(CultureInfo.InvariantCulture,
                    ",\"save\":{{\"state\":\"{0}\",\"entries\":{1},\"stored\":{2},\"batches\":{3},\"repeats\":{4},\"sessions\":{5},\"skippedStates\":{6}}}",
                    Saving, _link.LastSeq, _link.StoredSeq, _link.Batches, _link.Repeats, _sessions.All.Count, _link.SkippedStates);
            }
        }
    }
}
