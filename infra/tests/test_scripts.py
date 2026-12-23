#!/usr/bin/env python3
"""Tests of our own shell scripts, with a stand-in for Docker and for the game (ADR 043). On Linux or in WSL, from the repo root:

  python3 -B infra/tests/test_scripts.py
"""
import glob
import gzip
import os
import signal
import subprocess
import tempfile
import time
import unittest

INFRA = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# Knows one container per service, and answers `logs` as Docker does: lines from --since on, up to --until.
DOCKER = r'''#!/usr/bin/env python3
import datetime, os, sys
home, a = os.environ["FAKE_DOCKER"], sys.argv[1:]
def when(s): return datetime.datetime.fromisoformat(s.replace("Z", "+00:00")).timestamp()
if a[:3] == ["compose", "ps", "-aq"]:
    if os.path.exists(f"{home}/{a[3]}"): print("box-" + a[3])
elif a[:2] == ["compose", "ps"]:
    print("gameserver-1\nbots\npostgres")
elif a[:2] == ["compose", "up"]:
    open(f"{home}/gameserver-1", "w").close()  # a new container: an empty log
elif a[0] == "inspect":
    print(open(f"{home}/started").read())
elif a[0] == "logs":
    since = float(a[a.index("--since") + 1]) if "--since" in a else 0
    until = float(a[a.index("--until") + 1])
    for line in open(f"{home}/{a[-1][4:]}"):
        if since <= when(line.split()[0]) < until: sys.stdout.write(line)
    if os.path.exists(f"{home}/broken"): sys.exit(1)
else: sys.exit(9)
'''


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
        self.write("started", at(self.now - 7200))
        self.lines = [f"{at(self.now - 7200 + i * 5)} line {i}\n" for i in range(1430)]  # until 50 s ago
        self.write("gameserver-1", "".join(self.lines))

    def tearDown(self):
        self.temp.cleanup()

    def write(self, name, text):
        with open(f"{self.home}/{name}", "w") as f:
            f.write(text)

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
        self.write("started", at(self.now - 7200))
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

    def test_lines_that_docker_threw_away_are_told(self):
        self.run_it()
        until = f"{self.home}/logs/zombiegrandz/.until-gameserver-1"
        with open(until, "w") as f:
            f.write(str(self.now - 7200 + 100))  # the last copy was long ago
        self.lines = self.lines[500:]
        self.add()
        done = self.run_it()
        self.assertEqual(done.returncode, 1)
        self.assertIn("is lost", done.stderr)
        self.assertEqual(len(self.files()), 2)  # what was left is kept all the same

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

    def test_a_deploy_packs_the_log_before_the_container_goes(self):
        repo = f"{self.home}/repo"
        os.makedirs(f"{repo}/infra/gameserver/builds")
        os.symlink(f"{INFRA}/scripts", f"{repo}/infra/scripts")
        open(f"{repo}/infra/docker-compose.yml", "w").close()
        # The real script finds the compose folder next to itself: through the link that is this repository, which the stand-in ignores.
        done = subprocess.run(["bash", f"{repo}/infra/scripts/gameserver-release.sh", "--repo", repo, "restart"], env=self.env, capture_output=True, text=True)
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(self.kept(), "".join(self.lines))
        self.assertEqual(os.path.getsize(f"{self.home}/gameserver-1"), 0)  # and then the container was replaced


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
