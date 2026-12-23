// Moodle Bridge — panneau ouvert depuis l'icône : état du pont, onglets, actions.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MoodleBridge
{
    /// Fenêtre sans bord posée contre la barre des tâches ; elle se ferme dès qu'on clique ailleurs.
    sealed class PanelWindow : Window
    {
        readonly Bridge bridge;
        readonly PanelView view;
        DateTime hidden = DateTime.MinValue;
        Forms.Screen screen;
        bool placing;

        public PanelWindow(Bridge bridge)
        {
            this.bridge = bridge;
            Title = "Moodle Bridge";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = Ui.Font;
            UseLayoutRounding = true;
            SetResourceReference(BackgroundProperty, "Bg");
            view = new PanelView(bridge) { Close = Hide };
            Content = view;

            bridge.Changed += delegate { if (IsVisible) view.Refresh(); };
            SizeChanged += delegate { if (IsVisible) Place(); };
            Deactivated += delegate { Dismiss(); };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && !view.MenuOpen) { Dismiss(); e.Handled = true; } };
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = true; Dismiss(); };  // Alt+F4
        }

        /// Clic sur l'icône : ouvre ou referme. Le clic a déjà retiré l'activation au panneau, donc l'a déjà caché.
        public void Toggle(bool fromIcon)
        {
            if (IsVisible) { Dismiss(); return; }
            if (fromIcon && DateTime.UtcNow - hidden < TimeSpan.FromMilliseconds(250)) return;
            screen = Native.TrayScreen();
            view.Opened();
            Place();
            Show();
            Render();
            Place();
            Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        }

        void Dismiss()
        {
            if (!IsVisible) return;
            Hide();
            hidden = DateTime.UtcNow;
            bridge.PanelClosed();
        }

        public void Render()
        {
            Native.Decorate(new WindowInteropHelper(this).EnsureHandle(), Theme.Dark, true);
            view.Build();
        }

        /// Contre la barre des tâches, du côté de l'horloge, à l'échelle de l'écran visé.
        void Place()
        {
            if (placing || screen == null) return;
            placing = true;
            IntPtr handle = new WindowInteropHelper(this).EnsureHandle();
            System.Drawing.Rectangle area = Native.FreeArea(screen), whole = screen.Bounds;
            const uint flags = Native.NoSize | Native.NoZOrder | Native.NoActivate;
            Native.SetWindowPos(handle, IntPtr.Zero, area.Right - 200, area.Bottom - 200, 0, 0, flags);  // prend l'échelle de cet écran
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            view.Fit(area.Height / dpi.DpiScaleY - 24);
            UpdateLayout();
            int gap = (int)Math.Round(12 * dpi.DpiScaleX);
            int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            int x = area.Left > whole.Left ? area.Left + gap : area.Right - width - gap;
            int y = area.Top > whole.Top ? area.Top + gap : area.Bottom - height - gap;
            Native.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, flags);
            placing = false;
        }
    }

    sealed class PanelView : Border
    {
        sealed class Tab
        {
            public string Id, Title, Glyph, Badge;
            /// Compacité à partir de laquelle l'onglet, s'il n'est pas ouvert, n'affiche plus que son icône : sept titres et leurs compteurs ne
            /// tiennent pas toujours dans la largeur du panneau.
            public int IconLevel;
        }

        static readonly Tab[] Tabs =
        {
            new Tab { Id = "essentials", Title = "Essentiel", Glyph = Glyph.Home, IconLevel = 3, Badge = "Orange" },
            new Tab { Id = "files", Title = "Documents", Glyph = Glyph.Files, IconLevel = 2, Badge = "Blue" },
            new Tab { Id = "upcoming", Title = "À venir", Glyph = Glyph.Calendar, IconLevel = 2 },
            new Tab { Id = "news", Title = "Annonces", Glyph = Glyph.News, IconLevel = 2 },
            new Tab { Id = "notes", Title = "Notes", Glyph = Glyph.Cap, IconLevel = 2, Badge = "Pink" },
            new Tab { Id = "runs", Title = "Passages", Glyph = Glyph.History, IconLevel = 1 },
            new Tab { Id = "ai", Title = "IA", Glyph = Glyph.Spark, IconLevel = 1 },
        };

        static readonly Dictionary<Health, string> HealthColors = new Dictionary<Health, string>
        {
            { Health.Ok, "Green" }, { Health.Running, "Blue" }, { Health.Late, "Orange" }, { Health.Failing, "Red" }, { Health.Unknown, "Gray" },
        };

        const double PanelWidth = 444, Inner = PanelWidth - 28, ScrollHeight = 290;

        public Action Close = delegate { };
        public bool MenuOpen { get; private set; }

        readonly Bridge bridge;
        readonly HashSet<string> expanded = new HashSet<string>();
        readonly HashSet<string> celebrated = new HashSet<string>();
        readonly DispatcherTimer retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        DateTime animating = DateTime.MinValue;
        ScrollViewer scroll;
        double scrollLimit = ScrollHeight;
        string tab;
        string shown;

        public PanelView(Bridge bridge)
        {
            this.bridge = bridge;
            tab = Prefs.Get("tab") as string ?? "essentials";
            Width = PanelWidth;
            Padding = new Thickness(14);
            BorderThickness = new Thickness(Environment.OSVersion.Version.Build < 22000 ? 1 : 0);  // Windows 11 dessine le bord lui-même
            SetResourceReference(BackgroundProperty, "Bg");
            SetResourceReference(BorderBrushProperty, "Border");
            retry.Tick += delegate { Refresh(); };
        }

        public void Opened()
        {
            bridge.PanelOpened();
            if (bridge.ConsumeNewMysteries()) tab = "notes";
            shown = null;
            LoadAi();
        }

        public void Select(string id)
        {
            tab = id;
            Prefs.Set("tab", id);
            LoadAi();
            Build();
        }

        void LoadAi()
        {
            Snap snap = bridge.Current;
            if (tab == "ai" && snap != null && !bridge.AiFresh(snap)) bridge.LoadAi(snap);
        }

        /// Un petit écran réduit la liste, pas le reste du panneau.
        public void Fit(double available)
        {
            if (scroll == null) return;
            Measure(new Size(PanelWidth, double.PositiveInfinity));
            double limit = Math.Max(110, Math.Min(ScrollHeight, available - (DesiredSize.Height - scroll.Height)));
            if (Math.Abs(limit - scrollLimit) < 1) return;
            scrollLimit = scroll.Height = limit;
        }

        /// Reconstruit le panneau, sauf pendant un clic, un menu ouvert ou une animation : il attend alors leur fin.
        public void Refresh()
        {
            if (MenuOpen || Mouse.LeftButton == MouseButtonState.Pressed || DateTime.UtcNow < animating) { retry.Start(); return; }
            Build();
        }

        public void Build()
        {
            retry.Stop();
            Snap snap = bridge.Current;
            if (snap == null) { scroll = null; Child = Empty(); return; }
            if (!Tabs.Any(t => t.Id == tab) || (tab == "ai" && snap.AiArgv.Count == 0)) tab = "essentials";
            string page = snap.Slug + "|" + tab, focus = Ui.FocusName(this);
            double offset = scroll != null && page == shown ? scroll.VerticalOffset : 0;
            shown = page;

            scroll = Ui.Scroll(new Border { Child = Page(snap), Padding = new Thickness(0, 0, 10, 0) });
            scroll.Height = scrollLimit;
            scroll.Margin = new Thickness(0, 0, -10, 0);
            Child = Ui.V(12, Header(snap), bridge.Snaps.Count > 1 ? Picker(snap) : null, Status(snap), TabBar(snap), scroll,
                         bridge.Message == null ? null : Ui.Text(bridge.Message, 11.5, "Fg2", false, true), Ui.Separator(0), Footer(snap));
            if (offset > 0) { UpdateLayout(); scroll.ScrollToVerticalOffset(offset); }
            Ui.RestoreFocus(this, focus);
        }

        UIElement Page(Snap snap)
        {
            switch (tab)
            {
                case "files": return Files(snap);
                case "upcoming": return Upcoming(snap);
                case "news": return News(snap);
                case "notes": return NotesPage(snap);
                case "runs": return Runs(snap);
                case "ai": return AiPage(snap);
                default: return Essentials(snap);
            }
        }

        // ---------------------------------------------------------------- composants

        static string Link(Node row) { return row["url"].Str; }

        static UIElement Placeholder(string text)
        {
            TextBlock block = Ui.Text(text, 12.5, "Fg2", false, true);
            block.TextAlignment = TextAlignment.Center;
            block.Margin = new Thickness(20, 40, 20, 0);
            return block;
        }

        static FrameworkElement Badge(string code) { return Ui.Code(code).With(b => b.Margin = new Thickness(0, 1, 0, 0)); }

        static Button Small(Button button)
        {
            button.FontSize = 12;
            button.Padding = new Thickness(9, 3, 9, 4);
            return button;
        }

        ContextMenu Menu(params MenuItem[] items)
        {
            var menu = new ContextMenu();
            foreach (MenuItem item in items.Where(i => i != null))
            {
                menu.Items.Add(item);
                item.Click += delegate { menu.IsOpen = false; };  // sans le clavier dans le menu (lecteur d'écran), il resterait ouvert
            }
            menu.Opened += delegate { MenuOpen = true; };
            menu.Closed += delegate { MenuOpen = false; };
            return menu.Items.Count == 0 ? null : menu;
        }

        static MenuItem Item(string text, Action click, bool isChecked = false)
        {
            var item = new MenuItem { Header = text, IsChecked = isChecked };
            item.Click += delegate { click(); };
            return item;
        }

        MenuItem MoodleItem(string url) { return url == null ? null : Item("Ouvrir sur Moodle", () => Runtime.OpenUrl(url)); }

        // ---------------------------------------------------------------- en-tête, état, onglets, pied

        UIElement Header(Snap snap)
        {
            string site = snap["sitename"].Str;
            Button sync = Ui.Button("Synchroniser", Glyph.Sync, () => bridge.SyncNow(snap), "Button", "Lancer un passage maintenant, sans attendre le prochain");
            sync.IsEnabled = !bridge.IsBusy(snap);
            sync.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Line(10, new UIElement[] { Ui.Icon(Glyph.Cap, 24, "Accent") },
                           Ui.V(0, Ui.Text("Moodle", 15, "Fg", true), Ui.Text(snap.EnvName + (site == null ? "" : " · " + site), 11.5, "Fg2")), sync);
        }

        UIElement Picker(Snap current)
        {
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180 };
            AutomationProperties.SetName(box, "Environnement");
            foreach (Snap snap in bridge.Snaps) box.Items.Add(snap.EnvName);
            box.SelectedIndex = bridge.Snaps.IndexOf(current);
            var slugs = bridge.Snaps.Select(s => s.Slug).ToList();
            Watch(box, index => { bridge.Selected = slugs[index]; LoadAi(); });
            return box;
        }

        /// Une liste ouverte retient les reconstructions du panneau.
        void Watch(ComboBox box, Action<int> choose)
        {
            box.DropDownOpened += delegate { MenuOpen = true; };
            box.DropDownClosed += delegate { MenuOpen = false; };
            Ui.OnPick(box, index => { choose(index); Refresh(); });
        }

        UIElement Status(Snap snap)
        {
            Health health = bridge.HealthOf(snap);
            Brush color = Theme.Brush(HealthColors[health]);
            double? last = snap["last_sync"].Num;
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center };
            UIElement title = Ui.Line(7, new UIElement[] { dot }, Ui.Text(Bridge.Title(health), 13, "Fg", true),
                last == null || health == Health.Ok ? null
                    : Ui.Text("dernier succès " + Fmt.Ago(last.Value, bridge.Now), 11.5, "Fg2").With(t => t.VerticalAlignment = VerticalAlignment.Center));

            UIElement error = null;
            if (health == Health.Failing)
            {
                string kind = snap["last_error_kind"].Str;
                error = Ui.Box(Ui.V(7, Ui.Text(snap["last_error"].Str, 11.5, "Red", false, true),
                    kind == "token" ? Small(Ui.Button("Renouveler le jeton…", null, () => bridge.RenewToken(snap))) : null,
                    kind == "network" ? Ui.Text("Rien à faire : le pont réessaiera au prochain passage.", 11, "Fg2", false, true) : null),
                    Theme.Tint("Red", 0.09), 6, 8);
            }

            Node counts = snap["counts"];
            var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, -4) };
            Action<string, string, string> chip = (text, glyph, tint) =>
                chips.Children.Add(Ui.Chip(text, glyph, tint).With(c => c.Margin = new Thickness(0, 0, 6, 4)));
            chip(Fmt.Plural(counts["tracked"].Int, "fichier suivi", "fichiers suivis"), Glyph.Files, "Gray");
            if (counts["inbox"].Int > 0) chip(counts["inbox"].Int + " à classer", Glyph.Inbox, "Orange");
            if (counts["zotero_pending"].Int > 0) chip(counts["zotero_pending"].Int + " pour Zotero", Glyph.Books, "Purple");

            Border card = Ui.Box(Ui.V(10, title, Journey(snap, health, color), error, chips), Theme.Brush("Card"), 8, 11);
            card.BorderBrush = Theme.Brush("Border");
            card.BorderThickness = new Thickness(1);
            return card;
        }

        UIElement Journey(Snap snap, Health health, Brush color)
        {
            double now = bridge.Now;
            double? last = snap["last_attempt"].Num, next = snap.NextRun(now), started = snap["started_at"].Num;
            double progress = last != null && next != null && next > last ? (now - last.Value) / (next.Value - last.Value) : 0;
            UIElement track = health == Health.Running
                ? Ui.Busy(double.NaN).With(b => { b.Height = 4; b.Margin = new Thickness(0, 15, 0, 3); })
                : (UIElement)new TrackBar(progress, color);
            var grid = new Grid();
            for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            Action<int, HorizontalAlignment, string, string, string, string> stop = (column, align, title, time, detail, tint) =>
            {
                TextBlock[] lines = { Ui.Text(title, 11, "Fg2"), Ui.Text(time, 13.5, tint, true), detail == null ? null : Ui.Text(detail, 11, "Fg2") };
                foreach (TextBlock line in lines.Where(l => l != null)) line.HorizontalAlignment = align;
                StackPanel stack = Ui.V(0, lines);
                Grid.SetColumn(stack, column);
                grid.Children.Add(stack);
            };
            stop(0, HorizontalAlignment.Left, "Dernier passage", last == null ? "—" : Fmt.Clock(last.Value),
                 last == null ? null : Fmt.Ago(last.Value, now), health == Health.Failing ? "Red" : "Fg");
            if (health == Health.Running)
            {
                string since = snap.IsRunning && started != null ? "depuis " + Math.Max((int)(now - started.Value), 0) + " s" : "démarrage…";
                TextBlock text = Ui.Text(since, 11.5, "Fg2");
                text.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumn(text, 1);
                grid.Children.Add(text);
            }
            stop(2, HorizontalAlignment.Right, "Prochain", next == null ? "manuel" : "vers " + Fmt.Clock(next.Value),
                 next == null ? "pas de tâche planifiée" : Fmt.Until(next.Value, now), "Fg");
            return Ui.V(4, track, grid);
        }

        int Count(Tab item, Snap snap)
        {
            switch (item.Id)
            {
                case "essentials": return bridge.Alerts(snap).Count + snap["new_courses"].List.Count(Bridge.IsWaiting);
                case "files": return bridge.Unread(snap);
                case "upcoming": return Coming(snap["upcoming"]).Count;
                case "news": return bridge.UnreadNews(snap);
                case "notes": return bridge.Mysteries(snap);
                default: return 0;
            }
        }

        /// La plus lisible des barres qui tient : titres, puis Passages et IA en icônes, puis seulement l'Essentiel et l'onglet
        /// ouvert en toutes lettres, puis ce dernier seul.
        UIElement TabBar(Snap snap)
        {
            for (int level = 0; ; level++)
            {
                FrameworkElement bar = TabBar(snap, level);
                bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (level == 3 || bar.DesiredSize.Width <= Inner) { bar.InvalidateMeasure(); return bar; }
            }
        }

        FrameworkElement TabBar(Snap snap, int level)
        {
            var grid = new Grid();
            foreach (Tab item in Tabs.Where(t => t.Id != "ai" || snap.AiArgv.Count > 0))
            {
                string id = item.Id;
                bool selected = id == tab, icon = item.IconLevel <= level && !selected;
                int count = Count(item, snap);
                TextBlock label = icon ? Ui.Icon(item.Glyph, 14, selected ? "Fg" : "Fg2") : Ui.Text(item.Title, 12.5, selected ? "Fg" : "Fg2", selected);
                label.VerticalAlignment = VerticalAlignment.Center;
                Border bubble = null;
                if (count > 0)
                {
                    TextBlock number = Ui.Text(count.ToString(), 10.5, "Fg", true);
                    if (item.Badge != null) number.Foreground = Theme.Brush("Card");
                    bubble = new Border
                    {
                        Child = number, CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center,
                        Background = Theme.Brush(item.Badge ?? "Selected"),
                    };
                }
                Button button = Ui.Button(item.Title, null, () => Select(id), "Flat", icon ? item.Title : null);
                button.Content = Ui.H(4, label, bubble);
                button.Padding = new Thickness(5, 5, 5, 6);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (selected) button.Background = Theme.Brush("Selected");
                AutomationProperties.SetItemStatus(button, (selected ? "sélectionné" : "") + (count > 0 ? " " + count : ""));
                // Chaque onglet garde la largeur de son titre, le reste se partage
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(button, grid.ColumnDefinitions.Count - 2);
                grid.Children.Add(button);
            }
            grid.ColumnDefinitions.RemoveAt(grid.ColumnDefinitions.Count - 1);
            return new Border { Child = grid, Background = Theme.Brush("Hover"), CornerRadius = new CornerRadius(7), Padding = new Thickness(2) };
        }

        UIElement Footer(Snap snap)
        {
            string site = snap["site"].Str;
            bool vault = snap["vault_dir"].Str != null;
            Button index = snap["index_path"].Str == null ? null
                : Ui.Button(vault ? "Coffre" : "Index", vault ? Glyph.Books : Glyph.Text, () => bridge.OpenIndex(snap), "Flat",
                            vault ? "Ouvrir le coffre Obsidian de Moodle (page Accueil)" : "Ouvrir l'index Moodle");
            Button more = null;
            more = Ui.Button(null, Glyph.More, () =>
            {
                bool add = snap["add_new_courses"].Bool;
                ContextMenu menu = Menu(
                    Item("Ajouter automatiquement les nouveaux cours", () => bridge.AddNewCourses(snap, !add), add)
                        .With(i => i.IsEnabled = !bridge.CoursesBusy.Contains(snap.Slug)),
                    Item("Ouvrir à l'ouverture de session", () => bridge.SetLaunchAtLogin(!Integration.LaunchAtLogin), Integration.LaunchAtLogin),
                    Item("Journal du pont", () => bridge.OpenLog(snap)),
                    Item("Ajouter un Moodle…", SetupWindow.Open),
                    Item("Quitter Moodle Bridge", () => SetupWindow.Quit()));
                menu.PlacementTarget = more;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                menu.IsOpen = true;
            }, "Flat", "Réglages et autres actions");
            StackPanel links = Ui.H(4, index, Ui.Button("Dossier", Glyph.Folder, () => bridge.OpenFolder(snap), "Flat", "Ouvrir le dossier des cours"),
                             Ui.Button("Moodle", Glyph.Globe, () => Runtime.OpenUrl(site + "/my/"), "Flat", "Ouvrir Moodle dans le navigateur"));
            return Ui.Line(0, null, links, more).With(p => p.Margin = new Thickness(-7, -4, -7, -6));
        }

        UIElement Empty()
        {
            Button quit = Ui.Button("Quitter", null, () => SetupWindow.Quit());
            Button install = Ui.Button("Installer…", null, SetupWindow.Open, "Primary");
            return Ui.V(10, Ui.Label("Aucun pont Moodle trouvé", Glyph.Cap, 15, "Fg"),
                        Ui.Text("Installe-le : quelques étapes, sans terminal. Une installation faite autrement apparaît ici après le prochain appel du "
                                + "pont (synchronisation ou « status »).", 12.5, "Fg2", false, true),
                        Ui.Line(0, new UIElement[] { quit }, null, install));
        }

        // ---------------------------------------------------------------- Essentiel

        /// Problèmes, notes à découvrir, nouveaux cours, changements annoncés, la semaine, les examens. Les fichiers à classer ou pour Zotero
        /// n'y figurent pas : l'état du pont, juste au-dessus, les affiche déjà.
        UIElement Essentials(Snap snap)
        {
            Node data = snap["essentials"];
            if (!data.Exists) return Placeholder("Résumé indisponible : il apparaîtra après le prochain passage.");
            List<Node> week = Coming(data["week"]), changes = data["changes"].List;
            List<Node> exams = data["exams"].List.Where(e => e["source"].Str == "announcement" || e["at"].Num >= bridge.Now - 3600).ToList();
            List<Alert> alerts = bridge.Alerts(snap);
            List<Node> courses = snap["new_courses"].List;
            int mysteries = bridge.Mysteries(snap);
            Node counts = snap["counts"];
            if (alerts.Count + mysteries + courses.Count + week.Count + exams.Count + changes.Count + counts["inbox"].Int + counts["zotero_pending"].Int == 0)
                return Placeholder("Rien d'important pour l'instant : aucune échéance dans les 7 jours, aucun examen ni changement annoncé.");

            var sections = alerts.Select(Warning).ToList();
            if (mysteries > 0)
            {
                Button open = Ui.Button("Voir les notes à découvrir", null, () => Select("notes"), "Pill");
                open.Content = Ui.Chip(Fmt.Plural(mysteries, "note à découvrir", "notes à découvrir"), Glyph.Gift, "Pink");
                open.Padding = new Thickness(0);
                open.Margin = new Thickness(6, 0, 6, 0);
                sections.Add(open);
            }
            if (courses.Count > 0) sections.Add(Section("Nouveaux cours", Glyph.Books, NewCourses(snap, courses)));
            if (changes.Count > 0) sections.Add(Section("Changements annoncés", Glyph.Warning, changes.Select(c => Essential(c, false))));
            sections.Add(Section("Cette semaine", Glyph.Calendar, week.Count > 0 ? week.Select(d => Deadline(d, d["exam"].Bool))
                : new[] { Ui.Text("Aucune échéance dans les 7 jours.", 12.5, "Fg2").With(t => t.Margin = new Thickness(6, 2, 6, 0)) }));
            if (exams.Count > 0) sections.Add(Section("Examens et évaluations", Glyph.Cap, exams.Select(e => Essential(e, false))));
            return Ui.V(11, sections.ToArray());
        }

        UIElement Essential(Node item, bool exam) { return item["source"].Str == "announcement" ? Announcement(item) : Deadline(item, exam); }

        static UIElement Section(string title, string glyph, IEnumerable<UIElement> rows)
        {
            var label = (FrameworkElement)Ui.Label(title, glyph, 11.5, "Fg2");
            label.Margin = new Thickness(6, 0, 6, 2);
            return Ui.V(1, new UIElement[] { label }.Concat(rows).ToArray());
        }

        /// Cours apparus sur Moodle : ceux qui attendent une réponse, puis ceux de la semaine, suivis d'office ou non.
        IEnumerable<UIElement> NewCourses(Snap snap, List<Node> courses)
        {
            const string all = "nouveaux cours";
            int shown = expanded.Contains(all) || courses.Count <= 4 ? courses.Count : 3;
            foreach (Node course in courses.Take(shown)) yield return CourseRow(snap, course);
            Button more = shown == courses.Count ? null : Ui.Button("Voir les " + (courses.Count - shown) + " autres", null, () => { expanded.Add(all); Build(); }, "Link");
            Button auto = snap["add_new_courses"].Bool ? null
                : Ui.Button("Ajouter automatiquement les nouveaux cours", null, () => bridge.AddNewCourses(snap, true), "Link")
                    .With(b => b.IsEnabled = !bridge.CoursesBusy.Contains(snap.Slug));
            if (more != null || auto != null) yield return Ui.H(16, more, auto).With(p => p.Margin = new Thickness(6, 3, 6, 0));
        }

        UIElement CourseRow(Snap snap, Node course)
        {
            string name = course["name"].Str ?? "", folder = course["folder"].Str;
            bool followed = folder != null, waiting = Bridge.IsWaiting(course);
            Func<string, Action, Button> action = (text, click) => Ui.Button(text, null, click, "Link").With(b =>
            {
                b.IsEnabled = !bridge.CoursesBusy.Contains(snap.Slug);
                AutomationProperties.SetName(b, text + " : " + name);
            });
            StackPanel actions = Ui.H(12, followed ? null : action("Suivre", () => bridge.Follow(snap, course)),
                                      followed || waiting ? action(followed ? "Ne plus suivre" : "Ignorer", () => bridge.Ignore(snap, course)) : null);
            actions.VerticalAlignment = VerticalAlignment.Center;
            string state = followed ? "Suivi, dans le dossier " + Crumbs(folder) : waiting ? "Pas encore suivi" : "Ignoré";
            DockPanel row = Ui.Line(10, null, Ui.V(1, Ui.Lines(name, 2, 13), Ui.Text(state, 11.5, "Fg2")), actions);
            row.Margin = new Thickness(6, 4, 6, 4);
            row.ToolTip = name;
            return row;
        }

        UIElement Warning(Alert alert)
        {
            Button action = alert.Action == null ? null : Ui.Button(alert.Action, null, () => Select(alert.Tab), "Link");
            TextBlock hint = alert.Hint == null ? null : Ui.Text(alert.Hint, 11, "Fg2", false, true);
            return Ui.Box(Ui.V(4, Ui.Label(alert.Title, Glyph.Warning, 12, "Orange"), Ui.Text(alert.Message, 11.5, "Fg", false, true),
                               Ui.Line(8, null, hint, action)), Theme.Tint("Orange", 0.1), 6, 9);
        }

        // ---------------------------------------------------------------- documents

        UIElement Files(Snap snap)
        {
            List<Node> pending = snap["inbox"].List.Concat(snap["zotero_pending"].List).ToList();
            var keys = new HashSet<string>(pending.Select(f => f["key"].Str));
            List<Node> recent = snap["recent_files"].List.Where(f => !keys.Contains(f["key"].Str)).ToList();
            if (pending.Count + recent.Count == 0) return Placeholder("Aucun document arrivé depuis l'installation.");
            var rows = pending.Select(f => FileRow(snap, f)).ToList();
            if (pending.Count > 0 && recent.Count > 0) rows.Add(Ui.Separator(4));
            rows.AddRange(recent.Select(f => FileRow(snap, f)));
            return Ui.V(1, rows.ToArray());
        }

        /// « Matieres › GNF › TD › TD02 » plutôt que « Matieres/GNF/TD/TD02 »
        static string Crumbs(string folder) { return string.Join(" › ", (folder ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)); }

        UIElement FileRow(Snap snap, Node file)
        {
            string status = file["status"].Str, name = file["filename"].Str, path = file["path"].Str, why = file["why"].Str;
            string crumbs = Crumbs(file["folder"].Str);
            string where = crumbs, glyph = Glyph.Folder, color = "Fg2";
            if (status == "inbox") { where = "à classer · " + crumbs; glyph = Glyph.Inbox; color = "Orange"; }
            if (status == "zotero_pending") { where = "à importer dans Zotero"; glyph = Glyph.Books; color = "Purple"; }
            if (status == "in_zotero") { where = "dans Zotero"; glyph = Glyph.Books; color = "Purple"; }
            bool canReveal = path != null && status != "zotero_pending" && status != "in_zotero";
            double? placed = file["placed_at"].Num;

            TextBlock fresh = bridge.IsNew(snap, file) ? Ui.Text("nouveau", 11, "Blue", true) : null;
            TextBlock date = placed == null ? null : Ui.Text(Fmt.Ago(placed.Value, bridge.Now), 11, "Fg2");
            foreach (TextBlock text in new[] { fresh, date }.Where(t => t != null)) text.HorizontalAlignment = HorizontalAlignment.Right;
            StackPanel when = Ui.V(1, fresh, date);
            UIElement body = Ui.V(1, new MiddleText(name, 13, "Fg"), Ui.Line(4, new UIElement[] { Ui.Icon(glyph, 11, color) }, new MiddleText(where, 11.5, color), null));
            Button row = Ui.Row(Ui.Line(8, new UIElement[] { Badge(file["code"].Str) }, body, when), name, () => bridge.OpenFile(file));
            row.ToolTip = (path ?? name) + (why == null ? "" : "\nRangé ici : " + why + ".");
            row.ContextMenu = Menu(Item("Ouvrir", () => bridge.OpenFile(file)),
                                   canReveal ? Item("Afficher dans l'Explorateur", () => bridge.RevealFile(file)) : null, MoodleItem(file["moodle_url"].Str));
            if (!canReveal) return row;

            // Au survol, la date laisse la place au dossier
            Button reveal = Ui.Button(null, Glyph.Folder, () => bridge.RevealFile(file), "Flat", "Afficher dans l'Explorateur");
            reveal.HorizontalAlignment = HorizontalAlignment.Right;
            reveal.VerticalAlignment = VerticalAlignment.Center;
            reveal.Margin = new Thickness(0, 0, 4, 0);
            reveal.Visibility = Visibility.Hidden;
            reveal.IsTabStop = false;
            var grid = new Grid { Background = Brushes.Transparent };
            grid.Children.Add(row);
            grid.Children.Add(reveal);
            grid.MouseEnter += delegate { reveal.Visibility = Visibility.Visible; when.Opacity = 0; };
            grid.MouseLeave += delegate { reveal.Visibility = Visibility.Hidden; when.Opacity = 1; };
            return grid;
        }

        // ---------------------------------------------------------------- échéances, annonces, passages

        List<Node> Coming(Node rows) { return rows.List.Where(d => d["at"].Num >= bridge.Now - 3600).ToList(); }

        UIElement Upcoming(Snap snap)
        {
            List<Node> rows = Coming(snap["upcoming"]);
            return rows.Count == 0 ? Placeholder("Aucune échéance annoncée par Moodle.") : Ui.V(1, rows.Select(d => Deadline(d, false)).ToArray());
        }

        UIElement Deadline(Node row, bool exam)
        {
            double at = row["at"].Num ?? 0, left = at - bridge.Now;
            string urgency = left < 24 * 3600 ? "Red" : left < 72 * 3600 ? "Orange" : "Fg2", name = row["name"].Str;
            StackPanel when = Ui.V(1, Ui.Text(Fmt.DayTime(at), 11.5), Ui.Text(Fmt.Until(at, bridge.Now), 11, urgency, true));
            when.Width = 116;
            TextBlock cap = !exam ? null : Ui.Icon(Glyph.Cap, 13, "Fg2").With(i =>
            {
                i.VerticalAlignment = VerticalAlignment.Top;
                i.Margin = new Thickness(0, 3, 0, 0);
                i.ToolTip = "Examen ou évaluation";
            });
            Button button = Ui.Row(Ui.Line(8, new UIElement[] { when, Badge(row["code"].Str), cap }, Ui.Lines(name, 2, 13), null), name,
                                   () => Runtime.OpenUrl(Link(row)));
            button.ToolTip = name;
            return button;
        }

        UIElement News(Snap snap)
        {
            List<Node> rows = snap["announcements"].List;
            // Affichées, donc lues : y compris celles qui arrivent pendant que l'onglet est ouvert
            if (IsVisible) bridge.MarkNewsRead(snap);
            return rows.Count == 0 ? Placeholder("Aucune annonce ces derniers jours.") : Ui.V(1, rows.Select(Announcement).ToArray());
        }

        /// Un clic remplace le titre par le résumé, un second le rétablit ; sans texte relevé, le clic ouvre Moodle.
        UIElement Announcement(Node row)
        {
            string id = Bridge.ItemId(row), name = row["name"].Str, summary = row["summary"].Str, url = Link(row);
            bool open = summary != null && expanded.Contains(id);
            TextBlock text = open ? Ui.Text(summary, 13, "Fg", false, true) : Ui.Lines(name, 2, 13);
            TextBlock when = Ui.Text(Fmt.Ago(row["at"].Num ?? 0, bridge.Now) + (row["attachment"].Bool ? " · pièce jointe" : ""), 11, "Fg2");
            TextBlock chevron = summary == null ? null : Ui.Icon(open ? Glyph.Up : Glyph.Down, 10, "Fg3").With(i =>
            {
                i.VerticalAlignment = VerticalAlignment.Top;
                i.Margin = new Thickness(0, 5, 0, 0);
            });
            Button button = Ui.Row(Ui.Line(8, new UIElement[] { Badge(row["code"].Str) }, Ui.V(2, text, when), chevron), name, () =>
            {
                if (summary == null) { Runtime.OpenUrl(url); return; }
                if (!expanded.Remove(id)) expanded.Add(id);
                Build();
            });
            button.ToolTip = name;
            button.ContextMenu = Menu(MoodleItem(url));
            if (!open) return button;
            string kind = row["summary_kind"].Str;
            UIElement source = Ui.Label(kind == "modèle" ? "Résumé automatique" : kind == "texte" ? "Annonce complète" : "Début de l'annonce",
                                        kind == "modèle" ? Glyph.Spark : Glyph.Text, 11, "Fg2");
            DockPanel line = Ui.Line(6, new[] { source }, null, url == null ? null : Ui.Button("Ouvrir sur Moodle", null, () => Runtime.OpenUrl(url), "Link"));
            line.Margin = new Thickness(60, 0, 6, 6);
            return Ui.V(0, button, line);
        }

        static string RunSummary(Node run)
        {
            if (!run["ok"].Bool) return run["error"].Str ?? "échec";
            var parts = new List<string>();
            Action<int, string, string> add = (n, one, many) => { if (n > 0) parts.Add(Fmt.Plural(n, one, many)); };
            add(run["new"].Int + run["updated"].Int, "nouveau fichier", "nouveaux fichiers");
            add(run["inbox"].Int, "à classer", "à classer");
            add(run["zotero"].Int, "pour Zotero", "pour Zotero");
            add(run["imported"].Int, "importé dans Zotero", "importés dans Zotero");
            add(run["removed"].Int, "retiré de Moodle", "retirés de Moodle");
            add(run["errors"].Int, "erreur", "erreurs");
            return parts.Count == 0 ? "rien de nouveau" : string.Join(" · ", parts);
        }

        UIElement Runs(Snap snap)
        {
            var rows = new List<UIElement>();
            foreach (Node run in snap["history"].List)
            {
                bool ok = run["ok"].Bool;
                double? at = run["at"].Num;
                TextBlock icon = Ui.Icon(ok ? Glyph.Ok : Glyph.Bad, 13, ok ? "Green" : "Red"), date = Ui.Text(at == null ? "—" : Fmt.DayTime(at.Value), 11.5);
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 1, 0, 0);
                AutomationProperties.SetName(icon, ok ? "réussi" : "échec");
                date.Width = 112;
                string text = RunSummary(run);
                rows.Add(Ui.Line(8, new UIElement[] { icon, date }, Ui.Lines(text, 3, 11.5, ok ? "Fg" : "Red").With(t => t.ToolTip = ok ? null : text), null));
            }
            if (rows.Count == 0) rows.Add(Placeholder("Aucun passage enregistré."));
            rows.Add(Ui.Button("Ouvrir le journal complet", null, () => bridge.OpenLog(snap), "Link").With(b => b.Margin = new Thickness(0, 4, 0, 0)));
            return Ui.V(6, rows.ToArray()).With(p => p.Margin = new Thickness(6, 0, 6, 0));
        }

        // ---------------------------------------------------------------- notes

        UIElement NotesPage(Snap snap)
        {
            Node notes = bridge.Notes(snap);
            if (notes == null) return Placeholder("Le suivi des notes n'est pas activé pour cet environnement.");
            List<Bridge.Grade> all = bridge.Grades(snap);
            // Ordre fixe : une carte découverte reste à sa place au lieu de passer sous les mystères. Les plus récentes
            // d'abord ; une même arrivée garde l'ordre des noms (Test 01, Test 02…).
            var current = all.Where(g => g.Mystery || bridge.IsFresh(g)).ToList();
            current.Sort((a, b) =>
            {
                int order = (b.Row["detected_at"].Num ?? 0).CompareTo(a.Row["detected_at"].Num ?? 0);
                if (order == 0) order = Native.StrCmpLogicalW(a.Row["name"].Str ?? "", b.Row["name"].Str ?? "");
                return order == 0 ? string.CompareOrdinal(a.Key, b.Key) : order;
            });
            var parts = new List<UIElement> { NotesHeader(snap, notes) };
            parts.AddRange(current.Select(g => g.Mystery ? Mystery(snap, g) : Revealed(g)));
            var older = all.Where(g => !g.Mystery && !bridge.IsFresh(g)).OrderByDescending(g => g.RevealedAt).Select(OldGrade).ToArray();
            if (older.Length > 0) parts.Add(Ui.V(1, older));
            if (all.Count == 0)
                parts.Add(Placeholder(notes["last_check"].Num == null ? "Premier relevé des notes à venir." : "Aucune nouvelle note publiée sur Moodle."));
            return Ui.V(8, parts.ToArray());
        }

        UIElement NotesHeader(Snap snap, Node notes)
        {
            bool busy = bridge.NotesBusy(snap);
            double? last = notes["last_check"].Num;
            string summary = (last == null ? "Jamais vérifiées" : "Vérifiées " + Fmt.Ago(last.Value, bridge.Now)) + " · "
                             + (notes["schedule_installed"].Bool ? "toutes les " + notes["interval_minutes"].Int + " min" : "relevé manuel");
            Button check = Small(Ui.Button("Vérifier", Glyph.Refresh, () => bridge.KickNotes(snap), "Button",
                                           "Relever les notes maintenant (aucun modèle n'est appelé sans nouvelle note)"));
            check.IsEnabled = !busy;
            TextBlock text = Ui.Text(summary, 11.5, "Fg2");
            text.VerticalAlignment = VerticalAlignment.Center;
            string error = notes["last_error"].Str;
            return Ui.V(4, Ui.Line(7, new UIElement[] { Ui.Icon(Glyph.Bell, 13, "Fg2") }, text, Ui.H(10, busy ? Ui.Busy(46) : null, check)),
                        error == null ? null : Ui.Text(error, 11, "Red", false, true)).With(p => p.Margin = new Thickness(6, 0, 0, 0));
        }

        /// Une note arrivée mais pas encore vue : seulement l'emoji, la couleur et l'énigme choisis par le modèle.
        UIElement Mystery(Snap snap, Bridge.Grade grade)
        {
            Node row = grade.Row;
            Color tint = Theme.Parse(row["color"].Str);
            bool opening = bridge.IsOpening(snap, grade);
            FrameworkElement emoji = Emoji.Create(row["emoji"].Str, 27);
            emoji.HorizontalAlignment = HorizontalAlignment.Center;
            if (opening && SystemParameters.ClientAreaAnimation) Shake(emoji);
            var medal = new Border
            {
                Child = emoji, Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Background = Theme.Tint(tint, 0.24), VerticalAlignment = VerticalAlignment.Center,
            };
            string teaser = row["teaser"].Str;
            double? detected = row["detected_at"].Num;
            TextBlock kind = Ui.Text(row["event"].Str == "changed" ? "Note modifiée" : "Nouvelle note", 11, "Fg", true);
            kind.Foreground = Theme.Ink(tint);
            kind.VerticalAlignment = VerticalAlignment.Center;
            Button discover = Ui.Button(opening ? "Ouverture…" : "Découvrir", null, () => bridge.Reveal(snap, grade), "Pill");
            discover.Background = Theme.Tint(tint, 1);
            discover.Foreground = Theme.On(tint);
            discover.VerticalAlignment = VerticalAlignment.Center;
            discover.IsEnabled = !opening;
            AutomationProperties.SetName(discover, "Découvrir la note : " + row["name"].Str);
            UIElement body = Ui.V(3, Ui.H(7, Ui.Code(row["code"].Str), kind), Ui.Lines(row["name"].Str, 2, 13, "Fg", true),
                teaser == null ? null : Ui.Lines(teaser, 2, 11.5, "Fg2").With(t => t.FontStyle = FontStyles.Italic),
                detected == null ? null : Ui.Text("arrivée " + Fmt.Ago(detected.Value, bridge.Now), 11, "Fg2"));
            return Card(Ui.Line(12, new UIElement[] { medal }, body, discover), tint, 0.22, 0.07)
                .With(c => c.ToolTip = "La note ne s'affiche qu'après « Découvrir »");
        }

        static Border Card(UIElement child, Color tint, double from, double to)
        {
            return new Border
            {
                Child = child, Padding = new Thickness(11), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Theme.Tint(tint, 0.45),
                Background = new LinearGradientBrush(Theme.Tint(tint, from).Color, Theme.Tint(tint, to).Color, 45),
            };
        }

        static void Shake(FrameworkElement element)
        {
            var turn = new RotateTransform();
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = turn;
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-12, 12, TimeSpan.FromMilliseconds(170))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase(),
            });
        }

        /// Note tout juste découverte : mise en avant un quart d'heure, puis rangée avec les autres.
        UIElement Revealed(Bridge.Grade grade)
        {
            Node row = grade.Row, fields = grade.Fields;
            Color tint = Theme.Parse(row["color"].Str);
            string value = fields["grade"].Str ?? "—", feedback = fields["feedback"].Str, previous = fields["previous"].Str, url = Link(row);
            double? on20 = fields["on20"].Num, ratio = fields["ratio"].Num;
            TextBlock number = Ui.Text(value, value.Length > 9 ? 18 : 25, "Fg", true);
            number.FontFamily = Ui.Display;
            number.HorizontalAlignment = HorizontalAlignment.Right;
            StackPanel result = Ui.V(0, number, on20 == null ? null
                : Ui.Text("soit " + Fmt.Decimal(on20.Value) + " / 20", 11, "Fg2").With(t => t.HorizontalAlignment = HorizontalAlignment.Right));
            result.VerticalAlignment = VerticalAlignment.Center;

            // Nouvelle ici : la valeur jaillit et la jauge se remplit, une seule fois
            bool celebrate = bridge.Now - grade.RevealedAt < 20 && celebrated.Add(grade.Key) && IsVisible && SystemParameters.ClientAreaAnimation;
            FrameworkElement gauge = ratio == null ? null : Gauge(Math.Min(Math.Max(ratio.Value, 0), 1), tint, celebrate);
            if (celebrate)
            {
                var scale = new ScaleTransform(1, 1);
                var pop = new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(550)) { EasingFunction = new BackEase { Amplitude = 0.9, EasingMode = EasingMode.EaseOut } };
                result.RenderTransformOrigin = new Point(1, 0.5);
                result.RenderTransform = scale;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                animating = DateTime.UtcNow.AddMilliseconds(700);
            }
            Border card = Card(Ui.V(8,
                Ui.Line(11, new UIElement[] { Emoji.Create(row["emoji"].Str, 25) }, Ui.V(3, Ui.Code(row["code"].Str), Ui.Lines(row["name"].Str, 2, 13, "Fg", true)), result),
                gauge,
                row["event"].Str == "changed" && previous != null ? Ui.Text("Avant : " + previous, 11.5, "Fg2", false, true) : null,
                Workbook(fields),
                string.IsNullOrEmpty(feedback) ? null : Ui.Lines(feedback, 5, 11.5, "Fg2").With(t => t.ToolTip = feedback)), tint, 0.13, 0.13);
            card.ContextMenu = Menu(MoodleItem(url));
            return card;
        }

        static FrameworkElement Gauge(double ratio, Color tint, bool animate)
        {
            const double width = Inner - 10 - 24;  // marge de la liste, bords de la carte
            var fill = new Border { Background = Theme.Tint(tint, 1), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(width * ratio, 6) };
            if (animate)
                fill.BeginAnimation(WidthProperty, new DoubleAnimation(0, fill.Width, TimeSpan.FromMilliseconds(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var grid = new Grid { Height = 6, Width = width, HorizontalAlignment = HorizontalAlignment.Left };
            grid.Children.Add(new Border { Background = Theme.Brush("Rail"), CornerRadius = new CornerRadius(3) });
            grid.Children.Add(fill);
            grid.Children.Add(new Border { Background = Theme.Brush("Fg2"), Width = 1, HorizontalAlignment = HorizontalAlignment.Center });  // la moyenne
            return grid;
        }

        UIElement OldGrade(Bridge.Grade grade)
        {
            Node fields = grade.Fields;
            string name = grade.Row["name"].Str, url = Link(grade.Row);
            FrameworkElement emoji = Emoji.Create(grade.Row["emoji"].Str, 14);
            emoji.VerticalAlignment = VerticalAlignment.Top;
            TextBlock value = Ui.Text(fields["grade"].Str ?? "—", 13, "Fg", true), date = Ui.Text(grade.RevealedAt > 0 ? Fmt.Ago(grade.RevealedAt, bridge.Now) : "", 11, "Fg2");
            value.HorizontalAlignment = date.HorizontalAlignment = HorizontalAlignment.Right;
            Button button = Ui.Row(Ui.Line(8, new UIElement[] { emoji, Badge(grade.Row["code"].Str) }, Ui.V(1, Ui.Text(name, 13), Workbook(fields)), Ui.V(1, value, date)),
                                   name, () => Runtime.OpenUrl(url));
            button.ToolTip = string.IsNullOrEmpty(fields["feedback"].Str) ? name : fields["feedback"].Str;
            return button;
        }

        /// Ce que la note est devenue dans le classeur de l'étudiant.
        static UIElement Workbook(Node fields)
        {
            string text = fields["workbook"].Str, tone = fields["workbook_tone"].Str;
            if (text == null) return null;
            string glyph = tone == "ok" ? Glyph.Table : tone == "wait" ? Glyph.Clock : tone == "error" ? Glyph.Warning : Glyph.Info;
            string color = tone == "ok" ? "Green" : tone == "wait" ? "Orange" : tone == "error" ? "Red" : "Fg2";
            TextBlock icon = Ui.Icon(glyph, 12, color);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 1, 0, 0);
            return Ui.Line(5, new UIElement[] { icon }, Ui.Lines(text, 2, 11, color), null);
        }

        // ---------------------------------------------------------------- IA

        /// Choisir l'IA, son modèle et son raisonnement ; l'installer, s'y connecter, l'essayer.
        UIElement AiPage(Snap snap)
        {
            Node status;
            bridge.AiStatus.TryGetValue(snap.Slug, out status);
            bool busy = bridge.AiBusy.Contains(snap.Slug);
            Node current = status == null ? snap["ai"] : status["current"];
            string id = current["engine"].Str, model = current["model"].Str, level = current["reasoning"].Str;
            List<Node> engines = status == null ? new List<Node>() : status["engines"].List;
            Node chosen = engines.FirstOrDefault(e => e["id"].Str == id);
            bool listed = chosen != null && bridge.AiModels.Known(chosen);
            List<Node> models = listed ? bridge.AiModels.Of(chosen) : new List<Node>();

            string summary = current["label"].Str ?? "IA";
            if (models.Count == 0 && model != null) summary += " · " + model + (level == null ? "" : " · raisonnement " + current["reasoning_label"].Str.ToLower());
            Button reload = Ui.Button(null, Glyph.Refresh, () => { bridge.AiModels.Forget(); bridge.LoadAi(snap); }, "Flat", "Revérifier les IA installées et connectées");
            reload.IsEnabled = !busy;
            var parts = new List<UIElement>
            {
                Ui.Line(7, new UIElement[] { Ui.Icon(Glyph.Spark, 14, "Purple") }, Ui.Text(summary, 13, "Fg", true).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                        Ui.H(6, busy ? Ui.Busy(46) : null, reload)),
            };

            if (models.Count > 0)
            {
                Node row = models.FirstOrDefault(m => m["id"].Str == model);
                List<Node> levels = row == null ? new List<Node>() : row["reasoning"].List;
                double width = levels.Count > 0 ? 88 : double.NaN;  // les deux listes alignées
                parts.Add(Field("Modèle", width, models, model, busy, m => bridge.SetAi(snap, id, m["id"].Str, AiTool.Advised(m))));
                if (levels.Count > 0) parts.Add(Field("Raisonnement", width, levels, level, busy, l => bridge.SetAi(snap, id, model, l["id"].Str)));
            }
            if (id != null && id != "none")
            {
                Button test = Small(Ui.Button("Tester", null, () => bridge.TestAi(snap), "Button", "Un appel minimal à l'IA choisie"));
                Button other = chosen == null || !AiTool.IsLocal(chosen) || !chosen["installed"].Bool ? null
                    : listed ? Small(Ui.Button("Ajouter un modèle…", null, () => bridge.AiConsole(snap, "add-model", chosen), "Button", "Choix et téléchargement dans un terminal"))
                    : Small(Ui.Button("Changer de modèle…", null, () => bridge.ReadModels(snap, chosen, false), "Button", "Démarre " + chosen["label"].Str + " le temps de lire ses modèles"));
                test.IsEnabled = !busy;
                if (other != null) other.IsEnabled = !busy;
                parts.Add(Ui.H(8, test, other));
            }

            foreach (string[] group in AiTool.Groups)
            {
                List<UIElement> rows = engines.Where(e => e["kind"].Str == group[0]).Select(e => Engine(snap, e, e["id"].Str == id, busy)).ToList();
                if (rows.Count > 0) parts.Add(Ui.V(2, new UIElement[] { Ui.Text(group[1], 11.5, "Fg2", true) }.Concat(rows).ToArray()));
            }
            var others = engines.Where(e => !AiTool.IsAccount(e) && !AiTool.IsLocal(e)).Select(e => Engine(snap, e, e["id"].Str == id, busy)).ToArray();
            if (others.Length > 0) parts.Add(Ui.V(2, new UIElement[] { Ui.Text("Sinon", 11.5, "Fg2", true) }.Concat(others).ToArray()));
            else if (!busy) parts.Add(Placeholder("État de l'IA inconnu : clique sur Actualiser, en haut à droite."));

            parts.Add(Ui.Text("L'IA range les fichiers ambigus, résume les annonces longues et habille les notes mystère. Le coffre Obsidian et la "
                              + "synchronisation n'en ont pas besoin.", 11, "Fg2", false, true));
            parts.Add(Ui.Line(0, new UIElement[]
            {
                Ui.Button("Dans le terminal…", Glyph.Terminal, () => bridge.AiInTerminal(snap), "Flat", "Choix pas à pas, y compris une autre commande"),
            }, null, Ui.Button("Aide", Glyph.Help, () => Runtime.OpenUrl(AiTool.Docs), "Flat")).With(p => p.Margin = new Thickness(-7, 0, -7, 0)));
            return Ui.V(10, parts.ToArray()).With(p => p.Margin = new Thickness(6, 0, 6, 0));
        }

        UIElement Field(string name, double width, List<Node> rows, string selected, bool busy, Action<Node> choose)
        {
            ComboBox box = AiTool.Picker(name, rows, selected);
            box.IsEnabled = !busy;
            Watch(box, index => choose(rows[index]));
            return Ui.Line(9, new UIElement[] { Ui.Text(name, 12.5, "Fg2").With(t => { t.Width = width; t.VerticalAlignment = VerticalAlignment.Center; }) }, box, null);
        }

        UIElement Engine(Snap snap, Node engine, bool selected, bool busy)
        {
            string id = engine["id"].Str, label = engine["label"].Str;
            Button row = Ui.Row(Ui.Line(9, new UIElement[] { Radio(selected) }, Ui.V(1, Ui.Text(label, 13, "Fg", selected), Ui.Text(engine["hint"].Str, 11, "Fg2")),
                                        AiTool.Chip(engine, bridge.AiModels)), label, () =>
            {
                if (selected) return;
                if (id == "command") { bridge.AiInTerminal(snap); return; }  // la commande se saisit au clavier
                bridge.ChooseAi(snap, engine);
                if (AiTool.LoggedOut(engine)) bridge.AiConsole(snap, "login", engine);
            });
            row.IsEnabled = !busy && (engine["installed"].Bool || id == "command");
            AutomationProperties.SetItemStatus(row, selected ? "sélectionné" : "");
            Button fix = AiTool.Fix(engine, bridge.AiModels, action => bridge.AiConsole(snap, action, engine));
            if (fix == null) return row;
            fix.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Line(6, null, row, Small(fix));
        }

        public static FrameworkElement Radio(bool selected)
        {
            return new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(selected ? 5 : 1.3), BorderBrush = Theme.Brush(selected ? "Accent" : "Fg3"),
            };
        }
    }
}
