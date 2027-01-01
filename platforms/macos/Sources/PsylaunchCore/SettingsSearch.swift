import Foundation

public struct SearchHit: Equatable {
    public let tabId: String
    public let sectionId: String
    public let controlId: String
    public let title: String
    public let rank: Int
}

public enum SettingsSearch {
    private static let wordRegex = try! NSRegularExpression(pattern: "[\\p{L}\\p{N}]+")

    public static func words(_ text: String) -> [String] {
        let lower = text.lowercased()
        let range = NSRange(location: 0, length: lower.utf16.count)
        return wordRegex.matches(in: lower, range: range).compactMap { match in
            guard let r = Range(match.range, in: lower) else { return nil }
            return String(lower[r])
        }
    }

    public static func search(manifest: ResolvedManifest, query: String, limit: Int = 12) -> [SearchHit] {
        let tokens = words(query)
        guard !tokens.isEmpty else { return [] }
        let phrase = tokens.joined(separator: " ")

        var ranked: [(rank: Int, index: Int, hit: SearchHit)] = []
        var index = 0
        for tab in manifest.tabs {
            let tabNorm = words(tab.title).joined(separator: " ")
            for sec in tab.sections {
                let secNorm = words(sec.title).joined(separator: " ")
                for ctrl in sec.controls {
                    let titleNorm = words(ctrl.title).joined(separator: " ")
                    var parts = [titleNorm, tabNorm, secNorm, words(ctrl.subtitle).joined(separator: " ")]
                    for opt in ctrl.choices {
                        parts.append(words(opt.label).joined(separator: " "))
                    }
                    for kw in ctrl.keywords {
                        parts.append(words(kw).joined(separator: " "))
                    }
                    let haystack = parts.filter { !$0.isEmpty }.joined(separator: " ")
                    if tokens.allSatisfy({ haystack.contains($0) }) {
                        let rank: Int
                        if titleNorm.hasPrefix(phrase) {
                            rank = 0
                        } else if titleNorm.contains(phrase) {
                            rank = 1
                        } else if tokens.allSatisfy({ titleNorm.contains($0) }) {
                            rank = 2
                        } else {
                            rank = 3
                        }
                        ranked.append((rank, index, SearchHit(
                            tabId: tab.id,
                            sectionId: sec.id,
                            controlId: ctrl.id,
                            title: ctrl.title,
                            rank: rank
                        )))
                    }
                    index += 1
                }
            }
        }

        ranked.sort { lhs, rhs in
            if lhs.rank != rhs.rank { return lhs.rank < rhs.rank }
            return lhs.index < rhs.index
        }
        return ranked.prefix(limit).map(\.hit)
    }
}
