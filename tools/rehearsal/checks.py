"""What the rehearsal must show (ADR 043). Plain functions over what evening.py saw (facts) and what the database says (books)."""
import json

BACK_SECONDS = 30
JOIN_SECONDS = 60
TICKS = 29.5  # 30 a second; a window of 5 s may miss two
P99_MS = 10.0
PLACES_LOG_MB = 100  # docker-compose.yml: 5 files of 20 MB

# What must be 0. Loot that no character ever had is not in the books (ADR 010 P6): its story begins when somebody takes it from the
# world, and a stack of it that was poured whole into a player's own appears there only as growth. The API and the game server
# check those sums themselves.
BOOKS = {
    "an item without a story": "select count(*) from item_instances i where not exists (select 1 from item_audit a where a.item_id = i.id)",
    "an item that is not as its last change left it": """
        select count(*) from item_instances i join lateral (select * from item_audit a where a.item_id = i.id order by a.id desc limit 1) a on true
        where a.quantity_after <> i.quantity or a.loaded_rounds_after <> i.loaded_rounds or a.durability_after <> i.durability or a.definition_id <> i.definition_id
           or coalesce(a.attachments_after, '') <> coalesce(i.attachments, '') or a.to_id is distinct from coalesce(i.character_id, i.stash_account_id, i.world_run_id)""",
    "an item that is gone without a reason": """
        select count(*) from (select distinct on (item_id) item_id, quantity_after from item_audit order by item_id, id desc) a
        where a.quantity_after > 0 and not exists (select 1 from item_instances i where i.id = a.item_id)""",
    "a change that does not begin where the last one ended": """
        select count(*) from (select *, lag(quantity_after) over w q, lag(loaded_rounds_after) over w r, lag(to_id) over w o, lag(id) over w p
                              from item_audit window w as (partition by item_id order by id)) a
        where p is null and quantity_before <> 0 and from_owner <> 'world' or p is not null and (q <> quantity_before or r <> loaded_rounds_before or o is distinct from from_id)""",
    # Handing over, splitting and stacking may neither make nor lose anything. Each run by itself, each kind by itself. Left out is
    # only what grew by loot that is not in the books at that moment either. When the rest of such a stack comes along (it goes from
    # 60 to 30 while the own one goes from 30 to 60), both are there, and both count.
    "a kind that grew or shrank by being moved": """
        select count(*) from (select run_id, definition_id from item_audit a where reason in ('pickup', 'drop', 'move', 'split', 'trade', 'death')
                              and not (reason = 'pickup' and quantity_after > quantity_before
                                       and not exists (select 1 from item_audit b where b.item_id = a.related_id and (b.id < a.id or b.at = a.at)))
                              group by 1, 2 having sum(quantity_after - quantity_before) <> 0) a""",
    "rounds made or lost by loading": """
        select count(*) from (select run_id, ammo from (
            select run_id, definition_id ammo, quantity_after - quantity_before n from item_audit where reason in ('loaded', 'unloaded') and definition_id like 'ammo.%'
            union all select run_id, coalesce(loaded_ammo_after, loaded_ammo_before), loaded_rounds_after - loaded_rounds_before from item_audit
                where reason in ('loaded', 'unloaded') and definition_id not like 'ammo.%') x group by 1, 2 having sum(n) <> 0) a""",
    "something made for another reason than loot, a new life or a part taken off": """
        select count(*) from item_audit where first and from_owner <> 'world' and (from_owner <> 'none'
            or reason not in ('loot_spawn', 'starter_kit', 'split', 'unloaded', 'unfit', 'drop') and not (reason = 'pickup' and related_id is not null))""",
    "two things in one place": """
        select count(*) from (select 1 from item_instances where world_run_id is null group by character_id, stash_account_id, container, slot having count(*) > 1) a""",
}
OTHERS = {
    "refusals": "select count(*) from journal_refusals",
    "items": "select count(*) from item_instances",
    "changes": "select count(*) from item_audit",
    "characters": "select coalesce(json_agg(name), '[]') from characters",
    "open": "select coalesce(json_agg(c.name), '[]') from world_sessions s join characters c on c.id = s.character_id where s.ended_at is null",
    "ends": "select coalesce(json_object_agg(r, n), '{}') from (select end_reason r, count(*) n from world_sessions where ended_at is not null group by 1) a",
    "held": """select coalesce(json_object_agg(name, n), '{}') from (select c.name, count(i.id) n from characters c left join item_instances i on i.character_id = c.id
               group by 1) a""",
}


def docker_bytes(line):
    """What Docker's json-file driver writes for one line."""
    return len(json.dumps({"log": line + "\n", "stream": "stdout", "time": "2026-12-23T12:00:00.123456789Z"}, ensure_ascii=False, separators=(",", ":")).encode()) + 1


def times(seconds):
    """'20 of 20, the slowest after 9.1 s', and the names of the others."""
    there = [s for s in seconds.values() if s is not None]
    late = [n for n, s in seconds.items() if s is None]
    return f"{len(there)} of {len(seconds)}" + (f", the slowest after {max(there):.1f} s" if there else "") + (f"; not: {', '.join(late)}" if late else "")


def part_of(facts, at):
    return next((name for start, name in reversed(facts["marks"]) if start <= at), "")


def windows(facts, *parts):
    """The server's stats lines that lie wholly in these parts of the evening."""
    return [s for s in facts["stats"] if touches(facts, s) <= set(parts)]


def touches(facts, s):
    """The parts of the evening that this stats line covers, if only for a moment."""
    begin = s["at"] - s["seconds"]
    ends = [start for start, _ in facts["marks"][1:]] + [float("inf")]
    return {name for (start, name), end in zip(facts["marks"], ends) if start <= s["at"] and end > begin}


RUSH = {"doors", "restart", "close"}  # all come in, or all are sent away


def judge(facts, books, others):
    """[(True | False, what, what was seen)]. A part that was never reached is a False."""
    count = len(facts["players"])
    found = []

    def check(what, ok, seen):
        found.append((bool(ok), what, str(seen)))

    def within(what, seconds, limit, wanted):
        seconds = seconds or {}
        ok = len(seconds) == wanted and all(s is not None and s <= limit for s in seconds.values())
        check(what, ok, times(seconds) if seconds else "never got there")

    if facts.get("problem"):
        check("the evening ran to its end", False, facts["problem"])
    within(f"all come at once and are in within {JOIN_SECONDS} s", facts.get("join"), JOIN_SECONDS, count)
    within(f"after a restart all are back within {BACK_SECONDS} s", facts.get("back"), BACK_SECONDS, count)

    away = [s["players"] for s in windows(facts, "away")]
    check("nobody is thrown out while the API is away", away and min(away) >= count - 1, f"{min(away)} to {max(away)} players (one was reloading)" if away else "never got there")
    within(f"who reloaded meanwhile is back within {BACK_SECONDS} s of the API's return", facts.get("reload"), BACK_SECONDS, 1)
    saved = facts.get("savedAgain")
    check("what happened meanwhile is stored within 30 s", saved is not None and saved <= 30, "no" if saved is None else f"after {saved:.0f} s at the latest")
    line = [s["players"] for s in windows(facts, "line")]
    check("nobody is lost on a line of 100 ms and 1 % loss", line and min(line) >= count, f"at least {min(line)} players" if line else "never got there")

    kicked, banned = facts.get("kicked") or [], facts.get("banned") or []
    back = {**(facts.get("kickedBack") or {}), **(facts.get("bannedBack") or {})}
    check("a kick sends one out, who may come back", kicked and all(back.get(n) is not None for n in kicked), f"{', '.join(kicked) or 'nobody was kicked'}; " + times(back))
    check("a ban keeps one out until it is lifted", banned and facts.get("banHeld") and all(back.get(n) is not None for n in banned[:1]),
          f"{', '.join(banned) or 'nobody was banned'}; " + ("refused while banned" if facts.get("banHeld") else "NOT refused"))
    flood = facts.get("floodCut")
    around = [s["players"] for s in windows(facts, "flood")]
    # Numbers begin anew with each server, and the flooder is only there from its own part on.
    since = next((start for start, name in facts["marks"] if name == "flood"), float("inf"))
    innocent = [f"client {n} at {t:.0f} s" for t, kind, n in facts["events"] if kind == "cut" and (t < since or n not in facts.get("flooderNumbers", []))]
    check("who floods is cut off, nobody else is, and the others play on", flood is not None and not innocent and around and min(around) >= count,
          ("not cut off" if flood is None else f"cut off after {flood:.0f} s") + (f", at least {min(around)} players" if around else "")
          + (f"; cut off without having flooded: {', '.join(innocent)}" if innocent else ""))

    end = facts.get("atTheEnd") or []
    absent = sorted(set(facts["players"]) - set(others["characters"]))
    check("nobody is missing at the end", end and min(end) >= count and not facts.get("missing", ["?"]) and not absent and not others["open"],
          f"{min(end) if end else 0} of {count} played" + "".join(f"; {what}: {', '.join(who)}" for what, who in
                                                                 (("missing", facts.get("missing", [])), ("no character", absent), ("still in a world", others["open"])) if who))
    wrong = {what: n for what, n in books.items() if n}
    check("no item is doubled or lost", not wrong and others["changes"] > 0,
          f"{others['items']} items, {others['changes']} changes" + "".join(f"; {what}: {n}" for what, n in wrong.items()))
    server = [f"{k} {s['items'][k]}" for s in facts["stats"] for k in ("problems", "mismatches", "internalErrors") if s["items"].get(k)]
    check("the server's own count agrees", facts["stats"] and not server, server[-1] if server else "0 problems, 0 mismatches")
    stored = sum(kind == "stored" for _, kind, _ in facts["events"])
    check("no save is refused", others["refusals"] == 0 and stored == facts["servers"] and set(others["ends"]) <= {"left"},
          f"{others['refusals']} refused; {stored} of {facts['servers']} servers stored everything before they ended; sessions ended: {json.dumps(others['ends'])}")

    quiet = [s for s in facts["stats"] if not touches(facts, s) & (RUSH | {"opening"})]
    slow = [s for s in quiet if s["ticksPerS"] < TICKS]
    check("30 ticks a second", quiet and not slow, f"at least {min(s['ticksPerS'] for s in quiet)} in {len(quiet)} windows of 5 s" if quiet else "never got there")
    worst = max((s["p99"] for s in quiet), default=0)
    over = [f"{s['p99']:.1f} ms at {s['at']:.0f} s ({part_of(facts, s['at'] - s['seconds'])})" for s in quiet if s["p99"] >= P99_MS]
    check(f"p99 of a tick below {P99_MS:.0f} ms", quiet and worst < P99_MS, f"worst window {worst:.1f} ms, middle {sorted(s['p99'] for s in quiet)[len(quiet) // 2]:.1f} ms, "
          f"longest single tick {max(s['max'] for s in quiet):.0f} ms" + (f"; too slow: {', '.join(over)} of {len(quiet)} windows" if over else "") if quiet else "never got there")
    trouble = [text for _, kind, text in facts["events"] if kind == "trouble"]
    check("no error in the server's log", not trouble, trouble[0] if trouble else "none")
    return found


def rush(facts):
    """The moments that the tick checks leave out, said openly."""
    seen = [s for s in facts["stats"] if touches(facts, s) & RUSH]
    return f"while all come in or are sent away (not judged): worst window p99 {max(s['p99'] for s in seen):.1f} ms, longest tick {max(s['max'] for s in seen):.0f} ms, " \
           f"at least {min(s['ticksPerS'] for s in seen)} ticks a second" if seen else ""


def log_size(name, lines, seconds):
    """How long the rotated 100 MB last."""
    size = sum(docker_bytes(line) for line in lines)
    if not lines or seconds <= 0:
        return ""
    day = size / seconds * 86400 / 1e6
    return f"{name}: {len(lines)} lines, {size / len(lines):.0f} bytes each as Docker stores them, {day:.0f} MB a day; {PLACES_LOG_MB} MB last {PLACES_LOG_MB / day * 24:.0f} h"
