// Moodle Bridge — application de la zone de notification de Windows (à côté de l'horloge, derrière la petite flèche).
//
// Même rôle que l'application de barre des menus de macOS (menubar/) : elle lit l'état que le pont réécrit à chaque
// appel dans %LOCALAPPDATA%\moodle-bridge\Cache\<slug>\status.json et ne contacte jamais Moodle. « Synchroniser »
// relance la tâche du Planificateur de tâches.
//
// App.cs : lancement, instance unique, icône. Bridge.cs : état et actions. Panel.cs : panneau. Setup.cs : fenêtre
// d'installation et de reconnexion. System.cs : ce qui touche à Windows. Ui.cs et Styles.xaml : thème et composants.
//
// Compilation : moodle_bridge.py menubar install (scripts/mb/tray.py), avec le compilateur C# livré avec Windows.
// Il s'arrête à C# 5 : pas de $"…", de ?. ni de membres => ici.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace MoodleBridge
{
    static class Program
    {
        const string Instance = "Local\\MoodleBridge.App";

        [STAThread]
        static int Main(string[] args)
        {
            string command = args.Length > 0 ? args[0] : "";
            // Commandes d'installation, sans interface (tray.py)
            if (command == "--write-icon") { AppIcon.Write(args[1]); return 0; }
            if (command == "--register") { Integration.Register(); return 0; }
            if (command == "--unregister") { Integration.Unregister(); return 0; }
#if DEMO
            if (command == "--render") return Demo.Run(args);
#endif
            if (command == "--quit")
            {
                Mutex running;
                if (Mutex.TryOpenExisting(Instance, out running)) { running.Dispose(); Channel.Send("quit"); }
                return 0;
            }

            if (command == "--after")
            {
                try { using (Process previous = Process.GetProcessById(int.Parse(args[1]))) previous.WaitForExit(10000); }
                catch (ArgumentException) { }  // déjà fermée
            }

            bool first;
            using (var mutex = new Mutex(true, Instance, out first))
            {
                if (first && Runtime.InstallSelf(args)) return 0;
                if (!first)
                {
                    // Réponse de la connexion par le navigateur, ou second lancement : à l'application déjà ouverte
                    bool login = command.StartsWith(Integration.Scheme + ":", StringComparison.OrdinalIgnoreCase);
                    if (!login && Runtime.IsUpgrade())
                    {
                        Channel.Send("quit");
                        if (!TryOwn(mutex)) return 1;
                        if (Runtime.InstallSelf(args)) return 0;
                    }
                    else
                    {
                        Channel.Send(login ? command : "show");
                        return 0;
                    }
                }
                new TrayApp().Run(command == "--background");
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static bool TryOwn(Mutex mutex)
        {
            try { return mutex.WaitOne(8000); }
            catch (AbandonedMutexException) { return true; }
        }
    }

    sealed class TrayApp
    {
        readonly Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();
        Bridge bridge;
        PanelWindow panel;
        string drawn;

        public void Run(bool background)
        {
            app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                Runtime.Log("erreur de l'application : " + e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => Runtime.Log("arrêt de l'application : " + e.ExceptionObject);
            Theme.Load();
            Native.AllowDarkMenus();
            Integration.ReleaseProtocol();  // une connexion interrompue ne doit pas garder l'adresse moodlemobile://
            bridge = new Bridge(true);
            panel = new PanelWindow(bridge);
            SetupWindow.Bridge = bridge;
            SetupWindow.Quit = Quit;
            bridge.Changed += Draw;

            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) panel.Toggle(true);
            };
            icon.ContextMenu = Menu();
            Draw();
            icon.Visible = true;

            Channel.Listen(message => app.Dispatcher.BeginInvoke(new Action(() => Receive(message))));
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += ThemeChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
            System.Threading.Tasks.Task.Run(() => Runtime.RefreshInstalledBridge());

            // Une fois la boucle de messages lancée : avant elle, les étapes en arrière-plan ne reviendraient pas sur ce fil
            if (!Bridge.HasInstallations() && !background) app.Dispatcher.BeginInvoke(new Action(SetupWindow.Open));
            app.Run();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= ThemeChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            icon.Visible = false;
            icon.Dispose();
        }

        void Quit()
        {
            Integration.ReleaseProtocol();
            app.Shutdown();
        }

        void ThemeChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                drawn = null;
                if (Theme.Refresh()) { panel.Render(); SetupWindow.RenderAgain(); }
                Draw();
            }));
        }

        void DisplayChanged(object sender, EventArgs e)
        {
            app.Dispatcher.BeginInvoke(new Action(() => { drawn = null; Draw(); }));
        }

        void Receive(string message)
        {
            if (message == "quit") Quit();
            else if (message.StartsWith(Integration.Scheme + ":", StringComparison.OrdinalIgnoreCase)) SetupWindow.Receive(message);
            else if (Bridge.HasInstallations()) panel.Toggle(false);
            else SetupWindow.Open();
        }

        Forms.ContextMenu Menu()
        {
            var sync = new Forms.MenuItem("Synchroniser maintenant", (s, e) => { if (bridge.Current != null) bridge.SyncNow(bridge.Current); });
            var login = new Forms.MenuItem("Ouvrir à l'ouverture de session", (s, e) => bridge.SetLaunchAtLogin(!Integration.LaunchAtLogin));
            var menu = new Forms.ContextMenu(new[]
            {
                new Forms.MenuItem("Ouvrir Moodle Bridge", (s, e) => panel.Toggle(false)) { DefaultItem = true },
                sync,
                new Forms.MenuItem("-"),
                new Forms.MenuItem("Ajouter un Moodle…", (s, e) => SetupWindow.Open()),
                login,
                new Forms.MenuItem("-"),
                new Forms.MenuItem("Quitter", (s, e) => Quit()),
            });
            menu.Popup += delegate
            {
                login.Checked = Integration.LaunchAtLogin;
                sync.Enabled = bridge.Current != null && !bridge.IsBusy(bridge.Current);
            };
            return menu;
        }

        /// Icône et infobulle : redessinées seulement quand elles changent.
        void Draw()
        {
            TrayState state = bridge.Tray();
            string key = state.Badge + "|" + state.Count + "|" + state.Text + "|" + Theme.TaskbarDark;
            if (key == drawn) return;
            drawn = key;
            Icon previous = icon.Icon;
            icon.Icon = TrayIcon.Draw(state, Native.SmallIconSize(), Theme.TaskbarDark);
            icon.Text = state.Text.Length > 63 ? state.Text.Substring(0, 62) + "…" : state.Text;  // limite de Windows
            if (previous != null) { Native.DestroyIcon(previous.Handle); previous.Dispose(); }
        }
    }

    enum Badge { None, Running, Late, Failing, New, Mystery }

    struct TrayState
    {
        public Badge Badge;
        public int Count;
        public string Text;
    }

    /// Icône de la zone de notification : la toque, avec une pastille d'état ou le nombre de nouveautés.
    static class TrayIcon
    {
        static readonly Dictionary<Badge, Color> Colors = new Dictionary<Badge, Color>
        {
            { Badge.Running, Color.FromArgb(0, 120, 212) }, { Badge.Late, Color.FromArgb(247, 140, 20) },
            { Badge.Failing, Color.FromArgb(220, 50, 47) }, { Badge.New, Color.FromArgb(0, 120, 212) },
            { Badge.Mystery, Color.FromArgb(214, 51, 132) },
        };

        public static Icon Draw(TrayState state, int size, bool dark)
        {
            using (var bitmap = Render(state, size, dark)) return Icon.FromHandle(bitmap.GetHicon());
        }

        public static Bitmap Render(TrayState state, int size, bool dark)
        {
            var bitmap = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                bool digits = state.Count > 0;
                // Sous un nombre, la toque remonte : son bord droit reste entier au-dessus de la pastille
                Cap.Fill(g, new RectangleF(0, 0, size, digits ? size * 0.74f : size), dark ? Color.White : Color.FromArgb(26, 26, 26));
                if (state.Badge == Badge.None) return bitmap;
                float d = size * (digits ? 0.66f : 0.46f), ring = Math.Max(1f, size / 16f);
                var spot = new RectangleF(size - d, size - d, d, d);
                // Un anneau transparent détache la pastille de la toque, quel que soit le fond de la barre des tâches
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var clear = new SolidBrush(Color.Transparent))
                    g.FillEllipse(clear, spot.X - ring, spot.Y - ring, d + 2 * ring, d + 2 * ring);
                g.CompositingMode = CompositingMode.SourceOver;
                using (var brush = new SolidBrush(Colors[state.Badge])) g.FillEllipse(brush, spot);
                if (!digits) return bitmap;
                string text = state.Count > 9 ? "+" : state.Count.ToString();
                using (var path = new GraphicsPath())
                using (var family = new FontFamily("Segoe UI"))
                {
                    path.AddString(text, family, (int)System.Drawing.FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
                    Cap.Fit(g, path, RectangleF.Inflate(spot, -d * 0.24f, -d * 0.19f), Color.White);
                }
            }
            return bitmap;
        }
    }

    /// La toque : le même symbole des polices d'icônes de Windows 11 (Segoe Fluent Icons) et 10 (Segoe MDL2 Assets).
    static class Cap
    {
        public const string Glyph = "\uE7BE";

        public static void Fill(Graphics g, RectangleF box, Color color)
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                FontFamily family;
                try { family = new FontFamily(name); }
                catch (ArgumentException) { continue; }
                using (family)
                using (var path = new GraphicsPath())
                {
                    path.AddString(Glyph, family, 0, 100, PointF.Empty, StringFormat.GenericTypographic);
                    Fit(g, path, box, color);
                    return;
                }
            }
        }

        public static void Fit(Graphics g, GraphicsPath path, RectangleF box, Color color)
        {
            RectangleF bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            float scale = Math.Min(box.Width / bounds.Width, box.Height / bounds.Height);
            using (var matrix = new Matrix())
            {
                matrix.Translate(box.X + (box.Width - bounds.Width * scale) / 2, box.Y + (box.Height - bounds.Height * scale) / 2);
                matrix.Scale(scale, scale);
                matrix.Translate(-bounds.X, -bounds.Y);
                path.Transform(matrix);
            }
            using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        }
    }

    /// Icône de l'application (fichier .ico) : la toque blanche sur le dégradé bleu-violet de la version macOS.
    static class AppIcon
    {
        public static Bitmap Render(int size)
        {
            var bitmap = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var shape = new GraphicsPath())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float inset = size * 0.03f, side = size - 2 * inset, r = side * 0.44f;
                shape.AddArc(inset, inset, r, r, 180, 90);
                shape.AddArc(inset + side - r, inset, r, r, 270, 90);
                shape.AddArc(inset + side - r, inset + side - r, r, r, 0, 90);
                shape.AddArc(inset, inset + side - r, r, r, 90, 90);
                shape.CloseFigure();
                using (var fill = new LinearGradientBrush(new RectangleF(0, 0, size, size), Color.FromArgb(69, 125, 245),
                                                          Color.FromArgb(110, 77, 219), 45f)) g.FillPath(fill, shape);
                float margin = size * 0.19f;
                Cap.Fill(g, new RectangleF(margin, margin, size - 2 * margin, size - 2 * margin), Color.White);
            }
            return bitmap;
        }

        public static void Write(string path)
        {
            var images = new List<byte[]>();
            int[] sizes = { 16, 20, 24, 32, 48, 64, 256 };
            foreach (int size in sizes)
                using (Bitmap bitmap = Render(size))
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    images.Add(stream.ToArray());
                }
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte side = (byte)(sizes[i] == 256 ? 0 : sizes[i]);
                    writer.Write(side); writer.Write(side); writer.Write((short)0);
                    writer.Write((short)1); writer.Write((short)32);
                    writer.Write(images[i].Length); writer.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] image in images) writer.Write(image);
            }
        }
    }
}
