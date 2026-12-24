#!/usr/bin/env python3
"""Tests of our own shell scripts, with a stand-in for Docker and for the game (ADR 043). On Linux or in WSL, from the repo root:

  python3 -B infra/tests/test_scripts.py
"""
import glob
import gzip
import json
import os
import signal
import subprocess
import tempfile
import time
import unittest

INFRA = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# Knows one container per service, <service> is its log and <service>.box "<id> <running> <created> <finished>", and answers `logs`
# as Docker does: lines from --since on, up to --until. "restarts" is "<count> <started>". What it is asked goes to the file "asked".
DOCKER = r"""#!/usr/bin/env python3
import datetime, os, sys, time
home, a = os.environ["FAKE_DOCKER"], sys.argv[1:]
def when(s): return datetime.datetime.fromisoformat(s.replace("Z", "+00:00")).timestamp()
def now(): return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")
def there(name): return os.path.exists(f"{home}/{name}")
def box(service): return open(f"{home}/{service}.box").read().split()
def put(service, *facts): open(f"{home}/{service}.box", "w").write(" ".join(facts))
if a[0] == "compose" and a[1] == "--profile": del a[1:3]
open(f"{home}/asked", "a").write(" ".join(a[:2]) + "\n")
if a[:3] == ["compose", "ps", "-aq"]:
    if there("no-compose"): sys.exit("no configuration file provided")
    if there(a[3]): print(box(a[3])[0])
elif a[:2] == ["compose", "ps"]:
    print("gameserver-1\nbots\npostgres")
elif a[:2] == ["compose", "stop"]:
    if there("will-not-stop"): sys.exit("cannot stop")
    open(f"{home}/{a[2]}", "a").write(now() + " everything is stored; the server ends\n")
    b = box(a[2]); put(a[2], b[0], "false", b[2], now())
elif a[:2] == ["compose", "up"]:
    os.rename(f"{home}/gameserver-1", f"{home}/thrown-away")
    open(f"{home}/gameserver-1", "w").close()  # a new container: an empty log
    put("gameserver-1", "new-" + box("gameserver-1")[0], "true", now(), "0001-01-01T00:00:00Z")
elif a[0] == "inspect" and "RestartCount" in a[2]:
    print(open(f"{home}/restarts").read())
elif a[0] == "inspect":
    print(*next(b for b in (box(f[:-4]) for f in os.listdir(home) if f.endswith(".box")) if b[0] == a[-1])[1:])
elif a[0] == "logs":
    if there("slow"): time.sleep(300)
    service = next(f[:-4] for f in os.listdir(home) if f.endswith(".box") and box(f[:-4])[0] == a[-1])
    since = float(a[a.index("--since") + 1]) if "--since" in a else 0
    until = float(a[a.index("--until") + 1]) if "--until" in a else 1e12
    for line in open(f"{home}/{service}"):
        if since <= when(line.split()[0]) < until: sys.stdout.write(line)
    if there("broken"): sys.exit(1)
else: sys.exit(9)
"""


def at(seconds):
    return time.strftime("%Y-%m-%dT%H:%M:%S", time.gmtime(seconds)) + ".5Z"


class KeepLogs(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.home = self.temp.name
        os.mkdir(f"{self.home}/bin")
        self.write("bin/docker", DOCKER)
        os.chmod(f"{self.home}/bin/docker", 0o755)
        self.env = {**os.environ, "PATH": f"{self.home}/bin:{os.environ['PATH']}", "FAKE_DOCKER": self.home, "HOME": self.home}
        self.env.pop("LOGS_DIR", None)
        self.now = int(time.time())
        self.box("gameserver-1", "one")
        self.lines = [f"{at(self.now - 7200 + i * 5)} line {i}\n" for i in range(1430)]  # until 50 s ago
        self.write("gameserver-1", "".join(self.lines))

    def tearDown(self):
        self.temp.cleanup()

    def write(self, name, text):
        with open(f"{self.home}/{name}", "w") as f:
            f.write(text)

    def box(self, service, name, created=7200):
        self.write(f"{service}.box", f"{name} true {at(self.now - created)} 0001-01-01T00:00:00Z")

    def last_copy(self, service, ago, name="one", seen=1, ended=0):
        """As if the last copy had been made that many seconds ago."""
        os.makedirs(f"{self.home}/logs/zombiegrandz", exist_ok=True)
        self.write(f"logs/zombiegrandz/.until-{service}", f"{self.now - ago} {name} {seen} {ended}\n")

    def add(self, *lines):
        self.lines += lines
        self.write("gameserver-1", "".join(self.lines))

    def run_it(self, *args):
        return subprocess.run(["bash", f"{INFRA}/scripts/keep-logs.sh", "--compose-dir", self.home, *args], env=self.env, capture_output=True, text=True)

    def files(self, service="*"):
        return sorted(glob.glob(f"{self.home}/logs/zombiegrandz/zgz-{service}.log.gz"), key=os.path.getmtime)

    def kept(self):
        return "".join(gzip.open(f, "rt").read() for f in self.files("gameserver-1-*"))

    def test_two_runs_together_have_every_line_once(self):
        self.assertEqual(self.run_it().returncode, 0)
        self.assertEqual(self.kept(), "".join(self.lines))
        time.sleep(2.1)
        self.add(f"{at(int(time.time()) - 1)} later\n")
        time.sleep(1.1)
        done = self.run_it()
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(len(self.files()), 2)
        self.assertEqual(self.kept(), "".join(self.lines))

    def test_only_the_owner_can_read_them(self):
        self.run_it()
        self.assertEqual(os.stat(f"{self.home}/logs/zombiegrandz").st_mode & 0o777, 0o700)
        self.assertEqual([os.stat(f).st_mode & 0o777 for f in self.files()], [0o600])

    def test_a_service_without_a_container_is_no_fault(self):
        done = self.run_it("--service", "bots")
        self.assertEqual((done.returncode, self.files()), (0, []))
        self.assertIn("has no container", done.stdout)

    def test_a_failing_compose_is_an_error_and_not_a_service_without_a_container(self):
        self.write("no-compose", "")
        done = self.run_it()
        self.assertEqual((done.returncode, self.files()), (1, []))
        self.assertIn("'docker compose ps' failed", done.stderr)
        self.assertNotIn("nothing to keep", done.stdout)

    def test_lines_that_docker_threw_away_are_told(self):
        self.last_copy("gameserver-1", 7100)
        self.lines = self.lines[500:]
        self.add()
        done = self.run_it()
        self.assertEqual(done.returncode, 1)
        self.assertIn("Docker had thrown it away", done.stderr)
        self.assertEqual(self.kept(), "".join(self.lines))  # what was left is kept all the same
        time.sleep(1.1)
        self.assertEqual(self.run_it().returncode, 0)  # and it is told once

    def test_a_restart_of_the_same_container_hides_no_loss(self):
        self.last_copy("gameserver-1", 7100)
        self.lines = self.lines[500:]
        self.add()
        self.write("gameserver-1.box", f"one true {at(self.now - 7200)} {at(self.now - 4702)}")  # stopped, and started again
        self.assertIn("Docker had thrown it away", self.run_it().stderr)

    def test_nothing_is_lost_while_docker_still_has_a_line_from_before(self):
        self.last_copy("gameserver-1", 3000)
        self.lines = self.lines[500:]
        self.add()
        done = self.run_it()
        self.assertEqual(done.returncode, 0, done.stderr)

    def test_the_first_copy_of_a_game_server_tells_what_is_gone_already(self):
        self.lines = self.lines[500:]
        self.add()
        done = self.run_it()
        self.assertEqual(done.returncode, 1)
        self.assertIn("is lost", done.stderr)

    def test_another_container_means_that_the_old_ones_last_lines_are_lost(self):
        for service in ("gameserver-1", "proxy"):
            self.last_copy(service, 5000, name="old")
            self.box(service, "new-" + service, created=4000)
            self.write(service, "".join(self.lines[-600:]))
        done = self.run_it()
        self.assertEqual(done.returncode, 1)
        self.assertEqual(done.stderr.count("made anew"), 2, done.stderr)
        self.assertEqual(self.kept(), "".join(self.lines[-600:]))
        time.sleep(1.1)
        self.assertEqual(self.run_it().returncode, 0)

    def test_silence_of_the_proxy_is_no_loss_but_a_gap_is(self):
        self.box("proxy", "p")
        self.write("proxy", "".join(self.lines[-100:]))
        self.last_copy("proxy", 5000, name="p", seen=0)  # it had never written anything
        done = self.run_it("--service", "proxy")
        self.assertEqual(done.returncode, 0, done.stderr)
        self.last_copy("proxy", 5000, name="p", seen=1)  # it had, and that is no longer there
        done = self.run_it("--service", "proxy")
        self.assertEqual(done.returncode, 1)
        self.assertIn("Docker had thrown it away", done.stderr)
        self.write("proxy", "".join([self.lines[0], *self.lines[-100:]]))  # it had, it is there, and then came a long silence
        self.last_copy("proxy", 5000, name="p", seen=1)
        self.assertEqual(self.run_it("--service", "proxy").returncode, 0)

    def test_a_silent_service_that_never_wrote_makes_no_file(self):
        self.box("proxy", "p")
        self.write("proxy", "")
        self.assertEqual((self.run_it("--service", "proxy").returncode, self.files()), (0, []))
        with open(f"{self.home}/logs/zombiegrandz/.until-proxy") as f:
            self.assertRegex(f.read(), r"^\d+ p 0 0\n$")

    def test_a_damaged_memory_is_told(self):
        self.last_copy("gameserver-1", 100, name="$(id)")
        done = self.run_it()
        self.assertEqual((done.returncode, self.files()), (1, []))
        self.assertIn("is damaged", done.stderr)

    def test_the_folder_stays_below_a_gigabyte(self):
        folder = f"{self.home}/logs/zombiegrandz"
        os.makedirs(folder)

        def name(days, what="proxy"):
            return f"zgz-{what}-start-{time.strftime('%Y%m%dT%H%M%SZ', time.gmtime(self.now - days * 86400))}.log.gz"
        sizes = {name(4): 400, name(3, "api"): 400, name(2): 400, name(1): 400, "notes.log.gz": 100}  # MB, holes on the disk
        for n, mb in sizes.items():
            with open(f"{folder}/{n}", "wb") as f:
                f.truncate(mb * 1000 * 1000)
        done = self.run_it()
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual([n for n in sizes if os.path.exists(f"{folder}/{n}")], [name(2), name(1), "notes.log.gz"])
        self.assertEqual(self.kept(), "".join(self.lines))
        self.assertLess(sum(os.path.getsize(f"{folder}/{n}") for n in os.listdir(folder)), 1000 * 1000 * 1000)

    def test_a_full_disk_stops_the_packing(self):
        self.write("bin/df", "#!/bin/bash\necho Filesystem\necho disk 9999999 8000001 1999998 81% /\n")
        os.chmod(f"{self.home}/bin/df", 0o755)
        done = self.run_it()
        self.assertEqual((done.returncode, self.files()), (1, []))
        self.assertIn("nothing was packed", done.stderr)
        self.assertFalse(os.path.exists(f"{self.home}/asked"))  # Docker was not even asked
        self.write("bin/df", "#!/bin/bash\necho Filesystem\necho disk 9999999 7999999 2000000 80% /\n")
        self.assertEqual(self.run_it().returncode, 0)

    def test_what_a_hard_kill_left_goes_and_nothing_else(self):
        folder = f"{self.home}/logs/zombiegrandz"
        os.makedirs(folder)
        ours, other = "zgz-api-start-20260101T000000Z.log.gz.partial", "zgz-notes.partial"
        for n in (ours, other):
            open(f"{folder}/{n}", "w").close()
        self.write("no-compose", "")  # before the first copy, so also when none is made
        self.run_it()
        self.assertEqual((os.path.exists(f"{folder}/{ours}"), os.path.exists(f"{folder}/{other}")), (False, True))

    def test_a_failed_copy_leaves_nothing_and_is_made_up_for(self):
        self.write("broken", "")
        self.assertEqual(self.run_it().returncode, 1)
        self.assertEqual(os.listdir(f"{self.home}/logs/zombiegrandz"), [".lock"])
        os.remove(f"{self.home}/broken")
        self.assertEqual(self.run_it().returncode, 0)
        self.assertEqual(self.kept(), "".join(self.lines))

    def test_old_copies_go_and_nothing_else(self):
        self.run_it()
        folder = f"{self.home}/logs/zombiegrandz"

        def name(days, what="gameserver-1"):
            t = time.strftime("%Y%m%dT%H%M%SZ", time.gmtime(self.now - days * 86400))
            return f"zgz-{what}-start-{t}.log.gz"
        old, young, other = name(15), name(13), "zgz-notes-of-the-owner.log.gz"
        for n in (old, name(20, "api"), young, other):
            open(f"{folder}/{n}", "w").close()
        self.run_it()
        self.assertFalse(os.path.exists(f"{folder}/{old}") or os.path.exists(f"{folder}/{name(20, 'api')}"))
        self.assertTrue(os.path.exists(f"{folder}/{young}") and os.path.exists(f"{folder}/{other}"))

    def test_nonsense_is_refused(self):
        for args in (["--days", "0"], ["--days", "x"], ["--service", "../x"], ["--what"]):
            self.assertEqual(self.run_it(*args).returncode, 1, args)
        self.assertEqual(self.files(), [])

    def deploy(self, **more):
        repo = f"{self.home}/repo"
        os.makedirs(f"{repo}/infra/gameserver/builds")
        os.symlink(f"{INFRA}/scripts", f"{repo}/infra/scripts")
        open(f"{repo}/infra/docker-compose.yml", "w").close()
        # The real script finds the compose folder next to itself: through the link that is this repository, which the stand-in ignores.
        return subprocess.run(["bash", f"{repo}/infra/scripts/gameserver-release.sh", "--repo", repo, "restart"], env={**self.env, **more}, capture_output=True, text=True)

    def steps(self):
        with open(f"{self.home}/asked") as f:
            return [line.strip() for line in f if line.split()[-1] in ("stop", "up", "--timestamps")]

    def test_a_deploy_stops_packs_and_recreates(self):
        done = self.deploy()
        self.assertEqual((done.returncode, done.stderr), (0, ""))
        self.assertEqual(self.steps()[0], "compose stop")
        self.assertEqual(self.steps()[-1], "compose up")
        with open(f"{self.home}/thrown-away") as f:
            log = f.read()
        self.assertIn("everything is stored; the server ends", log)
        self.assertEqual(self.kept(), log)  # to the very last line
        time.sleep(1.1)
        after = self.run_it()  # the new container is no surprise: the old one's log is complete
        self.assertEqual((after.returncode, after.stderr), (0, ""))

    def test_nothing_that_fails_before_keeps_the_new_version_from_starting(self):
        for fault in ("no-compose", "broken", "will-not-stop"):
            with self.subTest(fault):
                self.tearDown()
                self.setUp()
                self.write(fault, "")
                done = self.deploy()
                self.assertEqual(done.returncode, 0, done.stderr)
                self.assertIn("WARNING", done.stderr)
                self.assertEqual(self.steps()[-1], "compose up")

    def test_a_slow_packing_is_ended(self):
        self.write("slow", "")
        self.write("bin/timeout", '#!/bin/bash\n[[ "$1 $2 $3" == "-k 10 60" ]] || exit 9\nshift 3\nexec /usr/bin/timeout -k 1 3 "$@"\n')  # the same, sooner
        os.chmod(f"{self.home}/bin/timeout", 0o755)
        begun = time.monotonic()
        done = self.deploy()
        self.assertLess(time.monotonic() - begun, 20)
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertIn("could not be kept completely", done.stderr)
        self.assertEqual(self.steps()[-1], "compose up")

    def test_a_lost_connection_does_not_leave_the_server_stopped(self):
        self.write("bin/bash", '#!/bin/bash\n[[ "$1" != *keep-logs.sh ]] || kill -HUP "$(cat "$FAKE_DOCKER/deploy.pid")"\nexec /bin/bash "$@"\n')
        os.chmod(f"{self.home}/bin/bash", 0o755)
        repo = f"{self.home}/repo"
        os.makedirs(f"{repo}/infra/gameserver/builds")
        os.symlink(f"{INFRA}/scripts", f"{repo}/infra/scripts")
        open(f"{repo}/infra/docker-compose.yml", "w").close()
        subprocess.run(["/bin/bash", "-c", f'echo $$ > "$FAKE_DOCKER/deploy.pid"; exec /bin/bash "{repo}/infra/scripts/gameserver-release.sh" --repo "{repo}" restart'],
                       env=self.env, capture_output=True, text=True)
        self.assertEqual((self.steps()[0], self.steps()[-1]), ("compose stop", "compose up"))


class OpsSnapshot(unittest.TestCase):
    """Only what Docker says about a game server that was started again (ADR 022, the crash alert)."""
    setUp, tearDown, write, box = KeepLogs.setUp, KeepLogs.tearDown, KeepLogs.write, KeepLogs.box

    def again(self, count, ago, *before):
        """The entry of gameserver-1 when it was started again that many seconds ago, after these last words."""
        self.write("restarts", f"{count} {at(self.now - ago)[:-1]}23456789Z")
        self.write("gameserver-1", "".join(f"{at(self.now - ago - 2)} {line}\n" for line in before) + f"{at(self.now - ago + 1)} [gameserver] starting build x\n")
        done = subprocess.run(["bash", f"{INFRA}/scripts/ops-snapshot.sh", "--compose-dir", self.home, "--print"], env=self.env, capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stderr)
        host = json.loads(done.stdout)
        self.errors = [e for e in host["errors"] if e.startswith("restarts")]
        return next(c for c in host["containers"] if c["service"] == "gameserver-1")

    def test_a_crash_is_told_from_a_planned_restart(self):
        crash = self.again(3, 600, "NullReferenceException")
        self.assertEqual((crash["restarts"], crash["startedAt"], crash["endedWell"]), (3, at(self.now - 600)[:-3] + "Z", False))
        self.assertFalse(self.again(3, 600, "NOT everything could be stored; the server ends")["endedWell"])
        self.assertTrue(self.again(4, 600, "[Join] everything is stored; the server ends")["endedWell"])
        self.assertEqual(self.errors, [])

    def test_a_planned_restart_stays_one_when_its_last_words_are_gone(self):
        def snapshot():
            done = subprocess.run(["bash", f"{INFRA}/scripts/ops-snapshot.sh", "--compose-dir", self.home, "--out", f"{self.home}/out"], env=self.env, capture_output=True, text=True)
            self.assertEqual(done.returncode, 0, done.stderr)
            with open(f"{self.home}/out/host.json") as f:
                return next(c for c in json.load(f)["containers"] if c["service"] == "gameserver-1")

        self.again(4, 600, "[Join] everything is stored; the server ends")
        self.assertTrue(snapshot()["endedWell"])
        self.write("gameserver-1", "")
        self.assertTrue(snapshot()["endedWell"])
        self.write("restarts", f"5 {at(self.now - 300)[:-1]}23456789Z")  # another restart, of which nothing is left
        self.assertNotIn("restarts", snapshot())

    def test_no_restart_or_an_old_one_says_nothing(self):
        for count, ago in ((0, 600), (3, 86500)):
            self.assertNotIn("restarts", self.again(count, ago, "x"))
            self.assertEqual(self.errors, [])

    def test_docker_that_does_not_answer_is_an_error_and_no_crash(self):
        self.write("broken", "")
        self.assertNotIn("restarts", self.again(3, 600, "x"))
        self.assertEqual(len(self.errors), 1)


class RunBots(unittest.TestCase):
    def test_each_bot_has_its_number(self):
        with tempfile.TemporaryDirectory() as home:
            with open(f"{home}/game", "w") as f:
                f.write('#!/usr/bin/env bash\necho "args: $*"\nsleep 60\n')
            os.chmod(f"{home}/game", 0o755)
            env = {**os.environ, "GAMESERVER_EXE": f"{home}/game", "BOT_COUNT": "11", "BOT_START_DELAY": "0", "BOT_ARGS": "-account Bot{n} -x {n}{n} {m} $n"}
            with open(f"{home}/out", "w") as out:
                bots = subprocess.Popen(["bash", f"{INFRA}/gameserver/run-bots.sh", "-last", "{n}"], env=env, stdout=out, stderr=out, start_new_session=True)
                time.sleep(2)
                os.killpg(bots.pid, signal.SIGTERM)
                bots.wait(10)
            with open(f"{home}/out") as out:
                text = out.read()
        for n in (1, 2, 11):
            self.assertIn(f"[bot-{n:02d}] args: -batchmode -nographics -logFile - -bot -connect ws://gameserver-1:7770 -account Bot{n} -x {n}{n} {{m}} $n -last {n}\n", text)
        self.assertEqual(text.count("args:"), 11)

    def test_no_extra_arguments_still_work(self):
        with tempfile.TemporaryDirectory() as home:
            with open(f"{home}/game", "w") as f:
                f.write('#!/usr/bin/env bash\necho "args: $*"\nsleep 60\n')
            os.chmod(f"{home}/game", 0o755)
            env = {**os.environ, "GAMESERVER_EXE": f"{home}/game", "BOT_COUNT": "1", "BOT_ARGS": ""}
            done = subprocess.run(["timeout", "-s", "TERM", "2", "bash", f"{INFRA}/gameserver/run-bots.sh"], env=env, capture_output=True, text=True)
        self.assertIn("args: -batchmode -nographics -logFile - -bot -connect ws://gameserver-1:7770\n", done.stdout)


if __name__ == "__main__":
    unittest.main()
