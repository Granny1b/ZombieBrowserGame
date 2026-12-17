using UnityEngine;

namespace Game.Chat.UI
{
    /// <summary>What the chat says on the screen.</summary>
    public static class ChatTexts
    {
        public const string Help = "Enter sends    Tab changes who reads it    Esc closes";

        public static readonly Color Own = new Color(1f, 0.85f, 0.3f); // like the own lines in the kill feed

        public static string ChannelName(ChatChannel channel)
        {
            switch (channel)
            {
                case ChatChannel.Near: return "Near";
                case ChatChannel.Party: return "Party";
                default: return "All";
            }
        }

        public static Color ChannelColour(ChatChannel channel)
        {
            switch (channel)
            {
                case ChatChannel.Near: return new Color(0.6f, 0.9f, 0.55f);
                case ChatChannel.Party: return new Color(0.5f, 0.8f, 1f);
                default: return new Color(0.95f, 0.9f, 0.75f);
            }
        }

        /// <summary>Who wrote it. The channel is there as a word too: not everybody can tell the colours apart.</summary>
        public static string From(in ChatEntry entry, int localClientId)
        {
            var name = entry.Writer >= 0 && entry.Writer == localClientId ? "You"
                : string.IsNullOrEmpty(entry.Name) ? "Player " + entry.Writer : entry.Name;
            return entry.Channel == ChatChannel.All ? name + ":" : $"[{ChannelName(entry.Channel)}] {name}:";
        }

        public static string Of(ChatNotice notice)
        {
            switch (notice)
            {
                case ChatNotice.TooFast: return "You are writing too fast. Wait a moment.";
                case ChatNotice.Muted: return "You are muted and cannot write.";
                case ChatNotice.NoParty: return "You are not in a party.";
                case ChatNotice.NoBody: return "You must be alive to talk to those near you.";
                default: return "That could not be sent.";
            }
        }
    }
}
