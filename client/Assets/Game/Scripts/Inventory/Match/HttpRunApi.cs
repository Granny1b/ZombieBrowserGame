using System;
using System.Collections.Generic;
using Game.Contracts.Api;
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
            where T : class
        {
            if (TryRoute(ref route, answer))
            {
                _http.Get(route, _token, (status, text) => Answer(answer, status, text));
            }
        }

        public void Post<T>(string route, object body, Action<int, T, string> answer)
            where T : class
        {
            if (TryRoute(ref route, answer))
            {
                _http.Post(route, _token, body, (status, text) => Answer(answer, status, text));
            }
        }

        private bool TryRoute<T>(ref string route, Action<int, T, string> answer)
            where T : class
        {
            var run = _runId();
            if (run == null)
            {
                _tooEarly.Enqueue(() => Tell(answer, 0, null, string.Empty)); // later, as every answer
                return false;
            }

            route = ApiRoutes.WithId(route, run);
            return true;
        }

        private static void Answer<T>(Action<int, T, string> answer, int status, string text)
            where T : class
        {
            var ok = status >= 200 && status < 300;
            Tell(answer, status, ok ? ApiHttp.Read<T>(text) : null, ok ? string.Empty : ApiHttp.CodeOf(text));
        }

        /// <summary>A feature's mistake must not stop the saving, which runs right after this.</summary>
        private static void Tell<T>(Action<int, T, string> answer, int status, T result, string code)
            where T : class
        {
            try
            {
                answer(status, result, code);
            }
            catch (Exception wrong)
            {
                Debug.LogException(wrong);
            }
        }
    }
}
