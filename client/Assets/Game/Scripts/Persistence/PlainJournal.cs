using System;
using Game.Contracts.Characters;
using Game.Contracts.GameServer;
using Game.Contracts.Items;

namespace Game.Persistence
{
    /// <summary>
    /// A batch as it was before missions (ADR 039). Unity's JSON writes every field of a class, so an ordinary entry would carry
    /// an empty <see cref="JournalEntryDto.mission"/>, and an API from before that field refuses the whole batch for it, which
    /// stops the server. A batch without a mission therefore goes out in this shape. It is also shorter.
    /// </summary>
    [Serializable]
    public sealed class PlainJournalRequest
    {
        public long firstSeq;
        public PlainJournalEntry[] entries;

        /// <summary>What to send: the batch itself when a mission is in it, which only happens when the API knows them.</summary>
        public static object Of(JournalRequest request)
        {
            var entries = new PlainJournalEntry[request.entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = request.entries[i];
                if (entry.mission != null)
                {
                    return request;
                }

                entries[i] = new PlainJournalEntry { kind = entry.kind, item = entry.item, characterId = entry.characterId, state = entry.state };
            }

            return new PlainJournalRequest { firstSeq = request.firstSeq, entries = entries };
        }
    }

    /// <summary><see cref="JournalEntryDto"/> without the mission.</summary>
    [Serializable]
    public sealed class PlainJournalEntry
    {
        public string kind;
        public ItemChangeDto item;
        public string characterId;
        public CharacterStateDto state;
    }
}
