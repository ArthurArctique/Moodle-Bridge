"""Vérifie en ligne les adresses de l'annuaire (scripts/mb/etablissements.txt) : celles qui ne répondent pas comme un
Moodle, et celles dont l'API de l'appli mobile est fermée. À lancer après une modification, et à chaque rentrée :

python3 tests/annuaire.py [nom, ville ou sigle]
"""

import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

from mb import api, sites, system  # noqa: E402


def check(site):
    try:
        root, public = sites.discover(site)
    except (OSError, ValueError, api.MoodleError) as exc:
        return sites.explain(site, exc)
    if not (public.get("enablewebservices") and public.get("enablemobilewebservice")):
        return f"API fermée ({public.get('sitename')})"
    return None if root == site else f"ouvert, à l'adresse {root}"


if __name__ == "__main__":
    system.utf8_stdio()
    entries = sites.search(" ".join(sys.argv[1:])) if sys.argv[1:] else sites.directory()
    addresses = list(dict.fromkeys(entry["site"] for entry in entries))
    with ThreadPoolExecutor(16) as pool:
        for site, remark in zip(addresses, pool.map(check, addresses)):
            if remark:
                print(f"{site} : {remark}")
    print(f"{len(entries)} établissements, {len(addresses)} adresses")
