// Moodle Bridge — fenêtre d'installation : du site Moodle à la première synchronisation, sans terminal.
//
// Elle pilote l'assistant du pont (wizard.py) comme la fenêtre de macOS (menubar/Setup.swift) : `init --probe` décrit la
// machine, `init --answers -` avec "until": "config" écrit la configuration avant la connexion, `token --begin` puis
// `token --from-app` font la connexion (jeton et mot de passe passent par l'entrée standard, jamais par la ligne de
// commande), "until": "courses" liste les cours, et l'installation complète finit le travail.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MoodleBridge
{
    /// Message destiné à l'utilisateur.
    sealed class SetupError : Exception
    {
        public SetupError(string message) : base(message) { }
    }

    enum Step { Welcome, Site, Folders, Ai, Login, Courses, Options, Install, Done }

    /// Nouveau jeton pour une installation existante : seulement l'étape Connexion, avec le pont de l'installation.
    sealed class Renewal
    {
        public string EnvName, Config;
        public List<string> Command;
        public Action Done, Terminal;
    }

    sealed class SetupModel
    {
        public static readonly int[] Intervals = { 30, 60, 120, 240, 360 };

        public event Action Changed = delegate { };
        public event Action<string> Logged = delegate { };
        public Action Close = delegate { };

        public readonly Renewal Renewal;
        public Step Step;
        public string Busy, Error;

        // Bienvenue
        public bool Checked;
        public Python Python;
        public Node Probe;
        List<string> command = new List<string>();
        int latest;
        // Ton Moodle : un établissement choisi dans l'annuaire, ou une adresse
        public string SiteInput = "", SiteCheckedFor;
        public Node Picked, Site;
        // Dossiers
        const string Notes = "Tableau de bord";
        public string EnvPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Moodle"), OtherFolder;
        public List<Node> Environments = new List<Node>();  // déjà rangés par Moodle Bridge, depuis ce PC ou un autre ordinateur
        public bool VaultOn = true;
        public string VaultName = Notes;
        string otherNotes;    // dossier de notes que le pont conseille dans OtherFolder
        bool folderChosen;    // choix fait par l'utilisateur
        // IA
        public string Engine = "none", Model, Reasoning;
        public string Console;   // ce qui se passe dans la console ouverte d'ici
        public bool Classify = true;
        public readonly AiModels Models = new AiModels();
        bool chosen, glancing;   // choix fait par l'utilisateur ; vérification discrète en cours
        DateTime probed;
        // Connexion
        public string ConfigPath, ConnectedAs, Method = "browser";
        public Node Launch;
        public bool WaitingBrowser, Reconnecting;
        // Cours
        public List<Node> Courses = new List<Node>();
        public HashSet<int> Excluded = new HashSet<int>();
        public bool? AddNewCourses;  // null : pas encore lu dans la configuration
        // Options
        public int Interval = 120;
        public bool FirstSync = true, Schedule = true, OpenAtLogin = true, SkillClaude, SkillCodex;
        // Installation
        public bool Failed;
        public Node Installed;

        public SetupModel(Renewal renewal)
        {
            Renewal = renewal;
            if (renewal == null) return;
            Step = Step.Login;
            command = renewal.Command;
            ConfigPath = renewal.Config;
        }

        public void Start() { if (Renewal == null) Check(); else PrepareLogin(); }

        public void Notify() { Changed(); }

        // ---------------------------------------------------------------- commandes du pont

        /// Une étape en arrière-plan : `Busy` pendant, `Error` si elle échoue. Une étape plus récente reprend l'affichage.
        async void Do(string label, Func<Task> work)
        {
            int turn = ++latest;
            string problem = null;
            Busy = label;
            Error = null;
            Changed();
            try { await work(); }
            catch (SetupError e) { problem = e.Message; }
            catch (Exception e)
            {
                problem = e.Message;
                Runtime.Log("installation : " + e);
            }
            if (turn != latest) return;
            Busy = null;
            Error = problem;
            Changed();
        }

        /// [python, -I, moodle_bridge.py] + args. La sortie standard porte un JSON, ou {"error": …}.
        async Task<Node> Call(string[] args, object input, Action<string> onLine)
        {
            if (command.Count == 0) throw new SetupError("Python et le pont ne sont pas encore prêts.");
            List<string> argv = command.Concat(args).ToList();
            string body = input == null ? null : Node.Write(input);
            Result result = await Task.Run(() => Runtime.Execute(argv, body, onLine));
            Node answer = null;
            try { answer = Node.Parse(result.Output); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            bool valid = answer != null && answer.IsMap;
            if (valid && answer["error"].Str != null) throw new SetupError(answer["error"].Str);
            if (valid && result.Status == 0) return answer;
            throw new SetupError(result.Log.LastOrDefault(l => l.Trim().Length > 0) ?? "Le pont n'a pas répondu (code " + result.Status + ").");
        }

        Dictionary<string, object> Answers(string until)
        {
            var data = new Dictionary<string, object>
            {
                { "site", Site == null ? SiteInput : Site["site"].Str }, { "env", EnvPath }, { "reuse", true }, { "vault", VaultOn ? VaultName.Trim() : "aucun" },
                { "engine", Engine }, { "mode", Classify ? "classify" : "mirror" }, { "interval", Interval },
            };
            Node engine = SelectedEngine;
            if (engine != null && engine["path"].Str != null) data["command"] = engine["path"].Str;
            if (Model != null) data["model"] = Model;
            if (Reasoning != null) data["reasoning"] = Reasoning;
            if (until != null) data["until"] = until;
            return data;
        }

        // ---------------------------------------------------------------- navigation

        public bool CanGoBack { get { return Renewal == null && Busy == null && Step > Step.Welcome && (Step < Step.Install || (Step == Step.Install && Failed)); } }
        public bool SiteVerified { get { return Site != null && SiteCheckedFor == SiteInput; } }
        public bool Connected { get { return ConnectedAs != null && !Reconnecting; } }

        public string PrimaryTitle
        {
            get
            {
                switch (Step)
                {
                    case Step.Site: return SiteVerified || SiteAddress == null ? "Continuer" : "Vérifier";
                    case Step.Login: return Renewal == null ? "Continuer" : "Terminer";
                    case Step.Options: return "Installer";
                    case Step.Install: return Failed ? "Réessayer" : "Installation…";
                    case Step.Done: return "Terminer";
                    default: return "Continuer";
                }
            }
        }

        public bool CanContinue
        {
            get
            {
                if (Busy != null) return false;
                switch (Step)
                {
                    case Step.Welcome: return Checked && Python != null && Probe != null;
                    case Step.Site: return SiteAddress != null;
                    case Step.Folders: return EnvPath != "" && (!VaultOn || VaultName.Trim() != "");
                    case Step.Ai: return Model != null || SelectedEngine == null || !AiTool.IsLocal(SelectedEngine);
                    case Step.Login: return Connected;
                    case Step.Courses: return Excluded.Count < Courses.Count;
                    case Step.Install: return Failed;
                    default: return true;
                }
            }
        }

        public void Next()
        {
            if (!CanContinue) return;
            Error = null;
            switch (Step)
            {
                case Step.Site:
                    if (!SiteVerified) { CheckSite(); break; }
                    if (!folderChosen) SetFolder(FolderChoices[0][0]);
                    Go(Step.Folders);
                    break;
                case Step.Ai: Step = Step.Login; PrepareLogin(); break;
                case Step.Login: if (Renewal != null) Close(); else { Step = Step.Courses; LoadCourses(); } break;
                case Step.Options:
                case Step.Install: Step = Step.Install; Install(); break;
                case Step.Done: Close(); break;
                default: Go(Step + 1); break;
            }
        }

        public void Back() { Error = null; Go(Step - 1); }

        void Go(Step step) { Step = step; Changed(); Glance(); }

        // ---------------------------------------------------------------- étapes

        public void Check()
        {
            Checked = false;
            Do("Vérifications…", async () =>
            {
                try
                {
                    Python = await Task.Run(() => Runtime.FindPython());
                    if (Python == null) return;
                    string script = await Task.Run(() => Runtime.Script());
                    command = new List<string> { Python.Path, "-I", script };
                    Adopt(await Call(new[] { "init", "--probe" }, null, null));
                    EnvPath = NewFolder;
                    await FindEnvironments();
                }
                finally { Checked = true; }
            });
        }

        /// Installations de ce PC (chemin de leur dossier de cours).
        public List<string> Installs
        {
            get { return Probe == null ? new List<string>() : Probe["installs"].Strings.Select(p => Path.GetDirectoryName(Path.GetDirectoryName(p))).ToList(); }
        }

        /// Les dossiers de cours que Moodle Bridge range déjà. Un échec ne retient pas l'installation : elle en crée un nouveau.
        async Task FindEnvironments()
        {
            try { Environments = (await Call(new[] { "find-env", "--json" }, null, null))["environments"].List; }
            catch (SetupError e) { Runtime.Log("recherche d'un environnement : " + e.Message); }
            if (SiteInput == "" && Installs.Count == 0 && Environments.Count > 0) SiteInput = Environments[0]["site"].Str;  // sans doute le même Moodle
        }

        /// Adresse à vérifier ; null tant que le champ contient un nom à chercher.
        string SiteAddress { get { return Picked != null ? Picked["site"].Str : Sites.IsAddress(SiteInput) ? SiteInput : null; } }

        /// Établissements qui correspondent à ce qui est tapé.
        public List<Node> Suggestions
        {
            get { return SiteAddress != null || Probe == null ? new List<Node>() : Sites.Search(SiteInput, Probe["sites"]); }
        }

        public void TypeSite(string text)
        {
            SiteInput = text;
            Picked = null;
            if (Error == null) return;
            Error = null;
            Changed();
        }

        public void PickSite(Node entry)
        {
            SiteInput = entry["name"].Str;
            Picked = entry;
            CheckSite();
        }

        void CheckSite()
        {
            string input = SiteInput, address = SiteAddress;
            Site = null;
            Do("Vérification du site…", async () =>
            {
                Node info = await Call(new[] { "check-site", "--site", address, "--json" }, null, null);
                if (!info["usable"].Bool)
                    throw new SetupError((info["sitename"].Str ?? info["site"].Str) + " n'autorise pas l'appli mobile Moodle : le pont ne peut pas s'y connecter. "
                                         + "C'est un réglage du site, à demander au service informatique de l'établissement.");
                Site = info;
                SiteCheckedFor = input;
            });
        }

        string NewFolder { get { return Probe == null ? EnvPath : Probe["default_env"].Str ?? EnvPath; } }

        public static string Address(string site) { return Regex.Replace((site ?? "").Trim().TrimEnd('/'), @"^(https?://)?(www\.)?", "", RegexOptions.IgnoreCase).ToLowerInvariant(); }
        static bool Same(string path, Node env) { return string.Equals(path.TrimEnd('\\'), env["path"].Str.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        static bool Inside(string path, Node env) { return path.StartsWith(env["path"].Str.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

        /// Environnements du Moodle choisi : celui de ce PC d'abord, puis ceux d'autres ordinateurs.
        List<Node> Known { get { return Environments.Where(e => Site != null && Address(e["site"].Str) == Address(Site["site"].Str)).ToList(); } }

        /// Ce que le dossier choisi est déjà : un environnement de ce Moodle, l'intérieur de l'un d'eux, ou le dossier d'un autre Moodle.
        public Node Existing { get { return Known.FirstOrDefault(e => Same(EnvPath, e)); } }
        public Node Around { get { return Existing != null ? null : Known.FirstOrDefault(e => Inside(EnvPath, e)); } }
        public Node Taken { get { return Existing != null ? null : Environments.FirstOrDefault(e => Same(EnvPath, e)); } }

        /// Dossiers proposés : ceux qui sont déjà rangés, sinon un nouveau, puis un sous-dossier des coffres Obsidian.
        public List<string[]> FolderChoices
        {
            get
            {
                List<Node> known = Known;
                List<string[]> choices = known.Select(e => new[] { e["path"].Str, Describe(e) }).ToList();
                choices.Add(new[] { NewFolder, "Nouvel environnement Obsidian, créé pour tes cours" });
                foreach (string vault in (Probe == null ? new List<string>() : Probe["vaults"].Strings).Take(3))
                {
                    string folder = Path.Combine(vault, "Moodle");
                    if (!known.Any(e => Same(folder, e) || Inside(folder, e)))  // les cours y seraient en double
                        choices.Add(new[] { folder, "Dans ton coffre Obsidian « " + Path.GetFileName(vault.TrimEnd('\\', '/')) + " »" });
                }
                if (OtherFolder != null && !choices.Any(c => string.Equals(c[0], OtherFolder, StringComparison.OrdinalIgnoreCase))) choices.Add(new[] { OtherFolder, "Dossier choisi" });
                return choices;
            }
        }

        static string Describe(Node env)
        {
            string day = "synchronisé le " + Fmt.Date(env["last_sync"].Num ?? 0).ToString("d MMMM", Fmt.French);
            return env["mine"].Bool ? "Environnement de ce PC, " + day : "Environnement existant : " + env["courses"].Int + " cours, " + day + " par un autre ordinateur";
        }

        /// Retient un dossier, avec les notes Obsidian qu'il a déjà ou que le pont y conseille.
        void SetFolder(string path)
        {
            EnvPath = path;
            Node env = Existing;
            if (env != null && env["mine"].Bool) VaultOn = env["vault"].Exists;
            VaultName = (env != null ? env["vault"].Str : path == OtherFolder ? otherNotes : null) ?? Notes;
            Changed();
        }

        public void PickFolder(string path) { folderChosen = true; SetFolder(path); }

        /// Un dossier choisi à la main : le pont dit s'il est déjà rangé, seul ou dans un dossier plus grand.
        public void OpenFolder(string path)
        {
            OtherFolder = path;
            otherNotes = null;
            PickFolder(path);
            Do("Lecture du dossier…", async () =>
            {
                Node found = await Call(new[] { "find-env", path, "--json" }, null, null);
                Environments.AddRange(found["environments"].List.Where(e => !Environments.Any(known => Same(e["path"].Str, known))));
                otherNotes = found["vault"].Str;
                SetFolder(EnvPath);
            });
        }

        public string FolderWarning
        {
            get
            {
                if (Existing != null || Around != null) return null;  // partagé exprès entre deux ordinateurs, ou à éviter
                string cloud = new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }.Select(Environment.GetEnvironmentVariable)
                    .FirstOrDefault(p => !string.IsNullOrEmpty(p) && (EnvPath + "\\").StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
                return cloud == null ? null : "OneDrive synchronise ce dossier : tes cours partiront aussi dans ton espace en ligne, et les fichiers qu'il ne garde "
                                              + "pas sur ce PC seront retéléchargés quand le pont les lira. Un dossier hors de OneDrive évite les deux.";
            }
        }

        public List<Node> Engines
        {
            get { return Probe == null ? new List<Node>() : Probe["engines"].List.Where(e => e["id"].Str != "command").ToList(); }
        }

        public Node SelectedEngine { get { return Engines.FirstOrDefault(e => e["id"].Str == Engine); } }

        /// État des IA de ce PC. Le choix de l'utilisateur reste ; sans choix, la première IA connectée à un compte est proposée.
        void Adopt(Node probe)
        {
            Probe = probe;
            probed = DateTime.UtcNow;
            Node engine = SelectedEngine;
            if (engine == null || !engine["installed"].Bool) engine = Engines.FirstOrDefault(e => e["id"].Str == "none");
            if (!chosen && Engine == "none")
                engine = Engines.FirstOrDefault(e => AiTool.IsAccount(e) && e["installed"].Bool && e["logged_in"].Flag == true) ?? engine;
            if (engine != null) Pick(engine);
        }

        /// Retient l'outil, avec son premier modèle ; garde le modèle déjà choisi s'il existe encore.
        void Pick(Node engine)
        {
            bool same = Engine == engine["id"].Str;
            Engine = engine["id"].Str;
            if (same && (!Models.Known(engine) || Models.Of(engine).Any(m => m["id"].Str == Model))) return;
            PickModel(Models.Of(engine).FirstOrDefault());
        }

        /// Un modèle, avec le raisonnement que le pont conseille pour lui.
        public void PickModel(Node model)
        {
            Model = model == null ? null : model["id"].Str;
            Reasoning = AiTool.Advised(model);
        }

        public void Choose(Node engine)
        {
            chosen = true;
            Pick(engine);
            if (AiTool.IsLocal(engine) && !Models.Known(engine)) Do(Reading(engine), () => ReadModels(engine)); else Changed();
        }

        static string Reading(Node engine) { return "Lecture des modèles de " + engine["label"].Str + "…"; }

        /// Le pont démarre l'outil s'il est arrêté, le temps de lire ses modèles.
        async Task ReadModels(Node engine)
        {
            string id = engine["id"].Str;
            Models.Set(id, await Call(new[] { "ai", "models", "--engine", id, "--json" }, null, null));
            if (Engine == id) Pick(engine);
        }

        /// Relit les IA de ce PC sans toucher au reste. `wanted` : l'outil que l'utilisateur vient d'installer ou de connecter.
        public void RefreshEngines(string wanted)
        {
            Models.Forget();
            Do("Recherche des IA installées…", async () =>
            {
                Adopt(await Call(new[] { "init", "--probe" }, null, null));
                Node engine = Engines.FirstOrDefault(e => e["id"].Str == wanted && e["installed"].Bool && !AiTool.LoggedOut(e));
                if (engine != null) { chosen = true; Pick(engine); }
                engine = SelectedEngine;
                if (engine == null || !AiTool.IsLocal(engine) || Models.Known(engine)) return;
                Busy = Reading(engine);
                Changed();
                await ReadModels(engine);
            });
        }

        /// La fenêtre revient au premier plan : une IA a pu être installée entre-temps. Vérification discrète, qui ne bloque
        /// rien et ne redessine la page que si quelque chose a changé.
        public async void Glance()
        {
            if (Step != Step.Ai || Busy != null || glancing || DateTime.UtcNow - probed < TimeSpan.FromSeconds(3)) return;
            glancing = true;
            try
            {
                Node probe = await Call(new[] { "init", "--probe" }, null, null);
                if (Step == Step.Ai && Busy == null && probe["engines"].Json != Probe["engines"].Json) { Adopt(probe); Changed(); }
            }
            catch (Exception e) { Runtime.Log("recherche des IA : " + e.Message); }  // « Actualiser » le dirait à l'écran
            probed = DateTime.UtcNow;
            glancing = false;
        }

        /// Installe, connecte ou complète un outil dans une console, puis relit les IA quand elle se ferme.
        public void AiConsole(string action, Node engine)
        {
            string mine = (action == "install" ? "Installation de " : action == "login" ? "Connexion à " : "Nouveau modèle pour ") + engine["label"].Str;
            AiTool.Console(command.Concat(new[] { "ai" }), action, engine, () =>
            {
                if (Console == mine) Console = null;
                if (Step == Step.Ai) RefreshEngines(engine["id"].Str);
            });
            Console = mine;
            Changed();
        }

        public bool HasEngine(string id) { return Engines.Any(e => e["id"].Str == id && e["installed"].Bool); }

        /// Configuration écrite (première fois ou après un retour en arrière), puis adresse de connexion du navigateur.
        public void PrepareLogin()
        {
            ConnectedAs = null;
            Launch = null;
            Reconnecting = WaitingBrowser = false;
            Courses = new List<Node>();
            Do("Préparation de la connexion…", async () =>
            {
                if (Renewal == null)
                {
                    Node written = await Call(new[] { "init", "--answers", "-" }, Answers("config"), null);
                    ConfigPath = written["config"].Str;
                    if (written["token_ok"].Bool) ConnectedAs = written["user"].Str ?? "toi";
                }
                Launch = await Call(new[] { "token", "--config", ConfigPath, "--begin" }, null, null);
                Method = Launch["method"].Str ?? "browser";
            });
        }

        public bool AcceptsLogin { get { return Step == Step.Login && Launch != null && !Connected && Busy == null; } }

        public void OpenBrowser()
        {
            if (!AcceptsLogin) return;
            Error = null;
            try { Integration.TakeProtocol(); }
            catch (UnauthorizedAccessException e) { Runtime.Log("adresse moodlemobile:// : " + e.Message); }  // reste le collage à la main
            WaitingBrowser = true;
            Runtime.OpenUrl(Launch["url"].Str);
            Changed();
        }

        /// Réponse moodlemobile://token=… arrivée du navigateur ou collée.
        public void ReceiveLaunch(string text, bool clearClipboard)
        {
            if (!AcceptsLogin)
            {
                Error = "Réponse de connexion reçue, mais aucune connexion n'était en cours ici. Clique sur « Se connecter dans le navigateur », puis recommence.";
                Changed();
                return;
            }
            Submit(new Dictionary<string, object> { { "method", "browser" }, { "passport", Launch["passport"].Str }, { "payload", text } }, clearClipboard);
        }

        public void PasteFromClipboard()
        {
            string text = "";
            try { text = Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.COMException) { }  // presse-papiers tenu par une autre application
            if (text.Contains("token=")) { ReceiveLaunch(text, true); return; }
            Error = "Le presse-papiers ne contient pas d'adresse moodlemobile://token=…";
            Changed();
        }

        public void Submit(Dictionary<string, object> request, bool clearClipboard)
        {
            if (!AcceptsLogin) return;
            Do("Connexion à Moodle…", async () =>
            {
                Node answer = await Call(new[] { "token", "--config", ConfigPath, "--from-app" }, request, null);
                ConnectedAs = answer["user"].Str ?? "toi";
                Reconnecting = WaitingBrowser = false;
                Integration.ReleaseProtocol();
                if (clearClipboard) Clipboard.Clear();
                if (Renewal != null) Renewal.Done();
            });
        }

        public void LoadCourses()
        {
            Do("Liste de tes cours…", async () =>
            {
                Node answer = await Call(new[] { "init", "--answers", "-" }, Answers("courses"), null);
                Courses = answer["courses"].List;
                AddNewCourses = AddNewCourses ?? answer["add_new_courses"].Bool;
                Excluded.IntersectWith(Courses.Where(c => !c["configured"].Bool).Select(c => c["id"].Int));
            });
        }

        void Install()
        {
            Failed = false;
            var data = Answers(null);
            data["exclude_courses"] = Excluded.ToArray();
            data["add_new_courses"] = AddNewCourses ?? true;
            data["first_sync"] = FirstSync;
            data["schedule"] = Schedule;
            data["menubar"] = false;  // c'est cette application
            data["skill"] = SkillClaude && SkillCodex ? "both" : SkillClaude ? "claude" : SkillCodex ? "codex" : "none";
            Do("Installation…", async () =>
            {
                bool ok = false;
                try
                {
                    var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    Installed = await Call(new[] { "init", "--answers", "-" }, data, line => dispatcher.BeginInvoke(new Action(() => Logged(line))));
                    if (Installed["pending"].Strings.Contains("token")) throw new SetupError("La connexion à Moodle n'est pas faite : reviens à l'étape Connexion.");
                    // Sans synchronisation, écrire l'état lu par le panneau : il l'affiche tout de suite
                    if (!Installed["steps"].Strings.Contains("sync"))
                    {
                        List<string> status = command.Concat(new[] { "status", "--config", Installed["config"].Str }).ToList();
                        await Task.Run(() => Runtime.Execute(status, null, null));
                    }
                    Integration.LaunchAtLogin = OpenAtLogin;
                    ok = true;
                }
                finally { if (ok) Step = Step.Done; else Failed = true; }
            });
        }

        // ---------------------------------------------------------------- résumé

        public string VaultPath { get { return VaultOn ? Path.Combine(EnvPath, VaultName.Trim().Replace('/', '\\')) : null; } }

        public string EngineSummary
        {
            get
            {
                Node selected = SelectedEngine;
                if (selected == null || Engine == "none") return "Aucune (rangement par section Moodle)";
                Node model = Models.Of(selected).FirstOrDefault(m => m["id"].Str == Model);
                Node level = model == null ? null : model["reasoning"].List.FirstOrDefault(l => l["id"].Str == Reasoning && Reasoning != null);
                return selected["label"].Str + (model == null ? "" : " · " + model["label"].Str) + (level == null ? "" : " · raisonnement " + level["label"].Str.ToLower())
                       + (Classify ? "" : ", rangement par section");
            }
        }

        public static string IntervalLabel(int minutes) { return minutes < 60 ? minutes + " min" : minutes / 60 + " h"; }

        /// Coffre Obsidian existant où se trouvent les notes.
        public string EnclosingVault
        {
            get { return Probe == null ? null : Probe["vaults"].Strings.FirstOrDefault(v => (VaultPath ?? EnvPath).StartsWith(v.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)); }
        }
    }

    /// Une seule fenêtre d'installation ou de reconnexion à la fois, ouverte à la demande.
    sealed class SetupWindow : Window
    {
        public static Bridge Bridge;
        public static Action Quit = delegate { };
        static SetupWindow current;

        readonly SetupModel model;
        readonly SetupView view;
        string lastUrl;

        public static void Open()
        {
            if (current != null && current.model.Renewal == null) current.Present();
            else Replace(new SetupModel(null), "Installer Moodle Bridge");
        }

        /// Faux si l'installation ne dit pas quelle commande relancer (pont trop ancien).
        public static bool Renew(Snap snap, Action done, Action terminal)
        {
            List<string> argv = snap["token_argv"].Strings;
            int flag = argv.IndexOf("--config");
            if (argv.Count < 3 || flag < 0 || flag + 1 >= argv.Count) return false;
            if (current != null && current.model.Step == Step.Install) { current.Present(); return true; }
            Replace(new SetupModel(new Renewal
            {
                EnvName = snap.EnvName, Config = argv[flag + 1], Command = argv.Take(3).ToList(), Done = done, Terminal = terminal,
            }), "Reconnecter Moodle Bridge");
            return true;
        }

        /// Réponse de la connexion par le navigateur (moodlemobile://…). Sans fenêtre, aucune connexion ne l'attend.
        public static void Receive(string url)
        {
            if (current == null || url == current.lastUrl) return;
            current.lastUrl = url;
            current.Present();
            current.model.ReceiveLaunch(url, false);
        }

        public static void RenderAgain()
        {
            if (current == null) return;
            current.Decorate();
            current.view.Build();
        }

        static void Replace(SetupModel model, string title)
        {
            if (current != null) current.Close();
            current = new SetupWindow(model) { Title = title };
            current.Present();
            model.Start();
        }

        SetupWindow(SetupModel model)
        {
            this.model = model;
            model.Close = Close;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = Ui.Font;
            UseLayoutRounding = true;
            Icon = Imaging.CreateBitmapSourceFromHBitmap(IconBitmap(), IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            SetResourceReference(BackgroundProperty, "Bg");
            view = new SetupView(model);
            Content = view;
            SourceInitialized += delegate { Decorate(); };
            Activated += delegate { model.Glance(); };
            Closed += delegate
            {
                view.Forget();
                Integration.ReleaseProtocol();
                if (current == this) current = null;  // une installation en cours continue : sa tâche garde le modèle
            };
        }

        static IntPtr IconBitmap() { using (var bitmap = AppIcon.Render(64)) return bitmap.GetHbitmap(System.Drawing.Color.Transparent); }

        void Decorate() { Native.Decorate(new WindowInteropHelper(this).Handle, Theme.Dark, false); }

        void Present()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        }
    }

    sealed class SetupView : Border
    {
        static readonly string[] Titles = { "Bienvenue", "Ton Moodle", "Dossiers", "IA", "Connexion", "Cours", "Options", "Installation" };

        readonly SetupModel model;
        // Les champs vivent plus longtemps que l'étape affichée : une reconstruction ne perd ni la saisie ni le curseur
        readonly TextBox site = new TextBox(), vault = new TextBox(), user = new TextBox();
        readonly PasswordBox password = new PasswordBox(), key = new PasswordBox(), pasted = new PasswordBox();
        readonly TextBox log = new TextBox();
        readonly Border results = new Border(), footer = new Border { Padding = new Thickness(22, 12, 22, 12) };
        ScrollViewer scroll;
        TextBlock activity;
        string lastLine = "Écriture de la configuration…";
        Step shown;
        bool help;
        Button submit;

        public SetupView(SetupModel model)
        {
            this.model = model;
            Height = 552;
            Width = model.Renewal == null ? 748 : 540;
            SetResourceReference(BackgroundProperty, "Bg");
            Prepare(site, "Ton établissement, ou l'adresse de ton Moodle", () =>
            {
                if (site.Text == model.SiteInput) return;
                model.TypeSite(site.Text);
                Results();
                Footer();
            });
            site.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if ((e.Key != Key.Enter && e.Key != Key.Down) || model.Suggestions.Count == 0) return;
                e.Handled = true;
                if (e.Key == Key.Enter) model.PickSite(model.Suggestions[0]);
                else site.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            };
            Prepare(vault, "Sous-dossier des notes Obsidian", () => { model.VaultName = vault.Text; Footer(); });
            vault.Text = model.VaultName;
            vault.Width = 200;
            Prepare(user, "Identifiant Moodle", Submittable);
            foreach (PasswordBox box in new[] { password, key, pasted }) box.PasswordChanged += delegate { Submittable(); };
            AutomationProperties.SetName(password, "Mot de passe");
            AutomationProperties.SetName(key, "Clé");
            AutomationProperties.SetName(pasted, "Adresse moodlemobile://token=…");
            pasted.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; SubmitPasted(); } };
            log.IsReadOnly = true;
            log.FontFamily = Ui.Mono;
            log.FontSize = 11;
            log.Height = 262;
            log.TextWrapping = TextWrapping.Wrap;
            log.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            log.SetResourceReference(Control.ForegroundProperty, "Fg2");
            AutomationProperties.SetName(log, "Journal de l'installation");
            model.Changed += Build;
            model.Logged += Append;
            Build();
        }

        public void Forget() { model.Changed -= Build; model.Logged -= Append; }

        static void Prepare(TextBox box, string name, Action changed)
        {
            AutomationProperties.SetName(box, name);
            box.TextChanged += delegate { changed(); };
        }

        void Append(string line)
        {
            log.AppendText(line.TrimEnd() + "\n");
            log.ScrollToEnd();
            if (line.Trim() == "") return;
            lastLine = line.Trim();
            if (activity != null) activity.Text = lastLine;
        }

        public void Build()
        {
            string focus = Ui.FocusName(this);
            bool same = shown == model.Step;
            double offset = scroll != null && same ? scroll.VerticalOffset : 0;
            foreach (FrameworkElement field in new FrameworkElement[] { site, results, vault, user, password, key, pasted, log, footer }) Detach(field);
            shown = model.Step;
            submit = null;
            Footer();
            scroll = Ui.Scroll(new Border { Child = Content(), Padding = new Thickness(28, 24, 28, 24) });
            Border error = model.Error == null ? null : Ui.Notice(Glyph.Warning, "Red", model.Error);
            if (error != null) error.Margin = new Thickness(22, 0, 22, 14);

            var main = new DockPanel();
            foreach (FrameworkElement part in new FrameworkElement[] { footer, Ui.Separator(0), error }.Where(p => p != null))
            {
                DockPanel.SetDock(part, Dock.Bottom);
                main.Children.Add(part);
            }
            main.Children.Add(scroll);
            Child = model.Renewal == null ? Ui.Line(0, new UIElement[] { Sidebar() }, main, null) : (UIElement)main;
            if (offset > 0) { UpdateLayout(); scroll.ScrollToVerticalOffset(offset); }
            Ui.RestoreFocus(this, focus ?? (same ? null : FirstField()));
        }

        string FirstField() { return model.Step == Step.Site ? AutomationProperties.GetName(site) : null; }

        static void Detach(FrameworkElement element)
        {
            element.Margin = new Thickness();  // Ui.V et Ui.H y ajoutent leur écart à chaque reconstruction
            var panel = element.Parent as Panel;
            if (panel != null) panel.Children.Remove(element);
            var border = element.Parent as Decorator;
            if (border != null) border.Child = null;
        }

        // ---------------------------------------------------------------- cadre

        UIElement Sidebar()
        {
            var gradient = new LinearGradientBrush(Color.FromRgb(69, 125, 245), Color.FromRgb(110, 77, 219), 45);
            Border mark = Ui.Box(Ui.Icon(Glyph.Cap, 20).With(i => { i.Foreground = Brushes.White; i.HorizontalAlignment = HorizontalAlignment.Center; }), gradient, 8, 0);
            mark.Width = mark.Height = 34;
            var rows = new List<UIElement>();
            for (int i = 0; i < Titles.Length; i++)
            {
                bool done = i < (int)model.Step, active = i == (int)model.Step;
                TextBlock number = done ? Ui.Icon(Glyph.Check, 10, "Bg") : Ui.Text((i + 1).ToString(), 10.5, active ? "OnAccent" : "Fg2", true);
                number.HorizontalAlignment = HorizontalAlignment.Center;
                number.VerticalAlignment = VerticalAlignment.Center;
                Border dot = Ui.Box(number, Theme.Brush(done ? "Green" : active ? "Accent" : "Rail"), 10, 0);
                dot.Width = dot.Height = 20;
                TextBlock title = Ui.Text(Titles[i], 13, done || active ? "Fg" : "Fg2", active);
                title.VerticalAlignment = VerticalAlignment.Center;
                Border row = Ui.Box(Ui.H(9, dot, title), active ? Theme.Tint("Accent", 0.13) : Brushes.Transparent, 6, 0);
                row.Padding = new Thickness(8, 5, 8, 5);
                AutomationProperties.SetItemStatus(title, done ? "terminé" : active ? "en cours" : "");
                rows.Add(row);
            }
            UIElement top = Ui.V(20, Ui.H(10, mark, Ui.V(0, Ui.Text("Moodle Bridge", 13.5, "Fg", true), Ui.Text("Installation", 11.5, "Fg2"))), Ui.V(2, rows.ToArray()));
            DockPanel.SetDock(top, Dock.Top);
            var column = new DockPanel { LastChildFill = false };
            column.Children.Add(top);
            if (model.Site != null)
            {
                TextBlock icon = Ui.Icon(Glyph.Building, 13, "Fg2");
                icon.VerticalAlignment = VerticalAlignment.Top;
                UIElement name = Ui.Line(6, new UIElement[] { icon }, Ui.Lines(model.Site["sitename"].Str ?? model.Site["site"].Str, 3, 11.5, "Fg2"), null);
                DockPanel.SetDock(name, Dock.Bottom);
                column.Children.Add(name);
            }
            return new Border
            {
                Child = column, Width = 200, Padding = new Thickness(16, 18, 16, 18), Background = Theme.Brush("Side"),
                BorderBrush = Theme.Brush("Border"), BorderThickness = new Thickness(0, 0, 1, 0),
            };
        }

        void Footer()
        {
            Button next = Ui.Button(model.PrimaryTitle, null, model.Next, model.Step == Step.Login && !model.Connected ? "Button" : "Primary");
            next.IsEnabled = model.CanContinue;
            // Sur l'étape Connexion, la touche Entrée appartient aux boutons de connexion tant qu'elle n'est pas faite
            next.IsDefault = model.Step != Step.Login || model.Connected;
            next.MinWidth = 104;
            Button cancel = model.Renewal != null && model.ConnectedAs == null ? Ui.Button("Annuler", null, () => model.Close()) : null;
            bool busy = model.Busy != null && model.Step != Step.Install;
            TextBlock label = busy ? Ui.Text(model.Busy, 12.5, "Fg2") : null;
            if (label != null) label.VerticalAlignment = VerticalAlignment.Center;
            footer.Child = Ui.Line(10, new UIElement[] { model.CanGoBack ? Ui.Button("Retour", null, model.Back) : null, busy ? Ui.Busy(56) : null }, label, Ui.H(8, cancel, next));
        }

        UIElement Content()
        {
            switch (model.Step)
            {
                case Step.Welcome: return Welcome();
                case Step.Site: return SitePage();
                case Step.Folders: return Folders();
                case Step.Ai: return AiPage();
                case Step.Login: return Login();
                case Step.Courses: return Courses();
                case Step.Options: return Options();
                case Step.Install: return Install();
                default: return Done();
            }
        }

        // ---------------------------------------------------------------- composants

        static UIElement Title(string title, string subtitle, UIElement action = null)
        {
            TextBlock head = Ui.Text(title, 21, "Fg", true, true);
            head.FontFamily = Ui.Display;
            return Ui.V(6, action == null ? (UIElement)head : Ui.Line(12, null, head, action), Ui.Text(subtitle, 13, "Fg2", false, true));
        }

        static TextBlock Small(string text) { return Ui.Text(text, 11.5, "Fg2", false, true); }

        static Border Card(UIElement child)
        {
            Border card = Ui.Box(child, Theme.Brush("Card"), 7, 12);
            card.BorderBrush = Theme.Brush("Border");
            card.BorderThickness = new Thickness(1);
            return card;
        }

        static UIElement Success(string glyph, UIElement text, UIElement right)
        {
            return Ui.Box(Ui.Line(11, new UIElement[] { Ui.Icon(glyph, 20, "Green") }, text, right), Theme.Tint("Green", 0.1), 7, 12);
        }

        static Button Option(UIElement mark, string title, string detail, UIElement accessory, Action choose)
        {
            Button card = Ui.Row(Ui.Line(11, new UIElement[] { mark },
                                         Ui.V(1, new MiddleText(title, 13, "Fg"), detail == null ? null : Ui.Lines(detail, 2, 11.5, "Fg2")), accessory), title, choose);
            if (detail != null) AutomationProperties.SetHelpText(card, detail);
            card.Padding = new Thickness(12, 8, 12, 9);
            card.BorderThickness = new Thickness(1);
            card.Background = Theme.Brush("Card");
            card.BorderBrush = Theme.Brush("Border");
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            return card;
        }

        static Button Choice(bool selected, string title, string detail, bool enabled, UIElement accessory, Action choose)
        {
            Button card = Option(PanelView.Radio(selected), title, detail, accessory, choose);
            card.IsEnabled = enabled;
            if (!selected) return card;
            card.Background = Theme.Tint("Accent", 0.1);
            card.BorderBrush = Theme.Tint("Accent", 0.6);
            AutomationProperties.SetItemStatus(card, "sélectionné");
            return card;
        }

        UIElement Toggle(string title, string detail, bool on, Action<bool> change, params UIElement[] extra)
        {
            var toggle = new CheckBox { Style = Ui.Style("Switch"), IsChecked = on };
            AutomationProperties.SetName(toggle, title);
            Ui.OnToggle(toggle, value => { change(value); Build(); });
            return Card(Ui.Line(12, null, Ui.V(8, new UIElement[] { Ui.V(2, Ui.Text(title, 13, "Fg", true, true), Small(detail)) }.Concat(extra).ToArray()), toggle));
        }

        static UIElement CheckLine(bool? ok, string title, string detail)
        {
            FrameworkElement mark = ok == null ? (FrameworkElement)Ui.Busy(17) : Ui.Icon(ok == true ? Glyph.Ok : Glyph.Bad, 17, ok == true ? "Green" : "Red");
            return Ui.Line(11, new UIElement[] { mark }, Ui.V(0, Ui.Text(title, 13, "Fg", true), new MiddleText(detail, 11.5, "Fg2")), null);
        }

        /// Chemin avec ~ pour le dossier personnel, plus court à lire.
        static string Short(string path)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? "~" + path.Substring(home.Length) : path;
        }

        // ---------------------------------------------------------------- étapes

        UIElement Welcome()
        {
            bool missing = model.Checked && model.Python == null;
            string python = model.Python != null ? "Python " + model.Python.Version + " — " + model.Python.Path : missing ? "Python 3.9 ou plus récent est nécessaire." : "Recherche…";
            string bridge = model.Probe != null ? "Version " + model.Probe["version"].Str + ", prête" : model.Checked ? "Pas prêt" : "Préparation…";
            List<string> installs = model.Installs;
            return Ui.V(20,
                Title("Bienvenue", "Moodle Bridge copie tes cours Moodle sur ton PC et les garde à jour : documents rangés par matière, échéances, annonces, et des "
                                   + "notes Obsidian si tu veux. Tout se fait en lecture seule : rien n'est jamais déposé sur Moodle."),
                Ui.V(13, CheckLine(model.Checked || model.Python != null ? model.Python != null : (bool?)null, "Python", python),
                         CheckLine(model.Checked ? model.Probe != null : (bool?)null, "Pont Moodle", bridge)),
                !missing ? null : Ui.Notice(Glyph.Info, "Orange", "Installe Python depuis python.org (gratuit, sans droits d'administrateur), puis reviens ici. Celui du "
                                            + "Microsoft Store ne convient pas : Windows isole les fichiers qu'il écrit.",
                    Ui.Button("Télécharger Python…", null, () => Runtime.OpenUrl("https://www.python.org/downloads/windows/")), Ui.Button("Revérifier", null, model.Check)),
                model.Checked && !missing && model.Probe == null ? Ui.Button("Réessayer", Glyph.Refresh, model.Check) : null,
                installs.Count == 0 ? null : Ui.Notice(Glyph.Info, "Blue", "Moodle Bridge est déjà installé sur ce PC (" + string.Join(", ", installs.Select(Short))
                                                       + "). Continuer ajoute un autre Moodle, ou met à jour l'installation du même dossier."),
                installs.Count > 0 || model.Environments.Count == 0 ? null
                    : Ui.Notice(Glyph.Info, "Blue", "Un autre ordinateur range déjà tes cours dans " + Short(model.Environments[0]["path"].Str)
                                                    + ". Tu pourras utiliser ce dossier ici aussi, à l'étape Dossiers."),
                Small("Compte cinq minutes : ton Moodle, l'emplacement de tes cours, une IA si tu veux, la connexion, puis les cours à suivre."));
        }

        UIElement SitePage()
        {
            if (site.Text != model.SiteInput)
            {
                site.Text = model.SiteInput;
                site.CaretIndex = site.Text.Length;
            }
            Results();
            return Ui.V(18,
                Title("Ton Moodle", "Cherche ton établissement par son nom, sa ville ou son sigle. Tu peux aussi coller l'adresse de ton Moodle."),
                Ui.V(8, site, results));
        }

        /// Sous le champ : les établissements trouvés, puis le Moodle vérifié.
        void Results()
        {
            const int most = 5;
            List<Node> found = model.Suggestions;
            var lines = found.Take(most).Select(e => (UIElement)Option(Ui.Icon(Glyph.Building, 17, "Fg2"), e["name"].Str,
                Sites.City(e, model.SiteInput, model.Probe["sites"]) + " · " + new Uri(e["site"].Str).Host, null, () => { site.Focus(); model.PickSite(e); })).ToList();
            if (model.SiteVerified)
                lines.Add(Success(Glyph.Ok, Ui.V(2, Ui.Text(model.Site["sitename"].Str ?? model.Site["site"].Str, 13, "Fg", true, true), Small(model.Site["site"].Str),
                    Ui.Text(model.Site["login"].Str == "password" ? "Connexion avec ton identifiant et ton mot de passe Moodle"
                            : "Connexion par la page de ton établissement (CAS, ENT…), dans le navigateur", 11.5, "Fg", false, true)), null));
            else if (found.Count > most)
                lines.Add(Small((found.Count - most) + (found.Count > most + 1 ? " autres" : " autre") + " : précise le nom ou la ville."));
            else if (found.Count == 0 && !model.CanContinue && model.Busy == null)
                lines.Add(Small(site.Text.Trim().Length < 3 ? "Par exemple « Université de Rennes », « Lyon 2 » ou « INSA »."
                                : "Aucun établissement trouvé. Essaie avec la ville ou le sigle, ou ouvre ton Moodle dans le navigateur, copie l'adresse de la page et colle-la ici."));
            if (found.Count == 0)
                lines.Add(Small("Le pont passe par l'API de l'appli mobile Moodle, comme l'application officielle. La plupart des établissements l'ont activée.")
                    .With(note => note.Margin = new Thickness(0, 12, 0, 0)));
            results.Child = Ui.V(6, lines.ToArray());
        }

        UIElement Folders()
        {
            if (vault.Text != model.VaultName) vault.Text = model.VaultName;
            Node existing = model.Existing, around = model.Around, taken = model.Taken;
            UIElement notice = null;
            if (existing != null && existing["mine"].Bool)
                notice = Ui.Notice(Glyph.Info, "Blue", "Une installation existe déjà dans ce dossier : elle sera mise à jour, avec ses cours et ses réglages.");
            else if (existing != null)
                notice = Ui.Notice(Glyph.Info, "Blue", "Ce PC reprendra les cours, les dossiers, les règles et les corrections de l'autre ordinateur, sans retélécharger ce qui est déjà là. "
                                                       + "Chacun garde ses réglages et son suivi : les deux peuvent continuer à synchroniser.");
            else if (around != null)
                notice = Ui.Notice(Glyph.Warning, "Orange", "Ce dossier est dans " + Short(around["path"].Str) + ", que Moodle Bridge range déjà : tes cours y seraient en double.",
                                   Ui.Button("Choisir " + Path.GetFileName(around["path"].Str), Glyph.Folder, () => model.PickFolder(around["path"].Str)));
            else if (taken != null)
                notice = Ui.Notice(Glyph.Warning, "Orange", "Ce dossier sert déjà à " + SetupModel.Address(taken["site"].Str) + ". Choisis-en un autre, sauf si ton Moodle a seulement changé d'adresse.");
            var cards = new List<UIElement>();
            foreach (string[] choice in model.FolderChoices)
            {
                string path = choice[0];
                bool selected = string.Equals(model.EnvPath, path, StringComparison.OrdinalIgnoreCase);
                cards.Add(Choice(selected, Short(path), choice[1], true, null, () => model.PickFolder(path)));
                if (selected && notice != null) cards.Add(notice);
            }
            cards.Add(Ui.Button("Autre dossier…", Glyph.Folder, PickFolder));
            string warning = model.FolderWarning;

            var extra = new List<UIElement>();
            if (model.VaultOn)
                extra.Add(Ui.H(8, Ui.Text("Sous-dossier", 12, "Fg2").With(t => t.VerticalAlignment = VerticalAlignment.Center), vault));
            if (model.Probe != null && !model.Probe["obsidian"].Bool)
                extra.Add(Small("Obsidian n'est pas installé : ces notes Markdown restent lisibles dans n'importe quel éditeur."));
            return Ui.V(16,
                Title("Où ranger tes cours ?", "Un sous-dossier par cours, créé au premier passage. Les fichiers déjà présents ne sont jamais écrasés."),
                Ui.V(8, cards.ToArray()), warning == null ? null : Ui.Notice(Glyph.Info, "Orange", warning),
                Toggle("Notes Obsidian", "Une page d'accueil, une note par matière, les devoirs, les échéances et les annonces, régénérées à chaque passage, sans IA.",
                       model.VaultOn, on => model.VaultOn = on, extra.ToArray()));
        }

        void PickFolder()
        {
            var window = Window.GetWindow(this);
            string path = FolderDialog.Pick(window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle, "Dossier où ranger tes cours (un sous-dossier par cours)");
            if (path == null) return;
            model.OpenFolder(path);
        }

        UIElement AiPage()
        {
            Button refresh = Ui.Button("Actualiser", Glyph.Refresh, () => model.RefreshEngines(null), "Button", "Revérifier les IA installées et connectées");
            refresh.IsEnabled = model.Busy == null;
            refresh.VerticalAlignment = VerticalAlignment.Center;
            var parts = new List<UIElement>
            {
                Title("Une IA pour ranger ?", "Facultative. Elle range les fichiers ambigus en CM/TD/TP, résume les annonces longues et habille les notes mystère. "
                                              + "Elle passe par ton compte Claude, ChatGPT ou Google, ou par un modèle installé sur ce PC.", refresh),
                model.Console == null ? null : Ui.Notice(Glyph.Terminal, "Blue", model.Console + " : suis les étapes dans la fenêtre qui vient de s'ouvrir. Cette page se mettra à jour toute seule."),
            };
            parts.AddRange(model.Engines.Where(e => e["id"].Str == "none").Select(EngineCard));
            foreach (string[] group in AiTool.Groups)
            {
                List<UIElement> cards = model.Engines.Where(e => e["kind"].Str == group[0]).Select(EngineCard).ToList();
                if (cards.Count > 0) parts.Add(Ui.V(8, new UIElement[] { Ui.Text(group[1], 12.5, "Fg2", true) }.Concat(cards).ToArray()));
            }
            if (model.Engine != "none")
                parts.Add(Ui.V(8, Ui.Text("Rangement des fichiers", 12.5, "Fg2", true),
                    Choice(model.Classify, "Par l'IA, en CM/TD/TP numérotés", null, true, null, () => { model.Classify = true; Build(); }),
                    Choice(!model.Classify, "Par section Moodle", null, true, null, () => { model.Classify = false; Build(); })));
            parts.Add(Ui.V(3, Small("« Installer » lance dans PowerShell la commande officielle de l'outil, affichée avant d'être lancée, puis propose ce qui manque : la connexion ou un premier modèle."),
                           Ui.Button("Quelle IA choisir ?", null, () => Runtime.OpenUrl(AiTool.Docs), "Link")));
            return Ui.V(16, parts.ToArray());
        }

        /// Un outil ; celui qui est choisi montre dessous ses modèles et ses niveaux de raisonnement.
        UIElement EngineCard(Node engine)
        {
            bool selected = model.Engine == engine["id"].Str;
            UIElement card = Choice(selected, engine["label"].Str, engine["hint"].Str, engine["installed"].Bool, AiTool.Chip(engine, model.Models), () => model.Choose(engine));
            Button fix = AiTool.Fix(engine, model.Models, action => model.AiConsole(action, engine));
            if (fix != null)
            {
                fix.VerticalAlignment = VerticalAlignment.Center;
                card = Ui.Line(8, null, card, fix);
            }
            if (!selected) return card;

            var parts = new List<UIElement>();
            List<Node> models = model.Models.Of(engine);
            Node row = models.FirstOrDefault(m => m["id"].Str == model.Model);
            if (models.Count > 0) parts.Add(Field("Modèle", models, model.Model, m => model.PickModel(m)));
            if (row != null && row["reasoning"].List.Count > 0)
            {
                parts.Add(Field("Raisonnement", row["reasoning"].List, model.Reasoning, l => model.Reasoning = l["id"].Str));
                parts.Add(Small("Plus de raisonnement : plus fin, mais plus lent."));
            }
            if (AiTool.LoggedOut(engine))
                parts.Add(Small("Connecte-toi maintenant, ou plus tard dans l'onglet IA du panneau : d'ici là, les fichiers ambigus attendront dans _a_classer."));
            if (AiTool.IsLocal(engine))
            {
                if (models.Count > 0)
                    parts.Add(Ui.Line(10, null, Small("Rien ne quitte ce PC. Le modèle est chargé le temps d'un passage, puis libéré."),
                                      Ui.Button("Ajouter un modèle…", null, () => model.AiConsole("add-model", engine), "Link")));
                else if (model.Models.Known(engine)) parts.Add(Small("Il lui faut un modèle : un petit (3 à 9 milliards de paramètres) suffit pour ranger des fichiers."));
                else if (model.Busy != null) parts.Add(Small(model.Busy));
            }
            if (parts.Count == 0) return card;
            return Ui.V(8, card, Ui.V(8, parts.ToArray()).With(p => p.Margin = new Thickness(39, 0, 0, 4)));
        }

        UIElement Field(string name, List<Node> rows, string selected, Action<Node> choose)
        {
            ComboBox box = AiTool.Picker(name, rows, selected);
            Ui.OnPick(box, index => { choose(rows[index]); Build(); });
            return Ui.Line(9, new UIElement[] { Ui.Text(name, 12.5, "Fg2").With(t => { t.Width = 92; t.VerticalAlignment = VerticalAlignment.Center; }) }, box, null);
        }

        UIElement Login()
        {
            var parts = new List<UIElement>
            {
                Title(model.Renewal == null ? "Connexion à Moodle" : "Reconnecter « " + model.Renewal.EnvName + " »",
                      "Le pont obtient un jeton, comme l'appli mobile, et le range dans le Gestionnaire d'identification de Windows. Ton mot de passe n'est jamais enregistré."),
            };
            if (model.Connected)
                parts.Add(Success(Glyph.Person, Ui.V(1, Ui.Text("Connecté en tant que " + model.ConnectedAs, 13, "Fg", true, true),
                                                     Small(model.Renewal == null ? "Continue pour choisir tes cours." : "La synchronisation reprend.")),
                    model.Launch == null ? null : Ui.Button("Se reconnecter", null, () => { model.Reconnecting = true; Build(); }, "Link").With(b => b.VerticalAlignment = VerticalAlignment.Center)));
            else if (model.Launch != null)
            {
                var methods = new[] { new[] { "browser", "Navigateur" }, new[] { "password", "Identifiant" }, new[] { "key", "Clé" } };
                StackPanel bar = Ui.H(2, methods.Select(m =>
                {
                    bool selected = model.Method == m[0];
                    Button button = Ui.Button(m[1], null, () => { model.Method = m[0]; Build(); }, "Flat");
                    button.Padding = new Thickness(13, 5, 13, 6);
                    if (selected) { button.Background = Theme.Brush("Selected"); button.FontWeight = FontWeights.SemiBold; }
                    AutomationProperties.SetItemStatus(button, selected ? "sélectionné" : "");
                    return (UIElement)button;
                }).ToArray());
                parts.Add(new Border { Child = bar, Background = Theme.Brush("Hover"), CornerRadius = new CornerRadius(7), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left });
                if (model.Reconnecting) parts.Add(Ui.Button("Garder la connexion actuelle", null, () => { model.Reconnecting = false; Build(); }, "Link"));
                parts.Add(model.Method == "password" ? PasswordLogin() : model.Method == "key" ? KeyLogin() : BrowserLogin());
            }
            else if (model.Busy == null)
                // Pont trop ancien pour se connecter depuis la fenêtre : l'ancienne commande, dans le terminal
                parts.Add(model.Renewal != null ? Ui.Button("Ouvrir la connexion dans le terminal…", Glyph.Terminal, () => { model.Close(); model.Renewal.Terminal(); })
                                                : Ui.Button("Réessayer", Glyph.Refresh, model.PrepareLogin));
            return Ui.V(16, parts.ToArray());
        }

        UIElement BrowserLogin()
        {
            Button connect = Ui.Button("Se connecter dans le navigateur", Glyph.Globe, model.OpenBrowser, "Primary");
            connect.IsDefault = true;
            connect.IsEnabled = model.AcceptsLogin;
            connect.Padding = new Thickness(14, 8, 14, 8);
            Button disclose = Ui.Button("Ça ne revient pas ?", help ? Glyph.Up : Glyph.Down, () => { help = !help; Build(); }, "Flat");
            disclose.Margin = new Thickness(-7, 0, 0, 0);
            UIElement manual = null;
            if (help)
            {
                pasted.Width = double.NaN;
                Button paste = Ui.Button("Coller", null, model.PasteFromClipboard, "Button", "Lire l'adresse dans le presse-papiers, puis le vider");
                paste.IsEnabled = model.AcceptsLogin;
                submit = Ui.Button("Valider", null, SubmitPasted);
                manual = Ui.V(9, Small("Si le navigateur ne propose pas d'ouvrir Moodle Bridge (ou ouvre l'appli Moodle officielle) : ouvre ses outils de développement (F12), onglet "
                                       + "Réseau, coche « Conserver le journal », puis reclique sur « Se connecter dans le navigateur ». Tape « token » dans le filtre, clic droit sur la "
                                       + "ligne moodlemobile://token=… › Copier › Copier l'URL, puis « Coller » ici."),
                              Ui.Line(8, null, pasted, Ui.H(8, submit, paste)));
            }
            UIElement view = Ui.V(13, Small("Pour une connexion par la page de ton établissement (CAS, ENT…)."), connect,
                Ui.V(4, Ui.Text("1.  Connecte-toi comme d'habitude."), Ui.Text("2.  Le navigateur demande s'il peut ouvrir Moodle Bridge : accepte."),
                        Ui.Text("3.  Cette fenêtre se met à jour toute seule.")),
                model.WaitingBrowser && model.Busy == null ? Ui.H(10, Ui.Busy(56), Ui.Text("En attente de la réponse du navigateur…", 12.5, "Fg2")) : null, disclose, manual);
            Submittable();
            return view;
        }

        UIElement PasswordLogin()
        {
            submit = Ui.Button("Se connecter", null, () =>
            {
                var request = new Dictionary<string, object> { { "method", "password" }, { "username", user.Text }, { "password", password.Password } };
                password.Clear();
                model.Submit(request, false);
            }, "Primary");
            submit.IsDefault = true;
            StackPanel view = Ui.V(11, Small("Pour un compte propre à Moodle. Si ton établissement a sa propre page de connexion, choisis Navigateur."),
                                   Ui.V(4, Ui.Text("Identifiant Moodle", 12, "Fg2"), user), Ui.V(4, Ui.Text("Mot de passe", 12, "Fg2"), password), submit);
            view.MaxWidth = 380;
            view.HorizontalAlignment = HorizontalAlignment.Left;
            Submittable();
            return view;
        }

        UIElement KeyLogin()
        {
            submit = Ui.Button("Valider", null, () =>
            {
                var request = new Dictionary<string, object> { { "method", "key" }, { "token", key.Password } };
                key.Clear();
                model.Submit(request, false);
            }, "Primary");
            submit.IsDefault = true;
            StackPanel view = Ui.V(11, Small("Sur Moodle : ton profil › Préférences › Clés de sécurité, ligne « Moodle mobile web service ». Copie la clé de 32 caractères."),
                                   Ui.V(4, Ui.Text("Clé", 12, "Fg2"), key), submit);
            view.MaxWidth = 380;
            view.HorizontalAlignment = HorizontalAlignment.Left;
            Submittable();
            return view;
        }

        void SubmitPasted()
        {
            if (pasted.Password == "" || !model.AcceptsLogin) return;
            string text = pasted.Password;
            pasted.Clear();
            model.ReceiveLaunch(text, false);
        }

        void Submittable()
        {
            if (submit == null) return;
            bool filled = model.Method == "password" ? user.Text != "" && password.Password != "" : model.Method == "key" ? key.Password != "" : pasted.Password != "";
            submit.IsEnabled = model.AcceptsLogin && filled;
        }

        UIElement Courses()
        {
            UIElement title = Title("Tes cours", "Décoche ceux à laisser de côté : anciens cours, espaces d'information, cours communs…");
            if (model.Courses.Count == 0) return Ui.V(14, title, model.Busy == null ? Ui.Button("Réessayer", Glyph.Refresh, model.LoadCourses) : null);
            TextBlock count = Ui.Text("", 13, "Fg", true);
            Action update = () =>
            {
                count.Text = (model.Courses.Count(c => !c["ignored"].Bool) - model.Excluded.Count) + " cours suivis sur " + model.Courses.Count;
                Footer();
            };
            var rows = new StackPanel();
            foreach (Node item in model.Courses)
            {
                Node course = item;
                int id = course["id"].Int;
                string name = course["fullname"].Str, code = course["shortname"].Str;
                bool configured = course["configured"].Bool, ignored = course["ignored"].Bool;  // réglé dans la configuration existante, pas ici
                var box = new CheckBox
                {
                    IsChecked = !ignored && !model.Excluded.Contains(id), IsEnabled = !configured, Margin = new Thickness(11, 7, 11, 7),
                    Content = Ui.V(1, Ui.Text(name, 13, "Fg", false, true),
                                   code == null || code == name ? null : Ui.Text(code + (ignored ? " · ignoré" : configured ? " · déjà configuré" : ""), 11.5, "Fg2")),
                };
                AutomationProperties.SetName(box, name);
                Ui.OnToggle(box, on => { if (on) model.Excluded.Remove(id); else model.Excluded.Add(id); update(); });
                if (rows.Children.Count > 0) rows.Children.Add(Ui.Separator(0));
                rows.Children.Add(box);
            }
            Border list = Card(rows);
            list.Padding = new Thickness(0);
            update();
            Button all = Ui.Button("Tout cocher", null, () => { model.Excluded.Clear(); Build(); }, "Link");
            Button none = Ui.Button("Tout décocher", null, () =>
            {
                model.Excluded = new HashSet<int>(model.Courses.Where(c => !c["configured"].Bool).Select(c => c["id"].Int));
                Build();
            }, "Link");
            return Ui.V(14, title,
                Toggle("Ajouter automatiquement les nouveaux cours", "Un cours qui apparaît plus tard sur Moodle est suivi dès la synchronisation qui le découvre. "
                       + "Sinon, l'application te demande s'il faut le suivre.", model.AddNewCourses ?? true, on => model.AddNewCourses = on),
                Ui.Line(0, null, count, Ui.H(14, all, none)), list);
        }

        UIElement Options()
        {
            var interval = new ComboBox { Width = 90, IsEnabled = model.Schedule };
            AutomationProperties.SetName(interval, "Intervalle entre deux passages");
            foreach (int minutes in SetupModel.Intervals) interval.Items.Add(SetupModel.IntervalLabel(minutes));
            interval.SelectedIndex = Array.IndexOf(SetupModel.Intervals, model.Interval);
            interval.SelectionChanged += delegate { model.Interval = SetupModel.Intervals[interval.SelectedIndex]; };
            bool claude = model.HasEngine("claude-cli"), codex = model.HasEngine("codex-cli"), skill = model.SkillClaude || model.SkillCodex;
            UIElement agents = !skill ? null : Ui.H(18, claude ? Agent("Claude Code", model.SkillClaude, on => model.SkillClaude = on) : null,
                                                    codex ? Agent("Codex", model.SkillCodex, on => model.SkillCodex = on) : null);
            return Ui.V(11,
                Title("Derniers réglages", "Tout se change plus tard."),
                Toggle("Synchroniser automatiquement", "Une tâche du Planificateur de tâches de Windows. Un passage manqué (PC éteint ou en veille) est rattrapé au réveil.",
                       model.Schedule, on => model.Schedule = on, Ui.H(9, Ui.Text("Toutes les", 12, "Fg2").With(t => t.VerticalAlignment = VerticalAlignment.Center), interval)),
                Toggle("Première synchronisation tout de suite", "Télécharge les documents des cours suivis : quelques minutes.", model.FirstSync, on => model.FirstSync = on),
                Toggle("Ouvrir Moodle Bridge à l'ouverture de session", "L'icône reste près de l'horloge, derrière la petite flèche.", model.OpenAtLogin, on => model.OpenAtLogin = on),
                !claude && !codex ? null : Toggle("Skill pour ton agent IA", "Claude Code ou Codex sauront lire tes cours, échéances et annonces, et lancer une synchronisation.", skill,
                                                  on => { model.SkillClaude = on && claude; model.SkillCodex = on && codex; }, agents));
        }

        CheckBox Agent(string name, bool on, Action<bool> change)
        {
            var box = new CheckBox { Content = name, IsChecked = on };
            AutomationProperties.SetName(box, name);
            Ui.OnToggle(box, value => { change(value); Build(); });
            return box;
        }

        UIElement Install()
        {
            activity = Ui.Text(lastLine, 12.5);
            return Ui.V(16,
                Title(model.Failed ? "L'installation n'a pas abouti" : "Installation",
                      model.Failed ? "Corrige le problème indiqué en bas, puis réessaie : ce qui est fait est conservé."
                                   : "Configuration, première synchronisation, tâche planifiée. Tu peux fermer cette fenêtre : l'installation continue."),
                model.Failed ? null : Ui.Line(10, new UIElement[] { Ui.Busy(56) }, activity, null), log);
        }

        UIElement Done()
        {
            var table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            table.ColumnDefinitions.Add(new ColumnDefinition());
            Action<string, string> row = (title, value) =>
            {
                TextBlock label = Ui.Text(title, 12.5, "Fg2"), text = Ui.Text(value, 12.5, "Fg", false, true);
                label.Margin = new Thickness(0, 4, 18, 4);
                text.Margin = new Thickness(0, 4, 0, 4);
                foreach (TextBlock cell in new[] { label, text }) { Grid.SetRow(cell, table.RowDefinitions.Count); table.Children.Add(cell); }
                Grid.SetColumn(text, 1);
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            };
            string notes = model.VaultPath, enclosing = model.EnclosingVault;
            row("Tes cours", Short(model.EnvPath));
            if (notes != null) row("Notes Obsidian", Short(notes));
            row("IA", model.EngineSummary);
            row("Synchronisation", model.Schedule ? "toutes les " + SetupModel.IntervalLabel(model.Interval) : "à la demande, depuis le panneau");
            bool obsidian = notes != null && model.Probe != null && model.Probe["obsidian"].Bool;
            TextBlock check = Ui.Icon(Glyph.Ok, 36, "Green");
            check.VerticalAlignment = VerticalAlignment.Top;
            return Ui.V(18,
                Ui.Line(14, new UIElement[] { check }, Title("C'est prêt", "Moodle Bridge veille sur ton Moodle depuis la zone de notification, en bas à droite de l'écran : clique sur la petite "
                    + "flèche ^, puis sur l'icône en forme de toque. Pour la garder toujours visible, fais-la glisser de là vers la barre des tâches."), null),
                Card(table),
                Ui.H(10, Ui.Button("Ouvrir le dossier", Glyph.Folder, () => Runtime.Open(model.EnvPath)),
                         notes == null ? null : Ui.Button("Ouvrir les notes", Glyph.Books, () => { if (!Bridge.OpenInObsidian(Path.Combine(notes, "Accueil.md"))) Runtime.Open(notes); })),
                !obsidian ? null : Small(enclosing != null ? "Les notes sont dans ton coffre Obsidian « " + Path.GetFileName(enclosing.TrimEnd('\\')) + " »."
                                         : "Pour les lire dans Obsidian : « Ouvrir un dossier comme coffre », puis choisis " + Short(model.EnvPath) + "."),
                model.Installed == null || !model.Installed["steps"].Strings.Contains("skill") ? null
                    : Small("Ton agent IA connaît maintenant Moodle Bridge : demande-lui « quoi de neuf sur Moodle ? »."));
        }
    }
}
