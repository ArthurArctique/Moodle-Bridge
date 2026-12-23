// Moodle Bridge — application de barre des menus du skill moodle-bridge.
//
// Elle lit l'état que le pont réécrit à chaque appel dans ~/Library/Caches/moodle-bridge/<slug>/status.json
// (un dossier par environnement installé) et ne contacte jamais Moodle. « Synchroniser » relance la tâche
// planifiée launchd du pont, qui a déjà les accès nécessaires aux dossiers OneDrive ou iCloud.
//
// La fenêtre d'installation et de reconnexion est dans Setup.swift.
//
// Compilation : moodle_bridge.py menubar install (swiftc, outils en ligne de commande d'Apple, macOS 13+).

import AppKit
import ServiceManagement
import SwiftUI

// MARK: - État écrit par le pont (snapshot.py)

struct Snapshot: Decodable, Identifiable {
    let version: Int
    let generatedAt: Double
    let slug: String
    let envName: String
    let envRoot: String
    let site: String
    let sitename: String?
    let indexPath: String?
    let logPath: String
    let launchdLabel: String
    let scheduleInstalled: Bool
    let intervalMinutes: Int
    let running: Bool
    let pid: Int32?
    let startedAt: Double?
    let lastScheduledAt: Double?
    let lastSync: Double?
    let lastAttempt: Double?
    let lastError: String?
    let lastErrorKind: String?
    let counts: Counts
    let recentFiles: [BridgeFile]
    let inbox: [BridgeFile]
    let zoteroPending: [BridgeFile]
    let upcoming: [Deadline]
    let announcements: [Announcement]
    /// Absent d'un pont plus ancien que l'onglet Essentiel
    let essentials: Essentials?
    let history: [Run]
    let syncArgv: [String]
    let tokenArgv: [String]
    // Absents des états écrits par une version plus ancienne du pont, ou d'une édition sans IA
    let vaultDir: String?
    let ai: AiCurrent?
    let aiArgv: [String]?
    let addNewCourses: Bool?
    let newCourses: [NewCourse]?
    let coursesArgv: [String]?

    var id: String { slug }

    /// Le pont écrit `running` au début d'un passage ; un processus tué ne le remet jamais à faux.
    var isRunning: Bool {
        guard running, let pid else { return false }
        return kill(pid, 0) == 0
    }

    var interval: Double { Double(max(intervalMinutes, 1)) * 60 }

    /// Prochain passage planifié estimé : launchd relance toutes les N minutes depuis son dernier passage.
    func nextRun(after now: Date) -> Double? {
        guard scheduleInstalled, var next = lastScheduledAt ?? lastAttempt else { return nil }
        next += interval
        while next < now.timeIntervalSince1970 - 120 { next += interval }
        return next
    }
}

/// Cours apparu sur Moodle après l'installation.
struct NewCourse: Decodable, Identifiable {
    let id: Int
    let name: String
    /// « waiting » tant que personne n'a répondu, puis « followed » ou « ignored »
    let status: String
    /// Son dossier, s'il est suivi
    let folder: String?

    var isWaiting: Bool { status == "waiting" }
}

struct Counts: Decodable {
    let tracked: Int
    let inbox: Int
    let zoteroPending: Int
}

struct BridgeFile: Decodable, Identifiable {
    let key: String
    let code: String?
    let filename: String
    let status: String?
    let placedAt: Double?
    let path: String?
    let folder: String?
    let moodleUrl: String?
    /// Pourquoi il a fini dans ce dossier (absent des ponts plus anciens)
    let why: String?

    var id: String { key }
}

struct Deadline: Decodable, Identifiable {
    let at: Double
    let code: String?
    let name: String
    let url: String?

    var id: String { "\(at)|\(name)" }
}

struct Announcement: Decodable, Identifiable {
    let at: Double
    let code: String?
    let name: String
    let url: String?
    let attachment: Bool
    /// Résumé du modèle (« modèle »), texte entier s'il est court (« texte ») ou début du texte (« extrait »)
    let summary: String?
    let summaryKind: String?

    var id: String { "\(at)|\(name)" }

    var summarySource: (label: String, symbol: String) {
        switch summaryKind {
        case "modèle": return ("Résumé automatique", "sparkles")
        case "texte": return ("Annonce complète", "text.alignleft")
        default: return ("Début de l'annonce", "text.alignleft")
        }
    }
}

/// « L'essentiel » (essentials.py) ; l'application y ajoute le relevé des notes et les notes à découvrir.
struct Essentials: Decodable {
    let problems: [Problem]
    let week: [EssentialItem]
    let exams: [EssentialItem]
    let changes: [EssentialItem]
    let unconfigured: [String]

    struct Problem: Decodable {
        /// « sync » (dernier passage en échec, déjà dans l'état du pont) ou « classify » (modèle en panne)
        let kind: String
        let message: String
    }
}

/// Une échéance ou une annonce de « L'essentiel ».
struct EssentialItem: Decodable, Identifiable {
    let at: Double
    let code: String?
    let name: String
    let url: String?
    let source: String
    let exam: Bool
    let attachment: Bool?
    let summary: String?
    let summaryKind: String?

    var id: String { "\(source)|\(at)|\(name)" }

    var announcement: Announcement? {
        guard source == "announcement" else { return nil }
        return Announcement(at: at, code: code, name: name, url: url, attachment: attachment ?? false,
                            summary: summary, summaryKind: summaryKind)
    }

    var deadline: Deadline { Deadline(at: at, code: code, name: name, url: url) }
}

struct Run: Decodable, Identifiable {
    let at: Double?
    let ok: Bool
    let error: String?
    let kind: String?
    let new: Int?
    let updated: Int?
    let inbox: Int?
    let zotero: Int?
    let imported: Int?
    let errors: Int?
    let removed: Int?

    var id: String { "\(at ?? 0)|\(ok)" }

    var summary: String {
        if !ok { return error ?? "échec" }
        var parts: [String] = []
        let fresh = (new ?? 0) + (updated ?? 0)
        if fresh > 0 { parts.append(Fmt.plural(fresh, "nouveau fichier", "nouveaux fichiers")) }
        if let n = inbox, n > 0 { parts.append("\(n) à classer") }
        if let n = zotero, n > 0 { parts.append("\(n) pour Zotero") }
        if let n = imported, n > 0 { parts.append(Fmt.plural(n, "importé dans Zotero", "importés dans Zotero")) }
        if let n = removed, n > 0 { parts.append(Fmt.plural(n, "retiré de Moodle", "retirés de Moodle")) }
        if let n = errors, n > 0 { parts.append(Fmt.plural(n, "erreur", "erreurs")) }
        return parts.isEmpty ? "rien de nouveau" : parts.joined(separator: " · ")
    }
}

// MARK: - Notes (notes.py) : la valeur n'y figure qu'une fois la note découverte

struct NotesSnapshot: Decodable {
    let version: Int
    let generatedAt: Double
    let slug: String
    let enabled: Bool
    let intervalMinutes: Int
    let launchdLabel: String
    let scheduleInstalled: Bool
    let running: Bool
    let pid: Int32?
    let lastCheck: Double?
    let lastAttempt: Double?
    let lastError: String?
    let lastErrorKind: String?
    let tracked: Int
    let mysteries: Int
    let grades: [Grade]
    let requestsDir: String
    let checkArgv: [String]

    var isRunning: Bool {
        guard running, let pid else { return false }
        return kill(pid, 0) == 0
    }
}

struct Grade: Decodable, Identifiable {
    let key: String
    let code: String?
    let name: String
    let url: String?
    let status: String
    let event: String
    let detectedAt: Double?
    let revealedAt: Double?
    let emoji: String
    let color: String
    let dot: String
    let teaser: String?
    let grade: String?
    let on20: Double?
    let ratio: Double?
    let percentage: String?
    let feedback: String?
    let previous: String?
    let workbook: String?
    let workbookTone: String?

    var id: String { key }
    var isMystery: Bool { status == "mystery" }

    /// La même note, découverte avec le contenu de son enveloppe.
    func opened(with fields: RevealedFields, at: Double) -> Grade {
        Grade(key: key, code: code, name: name, url: url, status: "revealed", event: event, detectedAt: detectedAt,
              revealedAt: at, emoji: emoji, color: color, dot: dot, teaser: teaser, grade: fields.grade,
              on20: fields.on20, ratio: fields.ratio, percentage: fields.percentage, feedback: fields.feedback,
              previous: fields.previous, workbook: fields.workbook, workbookTone: fields.workbookTone)
    }
}

/// Enveloppes des mystères (notes-sealed.json) : base64, ouvertes seulement au clic sur « Découvrir ».
struct SealedNotes: Decodable {
    let version: Int
    let sealed: [String: String]
}

struct RevealedFields: Decodable {
    let grade: String?
    let on20: Double?
    let ratio: Double?
    let percentage: String?
    let feedback: String?
    let previous: String?
    let workbook: String?
    let workbookTone: String?
}

/// Couleur choisie par le modèle (« #RRGGBB »), et si elle est assez claire pour porter un texte noir.
struct Tint {
    let red: Double, green: Double, blue: Double

    init(hex: String) {
        var value: UInt64 = 0x8E8E93
        let digits = hex.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        if digits.count == 6, let parsed = UInt64(digits, radix: 16) { value = parsed }
        red = Double((value >> 16) & 0xFF) / 255
        green = Double((value >> 8) & 0xFF) / 255
        blue = Double(value & 0xFF) / 255
    }

    var color: Color { Color(red: red, green: green, blue: blue) }
    var isLight: Bool { 0.299 * red + 0.587 * green + 0.114 * blue > 0.68 }
    /// Pour écrire dans cette couleur sur fond clair quand elle est elle-même trop claire.
    var ink: Color { isLight ? Color(red: red * 0.62, green: green * 0.62, blue: blue * 0.62) : color }
}

enum Health {
    case ok, running, late, failing, unknown

    var title: String {
        switch self {
        case .ok: return "À jour"
        case .running: return "Synchronisation en cours…"
        case .late: return "En retard"
        case .failing: return "Dernier passage en échec"
        case .unknown: return "Jamais synchronisé"
        }
    }

    var color: Color {
        switch self {
        case .ok: return .green
        case .running: return .blue
        case .late: return .orange
        case .failing: return .red
        case .unknown: return .gray
        }
    }
}

// MARK: - Formats (français)

enum Fmt {
    private static func formatter(_ format: String) -> DateFormatter {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "fr_FR")
        formatter.dateFormat = format
        return formatter
    }

    static let time = formatter("HH:mm")
    static let day = formatter("EEE d MMM")
    static let dayTime = formatter("EEE d MMM, HH:mm")

    static func date(_ ts: Double) -> Date { Date(timeIntervalSince1970: ts) }

    static func plural(_ count: Int, _ one: String, _ many: String) -> String { "\(count) \(count < 2 ? one : many)" }

    static func decimal(_ value: Double) -> String {
        let formatter = NumberFormatter()
        formatter.locale = Locale(identifier: "fr_FR")
        formatter.maximumFractionDigits = 2
        return formatter.string(from: NSNumber(value: value)) ?? "\(value)"
    }

    static func clock(_ ts: Double) -> String { time.string(from: date(ts)) }

    static func ago(_ ts: Double, now: Date) -> String {
        let seconds = now.timeIntervalSince1970 - ts
        let moment = date(ts)
        if seconds < 60 { return "à l'instant" }
        if seconds < 3600 { return "il y a \(Int(seconds / 60)) min" }
        if seconds < 6 * 3600 { return "il y a \(Int(seconds / 3600)) h" }
        if Calendar.current.isDateInToday(moment) { return "aujourd'hui \(time.string(from: moment))" }
        if Calendar.current.isDateInYesterday(moment) { return "hier \(time.string(from: moment))" }
        return day.string(from: moment)
    }

    static func until(_ ts: Double, now: Date) -> String {
        let seconds = ts - now.timeIntervalSince1970
        if seconds < 0 { return "en cours" }
        if seconds < 3600 { return "dans \(max(Int(seconds / 60), 1)) min" }
        if seconds < 48 * 3600 { return "dans \(Int(seconds / 3600)) h" }
        return "dans \(Int(seconds / 86400)) j"
    }

    static func urgency(_ ts: Double, now: Date) -> Color {
        let seconds = ts - now.timeIntervalSince1970
        if seconds < 24 * 3600 { return .red }
        if seconds < 72 * 3600 { return .orange }
        return .secondary
    }
}

// MARK: - Modèle de l'application

@MainActor
final class Bridge: ObservableObject {
    #if DEMO
    static var root = FileManager.default.temporaryDirectory  // dossier d'état fictif de la démo (menubar/demo)
    #else
    static let root = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Caches/moodle-bridge", isDirectory: true)
    #endif
    static let shared = Bridge()

    @Published private(set) var snapshots: [Snapshot] = []
    @Published private(set) var now = Date()
    @Published private(set) var kicked: [String: Date] = [:]
    @Published var selectedSlug: String?
    @Published var message: String?
    @Published private(set) var launchAtLogin = SMAppService.mainApp.status == .enabled
    @Published private(set) var notesBySlug: [String: NotesSnapshot] = [:]
    @Published private(set) var revealing: [String: Date] = [:]
    @Published private(set) var notesKicked: [String: Date] = [:]
    @Published private(set) var aiStatus: [String: AiStatus] = [:]
    @Published private(set) var aiBusy: Set<String> = []
    @Published private(set) var coursesBusy: Set<String> = []
    @Published private(set) var aiModels = AiModels()
    private var aiRead: [String: Date] = [:]

    private var stamps: [String: Date] = [:]
    private var cache: [String: Snapshot] = [:]
    /// Notes ouvertes dans l'app (« slug|clé » → instant du clic), en attendant que la tâche l'enregistre.
    @Published private(set) var opened: [String: Double] = [:]

    private var notesCache: [String: NotesSnapshot] = [:]
    private var sealedBySlug: [String: [String: String]] = [:]
    private var requestStamps: [String: Date] = [:]
    private var pendingRequests: [String: Int] = [:]
    private var lastKick: [String: Date] = [:]
    private var rekicks: [String: Int] = [:]
    private var fastTimer: Timer?
    private var highlightSince: [String: Double] = [:]
    private var timer: Timer?
    private var ticks = 0
    private let decoder: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }()

    init() {
        reload()
        // Lire un petit fichier toutes les 3 s ne coûte rien et suffit à suivre un passage en direct
        timer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.tick() }
        }
    }

    var current: Snapshot? { snapshots.first { $0.slug == selectedSlug } ?? snapshots.first }

    private func tick() {
        ticks += 1
        reload()
        if ticks % 5 == 0 || snapshots.contains(where: { isBusy($0) }) { now = Date() }
        StatusIcon.shared.show(tooltip)
    }

    /// Fichier relu seulement s'il a changé ; nil s'il est inchangé ou illisible (nouvel essai au prochain tour).
    private func fresh<T: Decodable>(_ type: T.Type, _ file: URL) -> T? {
        guard let stamp = (try? FileManager.default.attributesOfItem(atPath: file.path))?[.modificationDate] as? Date,
              stamps[file.path] != stamp, let data = try? Data(contentsOf: file),
              let value = try? decoder.decode(type, from: data) else { return nil }
        stamps[file.path] = stamp
        return value
    }

    func reload() {
        let fm = FileManager.default
        let dirs = (try? fm.contentsOfDirectory(at: Self.root, includingPropertiesForKeys: nil)) ?? []
        var found: [Snapshot] = []
        var changed = false, notesChanged = false
        for dir in dirs {
            let slug = dir.lastPathComponent
            if let notes = fresh(NotesSnapshot.self, dir.appendingPathComponent("notes.json")) {
                notesCache[slug] = notes
                notesChanged = true
            }
            if let sealed = fresh(SealedNotes.self, dir.appendingPathComponent("notes-sealed.json")) {
                sealedBySlug[slug] = sealed.sealed
                notesChanged = true
            }
            scanRequests(slug: slug, dir: dir.appendingPathComponent("notes-requests", isDirectory: true))
            let file = dir.appendingPathComponent("status.json")
            if let snap = fresh(Snapshot.self, file) {
                cache[slug] = snap
                changed = true
            }
            guard fm.fileExists(atPath: file.path), let snap = cache[slug] else { continue }
            found.append(snap)
            if seenDates[slug] == nil { markSeen(slug) }  // premier lancement : rien de « nouveau »
        }
        if changed || found.count != snapshots.count {
            found.sort { $0.envName.localizedCompare($1.envName) == .orderedAscending }
            snapshots = found
            now = Date()
        }
        for (slug, date) in kicked {
            let snap = cache[slug]
            let started = snap.map { $0.isRunning || ($0.lastAttempt ?? 0) >= date.timeIntervalSince1970 - 5 } ?? false
            if started || Date().timeIntervalSince(date) > 60 { kicked[slug] = nil }
        }
        if notesChanged { notesBySlug = notesCache }
        settleNotes()
    }

    // Notes : mystères, découverte, relevé à la demande

    func notes(for snap: Snapshot) -> NotesSnapshot? { notesBySlug[snap.slug] }

    /// Les notes telles qu'affichées : un mystère ouvert ici est découvert sans attendre la tâche.
    func grades(_ notes: NotesSnapshot) -> [Grade] {
        notes.grades.map { grade in
            guard grade.isMystery, let at = opened[openID(notes.slug, grade.key)],
                  let fields = unseal(notes.slug, grade.key) else { return grade }
            return grade.opened(with: fields, at: at)
        }
    }

    func mysteries(_ notes: NotesSnapshot) -> Int { grades(notes).filter(\.isMystery).count }

    var totalMysteries: Int { snapshots.reduce(0) { $0 + (notesBySlug[$1.slug].map(mysteries) ?? 0) } }

    /// Emoji de la plus récente note encore mystère, affiché dans la barre des menus.
    var mysteryEmoji: String? {
        snapshots.compactMap { snap in notesBySlug[snap.slug].flatMap { grades($0).first(where: \.isMystery) } }
            .first?.emoji
    }

    func notesBusy(_ notes: NotesSnapshot) -> Bool { notes.isRunning || notesKicked[notes.slug] != nil }

    func isOpening(_ grade: Grade, in notes: NotesSnapshot) -> Bool { revealing[openID(notes.slug, grade.key)] != nil }

    /// Une note découverte reste mise en avant un quart d'heure.
    func isFresh(_ grade: Grade) -> Bool {
        guard let at = grade.revealedAt else { return false }
        return now.timeIntervalSince1970 - at < 900
    }

    /// Vrai s'il est apparu un mystère depuis la dernière ouverture du panneau (qui s'ouvre alors sur les notes).
    func consumeNewMysteries() -> Bool {
        let keys = Set(notesBySlug.flatMap { slug, notes in grades(notes).filter(\.isMystery).map { openID(slug, $0.key) } })
        let seen = Set(UserDefaults.standard.stringArray(forKey: "seenMysteries") ?? [])
        UserDefaults.standard.set(Array(keys), forKey: "seenMysteries")
        return !keys.subtracting(seen).isEmpty
    }

    /// « Découvrir » : ouvrir l'enveloppe tout de suite, et déposer la demande pour que la tâche enregistre la
    /// découverte et reporte la note dans le classeur. Sans enveloppe, attendre que la tâche révèle la note.
    func reveal(_ grade: Grade, in notes: NotesSnapshot) {
        let id = openID(notes.slug, grade.key)
        guard revealing[id] == nil, opened[id] == nil else { return }
        message = nil
        let dir = URL(fileURLWithPath: notes.requestsDir, isDirectory: true)
        let file = dir.appendingPathComponent(grade.key.replacingOccurrences(of: "/", with: "-") + ".json")
        do {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            let body = try JSONSerialization.data(withJSONObject: ["key": grade.key,
                                                                   "requested_at": Date().timeIntervalSince1970])
            try body.write(to: file, options: .atomic)
        } catch {
            message = "Découverte impossible : \(error.localizedDescription)"
            return
        }
        revealing[id] = Date()
        if unseal(notes.slug, grade.key) != nil {
            Task {
                // Le temps d'un frisson, puis l'enveloppe s'ouvre
                try? await Task.sleep(nanoseconds: 450_000_000)
                self.opened[id] = Date().timeIntervalSince1970
                self.revealing[id] = nil
                self.now = Date()
            }
        }
        kickNotes(notes)
    }

    func kickNotes(_ notes: NotesSnapshot) {
        notesKicked[notes.slug] = Date()
        lastKick[notes.slug] = Date()
        let job = "gui/\(getuid())/\(notes.launchdLabel)"
        let installed = notes.scheduleInstalled
        let argv = notes.checkArgv
        Task.detached {
            // Tâche déjà en cours : elle traitera la demande avant de finir, inutile d'en lancer une autre
            var ok = installed && Bridge.run(["/bin/launchctl", "kickstart", job], wait: true)
            if !ok && !installed { ok = Bridge.run(argv, wait: false) }
            if !ok && !installed {
                await MainActor.run { self.message = "Impossible de lancer le relevé des notes." }
            }
        }
        // Suivre la tâche de près plutôt qu'au rythme habituel de 3 s
        if fastTimer == nil {
            fastTimer = Timer.scheduledTimer(withTimeInterval: 0.4, repeats: true) { [weak self] _ in
                Task { @MainActor in self?.fastTick() }
            }
        }
    }

    private func fastTick() {
        reload()
        if revealing.isEmpty && notesKicked.isEmpty {
            fastTimer?.invalidate()
            fastTimer = nil
        }
    }

    private func openID(_ slug: String, _ key: String) -> String { "\(slug)|\(key)" }

    private func unseal(_ slug: String, _ key: String) -> RevealedFields? {
        guard let blob = sealedBySlug[slug]?[key], let data = Data(base64Encoded: blob) else { return nil }
        return try? decoder.decode(RevealedFields.self, from: data)
    }

    /// Demandes pas encore traitées par la tâche : après un redémarrage de l'app, la note reste ouverte.
    private func scanRequests(slug: String, dir: URL) {
        let fm = FileManager.default
        let stamp = (try? fm.attributesOfItem(atPath: dir.path))?[.modificationDate] as? Date
        guard requestStamps[slug] != stamp else { return }
        requestStamps[slug] = stamp
        let files = ((try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)) ?? [])
            .filter { $0.pathExtension == "json" }
        pendingRequests[slug] = files.count
        if files.isEmpty { rekicks[slug] = nil }
        for file in files {
            guard let data = try? Data(contentsOf: file),
                  let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let key = body["key"] as? String else { continue }
            let id = openID(slug, key)
            if opened[id] == nil && revealing[id] == nil {
                opened[id] = body["requested_at"] as? Double ?? Date().timeIntervalSince1970
            }
        }
    }

    private func settleNotes() {
        let mysteryIDs = Set(notesBySlug.flatMap { slug, notes in notes.grades.filter(\.isMystery).map { openID(slug, $0.key) } })
        for (id, date) in revealing where opened[id] == nil {
            let slug = String(id.prefix(while: { $0 != "|" }))
            if notesBySlug[slug] != nil && !mysteryIDs.contains(id) {
                revealing[id] = nil  // révélée par la tâche (pas d'enveloppe)
                now = Date()
            } else if Date().timeIntervalSince(date) > 60 {
                revealing[id] = nil
                message = "La note ne s'est pas ouverte : le relevé des notes n'a pas répondu. Réessaie dans un instant."
            }
        }
        // La tâche a enregistré la découverte : la vue fait foi
        for id in opened.keys where !mysteryIDs.contains(id) {
            let slug = String(id.prefix(while: { $0 != "|" }))
            if notesBySlug[slug] != nil { opened[id] = nil }
        }
        for (slug, date) in notesKicked {
            let notes = notesBySlug[slug]
            let done = notes.map { !$0.isRunning && ($0.lastAttempt ?? 0) >= date.timeIntervalSince1970 - 5 } ?? false
            if done || Date().timeIntervalSince(date) > 90 { notesKicked[slug] = nil }
        }
        // Clic arrivé juste quand la tâche finissait (launchd ignore alors la relance) : relancer, de plus en plus
        // espacé si la tâche n'arrive pas à traiter la demande
        for (slug, count) in pendingRequests where count > 0 {
            guard let notes = notesBySlug[slug], notesKicked[slug] == nil, !notes.isRunning else { continue }
            let wait = min(12 * pow(2, Double(rekicks[slug] ?? 0)), 900)
            if Date().timeIntervalSince(lastKick[slug] ?? .distantPast) > wait {
                rekicks[slug, default: 0] += 1
                kickNotes(notes)
            }
        }
    }

    // Documents « nouveaux » : arrivés depuis la dernière ouverture du panneau

    private var seenDates: [String: Double] {
        UserDefaults.standard.dictionary(forKey: "lastSeen") as? [String: Double] ?? [:]
    }

    private func markSeen(_ slug: String) {
        var seen = seenDates
        seen[slug] = Date().timeIntervalSince1970
        UserDefaults.standard.set(seen, forKey: "lastSeen")
    }

    func isNew(_ file: BridgeFile, in snap: Snapshot) -> Bool {
        let since = highlightSince[snap.slug] ?? seenDates[snap.slug] ?? .infinity
        return (file.placedAt ?? 0) > since
    }

    func unread(_ snap: Snapshot) -> Int { snap.recentFiles.filter { isNew($0, in: snap) }.count }

    var totalUnread: Int { snapshots.reduce(0) { $0 + unread($1) } }

    // Annonces lues : celles déjà affichées dans l'onglet Annonces, que son compteur ne compte plus

    private var readNews: [String: [String]] {
        UserDefaults.standard.dictionary(forKey: "readNews") as? [String: [String]] ?? [:]
    }

    func unreadNews(_ snap: Snapshot) -> Int {
        let read = Set(readNews[snap.slug] ?? [])
        return snap.announcements.filter { !read.contains($0.id) }.count
    }

    /// Ne retient que les annonces encore listées : la liste ne couvre que les derniers jours.
    func markNewsRead(_ snap: Snapshot) {
        guard unreadNews(snap) > 0 else { return }
        var read = readNews
        read[snap.slug] = snap.announcements.map(\.id)
        UserDefaults.standard.set(read, forKey: "readNews")
        objectWillChange.send()
    }

    func panelOpened() {
        for snap in snapshots where highlightSince[snap.slug] == nil {
            highlightSince[snap.slug] = seenDates[snap.slug] ?? .infinity
        }
        launchAtLogin = SMAppService.mainApp.status == .enabled
        reload()
        now = Date()
    }

    func panelClosed() {
        for snap in snapshots { markSeen(snap.slug) }
        highlightSince = [:]
        message = nil
        objectWillChange.send()
    }

    // État

    func isBusy(_ snap: Snapshot) -> Bool { snap.isRunning || kicked[snap.slug] != nil }

    /// Problèmes que l'onglet Essentiel signale ; un passage en échec est déjà affiché par l'état du pont.
    func alerts(_ snap: Snapshot) -> [BridgeAlert] {
        var alerts: [BridgeAlert] = []
        if let problem = snap.essentials?.problems.first(where: { $0.kind == "classify" }) {
            alerts.append(BridgeAlert(id: "classify", title: "Classement automatique en panne", message: problem.message,
                                hint: "Les fichiers que les règles ne savent pas ranger attendent dans « À classer ».",
                                action: snap.aiArgv == nil ? nil : ("Vérifier l'IA", .ai)))
        }
        if let notes = notes(for: snap), notes.enabled, let error = notes.lastError {
            alerts.append(BridgeAlert(id: "notes", title: "Relevé des notes en échec", message: error,
                                hint: nil, action: ("Voir les notes", .notes)))
        }
        return alerts
    }

    func health(_ snap: Snapshot) -> Health {
        if isBusy(snap) { return .running }
        if snap.lastError != nil { return .failing }
        guard let last = snap.lastSync else { return .unknown }
        return now.timeIntervalSince1970 - last > snap.interval * 1.25 ? .late : .ok
    }

    var menuSymbol: String {
        guard !snapshots.isEmpty else { return "graduationcap" }
        let states = snapshots.map { health($0) }
        if states.contains(.running) { return "arrow.triangle.2.circlepath" }
        if states.contains(.failing) { return "exclamationmark.triangle" }
        if states.contains(.late) || states.contains(.unknown) { return "clock.badge.exclamationmark" }
        return totalUnread > 0 ? "graduationcap.fill" : "graduationcap"
    }

    /// Infobulle de l'icône : le plus urgent d'abord.
    var tooltip: String {
        guard !snapshots.isEmpty else { return "Moodle Bridge — clique pour installer" }
        let states = snapshots.map { health($0) }
        let worst = [Health.running, .failing, .late, .unknown, .ok].first(where: states.contains) ?? .ok
        var parts = [worst.title.replacingOccurrences(of: "…", with: "")]
        if totalUnread > 0 { parts.append(Fmt.plural(totalUnread, "nouveau document", "nouveaux documents")) }
        if totalMysteries > 0 { parts.append(Fmt.plural(totalMysteries, "note à découvrir", "notes à découvrir")) }
        return "Moodle Bridge — " + parts.joined(separator: " · ")
    }

    // Actions

    func syncNow(_ snap: Snapshot) {
        guard !isBusy(snap) else { return }
        kicked[snap.slug] = Date()
        message = nil
        let job = "gui/\(getuid())/\(snap.launchdLabel)"
        let installed = snap.scheduleInstalled
        let argv = snap.syncArgv
        let slug = snap.slug
        Task.detached {
            var ok = installed && Bridge.run(["/bin/launchctl", "kickstart", job], wait: true)
            // Sans tâche planifiée : lancer le pont directement
            if !ok { ok = Bridge.run(argv, wait: false) }
            if !ok {
                await MainActor.run {
                    self.kicked[slug] = nil
                    self.message = "Impossible de lancer la synchronisation."
                }
            }
        }
    }

    /// Suivre d'office les cours qui apparaissent sur Moodle, à commencer par ceux qui attendent une réponse.
    func addNewCourses(_ snap: Snapshot, _ on: Bool) {
        let waiting = (snap.newCourses ?? []).contains { $0.isWaiting }
        Task {
            guard await setCourses(snap, "--auto", on ? "on" : "off") else { return }
            if on && waiting {
                syncNow(snap)
            } else {
                message = on ? "Un nouveau cours sera ajouté dès la synchronisation qui le découvre."
                    : "Un nouveau cours attendra ta réponse ici, dans Essentiel."
            }
        }
    }

    func follow(_ snap: Snapshot, _ course: NewCourse) {
        Task {
            if await setCourses(snap, "--follow", String(course.id)) { syncNow(snap) }
        }
    }

    func ignore(_ snap: Snapshot, _ course: NewCourse) {
        Task {
            let done = await setCourses(snap, "--ignore", String(course.id))
            if done && !course.isWaiting { message = "Les fichiers déjà rangés restent en place." }
        }
    }

    /// Vrai si le pont a enregistré le réglage ; sinon, `message` dit pourquoi.
    private func setCourses(_ snap: Snapshot, _ option: String, _ value: String) async -> Bool {
        guard let argv = snap.coursesArgv, !coursesBusy.contains(snap.slug) else { return false }
        coursesBusy.insert(snap.slug)
        message = nil
        let result = await Task.detached { BridgeRuntime.execute(argv + [option, value]) }.value
        coursesBusy.remove(snap.slug)
        reload()
        if result.status != 0 { message = Bridge.problem(result.log, "Réglage des cours impossible.") }
        return result.status == 0
    }

    nonisolated static func run(_ argv: [String], wait: Bool) -> Bool {
        guard let program = argv.first else { return false }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: program)
        process.arguments = Array(argv.dropFirst())
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        do { try process.run() } catch { return false }
        guard wait else { return true }
        process.waitUntilExit()
        return process.terminationStatus == 0
    }

    /// Nouveau jeton : la fenêtre de connexion, puis une synchronisation ; le terminal pour un pont trop ancien.
    func renewToken(_ snap: Snapshot) {
        let opened = SetupWindow.shared.renew(snap, done: { [weak self] in self?.syncNow(snap) },
                                              terminal: { [weak self] in self?.renewInTerminal(snap) })
        if !opened { renewInTerminal(snap) }
    }

    /// Ancienne méthode : la commande `token`, interactive, dans un terminal.
    func renewInTerminal(_ snap: Snapshot) {
        let file = Self.root.appendingPathComponent(snap.slug).appendingPathComponent("renouveler-jeton.command")
        let command = snap.tokenArgv.map { "'" + $0.replacingOccurrences(of: "'", with: "'\\''") + "'" }.joined(separator: " ")
        let script = """
        #!/bin/zsh
        clear
        echo "Moodle Bridge — nouveau jeton pour \(snap.envName)"
        echo
        \(command) && \(snap.syncArgv.map { "'" + $0.replacingOccurrences(of: "'", with: "'\\''") + "'" }.joined(separator: " "))
        echo
        read -k 1 "?Appuie sur une touche pour fermer cette fenêtre."
        """
        do {
            try script.write(to: file, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
            NSWorkspace.shared.open(file)
        } catch {
            message = "Commande impossible à préparer : \(error.localizedDescription)"
        }
    }

    // IA : moteur et modèle par défaut (commande `ai` du pont)

    static let aiDocs = "https://github.com/ArthurArctique/Moodle-Bridge/blob/main/docs/ia.md"

    nonisolated static func decodeAI(_ data: Data) -> AiStatus? {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try? decoder.decode(AiStatus.self, from: data)
    }

    /// Une IA s'installe ou se connecte aussi hors d'ici : l'onglet relit un état de plus d'une minute.
    func refreshAI(_ snap: Snapshot) {
        if Date().timeIntervalSince(aiRead[snap.slug] ?? .distantPast) > 60 { loadAI(snap) }
    }

    func loadAI(_ snap: Snapshot, again: Bool = false) {
        if again { aiModels.forget() }
        askAI(snap)
    }

    func setAI(_ snap: Snapshot, engine: String, model: String?, reasoning: String?) {
        askAI(snap) { argv in (Bridge.writeAI(argv, engine: engine, model: model, reasoning: reasoning), nil) }
    }

    /// Choisit une IA, avec son premier modèle et le raisonnement conseillé.
    func chooseAI(_ snap: Snapshot, _ engine: AiEngine) {
        guard aiModels.known(engine) else { return readModels(snap, engine, choose: true) }
        let first = aiModels.of(engine).first
        if first == nil && engine.isLocal {
            message = Self.noModel(engine)
            return
        }
        setAI(snap, engine: engine.id, model: first?.id, reasoning: first?.advised)
    }

    /// Modèles d'une IA locale dont le serveur est arrêté : le pont le démarre, lit la liste, puis l'arrête.
    func readModels(_ snap: Snapshot, _ engine: AiEngine, choose: Bool = false) {
        let id = engine.id, label = engine.label, none = Self.noModel(engine)
        askAI(snap, doing: "Lecture des modèles de \(label)…") { argv in
            let result = BridgeRuntime.execute(argv + ["models", "--engine", id, "--json"])
            guard result.status == 0, let list = try? JSONDecoder().decode(AiModelList.self, from: result.output) else {
                return (Bridge.problem(result.log, "Modèles de \(label) illisibles."), nil)
            }
            guard let first = list.models.first else { return (none, list) }
            guard choose else { return (nil, list) }
            return (Bridge.writeAI(argv, engine: id, model: first.id, reasoning: first.advised), list)
        }
    }

    private static func noModel(_ engine: AiEngine) -> String {
        "\(engine.label) n'a encore aucun modèle : « Ajouter un modèle… » en télécharge un."
    }

    /// Écrit le réglage ; nil si tout va bien, sinon la raison du refus.
    nonisolated private static func writeAI(_ argv: [String], engine: String, model: String?, reasoning: String?) -> String? {
        var command = argv + ["set", "--engine", engine, "--json"]
        if let model { command += ["--model", model] }
        if let reasoning { command += ["--reasoning", reasoning] }
        let result = BridgeRuntime.execute(command)
        return result.status == 0 ? nil : problem(result.log, "Réglage refusé : essaie « Dans le terminal… ».")
    }

    /// Dernière ligne d'erreur du pont, déjà écrite pour l'utilisateur.
    nonisolated private static func problem(_ log: [String], _ unknown: String) -> String {
        guard let line = log.last(where: { !$0.trimmingCharacters(in: .whitespaces).isEmpty }) else { return unknown }
        return line.hasPrefix("IA : ") ? String(line.dropFirst(5)) : line
    }

    /// État des IA, quelques secondes : la commande interroge chaque outil. `first` passe avant (réglage à écrire, liste à
    /// lire), hors du fil de l'interface ; il renvoie un message pour l'utilisateur et la liste lue, s'il y en a.
    private func askAI(_ snap: Snapshot, doing: String? = nil,
                       first: (@Sendable ([String]) -> (said: String?, list: AiModelList?))? = nil) {
        guard let argv = snap.aiArgv, !aiBusy.contains(snap.slug) else { return }
        aiBusy.insert(snap.slug)
        if first != nil { message = doing }
        let slug = snap.slug
        Task.detached {
            let answer = first?(argv)
            let status = Bridge.decodeAI(BridgeRuntime.execute(argv + ["status", "--json"]).output)
            await MainActor.run {
                self.aiBusy.remove(slug)
                if let list = answer?.list { self.aiModels.set(list) }
                if let status {
                    self.aiStatus[slug] = status
                    self.aiRead[slug] = Date()
                }
                if let said = answer?.said {
                    self.message = said
                } else if status == nil {
                    self.message = "État de l'IA illisible."
                } else if answer != nil {
                    self.message = nil
                }
            }
        }
    }

    func testAI(_ snap: Snapshot) {
        guard let argv = snap.aiArgv, !aiBusy.contains(snap.slug) else { return }
        aiBusy.insert(snap.slug)
        let local = (aiStatus[snap.slug]?.current ?? snap.ai)?.local == true
        message = local ? "Essai en cours : le chargement d'un gros modèle peut prendre quelques minutes…" : "Essai en cours…"
        let slug = snap.slug
        Task.detached {
            let result = BridgeRuntime.execute(argv + ["test", "--json"])
            let answer = (try? JSONSerialization.jsonObject(with: result.output)) as? [String: Any]
            let text = (answer?["message"] as? String) ?? "Essai impossible."
            await MainActor.run {
                self.aiBusy.remove(slug)
                self.message = (result.status == 0 ? "✓ " : "✗ ") + text
            }
        }
    }

    /// Installe un outil, s'y connecte ou lui ajoute un modèle ; sans outil, choix pas à pas. Dans le Terminal, l'onglet
    /// suit à la fin.
    func aiInTerminal(_ snap: Snapshot, _ task: AiTask? = nil, _ engine: AiEngine? = nil) {
        guard var argv = snap.aiArgv else { return }
        var title = "choix de l'IA pour \(snap.envName)"
        if let task, let engine {
            argv += [task.rawValue, "--engine", engine.id]
            title = task.title(engine)
        }
        do {
            try AiTerminal.open(argv, title: title) { [weak self] in
                guard let self else { return }
                if let engine, task == .addModel {
                    self.aiModels.forget()
                    self.readModels(snap, engine)
                } else {
                    self.loadAI(snap, again: true)
                }
            }
        } catch {
            message = "Commande impossible à préparer : \(error.localizedDescription)"
        }
    }

    /// Types que macOS lancerait au lieu de les afficher, ou qui mènent ailleurs ; et applications qui exécutent ce qu'on
    /// leur donne. Un clic montre alors le fichier dans le Finder.
    private static let runnable: Set = ["app", "command", "tool", "terminal", "workflow", "action", "jar", "pkg", "mpkg",
                                        "mobileconfig", "prefpane", "webloc", "inetloc", "fileloc", "url"]
    private static let runners: Set = ["com.apple.Terminal", "com.googlecode.iterm2", "org.python.PythonLauncher"]

    static func opens(_ url: URL) -> Bool {
        guard !runnable.contains(url.pathExtension.lowercased()),
              let app = NSWorkspace.shared.urlForApplication(toOpen: url) else { return false }
        return !runners.contains(Bundle(url: app)?.bundleIdentifier ?? "")
    }

    func open(_ file: BridgeFile) {
        guard let path = file.path else { return openURL(file.moodleUrl) }
        let url = URL(fileURLWithPath: path)
        if !FileManager.default.fileExists(atPath: path) {
            message = "Fichier introuvable (déplacé ?) : le prochain passage le retrouvera."
        } else if !Self.opens(url) || !NSWorkspace.shared.open(url) {
            reveal(file)
        }
    }

    func reveal(_ file: BridgeFile) {
        guard let path = file.path else { return }
        if FileManager.default.fileExists(atPath: path) {
            NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: path)])
        } else {
            NSWorkspace.shared.open(URL(fileURLWithPath: path).deletingLastPathComponent())
        }
    }

    /// Adresse web seulement : les liens viennent de Moodle, jamais de programme ni de fichier à lancer.
    func openURL(_ string: String?) {
        guard let string, let url = URL(string: string), ["http", "https"].contains(url.scheme?.lowercased()) else { return }
        NSWorkspace.shared.open(url)
    }

    func openIndex(_ snap: Snapshot) {
        guard let path = snap.indexPath else { return }
        guard FileManager.default.fileExists(atPath: path) else {
            message = "La note d'accueil n'existe pas encore : lance une synchronisation."
            return
        }
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "/-._~")
        let obsidian = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "md.obsidian") != nil
        if obsidian, Self.obsidianKnows(path),
           let encoded = path.addingPercentEncoding(withAllowedCharacters: allowed),
           let url = URL(string: "obsidian://open?path=\(encoded)") {
            NSWorkspace.shared.open(url)
        } else {
            NSWorkspace.shared.open(URL(fileURLWithPath: path))
            if obsidian, let dir = snap.vaultDir {
                message = "Pour le lire dans Obsidian : « Ouvrir un dossier comme coffre » et choisir \(dir)."
            }
        }
    }

    /// Vrai si le fichier est dans un coffre qu'Obsidian connaît (sinon obsidian:// afficherait une erreur).
    static func obsidianKnows(_ path: String) -> Bool {
        let file = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/obsidian/obsidian.json")
        guard let data = try? Data(contentsOf: file),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let vaults = json["vaults"] as? [String: [String: Any]] else { return false }
        return vaults.values.contains { vault in
            guard let root = vault["path"] as? String else { return false }
            return path.hasPrefix(root.hasSuffix("/") ? root : root + "/")
        }
    }

    func openFolder(_ snap: Snapshot) {
        if !NSWorkspace.shared.open(URL(fileURLWithPath: snap.envRoot)) { message = "Dossier des cours introuvable." }
    }

    func openLog(_ snap: Snapshot) {
        if !NSWorkspace.shared.open(URL(fileURLWithPath: snap.logPath)) { message = "Aucun journal pour l'instant." }
    }

    func setLaunchAtLogin(_ enabled: Bool) {
        do {
            if enabled { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            message = "Ouverture à la connexion : \(error.localizedDescription)"
        }
        if SMAppService.mainApp.status == .requiresApproval {
            message = "À autoriser dans Réglages Système › Général › Ouverture."
            SMAppService.openSystemSettingsLoginItems()
        }
        launchAtLogin = SMAppService.mainApp.status == .enabled
    }
}

// MARK: - Application

#if !DEMO  // la démo du README a son propre point d'entrée
@main
#endif
struct MoodleBridgeApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @StateObject private var bridge = Bridge.shared

    var body: some Scene {
        MenuBarExtra {
            PanelView().environmentObject(bridge)
        } label: {
            MenuBarLabel().environmentObject(bridge)
        }
        .menuBarExtraStyle(.window)
    }
}

struct MenuBarLabel: View {
    @EnvironmentObject var bridge: Bridge

    var body: some View {
        let unread = bridge.totalUnread
        let mysteries = bridge.totalMysteries
        HStack(spacing: 3) {
            Image(nsImage: Self.symbol(bridge.menuSymbol))
            if unread > 0 { Text("\(unread)") }
            // Une note attend d'être découverte : son emoji, sans rien dire de la valeur
            if let emoji = bridge.mysteryEmoji { Text(mysteries > 1 ? "\(emoji)\(mysteries)" : emoji) }
        }
    }

    // Le nom que l'icône donne aux gestionnaires de barre des menus (Thaw, Bartender…). Sans lui, macOS
    // prend le nom du symbole, qui change avec l'état, et l'icône passe pour une nouvelle à chaque fois.
    // .accessibilityLabel ne suffit pas : la barre des menus ne garde que l'image et le texte.
    static func symbol(_ name: String) -> NSImage {
        NSImage(systemSymbolName: name, accessibilityDescription: "Moodle Bridge") ?? NSImage()
    }
}

/// L'infobulle de l'icône et son menu du clic droit, que `MenuBarExtra` ne propose pas.
@MainActor
final class StatusIcon: NSObject {
    static let shared = StatusIcon()
    private var monitor: Any?

    func start() {
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.rightMouseDown, .leftMouseDown]) { event in
            guard event.type == .rightMouseDown || event.modifierFlags.contains(.control),
                  let button = Self.button(in: event.window) else { return event }
            self.menu().popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.maxY + 6), in: button)
            return nil
        }
    }

    func show(_ tooltip: String) {
        for window in NSApp.windows {
            if let button = Self.button(in: window), button.toolTip != tooltip { button.toolTip = tooltip }
        }
    }

    /// Le bouton de l'icône, si la fenêtre est la sienne.
    private static func button(in window: NSWindow?) -> NSStatusBarButton? {
        func find(_ view: NSView?) -> NSStatusBarButton? {
            guard let view else { return nil }
            return view as? NSStatusBarButton ?? view.subviews.lazy.compactMap(find).first
        }
        return find(window?.contentView)
    }

    private func menu() -> NSMenu {
        let bridge = Bridge.shared, menu = NSMenu()
        menu.autoenablesItems = false
        func add(_ title: String, _ action: Selector) -> NSMenuItem {
            let item = menu.addItem(withTitle: title, action: action, keyEquivalent: "")
            item.target = self
            return item
        }
        add("Synchroniser maintenant", #selector(sync)).isEnabled = bridge.current.map { !bridge.isBusy($0) } ?? false
        menu.addItem(.separator())
        _ = add("Ajouter un Moodle…", #selector(install))
        add("Ouvrir à la connexion", #selector(login)).state = SMAppService.mainApp.status == .enabled ? .on : .off
        menu.addItem(.separator())
        _ = add("Quitter Moodle Bridge", #selector(quit))
        return menu
    }

    @objc private func sync() { if let snap = Bridge.shared.current { Bridge.shared.syncNow(snap) } }
    @objc private func install() { SetupWindow.shared.show() }
    @objc private func login() { Bridge.shared.setLaunchAtLogin(SMAppService.mainApp.status != .enabled) }
    @objc private func quit() { NSApp.terminate(nil) }
}

enum Tab: String, CaseIterable, Identifiable {
    case essentials, files, upcoming, news, notes, runs, ai

    var id: String { rawValue }

    var title: String {
        switch self {
        case .essentials: return "Essentiel"
        case .files: return "Documents"
        case .upcoming: return "À venir"
        case .news: return "Annonces"
        case .notes: return "Notes"
        case .runs: return "Passages"
        case .ai: return "IA"
        }
    }

    var symbol: String {
        switch self {
        case .essentials: return "house.fill"
        case .files: return "doc.on.doc"
        case .upcoming: return "calendar"
        case .news: return "megaphone"
        case .notes: return "graduationcap"
        case .runs: return "clock.arrow.circlepath"
        case .ai: return "sparkles"
        }
    }

    /// Niveau de compacité de la barre à partir duquel l'onglet n'affiche plus que son icône, sauf s'il est ouvert : sept
    /// titres et leurs compteurs ne tiennent pas toujours dans la largeur du panneau.
    var iconLevel: Int {
        switch self {
        case .essentials: return 3
        case .runs, .ai: return 1
        default: return 2
        }
    }

    /// Badge en couleur pour ce qui attend une action ; gris pour un simple décompte.
    var badge: Color? {
        switch self {
        case .essentials: return .orange
        case .files: return .blue
        case .notes: return .pink
        default: return nil
        }
    }
}

/// Onglets compacts : un sélecteur segmenté système ne rétrécit pas et déborderait du panneau.
struct TabBar: View {
    @EnvironmentObject var bridge: Bridge
    @Binding var selection: Tab
    let snap: Snapshot

    var body: some View {
        // La plus lisible des barres qui tient : titres, puis Passages et IA en icônes, puis tout sauf l'onglet ouvert
        ViewThatFits(in: .horizontal) {
            bar(level: 0)
            bar(level: 1)
            bar(level: 2)
            bar(level: 3)
        }
    }

    private func bar(level: Int) -> some View {
        HStack(spacing: 2) {
            ForEach(Tab.allCases.filter { $0 != .ai || snap.aiArgv != nil }) { tab in
                let icon = tab.iconLevel <= level && tab != selection
                Button { selection = tab } label: {
                    HStack(spacing: 4) {
                        if icon {
                            Image(systemName: tab.symbol).accessibilityLabel(tab.title)
                        } else {
                            Text(tab.title).lineLimit(1)
                        }
                        if let count = count(tab), count > 0 {
                            Text("\(count)")
                                .font(.caption2.weight(.semibold).monospacedDigit())
                                .foregroundStyle(tab.badge == nil ? Color.primary : Color.white)
                                .padding(.horizontal, 5)
                                .padding(.vertical, 1)
                                .background(Capsule().fill(tab.badge ?? Color.primary.opacity(0.12)))
                        }
                    }
                    .font(.callout.weight(selection == tab ? .semibold : .regular))
                    // Chaque onglet garde la largeur de son titre et de son compteur, le reste se partage :
                    // à parts égales, « Documents 3 » serait tronqué
                    .fixedSize()
                    .padding(.horizontal, 3)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 5)
                    .background(RoundedRectangle(cornerRadius: 6).fill(selection == tab ? Color.primary.opacity(0.1) : .clear))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(icon ? tab.title : "")
            }
        }
        .padding(2)
        .background(RoundedRectangle(cornerRadius: 8).fill(Color.primary.opacity(0.04)))
    }

    private func count(_ tab: Tab) -> Int? {
        switch tab {
        case .essentials: return bridge.alerts(snap).count + (snap.newCourses ?? []).filter { $0.isWaiting }.count
        case .files: return bridge.unread(snap)
        case .upcoming: return snap.upcoming.filter { $0.at >= bridge.now.timeIntervalSince1970 - 3600 }.count
        case .news: return bridge.unreadNews(snap)
        case .notes: return bridge.notes(for: snap).map(bridge.mysteries)
        case .runs, .ai: return nil
        }
    }
}

struct PanelView: View {
    @EnvironmentObject var bridge: Bridge
    @AppStorage("tab") private var chosen = Tab.essentials

    /// Sans IA dans cette édition du pont, l'onglet choisi ailleurs n'existe pas ici.
    private var tab: Tab { chosen == .ai && bridge.current?.aiArgv == nil ? .essentials : chosen }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let snap = bridge.current {
                Header(snap: snap)
                if bridge.snapshots.count > 1 {
                    Picker("Environnement", selection: $bridge.selectedSlug) {
                        ForEach(bridge.snapshots) { Text($0.envName).tag(Optional($0.slug)) }
                    }
                    .labelsHidden()
                }
                StatusCard(snap: snap)
                TabBar(selection: Binding(get: { tab }, set: { chosen = $0 }), snap: snap)
                ScrollView {
                    Group {
                        switch tab {
                        case .essentials: EssentialsView(snap: snap, tab: $chosen)
                        case .files: FilesList(snap: snap)
                        case .upcoming: DeadlinesList(snap: snap)
                        case .news: AnnouncementsList(snap: snap)
                        case .notes: NotesList(snap: snap)
                        case .runs: RunsList(snap: snap)
                        case .ai: AiPanel(snap: snap)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(height: 290)
                if let message = bridge.message {
                    Text(message).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                Divider()
                Footer(snap: snap)
            } else {
                EmptyState()
            }
        }
        .padding(14)
        .frame(width: 440)
        .onAppear { opened() }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didBecomeKeyNotification)) { _ in
            opened()
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didResignKeyNotification)) { _ in
            bridge.panelClosed()
        }
    }

    private func opened() {
        bridge.panelOpened()
        if bridge.consumeNewMysteries() { chosen = .notes }
        if tab == .ai, let snap = bridge.current { bridge.refreshAI(snap) }
    }
}

struct Header: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "graduationcap.fill")
                .font(.title2)
                .foregroundStyle(.tint)
            VStack(alignment: .leading, spacing: 1) {
                Text("Moodle").font(.headline)
                Text(snap.envName + (snap.sitename.map { " · \($0)" } ?? ""))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Spacer()
            Button {
                bridge.syncNow(snap)
            } label: {
                Label("Synchroniser", systemImage: "arrow.triangle.2.circlepath")
            }
            .disabled(bridge.isBusy(snap))
            .help("Lancer un passage maintenant, sans attendre le prochain")
        }
    }
}

struct StatusCard: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        let health = bridge.health(snap)
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 6) {
                Circle().fill(health.color).frame(width: 8, height: 8)
                Text(health.title).font(.subheadline.weight(.semibold))
                Spacer()
                if let last = snap.lastSync, health != .ok {
                    Text("dernier succès \(Fmt.ago(last, now: bridge.now))")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            Journey(snap: snap, health: health, now: bridge.now)
            if health == .failing, let error = snap.lastError {
                VStack(alignment: .leading, spacing: 6) {
                    Text(error)
                        .font(.caption)
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                    if snap.lastErrorKind == "token" {
                        Button("Renouveler le jeton…") { bridge.renewToken(snap) }
                            .controlSize(.small)
                    } else if snap.lastErrorKind == "network" {
                        Text("Rien à faire : le pont réessaiera au prochain passage.")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                    }
                }
                .padding(8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(RoundedRectangle(cornerRadius: 7).fill(Color.red.opacity(0.09)))
            }
            HStack(spacing: 6) {
                Chip(text: Fmt.plural(snap.counts.tracked, "fichier suivi", "fichiers suivis"), symbol: "doc.on.doc", tint: .secondary)
                if snap.counts.inbox > 0 {
                    Chip(text: "\(snap.counts.inbox) à classer", symbol: "tray", tint: .orange)
                }
                if snap.counts.zoteroPending > 0 {
                    Chip(text: "\(snap.counts.zoteroPending) pour Zotero", symbol: "books.vertical", tint: .purple)
                }
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 10).fill(Color.primary.opacity(0.05)))
    }
}

/// Le trajet entre deux passages, façon écran de train : dernier arrêt, position, prochain arrêt.
struct Journey: View {
    let snap: Snapshot
    let health: Health
    let now: Date

    var body: some View {
        let last = snap.lastAttempt
        let next = snap.nextRun(after: now)
        VStack(spacing: 4) {
            if health == .running {
                ProgressView().progressViewStyle(.linear)
            } else {
                track(progress: progress(last: last, next: next))
            }
            HStack(alignment: .top) {
                stop(title: "Dernier passage", time: last.map(Fmt.clock) ?? "—",
                     detail: last.map { Fmt.ago($0, now: now) }, color: health == .failing ? .red : .primary)
                Spacer()
                if health == .running {
                    Text(snap.startedAt.map { "depuis \(max(Int(now.timeIntervalSince1970 - $0), 0)) s" } ?? "démarrage…")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Spacer()
                }
                stop(title: "Prochain", time: next.map { "vers " + Fmt.clock($0) } ?? "manuel",
                     detail: next.map { Fmt.until($0, now: now) } ?? "pas de tâche planifiée",
                     color: .primary, trailing: true)
            }
        }
    }

    private func progress(last: Double?, next: Double?) -> Double {
        guard let last, let next, next > last else { return 0 }
        return min(max((now.timeIntervalSince1970 - last) / (next - last), 0), 1)
    }

    private func track(progress: Double) -> some View {
        GeometryReader { geo in
            let width = geo.size.width
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.12)).frame(height: 4)
                Capsule().fill(health.color.opacity(0.8)).frame(width: max(width * progress, 4), height: 4)
                Circle().fill(health.color).frame(width: 9, height: 9)
                Circle().strokeBorder(Color.primary.opacity(0.35), lineWidth: 1.5)
                    .frame(width: 9, height: 9)
                    .offset(x: width - 9)
                Image(systemName: "tram.fill")
                    .font(.system(size: 11))
                    .foregroundStyle(health.color)
                    .offset(x: min(max(width * progress - 6, 0), width - 14), y: -9)
            }
            .frame(height: 14, alignment: .bottom)
        }
        .frame(height: 16)
    }

    private func stop(title: String, time: String, detail: String?, color: Color, trailing: Bool = false) -> some View {
        VStack(alignment: trailing ? .trailing : .leading, spacing: 0) {
            Text(title).font(.caption2).foregroundStyle(.secondary)
            Text(time).font(.callout.monospacedDigit().weight(.medium)).foregroundStyle(color)
            if let detail { Text(detail).font(.caption2).foregroundStyle(.secondary) }
        }
    }
}

struct Chip: View {
    let text: String
    let symbol: String
    let tint: Color

    var body: some View {
        Label(text, systemImage: symbol)
            .font(.caption)
            .foregroundStyle(tint)
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(Capsule().fill(tint.opacity(0.12)))
    }
}

struct CodeBadge: View {
    let code: String?
    // Pas de rouge : il est réservé aux erreurs et aux échéances proches
    private static let palette: [Color] = [.blue, .green, .orange, .pink, .purple, .teal, .indigo, .brown, .mint, .cyan]

    var body: some View {
        let text = code ?? "?"
        // Couleur stable d'un lancement à l'autre (hashValue est aléatoire)
        let color = Self.palette[text.unicodeScalars.reduce(0) { $0 + Int($1.value) } % Self.palette.count]
        Text(text)
            .font(.caption2.monospaced().weight(.bold))
            .foregroundStyle(color)
            .lineLimit(1)
            .padding(.horizontal, 5)
            .padding(.vertical, 2)
            .frame(minWidth: 46)
            .background(RoundedRectangle(cornerRadius: 4).fill(color.opacity(0.14)))
    }
}

struct RowButton<Content: View>: View {
    let action: () -> Void
    @ViewBuilder let content: () -> Content
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            content()
                .padding(.vertical, 5)
                .padding(.horizontal, 6)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(RoundedRectangle(cornerRadius: 6).fill(hover ? Color.primary.opacity(0.07) : .clear))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
    }
}

struct FilesList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        let pending = snap.inbox + snap.zoteroPending
        let pendingKeys = Set(pending.map(\.key))
        let recent = snap.recentFiles.filter { !pendingKeys.contains($0.key) }
        LazyVStack(alignment: .leading, spacing: 1) {
            ForEach(pending) { FileRow(snap: snap, file: $0) }
            if !pending.isEmpty && !recent.isEmpty { Divider().padding(.vertical, 4) }
            ForEach(recent) { FileRow(snap: snap, file: $0) }
            if pending.isEmpty && recent.isEmpty {
                Placeholder(text: "Aucun document arrivé depuis l'installation.")
            }
        }
    }
}

struct FileRow: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot
    let file: BridgeFile
    @State private var hover = false

    var body: some View {
        RowButton(action: { bridge.open(file) }) {
            HStack(alignment: .top, spacing: 8) {
                CodeBadge(code: file.code)
                VStack(alignment: .leading, spacing: 1) {
                    Text(file.filename).font(.callout).lineLimit(1).truncationMode(.middle)
                    // Tronqué au milieu : le dossier de départ et le dossier final restent lisibles
                    Label {
                        Text(destination).lineLimit(1).truncationMode(.middle)
                    } icon: {
                        Image(systemName: destinationIcon)
                    }
                    .labelStyle(DestinationLabelStyle())
                    .font(.caption)
                    .foregroundStyle(destinationColor)
                }
                Spacer(minLength: 4)
                VStack(alignment: .trailing, spacing: 1) {
                    if bridge.isNew(file, in: snap) {
                        Text("nouveau").font(.caption2.weight(.bold)).foregroundStyle(.blue)
                    }
                    if let placed = file.placedAt {
                        Text(Fmt.ago(placed, now: bridge.now)).font(.caption2).foregroundStyle(.secondary)
                    }
                }
                .opacity(canReveal && hover ? 0 : 1)
            }
        }
        // Au survol, la date laisse la place au Finder
        .overlay(alignment: .trailing) {
            if canReveal && hover {
                Button { bridge.reveal(file) } label: {
                    Image(systemName: "folder").font(.callout).frame(width: 26, height: 22).contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .help("Afficher dans le Finder")
                .padding(.trailing, 4)
            }
        }
        .onHover { hover = $0 }
        .contextMenu {
            Button("Ouvrir") { bridge.open(file) }
            if canReveal { Button("Afficher dans le Finder") { bridge.reveal(file) } }
            if file.moodleUrl != nil { Button("Ouvrir sur Moodle") { bridge.openURL(file.moodleUrl) } }
        }
        .help(tooltip)
    }

    private var canReveal: Bool { file.path != nil && file.status != "zotero_pending" && file.status != "in_zotero" }

    /// « Matieres › GNF › TD › TD02 » plutôt que « Matieres/GNF/TD/TD02 »
    private var crumbs: String {
        (file.folder ?? "").split(separator: "/").joined(separator: " › ")
    }

    private var destination: String {
        switch file.status {
        case "inbox": return "à classer · \(crumbs)"
        case "zotero_pending": return "à importer dans Zotero"
        case "in_zotero": return "dans Zotero"
        default: return crumbs
        }
    }

    private var destinationIcon: String {
        switch file.status {
        case "inbox": return "tray"
        case "zotero_pending", "in_zotero": return "books.vertical"
        default: return "folder"
        }
    }

    private var destinationColor: Color {
        switch file.status {
        case "inbox": return .orange
        case "zotero_pending", "in_zotero": return .purple
        default: return .secondary
        }
    }

    private var tooltip: String {
        [file.path ?? file.filename, file.why.map { "Rangé ici : \($0)." }].compactMap { $0 }.joined(separator: "\n")
    }
}

/// Icône et texte serrés, l'icône alignée sur la première ligne
struct DestinationLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 3) {
            configuration.icon.imageScale(.small)
            configuration.title
        }
    }
}

struct BridgeAlert: Identifiable {
    let id: String
    let title: String
    let message: String
    let hint: String?
    let action: (label: String, tab: Tab)?
}

/// Premier onglet : problèmes, notes à découvrir, nouveaux cours, changements annoncés, la semaine, les examens. Les
/// fichiers à classer ou pour Zotero n'y figurent pas : l'état du pont, juste au-dessus, les affiche déjà.
struct EssentialsView: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot
    @Binding var tab: Tab
    @State private var expanded: Set<String> = []

    var body: some View {
        let now = bridge.now.timeIntervalSince1970
        let data = snap.essentials
        let week = (data?.week ?? []).filter { $0.at >= now - 3600 }
        let exams = (data?.exams ?? []).filter { $0.source == "announcement" || $0.at >= now - 3600 }
        let changes = data?.changes ?? []
        let alerts = bridge.alerts(snap)
        let todo = todo(data)
        let courses = snap.newCourses ?? []
        let nothingToDo = alerts.isEmpty && todo.isEmpty && courses.isEmpty
        LazyVStack(alignment: .leading, spacing: 10) {
            if data == nil {
                Placeholder(text: "Résumé indisponible : il apparaîtra après le prochain passage.")
            } else if nothingToDo && week.isEmpty && exams.isEmpty && changes.isEmpty
                        && snap.counts.inbox + snap.counts.zoteroPending == 0 {
                Placeholder(text: "Rien d'important pour l'instant : aucune échéance dans les 7 jours, "
                            + "aucun examen ni changement annoncé.")
            } else {
                ForEach(alerts) { AlertCard(alert: $0, tab: $tab) }
                if !todo.isEmpty {
                    HStack(spacing: 6) {
                        ForEach(todo, id: \.text) { item in
                            if let target = item.tab {
                                Button { tab = target } label: { Chip(text: item.text, symbol: item.symbol, tint: item.tint) }
                                    .buttonStyle(.plain)
                            } else {
                                Chip(text: item.text, symbol: item.symbol, tint: item.tint)
                            }
                        }
                    }
                    .padding(.horizontal, 6)
                }
                if !courses.isEmpty {
                    section("Nouveaux cours", symbol: "books.vertical") { NewCoursesList(snap: snap, courses: courses) }
                }
                if !changes.isEmpty {
                    section("Changements annoncés", symbol: "exclamationmark.triangle") { rows(changes) }
                }
                section("Cette semaine", symbol: "calendar") {
                    ForEach(week) { DeadlineRow(deadline: $0.deadline, exam: $0.exam) }
                    if week.isEmpty {
                        Text("Aucune échéance dans les 7 jours.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, 6)
                    }
                }
                if !exams.isEmpty {
                    section("Examens et évaluations", symbol: "graduationcap") { rows(exams) }
                }
            }
        }
    }

    private func section<Content: View>(_ title: String, symbol: String,
                                        @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            Label(title, systemImage: symbol)
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 6)
                .padding(.bottom, 2)
            content()
        }
    }

    @ViewBuilder
    private func rows(_ items: [EssentialItem]) -> some View {
        ForEach(items) { item in
            if let ann = item.announcement {
                AnnouncementRow(ann: ann, expanded: expanded.contains(item.id)) {
                    if expanded.contains(item.id) { expanded.remove(item.id) } else { expanded.insert(item.id) }
                }
            } else {
                DeadlineRow(deadline: item.deadline)
            }
        }
    }

    private struct Todo {
        let text: String
        let symbol: String
        let tint: Color
        let tab: Tab?
    }

    private func todo(_ data: Essentials?) -> [Todo] {
        var items: [Todo] = []
        let mysteries = bridge.notes(for: snap).map(bridge.mysteries) ?? 0
        if mysteries > 0 {
            items.append(Todo(text: Fmt.plural(mysteries, "note à découvrir", "notes à découvrir"),
                              symbol: "gift", tint: .pink, tab: .notes))
        }
        // Pont plus ancien, sans la liste des nouveaux cours
        if snap.newCourses == nil, let courses = data?.unconfigured, !courses.isEmpty {
            items.append(Todo(text: "\(courses.count) cours non configuré\(courses.count > 1 ? "s" : "")",
                              symbol: "questionmark.folder", tint: .secondary, tab: nil))
        }
        return items
    }
}

/// Cours apparus sur Moodle : ceux qui attendent une réponse, puis ceux de la semaine, suivis d'office ou non.
struct NewCoursesList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot
    let courses: [NewCourse]
    @State private var showAll = false

    var body: some View {
        let shown = showAll || courses.count <= 4 ? courses : Array(courses.prefix(3))
        let more = courses.count - shown.count
        let manual = snap.addNewCourses != true
        VStack(alignment: .leading, spacing: 8) {
            ForEach(shown) { row($0) }
            if more > 0 || manual {
                HStack(spacing: 14) {
                    if more > 0 { Button("Voir les \(more) autres") { showAll = true } }
                    if manual {
                        Button("Ajouter automatiquement les nouveaux cours") { bridge.addNewCourses(snap, true) }
                    }
                }
            }
        }
        .buttonStyle(.link)
        .font(.caption)
        .disabled(bridge.coursesBusy.contains(snap.slug))
        .padding(.horizontal, 6)
    }

    private func row(_ course: NewCourse) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 1) {
                Text(course.name).font(.callout).lineLimit(2)
                Text(state(course)).foregroundStyle(.secondary).lineLimit(1)
            }
            Spacer(minLength: 0)
            if course.folder == nil {
                Button("Suivre") { bridge.follow(snap, course) }
            } else {
                Button("Ne plus suivre") { bridge.ignore(snap, course) }
            }
            if course.isWaiting { Button("Ignorer") { bridge.ignore(snap, course) } }
        }
        .help(course.name)
    }

    private func state(_ course: NewCourse) -> String {
        guard let folder = course.folder else { return course.isWaiting ? "Pas encore suivi" : "Ignoré" }
        return "Suivi, dans le dossier " + folder.split(separator: "/").joined(separator: " › ")
    }
}

struct AlertCard: View {
    let alert: BridgeAlert
    @Binding var tab: Tab

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Label(alert.title, systemImage: "exclamationmark.triangle.fill")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.orange)
            Text(alert.message)
                .font(.caption)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 6) {
                if let hint = alert.hint {
                    Text(hint).font(.caption2).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 0)
                if let action = alert.action {
                    Button(action.label) { tab = action.tab }.buttonStyle(.link).font(.caption2)
                }
            }
        }
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 7).fill(Color.orange.opacity(0.1)))
    }
}

struct DeadlineRow: View {
    @EnvironmentObject var bridge: Bridge
    let deadline: Deadline
    var exam = false

    var body: some View {
        RowButton(action: { bridge.openURL(deadline.url) }) {
            HStack(alignment: .top, spacing: 8) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(Fmt.dayTime.string(from: Fmt.date(deadline.at)))
                        .font(.caption.monospacedDigit())
                    Text(Fmt.until(deadline.at, now: bridge.now))
                        .font(.caption2.weight(.semibold))
                        .foregroundStyle(Fmt.urgency(deadline.at, now: bridge.now))
                }
                .frame(width: 112, alignment: .leading)
                CodeBadge(code: deadline.code)
                if exam {
                    Image(systemName: "graduationcap.fill")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .padding(.top, 2)
                        .help("Examen ou évaluation")
                }
                Text(deadline.name).font(.callout).lineLimit(2)
            }
        }
        .help(deadline.name)
    }
}

struct DeadlinesList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        let rows = snap.upcoming.filter { $0.at >= bridge.now.timeIntervalSince1970 - 3600 }
        LazyVStack(alignment: .leading, spacing: 1) {
            ForEach(rows) { DeadlineRow(deadline: $0) }
            if rows.isEmpty { Placeholder(text: "Aucune échéance annoncée par Moodle.") }
        }
    }
}

struct AnnouncementsList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot
    @State private var expanded: Set<String> = []

    var body: some View {
        LazyVStack(alignment: .leading, spacing: 1) {
            ForEach(snap.announcements) { ann in
                AnnouncementRow(ann: ann, expanded: expanded.contains(ann.id)) {
                    if expanded.contains(ann.id) { expanded.remove(ann.id) } else { expanded.insert(ann.id) }
                }
            }
            if snap.announcements.isEmpty { Placeholder(text: "Aucune annonce ces derniers jours.") }
        }
        // Affichées, donc lues : y compris celles qui arrivent pendant que l'onglet est ouvert
        .task(id: snap.announcements.map(\.id)) { bridge.markNewsRead(snap) }
    }
}

/// Un clic remplace le titre par le résumé, un second le rétablit ; sans texte relevé, le clic ouvre Moodle.
struct AnnouncementRow: View {
    @EnvironmentObject var bridge: Bridge
    let ann: Announcement
    let expanded: Bool
    let toggle: () -> Void

    var body: some View {
        let summary = expanded ? ann.summary : nil
        VStack(alignment: .leading, spacing: 0) {
            RowButton(action: { ann.summary == nil ? bridge.openURL(ann.url) : toggle() }) {
                HStack(alignment: .top, spacing: 8) {
                    CodeBadge(code: ann.code)
                    VStack(alignment: .leading, spacing: 2) {
                        if let summary {
                            Text(summary).font(.callout).fixedSize(horizontal: false, vertical: true)
                        } else {
                            Text(ann.name).font(.callout).lineLimit(2)
                        }
                        Text(Fmt.ago(ann.at, now: bridge.now) + (ann.attachment ? " · pièce jointe" : ""))
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                    }
                    Spacer(minLength: 0)
                    if ann.summary != nil {
                        Image(systemName: expanded ? "chevron.up" : "chevron.down")
                            .font(.caption2)
                            .foregroundStyle(.tertiary)
                            .padding(.top, 3)
                    }
                }
            }
            if summary != nil {
                HStack(spacing: 6) {
                    Label(ann.summarySource.label, systemImage: ann.summarySource.symbol)
                    Spacer()
                    if ann.url != nil {
                        Button("Ouvrir sur Moodle") { bridge.openURL(ann.url) }.buttonStyle(.link)
                    }
                }
                .font(.caption2)
                .foregroundStyle(.secondary)
                .padding(.leading, 60)
                .padding(.trailing, 6)
                .padding(.bottom, 6)
            }
        }
        .contextMenu {
            if ann.url != nil { Button("Ouvrir sur Moodle") { bridge.openURL(ann.url) } }
        }
        .help(ann.name)
    }
}

struct RunsList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        LazyVStack(alignment: .leading, spacing: 6) {
            ForEach(snap.history) { run in
                HStack(alignment: .top, spacing: 8) {
                    Image(systemName: run.ok ? "checkmark.circle.fill" : "xmark.octagon.fill")
                        .foregroundStyle(run.ok ? Color.green : Color.red)
                    Text(run.at.map { Fmt.dayTime.string(from: Fmt.date($0)) } ?? "—")
                        .font(.caption.monospacedDigit())
                        .frame(width: 112, alignment: .leading)
                    Text(run.summary)
                        .font(.caption)
                        .foregroundStyle(run.ok ? Color.primary : Color.red)
                        .lineLimit(3)
                }
                .padding(.horizontal, 6)
            }
            if snap.history.isEmpty { Placeholder(text: "Aucun passage enregistré.") }
            Button("Ouvrir le journal complet") { bridge.openLog(snap) }
                .buttonStyle(.link)
                .font(.caption)
                .padding(.horizontal, 6)
                .padding(.top, 4)
        }
    }
}

// MARK: - Notes

struct NotesList: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        if let notes = bridge.notes(for: snap) {
            let all = bridge.grades(notes)
            // Ordre fixe : une carte découverte reste à sa place au lieu de passer sous les mystères
            let current = all.filter { $0.isMystery || bridge.isFresh($0) }.sorted(by: Self.stable)
            let older = all.filter { !$0.isMystery && !bridge.isFresh($0) }
                .sorted { ($0.revealedAt ?? 0) > ($1.revealedAt ?? 0) }
            LazyVStack(alignment: .leading, spacing: 8) {
                NotesHeader(notes: notes)
                ForEach(current) { grade in
                    if grade.isMystery {
                        MysteryCard(grade: grade, notes: notes)
                    } else {
                        RevealedCard(grade: grade)
                    }
                }
                if !older.isEmpty {
                    VStack(alignment: .leading, spacing: 1) {
                        ForEach(older) { GradeRow(grade: $0) }
                    }
                }
                if notes.grades.isEmpty {
                    Placeholder(text: notes.lastCheck == nil
                                ? "Premier relevé des notes à venir."
                                : "Aucune nouvelle note publiée sur Moodle.")
                }
            }
        } else {
            Placeholder(text: "Le suivi des notes n'est pas activé pour cet environnement.")
        }
    }

    /// Plus récentes d'abord ; une même arrivée garde l'ordre des noms (Test 01, Test 02…).
    static func stable(_ a: Grade, _ b: Grade) -> Bool {
        if (a.detectedAt ?? 0) != (b.detectedAt ?? 0) { return (a.detectedAt ?? 0) > (b.detectedAt ?? 0) }
        let order = a.name.localizedStandardCompare(b.name)
        return order == .orderedSame ? a.key < b.key : order == .orderedAscending
    }
}

struct NotesHeader: View {
    @EnvironmentObject var bridge: Bridge
    let notes: NotesSnapshot

    var body: some View {
        let busy = bridge.notesBusy(notes)
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 6) {
                Image(systemName: "bell.badge").foregroundStyle(.secondary)
                Text(summary).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                Spacer()
                if busy { ProgressView().controlSize(.small) }
                Button {
                    bridge.kickNotes(notes)
                } label: {
                    Label("Vérifier", systemImage: "arrow.clockwise")
                }
                .controlSize(.small)
                .disabled(busy)
                .help("Relever les notes maintenant (aucun modèle n'est appelé sans nouvelle note)")
            }
            if let error = notes.lastError {
                Text(error).font(.caption2).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.horizontal, 6)
    }

    private var summary: String {
        var parts: [String] = []
        if let last = notes.lastCheck {
            parts.append("Vérifiées \(Fmt.ago(last, now: bridge.now))")
        } else {
            parts.append("Jamais vérifiées")
        }
        parts.append(notes.scheduleInstalled ? "toutes les \(notes.intervalMinutes) min" : "relevé manuel")
        return parts.joined(separator: " · ")
    }
}

/// Une note arrivée mais pas encore vue : seulement l'emoji, la couleur et l'énigme choisis par le modèle.
struct MysteryCard: View {
    @EnvironmentObject var bridge: Bridge
    @Environment(\.colorScheme) private var scheme
    let grade: Grade
    let notes: NotesSnapshot

    var body: some View {
        let tint = Tint(hex: grade.color)
        let opening = bridge.isOpening(grade, in: notes)
        HStack(alignment: .center, spacing: 12) {
            TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !opening)) { context in
                let t = context.date.timeIntervalSinceReferenceDate
                Text(grade.emoji)
                    .font(.system(size: 36))
                    .rotationEffect(.degrees(opening ? sin(t * 18) * 12 : 0))
                    .scaleEffect(opening ? 1 + 0.08 * sin(t * 9) : 1)
            }
            .frame(width: 48, height: 48)
            .background(Circle().fill(tint.color.opacity(0.22)))
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    CodeBadge(code: grade.code)
                    Text(grade.event == "changed" ? "Note modifiée" : "Nouvelle note")
                        .font(.caption2.weight(.semibold))
                        .foregroundStyle(scheme == .light ? tint.ink : tint.color)
                }
                Text(grade.name).font(.callout.weight(.semibold)).lineLimit(2)
                if let teaser = grade.teaser {
                    Text(teaser).font(.caption).italic().foregroundStyle(.secondary).lineLimit(2)
                }
                if let detected = grade.detectedAt {
                    Text("arrivée \(Fmt.ago(detected, now: bridge.now))").font(.caption2).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 4)
            Button(opening ? "Ouverture…" : "Découvrir") { bridge.reveal(grade, in: notes) }
                .buttonStyle(PillButtonStyle(tint: tint))
                .disabled(opening)
        }
        .padding(10)
        .background(
            RoundedRectangle(cornerRadius: 12)
                .fill(LinearGradient(colors: [tint.color.opacity(0.22), tint.color.opacity(0.07)],
                                     startPoint: .topLeading, endPoint: .bottomTrailing)))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(tint.color.opacity(0.45), lineWidth: 1))
        .help("La note ne s'affiche qu'après « Découvrir »")
    }
}

struct PillButtonStyle: ButtonStyle {
    let tint: Tint

    func makeBody(configuration: Configuration) -> some View {
        PillLabel(configuration: configuration, tint: tint)
    }

    private struct PillLabel: View {
        let configuration: ButtonStyleConfiguration
        let tint: Tint
        @Environment(\.isEnabled) private var enabled

        var body: some View {
            configuration.label
                .font(.callout.weight(.semibold))
                .foregroundStyle(tint.isLight ? Color.black : Color.white)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(Capsule().fill(tint.color))
                .opacity(enabled ? (configuration.isPressed ? 0.8 : 1) : 0.6)
                .scaleEffect(configuration.isPressed ? 0.95 : 1)
                .animation(.easeOut(duration: 0.12), value: configuration.isPressed)
                .contentShape(Capsule())
        }
    }
}

/// Note tout juste découverte : mise en avant un quart d'heure, puis rangée avec les autres.
struct RevealedCard: View {
    @EnvironmentObject var bridge: Bridge
    let grade: Grade
    @State private var shown = false

    var body: some View {
        let tint = Tint(hex: grade.color)
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 10) {
                Text(grade.emoji).font(.system(size: 30))
                VStack(alignment: .leading, spacing: 3) {
                    CodeBadge(code: grade.code)
                    Text(grade.name).font(.callout.weight(.semibold)).lineLimit(2)
                }
                Spacer(minLength: 4)
                VStack(alignment: .trailing, spacing: 0) {
                    Text(grade.grade ?? "—")
                        .font(.system(size: 26, weight: .bold, design: .rounded).monospacedDigit())
                        .lineLimit(1)
                        .minimumScaleFactor(0.6)
                    if let on20 = grade.on20 {
                        Text("soit \(Fmt.decimal(on20)) / 20").font(.caption2).foregroundStyle(.secondary)
                    }
                }
                .scaleEffect(shown ? 1 : 0.3)
                .opacity(shown ? 1 : 0)
            }
            if let ratio = grade.ratio {
                GradeGauge(ratio: shown ? ratio : 0, tint: tint.color)
            }
            if grade.event == "changed", let previous = grade.previous {
                Text("Avant : \(previous)").font(.caption).foregroundStyle(.secondary)
            }
            WorkbookLine(grade: grade)
            if let feedback = grade.feedback, !feedback.isEmpty {
                Text(feedback)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(5)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 12).fill(tint.color.opacity(0.12)))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(tint.color.opacity(0.35), lineWidth: 1))
        .onAppear {
            withAnimation(.spring(response: 0.5, dampingFraction: 0.55)) { shown = true }
        }
        .contextMenu {
            if grade.url != nil { Button("Ouvrir sur Moodle") { bridge.openURL(grade.url) } }
        }
    }
}

struct GradeRow: View {
    @EnvironmentObject var bridge: Bridge
    let grade: Grade

    var body: some View {
        RowButton(action: { bridge.openURL(grade.url) }) {
            HStack(alignment: .top, spacing: 8) {
                Text(grade.emoji).font(.callout)
                CodeBadge(code: grade.code)
                VStack(alignment: .leading, spacing: 1) {
                    Text(grade.name).font(.callout).lineLimit(1)
                    WorkbookLine(grade: grade)
                }
                Spacer(minLength: 4)
                VStack(alignment: .trailing, spacing: 1) {
                    Text(grade.grade ?? "—").font(.callout.weight(.semibold).monospacedDigit())
                    if let at = grade.revealedAt {
                        Text(Fmt.ago(at, now: bridge.now)).font(.caption2).foregroundStyle(.secondary)
                    }
                }
            }
        }
        .help(grade.feedback ?? grade.name)
    }
}

struct WorkbookLine: View {
    let grade: Grade

    var body: some View {
        if let text = grade.workbook {
            Label(text, systemImage: symbol)
                .font(.caption2)
                .foregroundStyle(color)
                .lineLimit(2)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var symbol: String {
        switch grade.workbookTone {
        case "ok": return "tablecells"
        case "wait": return "clock"
        case "error": return "exclamationmark.triangle.fill"
        default: return "info.circle"
        }
    }

    private var color: Color {
        switch grade.workbookTone {
        case "ok": return .green
        case "wait": return .orange
        case "error": return .red
        default: return .secondary
        }
    }
}

struct GradeGauge: View {
    let ratio: Double
    let tint: Color

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.1))
                Capsule().fill(tint).frame(width: max(geo.size.width * min(max(ratio, 0), 1), 6))
                // Repère de la moyenne
                Rectangle().fill(Color.primary.opacity(0.35)).frame(width: 1).offset(x: geo.size.width / 2)
            }
        }
        .frame(height: 6)
    }
}

// MARK: - IA

/// Onglet IA : choisir l'outil, son modèle et son raisonnement ; l'installer, s'y connecter, l'essayer.
struct AiPanel: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    private var status: AiStatus? { bridge.aiStatus[snap.slug] }
    private var busy: Bool { bridge.aiBusy.contains(snap.slug) }
    private var current: AiCurrent? { status?.current ?? snap.ai }
    private var chosen: AiEngine? { status?.engines.first(where: { $0.id == current?.engine }) }

    /// Modèles de l'outil choisi, vide tant que sa liste n'est pas lue.
    private var models: [AiModel] {
        guard let chosen, bridge.aiModels.known(chosen) else { return [] }
        return bridge.aiModels.of(chosen)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            header
            if let current, !models.isEmpty {
                ModelFields(models: models, model: current.model, reasoning: current.reasoning,
                            pickModel: { bridge.setAI(snap, engine: current.engine, model: $0.id, reasoning: $0.advised) },
                            pickLevel: { bridge.setAI(snap, engine: current.engine, model: current.model, reasoning: $0) })
                    .disabled(busy)
            }
            if let current, current.engine != "none" { actions }
            if let status {
                group("Avec ton compte, sans clé d'API", status.engines.filter(\.isAccount))
                group("Sur ce Mac, sans compte", status.engines.filter(\.isLocal))
                group("Sinon", status.engines.filter { !$0.isAccount && !$0.isLocal })
            } else if !busy {
                Placeholder(text: "État de l'IA inconnu : clique sur ↻.")
            }
            Text("L'IA range les fichiers ambigus, résume les annonces longues et habille les notes mystère. "
                 + "Le coffre Obsidian et la synchronisation n'en ont pas besoin.")
                .font(.caption2)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 14) {
                Button { bridge.aiInTerminal(snap) } label: { Label("Dans le terminal…", systemImage: "terminal") }
                    .help("Choix pas à pas, y compris une autre commande")
                Spacer()
                Button { bridge.openURL(Bridge.aiDocs) } label: { Label("Aide", systemImage: "questionmark.circle") }
            }
            .buttonStyle(.borderless)
            .font(.caption)
        }
        .padding(.horizontal, 6)
        .task(id: snap.slug) { bridge.refreshAI(snap) }
    }

    private var header: some View {
        HStack(spacing: 6) {
            Image(systemName: "sparkles").foregroundStyle(.purple)
            Text(summary).font(.callout.weight(.medium)).lineLimit(1)
            Spacer()
            if busy { ProgressView().controlSize(.small) }
            Button { bridge.loadAI(snap, again: true) } label: { Image(systemName: "arrow.clockwise") }
                .buttonStyle(.borderless)
                .disabled(busy)
                .help("Revérifier les IA installées et connectées")
        }
    }

    private var actions: some View {
        HStack(spacing: 8) {
            Button("Tester") { bridge.testAI(snap) }
                .help("Un appel minimal à l'IA choisie")
            if let chosen, chosen.isLocal, chosen.installed {
                if bridge.aiModels.known(chosen) {
                    Button("Ajouter un modèle…") { bridge.aiInTerminal(snap, .addModel, chosen) }
                        .help("Choix et téléchargement dans le Terminal")
                } else {
                    Button("Changer de modèle…") { bridge.readModels(snap, chosen) }
                        .help("Démarre \(chosen.label) le temps de lire ses modèles")
                }
            }
        }
        .controlSize(.small)
        .disabled(busy)
    }

    @ViewBuilder
    private func group(_ title: String, _ engines: [AiEngine]) -> some View {
        if !engines.isEmpty {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.caption.weight(.medium)).foregroundStyle(.secondary)
                ForEach(engines) { engine in
                    EngineRow(snap: snap, engine: engine, selected: engine.id == current?.engine, busy: busy)
                }
            }
        }
    }

    /// L'outil, avec son modèle tant que les listes ne l'affichent pas.
    private var summary: String {
        guard let current else { return "IA" }
        guard models.isEmpty, let model = current.model, current.engine != "none" else { return current.label }
        let level = current.reasoningLabel.map { " · raisonnement \($0.lowercased())" } ?? ""
        return "\(current.label) · \(model)\(level)"
    }
}

struct EngineRow: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot
    let engine: AiEngine
    let selected: Bool
    let busy: Bool

    var body: some View {
        HStack(spacing: 8) {
            RowButton(action: choose) {
                HStack(spacing: 8) {
                    Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                        .foregroundStyle(selected ? Color.accentColor : Color.secondary)
                    VStack(alignment: .leading, spacing: 1) {
                        Text(engine.label).font(.callout.weight(selected ? .semibold : .regular))
                        Text(engine.hint).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                    }
                    Spacer(minLength: 4)
                    EngineChip(engine: engine, models: bridge.aiModels)
                }
            }
            .disabled(busy || (!engine.installed && engine.id != "command"))
            if let task = bridge.aiModels.missing(engine) {
                Button(task.button) { bridge.aiInTerminal(snap, task, engine) }
                    .controlSize(.small)
                    .help(task.help(engine))
            }
        }
    }

    private func choose() {
        if selected { return }
        if engine.id == "command" { return bridge.aiInTerminal(snap) }  // la commande se saisit au clavier
        bridge.chooseAI(snap, engine)
        if engine.loggedOut { bridge.aiInTerminal(snap, .login, engine) }
    }
}

struct Placeholder: View {
    let text: String

    var body: some View {
        Text(text)
            .font(.callout)
            .foregroundStyle(.secondary)
            .frame(maxWidth: .infinity, alignment: .center)
            .padding(.top, 40)
    }
}

struct Footer: View {
    @EnvironmentObject var bridge: Bridge
    let snap: Snapshot

    var body: some View {
        HStack(spacing: 14) {
            if snap.indexPath != nil {
                if snap.vaultDir != nil {
                    Button { bridge.openIndex(snap) } label: { Label("Coffre", systemImage: "books.vertical") }
                        .help("Ouvrir le coffre Obsidian de Moodle (page Accueil)")
                } else {
                    Button { bridge.openIndex(snap) } label: { Label("Index", systemImage: "doc.text") }
                        .help("Ouvrir l'index Moodle (Obsidian)")
                }
            }
            Button { bridge.openFolder(snap) } label: { Label("Dossier", systemImage: "folder") }
            Button { bridge.openURL(snap.site + "/my/") } label: { Label("Moodle", systemImage: "safari") }
            Spacer()
            Menu {
                if let add = snap.addNewCourses, snap.coursesArgv != nil {
                    Toggle("Ajouter automatiquement les nouveaux cours", isOn: Binding(
                        get: { add },
                        set: { bridge.addNewCourses(snap, $0) }))
                        .disabled(bridge.coursesBusy.contains(snap.slug))
                }
                Toggle("Ouvrir à la connexion", isOn: Binding(
                    get: { bridge.launchAtLogin },
                    set: { bridge.setLaunchAtLogin($0) }))
                Button("Journal du pont") { bridge.openLog(snap) }
                Button("Ajouter un Moodle…") { SetupWindow.shared.show() }
                Divider()
                Button("Quitter Moodle Bridge") { NSApp.terminate(nil) }
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
        }
        .buttonStyle(.borderless)
        .font(.callout)
    }
}

struct EmptyState: View {
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Label("Aucun pont Moodle trouvé", systemImage: "graduationcap").font(.headline)
            Text("Installe-le : quelques étapes, sans terminal. Une installation faite autrement apparaît ici après "
                 + "le prochain appel du pont (synchronisation ou `status`).")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("Quitter") { NSApp.terminate(nil) }
                Spacer()
                Button("Installer…") { SetupWindow.shared.show() }
                    .buttonStyle(.borderedProminent)
            }
        }
    }
}
