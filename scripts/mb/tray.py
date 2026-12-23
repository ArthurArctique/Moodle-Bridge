"""Application de la zone de notification de Windows (C#, WPF), compilée sur place avec le compilateur livré avec Windows.

Même rôle et mêmes fonctions que l'application de barre des menus de macOS (menubar.py) : elle lit l'état que le pont
écrit à chaque appel (snapshot.py), relance la tâche planifiée, et sa fenêtre d'installation lance le pont, celui du
dépôt ou celui qu'embarque l'application de la release (windows/release/make_release.py).
"""

import os
import shutil
import subprocess
import tempfile
import time
import zipfile
from pathlib import Path

from . import __version__, system
from .menubar import APP_NAME, BuildError, bundle_bridge

EXECUTABLE = "MoodleBridge.exe"
DEFAULT_DEST = Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local") / "Programs" / APP_NAME
ROOT = Path(__file__).resolve().parents[2]
WINDOWS = ROOT / "windows"
SOURCES = sorted(WINDOWS.glob("*.cs"))
FRAMEWORK = Path(os.environ.get("WINDIR") or r"C:\Windows") / "Microsoft.NET"
WPF_REFERENCES = ("PresentationFramework", "PresentationCore", "WindowsBase", "UIAutomationTypes")
REFERENCES = ("System.Xaml", "System.Core", "System.Drawing", "System.Windows.Forms", "System.Web.Extensions",
              "System.IO.Compression", "System.IO.Compression.FileSystem")
# Texte propre à cette application (App.cs) : ne jamais remplacer un autre programme du même nom
MARK = "Local\\MoodleBridge.App".encode("utf-16-le")
VERSION_SOURCE = """using System.Reflection;
[assembly: AssemblyTitle("{name}")]
[assembly: AssemblyProduct("{name}")]
[assembly: AssemblyDescription("Tes cours Moodle, à jour tout seuls")]
[assembly: AssemblyVersion("{version}.0")]
[assembly: AssemblyInformationalVersion("{version}")]
"""


def _compiler():
    for folder in ("Framework64", "FrameworkArm64", "Framework"):
        found = FRAMEWORK / folder / "v4.0.30319" / "csc.exe"
        if found.exists():
            return found
    raise BuildError(f"compilateur C# introuvable dans {FRAMEWORK} : il est livré avec Windows 10 et 11")


def _compile(work, output, resources, sources, icon=None, define=None):
    csc = _compiler()
    command = [str(csc), "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+", "/utf8output", "/codepage:65001",
               f"/out:{output}", f"/win32manifest:{WINDOWS / 'app.manifest'}",
               *(f"/reference:{csc.parent / 'WPF' / name}.dll" for name in WPF_REFERENCES),
               *(f"/reference:{name}.dll" for name in REFERENCES),
               # Noms relatifs : csc coupe un argument /resource à la première virgule du chemin
               *(f"/resource:{name}" for name in resources)]
    if icon:
        command.append(f"/win32icon:{icon}")
    if define:
        command.append(f"/define:{define}")
    result = subprocess.run([*command, *map(str, sources)], cwd=work, capture_output=True, encoding="utf-8",
                            errors="replace", creationflags=system.NO_WINDOW)
    if result.returncode != 0:
        raise BuildError((result.stdout + result.stderr).strip()[-3000:] or "csc a échoué")


def build(out_dir, with_bridge=False, repo=None, demo=None):
    """`with_bridge` embarque le pont, `repo` : dépôt dont la fenêtre d'installation lance le pont, `demo` : source
    ajoutée pour le rendu de démonstration."""
    if not SOURCES:
        raise BuildError(f"sources de l'application introuvables dans {WINDOWS}")
    out = Path(out_dir)
    work, output = out / "build", out / EXECUTABLE
    work.mkdir(parents=True)
    shutil.copy2(WINDOWS / "Styles.xaml", work)
    resources = ["Styles.xaml"]
    if repo:
        (work / "repo").write_text(str(repo), encoding="utf-8")
        resources.append("repo")
    if with_bridge:
        bridge = work / "bridge"
        bridge.mkdir()
        bundle_bridge(bridge)
        shutil.copy2(bridge / "bridge-version", work)
        with zipfile.ZipFile(work / "bridge.zip", "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(p for p in bridge.rglob("*") if p.is_file()):
                archive.write(path, path.relative_to(bridge).as_posix())
        resources += ["bridge.zip", "bridge-version"]
    version = work / "Version.cs"
    version.write_text(VERSION_SOURCE.format(name=APP_NAME, version=__version__), encoding="utf-8")
    sources = [*SOURCES, version, *([demo] if demo else [])]
    define = "DEMO" if demo else None
    _compile(work, output, resources, sources, define=define)
    # L'application dessine elle-même son icône (App.cs) : l'extraire, puis recompiler avec
    icon = work / "app.ico"
    subprocess.run([str(output), "--write-icon", str(icon)], timeout=60)
    if icon.exists():
        _compile(work, output, resources, sources, icon=icon, define=define)
    shutil.rmtree(work)
    return output


def _own_app(path):
    try:
        return MARK in path.read_bytes()
    except OSError:
        return False


def _check_real(dest):
    """Un programme du Microsoft Store (Python compris) écrit dans AppData par une copie privée que Windows ne montre
    à aucun autre programme : l'application y serait introuvable."""
    if "packages" in (part.lower() for part in dest.resolve().parts):
        raise BuildError("Windows isole les fichiers écrits par ce programme (Python du Microsoft Store, ou terminal d'une "
                         "application du Store). Relance la commande depuis PowerShell, avec le Python de python.org")


def _retry(action):
    """L'application met un instant à se fermer et à libérer son fichier."""
    for attempt in range(40):
        try:
            return action()
        except PermissionError:
            if attempt == 39:
                raise BuildError(f"{EXECUTABLE} est encore ouvert : quitte Moodle Bridge, puis réessaie") from None
            time.sleep(0.25)


def install(dest=DEFAULT_DEST, launch=True):
    dest = Path(dest).expanduser().absolute()
    target = dest / EXECUTABLE
    if target.exists() and not _own_app(target):
        raise BuildError(f"{target} existe déjà et n'est pas cette application")
    created = not dest.exists()
    dest.mkdir(parents=True, exist_ok=True)
    try:
        _check_real(dest)
        with tempfile.TemporaryDirectory(prefix="moodle-bridge-app-") as tmp:
            built = build(tmp, repo=ROOT)
            subprocess.run([str(built), "--quit"], timeout=30)
            _retry(lambda: shutil.copyfile(built, target))
    except BuildError:
        if created and not any(dest.iterdir()):
            dest.rmdir()
        raise
    subprocess.run([str(target), "--register"], timeout=30)
    if launch:
        subprocess.Popen([str(target)], cwd=dest, close_fds=True)
    return target


def uninstall(dest=DEFAULT_DEST):
    target = Path(dest).expanduser().absolute() / EXECUTABLE
    if not target.exists() or not _own_app(target):
        return False
    subprocess.run([str(target), "--quit"], timeout=30)
    subprocess.run([str(target), "--unregister"], timeout=30)
    _retry(target.unlink)
    if not any(target.parent.iterdir()):
        target.parent.rmdir()
    return True
