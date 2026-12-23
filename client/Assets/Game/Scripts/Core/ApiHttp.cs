using System;
using System.Collections.Generic;
using System.Text;
using Game.Contracts.Common;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using UnityEngine.Networking;
#else
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
#endif

namespace Game.Core
{
    /// <summary>Calls that answer once, later, on the main thread; status 0 = no answer.</summary>
    public interface IApiHttp
    {
        void Get(string route, string bearer, Action<int, string> answer);

        /// <param name="seconds">How long it may take, the body included: only something large needs more than usual.</param>
        void Post(string route, string bearer, object body, Action<int, string> answer, float seconds = ApiHttp.TimeoutSeconds);
    }

    /// <summary>
    /// JSON calls to the API, from a browser, a desktop client or a game server. Every call answers once, from
    /// <see cref="Tick"/>: status 0 means that there was no answer. Nothing of a call is ever logged: there are passwords and
    /// tokens in them.
    /// </summary>
    public sealed class ApiHttp : IApiHttp
    {
        public const float TimeoutSeconds = 10f;

        private readonly string _origin;
        private bool _closed;

        /// <param name="origin">Scheme, host and port; the routes start with <c>/api</c>.</param>
        public ApiHttp(string origin) => _origin = origin.TrimEnd('/');

        public void Get(string route, string bearer, Action<int, string> answer) => Send("GET", route, bearer, null, answer, TimeoutSeconds);

        public void Post(string route, string bearer, object body, Action<int, string> answer, float seconds = TimeoutSeconds) =>
            Send("POST", route, bearer, body != null ? JsonUtility.ToJson(body) : null, answer, seconds);

        /// <summary>The body of an answer; null when it is none of ours (a proxy's error page, or nothing).</summary>
        public static T Read<T>(string body)
            where T : class
        {
            if (string.IsNullOrEmpty(body) || body[0] != '{')
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<T>(body);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>The code of an error answer, or empty.</summary>
        public static string CodeOf(string body) => Read<ApiErrorResponse>(body)?.code ?? string.Empty;

        /// <summary>What is still under way is not answered any more.</summary>
        public void Close()
        {
            _closed = true;
            CloseCalls();
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private readonly List<(UnityWebRequest Request, Action<int, string> Answer)> _calls =
            new List<(UnityWebRequest, Action<int, string>)>();

        private void Send(string method, string route, string bearer, string json, Action<int, string> answer, float seconds)
        {
            var request = new UnityWebRequest(_origin + route, method)
            {
                downloadHandler = new DownloadHandlerBuffer(), timeout = Mathf.CeilToInt(seconds), redirectLimit = 0,
            };
            if (json != null)
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                request.SetRequestHeader("Content-Type", "application/json");
            }

            if (!string.IsNullOrEmpty(bearer))
            {
                request.SetRequestHeader("Authorization", "Bearer " + bearer);
            }

            _calls.Add((request, answer));
            request.SendWebRequest();
        }

        public void Tick()
        {
            for (var i = 0; i < _calls.Count && !_closed;)
            {
                var (request, answer) = _calls[i];
                if (!request.isDone)
                {
                    i++;
                    continue;
                }

                _calls.RemoveAt(i);
                var answered = request.result == UnityWebRequest.Result.Success || request.result == UnityWebRequest.Result.ProtocolError;
                var status = answered ? (int)request.responseCode : 0;
                var body = answered ? request.downloadHandler.text : string.Empty;
                request.Dispose();
                answer(status, body);
            }
        }

        private void CloseCalls()
        {
            foreach (var (request, _) in _calls)
            {
                request.Abort();
                request.Dispose();
            }

            _calls.Clear();
        }
#else
        // One for each user of the API: Mono opens only two connections to a host per client, so calls of the features that
        // hang must not hold up the save journal.
        private readonly HttpClient _client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };

        private readonly ConcurrentQueue<(int Status, string Body, Action<int, string> Answer)> _answers =
            new ConcurrentQueue<(int, string, Action<int, string>)>();

        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();

        private void Send(string method, string route, string bearer, string json, Action<int, string> answer, float seconds) =>
            Task.Run(async () =>
            {
                var status = 0;
                var body = string.Empty;
                try
                {
                    using var request = new HttpRequestMessage(new HttpMethod(method), _origin + route);
                    if (json != null)
                    {
                        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    }

                    if (!string.IsNullOrEmpty(bearer))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                    }

                    // The client has one time limit for all its calls, so each call brings its own.
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(seconds));
                    using var response = await _client.SendAsync(request, limit.Token).ConfigureAwait(false);
                    body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    status = (int)response.StatusCode;
                }
                catch (Exception)
                {
                    // No connection, a timeout, or an answer that broke off: all the same to the caller.
                    (status, body) = (0, string.Empty);
                }

                _answers.Enqueue((status, body, answer));
            });

        public void Tick()
        {
            while (!_closed && _answers.TryDequeue(out var done))
            {
                done.Answer(done.Status, done.Body);
            }
        }

        private void CloseCalls() => _cancel.Cancel();
#endif
    }
}
