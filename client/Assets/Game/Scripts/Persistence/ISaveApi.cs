using System;
using Game.Contracts.GameServer;

namespace Game.Persistence
{
    /// <summary>One answer of the API.</summary>
    public readonly struct ApiAnswer<T>
        where T : class
    {
        /// <summary>The HTTP status; 0 = no answer (no connection, or it took too long).</summary>
        public readonly int Status;

        /// <summary>The answer of a 2xx; also of a refused journal batch. Else null.</summary>
        public readonly T Value;

        /// <summary>One of <see cref="Game.Contracts.Common.ApiErrorCodes"/>; empty when there is none.</summary>
        public readonly string Code;

        public ApiAnswer(int status, T value, string code = "")
        {
            Status = status;
            Value = value;
            Code = code ?? string.Empty;
        }

        public bool Ok => Status >= 200 && Status < 300 && Value != null;
    }

    /// <summary>
    /// The three calls of a game server (ADR 010 P4 to P6). Every call answers exactly once, later and on the thread that
    /// ticks the <see cref="SaveLink"/>; a call that takes too long answers with status 0.
    /// </summary>
    public interface ISaveApi
    {
        void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer);

        void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer);

        void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer);
    }
}
