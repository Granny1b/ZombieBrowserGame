using System;
using System.Collections.Generic;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The features' calls to the API over HTTP. Nothing here touches the save journal: a call that fails is only a status.
    /// </summary>
    internal sealed class HttpRunApi : IRunApi
    {
        private readonly ApiHttp _http;
        private readonly string _token;
        private readonly Func<string> _runId;
        private readonly Queue<Action> _tooEarly = new Queue<Action>();

        /// <param name="runId">Null before the run has started.</param>
        public HttpRunApi(SaveOptions options, Func<string> runId)
        {
            _http = new ApiHttp(options.ApiUrl);
            _token = options.Token;
            _runId = runId;
        }

        public void Tick()
        {
            for (var waiting = _tooEarly.Count; waiting > 0; waiting--)
            {
                _tooEarly.Dequeue()();
            }

            _http.Tick();
        }

        public void Close() => _http.Close();

        public void Get<T>(string route, Action<int, T, string> answer)
            where T : class => Send<T>(false, route, null, a => answer(a.Status, a.Value, a.Code));

        public void Post<T>(string route, object body, Action<int, T, string> answer)
            where T : class => Send<T>(true, route, body, a => answer(a.Status, a.Value, a.Code));

        public void Ask<T>(string route, object body, Action<RunAnswer<T>> answer)
            where T : class => Send(body != null, route, body, answer);

        private void Send<T>(bool isPost, string route, object body, Action<RunAnswer<T>> answer)
            where T : class
        {
            var run = _runId();
            if (run == null)
            {
                _tooEarly.Enqueue(() => Tell(answer, new RunAnswer<T>(0, null))); // later, as every answer
                return;
            }

            route = ApiRoutes.WithId(route, run);
            var token = BearerFor(route, _token);
            Action<int, string> take = (status, text) => Tell(answer, Read<T>(status, text));
            if (isPost)
            {
                _http.Post(route, token, body, take);
            }
            else
            {
                _http.Get(route, token, take);
            }
        }

        /// <summary>The published numbers are open to everybody: such a question does not carry the token around.</summary>
        internal static string BearerFor(string route, string token) =>
            route.StartsWith(ApiRoutes.GameServerPrefix + "/", StringComparison.Ordinal) ? token : string.Empty;

        /// <summary>The content routes have errors of their own kind; the sentence has the same name in them.</summary>
        internal static RunAnswer<T> Read<T>(int status, string text)
            where T : class
        {
            if (status >= 200 && status < 300)
            {
                return new RunAnswer<T>(status, ApiHttp.Read<T>(text));
            }

            var error = ApiHttp.Read<ApiErrorResponse>(text);
            return new RunAnswer<T>(status, null, error?.code, error?.error);
        }

        /// <summary>A feature's mistake must not stop the saving, which runs right after this.</summary>
        private static void Tell<T>(Action<RunAnswer<T>> answer, RunAnswer<T> what)
            where T : class
        {
            try
            {
                answer(what);
            }
            catch (Exception wrong)
            {
                Debug.LogException(wrong);
            }
        }
    }
}
