// Moodle Bridge — choix de l'IA, commun à la fenêtre d'installation et à l'onglet IA du menu.
//
// Le pont décrit chaque outil (scripts/mb/ai.py) : présent ou non, connecté ou non, ses modèles et, pour une IA locale,
// les niveaux de raisonnement de chacun. Installer un outil, s'y connecter ou lui ajouter un modèle se fait dans le
// Terminal, où il pose ses propres questions.

import AppKit
import SwiftUI

// MARK: - Réponses du pont (`ai status --json`, `ai models --json`, `init --probe`)

struct AiCurrent: Decodable {
    let engine: String
    let label: String
    let local: Bool?
    let model: String?
    let modelIsDefault: Bool
    let reasoning: String?
    let reasoningLabel: String?
}

/// Niveau de raisonnement d'un modèle local ; sans identifiant : celui que le modèle prend par défaut.
struct AiLevel: Decodable, Hashable {
    let id: String?
    let label: String
    let hint: String?
    let advised: Bool?
}

struct AiModel: Decodable, Hashable {
    let id: String?
    let label: String
    let hint: String
    let reasoning: [AiLevel]?

    var levels: [AiLevel] { reasoning ?? [] }

    /// Niveau que le pont conseille pour ranger des fichiers.
    var advised: String? {
        let level = levels.first(where: { $0.advised == true })
        return level?.id
    }
}

struct AiEngine: Decodable, Identifiable, Equatable {
    let id: String
    let label: String
    let hint: String
    let kind: String?  // account, local, command ou none ; absent d'un pont plus ancien
    let path: String?
    let installed: Bool
    let loggedIn: Bool?
    let models: [AiModel]
    let modelsComplete: Bool?
    let installCommand: String?

    var isAccount: Bool { kind == "account" || (kind == nil && ["claude-cli", "codex-cli", "gemini-cli"].contains(id)) }
    var isLocal: Bool { kind == "local" }
    var loggedOut: Bool { isAccount && loggedIn == false }
}

struct AiStatus: Decodable {
    let current: AiCurrent
    let engines: [AiEngine]
}

struct AiModelList: Decodable {
    let engine: String
    let models: [AiModel]
}

/// Modèles de chaque outil. L'état du pont ne démarre aucun serveur : la liste d'une IA locale arrêtée se lit à part, à la
/// demande, par `ai models`.
struct AiModels {
    private var read: [String: [AiModel]] = [:]

    mutating func set(_ list: AiModelList) { read[list.engine] = list.models }

    mutating func forget() { read = [:] }

    func known(_ engine: AiEngine) -> Bool { engine.modelsComplete != false || read[engine.id] != nil }

    func of(_ engine: AiEngine) -> [AiModel] {
        guard engine.modelsComplete == false, let found = read[engine.id] else { return engine.models }
        return found
    }

    /// Ce qui manque à l'outil, nil s'il est prêt.
    func missing(_ engine: AiEngine) -> AiTask? {
        guard engine.isAccount || engine.isLocal else { return nil }
        if !engine.installed { return engine.installCommand == nil ? nil : .install }
        if engine.loggedOut { return .login }
        return engine.isLocal && known(engine) && of(engine).isEmpty ? .addModel : nil
    }
}

// MARK: - Étapes dans le Terminal

/// Étape d'un outil qui pose ses propres questions : `ai install`, `ai login`, `ai add-model`.
enum AiTask: String {
    case install, login
    case addModel = "add-model"

    var button: String {
        switch self {
        case .install: return "Installer"
        case .login: return "Se connecter…"
        case .addModel: return "Ajouter un modèle…"
        }
    }

    func title(_ engine: AiEngine) -> String {
        switch self {
        case .install: return "Installation de \(engine.label)"
        case .login: return "Connexion à \(engine.label)"
        case .addModel: return "Nouveau modèle pour \(engine.label)"
        }
    }

    func help(_ engine: AiEngine) -> String {
        switch self {
        case .install: return "Lance la commande officielle dans le Terminal :\n" + (engine.installCommand ?? "")
        case .login: return "Ouvre le Terminal pour relier \(engine.label) à ton compte"
        case .addModel: return "Choix et téléchargement dans le Terminal, avec les écrans de \(engine.label)"
        }
    }
}

enum AiTerminal {
    static func quote(_ text: String) -> String { "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    /// Ouvre une commande du pont dans le Terminal ; `done` est appelé quand elle est finie ou que sa fenêtre est fermée.
    /// Le script s'efface de lui-même à la fin : c'est sa disparition que l'application attend.
    @MainActor
    static func open(_ argv: [String], title: String, done: @escaping @MainActor () -> Void) throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("moodle-bridge-\(UUID().uuidString).command")
        let command = argv.map(quote).joined(separator: " "), heading = quote("Moodle Bridge — " + title)
        let script = """
        #!/bin/zsh
        file=\(quote(file.path))
        trap 'rm -f "$file"' EXIT
        trap 'exit 1' HUP INT TERM
        clear
        echo \(heading)
        echo
        \(command)
        echo
        read -k 1 "?Appuie sur une touche : Moodle Bridge se met à jour tout seul."
        """
        try script.write(to: file, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
        guard NSWorkspace.shared.open(file) else {
            try? FileManager.default.removeItem(at: file)
            throw SetupError("le Terminal ne s'ouvre pas.")
        }
        Task { @MainActor in
            while FileManager.default.fileExists(atPath: file.path) { try? await Task.sleep(nanoseconds: 700_000_000) }
            done()
        }
    }
}

// MARK: - Vues communes

/// État de l'outil en deux mots.
struct EngineChip: View {
    let engine: AiEngine
    let models: AiModels

    var body: some View {
        if let state { Chip(text: state.0, symbol: state.1, tint: state.2) }
    }

    private var state: (String, String, Color)? {
        guard engine.isAccount || engine.isLocal else { return nil }
        if !engine.installed { return ("non installé", "xmark.circle", .gray) }
        if engine.isLocal {
            if !models.known(engine) { return ("installé", "checkmark.circle", .gray) }
            if models.of(engine).isEmpty { return ("aucun modèle", "exclamationmark.circle", .orange) }
            return ("prêt", "checkmark.circle.fill", .green)
        }
        switch engine.loggedIn {
        case true?: return ("connecté", "checkmark.circle.fill", .green)
        case false?: return ("non connecté", "exclamationmark.circle", .orange)
        default: return nil
        }
    }
}

/// Modèle et, s'il laisse le choix, raisonnement : deux listes alignées.
struct ModelFields: View {
    let models: [AiModel]
    let model: String?
    let reasoning: String?
    let pickModel: (AiModel) -> Void
    let pickLevel: (String?) -> Void

    private var levels: [AiLevel] { models.first(where: { $0.id == model })?.levels ?? [] }

    private var chosenModel: Binding<String?> {
        Binding(get: { model }, set: { id in
            if let found = models.first(where: { $0.id == id }) { pickModel(found) }
        })
    }

    private var chosenLevel: Binding<String?> {
        Binding(get: { reasoning }, set: { id in pickLevel(id) })
    }

    var body: some View {
        Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 8) {
            GridRow {
                Text("Modèle").font(.callout).foregroundStyle(.secondary)
                Picker("Modèle", selection: chosenModel) {
                    ForEach(models, id: \.self) { item in
                        Text(item.hint.isEmpty ? item.label : "\(item.label) — \(item.hint)").tag(item.id)
                    }
                }
                .labelsHidden()
            }
            if !levels.isEmpty {
                GridRow {
                    Text("Raisonnement").font(.callout).foregroundStyle(.secondary)
                    Picker("Raisonnement", selection: chosenLevel) {
                        ForEach(levels, id: \.self) { level in
                            Text(level.hint == nil ? level.label : "\(level.label) — \(level.hint ?? "")").tag(level.id)
                        }
                    }
                    .labelsHidden()
                }
            }
        }
    }
}
