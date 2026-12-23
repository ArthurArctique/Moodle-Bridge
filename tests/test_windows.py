"""Tests de ce qui est propre à Windows : tâche planifiée, application de la zone de notification.

Rien n'est installé : ni tâche, ni raccourci, ni clé de registre. La compilation n'est essayée que sous Windows.
"""

import json
import os
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ElementTree
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

from mb import schedule, sites, system, tray  # noqa: E402

TASK = "{http://schemas.microsoft.com/windows/2004/02/mit/task}"


class TaskTests(unittest.TestCase):
    cfg = SimpleNamespace(slug="moodle-1", path=Path("C:/Mes cours & TD/.moodle-bridge/config.json"))

    def definition(self, job="sync"):
        return ElementTree.fromstring(schedule.build_task_xml(self.cfg, 90, job).split("?>", 1)[1])

    def test_definition(self):
        task = self.definition()
        self.assertEqual(task.find(f".//{TASK}Interval").text, "PT90M")
        self.assertEqual(task.find(f".//{TASK}StartWhenAvailable").text, "true")
        self.assertEqual(task.find(f".//{TASK}RunLevel").text, "LeastPrivilege")
        # Le chemin avec espaces et « & » reste un seul argument
        self.assertIn(f'"{self.cfg.path}"', task.find(f".//{TASK}Arguments").text)

    def test_names(self):
        self.assertEqual(schedule.task_name(self.cfg), "MoodleBridge\\moodle-1")
        self.assertEqual(schedule.task_name(self.cfg, "notes"), "MoodleBridge\\moodle-1.notes")


class TrayTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.dir = Path(folder.name).resolve()

    def test_never_touches_another_program(self):
        target = self.dir / tray.EXECUTABLE
        target.write_bytes(b"MZ autre programme")
        with mock.patch.object(tray, "build") as build, self.assertRaises(tray.BuildError):
            tray.install(self.dir)
        build.assert_not_called()
        self.assertFalse(tray.uninstall(self.dir))
        self.assertEqual(target.read_bytes(), b"MZ autre programme")

    def test_refuses_private_copy_of_appdata(self):
        tray._check_real(self.dir)
        with self.assertRaises(tray.BuildError):
            tray._check_real(self.dir / "Packages" / "PythonSoftwareFoundation.Python.3.13_x" / "LocalCache")


# Recherches faites par l'application compilée, sans l'ouvrir : demandes et réponses en JSON sans accents
SEARCH = """
$ErrorActionPreference = 'Stop'
$app = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($env:MOODLE_BRIDGE_APP))
$request = [Console]::In.ReadToEnd() | ConvertFrom-Json
$directory = $app.GetType('MoodleBridge.Node').GetMethod('Parse').Invoke($null, @([string]$request.directory))
$sites = $app.GetType('MoodleBridge.Sites')
$answers = foreach ($text in $request.texts) {
    $found = $sites.GetMethod('Search').Invoke($null, @([string]$text, $directory))
    @{ address = $sites.GetMethod('IsAddress').Invoke($null, @([string]$text)); found = @($found | ForEach-Object { $_.Item('key').Str })
       cities = @($found | ForEach-Object { $_.Item('cities').Strings.IndexOf($sites.GetMethod('City').Invoke($null, @($_.PSObject.BaseObject, [string]$text, $directory))) }) }
}
ConvertTo-Json @($answers) -Depth 4 -Compress
"""


@unittest.skipUnless(system.IS_WINDOWS, "compilateur C# de Windows")
class BuildTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory()
        cls.addClassCleanup(folder.cleanup)
        cls.app = tray.build(Path(folder.name).resolve() / "app", with_bridge=True)

    def test_carries_the_bridge(self):
        self.assertTrue(tray._own_app(self.app))
        self.assertIn(b"bridge.zip", self.app.read_bytes())
        self.assertEqual([p.name for p in self.app.parent.iterdir()], [tray.EXECUTABLE])

    def test_searches_like_the_bridge(self):
        texts = ["université de Rennes", "RENNES", "univ ren", "lyon1", "Paris 1", "l’Université d'Orléans", "ens", "insa", "Hôtel du Cœur",
                 "st etienne", "iut", "", " , ", "zzz", "la réunion 🦉", "polytechnique", "moodle.univ-ren", "moodle.univ-rennes.fr",
                 "https://x.fr/my/", "localhost:8080", "X.Test/a?b=c", "Paris 8.", "a.b c.fr", "saint brieuc", "Lyon"]
        request = json.dumps({"directory": json.dumps(sites.for_app()), "texts": texts})
        result = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", SEARCH], input=request, text=True,
                                capture_output=True, env={**os.environ, "MOODLE_BRIDGE_APP": str(self.app)}, timeout=60)
        self.assertEqual(result.returncode, 0, result.stderr)
        for text, answer in zip(texts, json.loads(result.stdout)):
            found = sites.search(text)
            self.assertEqual(answer["found"], [entry["key"] for entry in found], text)
            self.assertEqual(answer["cities"], [entry["cities"].index(sites.city(entry, text)) for entry in found], text)
            self.assertEqual(answer["address"], sites.is_address(text), text)


if __name__ == "__main__":
    unittest.main()
