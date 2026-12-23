"""Trouver un Moodle : par le nom de l'établissement, dans l'annuaire livré avec le pont (etablissements.txt), ou à
partir de l'adresse de n'importe quelle page du site.

L'application reçoit l'annuaire avec `init --probe` et cherche elle-même, à chaque lettre tapée : `Sites.cs` (Windows)
et `Sites.swift` (macOS) suivent les règles de `fold`, `search`, `city` et `is_address`.
"""

import re
import socket
import ssl
import time
import unicodedata
import urllib.error
import urllib.request
from pathlib import Path
from urllib.parse import parse_qsl, unquote, urlparse, urlsplit

from . import api

DIRECTORY = Path(__file__).with_name("etablissements.txt")
# Mots sans effet sur la recherche, dans l'annuaire comme dans ce que l'on tape
SMALL_WORDS = frozenset("a au aux d de des du en et l la le les campus ent espe fac faculte iae inspe iut moodle ufr fr http https www".split())
# Début des pages d'un Moodle, à retirer d'une adresse copiée dans le navigateur pour retrouver la racine du site
PAGE = re.compile(r"/(?:(?:admin|auth|blocks|blog|calendar|course|enrol|grade|local|login|message|mod|my|user)(?:/.*)?"
                  r"|[a-z]+\.php(?:/.*)?)$")
ADDRESS = re.compile(r"(?:[a-z0-9_-]+\.)+[a-z]{2,}(?::\d+)?(?:[/?#]\S*)?|localhost(?::\d+)?(?:/\S*)?", re.I)
WWWROOT = re.compile(r'"wwwroot"\s*:\s*"([^"]+)"')


# ---------------------------------------------------------------- recherche par nom

def fold(text):
    """« L'Université d'Orléans » → « universite orleans » : sans accents, ponctuation ni petits mots."""
    text = unicodedata.normalize("NFD", (text or "").lower().replace("œ", "oe"))
    text = "".join(c for c in text if not unicodedata.combining(c))
    text = re.sub(r"(?<=[a-z])(?=\d)", " ", re.sub(r"[^a-z0-9]+", " ", text))  # « Paris8 » se cherche comme « Paris 8 »
    return " ".join(word for word in text.split() if word not in SMALL_WORDS)


def for_app():
    """Ce qu'il faut à l'application pour chercher sans rappeler le pont."""
    return {"small_words": sorted(SMALL_WORDS), "entries": directory()}


def directory(today=None):
    """Établissements dans l'ordre de l'annuaire : nom, villes, adresse du Moodle et clé de recherche."""
    today = today or time.localtime()
    year = today.tm_year if today.tm_mon >= 8 else today.tm_year - 1  # année universitaire en cours
    entries = []
    for line in DIRECTORY.read_text("utf-8").splitlines():
        if not line.strip() or line.startswith("#"):
            continue
        name, others, cities, site = [cell.strip() for cell in line.split("|")]
        for mark, value in (("{AAAA}", year), ("{AA}", year % 100), ("{AA+1}", (year + 1) % 100)):
            site = site.replace(mark, f"{value:02}")
        cities = [city.strip() for city in cities.split(",")]
        entries.append({"name": name, "cities": cities, "site": site,
                        "key": "|" + "|".join(filter(None, map(fold, [name, *others.split(","), *cities]))) + "|"})
    return entries


def search(text, entries=None):
    """Établissements dont chaque mot cherché commence un mot du nom, d'un autre nom ou de la ville. D'abord ceux dont
    c'est exactement un nom ou la ville, puis ceux dont le nom commence ainsi, puis un autre nom, puis le reste."""
    wanted = fold(text)
    if not wanted:
        return []
    found = [entry for entry in (directory() if entries is None else entries)
             if all(" " + word in entry["key"] or "|" + word in entry["key"] for word in wanted.split())]

    def rank(entry):
        key = entry["key"]
        return 0 if f"|{wanted}|" in key else 1 if key.startswith("|" + wanted) else 2 if f"|{wanted}" in key else 3
    return sorted(found, key=rank)


def city(entry, text):
    """Ville à montrer : celle qui répond le mieux à la recherche, sinon la première."""
    words = fold(text).split()
    return max(entry["cities"], key=lambda name: sum(" " + word in " " + fold(name) for word in words))


# ---------------------------------------------------------------- adresse d'un Moodle

def is_address(text):
    text = (text or "").strip()
    return "://" in text or bool(ADDRESS.fullmatch(text))


def normalize_site(raw):
    """Racine du site à partir de ce que l'utilisateur colle (adresse d'une page, sans https…)."""
    raw = (raw or "").strip()
    if not raw:
        return None
    if "://" not in raw:
        raw = "https://" + raw
    parsed = urlparse(raw)
    path = parsed.path.rstrip("/")
    while PAGE.search(path):
        path = PAGE.sub("", path)
    return f"{parsed.scheme}://{parsed.netloc}{path}".rstrip("/")


def _announced(address, timeout):
    """Racines possibles d'après la page elle-même : celle que tout Moodle écrit dans ses pages, puis l'adresse d'arrivée
    après redirection, et celle où une page de connexion (CAS…) doit renvoyer."""
    request = urllib.request.Request(address, headers={"User-Agent": api.USER_AGENT, "Accept": "text/html"})
    try:
        response = api.urlopen(request, timeout)
    except urllib.error.HTTPError as exc:
        response = exc
    with response:
        final, page = response.geturl(), response.read(500_000).decode("utf-8", "replace")
    roots = [root.replace("\\/", "/") for root in WWWROOT.findall(page)[:1]] + [normalize_site(final)]
    roots += [normalize_site(unquote(value)) for _, value in parse_qsl(urlsplit(final).query) if value.startswith("http")]
    return [root for root in roots if address.startswith("http:") or root.startswith("https:")]


def discover(address, timeout=20):
    """(racine, configuration publique) du Moodle dont `address` est une page.

    Un Moodle est parfois dans un sous-dossier du site, ou change d'adresse à chaque rentrée : quand la racine supposée ne
    répond pas, la page dit où il est."""
    root = normalize_site(address)
    if not root or re.search(r"\s", root):
        raise ValueError("adresse invalide" if root else "adresse vide")
    try:
        return root, api.public_config(root, timeout)
    except api.BlockedError:
        raise
    except (urllib.error.HTTPError, ValueError, api.MoodleError) as exc:  # le site répond, mais pas comme un Moodle
        refusal = exc
    page = address.strip() if "://" in address else root
    try:
        roots = _announced(page, timeout)
    except (OSError, ValueError):
        raise refusal
    for other in dict.fromkeys(roots):
        if other != root:
            try:
                return other, api.public_config(other, timeout)
            except api.BlockedError:
                raise
            except (OSError, ValueError, api.MoodleError):
                continue
    raise refusal


def explain(address, exc):
    """Pourquoi le pont ne peut pas utiliser ce Moodle, et quoi faire : une phrase pour l'utilisateur."""
    site = normalize_site(address) or "Cette adresse"
    host = urlsplit(site).netloc or site
    reason = getattr(exc, "reason", None) or exc
    if isinstance(exc, api.BlockedError):
        return f"{host} n'accepte que les navigateurs (protection anti-robots) : le pont ne peut pas s'y connecter."
    if isinstance(reason, socket.gaierror):
        return f"{host} est introuvable. Vérifie l'adresse et ta connexion à Internet."
    if isinstance(reason, (socket.timeout, TimeoutError, ConnectionError)):
        return f"{host} ne répond pas. Ce Moodle ne s'ouvre peut-être que depuis le réseau de l'établissement, ou par son VPN."
    if isinstance(reason, ssl.SSLCertVerificationError):
        return f"Le certificat de {host} n'est pas reconnu ({reason.verify_message}) : la connexion ne serait pas sûre."
    if isinstance(exc, api.MoodleError):
        return f"{host} est bien un Moodle, mais il répond par une erreur ({exc}) : le pont ne peut pas s'y connecter."
    detail = (f" (erreur {exc.code})" if isinstance(exc, urllib.error.HTTPError)
              else "" if isinstance(exc, ValueError) else f" ({reason})")
    return f"{site} ne répond pas comme un Moodle{detail}. Ouvre ton Moodle dans le navigateur, puis copie l'adresse de la page."
