"""Images des écrans de l'application Windows, avec des données fictives (aucun cours ni aucune note réels).

Compile l'application avec Demo.cs, écrit un état fictif dans un dossier temporaire à la place de %LOCALAPPDATA%, et rend
chaque écran en clair et en sombre. Ni l'état du pont ni l'application installée ne sont touchés.

Usage : py -3 -I windows/demo/render.py <dossier des images>
"""

import base64
import json
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

from mb import ai, local, sites, tray  # noqa: E402

NOW = time.time()
HOUR, DAY = 3600, 86400
SITE = "https://moodle.exemple.fr"


def recent(key, code, name, folder, hours, status="placed", why=None):
    return {"key": key, "code": code, "filename": name, "status": status, "placed_at": NOW - hours * HOUR, "folder": folder,
            "path": f"C:\\Moodle\\{folder}\\{name}".replace("/", "\\"), "moodle_url": SITE, "why": why}


def deadline(hours, code, name, exam=False):
    return {"at": NOW + hours * HOUR, "code": code, "name": name, "url": SITE, "source": "deadline", "exam": exam}


def news(hours, code, name, summary, attachment=False, exam=False):
    return {"at": NOW - hours * HOUR, "code": code, "name": name, "url": SITE, "attachment": attachment, "summary": summary,
            "summary_kind": "modèle", "source": "announcement", "exam": exam}


def grade(key, code, name, status, hours, emoji, color, **fields):
    return {"key": key, "code": code, "name": name, "status": status, "event": "new", "detected_at": NOW - hours * HOUR,
            "emoji": emoji, "color": color, "url": SITE, **fields}


def engine(name, installed=True, logged_in=None, models=(), complete=True):
    kind = "local" if name in local.LABELS else name if name in ("command", "none") else "account"
    return {"id": name, "label": ai.LABELS[name], "hint": ai.HINTS[name], "kind": kind, "installed": installed, "logged_in": logged_in,
            "models": [{"id": i, "label": text, "hint": more, "reasoning": local.level_rows(levels, default)}
                       for i, text, more, levels, default in models],
            "models_complete": complete, "install_command": ai.install_command(name)}


def engines(**changes):
    found = {
        "claude-cli": engine("claude-cli", logged_in=True, models=[
            ("haiku", "Haiku", "rapide et économique, recommandé", [], None), ("sonnet", "Sonnet", "plus fin, plus lent", [], None)]),
        "codex-cli": engine("codex-cli", logged_in=False),
        "gemini-cli": engine("gemini-cli", installed=False),
        "ollama": engine("ollama", models=[
            ("qwen3.5:4b", "qwen3.5:4b", "4.3B · 3,3 Go", ["off", "on"], "on"),
            ("gpt-oss:20b", "gpt-oss:20b", "20.9B · 13,8 Go", ["low", "medium", "high"], "medium")]),
        "lmstudio": engine("lmstudio", complete=False),
        "strata": engine("strata", installed=False),
        "command": engine("command", installed=False),
        "none": engine("none"),
    }
    found.update({name.replace("_", "-"): change for name, change in changes.items()})
    return list(found.values())


ENGINES = engines()
AI = {"current": {"engine": "claude-cli", "label": "Claude Code", "model": "haiku", "model_is_default": True}, "engines": ENGINES}
# Aucun outil installé, puis une IA locale choisie : les autres états de l'onglet et de l'étape IA
BARE = engines(**{name.replace("-", "_"): engine(name, installed=False)
                  for name in ("claude-cli", "codex-cli", "gemini-cli", "ollama", "lmstudio", "strata")})
LOCAL = {"current": {"engine": "ollama", "label": "Ollama", "local": True, "model": "gpt-oss:20b", "reasoning": "low", "reasoning_label": "Léger"},
         "engines": ENGINES}

ROOM = news(1, "BIO", "Changement de salle pour le TD de jeudi",
            "Le TD 4 de jeudi a lieu en salle B12 au lieu de A03. Apportez vos ordinateurs.")
WEEK = [deadline(20, "STAT", "Rendu du TP 4 — régression logistique"), deadline(51, "PROG", "Projet Python : premier jalon"),
        deadline(122, "GEN", "Quiz — génétique des populations", exam=True)]
STATUS = {
    "version": 1, "generated_at": NOW, "slug": "demo", "env_name": "Mes cours", "env_root": "C:\\Moodle", "site": SITE,
    "sitename": "Université Exemple", "index_path": "C:\\Moodle\\Accueil.md", "vault_dir": "C:\\Moodle", "log_path": "C:\\Moodle\\sync.log",
    "schedule_installed": True, "task_name": "Demo", "interval_minutes": 120, "running": False, "last_scheduled_at": NOW - 1800,
    "last_sync": NOW - 1800, "last_attempt": NOW - 1800, "counts": {"tracked": 146, "inbox": 1, "zotero_pending": 2},
    "recent_files": [
        recent("1", "STAT", "TP4_regression_logistique.pdf", "Statistiques/TP/TP04", 0.4, why="dossier choisi par l'IA"),
        recent("2", "BIO", "TD3_alignement_de_sequences.pdf", "Biologie/TD/TD03", 2.2),
        recent("3", "GEN", "TD2_croisements.pdf", "Génétique/TD/TD02", 26),
        recent("4", "ANG", "Unit_4_vocabulary_and_pronunciation_worksheet_teacher_version.pdf",
               "Anglais/Moodle/Unit 4 - Vocabulary and pronunciation/Worksheets", 50),
        recent("5", "BIO", "Lecture_phylogenie.pdf", "", 74, status="in_zotero")],
    "inbox": [recent("9", "PROG", "consignes_projet.pdf", "Programmation/_a_classer", 0.4, status="inbox")], "zotero_pending": [],
    "upcoming": [*WEEK, deadline(220, "ANG", "Oral : présentation d'un article"),
                 deadline(360, "BIO", "Compte rendu de TP — phylogénie moléculaire et construction d'arbres à partir d'alignements")],
    "announcements": [ROOM, news(5, "STAT", "Données du TP 4 mises à jour", "Le fichier contenait une erreur.", attachment=True),
                      news(74, "GEN", "Permanence avant le partiel", "Mardi de 12 h à 13 h en amphi C.")],
    "essentials": {"problems": [{"kind": "classify", "message": "Claude Code ne répond pas (délai dépassé)."}],
                   "week": WEEK, "changes": [ROOM], "exams": [deadline(220, "ANG", "Oral : présentation d'un article", exam=True)]},
    "history": [{"at": NOW - 1800, "ok": True, "new": 2, "inbox": 1}, {"at": NOW - 9000, "ok": True},
                {"at": NOW - 16200, "ok": False, "error": "Moodle injoignable (réseau)", "kind": "network"}],
    "sync_argv": ["x"], "token_argv": ["x"], "ai": AI["current"], "ai_argv": ["x"], "courses_argv": ["x"], "add_new_courses": True,
    "new_courses": [{"id": 6, "at": NOW - 1800, "name": "Écologie évolutive", "status": "followed", "folder": "Écologie"}],
}
FIELDS = {"grade": "31 / 40", "on20": 15.5, "ratio": 0.775, "workbook": "Reportée dans le classeur (Génétique, note 2)", "workbook_tone": "ok",
          "feedback": "Très bonne maîtrise des croisements ; la partie sur les cartes génétiques est à revoir."}
NOTES = {
    "version": 1, "generated_at": NOW, "slug": "demo", "enabled": True, "interval_minutes": 15, "schedule_installed": True, "running": False,
    "last_check": NOW - 240, "last_attempt": NOW, "requests_dir": "", "check_argv": ["x"],
    "grades": [
        grade("8/41", "GEN", "Partiel de génétique", "mystery", 0.3, "🦉", "#8E6CCF", teaser="Perchée sur sa branche, elle attend ton regard."),
        grade("8/42", "GEN", "Contrôle continu de génétique", "revealed", 0.5, "🧬", "#E0A526", revealed_at=NOW - 100, **FIELDS),
        grade("3/17", "STAT", "Quiz 3 — tests statistiques", "revealed", 48, "🎯", "#3BA272", revealed_at=NOW - 47 * HOUR, grade="8,5 / 10",
              workbook="Reportée dans le classeur", workbook_tone="ok"),
        grade("5/22", "ANG", "Compréhension orale", "revealed", 140, "🎧", "#4A90D9", revealed_at=NOW - 139 * HOUR, grade="14 / 20")],
}
COURSES = [("GEN", "Génétique — L3 Biologie"), ("STAT", "Statistiques appliquées"), ("BIO", "Bioinformatique des séquences"),
           ("INFO-SCOL", "Informations scolarité"), ("PROG", "Programmation Python")]
SETUP = {
    "probe": {"version": tray.__version__, "default_env": str(Path.home() / "Moodle"), "obsidian": True,
              "vaults": [str(Path.home() / "Documents" / "Études")], "engines": ENGINES, "installs": [], "sites": sites.for_app()},
    "environments": [{"path": str(Path.home() / "OneDrive" / "Licence 3"), "site": SITE, "mine": False, "courses": 5,
                      "last_sync": NOW - 40 * HOUR, "vault": "Tableau de bord (PC-CAMILLE)"}],
    "site": {"site": SITE, "sitename": "Université Exemple", "usable": True, "login": "browser"},
    "launch": {"method": "browser", "passport": "x", "url": SITE},
    "courses": [{"id": n, "shortname": code, "fullname": name, "configured": False, "ignored": False}
                for n, (code, name) in enumerate(COURSES, 1)],
    "installed": {"steps": ["sync", "schedule"], "pending": []},
}


def write_state(root):
    """État fictif du pont, dans `root` pris pour %LOCALAPPDATA%."""
    data = Path(root) / "moodle-bridge"
    cache = data / "Cache" / "demo"
    cache.mkdir(parents=True)
    sealed = base64.b64encode(json.dumps(FIELDS).encode()).decode()
    for name, content in (("status", STATUS), ("notes", NOTES), ("notes-sealed", {"version": 1, "sealed": {"8/41": sealed}}),
                          ("ai", AI), ("ai-local", LOCAL), ("ai-bare", {"engines": BARE}), ("setup", SETUP)):
        (cache / f"{name}.json").write_text(json.dumps(content), encoding="utf-8")
    (data / "app.json").write_text(json.dumps({"lastSeen": {"demo": NOW - 3 * HOUR}}), encoding="utf-8")


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    out = Path(sys.argv[1]).resolve()
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="moodle-bridge-demo-") as tmp:
        write_state(tmp)
        exe = tray.build(Path(tmp) / "app", demo=Path(__file__).with_name("Demo.cs"))
        for theme in ("clair", "sombre"):
            subprocess.run([str(exe), "--render", str(out), theme], check=True, timeout=120, env={**os.environ, "LOCALAPPDATA": tmp})
    print(f"{len(list(out.glob('*.png')))} images dans {out}")


if __name__ == "__main__":
    main()
