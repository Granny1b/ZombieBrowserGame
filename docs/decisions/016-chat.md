# ADR 016: Chat in the game

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Roadmap item** | Chat (package P2 of `docs/master-plan.md`) |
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

**C3. The party that counts is the one the server knows when the line arrives.** Not the one the writer saw. Somebody who has been removed stops reading at once; there is no list of readers that can be old.

**C4. No hints about others.** The writer is never told how many read a line, nor that nobody is near. Otherwise Near would be a detector for hidden players.

**C5. Text.** At most 120 characters on one line. `ChatText.Clean` keeps what can be seen and drops the rest: control and direction characters, zero-width letters, invisible fillers, private and unassigned characters, surrogates (so no emoji: the web font has none). All kinds of spaces and line breaks become one space. A letter keeps at most two accents on top. The client cleans before sending, the server cleans again, and a text over the limit is refused, not cut.

**C6. No rich text, by construction.** The name and the text are two separate labels with rich text off. `<` stays an ordinary character. The text stands to the right of the name on every row, so no text can look like a new line from somebody else.

**C7. Limit.** One line per second, with five in hand. Kept per account, so a new connection does not refill it. Every attempt costs, also one that is refused for another reason. A refusal is answered at most once per second.

**C8. Nothing is stored.** Lines are not written to the server log, not to the API and not to the database. The log gets counts at most once a minute, and only when somebody wrote. The client keeps the last 50 lines in memory until it connects again.

**C9. Wire.** `ChatSendBroadcast`: channel (1 byte), length (1 or 2), UTF-8 text. `ChatLineBroadcast`: the same with the writer's client id (2 bytes) after the channel, or one single byte for an answer to the writer (too fast, muted, no party, no body). Reliable and ordered. There is no work per tick at all: the server acts when a line arrives, and it reuses its buffers.

**C10. Assemblies.** `Game.Chat` (codec, cleaning, limit, the client's copy; no engine), `Game.Chat.Server` (the rules; server builds only), `Game.Chat.UI` (the HUD part), `Game.Net.FishNet.Chat` (the only place that meets FishNet and the player directory).

**C11. Screen.** Enter opens, Enter sends and closes, Escape closes, Tab changes the channel. While it is open the player stands still (`PlayerInputSampler.Typing`). New lines fade after a while; with the chat open all kept lines stay.

## Not in this round

Chat in the lobby, whispering, blocked players (the friends list lives in the API; hiding their lines is for the party package), word filter, storing lines for reports (needs a decision on how long).

## Consequences

- A change to the wire or the rules raises `ChatRules.Version`, which is part of the join hash: server and web page go live together.
- Without stored lines nobody can prove later what was written.
