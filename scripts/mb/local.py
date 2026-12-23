"""IA locales : Ollama, LM Studio et Strata, interrogées par leur serveur sur cet ordinateur.

Rien ne quitte la machine : le pont ne parle qu'à 127.0.0.1, sans proxy, et refuse les modèles « cloud » qu'Ollama
présente à côté des siens. Il ne télécharge jamais de modèle pendant un passage, et laisse l'ordinateur comme il l'a
trouvé : le serveur et le modèle qu'il a démarrés sont arrêtés à la fin du processus (`release`).

Chaque outil donne ses modèles et, pour chacun, les niveaux de raisonnement qu'il accepte :
- Ollama : les modèles téléchargés, leurs niveaux selon `/api/show` ;
- LM Studio : les modèles téléchargés, leurs niveaux selon `/api/v1/models` ;
- Strata : les préréglages de lancement (un modèle, son contexte, ses options), les niveaux de leur famille.
"""

import atexit
import http.client
import json
import os
import re
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor

from . import llm, system

LABELS = {"ollama": "Ollama", "lmstudio": "LM Studio", "strata": "Strata"}
# Niveaux de raisonnement, du plus court au plus long ; « on » : modèle qui n'a qu'un interrupteur
LEVELS = {"off": "Aucun", "on": "Activé", "minimal": "Minimal", "low": "Léger", "medium": "Moyen", "high": "Élevé",
          "xhigh": "Très élevé", "max": "Maximal"}
# Un gros modèle, en partie sur le processeur, met parfois plusieurs minutes à se charger puis à répondre
MIN_TIMEOUT_S = 900
LOAD_TIMEOUT_S = 900
# Contexte réservé pour une demande : sans lui, Ollama coupe en silence le début d'une longue demande, et LM Studio
# réserve tout ce que la mémoire permet. Les paliers évitent de recharger le modèle à chaque demande un peu plus longue
CONTEXTS = (8192, 16384, 24576, 32768, 49152, 65536, 98304, 131072, 196608, 262144)
CHARS_PER_TOKEN = 2.5  # prudent : noms de fichiers et identifiants se découpent plus que la prose
ANSWER_TOKENS = 4096   # 40 fichiers à ranger : environ 3 000 jetons
THINKING_TOKENS = {"off": 0, "minimal": 2048, "low": 4096, "medium": 8192}
MORE_THINKING_TOKENS = 12288


class HttpError(llm.EngineError):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status


# ---------------------------------------------------------------- échanges avec les serveurs

_DIRECT = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def _error_text(exc):
    """Message d'une réponse en erreur : {"error": "…"} (Ollama) ou {"error": {"message": "…"}} (les autres)."""
    try:
        error = json.loads(exc.read().decode("utf-8")).get("error")
    except (OSError, ValueError, AttributeError):
        error = None
    return str(error.get("message") if isinstance(error, dict) else error or f"erreur HTTP {exc.code}")[:400]


def request(url, body=None, timeout=10, key=None):
    """Réponse JSON d'un serveur de cet ordinateur (POST si `body` est donné)."""
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = f"Bearer {key}"
    data = None if body is None else json.dumps(body, ensure_ascii=False).encode("utf-8")
    try:
        with _DIRECT.open(urllib.request.Request(url, data=data, headers=headers), timeout=timeout) as answer:
            return json.loads(answer.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        raise HttpError(exc.code, _error_text(exc)) from exc
    except (OSError, http.client.HTTPException, ValueError) as exc:
        if isinstance(getattr(exc, "reason", exc), socket.timeout):
            raise llm.EngineError(f"pas de réponse en {timeout} s") from exc
        raise llm.EngineError(f"le serveur local ne répond pas ({exc})") from exc


def _listening(port):
    """Vrai si un programme écoute sur ce port. Windows met 2 s à refuser une connexion locale : ne pas l'attendre."""
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=0.4):
            return True
    except OSError:
        return False


def _wait(ready, seconds, problem):
    end = time.time() + seconds
    while not ready():
        if time.time() > end:
            raise llm.EngineError(problem)
        time.sleep(0.3)


# ---------------------------------------------------------------- mise en forme

def _size(octets):
    return f"{octets / 1e9:.1f} Go".replace(".", ",") if octets else ""


def _hint(*parts):
    return " · ".join(str(part) for part in parts if part)


def level_rows(levels, default=None):
    """Choix de raisonnement d'un modèle, « par défaut » d'abord ; aucun si le modèle ne laisse pas le choix.

    Le niveau conseillé est le plus bref qui suffit à ranger des fichiers : par défaut, un modèle local qui raisonne met
    vite plusieurs minutes par demande, et dépasse le délai sur un ordinateur sans carte graphique.
    """
    levels = [level for level in levels if level]
    if len(levels) < 2:
        return []
    order = list(LEVELS)
    levels.sort(key=lambda level: order.index(level) if level in order else len(order))
    shown = f" ({LEVELS.get(default, default).lower()})" if default else ""
    best = next((level for level in ("low", "off") if level in levels), None)
    return [{"id": None, "label": f"Par défaut du modèle{shown}"}] + [
        {"id": level, "label": LEVELS.get(level, level.capitalize()),
         **({"hint": "conseillé", "advised": True} if level == best else {})} for level in levels]


def advised(model):
    """Niveau de raisonnement conseillé pour un modèle de `models`, None s'il n'y en a pas."""
    return next((level["id"] for level in model.get("reasoning") or [] if level.get("advised")), None)


def budget(text, level, limit=None):
    """(contexte, place pour la réponse), en jetons, pour une demande de cette longueur.

    `level` : niveau de raisonnement attendu (« off » : aucun) ; `limit` : contexte maximal du modèle.
    """
    asked = int(len(text) / CHARS_PER_TOKEN) + 256
    answer = ANSWER_TOKENS + THINKING_TOKENS.get(level, MORE_THINKING_TOKENS)
    context = next((size for size in CONTEXTS if size >= asked + answer), CONTEXTS[-1])
    if limit:
        context = min(context, int(limit))
    if context - asked < 1024:
        raise llm.EngineError(f"demande trop longue pour ce modèle, qui ne lit que {context} jetons à la fois : "
                              "choisis-en un dont le contexte est plus grand")
    return context, min(answer, context - asked)


# ---------------------------------------------------------------- outils

class Tool:
    """Un outil local. `models` et `ask` démarrent son serveur au besoin, `running` ne démarre jamais rien."""

    engine = ""
    needs_server = True  # la liste des modèles demande que le serveur soit en marche

    def __init__(self, path):
        self.path = path
        self.label = LABELS[self.engine]

    def _run(self, *args, timeout=60):
        """(code, sortie, erreurs) d'une commande de l'outil. Sorties dans des fichiers et non des tubes : un serveur
        lancé par la commande peut garder un tube ouvert, et la lecture n'en finirait pas."""
        with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
            try:
                code = subprocess.run([self.path, *args], stdin=subprocess.DEVNULL, stdout=out, stderr=err,
                                      timeout=timeout, creationflags=system.NO_WINDOW).returncode
            except subprocess.TimeoutExpired as exc:
                raise llm.EngineError(f"{self.label} n'a pas répondu en {timeout} s") from exc
            except OSError as exc:
                raise llm.EngineError(f"{self.label} indisponible : {exc}") from exc
            texts = []
            for stream in (out, err):
                stream.seek(0)
                texts.append(stream.read().decode("utf-8", "replace").strip())
        return code, texts[0], texts[1]

    def _json(self, *args, timeout=60):
        """Réponse JSON d'une commande de l'outil (dernière ligne lisible), {} sinon."""
        _code, out, _err = self._run(*args, timeout=timeout)
        for line in reversed(out.splitlines()):
            try:
                found = json.loads(line)
            except ValueError:
                continue
            if isinstance(found, dict):
                return found
        return {}

    def running(self):
        raise NotImplementedError

    def models(self):
        raise NotImplementedError

    def ask(self, model, level, system_prompt, prompt, timeout):
        """(réponse, modèle qui a répondu)."""
        raise NotImplementedError

    def release(self):
        """Arrête ce que le pont a démarré, rien d'autre."""


def _ollama_port():
    """Port d'Ollama sur cet ordinateur : OLLAMA_HOST peut le changer. Une autre machine n'est jamais appelée."""
    value = re.sub(r"^\w+://", "", os.environ.get("OLLAMA_HOST") or "").rstrip("/")
    match = re.fullmatch(r"(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\])?:(\d+)", value)
    return int(match.group(1)) if match else 11434


class Ollama(Tool):
    engine = "ollama"

    def __init__(self, path):
        super().__init__(path)
        self.port = _ollama_port()
        self.process = None   # serveur démarré par le pont
        self.loaded = set()   # modèles chargés par le pont
        self.context = 0

    def _call(self, route, body=None, timeout=20):
        return request(f"http://127.0.0.1:{self.port}{route}", body, timeout)

    def running(self):
        if not _listening(self.port):
            return False
        try:
            return "version" in self._call("/api/version", timeout=5)
        except llm.EngineError:
            return False

    def _start(self):
        if self.running():
            return
        try:
            self.process = subprocess.Popen(
                [self.path, "serve"], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                creationflags=system.NO_WINDOW, start_new_session=not system.IS_WINDOWS)
        except OSError as exc:
            raise llm.EngineError(f"Ollama ne démarre pas : {exc}") from exc
        _wait(self.running, 40, "Ollama ne démarre pas : ouvre-le une fois, puis réessaie")

    @staticmethod
    def _remote(info):
        return bool(info.get("remote_host") or info.get("remote_model"))

    @staticmethod
    def _levels(info):
        """(niveaux acceptés, niveau par défaut) : `thinking`, ou la seule capacité « thinking » avant Ollama 0.40."""
        names = {True: "on", False: "off"}
        thinking = info.get("thinking")
        if isinstance(thinking, dict):
            default = thinking.get("default")
            return ([names.get(value, value) for value in thinking.get("values") or []],
                    names.get(default, default) or None)
        return (["off", "on"], "on") if "thinking" in (info.get("capabilities") or []) else ([], None)

    def _show(self, model):
        try:
            return self._call("/api/show", {"model": model})
        except llm.EngineError:
            return {}

    def models(self):
        self._start()
        listed = [m for m in self._call("/api/tags").get("models") or [] if m.get("name") and not self._remote(m)]
        with ThreadPoolExecutor(8) as pool:
            infos = list(pool.map(lambda m: self._show(m["name"]), listed))
        rows = []
        for model, info in zip(listed, infos):
            if "completion" not in (info.get("capabilities") or ["completion"]) or self._remote(info):
                continue  # modèle d'indexation, ou servi par Internet
            name = re.sub(r":latest$", "", model["name"])
            rows.append({"id": model["name"], "label": name,
                         "hint": _hint((model.get("details") or {}).get("parameter_size"), _size(model.get("size"))),
                         "reasoning": level_rows(*self._levels(info))})
        return rows

    def ask(self, model, level, system_prompt, prompt, timeout):
        self._start()
        try:
            info = self._call("/api/show", {"model": model})
        except HttpError as exc:
            if exc.status == 404:
                raise llm.EngineError(f"le modèle « {model} » n'est pas installé dans Ollama "
                                      f"(à télécharger avec : ollama pull {model})") from exc
            raise
        if self._remote(info):
            raise llm.EngineError(f"« {model} » tourne sur les serveurs d'Ollama, pas sur cet ordinateur : "
                                  "choisis un modèle téléchargé")
        levels, default = self._levels(info)
        limit = next((value for key, value in (info.get("model_info") or {}).items()
                      if key.endswith(".context_length")), None)
        thinking = (level if level in levels else default or "on") if levels not in ([], ["off"]) else "off"
        context, answer = budget(system_prompt + prompt, thinking, limit)
        self.context = max(self.context, context)
        name = model if ":" in model.rpartition("/")[2] else f"{model}:latest"
        if all(name not in (m.get("name"), m.get("model")) for m in self._call("/api/ps").get("models") or []):
            self.loaded.add(name)
        body = {"model": model, "stream": False, "format": "json",
                "options": {"num_ctx": self.context, "num_predict": answer},
                "messages": [{"role": "system", "content": system_prompt}, {"role": "user", "content": prompt}]}
        if level in levels:
            body["think"] = {"on": True, "off": False}.get(level, level)
        found = self._call("/api/chat", body, timeout)
        if not (found.get("message") or {}).get("content", "").strip():
            # Certains modèles qui raisonnent ne rendent rien quand le format leur est imposé
            del body["format"]
            found = self._call("/api/chat", body, timeout)
        return (found.get("message") or {}).get("content") or "", found.get("model") or model

    def release(self):
        for name in self.loaded:
            try:
                self._call("/api/generate", {"model": name, "keep_alive": 0}, timeout=15)
            except llm.EngineError:
                pass
        if self.process:
            if self.loaded:
                try:  # le modèle déchargé d'abord : son processus survivrait au serveur, avec sa mémoire
                    _wait(lambda: not self._call("/api/ps").get("models"), 15, "")
                except llm.EngineError:
                    pass
            self.process.terminate()
            try:
                self.process.wait(10)
            except subprocess.TimeoutExpired:
                self.process.kill()
            self.process = None
        self.loaded.clear()


class LmStudio(Tool):
    """Le modèle est chargé par `lms load`, sous un nom propre au pont et avec une durée de vie : il se décharge de
    lui-même si le pont est interrompu, et un modèle déjà chargé par l'utilisateur n'est jamais touché."""

    engine = "lmstudio"
    IDENTIFIER = "moodle-bridge"
    TTL_S = 600

    def __init__(self, path):
        super().__init__(path)
        self.port = 1234
        self.started = False  # serveur allumé par le pont
        self.loaded = False   # modèle chargé par le pont
        self.context = 0

    def _call(self, route, body=None, timeout=20):
        try:
            return request(f"http://127.0.0.1:{self.port}{route}", body, timeout, os.environ.get("LM_API_TOKEN"))
        except HttpError as exc:
            if exc.status in (401, 403):
                raise llm.EngineError("LM Studio demande un jeton d'API : désactive « Require Authentication » dans "
                                      "Developer › Server Settings") from exc
            raise

    def running(self):
        state = self._json("server", "status", "--json", "--quiet", timeout=20)
        self.port = int(state.get("port") or self.port)
        return bool(state.get("running"))

    def _start(self):
        if self.started or self.running():
            return
        _code, out, err = self._run("server", "start", timeout=120)
        if not self.running():
            raise llm.EngineError(f"le serveur de LM Studio ne démarre pas : {(err or out)[-300:]}")
        self.started = True

    @staticmethod
    def _levels(entry):
        reasoning = (entry.get("capabilities") or {}).get("reasoning") or {}
        return list(reasoning.get("allowed_options") or []), reasoning.get("default")

    def _entries(self):
        return [m for m in self._call("/api/v1/models").get("models") or [] if m.get("type") == "llm" and m.get("key")]

    def models(self):
        self._start()
        return [{"id": m["key"], "label": m.get("display_name") or m["key"],
                 "hint": _hint(m.get("params_string"), _size(m.get("size_bytes"))),
                 "reasoning": level_rows(*self._levels(m))} for m in self._entries()]

    def _entry(self, model):
        entries = self._entries()
        # Un modèle portant le nom du pont peut rester d'un passage interrompu : il est à lui
        self.loaded = any(loaded.get("id") == self.IDENTIFIER for m in entries for loaded in m.get("loaded_instances") or [])
        found = next((m for m in entries if m["key"] == model), None)
        if not found:
            raise llm.EngineError(f"le modèle « {model} » n'est plus dans LM Studio : choisis-en un autre")
        return found

    def _instance(self, entry):
        """Nom du modèle chargé, avec assez de contexte ; le charge au besoin."""
        for loaded in entry.get("loaded_instances") or []:
            if ((loaded.get("config") or {}).get("context_length") or 0) >= self.context:
                return loaded["id"]
        self._unload()
        code, out, err = self._run("load", entry["key"], "--identifier", self.IDENTIFIER, "--context-length",
                                   str(self.context), "--ttl", str(self.TTL_S), "-y", timeout=LOAD_TIMEOUT_S)
        if code:
            raise llm.EngineError(self._explain(_last_line(err or out)))
        self.loaded = True
        return self.IDENTIFIER

    @staticmethod
    def _explain(problem):
        """Le moteur de LM Studio (llama.cpp) peut s'arrêter tout seul, au chargement ou en pleine réponse."""
        if re.search(r"exited before|terminated|fetch failed", problem):
            return ("le moteur de LM Studio s'arrête tout seul avec ce modèle : essaie-le dans LM Studio, change de moteur "
                    "dans ses réglages (Runtime), ou choisis un autre modèle")
        return f"LM Studio n'arrive pas à charger ce modèle : {problem}"

    def ask(self, model, level, system_prompt, prompt, timeout):
        self._start()
        entry = self._entry(model)
        levels, default = self._levels(entry)
        thinking = (level if level in levels else default or "on") if levels else "off"
        context, answer = budget(system_prompt + prompt, thinking, entry.get("max_context_length"))
        self.context = max(self.context, context)
        body = {"input": prompt, "system_prompt": system_prompt, "stream": False, "store": False,
                "max_output_tokens": answer}
        if level in levels:
            body["reasoning"] = level
        for last in (False, True):
            body["model"] = self._instance(entry)
            try:
                found = self._call("/api/v1/chat", body, timeout)
                break
            except HttpError as exc:
                if last or exc.status < 500:
                    raise llm.EngineError(self._explain(str(exc)) if exc.status >= 500 else f"LM Studio : {exc}") from exc
                # Le moteur s'est arrêté en pleine réponse : recharger le modèle et redemander, une fois
                self._unload()
                time.sleep(2)
                entry = self._entry(model)
        text = "".join(item.get("content") or "" for item in found.get("output") or [] if item.get("type") == "message")
        return text, model

    def _unload(self):
        if self.loaded:
            self._run("unload", self.IDENTIFIER, timeout=60)
            self.loaded = False

    def release(self):
        self._unload()
        if self.started:
            self._run("server", "stop", timeout=30)
            self.started = False


# Niveaux acceptés par famille de modèles, noms des préréglages comme du serveur (Strata 0.2.37 ne les donne nulle
# part ; un niveau inconnu est refusé). Dernière ligne : Qwen 3.x et les autres
STRATA_LEVELS = (
    ("nemochonk", ("off", "low", "high", "max")),
    ("qwen4", ("off", "low", "high", "xhigh")),
    ("hy4-flash", ("off", "low", "high", "max")),
    ("hy4", ("off", "high", "max")),
    ("inkling", ("off", "minimal", "low", "medium", "high", "xhigh", "max")),
    ("ling", ("off", "on")),
    ("", ("off", "low", "medium", "high")),
)


class Strata(Tool):
    """Un « modèle » est ici un préréglage de `strata launch`. Un modèle déjà en marche sert tel quel, même s'il est
    issu d'un autre préréglage : l'arrêter gênerait l'utilisateur, et deux ne tiennent pas ensemble en mémoire."""

    engine = "strata"
    needs_server = False
    DEFAULT_PORT = 8080

    def __init__(self, path):
        super().__init__(path)
        self.preset = None  # préréglage démarré par le pont
        self.url = None

    @staticmethod
    def _levels(family):
        return next(levels for prefix, levels in STRATA_LEVELS if (family or "").startswith(prefix))

    def _health(self, url):
        """Réponse de /health si c'est bien Strata, {} sinon."""
        try:
            port = int(url.rpartition(":")[2].strip("/"))
            found = request(f"{url}/health", timeout=5) if _listening(port) else {}
        except (llm.EngineError, ValueError):
            return {}
        return found if isinstance(found, dict) and found.get("service") == "strata" else {}

    def _servers(self, preset=None):
        """Adresses des serveurs Strata en marche, celui du préréglage demandé d'abord."""
        rows = self._json("launch", "--status", "--output", "json").get("running") or []
        rows.sort(key=lambda row: (row.get("port") or 0) != (preset or {}).get("port"))
        urls = [f"http://127.0.0.1:{row['port']}" for row in rows if row.get("port")]
        default = f"http://127.0.0.1:{self.DEFAULT_PORT}"  # serveur lancé autrement que par `strata launch`
        return urls + ([default] if default not in urls and self._health(default) else [])

    def _presets(self):
        return [p for p in self._json("launch", "--list-presets", "--output", "json").get("presets") or [] if p.get("name")]

    def running(self):
        return bool(self._servers())

    def models(self):
        rows = []
        for preset in self._presets():
            context = f"contexte {preset['context'] // 1000} K" if preset.get("context") else ""
            rows.append({"id": preset["name"], "label": preset["name"], "hint": _hint(preset.get("model"), context),
                         "reasoning": level_rows(self._levels(preset.get("family")))})
        return rows

    def _start(self, name):
        """Adresse du serveur ; démarre le préréglage si Strata est arrêté, sans rien télécharger."""
        preset = next((p for p in self._presets() if p["name"] == name), None)
        found = self._servers(preset)
        if found:
            _wait(lambda: self._health(found[0]).get("status") == "ok", LOAD_TIMEOUT_S, "Strata ne finit pas de démarrer")
            return found[0]
        if not preset:
            raise llm.EngineError(f"le préréglage « {name} » n'existe plus dans Strata : choisis-en un autre")
        if system.IS_WINDOWS and re.search(r'["%&|<>^!\r\n]', name):  # la commande de Strata est un fichier .cmd
            raise llm.EngineError(f"renomme le préréglage « {name} » : ce nom ne passe pas dans une commande Windows")
        plan = self._json("launch", "--preset", name, "--plan", "--output", "json", timeout=120)
        missing = ((plan.get("plan") or {}).get("download") or {}).get("gb") or 0
        if missing:
            raise llm.EngineError(f"Strata doit d'abord télécharger {_size(missing * 1e9)} : lance une fois ce préréglage "
                                  f"(strata launch --preset \"{name}\")")
        self.preset = name
        started = self._json("launch", "--preset", name, "--no-tui", "--yes", "--output", "json", timeout=LOAD_TIMEOUT_S)
        if not started.get("ok") or not started.get("urls"):
            problem = (started.get("error") or {}).get("message") or started.get("message") or "aucune réponse"
            raise llm.EngineError(f"Strata n'a pas démarré : {problem[:300]}")
        return started["urls"][0].rstrip("/")

    def _key(self, name):
        """Clé du serveur, demandée à Strata et gardée en mémoire le temps d'un passage."""
        code, out, _err = self._run("launch", "--show-key", "--preset", name)
        return out.splitlines()[-1].strip() if code == 0 and out else None

    def ask(self, model, level, system_prompt, prompt, timeout):
        if not self.url or not self._health(self.url):
            self.url = self._start(model)
        server = self._health(self.url)
        levels = self._levels(server.get("family"))
        thinking = level if level in levels else "high"
        _context, answer = budget(system_prompt + prompt, thinking, server.get("max_context"))
        body = {"model": server.get("model"), "stream": False, "max_tokens": answer,
                "messages": [{"role": "system", "content": system_prompt}, {"role": "user", "content": prompt}]}
        if level in levels and "on" in levels:
            body["chat_template_kwargs"] = {"enable_thinking": level == "on"}
        elif level in levels:
            body["reasoning_effort"] = "none" if level == "off" else level
        found = request(f"{self.url}/v1/chat/completions", body, timeout,
                        self._key(model) if server.get("api_key") else None)
        message = (found.get("choices") or [{}])[0].get("message") or {}
        return message.get("content") or "", found.get("model") or server.get("model") or model

    def release(self):
        if self.preset:
            self._run("launch", "--stop", "--preset", self.preset, timeout=200)
            self.preset = self.url = None


CLASSES = {"ollama": Ollama, "lmstudio": LmStudio, "strata": Strata}


def _last_line(text):
    """Dernière ligne utile d'une commande de terminal, sans ses codes de couleur ni sa barre de progression."""
    text = re.sub(r"\x1b\[[0-9;?]*[A-Za-z]", "", text).replace("\r", "\n")
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    return lines[-1][-300:] if lines else "aucune explication"


# ---------------------------------------------------------------- accès

_tools = {}


def tool(engine, command=None):
    """L'outil, partagé par toutes les tâches d'un passage : son modèle n'est chargé qu'une fois."""
    if engine not in _tools:
        path = llm.locate(engine, command)
        if not path:
            raise llm.EngineError(f"{LABELS[engine]} n'est pas installé")
        if not _tools:
            atexit.register(release)
        _tools[engine] = CLASSES[engine](path)
    return _tools[engine]


def release():
    """Arrête ce que le pont a démarré ; appelé à la fin du processus."""
    while _tools:
        _engine, found = _tools.popitem()
        try:
            found.release()
        except (llm.EngineError, OSError):
            pass


def glance(engine, path, with_models=True):
    """(en marche, modèles) sans rien démarrer : la liste reste vide si elle demande un serveur arrêté."""
    found = CLASSES[engine](path)
    try:
        running = found.running()
        return running, found.models() if with_models and (running or not found.needs_server) else []
    except llm.EngineError:
        return False, []


class LocalEngine:
    """Moteur du pont, comme ceux de llm.py, au-dessus d'un outil local."""

    def __init__(self, engine, settings, system_prompt):
        self.name = engine
        self.command = settings.get("command")
        self.model = settings.get("model")
        self.reasoning = settings.get("reasoning")
        self.timeout = max(int(settings.get("timeout_s") or 0), MIN_TIMEOUT_S)
        self.system_prompt = system_prompt
        self.models_used = set()

    def ask(self, prompt):
        label = LABELS[self.name]
        if not self.model:
            raise llm.EngineError(f"aucun modèle choisi pour {label}")
        try:
            text, used = tool(self.name, self.command).ask(self.model, self.reasoning, self.system_prompt, prompt,
                                                           self.timeout)
        except HttpError as exc:
            raise llm.EngineError(f"{label} : {exc}") from exc
        self.models_used.add(used)
        text = text.rpartition("</think>")[2]  # raisonnement laissé dans la réponse par certains modèles
        if not text.strip():
            raise llm.NoAnswer(f"{label} n'a rien répondu")
        return text
