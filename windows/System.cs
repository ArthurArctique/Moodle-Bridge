// Moodle Bridge — ce qui touche à Windows : fonctions natives, raccourci et ouverture de session, adresse
// moodlemobile://, dialogue entre deux lancements, Python et exécution du pont.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MoodleBridge
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string title);
        /// Ordre de l'Explorateur : « Test 2 » avant « Test 10 ».
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int StrCmpLogicalW(string a, string b);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);

        public const uint NoSize = 1, NoZOrder = 4, NoActivate = 16;

        /// Taille des petites icônes à l'échelle de la barre des tâches.
        public static int SmallIconSize()
        {
            try
            {
                IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
                uint dpi = taskbar == IntPtr.Zero ? 0 : GetDpiForWindow(taskbar);
                if (dpi > 0) return GetSystemMetricsForDpi(49, dpi);
            }
            catch (EntryPointNotFoundException) { }  // avant Windows 10 1607
            return GetSystemMetrics(49);
        }

        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);

        /// Écran de la barre des tâches qui porte les icônes de notification.
        public static System.Windows.Forms.Screen TrayScreen()
        {
            IntPtr bar = FindWindow("Shell_TrayWnd", null);
            return bar == IntPtr.Zero ? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.FromHandle(bar);
        }

        /// Zone de travail de l'écran. Une barre des tâches masquée automatiquement n'y est pas retranchée, alors qu'elle
        /// est affichée quand on clique sur l'icône : lui laisser sa place.
        public static System.Drawing.Rectangle FreeArea(System.Windows.Forms.Screen screen)
        {
            System.Drawing.Rectangle area = screen.WorkingArea, main = screen.Bounds;
            Rect bar;
            if (area != screen.Bounds || !GetWindowRect(FindWindow("Shell_TrayWnd", null), out bar)) return area;
            int width = bar.Right - bar.Left, height = bar.Bottom - bar.Top;
            if (width >= height) return new System.Drawing.Rectangle(area.X, bar.Top < main.Top + main.Height / 2 ? area.Y + height : area.Y, area.Width, area.Height - height);
            return new System.Drawing.Rectangle(bar.Left < main.Left + main.Width / 2 ? area.X + width : area.X, area.Y, area.Width - width, area.Height);
        }

        /// Coins arrondis et barre de titre assortie au thème ; sans effet avant Windows 11.
        public static void Decorate(IntPtr window, bool dark, bool rounded)
        {
            int on = dark ? 1 : 0, corner = 2;
            try
            {
                DwmSetWindowAttribute(window, 20, ref on, 4);
                if (rounded) DwmSetWindowAttribute(window, 33, ref corner, 4);
            }
            catch (DllNotFoundException) { }
        }

        /// Menu du clic droit sombre avec le thème sombre (fonction non documentée, présente depuis Windows 10 1903).
        public static void AllowDarkMenus()
        {
            try { if (Environment.OSVersion.Version.Build >= 18362) SetPreferredAppMode(1); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }
    }

    static class Integration
    {
        /// Réponse de la connexion par le navigateur, adressée à l'appli mobile : l'application la reçoit à sa place.
        public const string Scheme = "moodlemobile";
        /// Nom sous lequel les notifications du pont apparaissent (system.py).
        const string NotifierKey = @"Software\Classes\AppUserModelId\MoodleBridge";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "MoodleBridge";
        const string SchemeKey = @"Software\Classes\" + Scheme;

        public static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }

        static string Shortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.Create), "Moodle Bridge.lnk"); }
        }

        /// Raccourci du menu Démarrer et nom des notifications.
        public static void Register()
        {
            ShellLink.Create(Shortcut, Exe, "Tes cours Moodle, à jour tout seuls");
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(NotifierKey))
            {
                key.SetValue("DisplayName", "Moodle Bridge");
                key.SetValue("IconUri", Runtime.NotificationIcon());
            }
        }

        public static void Unregister()
        {
            LaunchAtLogin = false;
            ReleaseProtocol();
            try { File.Delete(Shortcut); } catch (IOException) { }
            Registry.CurrentUser.DeleteSubKeyTree(NotifierKey, false);
        }

        public static bool LaunchAtLogin
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    var value = key == null ? null : key.GetValue(RunName) as string;
                    return value != null && value.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(RunName, "\"" + Exe + "\" --background");
                    else key.DeleteValue(RunName, false);
                }
            }
        }

        // moodlemobile:// n'est prise que le temps d'une connexion : l'appli Moodle officielle, si elle est
        // installée, retrouve ensuite son adresse

        public static void TakeProtocol()
        {
            if (Prefs.Get("protocol") == null)
            {
                string previous = null;
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SchemeKey + @"\shell\open\command"))
                    if (key != null) previous = key.GetValue(null) as string;
                Prefs.Set("protocol", previous ?? "");
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SchemeKey))
            {
                key.SetValue(null, "URL:Moodle Bridge");
                key.SetValue("URL Protocol", "");
                using (RegistryKey command = key.CreateSubKey(@"shell\open\command"))
                    command.SetValue(null, "\"" + Exe + "\" \"%1\"");
            }
        }

        public static void ReleaseProtocol()
        {
            var previous = Prefs.Get("protocol") as string;
            if (previous == null) return;
            if (previous == "") Registry.CurrentUser.DeleteSubKeyTree(SchemeKey, false);
            else
                using (RegistryKey command = Registry.CurrentUser.CreateSubKey(SchemeKey + @"\shell\open\command"))
                    command.SetValue(null, previous);
            Prefs.Set("protocol", null);
        }
    }

    /// Raccourci .lnk, par l'interface de l'Explorateur.
    static class ShellLink
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class Link { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath(IntPtr file, int max, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription(IntPtr name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory(IntPtr dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments(IntPtr args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation(IntPtr path, int max, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void Create(string path, string target, string description)
        {
            var link = (IShellLinkW)new Link();
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target));
            link.SetDescription(description);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
        }
    }

    /// Choix d'un dossier, dans la fenêtre habituelle de l'Explorateur (celle de .NET Framework est un arbre à l'ancienne).
    static class FolderDialog
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class Dialog { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid id, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        /// null si l'utilisateur annule.
        public static string Pick(IntPtr owner, string title)
        {
            var dialog = (IFileDialog)new Dialog();
            dialog.SetOptions(0x20 | 0x40);  // dossiers, du système de fichiers
            dialog.SetTitle(title);
            if (dialog.Show(owner) != 0) return null;
            IShellItem item;
            string path;
            dialog.GetResult(out item);
            item.GetDisplayName(0x80058000, out path);
            return path;
        }
    }

    /// Messages d'un second lancement à l'application ouverte, réservés à l'utilisateur de la session.
    static class Channel
    {
        static string Name { get { return "MoodleBridge-" + WindowsIdentity.GetCurrent().User.Value; } }

        public static void Listen(Action<string> receive)
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        var security = new PipeSecurity();
                        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl,
                                                                  AccessControlType.Allow));
                        using (var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                                                                    PipeOptions.None, 0, 0, security))
                        {
                            pipe.WaitForConnection();
                            using (var reader = new StreamReader(pipe, Encoding.UTF8))
                            {
                                string line = reader.ReadLine();
                                if (!string.IsNullOrEmpty(line)) receive(line);
                            }
                        }
                    }
                    catch (IOException) { Thread.Sleep(500); }
                    catch (UnauthorizedAccessException) { Thread.Sleep(5000); }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        public static bool Send(string message)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out))
                {
                    pipe.Connect(3000);
                    byte[] data = Encoding.UTF8.GetBytes(message + "\n");
                    pipe.Write(data, 0, data.Length);
                    pipe.Flush();
                }
                return true;
            }
            catch (TimeoutException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    sealed class Python
    {
        public string Path, Version;
    }

    sealed class Result
    {
        public int Status = -1;
        public string Output = "";
        public List<string> Log = new List<string>();
    }

    static class Runtime
    {
        /// Données de l'application et du pont : le dossier que le pont appelle data_root (system.py).
        public static readonly string Data = System.IO.Path.Combine(
            Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "moodle-bridge");

        public static readonly string InstallDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Moodle Bridge");

        static readonly object copying = new object();

        public static void Log(string line)
        {
            try
            {
                string path = System.IO.Path.Combine(Data, "logs", "app.log");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                if (File.Exists(path) && new FileInfo(path).Length > 500000) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + "\r\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- Application téléchargée (pont embarqué) ou compilée sur place (pont du dépôt)

        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        static string ResourceText(string name)
        {
            using (Stream stream = Resource(name))
            {
                if (stream == null) return null;
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd().Trim();
            }
        }

        static bool Bundled { get { return ResourceText("bridge-version") != null; } }

        static bool InPlace
        {
            get { return string.Equals(System.IO.Path.GetDirectoryName(Integration.Exe), InstallDir, StringComparison.OrdinalIgnoreCase); }
        }

        /// Vrai pour une application téléchargée lancée hors de son emplacement : première installation ou mise à jour.
        public static bool IsUpgrade() { return Bundled && !InPlace; }

        /// L'application téléchargée se range d'elle-même, crée son raccourci, puis continue depuis là.
        public static bool InstallSelf(string[] args)
        {
            if (!IsUpgrade()) return false;
            string target = System.IO.Path.Combine(InstallDir, "MoodleBridge.exe");
            try
            {
                Directory.CreateDirectory(InstallDir);
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Copy(Integration.Exe, target, true); break; }
                    catch (IOException) { if (attempt == 10) throw; Thread.Sleep(300); }  // l'ancienne version se ferme
                }
                // Marque « téléchargé d'Internet » : l'utilisateur vient d'accepter de lancer ce même fichier
                Native_DeleteFile(target + ":Zone.Identifier");
                using (Process register = Process.Start(target, "--register")) register.WaitForExit(10000);
                // Cette instance tient encore le verrou d'instance unique : la nouvelle attend sa fin
                using (Process.Start(target, "--after " + Process.GetCurrentProcess().Id)) return true;
            }
            catch (Exception e)
            {
                Log("installation de l'application : " + e.Message);
                return false;  // elle marche aussi depuis son emplacement actuel
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "DeleteFileW")]
        static extern bool Native_DeleteFile(string path);

        /// Image des notifications : elles demandent un fichier.
        public static string NotificationIcon()
        {
            string path = System.IO.Path.Combine(Data, "icon.png");
            Directory.CreateDirectory(Data);
            using (var bitmap = AppIcon.Render(96)) bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return path;
        }

        /// Script du pont : celui du dépôt (application compilée sur place), ou la copie à jour de celui embarqué.
        public static string Script()
        {
            string repo = ResourceText("repo");
            if (repo != null)
            {
                string script = System.IO.Path.Combine(repo, "scripts", "moodle_bridge.py");
                if (File.Exists(script)) return script;
                throw new SetupError("Le dépôt de Moodle Bridge n'est plus dans " + repo + " : remets-le en place, ou relance "
                                     + "« menubar install » depuis son nouveau dossier.");
            }
            if (!Bundled) throw new SetupError("Le pont est absent de cette application : retélécharge-la depuis la page des versions.");
            Unpack();
            return System.IO.Path.Combine(Data, "bridge", "scripts", "moodle_bridge.py");
        }

        /// Recopie le pont embarqué quand sa version change : copie à côté, puis échange des deux dossiers.
        static void Unpack()
        {
            lock (copying)
            {
                string target = System.IO.Path.Combine(Data, "bridge"), fresh = target + ".new", old = target + ".old";
                string stamp = System.IO.Path.Combine(target, "bridge-version"), version = ResourceText("bridge-version");
                if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == version) return;
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                if (Directory.Exists(old)) Directory.Delete(old, true);
                using (var archive = new ZipArchive(Resource("bridge.zip"))) archive.ExtractToDirectory(fresh);
                if (Directory.Exists(target)) Directory.Move(target, old);
                Directory.Move(fresh, target);
                if (Directory.Exists(old)) Directory.Delete(old, true);
            }
        }

        /// Au lancement : un pont déjà recopié suit la version de l'application.
        public static void RefreshInstalledBridge()
        {
            if (!Bundled || !Directory.Exists(System.IO.Path.Combine(Data, "bridge"))) return;
            try { Unpack(); }
            catch (IOException e) { Log("mise à jour du pont : " + e.Message); }  // un passage en cours : au prochain lancement
            catch (UnauthorizedAccessException e) { Log("mise à jour du pont : " + e.Message); }
        }

        // ---- Python

        /// Python 3.9 ou plus récent, le plus récent d'abord. Celui du Microsoft Store est écarté : Windows redirige ce
        /// qu'il écrit dans AppData vers un dossier privé, où l'application ne verrait pas l'état du pont.
        public static Python FindPython()
        {
            foreach (string path in Candidates().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0 || !File.Exists(path)) continue;
                Result result = Execute(new[] { path, "-I", "-c", "import sys; print('%d.%d.%d' % sys.version_info[:3])" }, null, null);
                Version version;
                if (result.Status == 0 && Version.TryParse(result.Output.Trim(), out version) && version >= new Version(3, 9) && version.Major == 3)
                    return new Python { Path = path, Version = result.Output.Trim() };
            }
            return null;
        }

        static IEnumerable<string> Candidates()
        {
            var found = new List<KeyValuePair<Version, string>>();
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey core = root.OpenSubKey(@"Software\Python\PythonCore"))
                    {
                        if (core == null) continue;
                        foreach (string tag in core.GetSubKeyNames())
                            using (RegistryKey install = core.OpenSubKey(tag + @"\InstallPath"))
                            {
                                Version version;
                                if (install == null || !Version.TryParse(tag.Split('-')[0], out version)) continue;
                                var dir = install.GetValue(null) as string;
                                var exe = install.GetValue("ExecutablePath") as string ?? (dir == null ? null : System.IO.Path.Combine(dir, "python.exe"));
                                if (exe != null) found.Add(new KeyValuePair<Version, string>(version, exe));
                            }
                    }
            foreach (var pair in found.OrderByDescending(p => p.Key)) yield return pair.Value;
            // PATH de l'application, puis celui du registre : il connaît ce qui a été installé depuis son lancement
            string known = string.Join(";", Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User),
                                       Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine));
            foreach (string dir in known.Split(';'))
            {
                string path = null;
                try { path = System.IO.Path.Combine(dir.Trim().Trim('"'), "python.exe"); }
                catch (ArgumentException) { }
                if (path != null) yield return path;
            }
        }

        // ---- Commandes

        /// Arguments réunis selon les règles de Windows (CommandLineToArgvW).
        public static string Join(IEnumerable<string> args) { return string.Join(" ", args.Select(Quote)); }

        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', '^', '(', ')' }) < 0) return arg;
            var text = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                text.Append('\\', c == '"' ? 2 * slashes + 1 : slashes).Append(c);
                slashes = 0;
            }
            return text.Append('\\', 2 * slashes).Append('"').ToString();
        }

        static ProcessStartInfo Hidden(IList<string> argv)
        {
            return new ProcessStartInfo(argv[0], Join(argv.Skip(1))) { UseShellExecute = false, CreateNoWindow = true };
        }

        /// Lance une commande sans attendre sa fin.
        public static bool Launch(IList<string> argv)
        {
            if (argv.Count == 0) return false;
            try { using (Process.Start(Hidden(argv))) return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        /// Lance une commande, lui passe `input` sur l'entrée standard et transmet sa sortie d'erreur ligne à ligne.
        public static Result Execute(IList<string> argv, string input, Action<string> onLine)
        {
            var result = new Result();
            if (argv.Count == 0) return result;
            ProcessStartInfo info = Hidden(argv);
            info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
            info.StandardOutputEncoding = info.StandardErrorEncoding = new UTF8Encoding(false);
            try
            {
                using (var process = new Process { StartInfo = info })
                {
                    process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) return;
                        lock (result.Log)
                        {
                            result.Log.Add(e.Data);
                            if (result.Log.Count > 400) result.Log.RemoveAt(0);
                        }
                        if (onLine != null) onLine(e.Data);
                    };
                    process.Start();
                    process.BeginErrorReadLine();
                    try
                    {
                        if (input != null)
                        {
                            byte[] data = new UTF8Encoding(false).GetBytes(input);
                            process.StandardInput.BaseStream.Write(data, 0, data.Length);
                        }
                        process.StandardInput.Close();
                    }
                    catch (IOException) { }  // un pont qui s'arrête avant de lire sa demande : son message dira pourquoi
                    result.Output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    result.Status = process.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception e) { result.Log.Add(e.Message); }
            return result;
        }

        /// Commande interactive dans une console, qui attend une touche avant de se fermer ; `closed` est alors appelé.
        public static void Terminal(string title, IList<string> command, IList<string> then, string note, Action closed)
        {
            var line = new StringBuilder("title Moodle Bridge & echo Moodle Bridge - ").Append(Echo(title)).Append(" & echo. & ").Append(Join(command));
            if (then != null) line.Append(" && ").Append(Join(then));
            line.Append(" & echo.");
            if (note != null) line.Append(" & echo ").Append(Echo(note));
            line.Append(" & pause");
            // Avec /s, cmd ne retire que la première et la dernière paire de guillemets
            Process console = Process.Start(new ProcessStartInfo("cmd.exe", "/d /s /c \"" + line + "\"") { UseShellExecute = true });
            if (console == null) return;
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            console.Exited += delegate
            {
                console.Dispose();
                if (closed != null) dispatcher.BeginInvoke(closed);
            };
            console.EnableRaisingEvents = true;
        }

        static string Echo(string text)
        {
            var safe = new StringBuilder();
            foreach (char c in text) safe.Append("&|<>^%\"".IndexOf(c) >= 0 ? ' ' : c);
            return safe.ToString();
        }

        public static bool Open(string target)
        {
            if (string.IsNullOrEmpty(target)) return false;
            try { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
            catch (FileNotFoundException) { return false; }
        }

        /// Adresse web seulement : les liens viennent de Moodle, jamais de programme ni de fichier à lancer.
        public static void OpenUrl(string url)
        {
            Uri uri;
            if (Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http")) Open(uri.AbsoluteUri);
        }
    }
}
