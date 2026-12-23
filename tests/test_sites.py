"""Tests de la recherche d'un Moodle : par le nom de l'établissement, puis à partir d'une adresse.

Seul un serveur local (127.0.0.1) est contacté. Les adresses de l'annuaire se vérifient en ligne avec tests/annuaire.py.
"""

import contextlib
import io
import json
import socket
import ssl
import sys
import threading
import time
import unittest
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

from mb import api, sites, wizard  # noqa: E402


class SearchTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.entries = sites.directory()

    def names(self, text):
        return [entry["name"] for entry in sites.search(text, self.entries)]

    def test_directory_is_well_formed(self):
        names = [entry["name"] for entry in self.entries]
        self.assertEqual(len(names), len(set(names)))
        for entry in self.entries:
            self.assertTrue(all(entry["cities"]), entry)
            self.assertRegex(entry["site"], r"^https://[a-z0-9.-]+[a-z0-9/_-]*$")
            self.assertEqual(entry["site"], sites.normalize_site(entry["site"]))
            self.assertIn(entry["name"], self.names(entry["name"]))

    def test_exact_name_comes_first(self):
        for text, first in (("université de Rennes", "Université de Rennes"), ("rennes 1", "Université de Rennes"),
                            ("Rennes 2", "Université Rennes 2"), ("Paris 1", "Université Paris 1 Panthéon-Sorbonne"),
                            ("lyon1", "Université Claude Bernard Lyon 1"), ("UPEC", "Université Paris-Est Créteil"),
                            ("UNIVERSITE D’ORLEANS", "Université d'Orléans"), ("fac de Nancy", "Université de Lorraine"),
                            ("https://www.univ-rennes2.fr/", "Université Rennes 2"), ("polytechnique", "École polytechnique"),
                            ("insa", "INSA Centre-Val de Loire"), ("ens", "ENS de Lyon"), ("IUT de Lannion", "Université de Rennes")):
            self.assertEqual(self.names(text)[:1], [first], text)

    def test_every_word_starts_a_word(self):
        self.assertIn("Université de Rennes", self.names("univ ren"))
        self.assertNotIn("Université de Rennes", self.names("ennes"))
        self.assertEqual(self.names("rennes marseille"), [])
        self.assertEqual(self.names("de la"), [])

    def test_shows_the_city_you_look_for(self):
        for text, name, city in (("rennes", "CentraleSupélec", "Rennes"), ("centrale supelec", "CentraleSupélec", "Gif-sur-Yvette"),
                                 ("saint brieuc", "Université de Rennes", "Saint-Brieuc"), ("suisse", "EPFL", "Lausanne")):
            entry = next(entry for entry in sites.search(text, self.entries) if entry["name"] == name)
            self.assertEqual(sites.city(entry, text), city, text)

    def test_yearly_address(self):
        def capitole(day):
            return sites.search("toulouse capitole", sites.directory(time.strptime(day, "%Y-%m-%d")))[0]["site"]
        self.assertEqual(capitole("2026-09-01"), "https://cours26-27.ut-capitole.fr")
        self.assertEqual(capitole("2027-07-31"), "https://cours26-27.ut-capitole.fr")
        self.assertEqual(capitole("2027-08-01"), "https://cours27-28.ut-capitole.fr")


class AddressTest(unittest.TestCase):
    def test_is_address(self):
        for text in ("moodle.test", " https://moodle.test/my/ ", "localhost:8080/moodle", "http://moodle", "x.univ-y.fr/?a=b"):
            self.assertTrue(sites.is_address(text), text)
        for text in ("", None, "Université de Rennes", "St. Étienne", "rennes", "Paris 8"):
            self.assertFalse(sites.is_address(text), text)

    def test_normalize_site(self):
        for page in ("", "/", "/my/", "/my/courses.php", "/course/view.php?id=3", "/login/index.php", "/mod/quiz/view.php?id=3",
                     "/user/profile.php", "/index.php", "/course/view.php?id=3#section-2"):
            self.assertEqual(sites.normalize_site("moodle.test" + page), "https://moodle.test", page)
            self.assertEqual(sites.normalize_site("https://x.test/moodle" + page), "https://x.test/moodle", page)
        self.assertIsNone(sites.normalize_site("  "))


PUBLIC = {"sitename": "Test", "enablewebservices": 1, "enablemobilewebservice": 1, "typeoflogin": 1}


class Moodle(BaseHTTPRequestHandler):
    """Un Moodle dans /2026, et les façons d'y arriver depuis une autre adresse du même serveur."""

    def answer(self, status, body=b"", **headers):
        self.send_response(status)
        for name, value in headers.items():
            self.send_header(name, value)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self):
        self.rfile.read(int(self.headers["Content-Length"]))
        root = f"http://127.0.0.1:{self.server.server_port}"
        if self.path.startswith("/2026/lib/ajax/service-nologin.php"):
            self.answer(200, json.dumps([{"error": False, "data": {**PUBLIC, "wwwroot": root + "/2026"}}]).encode())
        elif self.path.startswith("/robots/"):
            self.answer(202)
        elif self.path.startswith("/erreur/"):
            self.answer(200, b'[{"error": true, "exception": {"errorcode": "invalidresponse", "message": "non"}}]')
        else:
            self.answer(404, b"absent")

    def do_GET(self):
        root = f"http://127.0.0.1:{self.server.server_port}"
        if self.path == "/redirige":
            self.answer(302, Location="/2026/login/index.php")
        elif self.path == "/ecrit":
            self.answer(200, ('M.cfg = {"wwwroot":"%s"};' % (root + "/2026").replace("/", "\\/")).encode())
        elif self.path == "/cas":
            self.answer(302, Location="/sso?service=" + urllib.request.quote(root + "/2026/login/index.php", safe=""))
        else:
            self.answer(200, b"<h1>Une page</h1>")

    def log_message(self, *args):
        pass


class DiscoverTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = HTTPServer(("127.0.0.1", 0), Moodle)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.root = f"http://127.0.0.1:{cls.server.server_port}"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()

    def test_finds_the_moodle_from_any_page(self):
        for page in ("/2026", "/2026/course/view.php?id=3", "/redirige", "/ecrit", "/cas"):
            root, public = sites.discover(self.root + page)
            self.assertEqual((root, public["sitename"]), (self.root + "/2026", "Test"), page)

    def refusal(self, address):
        with self.assertRaises((OSError, ValueError, api.MoodleError)) as raised:
            sites.discover(address)
        return raised.exception, sites.explain(address, raised.exception)

    def test_explains_a_refusal(self):
        self.assertIn("ne répond pas comme un Moodle (erreur 404)", self.refusal(self.root + "/autre")[1])
        self.assertIn("est bien un Moodle, mais", self.refusal(self.root + "/erreur")[1])
        blocked, message = self.refusal(self.root + "/robots")
        self.assertIsInstance(blocked, api.BlockedError)
        self.assertIn("navigateurs", message)
        self.assertIn("ne répond pas comme un Moodle.", self.refusal("https://une adresse")[1])
        self.assertIn("ne répond pas comme un Moodle.", self.refusal("")[1])

    def test_explains_a_network_problem(self):
        for reason, words in ((socket.gaierror(11001, "getaddrinfo failed"), "moodle.test est introuvable"),
                              (socket.timeout("timed out"), "réseau de l'établissement"),
                              (ConnectionResetError(10054, "fermée"), "réseau de l'établissement")):
            self.assertIn(words, sites.explain("moodle.test/my/", urllib.error.URLError(reason)))


class SecondTryTest(unittest.TestCase):
    """`api.urlopen` : une seule nouvelle tentative, et seulement quand elle peut changer quelque chose."""

    def open(self, reason, **patches):
        request = urllib.request.Request("https://moodle.test/lib")
        with mock.patch.object(urllib.request, "urlopen", side_effect=[urllib.error.URLError(reason), "réponse"]) as urlopen, \
                mock.patch.multiple(api, _context=None, _shown_to_windows=set(), **patches), \
                mock.patch.object(api.time, "sleep"), mock.patch.object(api.subprocess, "run") as run:
            try:
                return api.urlopen(request, 5), urlopen.call_count, run
            except urllib.error.URLError:
                return None, urlopen.call_count, run

    @staticmethod
    def certificate(code):
        error = ssl.SSLCertVerificationError(1, "certificate verify failed")
        error.verify_code = code
        return error

    def test_unknown_name(self):
        self.assertEqual(self.open(socket.gaierror(11001, "getaddrinfo failed"))[:2], ("réponse", 2))

    def test_unknown_authority_is_shown_to_windows(self):
        windows = mock.Mock(IS_WINDOWS=True, NO_WINDOW=0)
        with mock.patch.object(Path, "is_file", return_value=True):
            answer, tries, run = self.open(self.certificate(20), system=windows)
        self.assertEqual((answer, tries), ("réponse", 2))
        self.assertEqual(run.call_args.args[0][-1], "https://moodle.test/")
        self.assertEqual(self.open(self.certificate(20), system=mock.Mock(IS_WINDOWS=False))[:2], (None, 1))

    def test_bad_certificate_is_refused_at_once(self):
        windows = mock.Mock(IS_WINDOWS=True, NO_WINDOW=0)
        for code in (10, 18, 62):  # expiré, auto-signé, autre nom de site
            answer, tries, run = self.open(self.certificate(code), system=windows)
            self.assertEqual((answer, tries, run.called), (None, 1, False), code)


class ChooseSiteTest(unittest.TestCase):
    def ask(self, *replies):
        """Réponses tapées dans le terminal → (adresse essayée, ce qui s'est affiché)."""
        replies, out = iter(replies), io.StringIO()
        with mock.patch.object(sites, "discover", side_effect=lambda address: (address, PUBLIC)), contextlib.redirect_stdout(out):
            site, _ = wizard.choose_site(wizard.Prompter(None, lambda question: next(replies)))
        return site, out.getvalue()

    def test_by_name(self):
        site, shown = self.ask("université de Rennes", "")
        self.assertEqual(site, "https://foad.univ-rennes.fr")
        self.assertIn("1. Université de Rennes, Rennes (foad.univ-rennes.fr)", shown)
        self.assertEqual(self.ask("rennes", "2")[0], "https://cursus.univ-rennes2.fr")

    def test_search_again_or_paste(self):
        none = str(len(sites.search("Rennes 1")) + 1)  # « Aucun de ceux-là »
        site, shown = self.ask("zzz", "Rennes 1", none, "moodle.test/my/")
        self.assertEqual(site, "moodle.test/my/")
        self.assertIn("Aucun établissement trouvé pour « zzz »", shown)

    def test_agents_give_an_address(self):
        with self.assertRaisesRegex(wizard.Abort, "find-site"):
            wizard.choose_site(wizard.Prompter({"site": "Université de Rennes"}))
        with self.assertRaisesRegex(wizard.Abort, "manquante"):
            wizard.choose_site(wizard.Prompter({}))

    def test_find_site_command(self):
        import moodle_bridge
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(moodle_bridge.main(["find-site", "université", "de", "Rennes", "--json"]), 0)
            found = json.loads(out.getvalue())
            self.assertEqual(moodle_bridge.main(["find-site", "zzz"]), 1)
        self.assertEqual(found[0], {"name": "Université de Rennes", "city": "Rennes", "site": "https://foad.univ-rennes.fr"})


if __name__ == "__main__":
    unittest.main()
