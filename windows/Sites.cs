// Moodle Bridge — recherche d'un établissement dans l'annuaire du pont, reçu avec `init --probe`. Les règles sont celles
// de sites.py ; tests/test_windows.py compare les deux.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MoodleBridge
{
    static class Sites
    {
        static readonly Regex Address = new Regex(@"\A(?:(?:[a-z0-9_-]+\.)+[a-z]{2,}(?::[0-9]+)?(?:[/?#]\S*)?|localhost(?::[0-9]+)?(?:/\S*)?)\z",
                                                  RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// Une adresse, plutôt qu'un nom à chercher.
        public static bool IsAddress(string text)
        {
            text = text.Trim();
            return text.Contains("://") || Address.IsMatch(text);
        }

        /// Établissements dont chaque mot cherché commence un mot du nom, d'un autre nom ou de la ville, les plus proches d'abord.
        public static List<Node> Search(string text, Node directory)
        {
            string wanted = Fold(text, directory["small_words"].Strings);
            string[] words = wanted.Split(' ');
            if (wanted == "") return new List<Node>();
            return directory["entries"].List.Where(e => words.All(w => e["key"].Str.Contains(" " + w) || e["key"].Str.Contains("|" + w)))
                                            .OrderBy(e => Rank(e["key"].Str, wanted)).ToList();
        }

        /// Ville à montrer : celle qui répond le mieux à la recherche, sinon la première.
        public static string City(Node school, string text, Node directory)
        {
            List<string> small = directory["small_words"].Strings;
            string[] words = Fold(text, small).Split(' ');
            return school["cities"].Strings.OrderByDescending(c => words.Count(w => (" " + Fold(c, small)).Contains(" " + w))).First();
        }

        static int Rank(string key, string wanted)
        {
            return key.Contains("|" + wanted + "|") ? 0 : key.StartsWith("|" + wanted, StringComparison.Ordinal) ? 1 : key.Contains("|" + wanted) ? 2 : 3;
        }

        /// « L'Université d'Orléans » → « universite orleans » : sans accents, ponctuation ni petits mots.
        static string Fold(string text, List<string> smallWords)
        {
            text = Regex.Replace(text, @"\p{Cs}", " ");  // Normalize refuse un emoji à moitié tapé
            var plain = new StringBuilder();
            foreach (char c in text.ToLowerInvariant().Replace("œ", "oe").Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
            text = Regex.Replace(Regex.Replace(plain.ToString(), "[^a-z0-9]+", " "), "(?<=[a-z])(?=[0-9])", " ");
            return string.Join(" ", text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !smallWords.Contains(w)));
        }
    }
}
