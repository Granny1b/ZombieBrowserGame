using System;
using System.Collections.Generic;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Inventory.Server;

namespace Game.Persistence
{
    public enum SaveState
    {
        /// <summary>The run is not registered yet. Nobody can join.</summary>
        Starting,

        Ready,

        /// <summary>The API has not answered for a while. The game goes on, but nobody can join.</summary>
        Stalled,

        /// <summary>This run can never save again. The server has to start anew.</summary>
        Failed,
    }

    /// <summary>
    /// One run of a game server as the API sees it (ADR 010 P4 to P6, ADR 011 S3): registers it, numbers everything that
    /// happens, sends it in order until it is stored, and redeems join tickets. It is the item world's journal. Call
    /// <see cref="Tick"/> often; not thread-safe.
    /// </summary>
    public sealed class SaveLink : IItemJournal
    {
        public const double BatchSeconds = 1d;
        public const double SilenceSeconds = 10d; // the contract asks for a sign of life every 15 s
        public const double StalledSeconds = 30d;
        private const double LateSeconds = 3d;

        /// <summary>
        /// Entries in one batch while people play. A batch is built on the game's own thread, and the 2000 that the API takes
        /// cost 28 ms there (ADR 043): one long tick for everybody whenever the API came back.
        /// </summary>
        public const int BatchEntries = 250;

        private const double LongestPause = 10d;

        private sealed class PendingRedeem
        {
            public RedeemTicketRequest Request;
            public Action<ApiAnswer<RedeemTicketResponse>> Answer;
            public Func<bool> IsWanted;
        }

        private readonly ISaveApi _api;
        private readonly Queue<List<JournalEntryDto>> _groups = new Queue<List<JournalEntryDto>>();
        private readonly Queue<PendingRedeem> _redeems = new Queue<PendingRedeem>();
        private List<JournalEntryDto> _newest; // the last group, for "died"
        private StartRunRequest _start;
        private string _runId;
        private string[] _reasons;
        private string[] _kinds = Array.Empty<string>();
        private double _now;
        private double _lastGood;
        private double _oldestWaiting = -1d;
        private bool _urgent;
        private bool _isBehind; // more was waiting than went into the last batch: the next one follows at once
        private bool _isStopping;

        private int _batchGroups; // operations in the batch that is sent again and again until there is an answer
        private bool _journalBusy;
        private int _journalFailures;
        private double _journalNotBefore;

        private bool _redeeming; // the first in the queue has its number
        private bool _redeemBusy;
        private int _redeemFailures;
        private double _redeemNotBefore;

        public SaveLink(ISaveApi api) => _api = api ?? throw new ArgumentNullException(nameof(api));

        /// <summary>The world this is the journal of. Set it before anything happens there.</summary>
        public InventoryWorld World { get; set; }

        public SaveState State { get; private set; } = SaveState.Starting;

        /// <summary>
        /// The API stores what happens at this moment. Stricter than <see cref="SaveState.Ready"/>, which lasts half a minute
        /// longer so that a short pause of the API disturbs nobody: who ends the server on purpose asks this (ADR 045 D6).
        /// </summary>
        public bool IsStoring => State == SaveState.Ready && _journalFailures == 0 && _now - _lastGood < SilenceSeconds + LateSeconds &&
                                 (_oldestWaiting < 0d || _now - _oldestWaiting < BatchSeconds + LateSeconds);

        /// <summary>The run's id at the API; null before it has started.</summary>
        public string RunId => _runId;

        /// <summary>
        /// Whether the API accepts this reason beyond the first ones (ADR 021 T6): only what it listed in its last answer, when
        /// the run started or a batch was stored. An older API lists nothing, so this stops using a reason after one batch. One from
        /// before the parts on weapons (ADR 034) refuses the entries themselves: a run does not start with it.
        /// </summary>
        public bool Knows(string reason) => _reasons != null && Array.IndexOf(_reasons, reason) >= 0;

        /// <summary>
        /// Whether the API accepts journal entries of this kind beyond the first ones (<see cref="JournalKinds"/>): only what it
        /// listed in its last answer. Ask before every entry of such a kind: one the API does not know refuses the whole batch.
        /// </summary>
        public bool KnowsKind(string kind) => Array.IndexOf(_kinds, kind) >= 0;

        /// <summary>Why it <see cref="SaveState.Failed"/>, for the log.</summary>
        public string Failure { get; private set; } = string.Empty;

        /// <summary>Number of the last entry that was made.</summary>
        public long LastSeq { get; private set; }

        /// <summary>Number of the last entry the API has.</summary>
        public long StoredSeq { get; private set; }

        /// <summary>The API has everything.</summary>
        public bool IsStored => _groups.Count == 0;

        /// <summary>
        /// A ticket is being redeemed: until its answer no character may leave (ADR 011 S5). False for a moment between two of
        /// them, so a long queue keeps nobody here.
        /// </summary>
        public bool IsRedeeming => _redeeming;

        public long Batches { get; private set; }

        public long Repeats { get; private set; }

        public int SkippedStates { get; private set; }

        /// <summary>What an operator should know; no tokens, tickets or names.</summary>
        public event Action<string> Log;

        /// <summary>Registers the run; repeated until it works.</summary>
        /// <param name="contentVersion">The published numbers this server plays with; 0 = those of its build.</param>
        public void Begin(string serverId, string mapId, string build, double now, long contentVersion = 0)
        {
            _start = new StartRunRequest
            {
                serverId = serverId, mapId = mapId, build = build ?? string.Empty, contentVersion = contentVersion,
            };
            _now = _lastGood = now;
        }

        // ------------------------------------------------------------------ what happened

        public void Append(IReadOnlyList<ItemChange> changes)
        {
            var group = new List<JournalEntryDto>(changes.Count + 1);
            for (var i = 0; i < changes.Count; i++)
            {
                if (JournalEntries.Of(changes[i], World) is { } entry)
                {
                    group.Add(entry);
                }
            }

            Add(group);
        }

        /// <summary>
        /// A checkpoint. One with numbers that are none is left out: they cannot be written as JSON. With
        /// <paramref name="needs"/> it says <see cref="CharacterStateDto.hasNeeds"/>; without, the API keeps what it has
        /// (ADR 023 S8).
        /// </summary>
        public void Checkpoint(Guid character, float x, float y, float z, float yaw, int healthCentiHp, CharacterNeeds? needs = null)
        {
            if (healthCentiHp > 0 && IsNumber(x) && IsNumber(y) && IsNumber(z) && IsNumber(yaw))
            {
                var state = new CharacterStateDto { x = x, y = y, z = z, yaw = yaw, healthCentiHp = healthCentiHp };
                if (needs is { } known)
                {
                    state.hasNeeds = true;
                    state.food = known.Food;
                    state.water = known.Water;
                    state.bleeding = known.Bleeding;
                }

                Add(new List<JournalEntryDto> { JournalEntries.State(character, state) });
            }
            else
            {
                SkippedStates++;
            }
        }

        /// <summary>
        /// Call it right after its items went to the body: with <paramref name="itemsFell"/> it belongs to that operation,
        /// without (it carried nothing) there was none.
        /// </summary>
        public void Died(Guid character, bool itemsFell)
        {
            if (itemsFell && _newest != null)
            {
                _newest.Add(JournalEntries.Died(character)); // made a moment ago, so no batch has it yet
                LastSeq++;
            }
            else
            {
                Add(new List<JournalEntryDto> { JournalEntries.Died(character) });
            }

            _urgent = true;
        }

        /// <summary>
        /// A mission went on or ended (ADR 039). False, and nothing is sent, when the API does not take such entries.
        /// </summary>
        /// <param name="withItems">It belongs to the items that changed a moment ago, as in <see cref="Died"/>.</param>
        public bool Mission(Guid character, MissionProgressDto progress, bool withItems)
        {
            if (State == SaveState.Failed || !KnowsKind(JournalKinds.Mission))
            {
                return false;
            }

            var entry = JournalEntries.Mission(character, progress);
            if (withItems && _newest != null)
            {
                _newest.Add(entry);
                LastSeq++;
            }
            else
            {
                Add(new List<JournalEntryDto> { entry });
            }

            return true;
        }

        /// <summary>The last entry about this character until it joins again.</summary>
        public void Left(Guid character)
        {
            if (IsRedeeming)
            {
                throw new InvalidOperationException("Nobody may leave while a ticket waits for its answer.");
            }

            Add(new List<JournalEntryDto> { JournalEntries.Left(character) });
            _urgent = true;
        }

        private void Add(List<JournalEntryDto> group)
        {
            if (group.Count == 0 || State == SaveState.Failed)
            {
                _newest = null;
                return;
            }

            _groups.Enqueue(group);
            _newest = group;
            LastSeq += group.Count;
            if (_oldestWaiting < 0d)
            {
                _oldestWaiting = _now;
            }
        }

        private static bool IsNumber(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        // ------------------------------------------------------------------ joining

        /// <summary>
        /// Redeems a ticket, one at a time and in order. Repeated until there is an answer, however long it takes: the API
        /// may have let the character in already, and then this run has to know (ADR 010 P5). Answers with a value, or with
        /// the code of the refusal; not at all when <paramref name="isWanted"/> says no before it was its turn.
        /// </summary>
        public void Redeem(string ticket, Guid requestId, Action<ApiAnswer<RedeemTicketResponse>> answer, Func<bool> isWanted = null)
        {
            if (State == SaveState.Failed)
            {
                answer(new ApiAnswer<RedeemTicketResponse>(0, null, ApiErrorCodes.RunEnded));
                return;
            }

            _redeems.Enqueue(new PendingRedeem
            {
                Request = new RedeemTicketRequest { ticket = ticket, requestId = JournalEntries.IdOf(requestId) },
                Answer = answer,
                IsWanted = isWanted,
            });
        }

        // ------------------------------------------------------------------ sending

        /// <summary>Sends what is due. <paramref name="now"/> in seconds, never going back.</summary>
        public void Tick(double now)
        {
            _now = now;
            if (State == SaveState.Failed || _start == null)
            {
                return;
            }

            if (_runId == null)
            {
                if (!_journalBusy && now >= _journalNotBefore)
                {
                    _journalBusy = true;
                    _api.StartRun(_start, OnRunStarted);
                }

                return;
            }

            if (State == SaveState.Ready && now - _lastGood > StalledSeconds)
            {
                State = SaveState.Stalled;
                Log?.Invoke($"no good answer from the API for {StalledSeconds:0} s; the game goes on, nobody can join");
            }

            while (!_redeeming && _redeems.Count > 0)
            {
                if (_redeems.Peek().IsWanted?.Invoke() == false)
                {
                    _redeems.Dequeue();
                    continue;
                }

                // Who left before now must be stored before this is asked; who is here now stays until it is answered. So
                // what happens from here on does not matter, and a busy server need not catch up with itself first.
                _redeems.Peek().Request.journalSeq = LastSeq;
                _redeeming = true;
            }

            if (!_journalBusy && now >= _journalNotBefore && IsDue(now))
            {
                SendBatch();
            }

            if (_redeeming && !_redeemBusy && now >= _redeemNotBefore &&
                StoredSeq >= _redeems.Peek().Request.journalSeq)
            {
                _redeemBusy = true;
                _api.Redeem(_runId, _redeems.Peek().Request, OnRedeemed);
            }
        }

        /// <summary>The server stops: send everything without waiting for more, and in few large batches, because nobody plays.</summary>
        public void Hurry()
        {
            _urgent = _isStopping = true;
            _journalNotBefore = Math.Min(_journalNotBefore, _now + 1d);
            _redeemNotBefore = Math.Min(_redeemNotBefore, _now + 1d); // nobody may leave while one is open
        }

        private bool IsDue(double now) =>
            _groups.Count > 0
                ? _urgent || _isBehind || _batchGroups > 0 || _redeeming || now - _oldestWaiting >= BatchSeconds
                : now - _lastGood >= SilenceSeconds;

        private void SendBatch()
        {
            if (_batchGroups > 0)
            {
                Repeats++;
            }

            // The same batch again until there is an answer, else as many whole operations as fit.
            var most = _isStopping ? GameServerRules.MaxJournalEntries : BatchEntries;
            var entries = new List<JournalEntryDto>();
            var groups = 0;
            foreach (var group in _groups)
            {
                if (_batchGroups > 0
                        ? groups == _batchGroups
                        : groups > 0 && entries.Count + group.Count > most)
                {
                    break;
                }

                entries.AddRange(group);
                groups++;
            }

            _batchGroups = groups;
            _isBehind = groups < _groups.Count;
            if (!_isBehind)
            {
                _urgent = false;
            }

            _newest = null; // closed: nothing may be added to an operation that was sent
            _journalBusy = true;
            Batches++;
            _api.SendJournal(_runId, new JournalRequest { firstSeq = StoredSeq + 1, entries = entries.ToArray() }, OnStored);
        }

        private void OnRunStarted(ApiAnswer<StartRunResponse> answer)
        {
            _journalBusy = false;
            if (answer.Ok && !string.IsNullOrEmpty(answer.Value.runId))
            {
                _runId = answer.Value.runId;
                _reasons = answer.Value.reasons ?? Array.Empty<string>();
                _kinds = answer.Value.kinds ?? Array.Empty<string>();
                if (!Knows(ItemReasons.Fit) && !Knows(ItemReasons.Unfit))
                {
                    // Every item entry has the field "attachments", and an older API refuses fields it does not know: the first
                    // batch would end the run in the middle of the game. Better before anybody joins.
                    Fail("this API is from before the parts on weapons (ADR 034) and would refuse every item change; update the API first");
                    return;
                }

                _journalFailures = 0;
                _lastGood = _now;
                State = SaveState.Ready;
                Log?.Invoke($"run {_runId} started");
                return;
            }

            var pause = PauseAfter(++_journalFailures);
            _journalNotBefore = _now + pause;
            Log?.Invoke($"the API did not start a run (status {answer.Status} {answer.Code}); again in {pause:0} s");
        }

        private void OnStored(ApiAnswer<JournalResponse> answer)
        {
            _journalBusy = false;
            if (State == SaveState.Failed)
            {
                return;
            }

            var code = answer.Value != null && !string.IsNullOrEmpty(answer.Value.code) ? answer.Value.code : answer.Code;
            if (answer.Value != null && (answer.Ok || code == ApiErrorCodes.JournalOrder))
            {
                if (!Confirm(answer.Value.lastSeq))
                {
                    Fail($"the API has entry {answer.Value.lastSeq}, but this run had {StoredSeq} of {LastSeq} stored");
                    return;
                }

                SkippedStates += answer.Value.skippedStates;

                // Every answer says again what the API takes (ADR 021 T6): one that was rolled back says less, an older one
                // nothing. What is already waiting cannot be taken back, which is why a rollback stops the game servers first.
                var reasons = answer.Value.reasons ?? Array.Empty<string>();
                if (_reasons != null && _reasons.Length > reasons.Length)
                {
                    Log?.Invoke($"the API takes fewer kinds of item change now ({string.Join(",", reasons)})");
                }

                _reasons = reasons;
                _kinds = answer.Value.kinds ?? Array.Empty<string>();
                _batchGroups = 0;
                _journalFailures = 0;
                _journalNotBefore = 0d;
                _lastGood = _now;
                _oldestWaiting = _groups.Count > 0 ? _now : -1d;
                if (State == SaveState.Stalled)
                {
                    State = SaveState.Ready;
                    Log?.Invoke("the API answers again");
                }

                return;
            }

            // A refused batch is refused again every time, and going on without it would save something that never was.
            if (answer.Status == 400 || answer.Status == 404 || answer.Status == 409 || answer.Status == 413)
            {
                Fail($"status {answer.Status} {code}: {answer.Value?.error}");
                return;
            }

            _journalNotBefore = _now + PauseAfter(++_journalFailures);
            if (_journalFailures == 1)
            {
                Log?.Invoke($"a batch was not stored (status {answer.Status} {code}); trying again");
            }
        }

        /// <summary>Lets go of what is stored. False when that is not the end of an operation of ours.</summary>
        private bool Confirm(long lastSeq)
        {
            while (StoredSeq < lastSeq && _groups.Count > 0)
            {
                StoredSeq += _groups.Dequeue().Count;
            }

            return StoredSeq == lastSeq;
        }

        private void OnRedeemed(ApiAnswer<RedeemTicketResponse> answer)
        {
            _redeemBusy = false;
            if (State == SaveState.Failed)
            {
                return;
            }

            switch (answer.Code)
            {
                case ApiErrorCodes.RunEnded:
                    Fail("the run has ended");
                    return;
                case ApiErrorCodes.TicketRefused:
                case ApiErrorCodes.InWorld:
                case ApiErrorCodes.Banned:
                case ApiErrorCodes.InvalidRequest:
                    break;
                default:
                    if (answer.Ok)
                    {
                        break;
                    }

                    _redeemNotBefore = _now + PauseAfter(++_redeemFailures);
                    return;
            }

            _redeemFailures = 0;
            _redeemNotBefore = 0d;
            try
            {
                _redeems.Peek().Answer(answer);
            }
            finally
            {
                _redeems.Dequeue();
                _redeeming = false; // after the answer: the session must be known before anybody may leave
            }
        }

        /// <summary>Gives up saving: something happened that cannot be told in the journal. Nothing more is sent.</summary>
        public void Fail(string why)
        {
            if (State == SaveState.Failed)
            {
                return;
            }

            State = SaveState.Failed;
            Failure = why;
            Log?.Invoke($"SAVING STOPPED, this server has to start again: {why}");
            while (_redeems.Count > 0)
            {
                _redeems.Dequeue().Answer(new ApiAnswer<RedeemTicketResponse>(0, null, ApiErrorCodes.RunEnded));
            }
        }

        private static double PauseAfter(int failures) => Math.Min(LongestPause, Math.Pow(2d, Math.Min(failures - 1, 10)));
    }
}
