"""Release Windows : Moodle-Bridge-Windows.exe, un seul fichier avec le pont embarqué et l'icône.

Produit dist/Moodle-Bridge-Windows.exe, au nom fixe pour que le lien du README mène toujours à la dernière version.
Au premier lancement, l'application se range dans %LOCALAPPDATA%\\Programs\\Moodle Bridge et crée son raccourci. Elle
n'est pas signée : Windows SmartScreen demande de confirmer (« Informations complémentaires › Exécuter quand même »).

Usage : py -3 -I windows/release/make_release.py [--expect-tag v1.2.0]
Lancé par GitHub Actions (.github/workflows/release.yml) à chaque tag v*.
"""

import argparse
import os
import shutil
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

from mb import __version__, system, tray  # noqa: E402

PROGRAM = "Moodle-Bridge-Windows.exe"


def main():
    system.utf8_stdio()
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--expect-tag", help="tag de la release (vX.Y.Z) : doit correspondre à la version du pont")
    parser.add_argument("--out", default=str(ROOT / "dist"), help="dossier du programme (par défaut dist/)")
    args = parser.parse_args()
    if args.expect_tag and args.expect_tag.removeprefix("v") != __version__:
        sys.exit(f"le tag {args.expect_tag} ne correspond pas à la version du pont ({__version__}, "
                 "scripts/mb/__init__.py) : mets-les d'accord avant de publier")

    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    program = out / PROGRAM
    with tempfile.TemporaryDirectory(prefix="moodle-bridge-release-") as tmp:
        try:
            built = tray.build(Path(tmp) / "app", with_bridge=True)
        except tray.BuildError as exc:
            sys.exit(f"fabrication impossible : {exc}")
        shutil.copyfile(built, program)
    print(f"{program} ({program.stat().st_size / 1e6:.1f} Mo) — Moodle Bridge {__version__}")
    return 0


if __name__ == "__main__":
    if os.name != "nt":
        sys.exit("cette release se fabrique sous Windows, avec le compilateur C# livré avec le système")
    sys.exit(main())
