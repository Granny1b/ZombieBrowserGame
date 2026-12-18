using System;

namespace Game.Net
{
    /// <summary>
    /// Server: calls to the API that are not about saving. One that fails changes nothing for the players, unlike the save
    /// journal. Every call answers once, later, on the main thread; not at all when the server stops first.
    /// </summary>
    public interface IRunApi
    {
        /// <param name="route">One of <c>ApiRoutes</c>; <c>{id}</c> in it becomes this run.</param>
        /// <param name="answer">
        /// The HTTP status (0 = no answer, also before the run has started), the answer of a 2xx or null, and the error code
        /// or empty.
        /// </param>
        void Get<T>(string route, Action<int, T, string> answer)
            where T : class;

        /// <inheritdoc cref="Get{T}"/>
        void Post<T>(string route, object body, Action<int, T, string> answer)
            where T : class;
    }
}
