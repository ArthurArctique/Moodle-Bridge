"""Environnements : les dossiers de cours que Moodle Bridge range déjà, depuis cet ordinateur ou depuis un autre.

Un dossier synchronisé par OneDrive, iCloud ou un autre service peut servir à plusieurs ordinateurs. Chacun y garde ses
réglages et son suivi à part, dans `.moodle-bridge` pour le premier et `.moodle-bridge-<nom>` pour les suivants : un
même suivi écrit par deux ordinateurs finirait en copies de conflit. Le nouveau venu part des réglages et du suivi de
l'autre : mêmes dossiers, mêmes règles, mêmes corrections, et rien à télécharger ni à classer une seconde fois.
"""

import json
import os
import re
import time
from collections import deque
from pathlib import Path

from . import config, system, util

FOLDER = ".moodle-bridge"
REGISTRY = "installs.json"
NOTES = "Tableau de bord"
DEPTH = 3  # niveaux explorés sous chaque dossier synchronisé
TIME_LIMIT = 8  # secondes : la recherche ne retient jamais l'installation
# Dossiers des services en ligne, dans le dossier personnel (macOS en range la plupart dans Library/CloudStorage)
CLOUDS = [r"iCloudDrive|Library/Mobile Documents/com~apple~CloudDocs"] + [rf"(?:Library/CloudStorage/)?(?:{name})[^/]*" for name in (
    "OneDrive", "Dropbox", "Google ?Drive", "Nextcloud|ownCloud|kDrive|pCloud|Proton ?Drive|MEGA|Box|Seafile")]
SKIPPED = {"appdata", "library", "applications", "downloads", "music", "movies", "pictures", "videos", "public",
           "node_modules", "__pycache__"}


def _read(path):
    try:
        data = json.loads(Path(path).read_text("utf-8"))
    except (OSError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}


def _same(first, second):
    try:
        return os.path.samefile(first, second)
    except OSError:
        return False


# ---------------------------------------------------------------- installations de cet ordinateur

def registry_path():
    return system.data_root() / REGISTRY


def remember(cfg):
    """Note l'emplacement de cette installation, pour que l'application et les lanceurs la trouvent sans --config."""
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
    default = Path.home() / "Moodle" / FOLDER / "config.json"
    paths = [Path(p) for p in known] + [default]
    seen, found = set(), []
    for path in paths:
        if path.exists() and str(path) not in seen:
            seen.add(str(path))
            found.append(path)
    return found


def _relative(notes, env):
    """Dossier des notes tel que l'écrit `vault.dir`."""
    try:
        return Path(os.path.relpath(notes, env)).as_posix() if notes else None
    except ValueError:  # sur un autre disque que les cours
        return notes


def installed():
    """Environnements de cet ordinateur, d'après l'état écrit pour l'application : les lire sur place ferait demander à
    macOS l'accès à iCloud ou OneDrive."""
    found = []
    for path in system.cache_root().glob("*/status.json"):
        status = _read(path)
        if status.get("last_sync") and status.get("env_root") and Path(status.get("config") or "").is_file():
            found.append({"path": status["env_root"], "site": status.get("site"), "mine": True, "courses": None,
                          "last_sync": status["last_sync"], "vault": _relative(status.get("vault_dir"), status["env_root"])})
    return sorted(found, key=lambda env: -env["last_sync"])


# ---------------------------------------------------------------- un dossier, et les ordinateurs qui s'en servent

def _configs(env):
    """Réglages de chaque ordinateur dans ce dossier."""
    try:
        return sorted(path for path in Path(env).glob(f"{FOLDER}*/config.json") if path.is_file())
    except OSError:
        return []


def _mine(path):
    """Vrai si ces réglages sont ceux de cet ordinateur. Jusqu'à la version 1.2, ils ne disaient pas d'où ils venaient :
    le registre le sait, et une installation jamais synchronisée a été commencée ici."""
    computer = (_read(path).get("computer") or {}).get("id")
    if computer:
        return computer == system.computer_id()
    return any(_same(path, known) for known in known_configs()) or not (path.parent / "state.json").exists()


def own(env):
    """Réglages de cet ordinateur dans ce dossier ; None s'il n'y est pas installé."""
    return next((path for path in _configs(env) if _mine(path)), None)


def other(env, site=None):
    """Réglages de l'autre ordinateur qui range ce dossier (pour ce Moodle), le dernier synchronisé s'il y en a plusieurs ;
    None sinon."""
    def last_sync(path):
        return _read(path.parent / "state.json").get("last_sync") or ""
    theirs = [path for path in _configs(env) if not _mine(path) and (not site or same_site(_read(path).get("site"), site))]
    return max(filter(last_sync, theirs), key=last_sync, default=None)


def home(env):
    """Où écrire les réglages de cet ordinateur dans ce dossier."""
    mine = own(env)
    if mine:
        return mine
    folder = Path(env) / FOLDER
    if _configs(env):  # ce nom-là est pris par un autre ordinateur
        name, number = f"{FOLDER}-{system.computer_name()}", 2
        folder = Path(env) / name
        while folder.exists():
            folder, number = Path(env) / f"{name}-{number}", number + 1
    return folder / "config.json"


def same_site(first, second):
    """Même Moodle, quelle que soit la façon d'écrire son adresse."""
    def key(address):
        return re.sub(r"^(https?://)?(www\.)?", "", (address or "").strip().lower()).rstrip("/")
    return key(first) == key(second)


# ---------------------------------------------------------------- notes Obsidian

def free_notes(env, wanted):
    """Ce dossier de notes, ou son voisin au nom de cet ordinateur si un autre y écrit déjà les siennes."""
    taken = {((_read(path).get("vault") or {}).get("dir") or "").strip("/").lower()
             for path in _configs(env) if not _mine(path)}
    return f"{wanted} ({system.computer_name()})" if wanted.strip("/").lower() in taken else wanted


def notes_dir(env):
    """Dossier proposé pour les notes générées : dans le coffre Obsidian que contient l'environnement, sinon à sa racine."""
    vault = next((v for v in system.obsidian_vaults() if Path(env) in v.parents), None)
    return free_notes(env, f"{vault.relative_to(env).as_posix()}/{NOTES}" if vault else NOTES)


# ---------------------------------------------------------------- recherche

def look(env):
    """Cet environnement vu de cet ordinateur, qu'il y soit déjà installé ou non ; None s'il n'y a encore rien de rangé."""
    path = own(env)
    if not path or not (path.parent / "state.json").exists():
        path = other(env)
    data, state = (_read(path), _read(path.parent / "state.json")) if path else ({}, {})
    if not state.get("last_sync"):
        return None
    mine = _mine(path)
    return {"path": util.nfc(str(env)), "site": data.get("site"), "mine": mine,
            "courses": sum(1 for course in (data.get("courses") or {}).values() if course and not course.get("skip")),
            "last_sync": int(util.parse_iso(state["last_sync"])),
            "vault": (data.get("vault") or {}).get("dir") if mine else notes_dir(env)}


def around(folder):
    """L'environnement auquel appartient ce dossier : lui-même ou l'un de ses parents ; None s'il n'y en a pas."""
    folder = Path(folder).expanduser().absolute()
    return next(filter(None, map(look, (folder, *folder.parents))), None)


def _children(folder):
    try:
        with os.scandir(folder) as entries:
            return [entry for entry in entries if entry.is_dir(follow_symlinks=False)]
    except OSError:
        return []


def _clouds():
    """Dossiers que des services en ligne synchronisent sur cet ordinateur."""
    here = Path.home()
    found = [Path(os.environ[name]) for name in ("OneDrive", "OneDriveCommercial", "OneDriveConsumer") if os.environ.get(name)]
    for folder in (here, here / "Library" / "CloudStorage") if system.IS_MAC else (here,):
        found += [Path(entry.path) for entry in _children(folder)
                  if any(re.fullmatch(cloud, util.nfc(Path(entry.path).relative_to(here).as_posix()), re.I) for cloud in CLOUDS)]
    if system.IS_MAC:
        documents = here / "Library" / "Mobile Documents"
        found += [documents / "com~apple~CloudDocs", documents / "iCloud~md~obsidian" / "Documents"]
    if system.IS_WINDOWS:  # Google Drive y prend une lettre de lecteur
        found += [drive / name for drive in system.local_drives() for name in ("Mon Drive", "My Drive")]
    return list(dict.fromkeys(folder for folder in found if folder.is_dir()))


def _places():
    """Où chercher : (dossier, niveaux à explorer dessous)."""
    here, vaults = Path.home(), system.obsidian_vaults()
    places = [(folder, DEPTH) for folder in (*_clouds(), here / "Documents", here / "Desktop")]
    places += [(vault, 1) for vault in vaults]
    # Un coffre est souvent rangé dans le dossier des cours : regarder aussi au-dessus de lui
    places += [(parent, 0) for vault in vaults for parent in vault.parents if parent not in (here, *here.parents)]
    return places + [(here, 1)]


def _scan(limit):
    """Dossiers qui contiennent une installation. Seuls des noms de dossiers sont lus."""
    deadline, seen = time.monotonic() + limit, {}
    queue = deque((os.path.realpath(folder), depth) for folder, depth in _places())
    while queue and time.monotonic() < deadline:
        folder, depth = queue.popleft()
        key = os.path.normcase(folder)
        if seen.get(key, -1) >= depth:
            continue
        seen[key] = depth
        children = _children(folder)
        if any(entry.name.startswith(FOLDER) and os.path.exists(os.path.join(entry.path, "config.json")) for entry in children):
            yield Path(folder)
        elif depth:
            queue.extend((entry.path, depth - 1) for entry in children
                         if not entry.name.startswith((".", "$")) and entry.name.lower() not in SKIPPED)


def search(site=None, limit=TIME_LIMIT):
    """Environnements de cet ordinateur, puis ceux qu'un autre range dans un dossier synchronisé, le plus récent d'abord."""
    found = installed()
    others = [env for env in map(look, dict.fromkeys(_scan(limit))) if env]
    for env in sorted(others, key=lambda env: (not env["mine"], -env["last_sync"])):
        if not any(_same(env["path"], known["path"]) for known in found):
            found.append(env)
    return [env for env in found if not site or same_site(env["site"], site)]


def describe(env):
    """Un environnement en une ligne, pour une liste."""
    day = f"synchronisé le {util.fmt_date(env['last_sync'])}"
    if env["mine"]:
        return f"environnement de cet ordinateur, {day}"
    return f"environnement existant : {env['courses']} cours, {day} par un autre ordinateur"


# ---------------------------------------------------------------- partage d'un environnement

def _here(path):
    """Le même dossier sur cet ordinateur : iCloud ou OneDrive n'y ont pas le même chemin. None s'il n'y est pas."""
    text = re.sub(r"^(/Users|/home|[A-Za-z]:/Users)/[^/]+/", "~/", util.nfc(str(path)).replace("\\", "/"))
    for cloud in CLOUDS:
        match = re.search(rf"/(?:{cloud})/(.+)", text, re.I)
        if match:
            homes = [f for f in _clouds() if re.search(rf"/(?:{cloud})$", util.nfc(f.as_posix()), re.I)]
            return next((str(f / match[1]) for f in homes if (f / match[1]).exists()), None)
    path = Path(text).expanduser()
    return text if path.is_absolute() and path.exists() else None


def settings_from(path, folder):
    """Réglages de départ de cet ordinateur : ceux de l'autre, sans ce qui ne vaut que là-bas (connexion, IA, relevé des
    notes, dossiers du système), et avec ses propres fichiers dans `folder`."""
    data = _read(path)
    for key in ("computer", "keychain_service", "env_root", "notes"):
        data.pop(key, None)
    for part in ("classify", "summaries"):
        if data.get(part):
            data[part] = {key: value for key, value in data[part].items()
                          if key not in ("engine", "command", "model", "reasoning", "args")}
    data["vault"] = {**(data.get("vault") or {}), "dir": None}
    data["index"] = {**(data.get("index") or {}), "path": None}
    data["texts"] = {**(data.get("texts") or {}), "dir": f"{folder}/textes"}
    zotero = data.get("zotero") or {}
    data["zotero"] = {**zotero, "staging": f"{folder}/a_importer_zotero",
                      "search_roots": [root for root in map(_here, zotero.get("search_roots") or []) if root]}
    data.setdefault("add_new_courses", True)
    return data


def seed(cfg):
    """Suivi de départ de cet ordinateur : celui de l'autre, pour ne rien télécharger ni classer une seconde fois."""
    source = None if cfg.state_path.exists() else other(cfg.env_root, cfg.site)
    if not source:
        return False
    state = _read(source.parent / "state.json")
    for key in ("history", "last_sync", "last_attempt", "last_error", "last_error_kind", "classify_error", "new_courses"):
        state.pop(key, None)
    for entry in (state.get("items") or {}).values():
        path = entry.get("local_path")
        if not path:
            continue
        # Hors du dossier commun (bibliothèque Zotero) : le chemin est celui de l'autre ordinateur
        entry["local_path"] = _here(path) if path.startswith("/") or ":" in path[:3] else util.nfc(path)
    util.write_json_atomic(cfg.state_path, state)
    return True
