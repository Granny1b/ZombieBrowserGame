#!/usr/bin/env python3
"""The evening itself (ADR 043): the Linux half of tools/alpha-rehearsal.sh, started by stack.py. Not meant to be run by hand.

It runs the game server and the bots in a network and a process space of their own (unshare). So the slow, lossy line touches
nothing else on this machine, and when this program ends, for whatever reason, the kernel ends everything it started. The API
is on the Windows side: a small relay leads 127.0.0.1:<api port> in there to it.

What the PC has to do (stop the API, lift a ban) is asked for with a line "@ask <what>" on stdout and answered with one line
on stdin. The end of stdin means that the PC side is gone: then this ends too.
"""
import argparse
import json
import os
import re
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import threading
import time

GAME = ["./GameServer.x86_64", "-batchmode", "-nographics", "-logFile", "-"]
PLAYS = re.compile(r"\[Bot\] controlling player object \d+ as client (\d+)")
SAYS = re.compile(r"\[Join\] the server says: (\w+)")
CUT = re.compile(r"\[Guard\] client (\d+) cut off")
KICK = re.compile(r"\[Admin\] .*: kicks \"([^\"]+)\"")
BAN = re.compile(r"\[Admin\] .*: ban .* for \"([^\"]+)\"")
TROUBLE = re.compile(r"Exception|\[Save\].*(SAVING STOPPED|was refused|could not be read)|NOT everything could be stored")


def options():
    p = argparse.ArgumentParser()
    p.add_argument("--build", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--api-host", required=True)
    p.add_argument("--api-port", type=int, required=True)
    p.add_argument("--port", type=int, required=True)
    p.add_argument("--players", type=int, required=True)
    p.add_argument("--zombies", type=int, required=True)
    p.add_argument("--play", type=float, default=60, help="seconds of plain play in each quiet part")
    p.add_argument("--away", type=float, default=60, help="seconds without the API")
    p.add_argument("--server-args", default="")
    p.add_argument("--work", help=argparse.SUPPRESS)
    return p.parse_args()


# ------------------------------------------------------------------ outside: files, relay, the closed room

def pump(a, b):
    try:
        while data := a.recv(65536):
            b.sendall(data)
    except OSError:
        pass
    for s in (a, b):
        try:
            s.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass


def relay(listener, connect):
    """Hands every connection on. When the other side is not there it is closed, as a dead API would."""
    def serve(client):
        try:
            other = connect()
        except OSError:
            client.close()
            return
        threading.Thread(target=pump, args=(other, client), daemon=True).start()
        pump(client, other)
        client.close()
        other.close()

    def loop():
        while True:
            try:
                client, _ = listener.accept()
            except OSError:
                return
            threading.Thread(target=serve, args=(client,), daemon=True).start()
    threading.Thread(target=loop, daemon=True).start()


def outside(o):
    work = tempfile.mkdtemp(prefix="zgz-rehearsal-", dir="/var/tmp")
    try:
        shutil.copytree(o.build, f"{work}/build")  # twenty programs start at once: not from the slow Windows drive
        os.chmod(f"{work}/build/GameServer.x86_64", 0o755)
        gate = socket.socket(socket.AF_UNIX)
        gate.bind(f"{work}/api")
        gate.listen(64)
        relay(gate, lambda: socket.create_connection((o.api_host, o.api_port), 5))
        room = ["unshare", "--net", "--pid", "--fork", "--mount-proc", "--kill-child"]
        return subprocess.call(room + [sys.executable, os.path.abspath(__file__), *sys.argv[1:], "--work", work])
    finally:
        shutil.rmtree(work, ignore_errors=True)


# ------------------------------------------------------------------ inside

class Program:
    """A game server or a bot. Its lines go to a file and to whoever listens."""

    def __init__(self, name, args, env, cwd, folder, on_line):
        self.name = name
        self.ended = None
        self.process = subprocess.Popen(GAME + args, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        self._file = open(f"{folder}/{name}.log", "ab")
        self._on_line = on_line
        self._thread = threading.Thread(target=self._read, daemon=True)
        self._thread.start()

    def _read(self):
        for raw in self.process.stdout:
            self._file.write(raw)
            self._on_line(self, time.monotonic(), raw.decode("utf-8", "replace").rstrip("\n"))
        self._file.close()
        self.ended = time.monotonic()

    def end(self, sig, limit):
        if self.process.poll() is None:
            self.process.send_signal(sig)
        try:
            self.process.wait(limit)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait()
        self._thread.join(5)


class Evening:
    def __init__(self, o):
        self.o = o
        self.start = time.monotonic()
        self.logs = f"{o.work}/logs"
        os.mkdir(self.logs)
        self.players = [f"Evening{i:02d}" for i in range(1, o.players + 1)]
        self.lock = threading.Lock()
        self.bots = {}
        self.server = None
        self.serial = 0
        self.playing = {}  # bot -> when it last got a body
        self.flooder = []  # the client numbers the flooder had, from its own log
        self.refused = []  # (when, bot, why)
        self.events = []  # (when, kind, text) of the servers
        self.stats = []  # the server's lines, shortened
        self.marks = []  # (when, part of the evening)
        self.facts = {"players": self.players, "zombies": o.zombies}
        self.answers = []
        self.answered = threading.Condition()

    # ---- the PC side

    def listen(self):
        def loop():
            for line in sys.stdin:
                with self.answered:
                    self.answers.append(line.strip())
                    self.answered.notify()
            os._exit(3)  # nobody is there any more: this is process 1 in here, so all the others end too
        threading.Thread(target=loop, daemon=True).start()

    def ask(self, what):
        with self.answered:
            print(f"@ask {what}", flush=True)
            if not self.answered.wait_for(lambda: self.answers, 60) or self.answers.pop(0) != "done":
                raise RuntimeError(f"the PC side could not do: {what}")
        return time.monotonic()

    # ---- what the programs say

    def heard(self, program, at, line):
        with self.lock:
            if program.name.startswith("server"):
                if '{"type":"server-stats"' in line:
                    self.heard_stats(program, at, line)
                    return
                for kind, pattern in (("cut", CUT), ("kick", KICK), ("ban", BAN), ("trouble", TROUBLE)):
                    if m := pattern.search(line):
                        self.events.append((at, kind, m[1] if kind != "trouble" else line[:300]))
                if "everything is stored; the server ends" in line:
                    self.events.append((at, "stored", program.name))
            elif m := PLAYS.search(line):
                self.playing[program.name] = at
                if program.name == "Flooder" and m[1] not in self.flooder:
                    self.flooder.append(m[1])
            elif m := SAYS.search(line):
                self.refused.append((at, program.name, m[1]))
            elif "banned" in line and "[Account]" in line:
                self.refused.append((at, program.name, "Banned"))

    def heard_stats(self, program, at, line):
        try:
            s = json.loads(line[line.index('{"type"'):])
        except ValueError:
            self.events.append((at, "trouble", "a stats line that is not JSON"))
            return
        items = s.get("items", {})
        self.stats.append({
            "at": at, "server": program.name, "seconds": s["intervalS"], "clients": s["clients"], "players": s["players"], "ticksPerS": s["ticksPerS"],
            "p99": s["tickMs"]["p99"], "max": s["tickMs"]["max"], "p50": s["tickMs"]["p50"], "items": {k: v for k, v in items.items() if not isinstance(v, (dict, list))},
            "save": items.get("save", {}), "zombies": s.get("zombies", {}).get("alive", 0), "memMB": s.get("memMB", {}).get("unityReserved", 0)})

    # ---- doing

    def say(self, text):
        print(f"  {time.monotonic() - self.start:4.0f} s  {text}", flush=True)

    def part(self, name, text):
        with self.lock:
            self.marks.append((time.monotonic(), name))
        self.say(text)

    def wait(self, ready, limit):
        """True when it came true in time."""
        end = time.monotonic() + limit
        while time.monotonic() < end:
            with self.lock:
                if ready():
                    return True
            time.sleep(0.1)
        return False

    def env(self, is_server):
        env = dict(os.environ)
        env.pop("ZGZ_PASSWORD" if is_server else "GAMESERVER_SERVICE_TOKEN", None)
        if is_server:
            env["GAMESERVER_API_URL"] = f"http://127.0.0.1:{self.o.api_port}"
        return env

    def open_server(self):
        self.serial += 1
        args = ["-server", "-port", str(self.o.port), "-udpPort", str(self.o.port + 1), "-serverId", "1", "-statsInterval", "5", "-maxPlayers", "24", "-itemAudit",
                "-zombies", str(self.o.zombies), *self.o.server_args.split()]
        self.server = Program(f"server{self.serial}", args, self.env(True), f"{self.o.work}/build", self.logs, self.heard)
        return time.monotonic()

    def bot(self, name, *more):
        args = ["-bot", "-connect", f"ws://127.0.0.1:{self.o.port}", "-api", f"http://127.0.0.1:{self.o.api_port}", "-account", name, "-statsInterval", "10", *more]
        with self.lock:
            self.playing.pop(name, None)
        self.bots[name] = Program(name, args, self.env(False), f"{self.o.work}/build", self.logs, self.heard)
        return time.monotonic()

    def quit(self, name):
        self.bots.pop(name).end(signal.SIGKILL, 5)  # a closed browser tab says no goodbye either

    def all_in(self, since, limit, names=None):
        """Seconds from `since` until each had a body again; None for who had not in time."""
        names = names or self.players
        self.wait(lambda: all(self.playing.get(n, 0) > since for n in names), limit - (time.monotonic() - since))
        with self.lock:
            return {n: round(self.playing[n] - since, 1) if self.playing.get(n, 0) > since else None for n in names}

    def line(self, *args):
        subprocess.run(["tc", *args], check=True)

    def slow_line(self, on):
        if not on:
            self.line("qdisc", "del", "dev", "lo", "root")
            return
        self.line("qdisc", "add", "dev", "lo", "root", "handle", "1:", "prio", "bands", "4", "priomap", *["0"] * 16)
        self.line("qdisc", "add", "dev", "lo", "parent", "1:4", "handle", "40:", "netem", "delay", "50ms", "3ms", "loss", "1%", "limit", "10000")
        for side in ("dport", "sport"):  # there and back; the way to the API stays as it is
            self.line("filter", "add", "dev", "lo", "parent", "1:", "protocol", "ip", "u32", "match", "ip", side, str(self.o.port), "0xffff", "flowid", "1:4")

    # ---- the evening

    def run(self):
        subprocess.run(["ip", "link", "set", "lo", "up"], check=True)
        door = socket.create_server(("127.0.0.1", self.o.api_port), backlog=128)

        def through():
            s = socket.socket(socket.AF_UNIX)
            s.connect(f"{self.o.work}/api")
            return s
        relay(door, through)
        f = self.facts

        self.part("opening", "the server starts")
        self.open_server()
        if not self.wait(lambda: self.stats, 90):
            raise RuntimeError("the game server did not start")
        self.part("doors", f"all {len(self.players)} come at once")
        at = time.monotonic()
        for name in self.players:
            self.bot(name)
        f["join"] = self.all_in(at, 90)

        self.part("play", "they play")
        time.sleep(self.o.play)

        self.part("restart", "the server restarts")
        at = time.monotonic()
        self.server.end(signal.SIGTERM, 20)
        f["stopSeconds"] = round(time.monotonic() - at, 1)
        self.open_server()
        f["back"] = self.all_in(at, 60)
        self.part("play2", "they play on")
        time.sleep(self.o.play / 2)

        self.part("away", "the API goes away; one player closes the page and comes back")
        self.ask("api-stop")
        at = time.monotonic()
        time.sleep(5)
        reloads = self.players[-1]
        self.quit(reloads)
        self.bot(reloads)
        time.sleep(max(0, self.o.away - (time.monotonic() - at)))
        self.part("again", "the API is there again")
        at = self.ask("api-start")
        f["reload"] = self.all_in(at, 60, [reloads])
        ok = self.wait(lambda: self.stats and self.stats[-1]["at"] > at + 5 and self.stats[-1]["save"].get("state") == "Ready"
                       and self.stats[-1]["save"]["stored"] > 0 and self.stats[-1]["save"]["entries"] - self.stats[-1]["save"]["stored"] < 200, 60)
        f["savedAgain"] = round(time.monotonic() - at, 1) if ok else None
        time.sleep(10)

        self.part("line", "a bad line: 100 ms and 1 % loss")
        self.slow_line(True)
        time.sleep(self.o.play * 0.75)
        self.slow_line(False)

        self.part("admin", "an admin throws one out and bans one")
        self.ask("admin")
        at = self.bot("Host", "-botAdmin", "-20,-60")
        self.wait(lambda: any(k == "ban" and t > at for t, k, _ in self.events), 75)
        self.quit("Host")
        with self.lock:
            f["kicked"] = [n for t, k, n in self.events if k == "kick" and t > at]
            f["banned"] = [n for t, k, n in self.events if k == "ban" and t > at]
        f["kickedBack"], f["banHeld"], f["bannedBack"] = {}, None, {}
        for name in f["kicked"]:
            if name in self.players and name not in f["banned"]:
                self.quit(name)
                f["kickedBack"].update(self.all_in(self.bot(name), 60, [name]))
        for name in f["banned"][:1]:
            if name in self.players:
                self.quit(name)
                at = self.bot(name)
                self.wait(lambda: any(t > at and n == name and w == "Banned" for t, n, w in self.refused), 30)
                f["banHeld"] = self.playing.get(name) is None and any(t > at and n == name and w == "Banned" for t, n, w in self.refused)
                self.ask(f"unban {name}")
                self.quit(name)
                f["bannedBack"] = self.all_in(self.bot(name), 60, [name])

        self.part("flood", "one floods the server")
        self.bot("Flooder", "-botFlood", "1000")
        f["flooderIn"] = self.all_in(time.monotonic(), 40, ["Flooder"])["Flooder"] is not None
        at = time.monotonic()
        cut = self.wait(lambda: any(k == "cut" and t > at and n in self.flooder for t, k, n in self.events), 25)
        f["floodCut"] = round(time.monotonic() - at, 1) if cut else None
        time.sleep(5)  # it comes back by itself and floods again
        self.quit("Flooder")

        self.part("last", "the last round")
        at = time.monotonic()
        time.sleep(max(16, self.o.play / 2))
        with self.lock:
            f["atTheEnd"] = [s["players"] for s in self.stats if s["at"] > at + 5]
            gone = {n for t, n, _ in self.refused if t > at}
        f["missing"] = [n for n in self.players if self.bots[n].ended or n not in self.playing or n in gone]
        self.part("close", "the evening ends")
        at = time.monotonic()
        self.server.end(signal.SIGTERM, 20)
        f["closeSeconds"] = round(time.monotonic() - at, 1)
        for name in list(self.bots):
            self.quit(name)

    def report(self, problem):
        def off(t):
            return round(t - self.start, 1)
        with self.lock:
            self.facts.update({
                "problem": problem, "marks": [(off(t), n) for t, n in self.marks], "stats": [{**s, "at": off(s["at"])} for s in self.stats],
                "flooderNumbers": self.flooder,
                "events": [(off(t), k, x) for t, k, x in self.events], "refused": [(off(t), n, w) for t, n, w in self.refused], "servers": self.serial})
        shutil.copytree(self.logs, f"{self.o.out}/logs", dirs_exist_ok=True)
        with open(f"{self.o.out}/facts.json", "w") as file:
            json.dump(self.facts, file)


def inside(o):
    evening = Evening(o)
    evening.listen()
    problem = None
    try:
        evening.run()
    except Exception as e:  # a part that did not happen is a verdict too: the checks say which
        problem = f"{type(e).__name__}: {e}"
        evening.say(f"STOPPED: {problem}")
    evening.report(problem)
    sys.stdout.flush()
    os._exit(1 if problem else 0)  # the others end with this one


if __name__ == "__main__":
    chosen = options()
    if chosen.work:
        inside(chosen)
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(1))
    sys.exit(outside(chosen))
