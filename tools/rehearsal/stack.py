#!/usr/bin/env python3
"""The PC half of tools/alpha-rehearsal.sh (ADR 043): a throw-away PostgreSQL, the API as a program, then evening.py in WSL, and the verdicts.

It stops only what it started itself, by its own process handles, and deletes only the folder it made. When it is ended hard, Windows
ends what it started (all_end_with_me); then only its folder in the temp folder stays.
"""
import argparse
import ctypes
import gzip
import json
import os
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

import checks

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
API = os.path.join(ROOT, "backend", "Api", "bin", "Debug", "net10.0")


def die(text):
    print(f"cannot start: {text}", file=sys.stderr)
    sys.exit(2)


def options():
    p = argparse.ArgumentParser(prog="tools/alpha-rehearsal.sh")
    p.add_argument("--players", type=int, default=20)
    p.add_argument("--zombies", type=int, default=500)
    p.add_argument("--play", type=float, default=60, help="seconds of each quiet part (default 60)")
    p.add_argument("--away", type=float, default=60, help="seconds without the API (default 60)")
    p.add_argument("--build", default=os.path.join(ROOT, "client", "Builds", "LinuxServer"))
    p.add_argument("--out", help="a new folder for logs and results (default: a new one in the temp folder)")
    p.add_argument("--keep", action="store_true", help="keep the logs also when everything is well")
    p.add_argument("--port", type=int, default=8010)
    p.add_argument("--api-port", type=int, default=5310)
    p.add_argument("--db-port", type=int, default=55610)
    p.add_argument("--postgres", default=os.path.join(tempfile.gettempdir(), "pg16", "pgsql", "bin"), help="folder with initdb, pg_ctl and psql")
    p.add_argument("--server-args", default="-spawnNear -20,-60,60", help="more options for the game server (default: all in one town)")
    return p.parse_args()


def all_end_with_me():
    """Puts this program in a Windows job that is closed with it: whatever it starts, and only that, cannot outlive it."""
    limits = (ctypes.c_uint64 * 18)()  # JOBOBJECT_EXTENDED_LIMIT_INFORMATION, 144 bytes; the flags are the third field
    limits[2] = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = kernel.GetCurrentProcess.restype = ctypes.c_void_p
    job = ctypes.c_void_p(kernel.CreateJobObjectW(None, None))
    if not kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits)) or \
            not kernel.AssignProcessToJobObject(job, ctypes.c_void_p(kernel.GetCurrentProcess())):
        print(f"(Windows refused the job object, error {ctypes.get_last_error()}: do not end this hard)")


def wsl_path(path):
    path = os.path.abspath(path).replace("\\", "/")
    return f"/mnt/{path[0].lower()}{path[2:]}"


def wsl_text(*command):
    return subprocess.run(["wsl", "-u", "root", "-e", *command], capture_output=True, text=True, stdin=subprocess.DEVNULL).stdout.strip()


class CannotStart(RuntimeError):
    """The evening never began: nothing is said about the game."""


def check_the_way(host, port):
    """Asks the API once from inside WSL, the way the bots' calls go. That it answers on this side of the wall says nothing."""
    ask = "import sys, urllib.request as u; u.build_opener(u.ProxyHandler({})).open(sys.argv[1], timeout=5)"
    try:
        done = subprocess.run(["wsl", "-u", "root", "-e", "python3", "-c", ask, f"http://{host}:{port}/api/health/live"],
                              capture_output=True, text=True, encoding="utf-8", errors="replace", stdin=subprocess.DEVNULL, timeout=30)
        why = "" if done.returncode == 0 else (done.stderr.strip().splitlines() or ["no answer"])[-1]
    except subprocess.TimeoutExpired:
        why = "no answer"
    if why:
        raise CannotStart(f"the API runs, but from inside WSL it does not answer, so no bot could get in ({why}).\n"
                          f"  The program: {os.path.join(API, 'Api.exe')}\n"
                          "  Windows Firewall may block incoming connections for exactly this file. This script changes nothing there.")


class Stack:
    def __init__(self, o, out, host):
        self.o, self.out, self.host = o, out, host
        self.data = os.path.join(out, "pgdata")
        self.has_database = False
        self.api = None
        self.api_log = None
        self.api_open = 0.0  # seconds that it ran
        self.api_since = 0.0
        self.token, self.password = secrets.token_hex(32), secrets.token_hex(16)
        self.env = {
            **os.environ, "ASPNETCORE_URLS": f"http://{host}:{o.api_port}", "ASPNETCORE_ENVIRONMENT": "Production",
            "ConnectionStrings__Default": f"Host=127.0.0.1;Port={o.db_port};Username=postgres;Database=rehearsal", "Database__MigrateOnStartup": "true",
            "Auth__JwtSecret": secrets.token_hex(32), "Auth__GameServerServiceToken": self.token,
            # Only here: twenty new accounts from one address in a minute. The real limits stay as they are.
            "RateLimits__RegisterPerHour": "1000", "RateLimits__LoginPerMinute": "1000"}

    def tool(self, name, *args, output=None):
        """Output goes to a file: a pipe would stay open in the server that pg_ctl leaves behind."""
        with open(output or os.path.join(self.out, f"{name}.log"), "ab") as log:
            return subprocess.run([os.path.join(self.o.postgres, name + ".exe"), *args], stdin=subprocess.DEVNULL, stdout=log, stderr=log).returncode

    def open_database(self):
        if self.tool("initdb", "-D", self.data, "-U", "postgres", "-A", "trust", "-E", "UTF8", "--no-sync"):
            raise RuntimeError("initdb failed, see initdb.log")
        self.has_database = True
        if self.tool("pg_ctl", "-D", self.data, "-o", f"-p {self.o.db_port} -c listen_addresses=127.0.0.1", "-l", os.path.join(self.out, "postgres.log"), "-w", "start"):
            raise RuntimeError("PostgreSQL did not start, see postgres.log")
        self.sql("create database rehearsal", "postgres")

    def sql(self, text, database="rehearsal"):
        done = subprocess.run([os.path.join(self.o.postgres, "psql.exe"), "-h", "127.0.0.1", "-p", str(self.o.db_port), "-U", "postgres", "-d", database, "-At",
                               "-v", "ON_ERROR_STOP=1", "-c", text], capture_output=True, text=True, encoding="utf-8", stdin=subprocess.DEVNULL)
        if done.returncode:
            raise RuntimeError(f"psql: {done.stderr.strip()}")
        return done.stdout.strip()

    def start_api(self):
        self.api_log = open(os.path.join(self.out, "api.log"), "ab")
        self.api = subprocess.Popen([os.path.join(API, "Api.exe")], cwd=API, env=self.env, stdin=subprocess.DEVNULL, stdout=self.api_log, stderr=subprocess.STDOUT)
        for _ in range(120):
            if self.api.poll() is not None:
                break
            try:
                with urllib.request.urlopen(f"http://{self.host}:{self.o.api_port}/api/health/live", timeout=2):
                    self.api_since = time.monotonic()
                    return
            except OSError:
                time.sleep(0.25)
        raise RuntimeError("the API did not start, see api.log")

    def stop_api(self):
        if self.api and self.api.poll() is None:
            self.api.kill()  # as when the machine takes it away
            self.api.wait()
            self.api_open += time.monotonic() - self.api_since
        if self.api_log:
            self.api_log.close()

    def command(self, *args):
        done = subprocess.run([os.path.join(API, "Api.exe"), *args], cwd=API, env=self.env, stdin=subprocess.DEVNULL, capture_output=True, text=True)
        if done.returncode:
            raise RuntimeError(f"Api {args[0]}: {done.stdout.strip()[-300:]}")

    def make_admin(self, name):
        body = json.dumps({"name": name, "password": self.password, "invite": ""}).encode()
        request = urllib.request.Request(f"http://{self.host}:{self.o.api_port}/api/accounts", body, {"Content-Type": "application/json"})
        with urllib.request.urlopen(request, timeout=10):
            self.command("role", name, "admin")

    def close(self):
        self.stop_api()
        if self.has_database:
            self.tool("pg_ctl", "-D", self.data, "-m", "fast", "-w", "stop")
        shutil.rmtree(self.data, ignore_errors=True)

    def serve(self, evening):
        """Does what evening.py asks for, prints the rest."""
        for line in evening.stdout:
            if not line.startswith("@ask "):
                print(line.rstrip(), flush=True)
                continue
            what, *names = line.split()[1:]
            try:
                {"api-stop": self.stop_api, "api-start": self.start_api, "admin": lambda: self.make_admin("Host"), "unban": lambda: self.command("unban", f"account:{names[0]}")}[what]()
                answer = "done"
            except (RuntimeError, OSError, KeyError) as e:
                print(f"  {what}: {e}", flush=True)
                answer = "failed"
            evening.stdin.write(answer + "\n")
            evening.stdin.flush()
        return evening.wait()


def lines_of(path):
    with open(path, encoding="utf-8", errors="replace") as f:
        return f.read().splitlines()


def sizes(out, facts, stack):
    """Log lines as they would be on the VM, and packed."""
    said = []
    servers = [f"{out}/logs/server{i}.log" for i in range(1, facts["servers"] + 1)]
    full = [s["at"] for s in facts["stats"] if s["players"] >= len(facts["players"])]
    if full:
        lines = [x for path in servers for x in lines_of(path)]
        said.append(checks.log_size("game server", lines, facts["stats"][-1]["at"] - facts["marks"][0][0]))
        said.append(checks.log_size("API", lines_of(f"{out}/api.log"), stack.api_open))
        text = "\n".join(lines).encode()
        said.append(f"packed, the game server's log is {len(text) / len(gzip.compress(text)):.0f} times smaller")
    return [s for s in said if s]


def main():
    o = options()
    for path, what in ((os.path.join(o.build, "GameServer.x86_64"), "a Linux server build (Tools > Build > Linux Server, or BuildTools.BuildLinuxServer -map aldervale)"),
                       (os.path.join(API, "Api.exe"), "the API (dotnet build backend/Api)"), (os.path.join(o.postgres, "initdb.exe"), "the portable PostgreSQL (--postgres <folder>)")):
        if not os.path.exists(path):
            die(f"{what} is missing: {path}")
    if o.players < 2 or o.players > 22:
        die("2 to 22 players: the server has 24 places, and the admin and the one who floods need two")
    host = next((w[2] for w in map(str.split, wsl_text("ip", "route").splitlines()) if w[:2] == ["default", "via"]), None)
    if not host:
        die("WSL does not answer, or has no way to this PC")
    for address, port in ((host, o.api_port), ("127.0.0.1", o.db_port)):
        try:
            socket.create_server((address, port)).close()
        except OSError:
            die(f"port {port} is in use; it is not mine, so I leave it alone")

    out = os.path.abspath(o.out or tempfile.mkdtemp(prefix="zgz-rehearsal-"))
    if o.out:
        os.makedirs(out)  # must be new: this folder is deleted again
    stack = Stack(o, out, host)
    evening = facts = None
    ok = False
    all_end_with_me()
    print(f"The evening with {o.players} players, {o.zombies} zombies. Results: {out}", flush=True)
    try:
        stack.open_database()
        stack.start_api()
        check_the_way(host, o.api_port)
        env = {**os.environ, "GAMESERVER_SERVICE_TOKEN": stack.token, "ZGZ_PASSWORD": stack.password, "WSLENV": "GAMESERVER_SERVICE_TOKEN:ZGZ_PASSWORD"}
        evening = subprocess.Popen(
            ["wsl", "-u", "root", "-e", "python3", "-u", wsl_path(os.path.join(os.path.dirname(__file__), "evening.py")), "--build", wsl_path(o.build), "--out", wsl_path(out),
             "--api-host", host, "--api-port", str(o.api_port), "--port", str(o.port), "--players", str(o.players), "--zombies", str(o.zombies), "--play", str(o.play),
             "--away", str(o.away), f"--server-args={o.server_args}"],
            env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
        stack.serve(evening)
        try:
            with open(f"{out}/facts.json", encoding="utf-8") as f:
                facts = json.load(f)
        except OSError:
            raise RuntimeError("the evening left no results") from None
        books = {what: int(stack.sql(q)) for what, q in checks.BOOKS.items()}
        others = {what: json.loads(stack.sql(q)) for what, q in checks.OTHERS.items()}
        found = checks.judge(facts, books, others)
        ok = all(good for good, _, _ in found)
        report = [f"{'ok  ' if good else 'FAIL'}  {what}\n        {seen}" for good, what, seen in found]
        report += ["", checks.rush(facts), *sizes(out, facts, stack)]
        report += ["", "Bots show neither how smooth the game is on a weak laptop nor whether it is fun."]
        report.append(f"\nVERDICT: {'all ' + str(len(found)) + ' checks are well' if ok else str(sum(not g for g, _, _ in found)) + ' of ' + str(len(found)) + ' checks FAILED'}")
        print("\n" + "\n".join(report), flush=True)
        with open(f"{out}/result.txt", "w", encoding="utf-8") as f:
            f.write("\n".join(report) + "\n")
    except CannotStart as e:
        print(f"\ncannot start: {e}", flush=True)
        return 2
    except RuntimeError as e:
        print(f"\nVERDICT: the rehearsal did not run: {e}", flush=True)
    finally:
        if evening and evening.poll() is None:
            evening.stdin.close()  # tells the Linux half to end, with all it started
            try:
                evening.wait(30)
            except subprocess.TimeoutExpired:
                evening.kill()
        if not ok and facts and stack.has_database:
            stack.tool("pg_dump", "-h", "127.0.0.1", "-p", str(o.db_port), "-U", "postgres", "-f", f"{out}/database.sql", "rehearsal")
        stack.close()
        if ok and not o.keep:
            shutil.rmtree(out, ignore_errors=True)
        else:
            print(f"Logs and results are kept in {out}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
