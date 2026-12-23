"""Choix de l'IA : outil (Claude Code, Codex, Gemini, une IA de cet ordinateur, autre commande ou aucune), modèle et
raisonnement, sans éditer de JSON.

Le pont n'a jamais de clé d'API : il passe par une ligne de commande déjà connectée à un compte, ou par une IA locale
(Ollama, LM Studio, Strata : voir local.py). Ce module dit lesquelles sont présentes et prêtes, liste leurs modèles,
change le réglage par défaut (`classify`, que les résumés d'annonces et les énigmes des notes suivent), installe un
outil par sa commande officielle et lance la connexion. Il sert aux applications (`ai status --json`, `ai models`,
`ai set`, `ai install`, `ai login`), aux lanceurs `Choisir-IA` du dépôt et au terminal (`ai`, sans action : questions
pas à pas).
"""

import functools
import json
import os
import platform
import re
import shutil
import subprocess
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from . import config, llm, local, system, util

locate = llm.locate
LABELS = {"claude-cli": "Claude Code", "codex-cli": "Codex", "gemini-cli": "Gemini", **local.LABELS,
          "command": "Autre commande", "none": "Aucune IA"}
HINTS = {"claude-cli": "abonnement Claude", "codex-cli": "compte ChatGPT",
         "gemini-cli": "compte Google (Antigravity ou Gemini CLI)",
         "ollama": "modèles téléchargés dans Ollama",
         "lmstudio": "modèles téléchargés dans LM Studio",
         "strata": "gros modèles, carte graphique récente",
         "command": "la demande arrive sur l'entrée standard",
         "none": "rangement par section, pas de résumés ni d'énigmes"}
CLAUDE_MODELS = [
    {"id": "haiku", "label": "Haiku 5.5", "hint": "rapide et économique, recommandé"},
    {"id": "sonnet", "label": "Sonnet 5.5", "hint": "plus fin, plus lent"},
    {"id": "opus", "label": "Opus", "hint": "le plus capable, le plus coûteux"},
]
# Alias de Gemini CLI, qui suivent ses nouvelles versions ; Antigravity, lui, liste les modèles du compte
GEMINI_MODELS = [
    {"id": "flash-lite", "label": "Flash-Lite", "hint": "rapide et économique, recommandé"},
    {"id": "flash", "label": "Flash", "hint": "équilibré"},
    {"id": "pro", "label": "Pro", "hint": "le plus capable, plus lent"},
]
# Antigravity et Gemini CLI n'ont pas de commande de connexion : la première ouverture propose de se connecter
LOGIN_ARGS = {"claude-cli": ["auth", "login"], "codex-cli": ["login"], "gemini-cli": []}
# Installation : page de l'outil et sa commande officielle, celle que sa documentation donne pour chaque système
INSTALL = {
    "claude-cli": {"url": "https://code.claude.com/docs/en/setup",
                   "windows": "irm https://claude.ai/install.ps1 | iex",
                   "unix": "curl -fsSL https://claude.ai/install.sh | bash"},
    "codex-cli": {"url": "https://github.com/openai/codex",
                  "windows": "irm https://chatgpt.com/codex/install.ps1 | iex",
                  "unix": "curl -fsSL https://chatgpt.com/codex/install.sh | sh"},
    # Antigravity CLI (agy) ; Gemini CLI, pour une offre payante ou une clé d'API : npm install -g @google/gemini-cli
    "gemini-cli": {"url": "https://antigravity.google",
                   "windows": "irm https://antigravity.google/cli/install.ps1 | iex",
                   "unix": "curl -fsSL https://antigravity.google/cli/install.sh | bash"},
    "ollama": {"url": "https://ollama.com/download",
               "windows": "irm https://ollama.com/install.ps1 | iex",
               "unix": "curl -fsSL https://ollama.com/install.sh | sh"},
    "lmstudio": {"url": "https://lmstudio.ai/download",
                 "windows": "irm https://lmstudio.ai/install.ps1 | iex",
                 "unix": "curl -fsSL https://lmstudio.ai/install.sh | bash"},
    "strata": {"url": "https://github.com/Niko1221/Strata",
               "windows": "irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 "
                          "| iex",
               "unix": "curl -fsSL --connect-timeout 15 --max-time 120 "
                       "https://github.com/Niko1221/Strata/releases/latest/download/install.sh -o install.sh "
                       "&& sh install.sh"},
}
OLLAMA_LIBRARY = "https://ollama.com/library"
OLLAMA_EXAMPLE = "qwen3.5:4b"  # petit modèle au raisonnement réglable, pour un ordinateur ordinaire (3 à 4 Go)
REGISTRY = "installs.json"
TEST_PROMPT = 'Réponds uniquement par cet objet JSON, sans rien autour : {"ok": true}'


class AiError(Exception):
    pass


# ---------------------------------------------------------------- commandes présentes

def install_command(engine):
    """Commande officielle d'installation pour ce système, None s'il n'y en a pas."""
    if engine == "strata" and system.IS_MAC and platform.machine() != "arm64":
        return None  # Strata demande une puce Apple
    return INSTALL.get(engine, {}).get("windows" if system.IS_WINDOWS else "unix")


def install_help(engine):
    """Comment installer l'outil, en une ligne, pour un message."""
    command = install_command(engine)
    return f"{command}  ({INSTALL[engine]['url']})" if command else INSTALL[engine]["url"]


def _quick(args, timeout=20):
    try:
        return subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=timeout,
                              stdin=subprocess.DEVNULL, creationflags=system.NO_WINDOW)
    except (OSError, subprocess.TimeoutExpired):
        return None


@functools.lru_cache(maxsize=4)
def _agy_models(path):
    """(code de sortie, sortie) de `agy models`, gardés pour la durée du processus : l'état de connexion et la liste
    des modèles posent la même question."""
    proc = _quick([path, "models"], timeout=30)
    return (None, "") if proc is None else (proc.returncode, (proc.stdout or "") + (proc.stderr or ""))


def antigravity_models(path):
    """Modèles du compte selon `agy models` (une ligne « identifiant<TAB>nom » chacun), None si la commande échoue."""
    code, output = _agy_models(path)
    if code != 0:
        return None
    rows = []
    for line in output.splitlines():
        slug, tab, label = line.partition("\t")
        if tab and slug.strip() and " " not in slug.strip():
            rows.append({"id": slug.strip(), "label": label.strip() or slug.strip(), "hint": ""})
    return rows


def logged_in(engine, path):
    """Vrai ou faux si la commande sait le dire, None sinon. De `claude auth status`, seul `loggedIn` est lu."""
    if not path or engine not in LOGIN_ARGS:
        return None
    if engine == "gemini-cli":
        if llm.is_antigravity(path):
            # agy n'a pas de commande d'état : la liste des modèles du compte ne s'obtient que connecté
            if antigravity_models(path):
                return True
            code, output = _agy_models(path)
            asks = ("sign in", "log in", "login", "not authenticated", "unauthenticated", "credentials")
            return False if code and any(word in output.lower() for word in asks) else None
        # Gemini CLI : identifiants enregistrés à la connexion, ou clé d'API (le fichier n'est pas lu)
        keys = ("GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS")
        saved = (Path.home() / ".gemini" / "oauth_creds.json").exists()
        return True if saved or any(os.environ.get(k) for k in keys) else None
    if engine == "claude-cli":
        proc = _quick([path, "auth", "status"])
        try:
            return bool(json.loads(proc.stdout).get("loggedIn")) if proc else None
        except ValueError:
            return None
    proc = _quick([path, "login", "status"])
    return None if proc is None else proc.returncode == 0


def models(engine, path):
    """Modèles proposés : alias de Claude Code, liste publique de Codex (`codex debug models`), modèles du compte
    Antigravity (`agy models`, le plus léger des Flash d'abord) ou alias de Gemini CLI."""
    if engine == "claude-cli":
        return [dict(m) for m in CLAUDE_MODELS]
    if engine == "gemini-cli" and path:
        if not llm.is_antigravity(path):
            return [dict(m) for m in GEMINI_MODELS]
        rows = antigravity_models(path) or []
        light = next((m for m in rows if "flash" in m["id"] and m["id"].endswith("-low")),
                     next((m for m in rows if "flash" in m["id"]), None))
        if light:
            light["hint"] = "rapide et économique, recommandé"
            rows = [light] + [m for m in rows if m is not light]
        return rows
    if engine == "codex-cli" and path:
        proc = _quick([path, "debug", "models"])
        try:
            listed = json.loads(proc.stdout).get("models", []) if proc and proc.returncode == 0 else []
        except ValueError:
            listed = []
        rows = [{"id": m["slug"], "label": m.get("display_name") or m["slug"], "hint": m.get("description") or ""}
                for m in listed if m.get("slug") and m.get("visibility", "list") == "list"]
        return [{"id": None, "label": "Modèle par défaut de Codex", "hint": "celui de ton compte"}] + rows
    return []


# ---------------------------------------------------------------- état et réglage

def current(cfg):
    conf = cfg.data["classify"]
    engine = (conf.get("engine") or "none").lower()
    model = conf.get("model") or (llm.DEFAULT_MODELS.get(engine) if engine != "none" else None)
    command = conf.get("command")
    reasoning = conf.get("reasoning") if engine in llm.LOCAL else None
    return {"engine": engine, "label": LABELS.get(engine, engine), "local": engine in llm.LOCAL, "model": model,
            "model_is_default": not conf.get("model"), "reasoning": reasoning,
            "reasoning_label": local.LEVELS.get(reasoning, reasoning),
            "command": command if isinstance(command, str) or command is None else " ".join(command)}


def describe(now):
    """Réglage actuel en une ligne : « Ollama, modèle qwen3.5:4b, raisonnement léger »."""
    return now["label"] + (f", modèle {now['model']}" if now["model"] else "") + (
        f", raisonnement {now['reasoning_label'].lower()}" if now["reasoning"] else "")


def overrides(cfg):
    """Tâches qui ont leur propre moteur ou modèle au lieu de suivre le réglage par défaut."""
    sections = {"summaries": cfg.data.get("summaries") or {}, "notes.mystery": (cfg.data.get("notes") or {}).get("mystery") or {}}
    keys = ("engine", "model", "command", "reasoning")
    return {name: {k: section[k] for k in keys if section.get(k)}
            for name, section in sections.items() if any(section.get(k) for k in keys)}


def _describe(engine, now, with_models):
    """Un outil : présent ou non, prêt ou non, avec ses modèles. Ne démarre rien."""
    chosen = now["engine"] == engine
    path = locate(engine, now["command"] if chosen else None)
    kind = "local" if engine in llm.LOCAL else "account"
    running, listed, complete = None, [], True
    if kind == "account":
        listed = models(engine, path) if with_models else []
    elif path:
        running, listed = local.glance(engine, path, with_models)
        complete = running or not local.CLASSES[engine].needs_server
    if chosen and now["model"] and all(m["id"] != now["model"] for m in listed):
        level = now.get("reasoning")
        listed.append({"id": now["model"], "label": now["model"], "hint": "réglage actuel",
                       "reasoning": [{"id": level, "label": local.LEVELS.get(level, level)}] if level else []})
    return {"id": engine, "label": LABELS[engine], "hint": HINTS[engine], "kind": kind, "path": path,
            "installed": bool(path), "logged_in": logged_in(engine, path), "running": running, "models": listed,
            "models_complete": complete, "install": install_help(engine), "install_command": install_command(engine)}


def engines(now=None, with_models=True):
    """Outils proposés, avec leur état et leurs modèles ; `now` : le réglage actuel, s'il existe.

    Les modèles d'un outil local dont le serveur est arrêté ne sont pas listés : `list_models` le démarre, à la demande.
    """
    now = now or {"engine": "none", "model": None, "command": None}
    names = tuple(LOGIN_ARGS) + llm.LOCAL
    with ThreadPoolExecutor(len(names)) as pool:  # chacun lance une ou deux commandes d'une seconde
        found = list(pool.map(lambda engine: _describe(engine, now, with_models), names))
    for engine, installed in (("command", now["engine"] == "command"), ("none", True)):
        found.append({"id": engine, "label": LABELS[engine], "hint": HINTS[engine], "kind": engine, "path": None,
                      "installed": installed, "logged_in": None, "running": None, "models": [], "models_complete": True,
                      "install": None, "install_command": None})
    return found


def list_models(engine, command=None):
    """Modèles d'un outil et raisonnement réglable de chacun, en démarrant son serveur au besoin (arrêté ensuite)."""
    path = locate(engine, command)
    if not path:
        raise AiError(f"{LABELS.get(engine, engine)} n'est pas installé : {install_help(engine)}")
    if engine not in llm.LOCAL:
        return models(engine, path)
    try:
        return local.tool(engine, path).models()
    except llm.EngineError as exc:
        raise AiError(f"{LABELS[engine]} : {exc}") from exc


def status(cfg, with_models=True):
    now = current(cfg)
    return {"config": str(cfg.path), "current": now, "overrides": overrides(cfg), "engines": engines(now, with_models)}


def apply(config_path, engine, model=None, command=None, reasoning=None):
    """Change l'outil, le modèle et le raisonnement par défaut dans config.json ; les résumés et les énigmes suivent.

    Renvoie les réglages propres à une tâche qui ont été retirés. Le reste du fichier est conservé tel quel.
    """
    engine = (engine or "none").lower()
    if engine not in llm.ENGINES:
        raise AiError(f"moteur inconnu : {engine} (possibles : {', '.join(llm.ENGINES)})")
    path = Path(config_path)
    data = json.loads(path.read_text("utf-8"))
    conf = data.setdefault("classify", {})
    if reasoning and (engine not in llm.LOCAL or not re.fullmatch(r"[a-z]+", reasoning)):
        raise AiError(f"raisonnement « {reasoning} » impossible avec {LABELS[engine]}")
    if engine == "none":
        conf.update(engine="none", model=None)
    else:
        if engine == "command":
            if not command and conf.get("engine") == "command":
                command = conf.get("command")  # même commande, autre modèle
            if not command:
                raise AiError("moteur « command » : indiquer la commande, par exemple « llm -m {model} »")
        else:
            command = locate(engine, command)
            if not command:
                raise AiError(f"{LABELS[engine]} n'est pas installé : {install_help(engine)}")
            if engine in llm.LOCAL and not model:
                raise AiError(f"{LABELS[engine]} : indiquer le modèle (ai models --engine {engine} donne la liste)")
        if conf.get("engine") != engine:
            conf["args"] = None  # options propres à l'ancien moteur
        conf.update(engine=engine, model=model or None, command=command)
    if reasoning or "reasoning" in conf:
        conf["reasoning"] = reasoning or None
    cleared = []
    for name, section in (("summaries", data.get("summaries")), ("notes.mystery", (data.get("notes") or {}).get("mystery"))):
        if isinstance(section, dict):
            for key in ("engine", "model", "command", "args", "reasoning"):
                if section.get(key):
                    cleared.append(f"{name}.{key}")
                    section[key] = None
    util.write_json_atomic(path, data)
    config.load(path)  # le fichier doit rester lisible
    return cleared


def login(engine, path=None):
    """Connexion interactive dans le terminal courant (`claude auth login`, `codex login`, première ouverture d'agy
    ou de gemini)."""
    path = locate(engine, path)
    if engine not in LOGIN_ARGS:
        raise AiError(f"{LABELS.get(engine, engine)} : pas de connexion à faire")
    if not path:
        raise AiError(f"{LABELS[engine]} n'est pas installé : {install_help(engine)}")
    if not LOGIN_ARGS[engine]:
        print(f"{Path(path).name} s'ouvre : connecte-toi avec ton compte Google, puis quitte-le (Ctrl+C).\n")
    return subprocess.call([path] + LOGIN_ARGS[engine])


def _confirm(ask, question):
    """Oui par défaut ; non si la fenêtre se ferme ou si l'utilisateur interrompt."""
    try:
        return _yes(ask, question)
    except (EOFError, KeyboardInterrupt):
        print()
        return False


def install(engine, ask=input):
    """Installe un outil dans le terminal courant par sa commande officielle (dans PowerShell sous Windows), puis
    propose ce qui manque encore : la connexion au compte, ou un premier modèle."""
    command = install_command(engine)
    if not command:
        raise AiError(f"{LABELS.get(engine, engine)} ne s'installe pas d'ici"
                      + (f" : {INSTALL[engine]['url']}" if engine in INSTALL else ""))
    shell = "PowerShell" if system.IS_WINDOWS else "le terminal"
    print(f"Installation de {LABELS[engine]} : commande officielle, lancée dans {shell}.\n\n  {command}\n", flush=True)
    if system.IS_WINDOWS:
        args = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", command]
        # Hérité d'un terminal PowerShell 7, PSModulePath empêche Windows PowerShell de charger ses propres modules
        env = {key: value for key, value in os.environ.items() if key.upper() != "PSMODULEPATH"}
    else:
        args, env = ["/bin/sh", "-c", command], None
    folder = tempfile.mkdtemp(prefix="moodle-bridge-")  # certaines commandes y déposent leur script
    try:
        code = subprocess.call(args, cwd=folder, env=env)
    finally:
        shutil.rmtree(folder, ignore_errors=True)
    system.refresh_path()
    path = locate(engine)
    if not path:
        print(f"\n✗ {LABELS[engine]} n'est pas installé" + (f" (code {code})" if code else "")
              + f". Pour l'installer autrement : {INSTALL[engine]['url']}")
        return 1
    print(f"\n✓ {LABELS[engine]} est installé : {path}")
    if engine in LOGIN_ARGS:
        _agy_models.cache_clear()
        if not logged_in(engine, path) and _confirm(ask, "Se connecter maintenant ?"):
            login(engine, path)
    elif not list_models(engine, path) and _confirm(ask, "Il lui faut un modèle. En choisir un maintenant ?"):
        add_model(engine, ask)
    return 0


def add_model(engine, ask=input):
    """Ajoute un modèle à un outil local, par ses propres écrans : le choix et le téléchargement restent à l'utilisateur."""
    path = locate(engine)
    if engine not in llm.LOCAL:
        raise AiError(f"{LABELS.get(engine, engine)} : ses modèles viennent de ton compte")
    if not path:
        raise AiError(f"{LABELS[engine]} n'est pas installé : {install_help(engine)}")
    if engine == "lmstudio":
        return subprocess.call([path, "get"])
    if engine == "strata":
        print("Choisis un modèle et un contexte dans les écrans de Strata, puis enregistre-les comme préréglage : c'est "
              "ce préréglage que le pont lancera.\n", flush=True)
        return subprocess.call([path, "launch"])
    print(f"Modèles d'Ollama : {OLLAMA_LIBRARY}")
    print("Un petit modèle (3 à 9 milliards de paramètres) suffit pour ranger des fichiers.")
    name = ask(f"Modèle à télécharger [{OLLAMA_EXAMPLE}] : ").strip() or OLLAMA_EXAMPLE
    if not re.fullmatch(r"[\w.:/@-]+", name) or name.startswith("-"):
        raise AiError(f"nom de modèle invalide : {name}")
    list_models(engine, path)  # démarre le serveur s'il est arrêté
    return subprocess.call([path, "pull", name])


def test(cfg):
    """Un appel minimal au moteur configuré : réponse, durée et modèle réellement servi."""
    settings = llm.settings_for({}, cfg.data["classify"])
    engine = llm.make_engine(settings, "Tu es appelé par un script. Réponds uniquement par l'objet JSON demandé.")
    if engine is None:
        return {"ok": True, "engine": "none", "message": "Aucune IA : rien à tester."}
    start = time.time()
    try:
        answer = engine.ask(TEST_PROMPT)
    except llm.EngineError as exc:
        return {"ok": False, "engine": settings["engine"], "message": str(exc)}
    seconds = round(time.time() - start, 1)
    ok = '"ok"' in answer and "true" in answer.lower()
    used = ", ".join(sorted(engine.models_used)) or settings.get("model") or "par défaut"
    loading = ", chargement du modèle compris" if settings["engine"] in llm.LOCAL else ""
    return {"ok": ok, "engine": settings["engine"], "model": used, "seconds": seconds,
            "message": f"Réponse en {seconds} s{loading} (modèle : {used})." if ok
            else f"Réponse inattendue : {answer.strip()[:200]}"}


# ---------------------------------------------------------------- installations connues

def registry_path():
    return system.data_root() / REGISTRY


def remember(cfg):
    """Note l'emplacement de cette installation, pour que les lanceurs la trouvent sans --config."""
    path = registry_path()
    try:
        known = json.loads(path.read_text("utf-8"))
    except (OSError, ValueError):
        known = []
    if str(cfg.path) in known:
        return
    known = [p for p in known if Path(p).exists()] + [str(cfg.path)]
    path.parent.mkdir(parents=True, exist_ok=True)
    util.write_json_atomic(path, known)


def known_configs():
    try:
        known = json.loads(registry_path().read_text("utf-8"))
    except (OSError, ValueError):
        known = []
    default = Path.home() / "Moodle" / ".moodle-bridge" / "config.json"
    paths = [Path(p) for p in known] + [default]
    seen, found = set(), []
    for path in paths:
        if path.exists() and str(path) not in seen:
            seen.add(str(path))
            found.append(path)
    return found


# ---------------------------------------------------------------- questions pas à pas

def _pick(ask, question, options, default):
    """options : [(valeur, texte)] ; renvoie la valeur choisie (Entrée : `default`)."""
    for number, (_value, text) in enumerate(options, 1):
        print(f"  {number}. {text}")
    numbers = {str(n): value for n, (value, _text) in enumerate(options, 1)}
    default_number = next((n for n, v in numbers.items() if v == default), "1")
    while True:
        answer = ask(f"{question} [{default_number}] : ").strip() or default_number
        if answer in numbers:
            return numbers[answer]
        print("  Réponds par un des numéros proposés.")


def _yes(ask, question, default=True):
    answer = ask(f"{question} [{'O/n' if default else 'o/N'}] : ").strip().lower()
    return default if not answer else answer.startswith(("o", "y"))


def choose_config(ask=input):
    found = known_configs()
    if len(found) == 1:
        return found[0]
    if found:
        print("Plusieurs installations de Moodle Bridge :")
        return _pick(ask, "Laquelle régler ?", [(p, str(p.parent.parent)) for p in found], found[0])
    raw = ask("Dossier des cours (celui qui contient .moodle-bridge) : ").strip().strip('"')
    path = Path(raw).expanduser() / ".moodle-bridge" / "config.json"
    if not path.exists():
        raise AiError(f"aucune installation dans {raw}")
    return path


def state(engine):
    """État d'un outil en deux mots, pour une liste."""
    if engine["id"] in ("command", "none"):
        return ""
    if not engine["installed"]:
        return "non installé"
    if engine["kind"] == "local":
        return "en marche" if engine["running"] else "installé"
    return {True: "connecté", False: "non connecté"}.get(engine["logged_in"], "")


def pick_model(ask, engine, now=None):
    """(modèle, raisonnement) choisis parmi ceux de l'outil ; (None, None) si un outil local n'a aucun modèle."""
    now = now or {}
    same = now.get("engine") == engine["id"]
    listed = engine["models"]
    if engine["kind"] == "local":
        listed = list_models(engine["id"], engine["path"])
        if not listed and _yes(ask, f"\n{engine['label']} n'a encore aucun modèle. En choisir un maintenant ?"):
            add_model(engine["id"], ask)
            listed = list_models(engine["id"], engine["path"])
    if not listed:
        return None, None
    print()
    options = [(m["id"], m["label"] + (f" — {m['hint']}" if m.get("hint") else "")) for m in listed]
    if engine["kind"] == "account":
        options.append(("__other__", "Autre (saisir son nom)"))
    model = _pick(ask, "Quel modèle ?", options, now.get("model") if same else listed[0]["id"])
    if model == "__other__":
        return ask("Nom du modèle : ").strip() or None, None
    row = next((m for m in listed if m["id"] == model), {})
    if not row.get("reasoning"):
        return model, None
    print("\nPlus de raisonnement : plus fin, mais plus lent.")
    options = [(level["id"], level["label"] + (f" — {level['hint']}" if level.get("hint") else "")) for level in row["reasoning"]]
    return model, _pick(ask, "Quel raisonnement ?", options,
                        now.get("reasoning") if same and now.get("model") == model else local.advised(row))


def interactive(config_path, ask=input):
    cfg = config.load(config_path)
    print("Moodle Bridge — choix de l'IA\n")
    print(f"Installation : {cfg.env_root}")
    print("Je regarde les IA installées sur cette machine…\n")
    info = status(cfg)
    now = info["current"]
    print(f"Réglage actuel : {describe(now)}\n")
    options = [(e["id"], f"{e['label']} — " + ("sur cet ordinateur, " if e["kind"] == "local" else "") + e["hint"]
                + (f" [{state(e)}]" if state(e) else "")) for e in info["engines"]]
    choice = _pick(ask, "Quelle IA utiliser ?", options, now["engine"])
    engine = next(e for e in info["engines"] if e["id"] == choice)

    if choice in INSTALL and not engine["installed"]:
        if not engine["install_command"] or not _yes(ask, f"\n{engine['label']} n'est pas installé. L'installer maintenant ?"):
            print(f"Pour l'installer plus tard : {engine['install']}")
            return 1
        if install(choice, ask):
            return 1
        engine = _describe(choice, now, True)
    command = model = reasoning = None
    if engine["kind"] == "account" and engine["logged_in"] is False:
        print(f"\n{engine['label']} est installé mais pas connecté.")
        if _yes(ask, "Se connecter maintenant ?"):
            login(choice, engine["path"])
            engine["logged_in"] = logged_in(choice, engine["path"])
        if not engine["logged_in"]:
            print("Pas connecté : le réglage est enregistré quand même, la connexion pourra se faire plus tard.")
    if choice == "command":
        command = ask("Commande (exemple : llm -m {model}) : ").strip()
        if not command:
            print("Aucune commande : rien n'est changé.")
            return 1
        model = ask("Modèle, remplacé dans {model} (Entrée : aucun) : ").strip() or None
    elif choice != "none":
        model, reasoning = pick_model(ask, engine, now)
        if engine["kind"] == "local" and not model:
            print("Aucun modèle : rien n'est changé.")
            return 1

    cleared = apply(cfg.path, choice, model, command or engine["path"], reasoning)
    cfg = config.load(cfg.path)
    print(f"\nEnregistré : {describe(current(cfg))}.")
    if cleared:
        print("Les résumés d'annonces et les énigmes des notes suivent désormais ce réglage.")
    if choice != "none" and _yes(ask, "Faire un essai maintenant ?"):
        result = test(cfg)
        print(("✓ " if result["ok"] else "✗ ") + result["message"])
    return 0
