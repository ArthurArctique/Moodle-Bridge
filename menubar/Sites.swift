// Moodle Bridge — recherche d'un établissement dans l'annuaire du pont, reçu avec `init --probe`. Les règles sont celles de
// sites.py, suivies aussi par l'application Windows (Sites.cs).

import Foundation

struct School: Decodable, Identifiable {
    let name: String
    let cities: [String]
    let site: String
    let key: String  // noms et villes sans accents ni petits mots, entre des « | »

    var id: String { name }
    var host: String { URL(string: site)?.host ?? site }
}

struct SiteDirectory: Decodable {
    let smallWords: [String]
    let entries: [School]

    /// Une adresse, plutôt qu'un nom à chercher.
    static func isAddress(_ text: String) -> Bool {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let pattern = "^(?:(?:[a-z0-9_-]+\\.)+[a-z]{2,}(?::[0-9]+)?(?:[/?#]\\S*)?|localhost(?::[0-9]+)?(?:/\\S*)?)$"
        return text.contains("://") || text.range(of: pattern, options: [.regularExpression, .caseInsensitive]) != nil
    }

    /// Établissements dont chaque mot cherché commence un mot du nom, d'un autre nom ou de la ville, les plus proches d'abord.
    func search(_ text: String) -> [School] {
        let wanted = fold(text)
        let words = wanted.split(separator: " ")
        guard !words.isEmpty else { return [] }
        let found = entries.filter { school in
            words.allSatisfy { school.key.contains(" \($0)") || school.key.contains("|\($0)") }
        }
        return (0...3).flatMap { rank in found.filter { Self.rank($0.key, wanted) == rank } }
    }

    /// Ville à montrer : celle qui répond le mieux à la recherche, sinon la première.
    func city(of school: School, for text: String) -> String {
        let words = fold(text).split(separator: " ")
        let scores = school.cities.map { city in words.filter { " \(fold(city))".contains(" \($0)") }.count }
        guard let best = scores.max(), let index = scores.firstIndex(of: best) else { return "" }
        return school.cities[index]
    }

    private static func rank(_ key: String, _ wanted: String) -> Int {
        key.contains("|\(wanted)|") ? 0 : key.hasPrefix("|\(wanted)") ? 1 : key.contains("|\(wanted)") ? 2 : 3
    }

    /// « L'Université d'Orléans » → « universite orleans » : sans accents, ponctuation ni petits mots.
    private func fold(_ text: String) -> String {
        text.lowercased()
            .replacingOccurrences(of: "œ", with: "oe")
            .folding(options: .diacriticInsensitive, locale: nil)
            .replacingOccurrences(of: "[^a-z0-9]+", with: " ", options: .regularExpression)
            .replacingOccurrences(of: "([a-z])([0-9])", with: "$1 $2", options: .regularExpression)
            .split(separator: " ")
            .filter { !smallWords.contains(String($0)) }
            .joined(separator: " ")
    }
}
