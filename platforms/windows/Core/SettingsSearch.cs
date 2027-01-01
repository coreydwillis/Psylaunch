// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class SearchHit
    {
        public string TabId { get; set; }
        public string SectionId { get; set; }
        public string ControlId { get; set; }
        public string Title { get; set; }
        public int Rank { get; set; }
    }

    public static class SettingsSearch
    {
        static readonly Regex WordRegex = new Regex(@"[\p{L}\p{N}]+", RegexOptions.Compiled);

        public static List<string> Words(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            foreach (Match m in WordRegex.Matches(text.ToLowerInvariant()))
                result.Add(m.Value);
            return result;
        }

        public static List<SearchHit> Search(ResolvedManifest manifest, string query, int limit = 12)
        {
            var tokens = Words(query);
            var results = new List<SearchHit>();
            if (tokens.Count == 0) return results;
            string phrase = string.Join(" ", tokens.ToArray());

            var ranked = new List<Tuple<int, int, SearchHit>>();
            int index = 0;
            foreach (var tab in manifest.Tabs)
            {
                string tabNorm = string.Join(" ", Words(tab.Title).ToArray());
                foreach (var sec in tab.Sections)
                {
                    string secNorm = string.Join(" ", Words(sec.Title).ToArray());
                    foreach (var ctrl in sec.Controls)
                    {
                        string titleNorm = string.Join(" ", Words(ctrl.Title).ToArray());
                        var parts = new List<string> { titleNorm, tabNorm, secNorm, string.Join(" ", Words(ctrl.Subtitle).ToArray()) };
                        if (ctrl.Choices != null)
                        {
                            foreach (var opt in ctrl.Choices)
                                parts.Add(string.Join(" ", Words(opt.Label).ToArray()));
                        }
                        if (ctrl.Keywords != null)
                        {
                            foreach (var kw in ctrl.Keywords)
                                parts.Add(string.Join(" ", Words(kw).ToArray()));
                        }
                        var nonEmpty = new List<string>();
                        foreach (var p in parts) if (p.Length > 0) nonEmpty.Add(p);
                        string haystack = string.Join(" ", nonEmpty.ToArray());

                        bool allPresent = true;
                        foreach (var tok in tokens)
                            if (!haystack.Contains(tok)) { allPresent = false; break; }

                        if (allPresent)
                        {
                            int rank;
                            if (titleNorm.StartsWith(phrase, StringComparison.Ordinal)) rank = 0;
                            else if (titleNorm.Contains(phrase)) rank = 1;
                            else
                            {
                                bool allInTitle = true;
                                foreach (var tok in tokens)
                                    if (!titleNorm.Contains(tok)) { allInTitle = false; break; }
                                rank = allInTitle ? 2 : 3;
                            }
                            ranked.Add(Tuple.Create(rank, index, new SearchHit
                            {
                                TabId = tab.Id,
                                SectionId = sec.Id,
                                ControlId = ctrl.Id,
                                Title = ctrl.Title,
                                Rank = rank,
                            }));
                        }
                        index++;
                    }
                }
            }

            ranked.Sort((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
            for (int i = 0; i < ranked.Count && i < limit; i++)
                results.Add(ranked[i].Item3);
            return results;
        }
    }
}
