// Moodle Bridge — rendu de démonstration : les écrans de l'application avec des données fictives, sans rien afficher ni
// toucher à l'état du pont. Compilé seulement par render.py, qui écrit ces données.
//
// Usage : MoodleBridge.exe --render <dossier des images> clair|sombre

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoodleBridge
{
    static class Demo
    {
        static string folder, suffix;

        public static int Run(string[] args)
        {
            folder = args[1];
            suffix = "-" + args[2] + ".png";
            new Application();
            Theme.Forced = args[2] == "sombre";
            Theme.Load();
            string data = Path.Combine(Runtime.Data, "Cache", "demo");
            var bridge = new Bridge(false) { };
            bridge.KeepAi("demo", Node.Read(Path.Combine(data, "ai.json")));
            var panel = new PanelView(bridge);
            foreach (string tab in new[] { "essentials", "files", "upcoming", "news", "notes", "runs", "ai" })
            {
                panel.Select(tab);
                Save(panel, "panneau-" + tab, true);
            }
            bridge.KeepAi("demo", Node.Read(Path.Combine(data, "ai-local.json")));
            panel.Build();
            Save(panel, "panneau-ai-locale", true);
            Save(new PanelView(new Bridge(false) { Snaps = new List<Snap>() }).With(p => p.Build()), "panneau-vide", true);
            Tray();
            Setup(Node.Read(Path.Combine(data, "setup.json")), Node.Read(Path.Combine(data, "ai-bare.json")));
            return 0;
        }

        static void Setup(Node data, Node bare)
        {
            var model = new SetupModel(null) { Checked = true, Python = new Python { Version = "3.13.5", Path = @"C:\Python313\python.exe" }, Probe = data["probe"] };
            model.EnvPath = data["probe"]["default_env"].Str;
            model.Choose(model.Engines[0]);
            model.Step = Step.Ai;
            model.Choose(model.Engines.First(e => e["id"].Str == "ollama"));
            Save(new SetupView(model) { Height = double.NaN }, "installation-3-locale", false);  // page entière, sans défilement
            Node probe = model.Probe;
            model.Probe = bare;
            model.Choose(model.Engines.Last());
            Save(new SetupView(model) { Height = double.NaN }, "installation-3-sans-ia", false);
            model.Probe = probe;
            model.Choose(model.Engines[0]);
            model.Step = Step.Site;
            foreach (string typed in new[] { "", "rennes", "introuvable" })
            {
                model.SiteInput = typed;
                Save(new SetupView(model), "installation-1-recherche" + (typed == "" ? "" : "-" + typed), false);
            }
            model.SiteInput = model.SiteCheckedFor = "moodle.exemple.fr";
            model.Site = data["site"];
            model.Launch = data["launch"];
            model.Courses = data["courses"].List;
            model.Excluded.Add(4);
            model.Installed = data["installed"];
            foreach (Step step in Enum.GetValues(typeof(Step)))
            {
                model.Step = step;
                Save(new SetupView(model), "installation-" + (int)step + "-" + step.ToString().ToLowerInvariant(), false);
            }
            model.Environments = data["environments"].List;
            model.Step = Step.Welcome;
            Save(new SetupView(model), "installation-0-existant", false);
            model.Step = Step.Folders;
            string existing = model.FolderChoices[0][0];
            model.PickFolder(existing);
            Save(new SetupView(model) { Height = double.NaN }, "installation-2-existant", false);
            model.OtherFolder = Path.Combine(existing, "Cours");
            model.PickFolder(model.OtherFolder);
            Save(new SetupView(model) { Height = double.NaN }, "installation-2-dedans", false);
            model.Environments = new List<Node>();
            model.Step = Step.Login;
            model.ConnectedAs = "Camille Exemple";
            Save(new SetupView(model), "installation-4-connecte", false);
            model.ConnectedAs = null;
            model.Method = "password";
            model.Error = "Identifiant ou mot de passe refusé par Moodle.";
            Save(new SetupView(model), "installation-4-erreur", false);
            model.Error = null;
            model.Step = Step.Welcome;
            model.Python = null;
            model.Probe = null;
            Save(new SetupView(model), "installation-0-sans-python", false);
        }

        /// Les états de l'icône, à la taille réelle puis agrandis.
        static void Tray()
        {
            bool dark = Theme.Dark;
            var states = new[]
            {
                new TrayState(), new TrayState { Badge = Badge.Running }, new TrayState { Badge = Badge.Late }, new TrayState { Badge = Badge.Failing },
                new TrayState { Badge = Badge.New, Count = 3 }, new TrayState { Badge = Badge.New, Count = 12 }, new TrayState { Badge = Badge.Mystery, Count = 1 },
            };
            int[] sizes = { 16, 20, 24, 32, 64 };
            using (var sheet = new System.Drawing.Bitmap(80 * states.Length, 230))
            using (var g = System.Drawing.Graphics.FromImage(sheet))
            {
                g.Clear(dark ? System.Drawing.Color.FromArgb(32, 32, 32) : System.Drawing.Color.FromArgb(238, 238, 238));
                for (int i = 0; i < states.Length; i++)
                {
                    int y = 10;
                    foreach (int size in sizes)
                        using (var bitmap = TrayIcon.Render(states[i], size, dark)) { g.DrawImageUnscaled(bitmap, 80 * i + 8, y); y += size + 12; }
                }
                sheet.Save(Path.Combine(folder, "icone" + suffix));
            }
            AppIcon.Render(256).Save(Path.Combine(folder, "application.png"));
        }

        static void Save(FrameworkElement view, string name, bool rounded)
        {
            const double scale = 2;
            var host = new Border { Child = view };
            TextElement.SetFontFamily(host, Ui.Font);
            host.UseLayoutRounding = true;
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            Size size = host.DesiredSize;
            if (rounded) host.Clip = new RectangleGeometry(new Rect(size), 8, 8);
            // Un premier passage charge les gabarits des contrôles ; les liaisons se règlent avant le rendu
            host.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ContextIdle);
            var image = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (FileStream stream = File.Create(Path.Combine(folder, name + suffix))) encoder.Save(stream);
            host.Child = null;
        }
    }
}
