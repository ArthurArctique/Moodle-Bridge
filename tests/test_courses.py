"""Nouveaux cours : suivis d'office ou en attente d'une réponse, sans jamais contredire l'utilisateur."""

import contextlib
import io
import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

import moodle_bridge  # noqa: E402
from mb import api, config, courses, credentials, sync, util, wizard  # noqa: E402
from test_bridge import FakeClient, make_env, quiet  # noqa: E402

DAY = 86400
GENO = {"id": 99, "shortname": "GENO", "fullname": "Génomique"}


class Semester(FakeClient):
    """Le cours 10 à l'installation ; le cours 99, avec un document, apparaît quand `enrolled` le contient."""

    def __init__(self):
        super().__init__()
        self.enrolled = [{"id": 10, "shortname": "M1_TST", "fullname": "TST - Cours de test"}]
        self.add_file(901, "Cours 1.pdf", b"GENO", section="CM")
        self.new_sections, self.sections = self.sections, []
        self.during = None  # ce qui arrive pendant un passage

    def call(self, function, **params):
        if function == "core_enrol_get_users_courses":
            return self.enrolled
        if function == "core_course_get_contents":
            return self.new_sections if params["courseid"] == 99 else self.sections
        return super().call(function, **params)

    def download(self, fileurl, dest, expected_size=None):
        if self.during:
            self.during()
        return super().download(fileurl, dest, expected_size)


class NewCoursesTests(unittest.TestCase):
    def setUp(self):
        self.client = Semester()

    def env(self, **extra):
        self.tmp, self.cfg = make_env(**extra)
        sync.run(self.cfg, self.client, log=quiet)
        self.client.enrolled = [*self.client.enrolled, GENO]

    def raw(self):
        return json.loads(self.cfg.path.read_text("utf-8"))

    def passes(self, **options):
        return sync.run(self.cfg, self.client, log=quiet, **options)

    def recent(self, days=0):
        rows = courses.recent(self.cfg, sync.load_state(self.cfg.state_path), int(time.time()) + days * DAY)
        return [(row["id"], row["status"], row["folder"]) for row in rows]

    def test_waits_for_an_answer(self):
        self.env()
        before = self.raw()
        report = self.passes()
        self.assertEqual((report["added"], report["unconfigured"]), ([], {99: "GENO"}))
        self.assertEqual([c["id"] for c in report["discovered"]], [99])
        self.assertEqual(self.passes()["discovered"], [])  # signalé une seule fois
        self.assertEqual((self.client.downloads, self.raw()), (0, before))
        self.assertEqual(self.recent(days=30), [(99, "waiting", None)])  # tant qu'il n'a pas de réponse

    def test_followed_in_the_same_pass(self):
        self.env(add_new_courses=True, default_mode="mirror", overrides={"x": "y"})
        before = self.raw()
        report = self.passes()
        self.assertEqual([c["id"] for c in report["added"]], [99])
        self.assertEqual((report["discovered"], report["unconfigured"]), ([], {}))
        # À côté des autres cours, et seul ce cours change dans la configuration
        self.assertEqual((self.tmp / "Cours/GENO/CM/Cours 1.pdf").read_bytes(), b"GENO")
        added = {"dest": "Cours/GENO", "code": "GENO", "mode": "mirror", "name": "Génomique"}
        self.assertEqual(self.raw(), {**before, "courses": {**before["courses"], "99": added}})
        self.assertEqual(self.recent(), [(99, "followed", "Cours/GENO")])
        self.assertEqual(self.passes()["added"], [])
        self.assertEqual(self.recent(days=8), [])
        self.passes()
        state = sync.load_state(self.cfg.state_path)
        state["new_courses"]["99"] -= 8 * DAY
        sync.save_state(self.cfg.state_path, state, self.cfg.env_root)
        self.passes()
        self.assertEqual(sync.load_state(self.cfg.state_path)["new_courses"], {})

    def test_waiting_course_is_followed_once_the_setting_is_on(self):
        self.env()
        self.passes()
        state = sync.load_state(self.cfg.state_path)
        state["new_courses"]["99"] -= 30 * DAY
        sync.save_state(self.cfg.state_path, state, self.cfg.env_root)
        courses.edit(self.cfg, lambda data: data.update(add_new_courses=True))
        self.assertEqual([c["id"] for c in self.passes()["added"]], [99])
        self.assertTrue(self.raw()["add_new_courses"])
        self.assertEqual(self.recent(), [(99, "followed", "Cours/GENO")])  # signalé une semaine à partir de maintenant

    def test_dry_run_writes_nothing(self):
        self.env(add_new_courses=True, default_mode="mirror")
        before, state = self.raw(), self.cfg.state_path.read_bytes()
        report = self.passes(dry_run=True)
        self.assertEqual(report["decisions"]["99/901/Cours 1.pdf"]["dest_dir"], "CM")
        self.assertEqual((self.raw(), self.cfg.state_path.read_bytes()), (before, state))
        self.assertFalse((self.tmp / "Cours/GENO").exists())

    def test_failed_pass_adds_nothing(self):
        self.env(add_new_courses=True)
        before = self.raw()
        with mock.patch.object(self.client, "download", side_effect=api.TokenError("invalidtoken", "refusé")):
            self.assertRaises(api.TokenError, self.passes)
        self.assertEqual(self.raw(), before)
        self.cfg = config.load(self.cfg.path)
        self.cfg.cache_dir = self.tmp / "cache"
        self.assertEqual([c["id"] for c in self.passes()["added"]], [99])

    def test_ignored_course_never_comes_back(self):
        self.env(add_new_courses=True, default_mode="mirror")
        self.passes()
        folder = self.raw()["courses"]["99"]
        courses.ignore(self.cfg, [GENO])
        self.assertEqual(self.raw()["courses"]["99"], {**folder, "skip": True})
        self.assertEqual(self.recent(), [(99, "ignored", None)])
        self.assertEqual(self.passes()["added"], [])
        self.assertTrue((self.tmp / "Cours/GENO/CM/Cours 1.pdf").exists())  # ce qui est rangé reste
        self.assertTrue(self.cfg.is_skipped(99))
        courses.follow(self.cfg, [GENO])
        self.assertEqual(self.raw()["courses"]["99"], folder)

    def test_answer_given_during_the_pass_wins(self):
        self.env(add_new_courses=True)
        elsewhere = config.load(self.cfg.path)  # l'application, dans un autre processus
        self.client.during = lambda: courses.ignore(elsewhere, [GENO])
        self.passes()
        self.assertTrue(self.raw()["courses"]["99"]["skip"])
        self.assertTrue(self.cfg.is_skipped(99))

    def test_folders(self):
        existing = {"1": {"dest": "Matieres/GNF/"}, "2": {"dest": "Matieres/Bio", "code": "ABC"}, "3": {"dest": "Divers"},
                    "4": {"skip": True, "name": "Sport"}}
        found = [{"id": i, "shortname": name, "fullname": name} for i, name in
                 ((1, "GNF"), (4, "SPORT"), (5, "gnf"), (6, "ABC"), (7, "X / Y"), (8, None))]
        found[-1]["fullname"] = "Vie étudiante"
        result = courses.entries(found, "classify", existing, exclude=[7])
        self.assertEqual({key: result[key] for key in existing}, existing)
        self.assertEqual([result[key]["dest"] for key in ("5", "6", "8")],
                         ["Matieres/gnf-2", "Matieres/ABC-2", "Matieres/Vie-étudiante"])
        self.assertEqual(result["7"], {"skip": True, "name": "X / Y"})


class CommandTests(unittest.TestCase):
    """La commande `courses` telle que l'application l'appelle, et les notifications d'un passage."""

    def setUp(self):
        self.client = Semester()
        self.tmp, self.cfg = make_env({"10": {"dest": "TST", "code": "TST", "mode": "mirror"}}, notify=True)
        self.shown = []
        for patch in (mock.patch.object(config.system, "cache_root", return_value=self.tmp / "cache"),
                      mock.patch.object(config.system, "data_root", return_value=self.tmp / "data"),
                      mock.patch.object(util, "notify", lambda *args: self.shown.append(args[1:])),
                      mock.patch.object(moodle_bridge, "make_client", lambda cfg: self.client)):
            patch.start()
            self.addCleanup(patch.stop)

    def run_cli(self, *argv):
        self.shown.clear()
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = moodle_bridge.main([argv[0], "--config", str(self.cfg.path), *argv[1:]])
        return code, out.getvalue()

    def conf(self, courseid="99"):
        return json.loads(self.cfg.path.read_text("utf-8"))["courses"].get(courseid)

    def test_a_single_notification(self):
        self.run_cli("sync", "--quiet")
        self.client.enrolled = [*self.client.enrolled, GENO]
        self.run_cli("sync", "--quiet")
        self.assertEqual(self.shown, [("Nouveau(x) cours, pas encore suivi(s) : Génomique",)])
        self.run_cli("sync", "--quiet")
        self.assertEqual(self.shown, [])
        self.run_cli("courses", "--auto", "on")
        with mock.patch.object(sync, "run", wraps=sync.run) as passes:
            self.run_cli("sync", "--quiet")
        self.assertEqual(passes.call_count, 1)
        self.assertEqual(self.shown, [("1 nouveau(x) fichier(s) : GENO (1)", "Nouveau(x) cours suivi(s) : Génomique")])
        self.run_cli("sync", "--quiet")
        self.assertEqual(self.shown, [])

    def test_course_followed_during_a_pass(self):
        """« Suivre » cliqué sur un second cours pendant que le premier se télécharge : un passage de plus suffit."""
        self.client.enrolled = [*self.client.enrolled, GENO]
        self.run_cli("sync", "--quiet")
        self.client.enrolled.append({"id": 98, "shortname": "PROT", "fullname": "Protéomique"})
        self.run_cli("sync", "--quiet")
        self.run_cli("courses", "--follow", "99", "--mode", "mirror")
        seen, pid = [], [1]

        def state():
            snap = moodle_bridge.snapshot.read(config.load(self.cfg.path)) if moodle_bridge.snapshot else {}
            return snap.get("running"), snap.get("pid")

        def click():
            self.client.during = None
            pid[0] = 2  # la commande lancée par l'application est un autre processus
            self.run_cli("courses", "--follow", "98", "--mode", "mirror")
            seen.append(state())
            pid[0] = 1

        self.client.during = click
        with mock.patch.object(sync, "run", wraps=sync.run) as passes, \
                mock.patch.object(os, "getpid", side_effect=lambda: pid[0]):
            self.run_cli("sync", "--quiet")
        self.assertEqual(passes.call_count, 2)
        self.assertEqual((self.conf("98")["dest"], self.conf("99")["dest"]), ("PROT", "GENO"))
        if moodle_bridge.snapshot:  # l'application voit toujours le passage après le clic, puis sa fin
            self.assertEqual((seen, state()), ([(True, 1)], (False, None)))

    def test_settings_without_moodle(self):
        self.client.enrolled = [*self.client.enrolled, GENO]
        self.run_cli("sync", "--quiet")
        with mock.patch.object(moodle_bridge, "make_client", side_effect=AssertionError("Moodle contacté")):
            self.assertEqual(self.run_cli("courses", "--auto", "on")[0], 0)
            self.assertTrue(json.loads(self.cfg.path.read_text("utf-8"))["add_new_courses"])
            self.assertEqual(self.run_cli("courses", "--auto", "off")[0], 0)
            self.assertFalse(json.loads(self.cfg.path.read_text("utf-8"))["add_new_courses"])
            self.assertEqual(self.run_cli("courses", "--ignore", "99")[0], 0)
            self.assertEqual(self.conf(), {"name": "Génomique", "skip": True})
            self.assertEqual(self.run_cli("courses", "--follow", "99", "--mode", "mirror")[0], 0)
            self.assertEqual(self.conf(), {"dest": "GENO", "code": "GENO", "mode": "mirror", "name": "Génomique"})
            code, out = self.run_cli("courses", "--follow", "12")
        self.assertEqual((code, "12" in out), (1, True))

    def test_add_all(self):
        self.client.enrolled = [*self.client.enrolled, GENO]
        code, out = self.run_cli("courses", "--add-all", "--mode", "classify")
        self.assertEqual((code, self.conf()["mode"]), (0, "classify"))
        self.assertIn("1 cours ajouté(s)", out)
        self.assertIn("0 cours ajouté(s)", self.run_cli("courses", "--add-all")[1])

    @unittest.skipIf(moodle_bridge.snapshot is None, "édition sans application")
    def test_state_for_the_app(self):
        self.client.enrolled = [*self.client.enrolled, GENO]
        self.run_cli("sync", "--quiet")
        snap = moodle_bridge.snapshot.read(config.load(self.cfg.path))
        self.assertEqual((snap["add_new_courses"], snap["essentials"]["unconfigured"]), (False, ["GENO"]))
        self.assertEqual([(row["name"], row["status"]) for row in snap["new_courses"]], [("Génomique", "waiting")])
        self.assertIn("courses", snap["courses_argv"])
        self.run_cli("courses", "--follow", "99")
        snap = moodle_bridge.snapshot.read(config.load(self.cfg.path))
        self.assertEqual((snap["new_courses"][0]["status"], snap["essentials"]["unconfigured"]), ("followed", []))


class SetupTests(unittest.TestCase):
    """La question de l'installation : oui par défaut, sans changer une installation qui existe."""
    PUBLIC = {"enablewebservices": 1, "enablemobilewebservice": 1, "typeoflogin": 1, "sitename": "Test",
              "wwwroot": FakeClient.site}

    def install(self, folder, **answers):
        client = Semester()
        client.enrolled = [*client.enrolled, GENO]
        with mock.patch.object(api, "public_config", return_value=self.PUBLIC), \
                mock.patch.object(wizard, "check_token", return_value=("Étudiant", "Test")), \
                mock.patch.object(credentials, "read_token", return_value="d" * 32), \
                mock.patch.object(api, "Client", return_value=client):
            done = wizard.run({"site": FakeClient.site, "env": folder, "engine": "none", "first_sync": False,
                               "schedule": False, "menubar": False, **answers})
        return done, json.loads((Path(folder) / ".moodle-bridge" / "config.json").read_text("utf-8"))

    def test_new_installation(self):
        with tempfile.TemporaryDirectory() as tmp:
            self.install(tmp, until="config")
            listed, data = self.install(tmp, until="courses")
            self.assertEqual((listed["add_new_courses"], data["courses"]), (True, {}))
            _, data = self.install(tmp, exclude_courses=[99])
            self.assertTrue(data["add_new_courses"])
            _, data = self.install(tmp, add_new_courses=False)
            self.assertFalse(data["add_new_courses"])
            listed, _ = self.install(tmp, until="courses")
            self.assertFalse(listed["add_new_courses"])
            self.assertEqual([(c["id"], c["configured"], c["ignored"]) for c in listed["courses"]],
                             [(99, True, True), (10, True, False)])

    def test_existing_installation(self):
        with tempfile.TemporaryDirectory() as tmp:
            self.install(tmp)
            path = Path(tmp) / ".moodle-bridge" / "config.json"
            data = json.loads(path.read_text("utf-8"))
            del data["add_new_courses"]  # installée par une version sans ce réglage
            path.write_text(json.dumps(data), "utf-8")
            self.assertFalse(self.install(tmp)[1]["add_new_courses"])


if __name__ == "__main__":
    unittest.main()
