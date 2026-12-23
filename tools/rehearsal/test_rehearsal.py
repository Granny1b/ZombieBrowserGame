#!/usr/bin/env python3
"""Tests of the verdicts: a good evening passes, and each thing that can go wrong turns its own check, and only that one.

  python -B tools/rehearsal/test_rehearsal.py
With a PostgreSQL at hand (ZGZ_REHEARSAL_PG=<folder with initdb, psql>, Windows) the questions to the database are asked too, of an evening
in which things were doubled and lost on purpose.
"""
import copy
import os
import subprocess
import sys
import tempfile
import time
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import checks  # noqa: E402
import stack  # noqa: E402

NAMES = [f"Evening{i:02d}" for i in range(1, 21)]


def good():
    marks = [(0, "opening"), (10, "doors"), (30, "play"), (100, "restart"), (130, "play2"), (160, "away"), (230, "again"), (260, "line"), (300, "admin"), (340, "flood"),
             (370, "last"), (400, "close")]
    stats = [{"at": t, "server": "server1", "seconds": 5, "clients": 20, "players": 20, "ticksPerS": 30.0, "p99": 4.0, "p50": 1.0, "max": 9.0,
              "items": {"problems": 0, "mismatches": 0, "internalErrors": 0}, "save": {}, "zombies": 500, "memMB": 500} for t in range(15, 400, 5)]
    facts = {"players": NAMES, "zombies": 500, "join": dict.fromkeys(NAMES, 9.0), "back": dict.fromkeys(NAMES, 12.0), "reload": {NAMES[-1]: 4.0}, "savedAgain": 9.0,
             "kicked": [NAMES[0]], "banned": [NAMES[1]], "kickedBack": {NAMES[0]: 5.0}, "bannedBack": {NAMES[1]: 5.0}, "banHeld": True, "floodCut": 8.0, "flooderNumbers": ["38", "39"],
             "atTheEnd": [20, 20], "missing": [], "marks": marks, "stats": stats, "events": [(99, "stored", "server1"), (350, "cut", "38"), (401, "stored", "server2")], "refused": [],
             "servers": 2, "problem": None}
    others = {"refusals": 0, "items": 900, "changes": 5000, "characters": [*NAMES, "Host", "Flooder"], "open": [], "ends": {"left": 60}, "held": {}}
    return facts, dict.fromkeys(checks.BOOKS, 0), others


def failed(facts, books, others):
    return [what for ok, what, _ in checks.judge(facts, books, others) if not ok]


class Verdicts(unittest.TestCase):
    def test_a_good_evening_passes(self):
        self.assertEqual(failed(*good()), [])

    def test_each_fault_turns_its_own_check(self):
        def stat(facts, at, **values):
            next(s for s in facts["stats"] if s["at"] == at).update(values)
        cases = {
            "all come at once": lambda f, b, o: f["join"].update({NAMES[3]: None}),
            "after a restart": lambda f, b, o: f["back"].update({NAMES[3]: 30.1}),
            "nobody is thrown out": lambda f, b, o: stat(f, 200, players=18),
            "who reloaded": lambda f, b, o: f.update(reload={NAMES[-1]: None}),
            "what happened meanwhile": lambda f, b, o: f.update(savedAgain=None),
            "nobody is lost on a line": lambda f, b, o: stat(f, 280, players=19),
            "a kick": lambda f, b, o: f.update(kicked=[], kickedBack={}),
            "a ban": lambda f, b, o: f.update(banHeld=False),
            "who floods": lambda f, b, o: f.update(floodCut=None),
            "nobody is missing": lambda f, b, o: o["characters"].remove(NAMES[7]),
            "no item is doubled": lambda f, b, o: b.update({next(iter(b)): 1}),
            "the server's own count": lambda f, b, o: stat(f, 200, items={"mismatches": 1}),
            "no save is refused": lambda f, b, o: o.update(refusals=1),
            "30 ticks": lambda f, b, o: stat(f, 200, ticksPerS=29.0),
            "p99": lambda f, b, o: stat(f, 200, p99=10.0),
            "no error": lambda f, b, o: f["events"].append((5, "trouble", "NullReferenceException")),
            "the evening ran": lambda f, b, o: f.update(problem="it broke"),
        }
        for what, spoil in cases.items():
            with self.subTest(what):
                evening = copy.deepcopy(good())
                spoil(*evening)
                wrong = failed(*evening)
                self.assertEqual(len(wrong), 1, wrong)
                self.assertTrue(wrong[0].startswith(what), wrong)
        self.assertEqual(len(cases), len(checks.judge(*good())) + 1)  # none was forgotten

    def test_a_cut_off_innocent_is_told(self):
        for cut in ((355, "cut", "7"), (50, "cut", "38"), (380, "cut", "12")):  # another one, the same number on the first server, and later on
            facts, books, others = good()
            facts["events"].append(cut)
            self.assertEqual(failed(facts, books, others), ["who floods is cut off, nobody else is, and the others play on"], cut)
        facts, books, others = good()
        facts["events"].append((365, "cut", "39"))  # it came back and flooded again
        self.assertEqual(failed(facts, books, others), [])

    def test_only_windows_that_touch_no_rush_are_judged(self):
        for at, judged in ((25, False), (35, True), (95, True), (105, False), (130, False), (140, True), (395, True)):
            facts, books, others = good()
            next(s for s in facts["stats"] if s["at"] == at)["p99"] = 50.0
            self.assertEqual(bool(failed(facts, books, others)), judged, at)
            self.assertEqual("50.0" in checks.rush(facts), not judged, at)  # and what is not judged is told

    def test_other_ways_to_fail(self):
        for spoil in (lambda f, o: f.update(missing=[NAMES[2]]), lambda f, o: f.update(atTheEnd=[]), lambda f, o: o.update(open=[NAMES[2]])):
            facts, books, others = good()
            spoil(facts, others)
            self.assertEqual(len(failed(facts, books, others)), 1)
        for spoil in (lambda f, o: f["events"].pop(0), lambda f, o: o.update(ends={"left": 59, "lost": 1})):
            facts, books, others = good()
            spoil(facts, others)
            self.assertTrue(failed(facts, books, others)[0].startswith("no save"))

    def test_an_evening_that_never_began_fails_everywhere_and_does_not_crash(self):
        facts = {"players": NAMES, "problem": "no server", "marks": [], "stats": [], "events": [], "refused": [], "servers": 1}
        others = {"refusals": 0, "items": 0, "changes": 0, "characters": [], "open": [], "ends": {}, "held": {}}
        ok = [what for good_, what, _ in checks.judge(facts, dict.fromkeys(checks.BOOKS, 0), others) if good_]
        self.assertEqual(ok, ["no error in the server's log"])
        self.assertEqual(checks.rush(facts), "")

    def test_the_rush_at_the_door_is_not_judged_but_told(self):
        facts, books, others = good()
        next(s for s in facts["stats"] if s["at"] == 20).update(p99=80.0, max=90.0)
        self.assertEqual(failed(facts, books, others), [])
        self.assertIn("80.0 ms", checks.rush(facts))

    def test_the_size_of_a_line_is_what_docker_writes(self):
        self.assertEqual(checks.docker_bytes('{"a":1}'), len(r'{"log":"{\"a\":1}\n","stream":"stdout","time":"2026-12-23T12:00:00.123456789Z"}') + 1)
        self.assertIn("100 MB last 24 h", checks.log_size("x", ["y" * (1000 - checks.docker_bytes(""))] * 100_000, 86400))


@unittest.skipUnless(os.environ.get("ZGZ_REHEARSAL_PG"), "ZGZ_REHEARSAL_PG is not set")
class Books(unittest.TestCase):
    """The columns that the questions use, and one fault for each question."""

    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        o = types.SimpleNamespace(postgres=os.environ["ZGZ_REHEARSAL_PG"], db_port=55610, api_port=5310)
        cls.stack = stack.Stack(o, cls.temp.name, "127.0.0.1")
        cls.stack.open_database()
        cls.stack.sql("""
            create table item_instances (id int, definition_id text, character_id int, stash_account_id int, world_run_id int, container text, slot int, quantity int,
                durability int, loaded_rounds int, loaded_ammo_id text, attachments text);
            create table item_audit (id serial, item_id int, definition_id text, reason text, from_id int, to_id int, quantity_before int default 0, quantity_after int default 0,
                durability_before int default 0, durability_after int default 0, loaded_rounds_before int default 0, loaded_rounds_after int default 0,
                loaded_ammo_before text, loaded_ammo_after text, attachments_after text, first bool default false, run_id int default 1, related_id int, from_owner text default 'character', at int default 0)""")

    @classmethod
    def tearDownClass(cls):
        cls.stack.close()
        cls.temp.cleanup()

    GOOD = """
        truncate item_instances, item_audit;
        insert into item_audit (item_id, definition_id, reason, from_owner, from_id, to_id, quantity_before, quantity_after, first, related_id) values
            (1, 'ammo.a', 'pickup', 'world', 1, 7, 30, 30, true, null), (1, 'ammo.a', 'split', 'character', 7, 7, 30, 20, false, 2),
            (2, 'ammo.a', 'split', 'none', null, 7, 0, 10, true, 1), (3, 'weapon.w', 'starter_kit', 'none', null, 7, 0, 1, true, null),
            (1, 'ammo.a', 'loaded', 'character', 7, 7, 20, 15, false, 3), (4, 'food.f', 'pickup', 'world', 1, 7, 1, 1, true, null),
            (4, 'food.f', 'used', 'character', 7, null, 1, 0, false, null), (2, 'ammo.a', 'pickup', 'character', 7, 7, 10, 14, false, 99),
            (5, 'ammo.a', 'starter_kit', 'none', null, 7, 0, 3, true, null), (5, 'ammo.a', 'move', 'character', 7, null, 3, 0, false, 2),
            (2, 'ammo.a', 'move', 'character', 7, 7, 14, 17, false, 5);
        insert into item_audit (item_id, definition_id, reason, from_id, to_id, quantity_before, quantity_after, loaded_rounds_after, loaded_ammo_after) values
            (3, 'weapon.w', 'loaded', 7, 7, 1, 1, 5, 'ammo.a');
        insert into item_instances values (1, 'ammo.a', 7, null, null, 'backpack', 0, 15, 0, 0, null, null), (2, 'ammo.a', 7, null, null, 'backpack', 1, 17, 0, 0, null, null),
            (3, 'weapon.w', 7, null, null, 'equipment', 0, 1, 0, 5, 'ammo.a', null);"""

    def ask(self, spoil=""):
        self.stack.sql(self.GOOD + spoil)
        return {what for what, q in checks.BOOKS.items() if self.stack.sql(q) != "0"}

    def test_a_clean_story(self):
        self.assertEqual(self.ask(), set())

    def test_a_part_of_a_stack_picked_up_into_a_new_one_is_no_fault(self):
        take = """insert into item_instances values (6, 'ammo.a', 7, null, null, 'backpack', 3, 8, 0, 0, null, null);
            update item_instances set quantity = 7 where id = 1;
            insert into item_audit (item_id, definition_id, reason, from_owner, from_id, to_id, quantity_before, quantity_after, first, related_id) values
            (6, 'ammo.a', 'pickup', 'none', null, 7, 0, 8, true, %s), (1, 'ammo.a', 'pickup', 'character', 7, 7, 15, 7, false, 6)"""
        self.assertEqual(self.ask(take % 1), set())
        self.assertIn("something made for another reason than loot, a new life or a part taken off", self.ask(take % "null"))  # out of nowhere

    def test_loot_of_which_a_part_fills_a_stack_and_the_rest_comes_along_is_no_fault(self):
        # Seen in the evening with published weapon numbers: 30 in the backpack, 60 on the ground; afterwards 60 and 30 in the backpack.
        take = """insert into item_instances values (6, 'ammo.a', 7, null, null, 'backpack', 3, %d, 0, 0, null, null);
            update item_instances set quantity = 45 where id = 1;
            insert into item_audit (item_id, definition_id, reason, from_owner, from_id, to_id, quantity_before, quantity_after, first, related_id, at) values
            (1, 'ammo.a', 'pickup', 'character', 7, 7, 15, 45, false, 6, 5), (6, 'ammo.a', 'pickup', 'world', 1, 7, 60, %d, true, 1, 5)"""
        self.assertEqual(self.ask(take % (30, 30)), set())
        for rest in (29, 31, 60):
            self.assertEqual(self.ask(take % (rest, rest)), {"a kind that grew or shrank by being moved"})

    def test_every_question_finds_its_fault(self):
        spoils = [
            "insert into item_instances values (9, 'ammo.a', 7, null, null, 'backpack', 5, 1, 0, 0, null, null)",
            "update item_instances set quantity = 30 where id = 1",
            "delete from item_instances where id = 2",
            "update item_audit set quantity_before = 25 where item_id = 1 and reason = 'split'",
            "update item_audit set quantity_after = 30 where item_id = 1 and reason = 'split'",
            "update item_audit set loaded_rounds_after = 6 where item_id = 3 and reason = 'loaded'",
            "update item_audit set reason = 'fired' where item_id = 3 and first",
            "update item_instances set slot = 1 where id = 1",
        ]
        self.assertEqual(len(spoils), len(checks.BOOKS))
        for spoil, what in zip(spoils, checks.BOOKS):
            with self.subTest(what):
                self.assertIn(what, self.ask(spoil))


@unittest.skipUnless(os.name == "nt", "needs Windows with WSL")
class TheWay(unittest.TestCase):
    """Programs that answer, refuse and keep silent, inside WSL: from there it looks the same as an API behind the firewall."""

    def ask(self, answer):
        serve = f"""
import socket, time
s = socket.create_server(("127.0.0.1", 0)); print(s.getsockname()[1], flush=True)
c, _ = s.accept(); c.recv(9999); {answer}"""
        program = subprocess.Popen(["wsl", "-u", "root", "-e", "timeout", "20", "python3", "-u", "-c", serve], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, text=True)
        try:
            stack.check_the_way("127.0.0.1", int(program.stdout.readline()))
        finally:
            program.kill()
            program.wait()
            program.stdout.close()

    def test_an_api_that_answers_is_enough(self):
        self.ask('c.sendall(b"HTTP/1.1 200 OK\\r\\nContent-Length: 2\\r\\nConnection: close\\r\\n\\r\\nok"); c.close()')

    def test_no_answer_names_the_program_and_the_firewall(self):
        for answer in ("time.sleep(15)", "c.close()", 'c.sendall(b"HTTP/1.1 503 No\\r\\nContent-Length: 0\\r\\n\\r\\n"); c.close()'):
            with self.subTest(answer), self.assertRaises(stack.CannotStart) as told:
                begun = time.monotonic()
                self.ask(answer)
            self.assertLess(time.monotonic() - begun, 15)
            self.assertIn(os.path.join(stack.API, "Api.exe"), str(told.exception))
            self.assertIn("Windows Firewall", str(told.exception))

    def test_nobody_listens(self):
        with self.assertRaises(stack.CannotStart):
            stack.check_the_way("127.0.0.1", 9)


if __name__ == "__main__":
    unittest.main()
