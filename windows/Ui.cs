// Moodle Bridge — thème clair ou sombre, petits composants, emojis en couleur.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace MoodleBridge
{
    static class Theme
    {
        // Pinceau : clair, sombre. Les teintes de texte gardent un contraste d'au moins 4,5 sur leur fond.
        static readonly Dictionary<string, string[]> Colors = new Dictionary<string, string[]>
        {
            { "Bg", new[] { "#F6F6F7", "#202022" } }, { "Card", new[] { "#FFFFFF", "#2B2B2E" } }, { "Side", new[] { "#EEEEF0", "#1A1A1C" } },
            { "Menu", new[] { "#FCFCFC", "#2C2C2F" } }, { "Input", new[] { "#FFFFFF", "#1C1C1E" } }, { "Control", new[] { "#FDFDFD", "#343438" } },
            { "Border", new[] { "#1F000000", "#26FFFFFF" } }, { "Hover", new[] { "#0F000000", "#14FFFFFF" } }, { "Pressed", new[] { "#1C000000", "#0AFFFFFF" } },
            { "Rail", new[] { "#22000000", "#2EFFFFFF" } }, { "Selected", new[] { "#16000000", "#1FFFFFFF" } },
            { "Fg", new[] { "#1B1B1D", "#F4F4F5" } }, { "Fg2", new[] { "#5C5C61", "#B9B9BF" } }, { "Fg3", new[] { "#77777D", "#92929A" } },
            { "Accent", new[] { "#2F5FD0", "#8FB1FF" } }, { "OnAccent", new[] { "#FFFFFF", "#10131C" } },
            { "Blue", new[] { "#1F5CC4", "#8FB8FF" } }, { "Green", new[] { "#13702F", "#6CCB7F" } }, { "Orange", new[] { "#955200", "#F5B35C" } },
            { "Red", new[] { "#BB2A1E", "#FF9A8F" } }, { "Purple", new[] { "#7540B5", "#CBA6FF" } }, { "Pink", new[] { "#B4236A", "#FF93BE" } },
            { "Teal", new[] { "#0B6A72", "#62D0D6" } }, { "Indigo", new[] { "#4B4FAF", "#AAB0FF" } }, { "Brown", new[] { "#78502F", "#D9B18E" } },
            { "Mint", new[] { "#0D7055", "#71DDB7" } }, { "Cyan", new[] { "#0A6590", "#80D2F7" } }, { "Gray", new[] { "#5C5C61", "#B9B9BF" } },
        };

        public static bool Dark;
        public static bool? Forced;

        static int Setting(string name)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object value = key == null ? null : key.GetValue(name);
                return value is int ? (int)value : 1;
            }
        }

        /// La barre des tâches a son propre réglage, sombre par défaut avec des fenêtres claires.
        public static bool TaskbarDark { get { return Setting("SystemUsesLightTheme") == 0; } }

        public static void Load()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles.xaml"))
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            Apply();
        }

        /// Vrai si le thème a changé.
        public static bool Refresh()
        {
            bool before = Dark;
            Apply();
            return Dark != before;
        }

        static void Apply()
        {
            Dark = Forced ?? Setting("AppsUseLightTheme") == 0;
            foreach (var pair in Colors)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value[Dark ? 1 : 0]));
                brush.Freeze();
                Application.Current.Resources[pair.Key] = brush;
            }
        }

        public static SolidColorBrush Brush(string name) { return (SolidColorBrush)Application.Current.Resources[name]; }

        public static SolidColorBrush Tint(Color color, double opacity)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        public static SolidColorBrush Tint(string name, double opacity) { return Tint(Brush(name).Color, opacity); }

        /// Couleur choisie par le modèle pour une note mystère (« #RRGGBB »).
        public static Color Parse(string hex)
        {
            try { return hex != null && hex.Length == 7 ? (Color)ColorConverter.ConvertFromString(hex) : Color.FromRgb(142, 142, 147); }
            catch (FormatException) { return Color.FromRgb(142, 142, 147); }
        }

        static double Luminance(Color c)
        {
            Func<byte, double> linear = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
            return 0.2126 * linear(c.R) + 0.7152 * linear(c.G) + 0.0722 * linear(c.B);
        }

        /// Noir ou blanc, le plus lisible sur cette couleur.
        public static Brush On(Color color) { return Luminance(color) > 0.179 ? Brushes.Black : Brushes.White; }

        /// Pour écrire dans cette couleur sur le fond du thème : assombrie ou éclaircie jusqu'à être lisible.
        public static Brush Ink(Color color)
        {
            Color target = Dark ? Color.FromRgb(255, 255, 255) : Color.FromRgb(0, 0, 0);
            for (int step = 0; step < 10; step++)
            {
                double l = Luminance(color);
                if (Dark ? l > 0.3 : l < 0.16) break;
                color = Color.FromRgb((byte)(color.R + (target.R - color.R) * 0.15), (byte)(color.G + (target.G - color.G) * 0.15),
                                      (byte)(color.B + (target.B - color.B) * 0.15));
            }
            return Tint(color, 1);
        }
    }

    /// Symboles des polices d'icônes de Windows (Segoe Fluent Icons, Segoe MDL2 Assets).
    static class Glyph
    {
        public const string Cap = "\uE7BE", Sync = "\uE895", Home = "\uE80F", Files = "\uE8A5", Calendar = "\uE787", News = "\uE789",
            History = "\uE81C", Spark = "\uE945", Folder = "\uE8B7", Inbox = "\uE7B8", Books = "\uE8F1", Globe = "\uE774", More = "\uE712",
            Warning = "\uE7BA", Check = "\uE73E", Ok = "\uE930", Bad = "\uEA39", Up = "\uE70E", Down = "\uE70D", Refresh = "\uE72C",
            Terminal = "\uE756", Help = "\uE897", Info = "\uE946", Gift = "\uF133", Clock = "\uE823", Table = "\uE80A", Bell = "\uEA8F",
            Text = "\uE8D2", Train = "\uE7C0", Person = "\uE77B", Shield = "\uE83D", Building = "\uE825";
    }

    static class Ui
    {
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily Display = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");

        public static T With<T>(this T element, Action<T> change) { change(element); return element; }

        public static Style Style(string name) { return (Style)Application.Current.FindResource(name); }

        /// Espaces insécables du français : une ligne ne commence jamais par « » » ni par « : ».
        public static string Typeset(string text)
        {
            if (text == null) return "";
            text = text.Replace("« ", "«\u00A0");
            foreach (string mark in new[] { "»", ":", ";", "?", "!", "%" }) text = text.Replace(" " + mark, "\u00A0" + mark);
            return text;
        }

        public static TextBlock Text(string text, double size = 12.5, string color = "Fg", bool bold = false, bool wrap = false)
        {
            return new TextBlock
            {
                Text = Typeset(text), FontSize = size, Foreground = Theme.Brush(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            };
        }

        /// Texte sur `lines` lignes au plus.
        public static TextBlock Lines(string text, int lines, double size = 12.5, string color = "Fg", bool bold = false)
        {
            TextBlock block = Text(text, size, color, bold, true);
            block.LineHeight = Math.Round(size * 1.38);
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            block.MaxHeight = block.LineHeight * lines;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            return block;
        }

        public static TextBlock Icon(string glyph, double size = 14, string color = "Fg")
        {
            return new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = Theme.Brush(color), VerticalAlignment = VerticalAlignment.Center };
        }

        static StackPanel Stack(Orientation orientation, double gap, UIElement[] items)
        {
            var panel = new StackPanel { Orientation = orientation };
            foreach (FrameworkElement item in items.Where(i => i != null))
            {
                if (panel.Children.Count > 0)
                {
                    Thickness m = item.Margin;
                    item.Margin = orientation == Orientation.Vertical ? new Thickness(m.Left, m.Top + gap, m.Right, m.Bottom)
                                                                      : new Thickness(m.Left + gap, m.Top, m.Right, m.Bottom);
                }
                panel.Children.Add(item);
            }
            return panel;
        }

        public static StackPanel V(double gap, params UIElement[] items) { return Stack(Orientation.Vertical, gap, items); }
        public static StackPanel H(double gap, params UIElement[] items) { return Stack(Orientation.Horizontal, gap, items); }

        /// Une ligne : des éléments à gauche, un contenu qui prend la place restante, un élément à droite.
        public static DockPanel Line(double gap, UIElement[] left, UIElement fill, UIElement right)
        {
            var panel = new DockPanel { LastChildFill = true };
            foreach (FrameworkElement item in (left ?? new UIElement[0]).Where(i => i != null))
            {
                item.Margin = new Thickness(item.Margin.Left, item.Margin.Top, item.Margin.Right + gap, item.Margin.Bottom);
                DockPanel.SetDock(item, Dock.Left);
                panel.Children.Add(item);
            }
            var end = right as FrameworkElement;
            if (end != null)
            {
                end.Margin = new Thickness(end.Margin.Left + gap, end.Margin.Top, end.Margin.Right, end.Margin.Bottom);
                DockPanel.SetDock(end, Dock.Right);
                panel.Children.Add(end);
            }
            panel.Children.Add(fill ?? new Border());
            return panel;
        }

        public static UIElement Label(string text, string glyph, double size = 12.5, string color = null)
        {
            TextBlock icon = Icon(glyph, size + 1), label = Text(text, size);
            label.VerticalAlignment = VerticalAlignment.Center;
            if (color != null) icon.Foreground = label.Foreground = Theme.Brush(color);
            else { icon.ClearValue(TextBlock.ForegroundProperty); label.ClearValue(TextBlock.ForegroundProperty); }  // celle du bouton
            return H(6, icon, label);
        }

        public static Button Button(string text, string glyph, Action click, string style = "Button", string tip = null)
        {
            object content = text;
            if (glyph != null && text != null) content = Label(text, glyph);
            else if (glyph != null) content = Icon(glyph, 14).With(i => i.ClearValue(TextBlock.ForegroundProperty));
            var button = new Button { Content = content, Style = Style(style), HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += delegate { click(); };
            AutomationProperties.SetName(button, text ?? tip ?? "");
            if (tip != null) button.ToolTip = tip;
            return button;
        }

        /// Clic, clavier ou lecteur d'écran : l'événement Click ne couvre pas ce dernier.
        public static void OnToggle(CheckBox box, Action<bool> change)
        {
            box.Checked += delegate { change(true); };
            box.Unchecked += delegate { change(false); };
        }

        /// Choix dans une liste déroulante, appliqué à sa fermeture : une flèche du clavier n'y change encore rien.
        public static void OnPick(ComboBox box, Action<int> choose)
        {
            int before = box.SelectedIndex;
            Action apply = () =>
            {
                if (box.IsDropDownOpen || box.SelectedIndex < 0 || box.SelectedIndex == before) return;
                before = box.SelectedIndex;
                choose(before);
            };
            box.DropDownClosed += delegate { apply(); };
            box.SelectionChanged += delegate { apply(); };
        }

        public static Button Row(UIElement content, string name, Action click)
        {
            var button = new Button { Content = content, Style = Style("Row") };
            button.Click += delegate { click(); };
            AutomationProperties.SetName(button, name ?? "");
            return button;
        }

        public static Border Box(UIElement child, Brush fill, double radius = 8, double padding = 10)
        {
            return new Border { Child = child, Background = fill, CornerRadius = new CornerRadius(radius), Padding = new Thickness(padding) };
        }

        public static Border Chip(string text, string glyph, string color)
        {
            return new Border
            {
                Child = Label(text, glyph, 11.5, color), Background = Theme.Tint(color, 0.13), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2.5, 9, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            };
        }

        // Pas de rouge : il est réservé aux erreurs et aux échéances proches
        static readonly string[] Palette = { "Blue", "Green", "Orange", "Pink", "Purple", "Teal", "Indigo", "Brown", "Mint", "Cyan" };

        public static Border Code(string code)
        {
            string text = code ?? "?", color = Palette[text.Sum(c => c) % Palette.Length];
            TextBlock label = Text(text, 11, color, true);
            label.FontFamily = Mono;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            return new Border
            {
                Child = label, Background = Theme.Tint(color, 0.14), CornerRadius = new CornerRadius(4), MinWidth = 46, MaxWidth = 92,
                Padding = new Thickness(5, 1.5, 5, 2), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            };
        }

        public static Border Notice(string glyph, string color, string text, params UIElement[] actions)
        {
            UIElement body = Text(text, 12.5, "Fg", false, true);
            if (actions.Length > 0) body = V(9, body, H(8, actions));
            return Box(Line(9, new UIElement[] { Icon(glyph, 15, color).With(i => { i.VerticalAlignment = VerticalAlignment.Top; i.Margin = new Thickness(0, 1, 0, 0); }) },
                            body, null), Theme.Tint(color, 0.12), 8, 11);
        }

        public static ProgressBar Busy(double width)
        {
            return new ProgressBar
            {
                IsIndeterminate = true, Height = 3, Width = width, BorderThickness = new Thickness(0), Background = Theme.Brush("Rail"),
                Foreground = Theme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center,
            };
        }

        public static Border Separator(double margin)
        {
            return new Border { Height = 1, Background = Theme.Brush("Border"), Margin = new Thickness(0, margin, 0, margin) };
        }

        public static ScrollViewer Scroll(UIElement content)
        {
            return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        /// Le contrôle au clavier survit à la reconstruction d'une vue : le même bouton reprend le focus.
        public static string FocusName(UIElement view)
        {
            var element = Keyboard.FocusedElement as DependencyObject;
            string name = element == null || !view.IsKeyboardFocusWithin ? null : AutomationProperties.GetName(element);
            return string.IsNullOrEmpty(name) ? null : name;
        }

        public static void RestoreFocus(UIElement view, string name)
        {
            if (name == null) return;
            view.UpdateLayout();
            var queue = new Queue<DependencyObject>(new DependencyObject[] { view });
            while (queue.Count > 0)
            {
                DependencyObject item = queue.Dequeue();
                var control = item as Control;
                if (control != null && control.Focusable && AutomationProperties.GetName(control) == name) { control.Focus(); return; }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++) queue.Enqueue(VisualTreeHelper.GetChild(item, i));
            }
        }

        public static FormattedText Format(string text, FontFamily font, double size, Brush brush, FontWeight weight)
        {
            return new FormattedText(text, Fmt.French, FlowDirection.LeftToRight, new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal),
                                     size, brush, 1.0);
        }
    }

    /// Texte coupé au milieu : le début et la fin d'un nom de fichier ou d'un dossier restent lisibles.
    sealed class MiddleText : FrameworkElement
    {
        readonly string text;
        readonly double size;
        readonly Brush brush;
        FormattedText shown;

        public MiddleText(string text, double size, string color)
        {
            this.text = text ?? "";
            this.size = size;
            brush = Theme.Brush(color);
            AutomationProperties.SetName(this, this.text);
        }

        FormattedText Format(string value) { return Ui.Format(value, Ui.Font, size, brush, FontWeights.Normal); }

        protected override AutomationPeer OnCreateAutomationPeer() { return new FrameworkElementAutomationPeer(this); }

        protected override Size MeasureOverride(Size available)
        {
            shown = Format(text);
            if (shown.WidthIncludingTrailingWhitespace > available.Width)
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    int keep = (low + high + 1) / 2;
                    if (Format(Cut(keep)).WidthIncludingTrailingWhitespace <= available.Width) low = keep; else high = keep - 1;
                }
                shown = Format(Cut(low));
            }
            return new Size(Math.Min(Math.Ceiling(shown.WidthIncludingTrailingWhitespace), available.Width), Math.Ceiling(shown.Height));
        }

        string Cut(int keep)
        {
            int head = (keep + 1) / 2, tail = keep / 2;
            return text.Substring(0, head).TrimEnd() + "…" + text.Substring(text.Length - tail).TrimStart();
        }

        protected override void OnRender(DrawingContext context) { if (shown != null) context.DrawText(shown, new Point(0, 0)); }
    }

    /// Le trajet entre deux passages, façon écran de train : dernier arrêt, position, prochain arrêt.
    sealed class TrackBar : FrameworkElement
    {
        readonly double progress;
        readonly Brush color;

        public TrackBar(double progress, Brush color)
        {
            this.progress = Math.Min(Math.Max(progress, 0), 1);
            this.color = color;
            Height = 22;
        }

        protected override void OnRender(DrawingContext g)
        {
            double width = ActualWidth, y = 17, x = Math.Min(Math.Max(width * progress, 7), width - 7);
            g.DrawRoundedRectangle(Theme.Brush("Rail"), null, new Rect(0, y - 2, width, 4), 2, 2);
            g.DrawRoundedRectangle(color, null, new Rect(0, y - 2, Math.Max(width * progress, 4), 4), 2, 2);
            g.DrawEllipse(color, null, new Point(4.5, y), 4.5, 4.5);
            g.DrawEllipse(Theme.Brush("Card"), new Pen(Theme.Brush("Fg3"), 1.5), new Point(width - 4.5, y), 3.75, 3.75);
            FormattedText train = Ui.Format(Glyph.Train, Ui.Icons, 13, color, FontWeights.Normal);
            g.DrawText(train, new Point(x - train.Width / 2, 0));
        }
    }

    /// Emoji en couleur. WPF les dessine en noir et blanc : les couches de couleur sont lues dans la police Segoe UI
    /// Emoji (tables COLR et CPAL) ; à défaut, l'emoji reste en noir et blanc.
    static class Emoji
    {
        static readonly Dictionary<string, Drawing> cache = new Dictionary<string, Drawing>();
        static GlyphTypeface face;
        static byte[] colr, cpal;
        static bool loaded;

        public static FrameworkElement Create(string text, double size)
        {
            Drawing drawing = text == null ? null : Draw(text);
            if (drawing == null) return new TextBlock { Text = text ?? "", FontSize = size, Foreground = Theme.Brush("Fg"), VerticalAlignment = VerticalAlignment.Center };
            var image = new Image { Source = new DrawingImage(drawing), Width = size * 1.25, Height = size * 1.25, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(image, text);
            return image;
        }

        static Drawing Draw(string text)
        {
            Drawing drawing;
            if (cache.TryGetValue(text, out drawing)) return drawing;
            try { drawing = Layers(text); }
            catch (IOException) { }
            catch (IndexOutOfRangeException) { }
            catch (NotSupportedException) { }
            return cache[text] = drawing;
        }

        static int Short(byte[] data, int at) { return data[at] << 8 | data[at + 1]; }
        static int Long(byte[] data, int at) { return Short(data, at) << 16 | Short(data, at + 2); }

        static void Load()
        {
            loaded = true;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
            if (!File.Exists(path)) return;
            using (var stream = File.OpenRead(path))
            {
                Func<int, int, byte[]> read = (at, length) =>
                {
                    var buffer = new byte[length];
                    stream.Position = at;
                    for (int done = 0; done < length; ) { int n = stream.Read(buffer, done, length - done); if (n == 0) throw new EndOfStreamException(); done += n; }
                    return buffer;
                };
                int tables = Short(read(0, 12), 4);
                byte[] directory = read(12, 16 * tables);
                for (int i = 0; i < tables; i++)
                {
                    string tag = Encoding.ASCII.GetString(directory, 16 * i, 4);
                    if (tag == "COLR") colr = read(Long(directory, 16 * i + 8), Long(directory, 16 * i + 12));
                    if (tag == "CPAL") cpal = read(Long(directory, 16 * i + 8), Long(directory, 16 * i + 12));
                }
            }
            if (colr != null && cpal != null) face = new GlyphTypeface(new Uri(path));
        }

        static Drawing Layers(string text)
        {
            if (!loaded) Load();
            ushort glyph;
            if (face == null || !face.CharacterToGlyphMap.TryGetValue(char.ConvertToUtf32(text, 0), out glyph)) return null;
            int count = Short(colr, 2), bases = Long(colr, 4), layers = Long(colr, 8), low = 0, high = count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2, at = bases + 6 * middle, id = Short(colr, at);
                if (id < glyph) low = middle + 1;
                else if (id > glyph) high = middle - 1;
                else
                {
                    int palette = Long(cpal, 8);
                    var group = new DrawingGroup();
                    for (int i = 0; i < Short(colr, at + 4); i++)
                    {
                        int layer = layers + 4 * (Short(colr, at + 2) + i), color = palette + 4 * Short(colr, layer + 2);
                        Brush brush = Brushes.Black;
                        if (Short(colr, layer + 2) != 0xFFFF)
                            brush = new SolidColorBrush(Color.FromArgb(cpal[color + 3], cpal[color + 2], cpal[color + 1], cpal[color]));
                        group.Children.Add(new GeometryDrawing(brush, null, face.GetGlyphOutline((ushort)Short(colr, layer), 100, 100)));
                    }
                    group.Freeze();
                    return group.Children.Count == 0 ? null : group;
                }
            }
            return null;
        }
    }
}
