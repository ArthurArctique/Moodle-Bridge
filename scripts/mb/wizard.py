"""Assistant d'installation : du site Moodle à la première synchronisation, une question à la fois.

Deux façons de l'utiliser :
- interactive (`install.py`, ou `moodle_bridge.py init`) : chaque étape propose une valeur par défaut ;
- non interactive (`init --answers réponses.json`), pour un agent qui a posé les questions dans sa conversation.
  Une réponse absente prend sa valeur par défaut ; la connexion à Moodle reste toujours à faire par
  l'utilisateur, dans son propre terminal (commande `token`).

La fenêtre d'installation de l'application macOS utilise le mode non interactif en trois temps : `"until":
"config"` (configuration écrite, avant la connexion), `"until": "courses"` (liste des cours, rien d'écrit),
puis l'installation complète. `probe()` lui décrit la machine.
"""

import getpass
import json
import re
import sys
from pathlib import Path
from urllib.parse import urlparse

from . import FEATURES, __version__, api, config, courses, credentials, environments, sites, system, util, vault

try:
    from . import llm
except ImportError:  # édition sans modèle de langage
    llm = None
try:
    from . import ai
except ImportError:
    ai = None

DEFAULT_RULES = (
    "Un dossier par type de séance, numéroté sur deux chiffres : CM/CM01, TD/TD03, TP/TP02. "
    "Les sujets d'examen et annales vont dans Examens/, les projets dans Projet/, "
    "et ce qui ne relève d'aucune séance dans Ressources/."
)
DEFAULT_PATTERNS = [r"(CM|TD|TP)/\1\d{2}", "Ressources", "Projet", "Examens"]
NO_VAULT = ("aucun", "none", "non", "-")
LOGIN_HINTS = {1: "password", 2: "browser", 3: "browser"}
SITES_SHOWN = 8


class Abort(Exception):
    pass


# ---------------------------------------------------------------- réponses

INTERRUPTED = "installation interrompue : rien n'a été écrit après la dernière étape terminée"


class Prompter:
    """Questions posées dans le terminal ; en mode non interactif, renvoie les réponses données ou les défauts."""

    def __init__(self, answers=None, ask=input, ask_secret=getpass.getpass):
        self.answers = answers
        self.ask = ask
        self.ask_secret = ask_secret

    @property
    def interactive(self):
        return self.answers is None

    def text(self, key, prompt, default=None):
        if not self.interactive:
            return self.answers.get(key, default)
        suffix = f" [{default}]" if default not in (None, "") else ""
        try:
            value = self.ask(f"{prompt}{suffix} : ").strip()
        except (KeyboardInterrupt, EOFError):
            raise Abort(INTERRUPTED)
        return value or default

    def yes(self, key, prompt, default=True):
        if not self.interactive:
            return bool(self.answers.get(key, default))
        while True:
            value = (self.text(None, f"{prompt} {'[O/n]' if default else '[o/N]'}", "") or "").lower()
            if not value:
                return default
            if value in ("o", "oui", "y", "yes"):
                return True
            if value in ("n", "non", "no"):
                return False

    def choice(self, key, prompt, options, default):
        """`options` : liste de (valeur, libellé) ; l'utilisateur répond par le numéro ou la valeur."""
        if not self.interactive:
            return self.answers.get(key, default)
        print(prompt)
        for number, (value, label) in enumerate(options, start=1):
            print(f"  {number}. {label}{'  (par défaut)' if value == default else ''}")
        values = [value for value, _ in options]
        while True:
            raw = self.text(None, "Ton choix", str(values.index(default) + 1) if default in values else None)
            if raw and raw.isdigit() and 1 <= int(raw) <= len(options):
                return values[int(raw) - 1]
            if raw in values:
                return raw


def say(prompter, text=""):
    if prompter.interactive:
        print(text)


# ---------------------------------------------------------------- étapes réutilisables

def default_env():
    """Dossier proposé pour un nouvel environnement : le premier « Moodle » libre du dossier personnel."""
    folder, number = Path.home() / "Moodle", 2
    while environments.look(folder):
        folder, number = Path.home() / f"Moodle {number}", number + 1
    return folder


def base_config(site, keychain_service, engine, index_path, texts_dir, interval, mode, vault_dir=None, previous=None):
    """Configuration : les réponses de l'utilisateur, sur ses réglages d'avant ou sur ceux d'une première installation."""
    first = {"version": 1, "env_root": "..", "vault": {"title": "Moodle"}, "index": {"title": "Moodle"}}
    answers = {
        "site": site,
        "computer": {"id": system.computer_id(), "name": system.computer_name()},
        "keychain_service": keychain_service,
        "vault": {"dir": vault_dir},
        "index": {"path": index_path},
        "texts": {"dir": texts_dir},
        "schedule": {"interval_minutes": int(interval)},
        "default_mode": mode,
    }
    if "ai" in FEATURES:
        first["classify"] = {"rules": DEFAULT_RULES, "new_dir_patterns": DEFAULT_PATTERNS}
        answers["classify"] = {"engine": engine.get("engine", "none"), "command": engine.get("command"),
                               "model": engine.get("model"), "reasoning": engine.get("reasoning")}
    before = config.deep_merge(first, previous or {"courses": {}, "add_new_courses": True})
    return config.deep_merge(before, answers)


def token_service(site):
    return f"moodle-bridge:{urlparse(site).netloc}"


def check_token(cfg):
    """(nom complet de l'utilisateur, nom du site) si le jeton enregistré est accepté, sinon None."""
    try:
        token = credentials.read_token(cfg.data["keychain_service"])
    except credentials.TokenMissing:
        return None
    try:
        info = api.Client(cfg.site, token, retries=1, backoff=(2,)).call("core_webservice_get_site_info")
    except api.TokenError:
        return None
    return info.get("fullname"), info.get("sitename")


def obtain_token(cfg, method, prompter):
    service = cfg.data["keychain_service"]
    if method == "password":
        return credentials.obtain_with_password(cfg.site, service, prompter.ask, prompter.ask_secret)
    if method == "key":
        return credentials.obtain_by_paste(service, prompter.ask_secret)
    return credentials.obtain_with_browser(cfg.site, service, prompter.ask, prompter.ask_secret)


def probe():
    """Ce que la fenêtre d'installation doit savoir de la machine, sans rien écrire."""
    return {"version": __version__, "python": sys.version.split()[0], "system": system.name(),
            "default_env": str(default_env()), "obsidian": system.obsidian_installed(),
            "vaults": [str(v) for v in system.obsidian_vaults()], "sites": sites.for_app(),
            "engines": ai.engines() if ai and "ai" in FEATURES else [],
            "installs": [str(path) for path in environments.known_configs()], "environments": environments.installed()}


def write_config(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    util.write_json_atomic(path, data)
    # Ne jamais versionner l'état du pont par mégarde (dossier de travail suivi par git)
    ignore = path.parent / ".gitignore"
    if not ignore.exists():
        ignore.write_text("*\n", encoding="utf-8")


# ---------------------------------------------------------------- site

def choose_site(p):
    """(adresse, configuration publique) du Moodle : l'établissement cherché par son nom, ou l'adresse donnée."""
    while True:
        wanted = p.text("site", "Ton établissement (nom, ville ou sigle), ou l'adresse de ton Moodle")
        if not p.interactive and not sites.is_address(wanted):
            raise Abort(f"« {wanted} » n'est pas une adresse : la commande find-site donne celle d'un établissement"
                        if wanted else "réponse « site » manquante")
        address = wanted if sites.is_address(wanted) else pick_site(p, wanted) if wanted else None
        if not address:
            continue
        try:
            return sites.discover(address)
        except (OSError, ValueError, api.MoodleError) as exc:
            if not p.interactive:
                raise Abort(sites.explain(address, exc))
            print(f"  → {sites.explain(address, exc)}\n")


def pick_site(p, name):
    """Adresse du Moodle choisi parmi les établissements trouvés ; None s'il faut chercher autrement."""
    found = sites.search(name)
    if not found:
        print(f"  → Aucun établissement trouvé pour « {name} ». Ouvre ton Moodle dans le navigateur et colle ici "
              "l'adresse de la page.\n")
        return None
    options = [(entry, f"{entry['name']}, {sites.city(entry, name)} ({entry['site'].split('://')[1]})") for entry in found[:SITES_SHOWN]]
    more = f" ({len(found)} trouvés, voici les premiers)" if len(found) > SITES_SHOWN else ""
    entry = p.choice(None, f"Lequel ?{more}", options + [(None, "Aucun de ceux-là")], found[0])
    return entry and entry["site"]


# ---------------------------------------------------------------- dossier des cours

def choose_env(p, site):
    """Dossier des cours : un environnement déjà rangé, ici ou depuis un autre ordinateur, sinon un nouveau."""
    here = [env for env in environments.installed() if environments.same_site(env["site"], site)]
    if not p.interactive:
        return Path(p.text("env", None, here[0]["path"] if here else str(default_env()))).expanduser().absolute()
    # macOS demande une autorisation pour chaque dossier protégé : n'y chercher que si l'utilisateur le veut
    searched = not system.IS_MAC
    found = environments.search(site) if searched else here
    while True:
        new = default_env()
        options = [(env["path"], f"{env['path']} ({environments.describe(env)})") for env in found]
        options.append((str(new), f"{new} (nouvel environnement Obsidian)"))
        for folder in (v / "Moodle" for v in system.obsidian_vaults()[:3]):
            if not any(Path(env["path"]) in (folder, *folder.parents) for env in found):  # les cours y seraient en double
                options.append((str(folder), f"{folder} (dans ton coffre Obsidian « {folder.parent.name} »)"))
        if not searched:
            options.append(("chercher", "Celui d'un autre ordinateur : le chercher dans iCloud, OneDrive, Documents…"))
        env = str(new)
        if len(options) == 1:
            env = p.text("env", "Dossier où ranger tes cours, un nouvel environnement Obsidian", env)
        else:
            env = p.choice("env", "Où ranger tes cours ?", options + [("autre", "Autre dossier…")], options[0][0])
        if env == "chercher":
            found, searched = environments.search(site), True
            if len(found) == len(here):
                print("  → Aucun environnement trouvé.\n")
            continue
        if env == "autre":
            env = p.text("env", "Dossier", str(new))
        env = Path(env).expanduser().absolute()
        around = environments.around(env)
        if around and environments.same_site(around["site"], site) and Path(around["path"]) != env and p.yes(
                None, f"Ce dossier est dans {around['path']}, que Moodle Bridge range déjà : tes cours y seraient en "
                      "double. Utiliser plutôt celui-là ?", True):
            env = Path(around["path"])
        return env


# ---------------------------------------------------------------- IA

def choose_engine(p, previous=None):
    """Outil, commande, modèle et raisonnement : une IA présente sur la machine, une autre commande, ou aucune."""
    found = llm.detect()
    accounts = [(name, f"{label} ({found[name]})") for name, label in (
        ("claude-cli", "Claude Code"), ("codex-cli", "Codex"), ("gemini-cli", "Gemini")) if name in found]
    here = [(name, f"{label}, sur cet ordinateur, sans compte ({found[name]})") for name, label in (
        ("ollama", "Ollama"), ("lmstudio", "LM Studio"), ("strata", "Strata")) if name in found and ai]
    options = accounts + here + [
        ("none", "Aucune IA : rangement par section Moodle, rien n'est envoyé à un modèle"),
        ("command", "Autre commande (llm…)")]
    default = (previous or {}).get("classify", {}).get("engine") or (accounts[0][0] if accounts else "none")
    say(p, "L'IA range les fichiers ambigus (CM/TD/TP…) et résume les annonces. Elle passe par une ligne de commande que "
           "tu utilises déjà (ton abonnement, aucune clé d'API) ou par une IA installée sur cet ordinateur.")
    choice = p.choice("engine", "Quelle IA utiliser ?", options, default)
    if choice == "none":
        return {"engine": "none"}
    if choice == "command":
        raw = p.text("command", "Commande qui lit la demande sur l'entrée standard (ex. llm -m mon-modele)", None)
        command = raw.split() if isinstance(raw, str) else raw
        return {"engine": choice, "command": command} if command else {"engine": "none"}
    if choice in llm.LOCAL:
        return local_engine(p, choice, found.get(choice))
    return {"engine": choice, "command": p.text("command", "Chemin de la commande", found.get(choice)) or found.get(choice),
            "model": p.text("model", "Modèle (Entrée : petit modèle par défaut)", None)}


def local_engine(p, engine, path):
    """IA locale : le modèle se choisit parmi ceux qui sont installés (le premier, sans réponse)."""
    given = p.answers or {}
    command = given.get("command") or path
    if given.get("model"):
        return {"engine": engine, "command": command, "model": given["model"], "reasoning": given.get("reasoning")}
    try:
        if p.interactive:
            model, level = ai.pick_model(p.ask, {"id": engine, "label": ai.LABELS[engine], "kind": "local", "path": command,
                                                 "models": []})
        else:
            first = next(iter(ai.list_models(engine, command)), {})
            model, level = first.get("id"), given.get("reasoning") or ai.local.advised(first)
    except ai.AiError as exc:
        raise Abort(str(exc))
    except (KeyboardInterrupt, EOFError):
        raise Abort(INTERRUPTED)
    if model:
        return {"engine": engine, "command": command, "model": model, "reasoning": level}
    if not p.interactive:
        raise Abort(f"{ai.LABELS[engine]} n'a aucun modèle : en ajouter un (ai add-model --engine {engine}), ou choisir "
                    "une autre IA")
    say(p, "  ℹ Aucun modèle : on continue sans IA. Tu pourras la choisir plus tard avec la commande `ai`.")
    return {"engine": "none"}


# ---------------------------------------------------------------- assistant

def run(answers=None, actions=None, ask=input, ask_secret=getpass.getpass):
    """Installation complète ; `actions` fournit les étapes du point d'entrée (sync, planification, app, skill)."""
    p = Prompter(answers, ask, ask_secret)
    actions = actions or {}
    say(p, f"\n=== Moodle Bridge — installation ({system.name()}) ===\n")
    say(p, "Je vais te poser quelques questions ; Entrée garde la valeur proposée entre crochets.\n")

    # 1. Site
    site, public = choose_site(p)
    if not (public.get("enablewebservices") and public.get("enablemobilewebservice")):
        raise Abort(f"{public.get('sitename') or site} n'autorise pas l'appli mobile : le pont ne peut pas s'y "
                    "connecter (à demander au service informatique de l'établissement).")
    site = (public.get("wwwroot") or site).rstrip("/")
    login = public.get("typeoflogin")
    say(p, f"  ✓ {public.get('sitename') or site} — connexion "
           f"{'par identifiant et mot de passe Moodle' if login == 1 else 'par le navigateur (authentification unique)'}\n")

    # 2. Dossier de travail : celui d'un autre ordinateur se partage, chacun avec ses réglages et son suivi
    env = choose_env(p, site)
    config_path = environments.home(env)
    folder, previous, other = config_path.parent.name, None, None
    if config_path.exists():
        previous = json.loads(config_path.read_text("utf-8"))
        if not p.yes("reuse", f"Une installation existe déjà dans {env}. La mettre à jour (cours et réglages "
                              "existants conservés) ?", True):
            raise Abort("installation existante laissée telle quelle")
    else:
        other = environments.other(env, site)
        if other:
            previous = environments.settings_from(other, folder)
            say(p, f"  ✓ Un autre ordinateur range déjà {env}. Celui-ci reprend ses cours, ses dossiers, ses règles et ses "
                   "corrections ; chacun garde ses réglages.\n")

    # 3. Coffre Obsidian : notes générées, sans IA, dans un sous-dossier du dossier des cours
    prev = previous or {}
    vault_dir = p.text("vault", "Dossier des notes Obsidian générées (accueil, une note par matière, devoirs, "
                                "annonces…), dans le dossier des cours ; « aucun » pour s'en passer",
                       (prev.get("vault") or {}).get("dir") or environments.notes_dir(env))
    if not vault_dir or str(vault_dir).strip().lower() in NO_VAULT:
        vault_dir = None
    else:
        vault_dir = environments.free_notes(env, str(vault_dir))
    # Ancien tableau de bord en un seul fichier et textes des cours (lus par les agents) : sans question
    given = p.answers or {}
    index_path = given.get("index", (prev.get("index") or {}).get("path"))
    texts_dir = given.get("texts_dir") or (prev.get("texts") or {}).get("dir") or f"{folder}/textes"
    if system.obsidian_installed():
        if vault_dir:
            root = vault.find_root(env / vault_dir)
            if not (root / ".obsidian").exists():
                # Aucun coffre autour : le dossier des cours en devient un, et Obsidian ouvre les liens vers les PDF
                root = env
                (env / ".obsidian").mkdir(parents=True, exist_ok=True)
            say(p, f"  ✓ Obsidian est installé : ouvre {root} comme coffre (« Ouvrir un dossier comme coffre »), puis la "
                   f"note « {(env / vault_dir / vault.HOME).relative_to(root).as_posix()} ».\n")
    else:
        say(p, "  ℹ Obsidian n'est pas installé : les notes Markdown seront créées quand même. Pour les lire "
               "confortablement, installe Obsidian (https://obsidian.md) ou ouvre le dossier dans VS Code.\n")

    # 4. Modèle de langage
    engine = choose_engine(p, previous) if "ai" in FEATURES and llm else {"engine": "none"}
    mode = "classify" if engine["engine"] != "none" else "mirror"
    if engine["engine"] != "none":
        mode = p.choice("mode", "Comment ranger les fichiers ?", [
            ("classify", "Par l'IA, en dossiers CM/TD/TP numérotés (fichiers incertains : dossier _a_classer)"),
            ("mirror", "Par section Moodle, sans IA (un dossier par section)")], "classify")

    # 5. Fréquence
    interval = None
    while interval is None:
        raw = p.text("interval", "Synchroniser toutes les combien de minutes ?",
                     (previous or {}).get("schedule", {}).get("interval_minutes") or 120)
        try:
            interval = max(15, int(raw))
        except (TypeError, ValueError):
            if not p.interactive:
                raise Abort(f"réponse « interval » invalide : {raw}")

    # 6. Configuration et connexion
    service = (previous or {}).get("keychain_service") or token_service(site)
    write_config(config_path, base_config(site, service, engine, index_path, texts_dir, interval, mode, vault_dir, previous))
    cfg = config.load(config_path)
    environments.seed(cfg)
    say(p, f"  ✓ Configuration : {config_path}\n")

    who = check_token(cfg)
    until = (answers or {}).get("until")
    if until == "config":
        return {"config": str(config_path), "env": str(env), "site": site, "sitename": public.get("sitename"),
                "login": LOGIN_HINTS.get(login, "browser"), "token_ok": bool(who), "user": who[0] if who else None}
    if not who:
        if until:
            raise Abort("pas encore connecté à Moodle")
        # La connexion se fait toujours par l'utilisateur, dans son terminal : un agent ne la fait pas à sa place
        if not p.interactive:
            return finish(cfg, p, pending=["token"], actions=actions)
        method = p.choice("token_method", "Connexion à Moodle :", [
            ("password", "Identifiant et mot de passe Moodle (comptes propres au Moodle)"),
            ("browser", "Par le navigateur (CAS, Shibboleth, ENT… : authentification unique)"),
            ("key", "Coller la clé de la page « Clés de sécurité » de ton profil")], LOGIN_HINTS.get(login, "browser"))
        while not who:
            if obtain_token(cfg, method, p):
                who = check_token(cfg)
                if not who:
                    print("  → Moodle refuse ce jeton. Recommençons.\n")
            elif not p.yes(None, "Réessayer ?", True):
                return finish(cfg, p, pending=["token"], actions=actions)
    say(p, f"  ✓ Connecté à {who[1] or site} en tant que {who[0]}\n")

    # 7. Cours
    client = api.Client(cfg.site, credentials.read_token(cfg.data["keychain_service"]))
    info = client.call("core_webservice_get_site_info")
    enrolled = client.call("core_enrol_get_users_courses", userid=info["userid"])
    if until == "courses":
        return {"config": str(config_path), "add_new_courses": cfg.data["add_new_courses"], "courses": [
            {"id": c["id"], "shortname": c.get("shortname"), "fullname": util.nfc(c.get("fullname") or ""),
             "configured": str(c["id"]) in cfg.data["courses"], "ignored": cfg.is_skipped(c["id"])}
            for c in sorted(enrolled, key=lambda c: c.get("fullname") or "")]}
    new = courses.unknown(cfg, enrolled)
    exclude = []
    if new and p.interactive:
        print(f"{len(new)} cours trouvé(s) :")
        for number, course in enumerate(new, start=1):
            print(f"  {number:>2}. {util.nfc(course.get('fullname') or '')[:70]}")
        raw = p.text(None, "Numéros des cours à ignorer (ex. 3 7), Entrée pour tout suivre", "")
        picked = {int(n) for n in re.findall(r"\d+", raw or "")}
        exclude = [c["id"] for n, c in enumerate(new, start=1) if n in picked]
    elif new:
        exclude = list((answers or {}).get("exclude_courses") or [])
    auto = p.yes("add_new_courses", "Ajouter automatiquement les cours qui apparaîtront plus tard sur Moodle ?",
                 cfg.data["add_new_courses"])
    data = json.loads(config_path.read_text("utf-8"))
    data.update(courses=courses.entries(enrolled, mode, data.get("courses"), exclude), add_new_courses=auto)
    write_config(config_path, data)
    cfg = config.load(config_path)
    followed = [c for c in data["courses"].values() if not c.get("skip")]
    say(p, f"  ✓ {len(followed)} cours suivis, chacun dans son dossier sous {env}\n")
    return finish(cfg, p, actions=actions)


def finish(cfg, p, pending=(), actions=None):
    """Dernières étapes facultatives : première synchronisation, planification, application, skill."""
    actions = actions or {}
    done = {"config": str(cfg.path), "env": str(cfg.env_root), "pending": list(pending), "steps": []}
    if "token" in pending:
        done["next"] = f"connexion à faire par l'utilisateur, dans son terminal : token --config \"{cfg.path}\""
        say(p, f"\nIl reste à te connecter à Moodle, puis à relancer l'installation :\n  {done['next']}")
        return done
    if p.yes("first_sync", "Lancer la première synchronisation maintenant (peut prendre quelques minutes) ?", True):
        actions["sync"](cfg)
        done["steps"].append("sync")
    if p.yes("schedule", f"Synchroniser automatiquement toutes les {cfg.interval_minutes} min, rattrapées au "
                         "réveil de l'ordinateur ?", True):
        actions["schedule"](cfg)
        done["steps"].append("schedule")
    place = "de la zone de notification" if system.IS_WINDOWS else "de barre des menus"
    if "menubar" in FEATURES and system.HAS_APP and "menubar" in actions and p.yes(
            "menubar", f"Installer l'application {place} (état, nouveaux documents, annonces) ?", True):
        actions["menubar"](cfg)
        done["steps"].append("menubar")
    if "skill" in FEATURES and "skill" in actions:
        targets = p.choice("skill", "Installer le skill pour tes agents IA (ils sauront lire et utiliser tes données) ?", [
            ("claude", "Claude Code"), ("codex", "Codex"), ("both", "Les deux"), ("none", "Non")], "none")
        if targets != "none":
            actions["skill"](cfg, ["claude", "codex"] if targets == "both" else [targets] if isinstance(targets, str)
                             else list(targets))
            done["steps"].append("skill")
    index = cfg.index_path
    say(p, "\n=== Terminé ===")
    say(p, f"Tes cours : {cfg.env_root}")
    if cfg.vault_dir:
        say(p, f"Coffre Obsidian : {cfg.vault_dir / (vault.HOME + '.md')}")
    if index:
        say(p, f"Tableau de bord : {index}")
    say(p, f"Réglages : {cfg.path}")
    return done
