using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Chat;

namespace Game.Net.FishNet.Chat
{
    /// <summary>
    /// Client -> server: "I write this here" (ADR 016 C9). The bytes are the library-free <see cref="ChatCodec"/>. Null after
    /// reading something else.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct ChatSendBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once.</summary>
        public ChatMessage Message;
    }

    /// <summary>Server -> client, reliable and ordered: a line somebody wrote, or an answer to this writer.</summary>
    [UseGlobalCustomSerializer]
    public struct ChatLineBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once. Null after reading corrupt data.</summary>
        public ChatMessage Message;
    }

    internal static class ChatSerializers
    {
        private static readonly byte[] Bytes = new byte[ChatCodec.MaxMessageBytes];

        // One per direction: a host reads both.
        private static readonly ChatMessage ReceivedSend = new ChatMessage();
        private static readonly ChatMessage ReceivedLine = new ChatMessage();

        public static void WriteChatSendBroadcast(this Writer writer, ChatSendBroadcast value) =>
            writer.WriteUInt8Array(Bytes, 0, ChatCodec.WriteSend(value.Message, Bytes));

        public static ChatSendBroadcast ReadChatSendBroadcast(this Reader reader)
        {
            var bytes = ChatCodec.ReadSend(reader.GetBuffer(), reader.Position, reader.Remaining, ReceivedSend);
            Pass(reader, bytes);
            return new ChatSendBroadcast { Message = bytes > 0 ? ReceivedSend : null };
        }

        /// <summary>FishNet goes on reading where we stop. After something unreadable that is nowhere.</summary>
        private static void Pass(Reader reader, int bytes)
        {
            if (bytes > 0)
            {
                reader.Skip(bytes);
            }
            else
            {
                reader.Clear();
            }
        }

        public static void WriteChatLineBroadcast(this Writer writer, ChatLineBroadcast value) =>
            writer.WriteUInt8Array(Bytes, 0, ChatCodec.WriteLine(value.Message, Bytes));

        public static ChatLineBroadcast ReadChatLineBroadcast(this Reader reader)
        {
            var bytes = ChatCodec.ReadLine(reader.GetBuffer(), reader.Position, reader.Remaining, ReceivedLine);
            Pass(reader, bytes);
            return new ChatLineBroadcast { Message = bytes > 0 ? ReceivedLine : null };
        }
    }
}
