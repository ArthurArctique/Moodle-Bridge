"""Ce qui dépend du système : dossiers de cache et de données, notifications, presse-papiers, processus, Obsidian.

Le pont tourne sous macOS, Windows et Linux avec la seule bibliothèque standard de Python. Chaque fonction
d'ici échoue en silence quand l'outil du système manque (une notification perdue n'arrête jamais un passage).
"""

import hashlib
import json
import os
import platform
import re
import shutil
import subprocess
import sys
from pathlib import Path

IS_MAC = sys.platform == "darwin"
IS_WINDOWS = os.name == "nt"
IS_LINUX = not IS_MAC and not IS_WINDOWS
HAS_APP = IS_MAC or IS_WINDOWS  # une application affiche l'état du pont (menubar.py, tray.py)
APP_DIR = "moodle-bridge"
# Sous Windows, une commande lancée en arrière-plan ne doit pas ouvrir de fenêtre de console
NO_WINDOW = 0x08000000 if IS_WINDOWS else 0
# Les outils de Windows (schtasks, powershell) répondent dans la page de codes OEM, pas dans celle de Python
TOOL_ENCODING = {"encoding": "oem", "errors": "replace"} if IS_WINDOWS else {}


def name():
    return "macOS" if IS_MAC else "Windows" if IS_WINDOWS else "Linux"


def _xdg(variable, fallback):
    value = os.environ.get(variable)
    return Path(value) if value else Path.home() / fallback


def _local_appdata():
    value = os.environ.get("LOCALAPPDATA")
    return Path(value) if value else Path.home() / "AppData" / "Local"


def cache_root():
    """Cache du pont (téléchargements en cours, état pour l'application), hors de l'espace de travail."""
    if IS_MAC:
        return Path.home() / "Library" / "Caches" / APP_DIR
    if IS_WINDOWS:
        return _local_appdata() / APP_DIR / "Cache"
    return _xdg("XDG_CACHE_HOME", ".cache") / APP_DIR


def data_root():
    """Données durables propres au Mac ou au PC (environnement Python d'openpyxl…)."""
    if IS_MAC:
        return Path.home() / "Library" / "Application Support" / APP_DIR
    if IS_WINDOWS:
        return _local_appdata() / APP_DIR
    return _xdg("XDG_DATA_HOME", ".local/share") / APP_DIR


def log_root():
    """Sorties des tâches planifiées."""
    if IS_MAC:
        return Path.home() / "Library" / "Logs" / APP_DIR
    return data_root() / "logs"


def computer_name():
    """Nom de cet ordinateur, utilisable dans un nom de dossier."""
    name = None
    if IS_MAC:  # celui du réseau change d'un Wi-Fi à l'autre
        proc = run_quiet(["/usr/sbin/scutil", "--get", "LocalHostName"])
        name = proc.stdout.strip() if proc and proc.returncode == 0 else None
    return re.sub(r"[^\w-]+", "-", name or platform.node().split(".")[0]).strip("-")[:40] or "ordinateur"


def computer_id():
    """Identifiant de cet ordinateur, haché : distingue ceux qui partagent un dossier, même s'ils portent le même nom."""
    raw = None
    if IS_WINDOWS:
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Microsoft\Cryptography", 0,
                                winreg.KEY_READ | winreg.KEY_WOW64_64KEY) as key:
                raw = winreg.QueryValueEx(key, "MachineGuid")[0]
        except OSError:
            pass
    elif IS_MAC:
        proc = run_quiet(["/usr/sbin/ioreg", "-rd1", "-c", "IOPlatformExpertDevice"])
        match = proc and re.search(r'"IOPlatformUUID" = "([^"]+)"', proc.stdout or "")
        raw = match and match[1]
    else:
        try:
            raw = Path("/etc/machine-id").read_text("ascii").strip()
        except (OSError, ValueError):
            pass
    return hashlib.sha1((raw or platform.node()).encode()).hexdigest()[:12]


def local_drives():
    """Lecteurs locaux de Windows (« D:\\ »…). Un lecteur réseau n'est pas proposé : absent, il ferait attendre."""
    import ctypes
    kernel32 = ctypes.windll.kernel32
    present = kernel32.GetLogicalDrives()
    drives = [f"{chr(65 + n)}:\\" for n in range(26) if present >> n & 1]
    return [Path(drive) for drive in drives if kernel32.GetDriveTypeW(drive) == 3]  # DRIVE_FIXED


def pid_alive(pid):
    """Vrai si le processus existe encore (un verrou dont le processus a disparu est abandonné)."""
    pid = int(pid)
    if pid <= 0:
        return False
    if IS_WINDOWS:
        # os.kill(pid, 0) enverrait Ctrl+C sous Windows : interroger le processus sans y toucher
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            return False
        try:
            code = ctypes.c_ulong()
            if not kernel32.GetExitCodeProcess(handle, ctypes.byref(code)):
                return False
            return code.value == 259  # STILL_ACTIVE
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


def utf8_stdio():
    """Entrée et sorties du pont en UTF-8. Sous Windows, une sortie redirigée (application, agent, journal) prend
    sinon la page de codes de la machine : un accent y est illisible, un emoji arrête la commande."""
    if IS_WINDOWS:
        for stream in (sys.stdin, sys.stdout, sys.stderr):
            if hasattr(stream, "reconfigure"):  # aucune sortie avec pythonw
                stream.reconfigure(encoding="utf-8")


def run_quiet(args, timeout=15, **kwargs):
    """Lance une commande du système sans fenêtre ni sortie ; None si elle est introuvable ou échoue."""
    try:
        return subprocess.run(args, capture_output=True, text=True, timeout=timeout,
                              creationflags=NO_WINDOW, **TOOL_ENCODING, **kwargs)
    except (OSError, subprocess.SubprocessError):
        return None


def _applescript(text):
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"') + '"'


def _xml(text):
    return (text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
            .replace('"', "&quot;").replace("'", "&apos;"))


# Notification Windows (toast) par PowerShell, sans module à installer
WINDOWS_TOAST = r"""
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null
[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null
$xml = New-Object Windows.Data.Xml.Dom.XmlDocument
$xml.LoadXml($env:MOODLE_BRIDGE_TOAST)
# Au nom de l'application si elle est installée (clé écrite par windows/System.cs), sinon de PowerShell, toujours connu
# du centre de notifications
$app = 'MoodleBridge'
if (-not (Test-Path "HKCU:\Software\Classes\AppUserModelId\$app")) {
    $app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
}
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show(
    [Windows.UI.Notifications.ToastNotification]::new($xml))
"""


def notify(title, message, subtitle=None):
    """Notification du système ; silencieuse si l'outil manque."""
    if IS_MAC:
        script = f"display notification {_applescript(message)} with title {_applescript(title)}"
        if subtitle:
            script += f" subtitle {_applescript(subtitle)}"
        run_quiet(["osascript", "-e", script], timeout=10)
    elif IS_WINDOWS:
        lines = "".join(f"<text>{_xml(t)}</text>" for t in (title, subtitle, message) if t)
        toast = f"<toast><visual><binding template='ToastGeneric'>{lines}</binding></visual></toast>"
        run_quiet(["powershell", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command",
                   WINDOWS_TOAST], timeout=20, env={**os.environ, "MOODLE_BRIDGE_TOAST": toast})
    elif shutil.which("notify-send"):
        run_quiet(["notify-send", title, f"{subtitle}\n{message}" if subtitle else message], timeout=10)


def read_clipboard():
    """Texte du presse-papiers, ou None si aucun outil ne permet de le lire."""
    if IS_MAC:
        commands = [["pbpaste"]]
    elif IS_WINDOWS:
        commands = [["powershell", "-NoProfile", "-NonInteractive", "-Command", "Get-Clipboard -Raw"]]
    else:
        commands = [["wl-paste", "--no-newline"], ["xclip", "-o", "-selection", "clipboard"], ["xsel", "-b", "-o"]]
    for command in commands:
        if shutil.which(command[0]):
            result = run_quiet(command)
            if result and result.returncode == 0:
                return result.stdout
    return None


def clear_clipboard():
    if IS_MAC:
        run_quiet(["pbcopy"], input="")
    elif IS_WINDOWS:
        run_quiet(["powershell", "-NoProfile", "-NonInteractive", "-Command", "Set-Clipboard -Value $null"])
    elif shutil.which("wl-copy"):
        run_quiet(["wl-copy", "--clear"])
    elif shutil.which("xclip"):
        run_quiet(["xclip", "-selection", "clipboard"], input="")


def background_python():
    """Interpréteur pour les tâches planifiées : pythonw sous Windows, pour ne pas ouvrir de console."""
    python = Path(sys.executable).resolve()
    if IS_WINDOWS:
        windowless = python.with_name("pythonw.exe")
        if windowless.exists():
            return windowless
    return python


def console_python():
    """Interpréteur des commandes lancées à la demande (application, terminal) : python.exe, même quand l'état est
    écrit par la tâche planifiée, qui tourne avec pythonw."""
    python = Path(sys.executable).resolve()
    if IS_WINDOWS and python.name.lower() == "pythonw.exe":
        console = python.with_name("python.exe")
        if console.exists():
            return console
    return python


def refresh_path():
    """Windows : ajoute au PATH du processus les dossiers qui y ont été inscrits depuis son démarrage. Une commande
    qu'on vient d'installer est ainsi trouvée sans relancer l'application ni rouvrir de session."""
    if not IS_WINDOWS:
        return
    import winreg
    folders = [f for f in os.environ.get("PATH", "").split(os.pathsep) if f]
    seen = {os.path.normcase(f.rstrip("\\/")) for f in folders}
    for root, key in ((winreg.HKEY_LOCAL_MACHINE, r"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
                      (winreg.HKEY_CURRENT_USER, "Environment")):
        try:
            with winreg.OpenKey(root, key) as handle:
                value = str(winreg.QueryValueEx(handle, "Path")[0])
        except OSError:
            continue
        for folder in os.path.expandvars(value).split(os.pathsep):
            name = os.path.normcase(folder.rstrip("\\/"))
            if folder and name not in seen:
                seen.add(name)
                folders.append(folder)
    os.environ["PATH"] = os.pathsep.join(folders)


def allow_online_files():
    """macOS : un fichier que OneDrive ou iCloud ne garde plus qu'en ligne est retéléchargé quand le pont, ou une commande
    qu'il lance, le lit. Une tâche planifiée n'y a pas droit d'office : elle échouerait dès que la configuration ou l'état
    a été retiré du disque pour faire de la place."""
    if IS_MAC:
        import ctypes
        # sys/resource.h : IOPOL_TYPE_VFS_MATERIALIZE_DATALESS_FILES, IOPOL_SCOPE_PROCESS, IOPOL_MATERIALIZE_DATALESS_FILES_ON
        ctypes.CDLL(None).setiopolicy_np(3, 0, 2)


def command_dirs():
    """Dossiers où les outils d'IA s'installent, et que la tâche planifiée ou l'application n'ont pas dans leur PATH."""
    home = Path.home()
    folders = [home / d for d in (".local/bin", ".claude/local", ".npm-global/bin", ".bun/bin", ".volta/bin",
                                  ".lmstudio/bin")]
    if IS_WINDOWS:
        roaming, local = Path(os.environ.get("APPDATA") or home / "AppData" / "Roaming"), _local_appdata()
        return folders + [roaming / "npm", local / "agy" / "bin", local / "Programs" / "OpenAI" / "Codex" / "bin",
                          local / "Programs" / "Ollama", local / "Strata" / "terminal" / "current" / "bin"]
    folders += [Path("/opt/homebrew/bin"), Path("/usr/local/bin")]
    return folders + ([Path("/Applications/Ollama.app/Contents/Resources")] if IS_MAC else [])


def find_command(command):
    """Chemin complet d'une commande (gère les extensions .exe/.cmd de Windows), ou None."""
    if not command:
        return None
    path = Path(command).expanduser()
    if path.is_absolute():
        return str(path) if path.exists() else None
    return shutil.which(str(command))


# ---------------------------------------------------------------- Obsidian (facultatif)

def _obsidian_config():
    if IS_MAC:
        return Path.home() / "Library" / "Application Support" / "obsidian" / "obsidian.json"
    if IS_WINDOWS:
        appdata = os.environ.get("APPDATA")
        return (Path(appdata) if appdata else Path.home() / "AppData" / "Roaming") / "obsidian" / "obsidian.json"
    return _xdg("XDG_CONFIG_HOME", ".config") / "obsidian" / "obsidian.json"


def obsidian_installed():
    if _obsidian_config().exists():
        return True
    if IS_MAC:
        return any(p.exists() for p in (Path("/Applications/Obsidian.app"), Path.home() / "Applications" / "Obsidian.app"))
    if IS_WINDOWS:
        return (_local_appdata() / "Programs" / "Obsidian" / "Obsidian.exe").exists()
    return bool(shutil.which("obsidian"))


def obsidian_vaults():
    """Coffres connus d'Obsidian (chemins existants), le plus récemment ouvert d'abord."""
    try:
        data = json.loads(_obsidian_config().read_text("utf-8"))
    except (OSError, ValueError):
        return []
    vaults = [v for v in (data.get("vaults") or {}).values() if isinstance(v, dict) and v.get("path")]
    vaults.sort(key=lambda v: -(v.get("ts") or 0))
    return [Path(v["path"]) for v in vaults if Path(v["path"]).is_dir()]
