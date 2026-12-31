"""Deterministic ranked Settings Search indexed from the resolved active-platform manifest."""
from __future__ import annotations

import re
from dataclasses import dataclass

from .manifest import ResolvedManifest


@dataclass(frozen=True)
class SearchHit:
    tab_id: str
    section_id: str
    control_id: str
    title: str
    rank: int


def words(text: str) -> list[str]:
    """Split text into lowercase alphanumeric tokens."""
    return re.findall(r"[a-z0-9]+", (text or "").lower())


def search_settings(manifest: ResolvedManifest, query: str, limit: int = 12) -> list[SearchHit]:
    """Rank active-platform settings matching all query tokens (top 12 by default)."""
    tokens = words(query)
    if not tokens:
        return []
    phrase = " ".join(tokens)
    matches: list[tuple[int, int, SearchHit]] = []
    index = 0

    for tab in manifest.tabs:
        for sec in tab.sections:
            for ctrl in sec.controls:
                title_norm = " ".join(words(ctrl.title))
                parts = [
                    title_norm,
                    " ".join(words(tab.title)),
                    " ".join(words(sec.title)),
                    " ".join(words(ctrl.subtitle)),
                ]
                for opt in ctrl.choices:
                    parts.append(" ".join(words(opt.label)))
                for kw in ctrl.keywords:
                    parts.append(" ".join(words(kw)))
                haystack = " ".join(p for p in parts if p)
                if all(tok in haystack for tok in tokens):
                    if title_norm.startswith(phrase):
                        rank = 0
                    elif phrase in title_norm:
                        rank = 1
                    elif all(tok in title_norm for tok in tokens):
                        rank = 2
                    else:
                        rank = 3
                    hit = SearchHit(
                        tab_id=tab.id,
                        section_id=sec.id,
                        control_id=ctrl.id,
                        title=ctrl.title,
                        rank=rank,
                    )
                    matches.append((rank, index, hit))
                index += 1

    matches.sort(key=lambda item: (item[0], item[1]))
    return [item[2] for item in matches[:limit]]
