"""Environnements déjà rangés : les trouver, et les partager entre deux ordinateurs sans rien refaire ni rien abîmer."""

import contextlib
import io
import json
import os
import sys
import tempfile
import unicodedata
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

import moodle_bridge  # noqa: E402
from mb import api, config, credentials, environments, sync, system, wizard  # noqa: E402
from test_bridge import FakeClient, quiet  # noqa: E402

SITE = FakeClient.site
PUBLIC = {"enablewebservices": 1, "enablemobilewebservice": 1, "typeoflogin": 1, "sitename": "Test", "wwwroot": SITE}


def tree(folder):
    """Contenu d'un dossier : {chemin relatif: octets}."""
    return {path.relative_to(folder).as_posix(): path.read_bytes() for path in Path(folder).rglob("*") if path.is_file()}


class Base(unittest.TestCase):
    """Deux ordinateurs, chacun avec son dossier personnel, et un dossier synchronisé que les deux voient."""

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.tmp = Path(tmp.name).resolve()
        self.shared = self.tmp / "OneDrive - Test"
        self.env = self.shared / "Master"
        self.env.mkdir(parents=True)
        self.client = FakeClient()
        self.client.add_file(901, "TD1.pdf", b"TD1", section="TD")
        self.client.add_file(902, "notice.pdf", b"NOTICE", section="Divers")
        self.vaults = []

    @contextlib.contextmanager
    def computer(self, name, mac=False):
        home = self.tmp / f"maison-{name}"
        home.mkdir(exist_ok=True)
        with contextlib.ExitStack() as stack:
            for target, attribute, value in (
                    (Path, "home", lambda: home), (system, "computer_id", lambda: f"id-{name}"),
                    (system, "computer_name", lambda: name), (system, "cache_root", lambda: home / "cache"),
                    (system, "data_root", lambda: home / "donnees"), (system, "obsidian_vaults", lambda: list(self.vaults)),
                    (system, "obsidian_installed", lambda: False), (system, "IS_MAC", mac), (system, "local_drives", lambda: [])):
                stack.enter_context(mock.patch.object(target, attribute, value))
            clouds = dict.fromkeys(("OneDrive", "OneDriveCommercial", "OneDriveConsumer"), "")
            stack.enter_context(mock.patch.dict(os.environ, {**clouds, "OneDrive": str(self.shared)}))
            yield home

    def install(self, **answers):
        """Installation complète, sans planification ; renvoie la configuration écrite."""
        with mock.patch.object(api, "public_config", return_value=PUBLIC), \
                mock.patch.object(wizard, "check_token", return_value=("Étudiant", "Test")), \
                mock.patch.object(credentials, "read_token", return_value="d" * 32), \
                mock.patch.object(api, "Client", return_value=self.client):
            done = wizard.run({"site": SITE, "env": str(self.env), "engine": "none", "first_sync": False, "schedule": False,
                               "menubar": False, **answers})
        return config.load(done["config"])

    def sync(self, cfg):
        """Un passage, comme la commande : l'état est publié ensuite."""
        before = self.client.downloads
        report = sync.run(cfg, self.client, log=quiet)
        moodle_bridge.publish(cfg)
        return report, self.client.downloads - before

    def raw(self, cfg):
        return json.loads(cfg.path.read_text("utf-8"))

    def make(self, folder, last_sync="2026-12-21T10:00:00+01:00", site=SITE, name=".moodle-bridge", **extra):
        path = Path(folder) / name / "config.json"
        path.parent.mkdir(parents=True)
        path.write_text(json.dumps({"site": site, "courses": {"1": {"dest": "A"}, "2": {"skip": True}}, **extra}), "utf-8")
        if last_sync:
            (path.parent / "state.json").write_text(json.dumps({"last_sync": last_sync}), "utf-8")
        return path

    def change(self, cfg, **values):
        """Écrit ces valeurs dans l'état d'un ordinateur."""
        state = json.loads(cfg.state_path.read_text("utf-8"))
        cfg.state_path.write_text(json.dumps({**state, **values}), "utf-8")

    def paths(self, *args, **options):
        return [Path(env["path"]) for env in environments.search(*args, **options)]


class SharingTests(Base):
    def first(self, **extra):
        """Le premier ordinateur : installé par une version qui ne notait pas le nom de l'ordinateur, puis réglé à la main."""
        with self.computer("MAC"):
            cfg = self.install()
            data = self.raw(cfg)
            del data["computer"], data["add_new_courses"]
            data["keychain_service"] = "moodle-token"
            data["courses"]["10"].update(dest="Matieres/TST", code="TST", search_root="Matieres")
            data["courses"]["99"] = {"skip": True, "name": "Cours inconnu"}
            for key, value in extra.items():
                data[key] = {**data[key], **value} if isinstance(data.get(key), dict) else value
            cfg.path.write_text(json.dumps(data), "utf-8")
            cfg = config.load(cfg.path)
            self.sync(cfg)
        return cfg

    def test_second_computer_starts_where_the_first_stands(self):
        first = self.first(classify={"engine": "claude-cli", "command": "/Users/x/claude", "model": "opus", "rules": "Mes règles",
                                     "new_dir_patterns": ["Perso"], "context_files": ["README.md"]},
                           overrides={"10/1/x.pdf": "Perso"}, notes={"enabled": True}, index={"path": "Moodle.md", "news_days": 3},
                           summaries={"enabled": True, "command": "/Users/x/claude"}, schedule={"interval_minutes": 60})
        self.change(first, new_courses={"99": 1}, last_error="panne")
        before = tree(first.dir)
        with self.computer("PC"):
            cfg = self.install()
            data = self.raw(cfg)
            self.assertEqual(cfg.path, self.env / ".moodle-bridge-PC" / "config.json")
            self.assertEqual(cfg.env_root, self.env)
            # Repris de l'autre : cours, règles, corrections. Propre à cet ordinateur : IA, connexion, fichiers du pont
            theirs = self.raw(first)
            self.assertEqual((data["courses"], data["overrides"]), (theirs["courses"], theirs["overrides"]))
            self.assertEqual(data["classify"], {"engine": "none", "command": None, "model": None, "reasoning": None,
                                                "rules": "Mes règles", "new_dir_patterns": ["Perso"], "context_files": ["README.md"]})
            self.assertEqual(data["summaries"], {"enabled": True})
            self.assertEqual(data["computer"], {"id": "id-PC", "name": "PC"})
            self.assertEqual(data["keychain_service"], "moodle-bridge:moodle.test")
            self.assertEqual((data["index"]["path"], data["index"]["news_days"]), (None, 3))
            self.assertEqual(data["schedule"], {"interval_minutes": 60})
            self.assertTrue(data["add_new_courses"])
            self.assertNotIn("notes", data)
            self.assertEqual(data["vault"]["dir"], "Tableau de bord (PC)")
            self.assertEqual({"history", "last_sync", "last_error", "new_courses"} & set(json.loads(cfg.state_path.read_text("utf-8"))),
                             set())
            for folder in (cfg.texts_dir, cfg.zotero_staging, cfg.state_path, cfg.log_path):
                self.assertIn(cfg.dir, folder.parents)
            report, downloads = self.sync(cfg)
            self.assertEqual((downloads, report["new"], report["missing"]), (0, [], []))
            self.assertEqual({key: entry["local_path"] for key, entry in sync.load_state(cfg.state_path)["items"].items()},
                             {key: entry["local_path"] for key, entry in sync.load_state(first.state_path)["items"].items()})
            state = cfg.state_path.read_bytes()
            self.assertEqual(self.install().path, cfg.path)  # relancer l'installation reprend ses réglages et son suivi
            self.assertEqual(cfg.state_path.read_bytes(), state)
        self.assertEqual(tree(first.dir), before)  # rien n'a changé chez le premier

    def test_new_document_is_placed_once(self):
        first = self.first()
        with self.computer("PC"):
            second = self.install(vault="Tableau de bord")
            self.assertEqual(self.raw(second)["vault"]["dir"], "Tableau de bord (PC)")  # celui du premier est pris
            self.sync(second)
        self.client.add_file(903, "TD2.pdf", b"TD2", section="TD")
        with self.computer("PC"):
            self.assertEqual(len(self.sync(second)[0]["new"]), 1)
        with self.computer("MAC"):
            report, _ = self.sync(first)
            self.assertEqual((report["new"], len(report["present"])), ([], 1))
        copies = [path for path in (self.env / "Matieres").rglob("*.pdf") if path.read_bytes() == b"TD2"]
        self.assertEqual(copies, [self.env / "Matieres/TST/TD/TD2.pdf"])

    def test_each_computer_finds_its_own_settings(self):
        first = self.first()
        with self.computer("PC"):
            second = self.install()
            self.change(second, last_sync="2026-12-31T10:00:00+01:00")
            self.assertEqual(environments.own(self.env), second.path)
            self.assertEqual(environments.other(self.env), first.path)
            self.assertIsNone(environments.other(self.env, "https://ailleurs.test"))
        with self.computer("MAC"):  # sans nom d'ordinateur dans ses réglages : le registre les reconnaît
            self.assertEqual(environments.own(self.env), first.path)
            self.sync(first)
        # Un troisième du même nom que le deuxième part du dernier synchronisé, dans un dossier à lui
        with self.computer("PC"), mock.patch.object(system, "computer_id", return_value="id-3"):
            self.assertIsNone(environments.own(self.env))
            self.assertEqual(environments.home(self.env), self.env / ".moodle-bridge-PC-2" / "config.json")
            self.assertEqual(environments.other(self.env), second.path)
            self.change(first, last_sync="2027-01-01T10:00:00+01:00")
            self.assertEqual(environments.other(self.env), first.path)

    def test_new_environment_is_an_obsidian_vault(self):
        with self.computer("PC") as home, mock.patch.object(system, "obsidian_installed", return_value=True):
            self.assertEqual(self.raw(self.install(env=str(home / "Moodle")))["vault"]["dir"], "Tableau de bord")
            self.assertTrue((home / "Moodle" / ".obsidian").is_dir())
            (self.env / "Obsidian" / ".obsidian").mkdir(parents=True)  # un coffre est déjà là : les notes y vont
            self.vaults = [self.env / "Obsidian"]
            self.assertEqual(self.raw(self.install())["vault"]["dir"], "Obsidian/Tableau de bord")
            self.assertFalse((self.env / ".obsidian").exists())

    def test_unfinished_installation_is_taken_up_again(self):
        with self.computer("PC"):
            with mock.patch.object(wizard, "check_token", return_value=None), \
                    mock.patch.object(api, "public_config", return_value=PUBLIC):
                done = wizard.run({"site": SITE, "env": str(self.env), "engine": "none"})
            self.assertEqual(done["pending"], ["token"])
            data = json.loads(Path(done["config"]).read_text("utf-8"))
            del data["computer"]  # comme une version qui ne le notait pas
            Path(done["config"]).write_text(json.dumps(data), "utf-8")
            cfg = self.install()
        self.assertEqual(cfg.path, self.env / ".moodle-bridge" / "config.json")
        self.assertEqual(self.raw(cfg)["vault"]["dir"], "Tableau de bord")

    def test_update_keeps_what_was_not_asked(self):
        with self.computer("PC"):
            cfg = self.install()
            data = self.raw(cfg)
            data["classify"].update(rules="Mes règles", new_dir_patterns=["Perso"], min_confidence=0.5)
            data["vault"]["title"] = "Fac"
            data["perso"] = 1
            cfg.path.write_text(json.dumps(data), "utf-8")
            after = self.raw(self.install(interval=30))
        self.assertEqual(after, {**data, "schedule": {"interval_minutes": 30}})

    def test_other_computer_paths_are_translated(self):
        zotero = self.tmp / "iCloudDrive" / "Zotero"
        zotero.mkdir(parents=True)
        (zotero / "Généticue.pdf").write_bytes(b"TD1")
        there = "/Users/x/Library/Mobile Documents/com~apple~CloudDocs/Zotero"
        self.client.add_file(904, "Épreuve.pdf", b"CC", section="TD")
        first = self.first(zotero={"enabled": True, "search_roots": [there, "~/Absent"], "staging": ".moodle-bridge/a_importer_zotero"})
        state = json.loads(first.state_path.read_text("utf-8"))
        moved, gone, kept = state["items"].values()
        kept["local_path"] = unicodedata.normalize("NFD", kept["local_path"])
        moved.update(status="in_zotero", local_path=f"{there}/Ge\u0301ne\u0301ticue.pdf")  # accents décomposés, comme sous macOS
        gone.update(status="in_zotero", local_path=f"{there}/Autre.pdf")
        first.state_path.write_text(json.dumps(state), "utf-8")
        with self.computer("PC"), mock.patch.object(environments, "_clouds", return_value=[self.tmp / "iCloudDrive"]):
            cfg = self.install()
            self.assertEqual(self.raw(cfg)["zotero"], {"enabled": True, "search_roots": [str(zotero)],
                                                       "staging": ".moodle-bridge-PC/a_importer_zotero"})
            report, downloads = self.sync(cfg)
            self.assertEqual((downloads, report["missing"], report["moved"]), (0, [], []))
            items = {entry["filename"]: entry for entry in sync.load_state(cfg.state_path)["items"].values()}
        self.assertEqual(items["TD1.pdf"]["local_path"], str(zotero / "Généticue.pdf"))
        self.assertEqual((items["notice.pdf"]["status"], items["notice.pdf"]["local_path"]), ("in_zotero", None))

    def test_without_the_other_state_documents_are_still_recognized(self):
        first = self.first()
        with self.computer("PC"):
            cfg = self.install()
            cfg.state_path.unlink()
            with mock.patch.object(environments, "other", return_value=None):  # illisible : OneDrive ne l'a pas apporté
                self.assertFalse(environments.seed(cfg))
            report, downloads = self.sync(cfg)
        self.assertEqual((downloads, report["new"], len(report["present"])), (2, [], 2))
        self.assertEqual(len(list((first.env_root / "Matieres").rglob("*.*"))), 2)

    def test_file_brought_later_is_followed_again(self):
        self.first()
        document = self.env / "Matieres/TST/TD/TD1.pdf"
        aside = self.tmp / "TD1.pdf"
        document.rename(aside)  # OneDrive ne l'a pas encore apporté sur ce PC
        with self.computer("PC"):
            cfg = self.install()
            report, downloads = self.sync(cfg)
            self.assertEqual((len(report["missing"]), downloads), (1, 0))
            self.assertEqual(self.sync(cfg)[0]["missing"], [])  # signalé une seule fois
            (self.env / "Matieres/TST/Autre").mkdir()
            aside.rename(self.env / "Matieres/TST/Autre/TD1.pdf")  # revenu, déplacé entre-temps
            self.sync(cfg)
            entry = next(e for e in sync.load_state(cfg.state_path)["items"].values() if e["filename"] == "TD1.pdf")
        self.assertEqual((entry["status"], entry["local_path"]), ("placed", "Matieres/TST/Autre/TD1.pdf"))
        self.assertNotIn("status_before_loss", entry)


class SearchTests(Base):
    def test_finds_what_another_computer_sorts(self):
        self.make(self.env)
        self.make(self.env / "Obsidian" / "Moodle")            # déjà dans un environnement : inutile d'aller voir
        self.make(self.shared / "a/b/recent", "2026-12-22T10:00:00+01:00")
        self.make(self.shared / "a/b/c/trop-profond")
        self.make(self.shared / ".cache" / "caché")
        self.make(self.shared / "commencé", last_sync=None)
        self.make(self.shared / "ailleurs", site="https://ailleurs.test")
        with self.computer("PC") as home:
            self.make(home / "Cours", "2026-12-20T10:00:00+01:00")
            self.make(home / "Downloads" / "Cours")
            found = environments.search(SITE)
            self.assertEqual([Path(env["path"]) for env in found], [self.shared / "a/b/recent", self.env, home / "Cours"])
            self.assertEqual({key: found[1][key] for key in ("mine", "courses", "site", "vault")},
                             {"mine": False, "courses": 1, "site": SITE, "vault": "Tableau de bord"})
            self.assertEqual(environments.describe(found[1]),
                             "environnement existant : 1 cours, synchronisé le 21/12/2026 par un autre ordinateur")
            self.assertIn(self.shared / "ailleurs", self.paths())
            self.assertEqual(self.paths(limit=0), [])

    def test_clouds_of_a_mac(self):
        with self.computer("MAC", mac=True) as home:
            os.environ["OneDrive"] = ""
            clouds = [home / "Library" / name for name in ("CloudStorage/OneDrive-Fac", "Mobile Documents/com~apple~CloudDocs",
                                                           "Mobile Documents/iCloud~md~obsidian/Documents")]
            for folder in clouds:
                self.make(folder / "Master")
            self.make(home / "Library" / "Caches" / "Master")
            self.assertEqual(set(self.paths()), {folder / "Master" for folder in clouds})

    def test_environment_around_an_obsidian_vault(self):
        env = self.tmp / "Disque" / "Fac"
        self.make(env)
        self.vaults = [env / "Notes" / "Obsidian"]
        self.vaults[0].mkdir(parents=True)
        with self.computer("PC"):
            found = environments.search()
            self.assertEqual([Path(e["path"]) for e in found], [env])
            self.assertEqual(found[0]["vault"], "Notes/Obsidian/Tableau de bord")  # dans ce coffre, pas à côté

    def test_installed_here_comes_first(self):
        self.make(self.env, "2026-12-30T10:00:00+01:00")
        with self.computer("PC") as home:
            self.env = home / "Moodle"
            self.sync(self.install())
            found = environments.search()
            self.assertEqual([(Path(e["path"]), e["mine"]) for e in found], [(self.env, True), (self.shared / "Master", False)])
            self.assertEqual((found[0]["vault"], environments.installed()), ("Tableau de bord", found[:1]))
            self.assertEqual(wizard.default_env(), home / "Moodle 2")  # « nouveau » veut dire libre
            self.assertEqual(wizard.probe()["environments"], found[:1])
            with mock.patch.object(os.path, "relpath", side_effect=ValueError):  # notes sur un autre disque que les cours
                self.assertEqual(environments.installed()[0]["vault"], str(self.env / "Tableau de bord"))

    def test_folder_inside_an_environment(self):
        self.make(self.env)
        inside = self.env / "Obsidian" / "Moodle"
        with self.computer("PC"):
            self.assertEqual(environments.around(inside)["path"], str(self.env))
            self.assertEqual(environments.around(self.env)["path"], str(self.env))
            self.assertIsNone(environments.around(self.shared / "Ailleurs"))

    def test_command(self):
        self.make(self.env)

        def run(*argv):
            with contextlib.redirect_stdout(io.StringIO()) as out:
                code = moodle_bridge.main(["find-env", *argv])
            return code, out.getvalue()

        with self.computer("PC"):
            code, out = run("--json")
            self.assertEqual((code, [e["path"] for e in json.loads(out)["environments"]]), (0, [str(self.env)]))
            self.assertEqual(json.loads(run("--json", "--site", "https://ailleurs.test")[1]), {"environments": []})
            answer = json.loads(run(str(self.env / "TD"), "--json")[1])
            self.assertEqual((len(answer["environments"]), answer["vault"]), (1, "Tableau de bord"))
            self.assertIn("par un autre ordinateur", run()[1])
            self.assertIn("Aucun environnement", run(str(self.tmp / "vide"))[1])


class QuestionTests(Base):
    """La question du terminal : l'environnement trouvé d'abord, un nouveau sinon."""

    def ask(self, *replies):
        shown, answers = io.StringIO(), iter(replies)
        with contextlib.redirect_stdout(shown):
            env = wizard.choose_env(wizard.Prompter(None, lambda question: next(answers)), SITE)
        self.assertEqual(list(answers), [])
        return env, shown.getvalue()

    def test_new_environment_by_default(self):
        with self.computer("PC") as home:
            self.assertEqual(self.ask("")[0], home / "Moodle")
            self.vaults = [self.tmp / "Coffre"]
            env, shown = self.ask("")
            self.assertEqual(env, home / "Moodle")
            self.assertIn("1. " + str(home / "Moodle") + " (nouvel environnement Obsidian)  (par défaut)", shown)
            self.assertEqual(self.ask("2")[0], self.tmp / "Coffre" / "Moodle")

    def test_existing_environment_first(self):
        self.make(self.env)
        self.vaults = [self.env / "Obsidian"]
        with self.computer("PC") as home:
            env, shown = self.ask("")
            self.assertEqual(env, self.env)
            self.assertNotIn("dans ton coffre", shown)  # un coffre de cet environnement : tout y serait en double
            self.assertEqual(self.ask("2")[0], home / "Moodle")
            self.assertEqual(self.ask("3", str(self.env / "Obsidian"), "")[0], self.env)
            self.assertEqual(self.ask("3", str(self.env / "Obsidian"), "n")[0], self.env / "Obsidian")

    def test_mac_searches_on_request(self):
        self.make(self.env)
        with self.computer("MAC", mac=True) as home, mock.patch.object(environments, "search", wraps=environments.search) as search:
            self.assertEqual(self.ask("")[0], home / "Moodle")
            search.assert_not_called()  # macOS demanderait une autorisation par dossier
            self.assertEqual(self.ask("chercher", "")[0], self.env)

    def test_answers(self):
        with self.computer("PC") as home:
            def answer(**answers):
                return wizard.choose_env(wizard.Prompter(answers), SITE)
            self.assertEqual(answer(), home / "Moodle")
            self.assertEqual(answer(env=str(self.env)), self.env)
            self.sync(self.install())
            self.assertEqual(answer(), self.env)  # l'installation de cet ordinateur, plutôt qu'une deuxième


if __name__ == "__main__":
    unittest.main()
