"""Cours suivis : leurs réglages, et ceux qui apparaissent sur Moodle après l'installation.

Un cours absent de la configuration est nouveau. Avec `add_new_courses`, le passage qui le découvre le suit aussitôt ;
sinon il attend d'être suivi ou ignoré. Un cours ignoré reste dans la configuration, marqué `skip` : il ne redevient
jamais nouveau.
"""

import json
import re
from collections import Counter

from . import util

RECENT = 7 * 86400  # un nouveau cours reste signalé une semaine, le temps de changer d'avis


def folder(shortname, taken=()):
    """Nom de dossier lisible et sûr tiré du nom court Moodle, unique parmi `taken`."""
    base = util.safe_name(re.sub(r"[\s/\\:]+", "-", shortname or "").strip("-"), 40) or "Cours"
    code, n = base, 2
    while code.lower() in {t.lower() for t in taken}:
        code, n = f"{base}-{n}", n + 1
    return code


def entries(courses, mode, existing=None, exclude=()):
    """Entrées `courses` de la configuration pour ces cours, sans toucher à celles qui existent.

    Chacun a son dossier, à côté de ceux des autres cours.
    """
    result = dict(existing or {})
    excluded = {str(courseid) for courseid in exclude}
    homes = [conf["dest"].rstrip("/").rpartition("/") for conf in result.values() if conf and conf.get("dest")]
    parent = Counter(parent for parent, _, _ in homes).most_common(1)[0][0] if homes else ""
    taken = [name for _, _, name in homes] + [conf.get("code") or "" for conf in result.values() if conf]
    for course in sorted(courses, key=lambda c: c.get("fullname") or ""):
        key = str(course["id"])
        if result.get(key):
            continue
        if key in excluded:
            result[key] = {"skip": True, "name": course.get("fullname")}
            continue
        code = folder(course.get("shortname") or course.get("fullname"), taken)
        taken.append(code)
        result[key] = {"dest": f"{parent}/{code}" if parent else code, "code": code, "mode": mode,
                       "name": course.get("fullname")}
    return result


def unknown(cfg, courses):
    """Cours ni suivis ni ignorés."""
    return [c for c in courses if not cfg.data["courses"].get(str(c["id"]))]


def edit(cfg, change):
    """Modifie la configuration, relue juste avant : l'application a pu y écrire pendant un passage."""
    data = json.loads(cfg.path.read_text("utf-8"))
    data.setdefault("courses", {})
    change(data)
    util.write_json_atomic(cfg.path, data)
    cfg.data.update({key: data[key] for key in ("courses", "add_new_courses") if key in data})


def follow(cfg, courses, mode=None):
    """Suit ces cours ; un cours qui avait été ignoré retrouve son dossier."""
    def change(data):
        known = data["courses"]
        for course in courses:
            conf = known.pop(str(course["id"]), None) or {}
            if conf.get("dest"):
                known[str(course["id"])] = {key: value for key, value in conf.items() if key != "skip"}
        data["courses"] = entries(courses, mode or cfg.data["default_mode"], known)
    edit(cfg, change)


def ignore(cfg, courses):
    """Ne suit plus ces cours ; leurs fichiers déjà rangés restent en place."""
    def change(data):
        for course in courses:
            conf = data["courses"].get(str(course["id"])) or {"name": course.get("fullname")}
            data["courses"][str(course["id"])] = {**conf, "skip": True}
    edit(cfg, change)


# ---------------------------------------------------------------- nouveaux cours

def discover(cfg, state, courses, now):
    """(cours suivis d'office, cours en attente d'une réponse, ceux-là vus pour la première fois).

    Les premiers ne sont suivis qu'en mémoire : `keep` les écrit une fois le passage réussi.
    """
    new, seen, auto = unknown(cfg, courses), state["new_courses"], cfg.data["add_new_courses"]
    first = [c for c in new if str(c["id"]) not in seen]
    enrolled, waiting = {str(c["id"]) for c in courses}, {str(c["id"]) for c in new}
    seen = {cid: at for cid, at in seen.items() if cid in enrolled and (cid in waiting or now - at <= RECENT)}
    state["new_courses"] = {**seen, **{str(c["id"]): now for c in (new if auto else first)}}
    if not auto:
        return [], new, first
    cfg.data["courses"] = entries(new, cfg.data["default_mode"], cfg.data["courses"])
    return new, [], []


def keep(cfg, added):
    """Écrit les cours suivis d'office ; une réponse donnée entre-temps dans l'application l'emporte."""
    found = {str(c["id"]): cfg.data["courses"][str(c["id"])] for c in added}
    edit(cfg, lambda data: data.update(courses={**found, **data["courses"]}))


def recent(cfg, state, now):
    """Nouveaux cours à montrer : ceux qui attendent une réponse, puis ceux de la semaine, suivis ou ignorés."""
    rows = []
    for course in state.get("remote", {}).get("courses", []):
        at = state.get("new_courses", {}).get(str(course["id"]))
        conf = cfg.data["courses"].get(str(course["id"]))
        if at is None or (conf and now - at > RECENT):
            continue
        status = "waiting" if not conf else "ignored" if conf.get("skip") else "followed"
        rows.append({"id": course["id"], "at": at, "name": course.get("fullname") or course.get("shortname") or "",
                     "status": status, "folder": conf["dest"] if status == "followed" else None})
    return sorted(rows, key=lambda row: (row["status"] != "waiting", -row["at"], row["name"]))
