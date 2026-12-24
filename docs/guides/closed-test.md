# An evening with invited players

For the owner of the game. What to do before, during and after a test with about 20 people. The commands are typed on the server unless it says *on the PC*; `infra/README.md` explains each of them.

This guide is public. It holds no address, no name and no password: those stay with you.

## The days before

1. **Rehearse** *on the PC*, with the version that will be online: `tools/alpha-rehearsal.sh`. Twenty bots play the evening in about six minutes, with a restart, a minute without the accounts, a bad line, a kick, a ban and a troublemaker. It ends with a verdict. Only go on when all checks are well.
2. **Put the version online two days before**, not on the day. Server and web page always together, the API first, then *on the PC* `deploy-gameserver.ps1` and `deploy-web.ps1`.
3. **Play it yourself for half an hour**, on the weakest computer you can find, and ask one more person. Bots cannot tell you whether the game is smooth on a laptop, whether anybody understands it, or whether it is fun.
4. **Set the invite code**: `REGISTRATION_CODE` in `infra/.env`, then `docker compose up -d api`. Send it with the link, to each person alone. Whoever has an account already does not need it.
5. **Decide who is admin**, one or two people who are there the whole evening. Each makes an ordinary account first, then: `docker compose exec api dotnet Api.dll role <account name> admin`.
6. **Try the panel once**: F10 in the game.
7. **Switch on the packed logs and the safe reboot** (once): `bash scripts/setup-vm.sh --skip-docker --skip-dotnet --logs-cron --reboot-service`.
8. **Install updates of the server now**, not on the day, and see "The machine must reboot" below.

## On the day

An hour before, in this order:

1. **Backup first**: `bash scripts/backup-db.sh --tag before-test`. It is good when the last line begins with "Done." and one of the lines before it says OK.
2. Open the dashboard and look at the page "Server": disk, memory, newest backup, no red alert.
3. Write down which version is online: `bash scripts/gameserver-release.sh status` and `bash scripts/web-release.sh status`.
4. Join once yourself.

Tell the players: use a computer with Chrome or Edge, close other tabs, and **load the page again** when the game says that it was updated.

There are 24 places. Admins always get in. Everybody else waits at the door and is let in when a place is free.

If several people play from **one home**: at most 10 connections, 10 new accounts an hour and 20 log-ins a minute from one address. Names that are taken do not count as accounts, and the menu says how long to wait. For a party in one room, let them make their accounts the day before, or raise `NEW_ACCOUNTS_PER_HOUR` in `infra/.env` and then `docker compose up -d api`.

## What to watch

The dashboard shows it all; every minute is enough.

| Look at | Good | Do something when |
|---|---|---|
| Players | as many as came | it drops by several at once |
| Ticks per second | 30 | below 28 for a minute |
| p99 of a tick | below 10 ms | above 20 ms for a minute |
| Saving | Ready | anything else for longer than a minute |
| Refused saves | 0 | the first one: stop calmly, see below |
| Free disk space | several GB | below 2 GB |

The game goes on when the accounts are away for a minute. Nobody new gets in meanwhile, and everything is stored afterwards.

## Somebody behaves badly

F10, choose the player: **Kick** sends them out, and they may come back at once. **Ban** keeps them out for as long as you choose. Who is not in the game any more: `docker compose exec api dotnet Api.dll ban <name> <minutes> <reason>`, and `unban <name>` takes it back. A program that floods the server is thrown out by the server itself.

## Something is wrong

- **It is slow for everybody:** fewer zombies helps most. Set `GAMESERVER_ZOMBIES` lower in `infra/.env`. Then, one after the other: `docker compose stop gameserver-1`, `bash scripts/keep-logs.sh` (the next step throws the old log away), `docker compose up -d gameserver-1`. Everybody is out for about half a minute and comes back by themselves with all they had.
- **One person is stuck:** let them load the page again.
- **The server must restart:** `docker compose restart gameserver-1`. Say it in the chat first.
- **The machine must reboot:** with the safe reboot from above just `sudo reboot`; everybody is stored first and the game comes back by itself. Without it, `bash scripts/gameserver-release.sh before-reboot`, then `sudo reboot`, and when you are logged in again `bash scripts/gameserver-release.sh after-boot`: else the game server stays off. A plain `sudo reboot` without either costs the players up to a minute.
- **Stop the evening:** `docker compose stop gameserver-1`. It stores everybody's things before it ends. **Never `kill`**, and never `docker compose down -v`: that deletes all accounts.
- **A refused save:** the game server stops by itself, on purpose, so that nothing is doubled, and starts again. Players lose at most a few seconds. If it happens again, stop the evening and keep the logs: `bash scripts/keep-logs.sh`.

### Going back to the version before

Usually it is better to repair and go forward. Going back has a price since weapons have parts:

- **Once a player owns a part** (a silencer, a sight, a large magazine; on a weapon or in the backpack), **an older version from before the parts keeps that player out.** Nothing is lost, but they wait until the newer version is back.
- **Game server and web page go back together**, *on the PC*: `deploy-gameserver.ps1 -Rollback` and `deploy-web.ps1 -Rollback`.
- To such a version the game server **and** the API must go back together. `infra/README.md`, "Rolling the API back", has the steps.
- So look for faults in the first half hour, before many people have found parts.
- Putting the backup back is the very last way: everything played since then is gone.

## Afterwards

1. `docker compose stop gameserver-1` if nobody should play on. Then close the door for new accounts: in `infra/.env` **change** `REGISTRATION_CODE` to a new code, or set `REGISTRATION_OPEN=false`. **Never empty the code: without one, everybody can make an account.** Then `docker compose up -d api`; before that, nothing changes.
2. Backup again: `bash scripts/backup-db.sh --tag after-test`.
3. `bash scripts/keep-logs.sh`, so that nothing of the evening is lost. The copies are in `~/logs/zombiegrandz`.
4. The logs hold the players' addresses and where they were in the game. Keep them on the server, give them to nobody; they are deleted after 14 days.
5. Ask everybody the same three questions while it is fresh: What was the best moment? Where did you not know what to do? Would you come again?

## What the rehearsal does not tell you

- Whether the game is smooth in a browser on a weak laptop. Bots draw nothing.
- Whether it is fun, and whether people understand it.
- How the real server does: the rehearsal runs on the PC, which is much faster.
- Real lines: it plays one bad line for all, not twenty different ones, and not the way through the proxy.
