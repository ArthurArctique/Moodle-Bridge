"""État résumé du pont pour l'application (barre des menus sous macOS, zone de notification sous Windows), réécrit
à chaque appel comme l'index.

Il est rangé dans le cache du pont (~/Library/Caches/moodle-bridge/<slug>/status.json sous macOS,
%LOCALAPPDATA%\\moodle-bridge\\Cache\\<slug>\\status.json sous Windows), hors de l'espace de travail :
l'application le lit sans demander l'accès à un dossier OneDrive ou iCloud, et trouve d'elle-même tous les
environnements installés sur la machine.
"""

import json
import os
import time
import unicodedata
from pathlib import Path

from . import courses, essentials, schedule, summaries, system, util, vault

try:
    from . import ai
except ImportError:  # édition sans IA
    ai = None
from .index import INITIAL_IMPORT_THRESHOLD, entry_code, recent_announcements, upcoming

VERSION = 1
FILENAME = "status.json"
MAX_RECENT = 15
MAX_ANNOUNCEMENTS = summaries.MAX_ANNOUNCEMENTS
MAX_RUNS = 12
RECENT_STATUSES = ("placed", "updated", "inbox", "zotero_pending", "in_zotero")
# Pourquoi un fichier a fini dans son dossier (`decided_by` de l'état), en clair pour l'application
PLACED_BY = {
    "miroir": "cours recopié comme sur Moodle, un dossier par section",
    "voisins": "avec les autres fichiers de la même activité Moodle",
    "séance évidente": "dossier de la séance que désigne son nom",
    "modèle": "dossier choisi par l'IA",
    "correction": "correction enregistrée dans la configuration",
    "version précédente": "à côté de sa version précédente",
    "manuel": "rangé à la main",
    "déjà présent": "un fichier identique était déjà dans ce dossier",
}


def path(cfg):
    return cfg.cache_dir / FILENAME


def _ts(iso):
    return int(util.parse_iso(iso)) if iso else None


def _file(cfg, key, entry):
    local = entry.get("local_path")
    return {
        "key": key, "code": entry_code(cfg, entry), "filename": entry["filename"],
        "status": entry.get("status"), "placed_at": entry.get("placed_at"),
        "path": str(cfg.resolve(local)) if local else None,
        "folder": Path(local).parent.as_posix() if local else None,
        "moodle_url": entry.get("module_url"), "why": PLACED_BY.get(entry.get("decided_by")),
    }


def recent_files(cfg, items):
    """Derniers fichiers arrivés de Moodle, sans le lot de l'import initial."""
    batches = {}
    for entry in items.values():
        if entry.get("status") in RECENT_STATUSES and entry.get("placed_at"):
            batches[entry["placed_at"]] = batches.get(entry["placed_at"], 0) + 1
    rows = [(key, entry) for key, entry in items.items()
            if entry.get("status") in RECENT_STATUSES and entry.get("placed_at")
            and batches[entry["placed_at"]] <= INITIAL_IMPORT_THRESHOLD]
    rows.sort(key=lambda kv: (-kv[1]["placed_at"], kv[1].get("code") or "", kv[1]["filename"]))
    return [_file(cfg, key, entry) for key, entry in rows[:MAX_RECENT]]


def _run(entry):
    run = {"at": _ts(entry.get("at")), "ok": "error" not in entry}
    if run["ok"]:
        run.update({k: entry.get(k, 0) for k in ("new", "updated", "inbox", "zotero", "imported", "errors", "removed")})
    else:
        run.update({"error": entry["error"], "kind": entry.get("kind")})
    return run


def _announcement(cfg, state, ann):
    texts = state.get("remote", {}).get("texts") or {}
    summary, kind = summaries.for_snapshot(state.get("summaries") or {}, texts, ann)
    return {"at": ann["time"], "code": entry_code(cfg, ann), "name": ann.get("name") or "", "url": ann.get("url"),
            "attachment": bool(ann.get("attachment")), "summary": summary, "summary_kind": kind}


def _essentials(cfg, state, now):
    """« L'essentiel » pour le premier onglet ; l'application y ajoute les notes à découvrir et le retard."""
    data = essentials.build(cfg, state, now)

    def row(r, exam=False):
        if r["source"] == "announcement":
            return {**_announcement(cfg, state, r), "source": "announcement", "exam": exam}
        return {"at": r["at"], "code": r["code"], "name": r["name"], "url": r.get("url"), "source": "deadline",
                "exam": exam or r.get("exam", False)}

    return {"problems": data["problems"], "week": [row(r) for r in data["week"]],
            "exams": [row(r, True) for r in data["exams"]], "changes": [row(r) for r in data["changes"]],
            "unconfigured": data["actions"]["unconfigured"]}


def _argv(cfg, command):
    return [str(system.console_python()), "-I", str(schedule.entry_script()), command, "--config", str(cfg.path)]


def build(cfg, state, now=None, running=False, scheduled=False, previous=None):
    now = int(now or time.time())
    previous = previous or {}
    # Pendant un passage : l'application vérifie que ce processus vit encore
    current = {"running": running, "pid": os.getpid() if running else None, "started_at": now if running else None}
    if not running and previous.get("running") and previous["pid"] != os.getpid() and cfg.lock_path.exists():
        current = {key: previous[key] for key in current}  # autre commande appelée entre-temps : le passage continue
    items = state.get("items", {})
    remote = state.get("remote", {})
    days = int(cfg.data["index"].get("news_days") or 7)
    attempts = [t for t in (_ts(state.get("last_sync")), _ts(state.get("last_attempt"))) if t]

    def waiting(status):
        return [_file(cfg, key, e) for key, e in sorted(items.items(), key=lambda kv: kv[1]["filename"])
                if e.get("status") == status]

    return {
        "version": VERSION, "generated_at": now, "slug": cfg.slug,
        "env_name": cfg.env_root.name, "env_root": str(cfg.env_root), "config": str(cfg.path),
        "site": cfg.site, "sitename": remote.get("sitename"),
        # Ce que « Ouvrir dans Obsidian » ouvre : l'accueil du coffre, sinon l'ancien index
        "index_path": str(cfg.vault_dir / f"{vault.HOME}.md") if cfg.vault_dir else (
            str(cfg.index_path) if cfg.index_path else None),
        "log_path": str(cfg.log_path),
        "launchd_label": schedule.label(cfg), "schedule_installed": schedule.installed(cfg),
        "task_name": schedule.task_name(cfg),  # la même tâche dans le Planificateur de tâches de Windows
        "interval_minutes": cfg.interval_minutes,
        **current,
        # Le minuteur de launchd repart de chaque passage qu'il lance, relances à la main comprises
        # (vérifié sur macOS 27) : c'est le point de départ de l'estimation du prochain passage
        "last_scheduled_at": now if running and scheduled else previous.get("last_scheduled_at"),
        "last_sync": _ts(state.get("last_sync")), "last_attempt": max(attempts) if attempts else None,
        "last_error": state.get("last_error"),
        "last_error_kind": state.get("last_error_kind") if state.get("last_error") else None,
        "counts": {
            "tracked": sum(1 for e in items.values() if e.get("status") not in ("removed", "missing")),
            "inbox": sum(1 for e in items.values() if e.get("status") == "inbox"),
            "zotero_pending": sum(1 for e in items.values() if e.get("status") == "zotero_pending"),
        },
        "recent_files": recent_files(cfg, items),
        "inbox": waiting("inbox"),
        "zotero_pending": waiting("zotero_pending"),
        "upcoming": upcoming(cfg, remote, now),
        "announcements": [_announcement(cfg, state, a)
                          for a in recent_announcements(remote, days, now)[:MAX_ANNOUNCEMENTS]],
        "essentials": _essentials(cfg, state, now),
        "history": [_run(h) for h in reversed(state.get("history", [])[-MAX_RUNS:])],
        "sync_argv": _argv(cfg, "sync") + ["--quiet"],
        "token_argv": _argv(cfg, "token"),
        # Nouveaux cours : réglage, ceux de la semaine ou qui attendent une réponse, commande qui les suit ou les ignore
        "add_new_courses": cfg.data["add_new_courses"],
        "new_courses": courses.recent(cfg, state, now),
        "courses_argv": _argv(cfg, "courses"),
        # Onglet IA : réglage actuel (lu dans la configuration, sans lancer de commande) et commande à appeler
        "vault_dir": str(cfg.vault_dir) if cfg.vault_dir else None,
        "ai": ai.current(cfg) if ai else None,
        "ai_argv": _argv(cfg, "ai") if ai else None,
    }


def read(cfg):
    try:
        return json.loads(path(cfg).read_text("utf-8"))
    except (OSError, ValueError):
        return None


def unreadable(config_path, reason, now=None):
    """Configuration illisible : sans elle, le pont ne sait rien écrire. L'application montre au moins la raison, au lieu
    de rester sur le dernier état connu."""
    now = int(now or time.time())
    target = unicodedata.normalize("NFC", str(Path(config_path).expanduser().resolve()))
    for file in system.cache_root().glob(f"*/{FILENAME}"):
        try:
            data = json.loads(file.read_text("utf-8"))
            if data["config"] == target:
                util.write_json_atomic(file, {**data, "generated_at": now, "running": False, "last_attempt": now,
                                              "last_error": reason, "last_error_kind": "config"})
        except (OSError, ValueError, KeyError):
            continue


def write(cfg, state, running=False, scheduled=False, now=None):
    util.write_json_atomic(path(cfg), build(cfg, state, now, running, scheduled, previous=read(cfg)))
    return path(cfg)
