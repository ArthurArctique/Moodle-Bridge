"""Tests des IA locales : faux serveurs Ollama, LM Studio et Strata sur 127.0.0.1, aucun vrai modèle.

Lancer : python3 -I -m unittest discover tests
"""

import contextlib
import http.server
import io
import json
import os
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

from mb import ai, config, llm, local, system, wizard  # noqa: E402

ANSWER = '{"ok": true}'


class FakeServer:
    """`routes` : « /chemin » → réponse, (code, réponse), ou fonction du corps reçu. `calls` garde les demandes."""

    def __init__(self, routes):
        self.routes, self.calls = routes, []
        fake = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                self.answer(None)

            def do_POST(self):
                self.answer(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))

            def answer(self, body):
                fake.calls.append((self.path, body))
                found = fake.routes.get(self.path, (404, {"error": "route inconnue"}))
                found = found(body) if callable(found) else found
                code, found = found if isinstance(found, tuple) else (200, found)
                data = json.dumps(found).encode()
                self.send_response(code)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def log_message(self, *_args):
                pass

        self.http = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = self.http.server_address[1]
        threading.Thread(target=self.http.serve_forever, args=(0.02,), daemon=True).start()

    def bodies(self, route):
        return [body for path, body in self.calls if path == route]

    def close(self):
        self.http.shutdown()
        self.http.server_close()


class LocalCase(unittest.TestCase):
    def serve(self, routes):
        server = FakeServer(routes)
        self.addCleanup(server.close)
        return server

    def patch(self, *args, **kwargs):
        patcher = mock.patch.object(*args, **kwargs)
        self.addCleanup(patcher.stop)
        return patcher.start()

    def setUp(self):
        for module in (llm, ai):
            self.patch(module, "locate", lambda engine, configured=None: f"/outils/{engine}")

    def tearDown(self):
        local.release()  # avant l'arrêt des faux serveurs : Windows met 2 s à refuser une connexion

    def engine(self, name, model, reasoning=None):
        return llm.make_engine({"engine": name, "model": model, "reasoning": reasoning, "timeout_s": 120}, "consigne")


class OllamaTests(LocalCase):
    SHOW = {
        "petit:4b": {"capabilities": ["completion", "thinking"], "thinking": {"values": [True, False], "default": True},
                     "model_info": {"qwen.context_length": 262144}},
        "niveaux:latest": {"capabilities": ["completion"], "thinking": {"values": ["high", "low", "max"], "default": "high"},
                           "model_info": {"x.context_length": 40000}},
        "ancien:7b": {"capabilities": ["completion", "thinking"]},   # Ollama d'avant 0.40 : pas de liste de niveaux
        "simple:1b": {"capabilities": ["completion"], "thinking": {"values": [False]}, "model_info": {"y.context_length": 4096}},
        "vecteurs": {"capabilities": ["embedding"]},
        "nuage:120b": {"capabilities": ["completion"], "remote_host": "https://ollama.com", "remote_model": "nuage:120b"},
    }

    def setUp(self):
        super().setUp()
        self.loaded, self.contents = [], [ANSWER]
        self.server = self.serve({
            "/api/version": {"version": "0.40.25"},
            "/api/tags": {"models": [
                {"name": name, "size": 3_300_000_000, "details": {"parameter_size": "4.3B"},
                 **({"remote_host": "https://ollama.com"} if name.startswith("nuage") else {})} for name in self.SHOW]},
            "/api/show": lambda body: self.SHOW.get(body["model"]) or (404, {"error": "model not found"}),
            "/api/ps": lambda _body: {"models": [{"name": name, "model": name} for name in self.loaded]},
            "/api/chat": lambda body: {"model": body["model"], "message": {
                "content": self.contents.pop(0) if len(self.contents) > 1 else self.contents[0]}},
            "/api/generate": {"done": True},
        })
        # Un proxy d'entreprise ne doit ni gêner ni voir passer ces demandes
        patcher = mock.patch.dict(os.environ, {"OLLAMA_HOST": f"127.0.0.1:{self.server.port}",
                                               "HTTP_PROXY": "http://127.0.0.1:9", "http_proxy": "http://127.0.0.1:9"})
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_models_with_their_reasoning_levels(self):
        rows = {row["id"]: row for row in ai.list_models("ollama")}
        self.assertEqual(list(rows), ["petit:4b", "niveaux:latest", "ancien:7b", "simple:1b"])  # ni vecteurs, ni nuage
        self.assertEqual(rows["petit:4b"]["hint"], "4.3B · 3,3 Go")
        self.assertEqual(rows["niveaux:latest"]["label"], "niveaux")
        levels = {name: [level["id"] for level in row["reasoning"]] for name, row in rows.items()}
        self.assertEqual(levels, {"petit:4b": [None, "off", "on"], "niveaux:latest": [None, "low", "high", "max"],
                                  "ancien:7b": [None, "off", "on"], "simple:1b": []})
        self.assertEqual(rows["petit:4b"]["reasoning"][0]["label"], "Par défaut du modèle (activé)")
        self.assertEqual([level["label"] for level in rows["niveaux:latest"]["reasoning"]][1:], ["Léger", "Élevé", "Maximal"])
        self.assertEqual([local.advised(row) for row in rows.values()], ["off", "low", "off", None])

    def test_ask_sends_the_chosen_level_and_enough_context(self):
        for reasoning, expected in (("off", False), ("on", True), (None, None), ("high", None)):  # « high » : pas pour lui
            engine = self.engine("ollama", "petit:4b", reasoning)
            self.assertEqual(engine.ask("é" * 60000), ANSWER)
            body = self.server.bodies("/api/chat")[-1]
            self.assertEqual(body.get("think"), expected)
            self.assertGreaterEqual(body["options"]["num_ctx"], 60000 / 2.5 + body["options"]["num_predict"])
        self.assertEqual((body["stream"], body["format"]), (False, "json"))
        self.assertEqual([m["role"] for m in body["messages"]], ["system", "user"])
        self.assertEqual(engine.models_used, {"petit:4b"})
        self.engine("ollama", "niveaux:latest", "low").ask("x")
        self.assertEqual(self.server.bodies("/api/chat")[-1]["think"], "low")

    def test_a_request_too_long_for_the_model_is_refused(self):
        with self.assertRaisesRegex(llm.EngineError, "contexte est plus grand"):
            self.engine("ollama", "simple:1b").ask("x" * 20000)
        self.assertEqual(self.server.bodies("/api/chat"), [])

    def test_cloud_and_missing_models_are_refused(self):
        with self.assertRaisesRegex(llm.EngineError, "serveurs d'Ollama"):
            self.engine("ollama", "nuage:120b").ask("texte privé")
        with self.assertRaisesRegex(llm.EngineError, "ollama pull absent"):
            self.engine("ollama", "absent").ask("x")
        with self.assertRaisesRegex(llm.EngineError, "aucun modèle choisi"):
            self.engine("ollama", None).ask("x")
        self.assertEqual(self.server.bodies("/api/chat"), [])  # rien n'est parti

    def test_empty_or_wrapped_answers(self):
        self.contents = ["", "<think>hum { }</think>\n" + ANSWER]
        self.assertEqual(self.engine("ollama", "petit:4b").ask("x").strip(), ANSWER)
        first, second = self.server.bodies("/api/chat")
        self.assertIn("format", first)
        self.assertNotIn("format", second)
        self.contents = [""]
        with self.assertRaises(llm.NoAnswer):
            self.engine("ollama", "petit:4b").ask("x")

    def test_release_unloads_only_what_the_bridge_loaded(self):
        self.loaded = ["niveaux:latest"]
        self.engine("ollama", "niveaux:latest").ask("x")
        self.engine("ollama", "petit:4b").ask("x")
        local.release()
        self.assertEqual(self.server.bodies("/api/generate"), [{"model": "petit:4b", "keep_alive": 0}])

    def test_another_machine_is_never_called(self):
        for value, port in (("192.168.1.20:9999", 11434), ("http://localhost:5000/", 5000), ("0.0.0.0:7000", 7000),
                            ("0.0.0.0", 11434), (":6000", 6000), ("", 11434)):
            with mock.patch.dict(os.environ, {"OLLAMA_HOST": value}):
                self.assertEqual(local._ollama_port(), port, value)


class LmStudioTests(LocalCase):
    def setUp(self):
        super().setUp()
        self.running, self.commands, self.instances, self.failures = False, [], [], 0
        self.server = self.serve({
            "/api/v1/models": lambda _body: {"models": [
                {"type": "llm", "key": "qwen", "display_name": "Qwen", "params_string": "35B", "size_bytes": 36981013824,
                 "max_context_length": 131072, "loaded_instances": self.instances,
                 "capabilities": {"reasoning": {"allowed_options": ["on", "off"], "default": "on"}}},
                {"type": "llm", "key": "muet", "loaded_instances": [], "capabilities": {}},
                {"type": "embedding", "key": "vecteurs", "loaded_instances": []}]},
            "/api/v1/chat": self.chat,
        })
        self.patch(local.LmStudio, "_run", self.run_lms)
        self.patch(local.time, "sleep")

    def chat(self, _body):
        if self.failures:
            self.failures -= 1
            self.instances = []
            return 500, {"error": {"message": "terminated"}}
        return {"output": [{"type": "reasoning", "content": "je réfléchis"}, {"type": "message", "content": ANSWER}]}

    def run_lms(self, *args, timeout=60):
        self.commands.append(args)
        if args[:2] == ("server", "status"):
            return 0, json.dumps({"running": self.running, "port": self.server.port}), ""
        if args[:2] in (("server", "start"), ("server", "stop")):
            self.running = args[1] == "start"
        if args[0] == "load":
            self.instances = [{"id": args[args.index("--identifier") + 1],
                               "config": {"context_length": int(args[args.index("--context-length") + 1])}}]
        if args[0] == "unload":
            self.instances = []
        return 0, "", ""

    def did(self, *words):
        return [command for command in self.commands if command[:len(words)] == words]

    def test_loads_asks_then_leaves_everything_as_found(self):
        engine = self.engine("lmstudio", "qwen", "off")
        self.assertEqual(engine.ask("x"), ANSWER)  # le raisonnement n'est pas dans la réponse
        self.assertEqual(engine.ask("y"), ANSWER)
        body = self.server.bodies("/api/v1/chat")[0]
        self.assertEqual((body["model"], body["reasoning"], body["store"]), ("moodle-bridge", "off", False))
        (load,) = self.did("load")  # un seul chargement pour deux demandes, avec une durée de vie
        self.assertIn("--ttl", load)
        local.release()
        self.assertEqual((self.running, self.instances), (False, []))
        self.assertEqual(self.did("unload"), [("unload", "moodle-bridge")])

    def test_uses_the_model_already_loaded_by_the_user(self):
        self.running, self.instances = True, [{"id": "à moi", "config": {"context_length": 65536}}]
        self.engine("lmstudio", "qwen").ask("x")
        self.assertEqual(self.server.bodies("/api/v1/chat")[0]["model"], "à moi")
        local.release()
        self.assertEqual(self.did("load") + self.did("unload") + self.did("server", "stop"), [])

    def test_a_crash_is_retried_once_then_explained(self):
        self.failures = 1
        self.assertEqual(self.engine("lmstudio", "qwen").ask("x"), ANSWER)
        self.assertEqual(len(self.did("load")), 2)
        self.failures = 2
        with self.assertRaisesRegex(llm.EngineError, "s'arrête tout seul"):
            self.engine("lmstudio", "qwen").ask("x")

    def test_levels_only_when_the_model_has_them(self):
        rows = {row["id"]: row for row in ai.list_models("lmstudio")}
        self.assertEqual(list(rows), ["qwen", "muet"])
        self.assertEqual(([level["id"] for level in rows["qwen"]["reasoning"]], rows["muet"]["reasoning"]), ([None, "off", "on"], []))
        self.assertEqual(rows["qwen"]["hint"], "35B · 37,0 Go")
        self.engine("lmstudio", "muet", "high").ask("x")
        self.assertNotIn("reasoning", self.server.bodies("/api/v1/chat")[-1])

    def test_glance_starts_nothing(self):
        self.assertEqual(local.glance("lmstudio", "/outils/lms"), (False, []))
        self.assertEqual(self.commands, [("server", "status", "--json", "--quiet")])


class StrataTests(LocalCase):
    def setUp(self):
        super().setUp()
        self.family, self.missing, self.commands, self.up = "nemochonk", 0, [], False
        self.server = self.serve({
            "/health": lambda _body: {"status": "ok", "service": "strata", "model": "compact", "family": self.family,
                                      "max_context": 180000, "api_key": True},
            "/v1/chat/completions": lambda body: {"model": body["model"], "choices": [
                {"message": {"content": ANSWER, "reasoning_content": "hum"}}]},
        })
        self.patch(local.Strata, "DEFAULT_PORT", 1)  # le vrai Strata de la machine ne doit pas répondre
        self.patch(local.Strata, "_run", self.run_strata)

    def run_strata(self, *args, timeout=60):
        self.commands.append(args)
        if "--list-presets" in args:
            out = {"presets": [{"name": "Mon réglage", "family": "nemochonk", "model": "nemochonk-compact", "context": 180000, "port": 5}]}
        elif "--status" in args:
            out = {"running": [{"name": "autre", "port": self.server.port, "state": "ready"}] if self.up else []}
        elif "--show-key" in args:
            return 0, "clé-du-serveur", ""
        elif "--plan" in args:
            out = {"ok": True, "plan": {"download": {"gb": self.missing}}}
        elif "--stop" in args:
            self.up, out = False, {}
        else:
            self.up, out = True, {"ok": True, "urls": [f"http://127.0.0.1:{self.server.port}"]}
        return 0, "ligne de journal\n" + json.dumps(out), ""

    def started(self):
        return [c for c in self.commands if "--no-tui" in c]

    def test_starts_the_preset_asks_then_stops_it(self):
        engine = self.engine("strata", "Mon réglage", "low")
        self.assertEqual(engine.ask("x"), ANSWER)
        self.assertEqual(engine.ask("y"), ANSWER)
        self.assertEqual(len(self.started()), 1)
        self.assertEqual(self.server.bodies("/v1/chat/completions")[0]["reasoning_effort"], "low")
        local.release()
        self.assertIn(("launch", "--stop", "--preset", "Mon réglage"), self.commands)

    def test_levels_follow_the_family(self):
        (row,) = ai.list_models("strata")
        self.assertEqual([level["id"] for level in row["reasoning"]], [None, "off", "low", "high", "max"])
        self.assertEqual(row["hint"], "nemochonk-compact · contexte 180 K")
        for family, level, sent in (("nemochonk", "off", {"reasoning_effort": "none"}), ("nemochonk", "medium", {}),
                                    ("qwen4", "xhigh", {"reasoning_effort": "xhigh"}), (None, "medium", {"reasoning_effort": "medium"}),
                                    ("ling32", "on", {"chat_template_kwargs": {"enable_thinking": True}})):
            self.family = family
            self.engine("strata", "Mon réglage", level).ask("x")
            body = self.server.bodies("/v1/chat/completions")[-1]
            self.assertEqual({k: body[k] for k in ("reasoning_effort", "chat_template_kwargs") if k in body}, sent, family)

    def test_never_downloads_and_never_stops_the_user_s_model(self):
        self.missing = 40
        with self.assertRaisesRegex(llm.EngineError, "télécharger 40,0 Go"):
            self.engine("strata", "Mon réglage").ask("x")
        self.assertEqual(self.started(), [])
        self.up = True  # un autre modèle tourne déjà : il sert tel quel
        self.assertEqual(self.engine("strata", "Mon réglage").ask("x"), ANSWER)
        local.release()
        self.assertTrue(self.up)
        self.assertEqual(self.started(), [])


class RunTests(unittest.TestCase):
    def test_run_does_not_wait_for_a_server_left_behind(self):
        class Python(local.Tool):
            engine = "ollama"
        child = "import time; time.sleep(8)"
        code = (f"import subprocess, sys; subprocess.Popen([sys.executable, '-c', {child!r}]); "
                "sys.stdout.buffer.write('prêt'.encode()); sys.exit(3)")
        start = time.time()
        self.assertEqual(Python(sys.executable)._run("-c", code), (3, "prêt", ""))
        self.assertLess(time.time() - start, 6)
        with self.assertRaises(llm.EngineError):
            Python("/introuvable")._run("x")


class SettingsTests(LocalCase):
    ROWS = [{"id": "petit:4b", "label": "petit:4b", "hint": "", "reasoning": local.level_rows(["off", "on"], "on")},
            {"id": "autre:9b", "label": "autre:9b", "hint": "", "reasoning": []}]

    def setUp(self):
        super().setUp()
        self.patch(ai, "locate", llm.locate)
        tmp = Path(tempfile.mkdtemp(prefix="mb-local-"))
        self.path = tmp / ".moodle-bridge" / "config.json"
        self.path.parent.mkdir()
        self.path.write_text(json.dumps({"site": "https://moodle.test", "courses": {}, "classify": {"engine": "none"}}))

    def test_apply_and_describe(self):
        with self.assertRaisesRegex(ai.AiError, "indiquer le modèle"):
            ai.apply(self.path, "ollama")
        ai.apply(self.path, "ollama", "petit:4b", reasoning="low")
        now = ai.current(config.load(self.path))
        self.assertEqual((now["engine"], now["local"], now["model"], now["reasoning"]), ("ollama", True, "petit:4b", "low"))
        self.assertEqual(ai.describe(now), "Ollama, modèle petit:4b, raisonnement léger")
        cfg = config.load(self.path)  # une tâche sans réglage propre suit, raisonnement compris
        self.assertEqual(llm.settings_for(cfg.data["summaries"], cfg.data["classify"])["reasoning"], "low")
        ai.apply(self.path, "ollama", "autre:9b")  # autre modèle : le niveau du précédent ne suit pas
        self.assertIsNone(ai.current(config.load(self.path))["reasoning"])
        with self.assertRaises(ai.AiError):
            ai.apply(self.path, "claude-cli", "haiku", reasoning="low")

    def test_engines_describe_every_tool_without_starting_one(self):
        with mock.patch.object(ai, "logged_in", return_value=None), mock.patch.object(ai, "models", return_value=[]), \
                mock.patch.object(local, "glance", return_value=(False, [])):
            found = ai.engines({"engine": "ollama", "model": "petit:4b", "command": None, "reasoning": "low"})
        self.assertEqual([e["id"] for e in found],
                         ["claude-cli", "codex-cli", "gemini-cli", "ollama", "lmstudio", "strata", "command", "none"])
        ollama = found[3]
        self.assertEqual((ollama["kind"], ollama["running"], ai.state(ollama)), ("local", False, "installé"))
        # Serveur arrêté : liste incomplète, à demander par `ai models` ; Strata donne la sienne sans serveur
        self.assertEqual([e["models_complete"] for e in found[3:6]], [False, False, True])
        # Le réglage actuel reste visible, même serveur arrêté
        self.assertEqual(ollama["models"][0]["id"], "petit:4b")
        self.assertEqual(ollama["models"][0]["reasoning"], [{"id": "low", "label": "Léger"}])
        for engine in found[:5]:
            self.assertRegex(engine["install_command"], r"^(irm|curl) .*https://")

    def test_install_runs_the_official_command_then_offers_what_is_missing(self):
        asked = []

        def ask(question):
            asked.append(question)
            return "o"
        with mock.patch.object(ai.subprocess, "call", return_value=0) as call, \
                mock.patch.object(ai, "logged_in", return_value=False), mock.patch.object(ai, "login") as login, \
                contextlib.redirect_stdout(io.StringIO()) as shown:
            self.assertEqual(ai.install("claude-cli", ask), 0)
        args = call.call_args[0][0]
        self.assertEqual(args[-1], ai.INSTALL["claude-cli"]["windows" if system.IS_WINDOWS else "unix"])
        self.assertEqual(args[0], "powershell" if system.IS_WINDOWS else "/bin/sh")
        self.assertIn(args[-1], shown.getvalue())  # la commande est montrée avant d'être lancée
        login.assert_called_once()
        self.assertEqual(len(asked), 1)
        with mock.patch.object(ai.subprocess, "call", return_value=1), mock.patch.object(ai, "locate", return_value=None), \
                contextlib.redirect_stdout(io.StringIO()) as shown:
            self.assertEqual(ai.install("ollama", ask), 1)
        self.assertIn("https://ollama.com/download", shown.getvalue())
        with self.assertRaises(ai.AiError):
            ai.install("command")

    def test_add_model_checks_the_name(self):
        with mock.patch.object(ai, "list_models", return_value=[]), mock.patch.object(ai.subprocess, "call", return_value=0) as call, \
                contextlib.redirect_stdout(io.StringIO()):
            ai.add_model("ollama", lambda _q: "")
            self.assertEqual(call.call_args[0][0][1:], ["pull", ai.OLLAMA_EXAMPLE])
            for name in ("--help", "x; calc", "a b"):
                with self.assertRaises(ai.AiError):
                    ai.add_model("ollama", lambda _q, name=name: name)

    def test_wizard_answers(self):
        def chosen(**answers):
            return wizard.choose_engine(wizard.Prompter({"engine": "ollama", **answers}))
        with mock.patch.object(ai, "list_models", return_value=self.ROWS) as listed:
            self.assertEqual(chosen(model="autre:9b", reasoning="low"),
                             {"engine": "ollama", "command": "/outils/ollama", "model": "autre:9b", "reasoning": "low"})
            listed.assert_not_called()
            answer = chosen()  # sans modèle donné : le premier installé, au niveau conseillé
            self.assertEqual((answer["model"], answer["reasoning"]), ("petit:4b", "off"))
        with mock.patch.object(ai, "list_models", return_value=[]):
            with self.assertRaisesRegex(wizard.Abort, "aucun modèle"):
                chosen()

    def test_wizard_interrupted_while_choosing_a_model(self):
        prompter = wizard.Prompter(ask=mock.Mock(side_effect=KeyboardInterrupt))
        with mock.patch.object(ai, "list_models", return_value=self.ROWS), contextlib.redirect_stdout(io.StringIO()), \
                self.assertRaisesRegex(wizard.Abort, "interrompue"):
            wizard.local_engine(prompter, "ollama", "/outils/ollama")

    def test_interactive_choice_of_model_and_level(self):
        answers = iter(["4", "1", "2", "n"])  # Ollama, premier modèle, sans raisonnement, pas d'essai
        with mock.patch.object(ai, "logged_in", return_value=None), mock.patch.object(ai, "models", return_value=[]), \
                mock.patch.object(local, "glance", return_value=(False, [])), \
                mock.patch.object(ai, "list_models", return_value=self.ROWS), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(ai.interactive(self.path, ask=lambda _q: next(answers)), 0)
        now = ai.current(config.load(self.path))
        self.assertEqual((now["engine"], now["model"], now["reasoning"]), ("ollama", "petit:4b", "off"))

    @unittest.skipUnless(system.IS_WINDOWS, "PATH du registre de Windows")
    def test_path_follows_new_installations(self):
        with mock.patch.dict(os.environ, {"PATH": r"C:\Mon dossier"}):
            system.refresh_path()
            folders = os.environ["PATH"].lower().split(os.pathsep)
            self.assertEqual(folders[0], r"c:\mon dossier")  # l'ordre du processus reste prioritaire
            self.assertTrue(any(folder.rstrip("\\").endswith("system32") for folder in folders))
            system.refresh_path()
            self.assertEqual(len(folders), len(os.environ["PATH"].split(os.pathsep)))  # aucun doublon


if __name__ == "__main__":
    unittest.main()
