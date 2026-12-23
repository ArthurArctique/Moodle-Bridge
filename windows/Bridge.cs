// Moodle Bridge — état écrit par le pont (snapshot.py, notes.py), et actions du panneau.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace MoodleBridge
{
    /// Valeur JSON. Une clé absente donne une valeur vide : l'état d'un pont plus ancien se lit sans précaution.
    sealed class Node
    {
        readonly object value;

        public Node(object value) { this.value = value; }

        public static Node Parse(string text)
        {
            return new Node(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text));
        }

        /// null si le fichier manque, est en cours d'écriture ou illisible.
        public static Node Read(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return Parse(reader.ReadToEnd());
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public static string Write(object data) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(data); }

        public Node this[string key]
        {
            get
            {
                var map = value as Dictionary<string, object>;
                object found;
                return new Node(map != null && map.TryGetValue(key, out found) ? found : null);
            }
        }

        public bool Exists { get { return value != null; } }
        public bool IsMap { get { return value is Dictionary<string, object>; } }
        public string Str { get { return value as string; } }

        public double? Num
        {
            get
            {
                if (value is int || value is long || value is decimal || value is double)
                    return Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return null;
            }
        }

        public int Int { get { return (int)(Num ?? 0); } }
        public bool Bool { get { return value is bool && (bool)value; } }
        public bool? Flag { get { return value is bool ? (bool?)value : null; } }

        public List<Node> List
        {
            get
            {
                var items = value as object[];
                return items == null ? new List<Node>() : items.Select(i => new Node(i)).ToList();
            }
        }

        /// Valeurs d'un objet JSON, sans leurs clés.
        public List<Node> Values
        {
            get
            {
                var map = value as Dictionary<string, object>;
                return map == null ? new List<Node>() : map.Values.Select(v => new Node(v)).ToList();
            }
        }

        public List<string> Strings { get { return List.Select(n => n.Str).Where(s => s != null).ToList(); } }
        public string Json { get { return Write(value); } }
    }

    /// Préférences de l'application : onglet, documents et annonces déjà vus.
    static class Prefs
    {
        static readonly string path = Path.Combine(Runtime.Data, "app.json");
        static Dictionary<string, object> data;

        static Dictionary<string, object> Data
        {
            get
            {
                if (data != null) return data;
                try
                {
                    if (File.Exists(path))
                        data = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
                }
                catch (IOException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                return data = data ?? new Dictionary<string, object>();
            }
        }

        public static object Get(string key)
        {
            object value;
            return Data.TryGetValue(key, out value) ? value : null;
        }

        public static void Set(string key, object value)
        {
            if (value == null) Data.Remove(key); else Data[key] = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Node.Write(Data));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static Dictionary<string, object> Map(string key)
        {
            return Get(key) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static List<string> Strings(object value)
        {
            var items = value as IEnumerable;
            return items == null || value is string ? new List<string>() : items.OfType<string>().ToList();
        }
    }

    /// Dates et nombres, en français.
    static class Fmt
    {
        public static readonly CultureInfo French = new CultureInfo("fr-FR");
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static double Now { get { return (DateTime.UtcNow - Epoch).TotalSeconds; } }
        public static DateTime Date(double ts) { return Epoch.AddSeconds(ts).ToLocalTime(); }
        public static string Clock(double ts) { return Date(ts).ToString("HH:mm", French); }
        public static string DayTime(double ts) { return Date(ts).ToString("ddd d MMM, HH:mm", French); }
        public static string Decimal(double value) { return value.ToString("0.##", French); }

        public static string Ago(double ts, double now)
        {
            double seconds = now - ts;
            DateTime moment = Date(ts), today = Date(now).Date;
            if (seconds < 60) return "à l'instant";
            if (seconds < 3600) return "il y a " + (int)(seconds / 60) + " min";
            if (seconds < 6 * 3600) return "il y a " + (int)(seconds / 3600) + " h";
            if (moment.Date == today) return "aujourd'hui " + Clock(ts);
            if (moment.Date == today.AddDays(-1)) return "hier " + Clock(ts);
            return moment.ToString("ddd d MMM", French);
        }

        public static string Until(double ts, double now)
        {
            double seconds = ts - now;
            if (seconds < 0) return "en cours";
            if (seconds < 3600) return "dans " + Math.Max((int)(seconds / 60), 1) + " min";
            if (seconds < 48 * 3600) return "dans " + (int)(seconds / 3600) + " h";
            return "dans " + (int)(seconds / 86400) + " j";
        }

        public static string Plural(int count, string one, string many) { return count + " " + (count == 1 ? one : many); }
    }

    enum Health { Ok, Running, Late, Failing, Unknown }

    /// Une installation du pont, telle que décrite par son status.json.
    sealed class Snap
    {
        public readonly Node Data;
        public readonly string Slug;

        public Snap(Node data)
        {
            Data = data;
            Slug = data["slug"].Str ?? "";
        }

        public Node this[string key] { get { return Data[key]; } }
        public string EnvName { get { return Data["env_name"].Str ?? Slug; } }
        public double Interval { get { return Math.Max(Data["interval_minutes"].Int, 1) * 60.0; } }
        public List<string> AiArgv { get { return Data["ai_argv"].Strings; } }
        public bool IsRunning { get { return Alive(Data); } }

        /// Le pont écrit `running` au début d'un passage ; un processus tué ne le remet jamais à faux.
        public static bool Alive(Node data)
        {
            if (!data["running"].Bool || data["pid"].Num == null) return false;
            try { using (Process process = Process.GetProcessById(data["pid"].Int)) return !process.HasExited; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; }  // il existe, mais ne se laisse pas interroger
        }

        /// Prochain passage estimé : la tâche repart toutes les N minutes depuis son dernier passage.
        public double? NextRun(double now)
        {
            double? next = Data["last_scheduled_at"].Num ?? Data["last_attempt"].Num;
            if (!Data["schedule_installed"].Bool || next == null) return null;
            double at = next.Value + Interval;
            if (at < now - 120) at += Math.Ceiling((now - 120 - at) / Interval) * Interval;
            return at;
        }
    }

    sealed class Alert
    {
        public string Title, Message, Hint, Action, Tab;
    }

    sealed class Bridge
    {
        public static string Root { get { return Path.Combine(Runtime.Data, "Cache"); } }

        public event Action Changed = delegate { };

        public List<Snap> Snaps = new List<Snap>();
        public double Now = Fmt.Now;
        public string Selected;
        public string Message;
        public readonly Dictionary<string, Node> AiStatus = new Dictionary<string, Node>();
        public readonly HashSet<string> AiBusy = new HashSet<string>(), CoursesBusy = new HashSet<string>();
        public readonly AiModels AiModels = new AiModels();
        readonly Dictionary<string, double> aiRead = new Dictionary<string, double>();

        readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        readonly DispatcherTimer fast = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.4) };
        readonly Dictionary<string, DateTime> stamps = new Dictionary<string, DateTime>();
        readonly Dictionary<string, Snap> cache = new Dictionary<string, Snap>();
        readonly Dictionary<string, Node> notes = new Dictionary<string, Node>();
        readonly Dictionary<string, Node> sealedNotes = new Dictionary<string, Node>();
        readonly Dictionary<string, double> kicked = new Dictionary<string, double>();
        readonly Dictionary<string, double> notesKicked = new Dictionary<string, double>();
        readonly Dictionary<string, double> lastKick = new Dictionary<string, double>();
        readonly Dictionary<string, int> rekicks = new Dictionary<string, int>();
        readonly Dictionary<string, int> pending = new Dictionary<string, int>();
        readonly Dictionary<string, double> revealing = new Dictionary<string, double>();
        /// Notes ouvertes ici (« slug|clé » → instant du clic), en attendant que la tâche l'enregistre.
        readonly Dictionary<string, double> opened = new Dictionary<string, double>();
        readonly Dictionary<string, double> highlight = new Dictionary<string, double>();
        int ticks;

        public Bridge(bool live)
        {
            Reload();
            if (!live) return;
            // Lire un petit fichier toutes les 3 s ne coûte rien et suffit à suivre un passage en direct
            timer.Tick += delegate
            {
                ticks++;
                bool changed = Reload();
                if (ticks % 5 == 0 || Snaps.Any(IsBusy)) { Now = Fmt.Now; changed = true; }
                if (changed) Changed();
            };
            timer.Start();
            fast.Tick += delegate
            {
                if (Reload()) { Now = Fmt.Now; Changed(); }
                if (revealing.Count == 0 && notesKicked.Count == 0) fast.Stop();
            };
        }

        public Snap Current { get { return Snaps.FirstOrDefault(s => s.Slug == Selected) ?? Snaps.FirstOrDefault(); } }

        void Post(Action action)
        {
            dispatcher.BeginInvoke(new Action(() => { action(); Changed(); }));
        }

        /// Vrai si au moins un environnement a déjà écrit son état sur ce PC.
        public static bool HasInstallations()
        {
            return Directory.Exists(Root) && Directory.GetDirectories(Root).Any(d => File.Exists(Path.Combine(d, "status.json")));
        }

        // ---------------------------------------------------------------- lecture de l'état

        /// Fichier relu seulement s'il a changé ; faux s'il est inchangé ou illisible (nouvel essai au prochain tour).
        bool Fresh(string path, out Node data)
        {
            data = null;
            DateTime stamp = File.GetLastWriteTimeUtc(path), known;
            if (stamp.Year < 1980 || (stamps.TryGetValue(path, out known) && known == stamp)) return false;
            data = Node.Read(path);
            if (data == null || !data.IsMap) return false;
            stamps[path] = stamp;
            return true;
        }

        public bool Reload()
        {
            bool changed = false;
            var found = new List<Snap>();
            string[] dirs = Directory.Exists(Root) ? Directory.GetDirectories(Root) : new string[0];
            foreach (string dir in dirs)
            {
                string slug = Path.GetFileName(dir);
                Node data;
                if (Fresh(Path.Combine(dir, "notes.json"), out data)) { notes[slug] = data; changed = true; }
                if (Fresh(Path.Combine(dir, "notes-sealed.json"), out data)) { sealedNotes[slug] = data["sealed"]; changed = true; }
                ScanRequests(slug, Path.Combine(dir, "notes-requests"));
                string status = Path.Combine(dir, "status.json");
                if (!File.Exists(status)) continue;
                if (Fresh(status, out data)) { cache[slug] = new Snap(data); changed = true; }
                Snap snap;
                if (!cache.TryGetValue(slug, out snap)) continue;
                found.Add(snap);
                if (!Prefs.Map("lastSeen").ContainsKey(slug)) MarkSeen(slug);  // premier lancement : rien de « nouveau »
            }
            if (found.Count != Snaps.Count) changed = true;
            Snaps = found.OrderBy(s => s.EnvName, StringComparer.Create(Fmt.French, true)).ToList();
            double now = Fmt.Now;
            foreach (var pair in kicked.ToList())
            {
                Snap snap;
                bool started = cache.TryGetValue(pair.Key, out snap) && (snap.IsRunning || (snap["last_attempt"].Num ?? 0) >= pair.Value - 5);
                if (started || now - pair.Value > 60) { kicked.Remove(pair.Key); changed = true; }
            }
            if (SettleNotes(now)) changed = true;
            if (changed) Now = now;
            return changed;
        }

        // ---------------------------------------------------------------- notes : mystères, découverte, relevé

        public Node Notes(Snap snap)
        {
            Node found;
            return notes.TryGetValue(snap.Slug, out found) ? found : null;
        }

        static string OpenId(string slug, string key) { return slug + "|" + key; }

        public static bool IsMystery(Node grade) { return grade["status"].Str == "mystery"; }

        /// Contenu d'une enveloppe (notes-sealed.json, base64), ouverte seulement au clic sur « Découvrir ».
        Node Unseal(string slug, string key)
        {
            Node all;
            string blob = sealedNotes.TryGetValue(slug, out all) ? all[key].Str : null;
            if (blob == null) return null;
            try { return Node.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(blob))); }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }

        /// Une note telle qu'affichée : un mystère ouvert ici est découvert sans attendre la tâche.
        public sealed class Grade
        {
            public Node Row, Fields;
            public string Key;
            public bool Mystery;
            public double RevealedAt;
        }

        public List<Grade> Grades(Snap snap)
        {
            Node data = Notes(snap);
            var result = new List<Grade>();
            if (data == null) return result;
            foreach (Node row in data["grades"].List)
            {
                string key = row["key"].Str ?? "";
                var grade = new Grade { Row = row, Fields = row, Key = key, Mystery = IsMystery(row), RevealedAt = row["revealed_at"].Num ?? 0 };
                double at;
                if (grade.Mystery && opened.TryGetValue(OpenId(snap.Slug, key), out at))
                {
                    Node fields = Unseal(snap.Slug, key);
                    if (fields != null) { grade.Fields = fields; grade.Mystery = false; grade.RevealedAt = at; }
                }
                result.Add(grade);
            }
            return result;
        }

        public int Mysteries(Snap snap) { return Grades(snap).Count(g => g.Mystery); }
        public bool NotesBusy(Snap snap) { Node data = Notes(snap); return data != null && (Snap.Alive(data) || notesKicked.ContainsKey(snap.Slug)); }
        public bool IsOpening(Snap snap, Grade grade) { return revealing.ContainsKey(OpenId(snap.Slug, grade.Key)); }

        /// Une note découverte reste mise en avant un quart d'heure.
        public bool IsFresh(Grade grade) { return !grade.Mystery && Now - grade.RevealedAt < 900; }

        /// Vrai s'il est apparu un mystère depuis la dernière ouverture du panneau (qui s'ouvre alors sur les notes).
        public bool ConsumeNewMysteries()
        {
            var keys = Snaps.SelectMany(s => Grades(s).Where(g => g.Mystery).Select(g => OpenId(s.Slug, g.Key))).ToList();
            var seen = Prefs.Strings(Prefs.Get("seenMysteries"));
            if (keys.Count != seen.Count || keys.Except(seen).Any()) Prefs.Set("seenMysteries", keys);
            return keys.Except(seen).Any();
        }

        /// « Découvrir » : ouvrir l'enveloppe tout de suite, et déposer la demande pour que la tâche enregistre la
        /// découverte et reporte la note dans le classeur. Sans enveloppe, attendre que la tâche révèle la note.
        public void Reveal(Snap snap, Grade grade)
        {
            string id = OpenId(snap.Slug, grade.Key);
            Node data = Notes(snap);
            if (data == null || revealing.ContainsKey(id) || opened.ContainsKey(id)) return;
            Message = null;
            try
            {
                string dir = data["requests_dir"].Str ?? Path.Combine(Root, snap.Slug, "notes-requests");
                string file = Path.Combine(dir, grade.Key.Replace('/', '-') + ".json"), temp = file + ".tmp";
                Directory.CreateDirectory(dir);
                File.WriteAllText(temp, Node.Write(new Dictionary<string, object> { { "key", grade.Key }, { "requested_at", Fmt.Now } }));
                if (File.Exists(file)) File.Delete(file);
                File.Move(temp, file);
            }
            catch (Exception e)
            {
                if (!(e is IOException) && !(e is UnauthorizedAccessException) && !(e is ArgumentException)) throw;
                Message = "Découverte impossible : " + e.Message;
                Changed();
                return;
            }
            revealing[id] = Fmt.Now;
            if (Unseal(snap.Slug, grade.Key) != null)
                Task.Delay(700).ContinueWith(t => Post(() =>  // le temps d'un frisson, puis l'enveloppe s'ouvre
                {
                    opened[id] = Now = Fmt.Now;
                    revealing.Remove(id);
                }));
            KickNotes(snap);
        }

        public void KickNotes(Snap snap)
        {
            Node data = Notes(snap);
            if (data == null) return;
            notesKicked[snap.Slug] = lastKick[snap.Slug] = Fmt.Now;
            string task = data["task_name"].Str;
            bool installed = data["schedule_installed"].Bool;
            List<string> argv = data["check_argv"].Strings;
            Task.Run(() =>
            {
                // Tâche déjà en cours : elle traitera la demande avant de finir, inutile d'en lancer une autre
                bool ok = installed && task != null ? RunTask(task) : Runtime.Launch(argv);
                if (!ok) Post(() => { notesKicked.Remove(snap.Slug); Message = "Impossible de lancer le relevé des notes."; });
            });
            fast.Start();  // suivre la tâche de près plutôt qu'au rythme habituel
            Changed();
        }

        /// Demandes pas encore traitées par la tâche : après un redémarrage de l'application, la note reste ouverte.
        void ScanRequests(string slug, string dir)
        {
            string[] files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : new string[0];
            pending[slug] = files.Length;
            if (files.Length == 0) rekicks.Remove(slug);
            foreach (string file in files)
            {
                Node body = Node.Read(file);
                string key = body == null ? null : body["key"].Str;
                if (key == null) continue;
                string id = OpenId(slug, key);
                if (!opened.ContainsKey(id) && !revealing.ContainsKey(id)) opened[id] = body["requested_at"].Num ?? Fmt.Now;
            }
        }

        bool SettleNotes(double now)
        {
            bool changed = false;
            var mysteries = new HashSet<string>(notes.SelectMany(p => p.Value["grades"].List.Where(IsMystery).Select(g => OpenId(p.Key, g["key"].Str))));
            foreach (var pair in revealing.ToList())
            {
                if (opened.ContainsKey(pair.Key)) continue;
                if (!mysteries.Contains(pair.Key)) { revealing.Remove(pair.Key); changed = true; }  // révélée par la tâche
                else if (now - pair.Value > 60)
                {
                    revealing.Remove(pair.Key);
                    Message = "La note ne s'est pas ouverte : le relevé des notes n'a pas répondu. Réessaie dans un instant.";
                    changed = true;
                }
            }
            // La tâche a enregistré la découverte : la vue fait foi
            foreach (string id in opened.Keys.Where(k => !mysteries.Contains(k)).ToList()) opened.Remove(id);
            foreach (var pair in notesKicked.ToList())
            {
                Node data;
                bool done = notes.TryGetValue(pair.Key, out data) && !Snap.Alive(data) && (data["last_attempt"].Num ?? 0) >= pair.Value - 5;
                if (done || now - pair.Value > 90) { notesKicked.Remove(pair.Key); changed = true; }
            }
            // Clic arrivé pendant que la tâche finissait (Windows ignore alors la relance) : relancer, de plus en plus
            // espacé si la tâche n'arrive pas à traiter la demande
            foreach (var pair in pending.Where(p => p.Value > 0).ToList())
            {
                Snap snap;
                Node data;
                if (!cache.TryGetValue(pair.Key, out snap) || !notes.TryGetValue(pair.Key, out data)) continue;
                if (notesKicked.ContainsKey(pair.Key) || Snap.Alive(data)) continue;
                int tries;
                double last;
                rekicks.TryGetValue(pair.Key, out tries);
                lastKick.TryGetValue(pair.Key, out last);
                if (now - last <= Math.Min(12 * Math.Pow(2, tries), 900)) continue;
                rekicks[pair.Key] = tries + 1;
                KickNotes(snap);
            }
            return changed;
        }

        // ---------------------------------------------------------------- documents nouveaux, annonces lues

        void MarkSeen(string slug)
        {
            var seen = Prefs.Map("lastSeen");
            seen[slug] = Fmt.Now;
            Prefs.Set("lastSeen", seen);
        }

        double SeenAt(string slug)
        {
            object at;
            return Prefs.Map("lastSeen").TryGetValue(slug, out at) ? new Node(at).Num ?? double.MaxValue : double.MaxValue;
        }

        public bool IsNew(Snap snap, Node file)
        {
            double since;
            if (!highlight.TryGetValue(snap.Slug, out since)) since = SeenAt(snap.Slug);
            return (file["placed_at"].Num ?? 0) > since;
        }

        public int Unread(Snap snap) { return snap["recent_files"].List.Count(f => IsNew(snap, f)); }

        public static string ItemId(Node row)
        {
            return (row["at"].Num ?? 0).ToString(CultureInfo.InvariantCulture) + "|" + row["name"].Str;
        }

        public int UnreadNews(Snap snap)
        {
            object known;
            var read = new HashSet<string>(Prefs.Strings(Prefs.Map("readNews").TryGetValue(snap.Slug, out known) ? known : null));
            return snap["announcements"].List.Count(a => !read.Contains(ItemId(a)));
        }

        /// Annonces affichées dans leur onglet ; seules celles encore listées sont retenues.
        public void MarkNewsRead(Snap snap)
        {
            if (UnreadNews(snap) == 0) return;
            var read = Prefs.Map("readNews");
            read[snap.Slug] = snap["announcements"].List.Select(ItemId).ToList();
            Prefs.Set("readNews", read);
        }

        public void PanelOpened()
        {
            foreach (Snap snap in Snaps) if (!highlight.ContainsKey(snap.Slug)) highlight[snap.Slug] = SeenAt(snap.Slug);
            Reload();
            Now = Fmt.Now;
        }

        public void PanelClosed()
        {
            foreach (Snap snap in Snaps) MarkSeen(snap.Slug);
            highlight.Clear();
            Message = null;
            Changed();
        }

        // ---------------------------------------------------------------- état affiché

        public bool IsBusy(Snap snap) { return snap.IsRunning || kicked.ContainsKey(snap.Slug); }

        public Health HealthOf(Snap snap)
        {
            if (IsBusy(snap)) return Health.Running;
            if (snap["last_error"].Str != null) return Health.Failing;
            double? last = snap["last_sync"].Num;
            if (last == null) return Health.Unknown;
            return Now - last > snap.Interval * 1.25 ? Health.Late : Health.Ok;
        }

        public static string Title(Health health)
        {
            switch (health)
            {
                case Health.Ok: return "À jour";
                case Health.Running: return "Synchronisation en cours…";
                case Health.Late: return "En retard";
                case Health.Failing: return "Dernier passage en échec";
                default: return "Jamais synchronisé";
            }
        }

        /// Problèmes que l'onglet Essentiel signale ; un passage en échec est déjà affiché par l'état du pont.
        public List<Alert> Alerts(Snap snap)
        {
            var alerts = new List<Alert>();
            Node problem = snap["essentials"]["problems"].List.FirstOrDefault(p => p["kind"].Str == "classify");
            if (problem != null)
                alerts.Add(new Alert
                {
                    Title = "Classement automatique en panne", Message = problem["message"].Str,
                    Hint = "Les fichiers que les règles ne savent pas ranger attendent dans « À classer ».",
                    Action = snap.AiArgv.Count == 0 ? null : "Vérifier l'IA", Tab = "ai",
                });
            Node grades = Notes(snap);
            if (grades != null && grades["enabled"].Bool && grades["last_error"].Str != null)
                alerts.Add(new Alert { Title = "Relevé des notes en échec", Message = grades["last_error"].Str, Action = "Voir les notes", Tab = "notes" });
            return alerts;
        }

        /// Ce que montre l'icône : le plus urgent d'abord.
        public TrayState Tray()
        {
            if (Snaps.Count == 0) return new TrayState { Text = "Moodle Bridge — clique pour installer" };
            var states = Snaps.Select(HealthOf).ToList();
            int unread = Snaps.Sum(s => Unread(s)), mysteries = Snaps.Sum(s => Mysteries(s));
            var parts = new List<string>();
            Badge badge = Badge.None;
            Health worst = new[] { Health.Running, Health.Failing, Health.Late, Health.Unknown, Health.Ok }.First(h => states.Contains(h));
            parts.Add(Title(worst).TrimEnd('…'));
            if (unread > 0) { parts.Add(Fmt.Plural(unread, "nouveau document", "nouveaux documents")); badge = Badge.New; }
            if (mysteries > 0) { parts.Add(Fmt.Plural(mysteries, "note à découvrir", "notes à découvrir")); badge = Badge.Mystery; }
            if (worst == Health.Late || worst == Health.Unknown) badge = Badge.Late;
            if (worst == Health.Failing) badge = Badge.Failing;
            if (worst == Health.Running) badge = Badge.Running;
            int count = badge == Badge.New ? unread : badge == Badge.Mystery ? mysteries : 0;
            return new TrayState { Badge = badge, Count = count, Text = "Moodle Bridge — " + string.Join(" · ", parts) };
        }

        // ---------------------------------------------------------------- actions

        static bool RunTask(string task)
        {
            return Runtime.Execute(new[] { "schtasks.exe", "/Run", "/TN", task }, null, null).Status == 0;
        }

        public void SyncNow(Snap snap)
        {
            if (IsBusy(snap)) return;
            kicked[snap.Slug] = Fmt.Now;
            Message = null;
            string task = snap["task_name"].Str;
            bool installed = snap["schedule_installed"].Bool;
            List<string> argv = snap["sync_argv"].Strings;
            Task.Run(() =>
            {
                // Sans tâche planifiée : lancer le pont directement
                bool ok = (installed && task != null && RunTask(task)) || Runtime.Launch(argv);
                if (!ok) Post(() => { kicked.Remove(snap.Slug); Message = "Impossible de lancer la synchronisation."; });
            });
            Changed();
        }

        public static bool IsWaiting(Node course) { return course["status"].Str == "waiting"; }

        /// Suivre d'office les cours qui apparaissent sur Moodle, à commencer par ceux qui attendent une réponse.
        public void AddNewCourses(Snap snap, bool on)
        {
            SetCourses(snap, "--auto", on ? "on" : "off", () =>
            {
                if (on && snap["new_courses"].List.Any(IsWaiting)) { SyncNow(snap); return; }
                Message = on ? "Un nouveau cours sera ajouté dès la synchronisation qui le découvre." : "Un nouveau cours attendra ta réponse ici, dans Essentiel.";
            });
        }

        public void Follow(Snap snap, Node course) { SetCourses(snap, "--follow", course["id"].Int.ToString(), () => SyncNow(snap)); }

        public void Ignore(Snap snap, Node course)
        {
            SetCourses(snap, "--ignore", course["id"].Int.ToString(), () => { if (!IsWaiting(course)) Message = "Les fichiers déjà rangés restent en place."; });
        }

        void SetCourses(Snap snap, string option, string value, Action done)
        {
            if (!CoursesBusy.Add(snap.Slug)) return;
            Message = null;
            Task.Run(() =>
            {
                Result result = Runtime.Execute(snap["courses_argv"].Strings.Concat(new[] { option, value }).ToList(), null, null);
                Post(() =>
                {
                    CoursesBusy.Remove(snap.Slug);
                    Reload();
                    if (result.Status == 0) done(); else Message = Problem(result, "Réglage des cours impossible.");
                });
            });
            Changed();
        }

        /// Nouveau jeton : la fenêtre de connexion, puis une synchronisation ; le terminal pour un pont trop ancien.
        public void RenewToken(Snap snap)
        {
            if (!SetupWindow.Renew(snap, () => SyncNow(snap), () => RenewInTerminal(snap))) RenewInTerminal(snap);
        }

        void RenewInTerminal(Snap snap)
        {
            Runtime.Terminal("nouveau jeton pour " + snap.EnvName, snap["token_argv"].Strings, snap["sync_argv"].Strings, null, null);
        }

        public void LoadAi(Snap snap) { AskAi(snap, null, null); }

        /// Une IA s'installe ou se connecte aussi hors d'ici : l'onglet relit un état de plus d'une minute.
        public bool AiFresh(Snap snap)
        {
            double at;
            return aiRead.TryGetValue(snap.Slug, out at) && Fmt.Now - at < 60;
        }

        public void KeepAi(string slug, Node status)
        {
            AiStatus[slug] = status;
            aiRead[slug] = Fmt.Now;
        }

        public void SetAi(Snap snap, string engine, string model, string reasoning)
        {
            AskAi(snap, null, argv => WriteAi(argv, engine, model, reasoning));
        }

        /// Choisit une IA, avec son premier modèle et le raisonnement conseillé.
        public void ChooseAi(Snap snap, Node engine)
        {
            if (!AiModels.Known(engine)) { ReadModels(snap, engine, true); return; }
            Node first = AiModels.Of(engine).FirstOrDefault();
            if (first == null && AiTool.IsLocal(engine)) { Say(NoModel(engine)); return; }
            SetAi(snap, engine["id"].Str, first == null ? null : first["id"].Str, AiTool.Advised(first));
        }

        /// Modèles d'une IA locale dont le serveur est arrêté : le pont le démarre, lit la liste, puis l'arrête.
        public void ReadModels(Snap snap, Node engine, bool choose)
        {
            string id = engine["id"].Str;
            AskAi(snap, "Lecture des modèles de " + engine["label"].Str + "…", argv =>
            {
                Result result = Runtime.Execute(argv.Concat(new[] { "models", "--engine", id, "--json" }).ToList(), null, null);
                Node answer = Answer(result.Output);
                if (result.Status != 0 || answer == null) return Problem(result, "Modèles de " + engine["label"].Str + " illisibles.");
                dispatcher.Invoke(new Action(() => AiModels.Set(id, answer)));
                Node first = answer["models"].List.FirstOrDefault();
                return first == null ? NoModel(engine) : choose ? WriteAi(argv, id, first["id"].Str, AiTool.Advised(first)) : null;
            });
        }

        static string NoModel(Node engine) { return engine["label"].Str + " n'a encore aucun modèle : « Ajouter un modèle… » en télécharge un."; }

        /// Écrit le réglage ; null si tout va bien, sinon la raison du refus.
        static string WriteAi(List<string> argv, string engine, string model, string reasoning)
        {
            List<string> command = argv.Concat(new[] { "set", "--engine", engine, "--json" }).ToList();
            if (model != null) command.AddRange(new[] { "--model", model });
            if (reasoning != null) command.AddRange(new[] { "--reasoning", reasoning });
            Result result = Runtime.Execute(command, null, null);
            return result.Status == 0 ? null : Problem(result, "Réglage refusé : essaie « Dans le terminal… ».");
        }

        /// Dernière ligne d'erreur du pont, déjà écrite pour l'utilisateur.
        static string Problem(Result result, string unknown)
        {
            string line = result.Log.LastOrDefault(l => l.Trim().Length > 0);
            return line == null ? unknown : line.StartsWith("IA : ") ? line.Substring(5) : line;
        }

        /// État des IA, quelques secondes : la commande interroge chaque outil. `first` passe avant (réglage à écrire, liste
        /// à lire) et renvoie un message pour l'utilisateur, ou null.
        void AskAi(Snap snap, string doing, Func<List<string>, string> first)
        {
            List<string> argv = snap.AiArgv;
            if (argv.Count == 0 || !AiBusy.Add(snap.Slug)) return;
            if (first != null) Message = doing;
            Task.Run(() =>
            {
                string said = first == null ? null : first(argv);
                Node status = Answer(Runtime.Execute(argv.Concat(new[] { "status", "--json" }).ToList(), null, null).Output);
                Post(() =>
                {
                    AiBusy.Remove(snap.Slug);
                    if (status != null && status["engines"].Exists) KeepAi(snap.Slug, status);
                    else said = said ?? "État de l'IA illisible.";
                    if (first != null || said != null) Message = said;
                });
            });
            Changed();
        }

        static Node Answer(string text)
        {
            try { return Node.Parse(text); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public void TestAi(Snap snap)
        {
            List<string> argv = snap.AiArgv;
            if (argv.Count == 0 || !AiBusy.Add(snap.Slug)) return;
            Message = snap["ai"]["local"].Bool ? "Essai en cours : le chargement d'un gros modèle peut prendre quelques minutes…" : "Essai en cours…";
            Task.Run(() =>
            {
                Result result = Runtime.Execute(argv.Concat(new[] { "test", "--json" }).ToList(), null, null);
                Node answer = Answer(result.Output);
                string text = (answer == null ? null : answer["message"].Str) ?? "Essai impossible.";
                Post(() => { AiBusy.Remove(snap.Slug); Message = (result.Status == 0 ? "✓ " : "✗ ") + text; });
            });
            Changed();
        }

        /// Choix pas à pas dans un terminal, y compris une autre commande.
        public void AiInTerminal(Snap snap)
        {
            List<string> argv = snap.AiArgv;
            if (argv.Count > 0) Runtime.Terminal("choix de l'IA pour " + snap.EnvName, argv, null, null, () => LoadAi(snap));
        }

        /// Installe un outil, s'y connecte ou lui ajoute un modèle, dans une console ; l'onglet suit à sa fermeture.
        public void AiConsole(Snap snap, string action, Node engine)
        {
            AiTool.Console(snap.AiArgv, action, engine, () =>
            {
                AiModels.Forget();
                if (action == "add-model") ReadModels(snap, engine, false); else LoadAi(snap);
            });
        }

        /// Types que Windows exécuterait au lieu de les afficher : un clic les montre dans leur dossier.
        static readonly HashSet<string> Runnable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
            ".msi", ".msp", ".msix", ".appx", ".appinstaller", ".reg", ".lnk", ".url", ".jar", ".py", ".pyw", ".pyz", ".cpl", ".msc",
            ".chm", ".application", ".settingcontent-ms",
        };

        public void OpenFile(Node file)
        {
            string path = file["path"].Str;
            if (path == null) Runtime.OpenUrl(file["moodle_url"].Str);
            else if (!File.Exists(path)) Say("Fichier introuvable (déplacé ?) : le prochain passage le retrouvera.");
            else if (Runnable.Contains(Path.GetExtension(path))) RevealFile(file);
            else if (!Runtime.Open(path)) RevealFile(file);  // aucune application pour ce type
        }

        public void RevealFile(Node file)
        {
            string path = file["path"].Str;
            if (path == null) return;
            path = Path.GetFullPath(path);
            if (File.Exists(path)) { using (Process.Start("explorer.exe", "/select,\"" + path + "\"")) { } }
            else if (Directory.Exists(Path.GetDirectoryName(path))) Runtime.Open(Path.GetDirectoryName(path));
        }

        void Say(string text) { Message = text; Changed(); }

        public void OpenIndex(Snap snap)
        {
            string path = snap["index_path"].Str;
            if (path == null) return;
            if (OpenInObsidian(path)) return;
            if (!File.Exists(path)) { Say("La note d'accueil n'existe pas encore : lance une synchronisation."); return; }
            if (!Runtime.Open(path)) RevealFile(new Node(new Dictionary<string, object> { { "path", path } }));
            string vault = snap["vault_dir"].Str;
            if (vault != null && File.Exists(ObsidianConfig))
                Say("Pour le lire dans Obsidian : « Ouvrir un dossier comme coffre » et choisir " + vault + ".");
        }

        static string ObsidianConfig
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian", "obsidian.json"); }
        }

        /// Faux si la note n'est pas dans un coffre qu'Obsidian connaît : obsidian:// afficherait une erreur.
        public static bool OpenInObsidian(string note)
        {
            Node config = File.Exists(ObsidianConfig) ? Node.Read(ObsidianConfig) : null;
            if (config == null || !File.Exists(note)) return false;
            foreach (string root in config["vaults"].Values.Select(v => v["path"].Str).Where(p => p != null))
                if (note.StartsWith(root.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase))
                    return Runtime.Open("obsidian://open?path=" + Uri.EscapeDataString(note));
            return false;
        }

        public void OpenFolder(Snap snap) { if (!Runtime.Open(snap["env_root"].Str)) Say("Dossier des cours introuvable."); }

        public void OpenLog(Snap snap)
        {
            string path = snap["log_path"].Str;
            if (path == null || !File.Exists(path)) Say("Aucun journal pour l'instant."); else Runtime.Open(path);
        }

        public void SetLaunchAtLogin(bool enabled)
        {
            try { Integration.LaunchAtLogin = enabled; }
            catch (UnauthorizedAccessException e) { Message = "Ouverture de session : " + e.Message; }
            Changed();
        }
    }
}
