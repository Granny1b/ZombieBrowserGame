using System;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using Game.Core;
using Game.Persistence;

namespace Game.Inventory.Match
{
    /// <summary>The game server's calls over HTTP (ADR 010 P4 to P6).</summary>
    internal sealed class HttpSaveApi : ISaveApi
    {
        private readonly ApiHttp _http;
        private readonly string _token;

        public HttpSaveApi(SaveOptions options)
        {
            _http = new ApiHttp(options.ApiUrl);
            _token = options.Token;
        }

        public void Tick() => _http.Tick();

        public void Close() => _http.Close();

        public void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer) =>
            Post(ApiRoutes.GameServerRuns, request, answer);

        public void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer) =>
            Post(ApiRoutes.WithId(ApiRoutes.GameServerJournal, runId), PlainJournalRequest.Of(request), answer, valueWhenRefused: true);

        public void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer) =>
            Post(ApiRoutes.WithId(ApiRoutes.GameServerJoins, runId), request, answer);

        private void Post<T>(string route, object body, Action<ApiAnswer<T>> answer, bool valueWhenRefused = false)
            where T : class =>
            _http.Post(route, _token, body, (status, text) =>
            {
                var ok = status >= 200 && status < 300;
                answer(new ApiAnswer<T>(status, ok || valueWhenRefused ? ApiHttp.Read<T>(text) : null,
                    ok ? string.Empty : ApiHttp.CodeOf(text)));
            });
    }
}
