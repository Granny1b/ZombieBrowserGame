using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FishNet.Managing.Client;
using FishNet.Transporting;
using Game.Chat;
using UnityEngine;

namespace Game.Net.FishNet.Chat
{
    /// <summary>
    /// A test client that writes (<c>-bot -botChat S</c>: a line every S seconds, the channels in turn; <c>-bot -botChat flood</c>:
    /// without any limit, to see that the server cuts it off). Its log has counts, like the server's.
    /// </summary>
    internal sealed class ChatBot : MonoBehaviour
    {
        private const int FloodPerFrame = 10;
        private const double SecondsPerReport = 10d;

        private readonly int[] _received = new int[ChatRules.Channels];
        private readonly SortedDictionary<int, (int Lines, double Last)> _writers = new SortedDictionary<int, (int, double)>();
        private readonly ChatMessage _line = new ChatMessage();
        private ClientManager _client;
        private double _interval; // 0 = flood
        private double _next;
        private double _nextReport;
        private int _sent;
        private int _answers;

        /// <summary>False = this is no such bot.</summary>
        public static bool TryParse(string[] args, out double seconds)
        {
            seconds = -1d;
            if (Array.IndexOf(args, "-bot") < 0)
            {
                return false;
            }

            var i = Array.IndexOf(args, "-botChat");
            var value = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            if (value == "flood")
            {
                seconds = 0d;
            }
            else if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || !(seconds >= 0.05d))
            {
                return false;
            }

            return true;
        }

        public void Begin(ClientManager client, double seconds)
        {
            _client = client;
            _interval = seconds;
            _client.RegisterBroadcast<ChatLineBroadcast>(OnLine);
        }

        private void OnDestroy()
        {
            if (_client != null)
            {
                _client.UnregisterBroadcast<ChatLineBroadcast>(OnLine);
            }
        }

        private void OnLine(ChatLineBroadcast message, Channel channel)
        {
            if (message.Message == null || message.Message.Notice != ChatNotice.None)
            {
                _answers++;
            }
            else
            {
                _received[(int)message.Message.Channel]++;
                _writers.TryGetValue(message.Message.Writer, out var writer);
                _writers[message.Message.Writer] = (writer.Lines + 1, Time.realtimeSinceStartupAsDouble);
            }
        }

        private void Update()
        {
            var now = Time.realtimeSinceStartupAsDouble;
            if (now >= _nextReport)
            {
                _nextReport = now + SecondsPerReport;
                Debug.Log($"[ChatBot] sent {_sent} | received all {_received[0]}, near {_received[1]}, party {_received[2]}, answers {_answers}" +
                          string.Concat(_writers.Select(w => FormattableString.Invariant($" | from {w.Key}: {w.Value.Lines}, {now - w.Value.Last:0.0} s ago"))));
            }

            if (_interval > 0d)
            {
                if (now >= _next && Say())
                {
                    _next = now + _interval;
                }

                return;
            }

            for (var i = 0; i < FloodPerFrame && Say(); i++)
            {
            }
        }

        // Past the client's own limit on purpose.
        private bool Say()
        {
            _line.Channel = (ChatChannel)(_sent % ChatRules.Channels);
            _line.SetText("Hallå, här är rad " + _sent);
            if (ClientChat.Local.Link == null || !ClientChat.Local.Link.Send(_line))
            {
                return false;
            }

            _sent++;
            return true;
        }
    }
}
