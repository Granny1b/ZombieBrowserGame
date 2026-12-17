using System.Text;

namespace Game.Chat
{
    /// <summary>
    /// The byte layout of the chat messages (ADR 016 C9). Reading returns how many bytes the message took, 0 when they are
    /// no message; it never reads past the end and never throws. Broken UTF-8 becomes U+FFFD, which
    /// <see cref="ChatText.Clean"/> drops. A channel this build does not know is read like any other.
    /// </summary>
    public static class ChatCodec
    {
        /// <summary>The largest message in either direction.</summary>
        public const int MaxMessageBytes = 1 + 2 + 2 + ChatRules.MaxBytes;

        private const int NoticeBit = 0x80;

        /// <summary>Client -> server. The text must be clean.</summary>
        public static int WriteSend(ChatMessage message, byte[] into)
        {
            into[0] = (byte)message.Channel;
            return WriteText(message, into, 1);
        }

        public static int ReadSend(byte[] from, int offset, int count, ChatMessage message)
        {
            Forget(message);
            if (count < 1)
            {
                return 0;
            }

            message.Channel = (ChatChannel)from[offset];
            return ReadText(from, offset, count, 1, message);
        }

        /// <summary>Server -> client: a line or, with <see cref="ChatMessage.Notice"/> set, an answer.</summary>
        public static int WriteLine(ChatMessage message, byte[] into)
        {
            if (message.Notice != ChatNotice.None)
            {
                into[0] = (byte)(NoticeBit | (byte)message.Notice);
                return 1;
            }

            into[0] = (byte)message.Channel;
            into[1] = (byte)message.Writer;
            into[2] = (byte)(message.Writer >> 8);
            return WriteText(message, into, 3);
        }

        public static int ReadLine(byte[] from, int offset, int count, ChatMessage message)
        {
            Forget(message);
            if (count < 1)
            {
                return 0;
            }

            var first = from[offset];
            if ((first & NoticeBit) != 0)
            {
                message.Notice = (ChatNotice)(first & ~NoticeBit);
                return message.Notice != ChatNotice.None ? 1 : 0;
            }

            if (count < 3)
            {
                return 0;
            }

            message.Channel = (ChatChannel)first;
            message.Writer = from[offset + 1] | from[offset + 2] << 8;
            return ReadText(from, offset, count, 3, message);
        }

        private static void Forget(ChatMessage message)
        {
            message.Channel = ChatChannel.All;
            message.Notice = ChatNotice.None;
            message.Writer = -1;
            message.Length = 0;
        }

        private static int WriteText(ChatMessage message, byte[] into, int at)
        {
            var bytes = Encoding.UTF8.GetByteCount(message.Text, 0, message.Length);
            if (bytes < 0x80)
            {
                into[at++] = (byte)bytes;
            }
            else
            {
                into[at++] = (byte)(0x80 | bytes & 0x7F);
                into[at++] = (byte)(bytes >> 7);
            }

            return at + Encoding.UTF8.GetBytes(message.Text, 0, message.Length, into, at);
        }

        private static int ReadText(byte[] from, int offset, int count, int at, ChatMessage message)
        {
            if (at >= count)
            {
                return 0;
            }

            int bytes = from[offset + at++];
            if ((bytes & 0x80) != 0)
            {
                if (at >= count)
                {
                    return 0;
                }

                bytes = bytes & 0x7F | from[offset + at++] << 7;
            }

            if (bytes > ChatRules.MaxBytes || bytes > count - at)
            {
                return 0;
            }

            // Never more characters than bytes, so the buffer always has room.
            message.Length = Encoding.UTF8.GetChars(from, offset + at, bytes, message.Text, 0);
            return at + bytes;
        }
    }
}
