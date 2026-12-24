#!/usr/bin/env python3
"""One table row per run of tools/zombie-load.sh, from the server's stats lines while all bots were there (ADR 025).

  tools/zombie-load.py [--phases] [--zones] <output folder>...
--zones: the map's painted zones (ADR 032); start the server with -zombieZoneStats 5, or it lists them once a minute only.
"""
import glob
import json
import re
import statistics as st
import sys


def lines(folder):
    first, last = (int(open(f"{folder}/{n}").read()) for n in ("first", "last"))
    found = [json.loads(l[l.index('{"type"'):]) for l in open(f"{folder}/server.log", errors="replace") if '{"type":"server-stats"' in l]
    return found[first:last]


def wire(folder):
    """Bytes and TCP segments per second and connection, as the kernel counts them (loopback, without TLS)."""
    def read(name):
        text = open(f"{folder}/{name}").read().strip()
        per = {}
        for m in re.finditer(r":(\d+)\s*\n[^\n]*?bytes_sent:(\d+)[^\n]*?segs_out:(\d+)", text):
            per[m[1]] = (int(m[2]), int(m[3]))
        return per, float(text.split("\n")[-1])
    try:
        (a, t0), (b, t1) = read("ss-1"), read("ss-2")
    except (OSError, ValueError):
        return 0, 0
    both = [k for k in a if k in b]
    if not both:
        return 0, 0
    return tuple(sum(b[k][i] - a[k][i] for k in both) / len(both) / (t1 - t0) for i in (0, 1))


def zones(folder):
    """Each zone at the first list of the server and at the last, and in how many lists it waited for players to leave."""
    found = [json.loads(l[l.index('{"type"'):])["zombies"].get("zones") for l in open(f"{folder}/server.log", errors="replace") if '{"type":"server-stats"' in l]
    found = [z for z in found if z]
    if not found:
        print("  no zones listed")
        return
    print(f"  zones, {len(found)} lists: alive at first / fewest / at last of wanted; W = lists in which it waited")
    for name, (first, want, *_) in found[0].items():
        waited = sum(len(z[name]) > 2 for z in found)
        print(f"    {name:20} {first:4} / {min(z[name][0] for z in found):4} / {found[-1][name][0]:4} of {want:4}" + (f"  W {waited}" if waited else ""))


def bots(folder, s):
    """Fewer bots than started, or a server that fell behind, make a run look better than it is: say so in the row."""
    started = len(glob.glob(f"{folder}/bot*.log"))
    there = min(x["clients"] for x in s)
    slow = min(x["ticksPerS"] for x in s)
    return f"{there}" + (f" OF {started}: DOES NOT COUNT" if there < started else "") + (f", ONLY {slow:.1f} TICKS/S" if slow < 29.5 else "")


def main():
    folders = [a for a in sys.argv[1:] if not a.startswith("--")]
    phases = "--phases" in sys.argv
    print("| Run | Bots | Alive (target) | Tick p50 / p99 / worst | Crowd mean / p99 / max | Shot mean / p99 | Wait p99 | Crowd kbit/s mean / p99 | "
          "All kbit/s | Segments/s | Set | Cap binds | Paths waited | Killed/s | Hits agreed |")
    print("|" + "---|" * 15)
    for folder in folders:
        s = lines(folder)
        if not s:
            print(f"| {folder} | no stats |")
            continue
        med = lambda f: st.median(f(x) for x in s)
        z = [x["zombies"] for x in s]
        d = lambda key: z[-1][key] - z[0][key]
        clients = [c for x in s for c in x["perClient"] if "zombies" in c]
        out = [c["net"]["outBps"] * 8 / 1000 for x in s for c in x["perClient"] if "net" in c]
        seconds = sum(x["intervalS"] for x in s[1:]) or 1
        rate, segments = wire(folder)
        f0, f1 = s[0]["fire"], s[-1]["fire"]
        hits, agreed = f1["clientHits"] - f0["clientHits"], f1["confirmed"] - f0["confirmed"]
        capped = d("setsCapped") / max(1, d("setUpdates"))
        shots = [x["fire"]["rewindUs"] for x in s if x["fire"]["rewindUs"]["n"]]
        waits = [x["fire"]["arrivalUs"] for x in s if x["fire"]["arrivalUs"]["n"]]
        m = lambda v: st.median(v) if v else 0
        print(f"| {folder.rstrip('/').split('/')[-1]} | {bots(folder, s)} | {med(lambda x: x['zombies']['alive']):.0f} ({z[-1]['target']}) "
              f"| {med(lambda x: x['tickMs']['p50']):.2f} / {med(lambda x: x['tickMs']['p99']):.2f} / {max(x['tickMs']['max'] for x in s):.2f} "
              f"| {med(lambda x: x['zombies']['phaseMs']['tick']['mean']):.2f} / {med(lambda x: x['zombies']['phaseMs']['tick']['p99']):.2f} / {max(q['phaseMs']['tick']['max'] for q in z):.2f} "
              f"| {m([q['mean'] for q in shots]):.0f} / {m([q['p99'] for q in shots]):.0f} us | {m([q['p99'] for q in waits]):.0f} us "
              f"| {med(lambda x: x['zombies']['clientBps']['mean']) * 8 / 1000:.1f} / {med(lambda x: x['zombies']['clientBps']['p99']) * 8 / 1000:.1f} "
              f"| {st.mean(out) if out else 0:.1f} | {segments:.0f} "
              f"| {st.mean(c['zombies']['set'] for c in clients) if clients else 0:.0f} | {capped:.0%} "
              f"| {d('pathsWaited')} of {d('pathsWaited') + d('pathSearches')} | {d('deaths') / seconds:.1f} | {agreed} of {hits} |")
        if "--zones" in sys.argv:
            zones(folder)
        if phases:
            p = z[0]["phaseMs"].keys()
            print("  phases, ms, mean / p99: " + ", ".join(
                f"{k} {med(lambda x: x['zombies']['phaseMs'][k]['mean']):.3f} / {med(lambda x: x['zombies']['phaseMs'][k]['p99']):.3f}" for k in p))
            print(f"  awake {z[-1].get('awake', '-')}, decisions/s {d('decisions') / seconds:.0f}, enters/s {d('enters') / seconds:.1f}, moves/s {d('moves') / seconds:.0f}, "
                  f"enters waited {d('entersWaited')}, beyond cap {d('beyondCap') / max(1, d('setsCapped')):.0f}, spawns failed {z[-1]['spawnsFailed']}, "
                  f"shots/s {(f1['shots'] - f0['shots']) / seconds:.1f}, rejected {f1['rejected'] - f0['rejected']}, alloc {med(lambda x: x['gc']['allocKBPerS']):.0f} kB/s, "
                  f"player deaths {s[-1]['damage']['deaths'] - s[0]['damage']['deaths']}, bytes on the wire {rate * 8 / 1000:.1f} kbit/s")


main()
