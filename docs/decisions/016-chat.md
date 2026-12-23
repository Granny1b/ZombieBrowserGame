# ADR 016: Chat in the game

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Package** | P2 of `docs/master-plan.md` |
| **Builds on** | ADR 014 (player directory, HUD parts, screens, typing) |

## Context

Players want to write to everybody, to those nearby and to their party. A chat is the first thing in the game that carries free text from one player to another, so most of this decision is about what must not happen: flooding, faked lines, hidden characters, and text that ends up stored somewhere.

## Decisions

**C1. The server decides everything.** A client sends a channel and a text. It never says who it is or who should read it. The server finds the writer by the connection, cleans the text, picks the readers from the player directory at the moment the line arrives, and sends it to them. The writer's own line comes back the same way, so a player sees exactly what the others see.

**C2. Three channels.**

| Channel | Who reads it | The writer must |
|---|---|---|
| All | everybody on the server | be in the game |
| Near | living players within 60 m, through walls | have a living body |
| Party | the party (`PlayerDirectory.AreTogether`) | be in a party |

Dead and not yet spawned players can use All and Party. They neither send nor hear Near. A player who left but whose body still stands gets nothing.

**C3. The party that counts is the one the server knows when the line arrives.** Not the one the writer saw; the chat keeps no list of readers of its own. The directory learns of a changed party, a mute or a ban from the API, normally within about two seconds. While the API is down the last known state counts.

**C4. No hints about others.** The writer is never told how many read a line, nor that nobody is near. Otherwise Near would be a detector for hidden players.

**C5. Text.** At most 120 characters on one line. `ChatText.Clean` works with a list of what is allowed, because nobody can list every character that draws nothing or too much: letters, digits and signs of the Latin, Greek and Cyrillic blocks, accents, common punctuation and currency signs. Everything else is dropped: control and direction characters, zero-width letters, fillers, block graphics, emoji, and the alphabets the web page's font cannot draw. All kinds of spaces and line breaks become one space. A letter keeps at most two accents on top. The client cleans before sending, the server cleans again, and a text over the limit is refused, not cut.

**C6. No rich text, by construction.** The name and the text are two separate labels with rich text off. `<` stays an ordinary character. The text stands to the right of the name on every row, so no text can look like a new line from somebody else.

**C7. Limit.** One line per second, with five in hand. The server allows six, because lines may arrive closer together than they were sent. It counts per account, so a new connection does not refill it. Every attempt costs, also one that is refused for another reason. A refusal is answered at most once per second. Our own client never comes near the limit, so whoever goes on far over it (40 refusals in hand, then two per second) loses the connection.

**C8. Nothing is stored.** Lines are not written to the server log, not to the API and not to the database. The log gets counts at most once a minute, with the next line somebody writes or when the server stops, and the client number of somebody who is cut off. The client keeps the last 50 lines in memory until it connects again. Up to 25 of them are kept for the party, so somebody who writes to everybody all the time does not push them out.

**C9. Wire.** `ChatSendBroadcast`: channel (1 byte), length (1 or 2), UTF-8 text. `ChatLineBroadcast`: the same with the writer's client id (2 bytes) after the channel, or one single byte for an answer to the writer (too fast, muted, no party, no body). Reliable and ordered. There is no work per tick at all: the server acts when a line arrives, and it reuses its buffers.

**C10. Assemblies.** `Game.Chat` (codec, cleaning, limit, the client's copy; no engine), `Game.Chat.Server` (the rules; server builds only), `Game.Chat.UI` (the HUD part), `Game.Net.FishNet.Chat` (the only place that meets FishNet and the player directory).

**C11. Screen.** Enter opens, Enter sends and closes, Escape closes, Tab changes the channel. While it is open the player stands still (`PlayerInputSampler.Typing`) and the mouse is free, else the browser would take the Escape for itself. New lines fade after ten seconds; with the chat open the newest lines that fit stay. A line that was too fast stays in the field and the game says why. Own lines say "You". What the game says (too fast, muted, no party, no body) is amber and has no name in front, which no player can imitate. The dead can open it too; who had chosen Near writes to All until the next life. A name that is too wide is shortened, and a line that does not fit as a whole is left out, so no text ever stands without its name.

**C12. Trying it.** `-bot -botChat S` makes a bot write a line every S seconds, the channels in turn; `-bot -botChat flood` writes without any limit. Its `[ChatBot]` lines and the server's `[Chat]` lines have counts. `-devParty` puts everybody in one party.

## Not in this round

Chat in the lobby, whispering, word filter, storing lines for reports (needs a decision on how long).

**Blocked players** (noted 2026-12-18, after the inspection of `test/master-plan`): a block set in the menu ([ADR 019, API half](019-friends-party-lobby.md) S3) has **no effect in the game yet**. The game server is not told about blocks, so a blocked player's lines still reach the one who blocked them, and no package was given this work. Whether a block should also hide chat lines and refuse trade questions in the game is a question for the owner (master plan, "Inspection 2026-12-18"). If yes, the lead session owns it, as one branch with the contract and the API: the game server learns the blocks with the standing poll, and leaves a reader out when it picks who reads a line (`ChatServer`), in both directions. Done with [ADR 042](042-fair-play.md).

## Consequences

- A change to the wire or the rules raises `ChatRules.Version`, which is part of the join hash: server and web page go live together.
- Without stored lines nobody can prove later what was written.
