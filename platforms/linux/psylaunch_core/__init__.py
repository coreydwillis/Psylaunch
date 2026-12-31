"""Core non-UI runtime for Psylaunch on Linux (Python 3.12 stdlib only)."""
from .adapter import AdapterError, AdapterResult, GameAdapterRunner, LaunchPlan, redact_text
from .drivers import IniDriver, JsonStoreDriver, RuntimeSession, apply_migrations
from .manifest import (
    ChoiceOption,
    ControlSpec,
    ManifestError,
    ResolvedManifest,
    SectionSpec,
    TabSpec,
    evaluate_predicate,
    load_manifest,
    resolve_safe_path,
)
from .search import SearchHit, search_settings, words

__all__ = [
    "AdapterError",
    "AdapterResult",
    "ChoiceOption",
    "ControlSpec",
    "GameAdapterRunner",
    "IniDriver",
    "JsonStoreDriver",
    "LaunchPlan",
    "ManifestError",
    "ResolvedManifest",
    "RuntimeSession",
    "SearchHit",
    "SectionSpec",
    "TabSpec",
    "apply_migrations",
    "evaluate_predicate",
    "load_manifest",
    "redact_text",
    "resolve_safe_path",
    "search_settings",
    "words",
]
