// Moodle Bridge — choix de l'IA, commun à la fenêtre d'installation et à l'onglet IA du panneau.
//
// Le pont décrit chaque outil (scripts/mb/ai.py) : présent ou non, connecté ou non, ses modèles et, pour une IA locale,
// les niveaux de raisonnement de chacun. Installer un outil, s'y connecter ou lui ajouter un modèle se fait dans une
// console, où il pose ses propres questions.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MoodleBridge
{
    static class AiTool
    {
        public const string Docs = "https://github.com/ArthurArctique/Moodle-Bridge/blob/main/docs/ia.md";

        /// Groupes d'outils affichés, dans l'ordre : leur sorte (`kind`) et leur titre.
        public static readonly string[][] Groups =
        {
            new[] { "account", "Avec ton compte, sans clé d'API" }, new[] { "local", "Sur ce PC, sans compte" },
        };

        public static bool IsAccount(Node engine) { return engine["kind"].Str == "account"; }
        public static bool IsLocal(Node engine) { return engine["kind"].Str == "local"; }
        public static bool LoggedOut(Node engine) { return IsAccount(engine) && engine["logged_in"].Flag == false; }

        /// État de l'outil en deux mots, null s'il n'y a rien à en dire.
        public static Border Chip(Node engine, AiModels models)
        {
            if (!IsAccount(engine) && !IsLocal(engine)) return null;
            if (!engine["installed"].Bool) return Ui.Chip("non installé", Glyph.Info, "Gray");
            if (IsLocal(engine))
                return !models.Known(engine) ? Ui.Chip("installé", Glyph.Check, "Gray")
                    : models.Of(engine).Count == 0 ? Ui.Chip("aucun modèle", Glyph.Warning, "Orange") : Ui.Chip("prêt", Glyph.Check, "Green");
            bool? connected = engine["logged_in"].Flag;
            return connected == null ? null : connected == true ? Ui.Chip("connecté", Glyph.Check, "Green") : Ui.Chip("non connecté", Glyph.Warning, "Orange");
        }

        /// Bouton de ce qui manque à l'outil (installation, connexion, modèle), null s'il est prêt.
        public static Button Fix(Node engine, AiModels models, Action<string> console)
        {
            string label = engine["label"].Str, command = engine["install_command"].Str;
            if (IsAccount(engine) || IsLocal(engine))
            {
                if (!engine["installed"].Bool)
                    return command == null ? null : Named("Installer", "Installer " + label, () => console("install"), "Lance la commande officielle dans PowerShell :\n" + command);
                if (LoggedOut(engine))
                    return Named("Se connecter…", "Se connecter à " + label, () => console("login"), "Ouvre un terminal pour relier " + label + " à ton compte");
                if (IsLocal(engine) && models.Known(engine) && models.Of(engine).Count == 0)
                    return Named("Ajouter un modèle…", "Ajouter un modèle à " + label, () => console("add-model"), "Choix et téléchargement dans un terminal, avec les écrans de " + label);
            }
            return null;
        }

        static Button Named(string text, string name, Action click, string tip)
        {
            Button button = Ui.Button(text, null, click, "Button", tip);
            AutomationProperties.SetName(button, name);  // plusieurs outils ont le même bouton
            return button;
        }

        /// Installe, connecte ou complète un outil dans une console ; `closed` quand elle se ferme.
        public static void Console(IEnumerable<string> ai, string action, Node engine, Action closed)
        {
            string label = engine["label"].Str;
            Runtime.Terminal(action == "install" ? "installation de " + label : action == "login" ? "connexion à " + label : "nouveau modèle pour " + label,
                             ai.Concat(new[] { action, "--engine", engine["id"].Str }).ToList(), null,
                             "Ferme cette fenêtre : Moodle Bridge se met à jour tout seul.", closed);
        }

        /// Liste déroulante de modèles ou de niveaux de raisonnement ({id, label, hint}).
        public static ComboBox Picker(string name, List<Node> rows, string selected)
        {
            var box = new ComboBox();
            AutomationProperties.SetName(box, name);
            foreach (Node row in rows) box.Items.Add(row["label"].Str + (string.IsNullOrEmpty(row["hint"].Str) ? "" : " — " + row["hint"].Str));
            box.SelectedIndex = rows.FindIndex(r => r["id"].Str == selected);
            return box;
        }

        /// Niveau de raisonnement conseillé par le pont pour un modèle, null s'il n'y en a pas.
        public static string Advised(Node model)
        {
            Node level = model == null ? null : model["reasoning"].List.FirstOrDefault(l => l["advised"].Bool);
            return level == null ? null : level["id"].Str;
        }
    }

    /// Modèles de chaque outil. L'état du pont ne démarre aucun serveur : la liste d'une IA locale arrêtée se lit à part, à
    /// la demande, par `ai models`.
    sealed class AiModels
    {
        readonly Dictionary<string, List<Node>> read = new Dictionary<string, List<Node>>();

        public void Set(string engine, Node answer) { read[engine] = answer["models"].List; }

        public void Forget() { read.Clear(); }

        public bool Known(Node engine) { return engine["models_complete"].Bool || read.ContainsKey(engine["id"].Str); }

        public List<Node> Of(Node engine)
        {
            List<Node> found;
            return !engine["models_complete"].Bool && read.TryGetValue(engine["id"].Str, out found) ? found : engine["models"].List;
        }
    }
}
