"""Main generic GTK 4 + libadwaita window, UI-tree verification, and headless snapshot support."""
from __future__ import annotations

import json
import os
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import gi

gi.require_version("Gtk", "4.0")
gi.require_version("Adw", "1")
gi.require_version("Graphene", "1.0")
from gi.repository import Adw, Gdk, Gio, GLib, Graphene, Gtk, Pango  # noqa: E402

from psylaunch_core import (  # noqa: E402
    DEFAULT_MAX_ASSET_BYTES,
    HOSTING_SETUP_MAX_BYTES,
    PSYNET_DEFAULT_PORT,
    STEAM_KEYBOARD_URI,
    ControllerNavProcessor,
    ControllerState,
    DiscordJoinListener,
    FlatpakNoUpdateError,
    GameAdapterRunner,
    InstallerCanceledError,
    LanBeaconScanner,
    PreparationCoordinator,
    PsyNetClient,
    PsyNetFiles,
    PsyNetInvite,
    PsyNetLobby,
    ReleaseUpdate,
    RuntimeSession,
    UpdateCanceledError,
    UpdateTransactionManager,
    acquire_running_game_lock,
    build_join_launch_invite,
    build_join_session_payload,
    build_ui_tree,
    check_for_updates_detailed,
    check_udp_port_available,
    compute_players_online,
    detect_install_mode,
    detect_lan_ip,
    discover_game_installs,
    discover_gog_installers,
    discover_psynet_server,
    display_game_path,
    error_key_for_code,
    export_hosting_setup,
    extract_gog_installer,
    extract_invite_arg,
    filter_browser_lobbies,
    flatpak_app_id,
    format_players_online,
    format_psynet_status,
    generate_problem_report,
    has_file_markers,
    import_hosting_setup,
    inspect_gog_installer,
    install_flatpak_update,
    invite_uses_custom_server,
    is_game_running_externally,
    is_multiplayer_launch_mode,
    is_steam_gamepad_ui,
    merge_lobbies,
    needs_pre_launch_prepare,
    parse_host_port,
    parse_local_rooms,
    parse_psynet_invite,
    probe_udp_host,
    record_pre_launch_stamp,
    recover_interrupted_addon,
    resolve_chosen_game_dir,
    resolve_launch_executable,
    resolve_preparation_completion,
    restart_flatpak,
    restore_suspended_mods,
    sample_browser_lobbies,
    search_settings,
    suspend_mods_for_mp,
    synthesize_hosting_sections,
    verify_game_edition,
    wrap_gamescope_command,
    write_problem_report,
)
from psylaunch_core.manifest import ui_text  # noqa: E402
from psylaunch_core.updater import ReleaseAsset, is_trusted_github_url, safe_asset_download_path, select_platform_asset, verify_and_download_asset  # noqa: E402
from .controls import ControlBinding, LinuxPadPoller, RenderedControl, build_control_widget  # noqa: E402

SHELL_CSS = b"""
.psylaunch-hero {
  background-image: linear-gradient(125deg, #1b2838 0%, #0f172a 100%);
  color: #f8fafc;
  border-radius: 12px;
  padding: 18px 20px;
}
.psylaunch-hero .dim-label {
  color: rgba(248, 250, 252, 0.78);
}
.psylaunch-pill {
  background-color: rgba(249, 115, 22, 0.28);
  color: #ffedd5;
  border-radius: 999px;
  padding: 2px 10px;
  font-size: 0.82em;
  font-weight: 700;
}
.psylaunch-badge-online {
  background-color: alpha(@accent_bg_color, 0.16);
  color: @accent_color;
  border-radius: 999px;
  padding: 1px 8px;
  font-size: 0.78em;
  font-weight: 600;
}
.psylaunch-badge-local {
  background-color: alpha(@success_color, 0.16);
  color: @success_color;
  border-radius: 999px;
  padding: 1px 8px;
  font-size: 0.78em;
  font-weight: 600;
}
.psylaunch-badge {
  background-color: alpha(@accent_bg_color, 0.16);
  color: @accent_color;
  border-radius: 999px;
  padding: 2px 10px;
  font-size: 0.85em;
  font-weight: 600;
}
.psylaunch-launch {
  border-radius: 10px;
  padding: 16px 20px;
}
.psylaunch-launch-title {
  font-size: 1.55em;
  font-weight: 700;
}
.psylaunch-sidebar row {
  border-radius: 8px;
  margin: 2px 6px;
  padding: 6px 10px;
}
"""


def _is_hex_color(value: object) -> bool:
    if not isinstance(value, str) or len(value) != 7 or value[0] != "#":
        return False
    return all(c in "0123456789abcdefABCDEF" for c in value[1:])


def _load_css(product_theme: dict[str, str] | None = None) -> None:
    display = Gdk.Display.get_default()
    if display is None:
        return
    provider = Gtk.CssProvider()
    provider.load_from_data(SHELL_CSS)
    Gtk.StyleContext.add_provider_for_display(
        display,
        provider,
        Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION,
    )
    if not product_theme:
        return
    overrides: list[str] = []
    hero_start = product_theme.get("heroStart") if _is_hex_color(product_theme.get("heroStart")) else None
    hero_end = product_theme.get("heroEnd") if _is_hex_color(product_theme.get("heroEnd")) else None
    if hero_start or hero_end:
        hs = hero_start or "#1b2838"
        he = hero_end or "#0f172a"
        overrides.append(f".psylaunch-hero {{ background-image: linear-gradient(125deg, {hs} 0%, {he} 100%); }}")
    pill_bg = product_theme.get("pillBackground") if _is_hex_color(product_theme.get("pillBackground")) else None
    pill_fg = product_theme.get("pillForeground") if _is_hex_color(product_theme.get("pillForeground")) else None
    if pill_bg or pill_fg:
        parts = []
        if pill_bg:
            parts.append(f"background-color: {pill_bg};")
        if pill_fg:
            parts.append(f"color: {pill_fg};")
        overrides.append(f".psylaunch-pill {{ {' '.join(parts)} }}")
    accent = product_theme.get("accent") if _is_hex_color(product_theme.get("accent")) else None
    if accent:
        overrides.append(f"@define-color accent_bg_color {accent};")
        overrides.append(f"@define-color accent_color {accent};")
    if overrides:
        override_provider = Gtk.CssProvider()
        override_provider.load_from_data("\n".join(overrides).encode("utf-8"))
        Gtk.StyleContext.add_provider_for_display(
            display,
            override_provider,
            Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION + 1,
        )


def _icon_name(key: str) -> str:
    return {
        "home": "go-home-symbolic",
        "display": "video-display-symbolic",
        "graphics": "applications-graphics-symbolic",
        "audio": "audio-speakers-symbolic",
        "controller": "input-gaming-symbolic",
        "keyboard": "input-keyboard-symbolic",
        "accessibility": "preferences-desktop-accessibility-symbolic",
        "gameplay": "applications-games-symbolic",
        "fixes": "applications-engineering-symbolic",
        "cheats": "starred-symbolic",
        "mods": "application-x-addon-symbolic",
        "launch": "media-playback-start-symbolic",
        "people": "system-users-symbolic",
        "globe": "network-workgroup-symbolic",
        "museum": "folder-pictures-symbolic",
        "info": "dialog-information-symbolic",
        "settings": "emblem-system-symbolic",
    }.get(key, "applications-games-symbolic")


class PsylaunchWindow(Adw.ApplicationWindow):
    def __init__(
        self,
        app: Adw.Application,
        session: RuntimeSession,
        runner: GameAdapterRunner | None,
        theme: str,
        *,
        is_demo: bool = False,
        install_path: Path | None = None,
        enable_pad_poll: bool = True,
    ) -> None:
        self.session = session
        self.manifest = session.manifest
        self.runner = runner
        self.theme_name = theme
        self._is_demo = is_demo
        self._install_path = install_path
        self.ui = self.manifest.ui_strings
        self._game_proc: subprocess.Popen[bytes] | None = None
        self._game_pid = 0
        self._game_started_at = 0.0
        self._watching_external = False
        self._last_external_scan = 0.0
        self._launch_state = "idle"
        self._watch_source: int | None = None
        self._available_update: ReleaseUpdate | None = None
        self._update_in_progress = False
        self._update_cancel_event: threading.Event | None = None
        self._active_prep: PreparationCoordinator | None = None
        self._prep_dialog: Gtk.Window | None = None

        super().__init__(application=app, title=self.manifest.product_name)
        self.set_default_size(980, 720)
        self.set_size_request(460, 520)

        self._nav_rows: dict[str, Gtk.ListBoxRow] = {}
        self._rendered_controls: dict[str, RenderedControl] = {}
        self._tab_pages: dict[str, tuple[Gtk.Widget, list[tuple[Gtk.Widget, Any]], list[RenderedControl]]] = {}
        self._section_expanders: dict[str, Adw.ExpanderRow] = {}
        self._hosting_dynamic_group: Adw.PreferencesGroup | None = None
        self._hosting_controls: dict[str, RenderedControl] = {}
        self._hosting_built_mode: str | None = None
        self._home_rows: dict[str, tuple[Adw.ActionRow, Any]] = {}
        self._home_row_badges: dict[str, tuple[Gtk.Label, str]] = {}
        self._status_bar_label: Gtk.Label | None = None
        self._controller_hints_label: Gtk.Label | None = None
        self._browser_all_lobbies: list[PsyNetLobby] = []
        self._browser_lobbies: list[PsyNetLobby] = []
        self._browser_filter_mode: str = "all"
        self._browser_last_status: str = ""
        self._browser_filter_btns: dict[str, Gtk.ToggleButton] = {}
        self._browser_server_entry: Gtk.Entry | None = None
        self._browser_server_expander: Gtk.Expander | None = None
        self._browser_selected_key: tuple[str, str, int] | None = None
        self._browser_list: Gtk.ListBox | None = None
        self._browser_status_lbl: Gtk.Label | None = None
        self._browser_join_btn: Gtk.Button | None = None
        self._browser_relay_endpoint: Any = None
        self._multiplayer_stack: Gtk.Stack | None = None
        self._multiplayer_view_btns: dict[str, Gtk.ToggleButton] = {}
        self._multiplayer_view_guard = False
        self._lan_scanner: LanBeaconScanner | None = None
        self._direct_join_probe_in_flight = False
        self._browser_ping_in_flight = False
        self._psynet_poll_in_flight = False
        self._active_launch_mode = "default"
        self._pad_poller = LinuxPadPoller()
        self._pad_nav = ControllerNavProcessor()
        self._capturing_rebind = False
        self._controller_connected = False
        self._controller_style = "none"
        self._pad_source: int | None = None
        self._is_headless = not enable_pad_poll
        self._last_psynet_status = ""
        self._edition_cache_dir: str | None = None
        self._edition_cache_val: Any = None
        self._onboarding_box: Gtk.Box | None = None
        self._discovered_installs: list[Any] = []
        self._discovered_installers: list[Any] = []
        self._extract_cancel_event: threading.Event | None = None
        self._extract_in_progress = False
        self._extract_dialog: Gtk.Window | None = None
        self._choose_game_dialog: Gtk.Window | None = None
        self._snapshots_dialog: Gtk.Window | None = None
        self._pending_recovery_error: str | None = None

        self._build_ui()
        self.connect("notify::is-active", self._on_active_changed)
        self.connect("close-request", self._on_close_request)
        self._refresh_all()
        if not self._is_demo and not self._is_headless:
            jpath = self.session.data_dir / "addons" / "journal.json"
            mpath = self.session.data_dir / "mp-mod-suspension.json"
            if (self._path_exists_or_inaccessible(jpath) or self._path_exists_or_inaccessible(mpath)) and not is_game_running_externally(
                self.session.data_dir,
                self.session.game_dir,
                self.manifest,
                self.runner,
                is_demo=False,
            ):
                self._ensure_pending_recovery_resolved()
            if self.session.json_store.recovered_from_corruption:
                bak = self.session.json_store.corrupt_backup_path
                bak_name = bak.name if bak is not None else ""
                self._set_status(ui_text(self.ui, "ui.settings.recovered_corrupt", backup=bak_name))
            elif self.session.legacy_config_imported_this_session:
                msg = self.session.legacy_import_message or self.ui["ui.settings.legacy_imported"]
                self._set_status(msg)
        if enable_pad_poll:
            self._pad_source = GLib.timeout_add(30, self._poll_controller)

    def _invalidate_edition_cache(self) -> None:
        self._edition_cache_dir = None
        self._edition_cache_val = None

    def _get_edition_verification(self, *, force_refresh: bool = False) -> Any:
        gd_str = str(self.session.game_dir)
        if not force_refresh and self._edition_cache_val is not None and self._edition_cache_dir == gd_str:
            return self._edition_cache_val
        invoke_adapter = (not self._is_demo and not self._is_headless and self.runner is not None)
        res = verify_game_edition(
            self.session.game_dir,
            self.manifest,
            adapter_runner=(self.runner if invoke_adapter else None),
            data_dir=(self.session.data_dir if invoke_adapter else None),
            invoke_adapter=invoke_adapter,
        )
        self._edition_cache_dir = gd_str
        self._edition_cache_val = res
        return res

    def _game_ready(self) -> bool:
        return bool(self._get_edition_verification().ready)

    def _build_ui(self) -> None:
        root_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL)
        self.set_content(root_box)

        # Sidebar
        sidebar_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        sidebar_box.set_size_request(220, -1)
        sidebar_box.set_margin_top(12)
        sidebar_box.set_margin_bottom(12)
        sidebar_box.set_margin_start(8)
        sidebar_box.set_margin_end(8)

        brand_lbl = Gtk.Label(label=self.manifest.product_name, xalign=0.0, wrap=True)
        brand_lbl.add_css_class("heading")
        brand_lbl.set_margin_start(8)
        sidebar_box.append(brand_lbl)

        self.search_entry = Gtk.SearchEntry(placeholder_text=self.ui["ui.search.placeholder"])
        self.search_entry.update_property(
            [Gtk.AccessibleProperty.LABEL],
            [self.ui["ui.search.placeholder"]],
        )
        self.search_entry.connect("search-changed", self._on_search_changed)
        sidebar_box.append(self.search_entry)

        self.search_results_list = Gtk.ListBox(selection_mode=Gtk.SelectionMode.NONE)
        self.search_results_list.set_visible(False)
        sidebar_box.append(self.search_results_list)

        self.nav_list = Gtk.ListBox(selection_mode=Gtk.SelectionMode.SINGLE)
        self.nav_list.add_css_class("navigation-sidebar")
        self.nav_list.add_css_class("psylaunch-sidebar")
        self.nav_list.connect("row-selected", self._on_nav_selected)
        sidebar_box.append(self.nav_list)

        self.sidebar_box = sidebar_box
        self.sidebar_sep = Gtk.Separator(orientation=Gtk.Orientation.VERTICAL)
        root_box.append(self.sidebar_box)
        root_box.append(self.sidebar_sep)

        # Main content area
        right_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        right_box.set_hexpand(True)
        right_box.set_vexpand(True)

        header = Adw.HeaderBar()
        self.btn_back = Gtk.Button(label=self.ui["ui.nav.back"])
        self.btn_back.update_property([Gtk.AccessibleProperty.LABEL], [self.ui["ui.nav.back"]])
        self.btn_back.set_visible(False)
        self.btn_back.connect("clicked", lambda _b: self.show_page("home"))
        header.pack_start(self.btn_back)
        self.header_title = Gtk.Label(label=self.ui["ui.nav.home"])
        self.header_title.add_css_class("heading")
        header.set_title_widget(self.header_title)
        self.btn_simple_mode = Gtk.ToggleButton(label=self.ui["ui.simple_mode.label"])
        self.btn_simple_mode.set_tooltip_text(self.ui["ui.simple_mode.tooltip"])
        self.btn_simple_mode.update_property([Gtk.AccessibleProperty.LABEL], [self.ui["ui.simple_mode.label"]])
        self.btn_simple_mode.set_active(self.session.get_simple_mode())
        self.btn_simple_mode.set_visible(False)
        self.btn_simple_mode.connect("toggled", self._on_simple_mode_toggled)
        self.btn_restore = Gtk.Button(label=self.ui["ui.tab.restore_defaults"])
        self.btn_restore.set_visible(False)
        self.btn_restore.connect("clicked", self._on_restore_clicked)
        header.pack_end(self.btn_restore)
        header.pack_end(self.btn_simple_mode)
        right_box.append(header)

        self.stack = Gtk.Stack(transition_type=Gtk.StackTransitionType.NONE)
        self.stack.set_hexpand(True)
        self.stack.set_vexpand(True)
        right_box.append(self.stack)

        self._status_bar_label = Gtk.Label(xalign=0.0, wrap=True, margin_start=16, margin_end=16, margin_bottom=6)
        self._status_bar_label.add_css_class("caption")
        self._status_bar_label.add_css_class("dim-label")
        self._status_bar_label.set_visible(False)
        right_box.append(self._status_bar_label)

        self._controller_hints_label = Gtk.Label(xalign=0.0, wrap=True, margin_top=4, margin_start=16, margin_end=16, margin_bottom=8)
        self._controller_hints_label.add_css_class("caption")
        self._controller_hints_label.add_css_class("dim-label")
        self._controller_hints_label.set_visible(False)
        right_box.append(self._controller_hints_label)

        root_box.append(right_box)

        # Add Home landing view (full-window, not a sidebar tab)
        home_page = self._build_home_page()
        self.stack.add_named(home_page, "home")

        # Add dynamic tabs from manifest
        for tab in self.manifest.tabs:
            self._add_nav_row(tab.id, tab.title, tab.icon)
            if tab.kind == "hosting":
                page = self._build_hosting_page(tab)
            elif tab.kind == "room_browser":
                page = self._build_room_browser_page(tab)
            elif tab.kind == "multiplayer":
                page = self._build_multiplayer_page(tab)
            else:
                page = self._build_settings_page(tab)
            self.stack.add_named(page, tab.id)

        self.show_page("home")

    def _add_nav_row(self, page_id: str, title: str, icon_key: str) -> None:
        row = Gtk.ListBoxRow()
        row.page_id = page_id  # type: ignore[attr-defined]
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=10)
        box.append(Gtk.Image.new_from_icon_name(_icon_name(icon_key)))
        lbl = Gtk.Label(label=title, xalign=0.0, hexpand=True)
        box.append(lbl)
        row.set_child(box)
        row.update_property([Gtk.AccessibleProperty.LABEL], [title])
        self.nav_list.append(row)
        self._nav_rows[page_id] = row

    def _build_home_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        clamp = Adw.Clamp(maximum_size=680, margin_top=16, margin_bottom=20, margin_start=20, margin_end=20)
        col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=14)
        clamp.set_child(col)
        scroll.set_child(clamp)

        # Hero banner
        hero = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=16)
        hero.add_css_class("psylaunch-hero")
        if self.manifest.product_icon_path and self.manifest.product_icon_path.is_file():
            pic = Gtk.Picture.new_for_filename(str(self.manifest.product_icon_path))
            pic.set_size_request(56, 56)
            pic.set_can_shrink(True)
            hero.append(pic)

        hero_text = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True)
        if self.manifest.product_eyebrow:
            eye = Gtk.Label(label=self.manifest.product_eyebrow, xalign=0.0, wrap=True)
            eye.add_css_class("caption")
            eye.add_css_class("dim-label")
            hero_text.append(eye)

        title_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        hero_title = Gtk.Label(label=self.manifest.product_name, xalign=0.0, wrap=True)
        hero_title.add_css_class("title-2")
        title_row.append(hero_title)
        if self.manifest.product_version:
            ver = Gtk.Label(label=f"v{self.manifest.product_version}", valign=Gtk.Align.CENTER)
            ver.add_css_class("psylaunch-pill")
            title_row.append(ver)
        hero_text.append(title_row)

        if self.manifest.product_subtitle:
            sub = Gtk.Label(label=self.manifest.product_subtitle, xalign=0.0, wrap=True)
            sub.add_css_class("dim-label")
            hero_text.append(sub)
        hero.append(hero_text)

        menu_model = Gio.Menu()
        menu_model.append(self.ui["ui.home.menu.settings"], "win.settings")
        menu_model.append(self.ui["ui.home.menu.whats_new"], "win.whats-new")
        menu_model.append(self.ui["ui.home.menu.problem_report"], "win.problem-report")
        menu_model.append(self.ui["ui.home.menu.open_game_folder"], "win.open-game-folder")
        menu_model.append(self.ui["ui.home.menu.about"], "win.about")
        menu_btn = Gtk.MenuButton(label=self.ui["ui.home.menu"], menu_model=menu_model, valign=Gtk.Align.CENTER)
        self.menu_btn = menu_btn
        hero.append(menu_btn)
        col.append(hero)

        self._register_window_actions()

        # Non-blocking Update InfoBar slot (hidden when up to date)
        self.update_bar = Gtk.InfoBar(visible=False)
        self.update_label = Gtk.Label(label="", xalign=0.0, wrap=True, hexpand=True)
        self.update_bar.add_child(self.update_label)
        self.btn_update_notes = Gtk.Button(label=self.ui["ui.update.whats_new"])
        self.btn_update_notes.connect("clicked", lambda _b: self._on_whats_new())
        self.update_bar.add_action_widget(self.btn_update_notes, 1)
        self.btn_update_action = Gtk.Button(label=self.ui["ui.update.open_release"])
        self.btn_update_action.connect("clicked", lambda _b: self._on_update_action())
        self.update_bar.add_action_widget(self.btn_update_action, 2)
        self.btn_update_dismiss = Gtk.Button(label=self.ui["ui.update.dismiss"])
        self.btn_update_dismiss.connect("clicked", lambda _b: self._on_update_dismiss_or_cancel())
        self.update_bar.add_action_widget(self.btn_update_dismiss, 3)
        col.append(self.update_bar)

        self._players_online_lbl = Gtk.Label(xalign=0.0, visible=False)
        self._players_online_lbl.add_css_class("psylaunch-badge")
        col.append(self._players_online_lbl)

        # Primary Launch Button
        self.launch_btn = Gtk.Button()
        self.launch_btn.add_css_class("suggested-action")
        self.launch_btn.add_css_class("psylaunch-launch")
        launch_inner = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=14, halign=Gtk.Align.CENTER)
        self.launch_icon = Gtk.Image.new_from_icon_name("media-playback-start-symbolic")
        self.launch_icon.set_pixel_size(24)
        launch_labels = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        self.launch_title_lbl = Gtk.Label(label=self.manifest.home.launch_title, xalign=0.0, wrap=True)
        self.launch_title_lbl.add_css_class("psylaunch-launch-title")
        self.launch_sub_lbl = Gtk.Label(label=self.manifest.home.launch_subtitle, xalign=0.0, wrap=True)
        launch_labels.append(self.launch_title_lbl)
        if self.manifest.home.launch_subtitle:
            launch_labels.append(self.launch_sub_lbl)
        launch_inner.append(self.launch_icon)
        launch_inner.append(launch_labels)
        self.launch_btn.set_child(launch_inner)
        self.launch_btn.update_property(
            [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
            [self.manifest.home.launch_title, self.manifest.home.launch_subtitle],
        )
        self.launch_btn.connect("clicked", lambda _b: self._start_game())
        col.append(self.launch_btn)

        # Quick-action rows
        actions_group = Adw.PreferencesGroup()
        for row_spec in self.manifest.home.rows:
            arow = Adw.ActionRow(
                title=row_spec.title,
                subtitle=row_spec.subtitle,
                activatable=True,
                title_lines=0,
                subtitle_lines=0,
                use_markup=False,
            )
            arow.add_prefix(Gtk.Image.new_from_icon_name(_icon_name(row_spec.icon)))
            if row_spec.badge or row_spec.dynamic_badge == "psynet_online_players":
                badge = Gtk.Label(label=row_spec.badge or "", valign=Gtk.Align.CENTER)
                badge.add_css_class("psylaunch-badge")
                badge.set_visible(bool(row_spec.badge))
                arow.add_suffix(badge)
                if row_spec.dynamic_badge == "psynet_online_players":
                    self._home_row_badges[row_spec.id] = (badge, row_spec.badge or "")
            arow.add_suffix(Gtk.Image.new_from_icon_name("go-next-symbolic"))
            arow.update_property(
                [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
                [row_spec.title, row_spec.subtitle],
            )
            arow.connect("activated", lambda _r, spec=row_spec: self._on_home_row_activated(spec))
            actions_group.add(arow)
            self._home_rows[row_spec.id] = (arow, row_spec)
        col.append(actions_group)

        # First-run / missing-game onboarding card (shown only in live mode when game is missing)
        self._onboarding_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8, visible=False)
        col.append(self._onboarding_box)

        # Game copy footer
        footer_group = Adw.PreferencesGroup()
        self.footer_row = Adw.ActionRow(title="", subtitle="", title_lines=0, subtitle_lines=0, use_markup=False)
        self.btn_choose_game = Gtk.Button(label=self.ui["ui.home.choose_game"], valign=Gtk.Align.CENTER)
        self.btn_choose_game.connect("clicked", self._on_choose_game)
        self.footer_row.add_suffix(self.btn_choose_game)
        footer_group.add(self.footer_row)
        col.append(footer_group)

        drop_target = Gtk.DropTarget.new(Gio.File, Gdk.DragAction.COPY)
        drop_target.connect("drop", self._on_file_dropped)
        scroll.add_controller(drop_target)

        return scroll

    def _register_window_actions(self) -> None:
        for name, cb in (
            ("settings", self._on_open_settings),
            ("whats-new", self._on_whats_new),
            ("problem-report", self._on_generate_problem_report),
            ("open-game-folder", self._on_open_game_folder),
            ("about", self._on_about),
        ):
            act = Gio.SimpleAction.new(name, None)
            act.connect("activate", lambda _a, _p, fn=cb: fn())
            self.add_action(act)

    def _on_open_settings(self) -> None:
        for tab in self.manifest.tabs:
            if self.session.is_visible(tab.visible_when):
                self.show_page(tab.id)
                return

    def _build_settings_page(self, tab) -> Gtk.Widget:
        page = Adw.PreferencesPage()
        sec_widgets: list[tuple[Gtk.Widget, Any]] = []
        rendered_in_tab: list[RenderedControl] = []

        for sec in tab.sections:
            if sec.collapsible:
                group = Adw.PreferencesGroup()
                exp = Adw.ExpanderRow(
                    title=sec.title or "",
                    subtitle=sec.subtitle or "",
                    title_lines=0,
                    subtitle_lines=0,
                    use_markup=False,
                )
                exp.set_expanded(not sec.default_collapsed)
                container = exp
                self._section_expanders[f"{tab.id}:{sec.id}"] = exp
            else:
                group = Adw.PreferencesGroup(title=GLib.markup_escape_text(sec.title or ""), description=GLib.markup_escape_text(sec.subtitle or ""))
                container = group
            for ctrl in sec.controls:
                binding = ControlBinding(
                    id=ctrl.id,
                    type=ctrl.type,
                    title=ctrl.title,
                    subtitle=ctrl.subtitle,
                    choices=self.session.resolve_choices(ctrl),
                    unit=ctrl.unit,
                    button_label=ctrl.button_label,
                    placeholder=ctrl.placeholder,
                    picker_mode=ctrl.picker_mode,
                    min_value=ctrl.min_value,
                    max_value=ctrl.max_value,
                    step=ctrl.step,
                    builtin_action=ctrl.builtin_action,
                    action_id=ctrl.action_id,
                    actions=ctrl.actions,
                    presets=ctrl.presets,
                    callouts=ctrl.callouts,
                    link_key=ctrl.link_key,
                    binding_control_id=ctrl.binding_control_id,
                    subtitle_preview=ctrl.subtitle_preview,
                    supported_types=self.session.resolve_diagram_supported_types(ctrl) if ctrl.type == "controller_diagram" else (),
                    diagram_layout_fn=(lambda c=ctrl: self.session.resolve_diagram_layout(c)) if ctrl.type == "controller_diagram" else None,
                    diagram_callouts_fn=(lambda c=ctrl: self.session.resolve_diagram_callouts(c)) if ctrl.type == "controller_diagram" else None,
                    diagram_extra_hints_fn=(lambda lay, c=ctrl: self.session.resolve_diagram_extra_hints(c, lay)) if ctrl.type == "controller_diagram" else None,
                    nintendo_confirm_east=self.manifest.nintendo_confirm_east,
                    details_pane=ctrl.details_pane,
                    show_conflicts=ctrl.show_conflicts,
                    allow_zip_drop=ctrl.allow_zip_drop,
                    on_status=self._set_status,
                    getter=lambda cid=ctrl.id: self.session.get_value(cid),
                    setter=lambda val, cid=ctrl.id: self._set_control_value(cid, val),
                    is_visible=lambda c=ctrl, s=sec, t=tab: (
                        self.session.is_visible(t.visible_when)
                        and not self.session.is_tab_hidden_by_simple_mode(t.id)
                        and self.session.is_visible(s.visible_when)
                        and self.session.is_visible(c.visible_when)
                        and not self.session.is_control_hidden_by_simple_mode(c.id)
                    ),
                    is_enabled=lambda c=ctrl: self.session.is_control_enabled(c),
                )
                rc = build_control_widget(
                    binding,
                    session=self.session,
                    parent_window=self,
                    on_changed=self._refresh_all,
                    on_action=self._on_control_action,
                    game_ready_fn=self._game_ready,
                )
                if sec.collapsible:
                    container.add_row(rc.widget)
                else:
                    container.add(rc.widget)
                self._rendered_controls[ctrl.id] = rc
                rendered_in_tab.append(rc)
            if sec.collapsible:
                group.add(container)
            page.add(group)
            sec_widgets.append((group, sec.visible_when))

        self._tab_pages[tab.id] = (page, sec_widgets, rendered_in_tab)
        return page

    def _build_hosting_page(self, tab) -> Gtk.Widget:
        page = Adw.PreferencesPage()
        self._hosting_page = page
        self._hosting_groups: list[Adw.PreferencesGroup] = []
        self._rebuild_hosting_page()
        self._tab_pages[tab.id] = (page, [], list(self._hosting_controls.values()))
        return page

    def _rebuild_hosting_page(self, force: bool = False) -> None:
        cur_mode = self.session.get_hosting_mode()
        if not force and self._hosting_built_mode == cur_mode and self._hosting_controls:
            for rc in self._hosting_controls.values():
                rc.refresh()
            return
        for g in self._hosting_groups:
            self._hosting_page.remove(g)
        self._hosting_groups.clear()
        self._hosting_controls.clear()
        self._hosting_built_mode = cur_mode

        for sec in synthesize_hosting_sections(self.session):
            group = Adw.PreferencesGroup(title=GLib.markup_escape_text(sec["title"] or ""), description=GLib.markup_escape_text(sec["subtitle"] or ""))
            for c in sec["controls"]:
                cid = c["id"]
                rule_key = c.get("rule_key")
                if cid == "hosting_mode":
                    getter = self.session.get_hosting_mode
                    setter = lambda v: self.session.set_hosting_mode(str(v), save=True)
                elif cid == "hosting_world":
                    getter = self.session.get_hosting_world
                    setter = lambda v: self.session.set_hosting_world(str(v), save=True)
                elif cid == "hosting_room_name":
                    getter = self.session.get_hosting_room_name
                    setter = lambda v: self.session.set_hosting_room_name(str(v), save=True)
                elif cid == "hosting_visibility":
                    getter = self.session.get_hosting_visibility
                    setter = lambda v: self.session.set_hosting_visibility(str(v), save=True)
                elif cid == "hosting_room_code":
                    getter = self.session.get_hosting_room_code
                    setter = lambda v: self.session.set_hosting_room_code(str(v))
                elif cid == "hosting_password":
                    getter = self.session.get_hosting_password
                    setter = lambda v: self.session.set_hosting_password(str(v))
                elif cid == "hosting_port":
                    getter = self.session.get_hosting_port
                    setter = lambda v: self.session.set_hosting_port(int(float(v)), save=True)
                elif cid == "hosting_save_slot":
                    getter = self.session.get_hosting_save_slot
                    setter = lambda v: self.session.set_hosting_save_slot(str(v), save=True)
                elif cid == "hosting_lan_ip":
                    getter = detect_lan_ip
                    setter = lambda _v: None
                else:
                    getter = lambda rk=rule_key: self.session.get_hosting_rule(rk)
                    setter = lambda v, rk=rule_key: self.session.set_hosting_rule(rk, v, save=True)

                binding = ControlBinding(
                    id=cid,
                    type=c["type"],
                    title=c["title"],
                    subtitle=c["subtitle"],
                    choices=c["choices"],
                    unit=c["unit"],
                    button_label=c["button_label"],
                    placeholder=c["placeholder"],
                    picker_mode="",
                    min_value=c["min"],
                    max_value=c["max"],
                    step=c["step"],
                    builtin_action=None,
                    action_id=None,
                    getter=getter,
                    setter=setter,
                    is_visible=lambda vis=c["visible"], cid=c["id"]: bool(vis) and not self.session.is_control_hidden_by_simple_mode(cid),
                    is_enabled=lambda: True,
                )
                rc = build_control_widget(
                    binding,
                    session=self.session,
                    parent_window=self,
                    on_changed=self._on_hosting_changed,
                    on_action=self._on_control_action,
                    game_ready_fn=self._game_ready,
                )
                rc.refresh()
                group.add(rc.widget)
                self._hosting_controls[cid] = rc
            group.set_visible(any(bool(c["visible"]) for c in sec["controls"]))
            self._hosting_page.add(group)
            self._hosting_groups.append(group)

        start_group = Adw.PreferencesGroup()
        actions_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
        import_btn = Gtk.Button(label=self.ui["ui.hosting.import_setup"])
        import_btn.connect("clicked", lambda _b: self._on_import_hosting_setup())
        export_btn = Gtk.Button(label=self.ui["ui.hosting.export_setup"])
        export_btn.connect("clicked", lambda _b: self._on_export_hosting_setup())
        start_btn = Gtk.Button(label=self.ui["ui.hosting.start"])
        start_btn.add_css_class("suggested-action")
        start_btn.connect("clicked", lambda _b: self._start_game(launch_mode="multiplayer_host"))
        actions_box.append(import_btn)
        actions_box.append(export_btn)
        actions_box.append(start_btn)
        start_group.add(actions_box)
        self._hosting_page.add(start_group)
        self._hosting_groups.append(start_group)

    def _build_multiplayer_page(self, tab: Any) -> Gtk.Widget:
        outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        bar = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=12, margin_start=20, margin_end=20, margin_bottom=4)
        linked = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL)
        linked.add_css_class("linked")
        self._multiplayer_view_btns = {}
        self._multiplayer_view_guard = False
        for mode, key in (("join", "ui.multiplayer.view_join"), ("host", "ui.multiplayer.view_host")):
            tb = Gtk.ToggleButton(label=self.ui[key])
            tb.set_active(mode == "join")
            tb.connect("toggled", self._on_multiplayer_view_toggled, mode)
            self._multiplayer_view_btns[mode] = tb
            linked.append(tb)
        bar.append(linked)
        outer.append(bar)

        mp_stack = Gtk.Stack()
        mp_stack.set_vexpand(True)
        join_page = self._build_room_browser_page(tab)
        mp_stack.add_named(join_page, "join")
        if self.manifest.hosting is not None:
            host_page = self._build_hosting_page(tab)
            mp_stack.add_named(host_page, "host")
        mp_stack.set_visible_child_name("join")
        self._multiplayer_stack = mp_stack
        outer.append(mp_stack)
        self._tab_pages[tab.id] = (outer, [], list(self._hosting_controls.values()))
        return outer

    def _on_multiplayer_view_toggled(self, btn: Gtk.ToggleButton, mode: str) -> None:
        if self._multiplayer_view_guard:
            return
        cur = self._multiplayer_stack.get_visible_child_name() if self._multiplayer_stack is not None else "join"
        if not btn.get_active():
            if cur == mode:
                self._multiplayer_view_guard = True
                btn.set_active(True)
                self._multiplayer_view_guard = False
            return
        self._set_multiplayer_sub_view(mode)

    def _set_multiplayer_sub_view(self, mode: str) -> None:
        target = "host" if (mode == "host" and self._multiplayer_stack is not None and self._multiplayer_stack.get_child_by_name("host") is not None) else "join"
        if self._multiplayer_stack is not None:
            self._multiplayer_stack.set_visible_child_name(target)
        self._multiplayer_view_guard = True
        for m, other in self._multiplayer_view_btns.items():
            other.set_active(m == target)
        self._multiplayer_view_guard = False

    def _build_room_browser_page(self, tab: Any) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        clamp = Adw.Clamp(maximum_size=760, margin_top=16, margin_bottom=20, margin_start=20, margin_end=20)
        col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
        clamp.set_child(col)
        scroll.set_child(clamp)

        header = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        title_lbl = Gtk.Label(label=self.ui["ui.browser.title"], xalign=0.0, hexpand=True)
        title_lbl.add_css_class("title-2")
        header.append(title_lbl)

        refresh_btn = Gtk.Button(label=self.ui["ui.browser.refresh"])
        refresh_btn.connect("clicked", lambda _b: self._manual_browser_refresh())
        host_btn = Gtk.Button(label=self.ui["ui.browser.host"])
        host_btn.connect("clicked", lambda _b: self._on_browser_host_clicked())
        join_btn = Gtk.Button(label=self.ui["ui.browser.join"])
        join_btn.add_css_class("suggested-action")
        join_btn.set_sensitive(False)
        join_btn.connect("clicked", lambda _b: self._on_browser_join_clicked())
        self._browser_join_btn = join_btn

        header.append(refresh_btn)
        header.append(host_btn)
        header.append(join_btn)
        col.append(header)

        direct_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        direct_entry = Gtk.Entry(placeholder_text=self.ui["ui.browser.direct_placeholder"], hexpand=True)
        direct_entry.update_property([Gtk.AccessibleProperty.LABEL], [self.ui["ui.browser.direct_placeholder"]])
        direct_btn = Gtk.Button(label=self.ui["ui.browser.direct_join"])
        direct_btn.connect("clicked", lambda _b: self._on_browser_direct_join())
        direct_entry.connect("activate", lambda _e: self._on_browser_direct_join())
        self._browser_direct_entry = direct_entry
        direct_box.append(direct_entry)
        direct_box.append(direct_btn)
        col.append(direct_box)

        filter_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        linked = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL)
        linked.add_css_class("linked")
        self._browser_filter_btns = {}
        self._browser_filter_guard = False
        for mode, key in (
            ("all", "ui.browser.filter_all"),
            ("online", "ui.browser.filter_online"),
            ("local", "ui.browser.filter_local"),
        ):
            tb = Gtk.ToggleButton(label=self.ui[key])
            tb.set_active(mode == self._browser_filter_mode)
            tb.connect("toggled", self._on_browser_filter_toggled, mode)
            self._browser_filter_btns[mode] = tb
            linked.append(tb)
        filter_row.append(linked)
        col.append(filter_row)

        expander = Gtk.Expander(label=self.ui["ui.browser.advanced"], expanded=False)
        adv_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=6)
        srv_lbl = Gtk.Label(label=self.ui["ui.browser.server_label"])
        srv_entry = Gtk.Entry(placeholder_text=self.ui["ui.browser.server_placeholder"], hexpand=True)
        srv_entry.update_property([Gtk.AccessibleProperty.LABEL], [self.ui["ui.browser.server_label"]])
        srv_entry.set_text(self.session.get_psynet_server_override())
        srv_entry.connect("activate", lambda _e: self._apply_browser_server_override())
        ping_btn = Gtk.Button(label=self.ui["ui.browser.ping_server"])
        ping_btn.connect("clicked", lambda _b: self._ping_browser_server())
        apply_btn = Gtk.Button(label=self.ui["ui.browser.server_apply"])
        apply_btn.add_css_class("suggested-action")
        apply_btn.connect("clicked", lambda _b: self._apply_browser_server_override())
        reset_btn = Gtk.Button(label=self.ui["ui.browser.server_reset"])
        reset_btn.connect("clicked", lambda _b: self._reset_browser_server_override())
        adv_box.append(srv_lbl)
        adv_box.append(srv_entry)
        adv_box.append(ping_btn)
        adv_box.append(apply_btn)
        adv_box.append(reset_btn)
        expander.set_child(adv_box)
        self._browser_server_entry = srv_entry
        self._browser_server_expander = expander
        col.append(expander)

        status_lbl = Gtk.Label(label=self.ui["ui.browser.empty"], xalign=0.0)
        status_lbl.add_css_class("dim-label")
        self._browser_status_lbl = status_lbl
        col.append(status_lbl)

        listbox = Gtk.ListBox(selection_mode=Gtk.SelectionMode.SINGLE)
        listbox.add_css_class("boxed-list")
        listbox.connect("row-selected", self._on_browser_row_selected)
        listbox.connect("row-activated", lambda _lb, _r: self._on_browser_join_clicked())
        self._browser_list = listbox
        col.append(listbox)

        if self._is_demo:
            mp = self.manifest.capabilities.get("multiplayer") or {}
            pv = int(mp.get("protocolVersion") or 1)
            self._render_browser_lobbies(sample_browser_lobbies(pv), status_text="")

        return scroll

    def _on_browser_filter_toggled(self, btn: Gtk.ToggleButton, mode: str) -> None:
        if getattr(self, "_browser_filter_guard", False):
            return
        if not btn.get_active():
            if self._browser_filter_mode == mode:
                self._browser_filter_guard = True
                btn.set_active(True)
                self._browser_filter_guard = False
            return
        self._browser_filter_mode = mode
        self._browser_filter_guard = True
        for m, other in self._browser_filter_btns.items():
            other.set_active(m == mode)
        self._browser_filter_guard = False
        self._render_browser_lobbies(self._browser_all_lobbies, status_text=self._browser_last_status)

    def _apply_browser_server_override(self) -> None:
        if self._browser_server_entry is None:
            return
        raw = self._browser_server_entry.get_text().strip()
        if not self.session.set_psynet_server_override(raw, save=True):
            if self._browser_status_lbl is not None:
                self._browser_status_lbl.set_label(self.ui["ui.browser.server_invalid"])
                self._browser_status_lbl.set_visible(True)
            return
        self._browser_server_entry.set_text(self.session.get_psynet_server_override())
        self._browser_last_status = ""
        self._manual_browser_refresh()

    def _reset_browser_server_override(self) -> None:
        self.session.set_psynet_server_override("", save=True)
        if self._browser_server_entry is not None:
            self._browser_server_entry.set_text("")
        self._browser_last_status = ""
        self._manual_browser_refresh()

    def _set_browser_status(self, text: str) -> None:
        self._browser_last_status = text
        if self._browser_status_lbl is not None:
            self._browser_status_lbl.set_label(text)
            self._browser_status_lbl.set_visible(bool(text))

    def _ping_browser_server(self) -> None:
        if self._is_demo or self._browser_ping_in_flight:
            return
        mp = self.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True:
            return
        game_id = str(mp.get("psynetGameId") or "").strip()
        if not game_id:
            self._set_browser_status(self.ui["ui.psynet.offline"])
            return
        raw_override = self._browser_server_entry.get_text().strip() if self._browser_server_entry is not None else ""
        target_hp: tuple[str, int] | None = None
        if raw_override:
            target_hp = parse_host_port(raw_override, default_port=PSYNET_DEFAULT_PORT)
            if target_hp is None:
                self._set_browser_status(self.ui["ui.browser.server_invalid"])
                return
        else:
            ep = discover_psynet_server(
                self.manifest.capabilities,
                data_dir=self.session.data_dir,
                server_override=self.session.get_psynet_server_override(),
            )
            if ep is not None:
                target_hp = (ep.host, ep.port)
        if target_hp is None:
            self._set_browser_status(self.ui["ui.psynet.offline"])
            return
        self._browser_ping_in_flight = True
        self._set_browser_status(self.ui["ui.browser.loading"])
        host, port = target_hp

        def _worker() -> None:
            res = PsyNetClient.ping_server(host, port, game_id, timeout_seconds=1.5)

            def _apply() -> bool:
                self._browser_ping_in_flight = False
                if res.ok:
                    msg = ui_text(
                        self.ui,
                        "ui.psynet.server_online",
                        latency_ms=res.latency_ms,
                        public_rooms=res.public_rooms,
                    )
                    if res.server_name:
                        msg = f"{msg} - {res.server_name}"
                    self._set_browser_status(msg)
                else:
                    err_key = res.error_string_key or error_key_for_code(res.error_code or "offline")
                    self._set_browser_status(self.ui.get(err_key, self.ui["ui.psynet.offline"]))
                return False

            GLib.idle_add(_apply)

        threading.Thread(target=_worker, daemon=True).start()

    def _prompt_join_password(self, on_confirm: Any) -> None:
        ask = Gtk.Window(title=self.ui["ui.browser.join"], transient_for=self, modal=True, default_width=360)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
        box.append(Gtk.Label(label=self.ui["ui.browser.password_prompt"], xalign=0))
        entry = Gtk.PasswordEntry()
        entry.set_show_peek_icon(True)
        box.append(entry)
        btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
        cancel_btn = Gtk.Button(label=self.ui["ui.launch.warnings.cancel"])
        cancel_btn.connect("clicked", lambda _b: ask.close())
        ok_btn = Gtk.Button(label=self.ui["ui.browser.join"])
        ok_btn.add_css_class("suggested-action")
        ok_btn.connect("clicked", lambda _b: (pw := entry.get_text(), ask.close(), on_confirm(pw)))
        btns.append(cancel_btn)
        btns.append(ok_btn)
        box.append(btns)
        ask.set_child(box)
        ask.present()
        entry.grab_focus()

    def _on_browser_direct_join(self) -> None:
        entry = getattr(self, "_browser_direct_entry", None)
        if entry is None:
            return
        raw = entry.get_text().strip()
        if not raw:
            return
        scheme = str(self.manifest.product.get("uriScheme") or "").strip()
        allowed = [scheme] if scheme else None
        parsed = parse_psynet_invite(raw, default_port=PSYNET_DEFAULT_PORT, allowed_schemes=allowed)
        if parsed is not None:
            invite = build_join_launch_invite(parsed)
            invite["source"] = "direct_join"
            code = parsed.code
            host = parsed.host
            port = parsed.port
            server = f"{parsed.host}:{parsed.port}"
        else:
            code = ""
            host = ""
            port = 0
            server = ""
            if ":" in raw and "://" not in raw and "@" not in raw:
                h_str, p_str = raw.rsplit(":", 1)
                if p_str.isdigit() and 1 <= int(p_str) <= 65535:
                    host = h_str.strip()
                    port = int(p_str)
                    server = raw
                else:
                    code = raw
            else:
                code = raw
                ep = discover_psynet_server(
                    self.manifest.capabilities,
                    data_dir=self.session.data_dir,
                    server_override=self.session.get_psynet_server_override(),
                )
                if ep is not None:
                    host = ep.host
                    port = ep.port
                    server = f"{ep.host}:{ep.port}"
            invite = {
                "code": code,
                "host": host,
                "port": port,
                "server": server,
                "source": "direct_join",
            }

        def _launch(pw: str = "") -> None:
            if code:
                self.session.set_hosting_room_code(code)
            if pw:
                self.session.set_hosting_password(pw)
            self._start_game(launch_mode="multiplayer_join", invite=invite)

        mp = self.manifest.capabilities.get("multiplayer") or {}
        if self._is_demo or self._is_headless or mp.get("preJoinProbe") is not True:
            _launch("")
            return
        if self._direct_join_probe_in_flight:
            return
        self._direct_join_probe_in_flight = True
        self._set_browser_status(self.ui["ui.browser.probing"])
        game_id = str(mp.get("psynetGameId") or "").strip()
        pv = int(mp.get("protocolVersion") or 1)
        host_probe = mp.get("hostProbe") if isinstance(mp.get("hostProbe"), dict) else None
        raw_hooks = self.manifest.adapter.get("hooks") if isinstance(self.manifest.adapter, dict) else None
        has_probe_hook = isinstance(raw_hooks, list) and "probe_host" in raw_hooks and self.runner is not None
        runner = self.runner
        game_dir = str(self.session.game_dir)
        data_dir = str(self.session.data_dir)
        settings_snap = self.session.all_settings_snapshot(include_secrets=False)
        ctrl_ctx = self.session.build_controller_context()
        target_label = server or code or raw

        def _probe_worker() -> None:
            err_msg = ""
            need_pw = False
            if has_probe_hook and runner is not None:
                try:
                    ares = runner.invoke(
                        "probe_host",
                        game_dir=game_dir,
                        data_dir=data_dir,
                        settings=settings_snap,
                        payload={
                            "host": host,
                            "port": port,
                            "code": code,
                            "server": server,
                            "gameId": game_id,
                            "protocolVersion": pv,
                            "controller": ctrl_ctx,
                        },
                    )
                    if ares.ok and isinstance(ares.result, dict):
                        sc = str(ares.result.get("statusCode") or "unreachable")
                        if sc == "ok":
                            need_pw = ares.result.get("hasPassword") is True
                        else:
                            err_msg = self._probe_status_message(sc, target_label)
                    else:
                        err_msg = ui_text(self.ui, "ui.browser.probe_unreachable", target=target_label)
                except Exception:
                    err_msg = ui_text(self.ui, "ui.browser.probe_unreachable", target=target_label)
            elif code and host and port > 0 and game_id:
                lres = PsyNetClient.lookup_room(host, port, game_id, code, timeout_seconds=1.5, protocol_version=pv)
                if not lres.ok:
                    if lres.error_code in ("wrong_game", "not_found", "unsupported_game", "rate_limit"):
                        ek = lres.error_string_key or error_key_for_code(lres.error_code)
                        err_msg = self.ui.get(ek, ui_text(self.ui, "ui.browser.probe_unreachable", target=target_label))
                    else:
                        err_msg = ui_text(self.ui, "ui.browser.probe_unreachable", target=target_label)
                elif lres.lobby is not None:
                    if not lres.lobby.is_compatible:
                        err_msg = self.ui["ui.browser.probe_incompatible"]
                    elif lres.lobby.max_players > 0 and lres.lobby.players >= lres.lobby.max_players:
                        err_msg = self.ui["ui.browser.probe_full"]
                    else:
                        need_pw = bool(lres.lobby.has_password)
            elif host_probe and host and port > 0:
                pres = probe_udp_host(
                    host,
                    port,
                    str(host_probe.get("requestHex") or ""),
                    str(host_probe.get("responsePrefixHex") or ""),
                    int(host_probe.get("timeoutMs") or 1500),
                )
                if pres.status_code != "ok":
                    err_msg = self._probe_status_message(pres.status_code, f"{host}:{port}")

            def _done() -> bool:
                self._direct_join_probe_in_flight = False
                if err_msg:
                    self._set_browser_status(err_msg)
                    return False
                self._set_browser_status("")
                if need_pw:
                    self._prompt_join_password(_launch)
                else:
                    _launch("")
                return False

            GLib.idle_add(_done)

        threading.Thread(target=_probe_worker, daemon=True).start()

    def _probe_status_message(self, status_code: str, target: str) -> str:
        mapping = {
            "not_found": "ui.psynet.room_not_found",
            "wrong_game": "ui.psynet.wrong_game",
            "incompatible": "ui.browser.probe_incompatible",
            "full": "ui.browser.probe_full",
            "mods_disallowed": "ui.browser.probe_mods_disallowed",
            "refused": "ui.browser.probe_refused",
            "rate_limit": "ui.psynet.rate_limit",
            "unsupported_game": "ui.psynet.unsupported_game",
        }
        key = mapping.get(status_code)
        if key:
            return self.ui[key]
        return ui_text(self.ui, "ui.browser.probe_unreachable", target=target)

    def _lobby_key(self, lobby: PsyNetLobby) -> tuple[str, str, int]:
        return (lobby.code, lobby.host_ip, lobby.port)

    def _on_browser_row_selected(self, _lb: Gtk.ListBox, row: Gtk.ListBoxRow | None) -> None:
        if row is not None and hasattr(row, "lobby_obj"):
            lobby: PsyNetLobby = row.lobby_obj  # type: ignore[attr-defined]
            self._browser_selected_key = self._lobby_key(lobby)
            joinable = lobby.is_compatible and (lobby.max_players <= 0 or lobby.players < lobby.max_players)
            if self._browser_join_btn is not None:
                self._browser_join_btn.set_sensitive(joinable)
        else:
            self._browser_selected_key = None
            if self._browser_join_btn is not None:
                self._browser_join_btn.set_sensitive(False)

    def _render_browser_lobbies(self, lobbies: list[PsyNetLobby], *, status_text: str = "") -> None:
        self._browser_all_lobbies = list(lobbies)
        self._browser_last_status = status_text
        filtered = filter_browser_lobbies(self._browser_all_lobbies, self._browser_filter_mode)
        self._browser_lobbies = list(filtered)
        if self._browser_list is None:
            return
        had_focus = self._browser_list.has_focus() or (self._browser_list.get_focus_child() is not None)
        prev_key = self._browser_selected_key
        while True:
            child = self._browser_list.get_first_child()
            if child is None:
                break
            self._browser_list.remove(child)

        selected_row: Gtk.ListBoxRow | None = None
        for lobby in filtered:
            row = Gtk.ListBoxRow()
            row.lobby_obj = lobby  # type: ignore[attr-defined]
            box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12, margin_top=8, margin_bottom=8, margin_start=12, margin_end=12)
            left = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True)
            title_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
            title = lobby.host_name or lobby.server_name or lobby.code
            t_lbl = Gtk.Label(label=title, xalign=0.0)
            t_lbl.add_css_class("heading")
            badge_key = "ui.browser.badge_local" if lobby.is_lan else "ui.browser.badge_online"
            badge_lbl = Gtk.Label(label=self.ui[badge_key], valign=Gtk.Align.CENTER)
            badge_lbl.add_css_class("psylaunch-badge-local" if lobby.is_lan else "psylaunch-badge-online")
            title_row.append(t_lbl)
            title_row.append(badge_lbl)
            parts = [p for p in (lobby.mode, lobby.level, f"{lobby.players}/{lobby.max_players}") if p]
            if lobby.has_password:
                parts.append(self.ui["ui.hosting.password"])
            if not lobby.is_compatible:
                parts.append(self.ui["ui.browser.incompatible"])
            elif lobby.max_players > 0 and lobby.players >= lobby.max_players:
                parts.append(self.ui["ui.browser.full"])
            sub_lbl = Gtk.Label(label=" - ".join(parts), xalign=0.0)
            sub_lbl.add_css_class("dim-label")
            left.append(title_row)
            left.append(sub_lbl)
            box.append(left)
            if lobby.ping_ms is not None and lobby.ping_ms >= 0:
                ping_text = f"{lobby.ping_ms} ms"
                ping_lbl = Gtk.Label(label=ping_text)
                ping_lbl.add_css_class("dim-label")
                box.append(ping_lbl)
            row.set_child(box)
            self._browser_list.append(row)
            if prev_key is not None and self._lobby_key(lobby) == prev_key:
                selected_row = row

        if selected_row is not None:
            self._browser_list.select_row(selected_row)
            if had_focus:
                selected_row.grab_focus()
        elif self._browser_join_btn is not None:
            self._browser_join_btn.set_sensitive(False)

        if self._browser_status_lbl is not None:
            if status_text:
                self._browser_status_lbl.set_label(status_text)
                self._browser_status_lbl.set_visible(True)
            elif not filtered:
                empty_key = (
                    "ui.browser.empty_local"
                    if self._browser_filter_mode == "local"
                    else ("ui.browser.empty_online" if self._browser_filter_mode == "online" else "ui.browser.empty")
                )
                self._browser_status_lbl.set_label(self.ui[empty_key])
                self._browser_status_lbl.set_visible(True)
            else:
                self._browser_status_lbl.set_visible(False)

    def _manual_browser_refresh(self) -> None:
        if self._is_demo:
            return
        if self._browser_status_lbl is not None:
            self._browser_status_lbl.set_label(self.ui["ui.browser.loading"])
            self._browser_status_lbl.set_visible(True)
        self._poll_psynet_once()

    def _on_browser_host_clicked(self) -> None:
        cur_page = self.stack.get_visible_child_name() or "home"
        cur_tab = self.manifest.tab_by_id(cur_page)
        if cur_tab is not None and cur_tab.kind == "multiplayer" and self._multiplayer_stack is not None:
            self._set_multiplayer_sub_view("host")
            return
        for tab in self.manifest.tabs:
            if tab.kind == "hosting":
                self.show_page(tab.id)
                return
        self._start_game(launch_mode="multiplayer_host")

    def _on_browser_join_clicked(self) -> None:
        if self._browser_list is None:
            return
        row = self._browser_list.get_selected_row()
        if row is None or not hasattr(row, "lobby_obj"):
            return
        lobby: PsyNetLobby = row.lobby_obj  # type: ignore[attr-defined]
        if not lobby.is_compatible or (lobby.max_players > 0 and lobby.players >= lobby.max_players):
            return

        def _do_join(pw: str = "") -> None:
            self.session.set_hosting_room_code(lobby.code)
            if pw:
                self.session.set_hosting_password(pw)
            relay_ep = None if lobby.is_lan else getattr(self, "_browser_relay_endpoint", None)
            if relay_ep is not None:
                inv_host, inv_port = relay_ep.host, relay_ep.port
                inv_server = f"{relay_ep.host}:{relay_ep.port}"
            else:
                inv_host, inv_port = lobby.host_ip, lobby.port
                inv_server = f"{lobby.host_ip}:{lobby.port}"
            invite = {
                "code": lobby.code,
                "host": inv_host,
                "port": inv_port,
                "server": inv_server,
                "source": "room_browser",
            }
            self._start_game(launch_mode="multiplayer_join", invite=invite)

        if lobby.has_password:
            self._prompt_join_password(_do_join)
        else:
            _do_join("")

    def _set_control_value(self, control_id: str, value: Any) -> None:
        self.session.set_value(control_id, value, save=True)
        if control_id == "appearance" and isinstance(value, str):
            sm = Adw.StyleManager.get_default()
            if value == "dark":
                sm.set_color_scheme(Adw.ColorScheme.FORCE_DARK)
            elif value == "light":
                sm.set_color_scheme(Adw.ColorScheme.FORCE_LIGHT)
            else:
                sm.set_color_scheme(Adw.ColorScheme.DEFAULT)
            self.theme_name = value

    def _on_hosting_changed(self) -> None:
        self._rebuild_hosting_page()

    def _refresh_all(self) -> None:
        ed = self._get_edition_verification()
        ready, status_title, status_sub = ed.ready, ed.title, ed.subtitle
        if not self._is_demo and not self._is_headless and "<GAME_DIR>" in status_sub:
            status_sub = status_sub.replace("<GAME_DIR>", display_game_path(self.session.game_dir))
        self.footer_row.set_title(status_title)
        self.footer_row.set_subtitle(status_sub)
        self.footer_row.update_property([Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION], [status_title, status_sub])
        self._refresh_onboarding_card(ready)

        cur_page = self.stack.get_visible_child_name() or "home"
        first_vis = None
        active_hidden = False
        for tab in self.manifest.tabs:
            tab_vis = self.session.is_visible(tab.visible_when) and not self.session.is_tab_hidden_by_simple_mode(tab.id)
            if tab_vis and first_vis is None:
                first_vis = tab.id
            if tab.id == cur_page and not tab_vis:
                active_hidden = True
            nav_row = self._nav_rows.get(tab.id)
            if nav_row is not None:
                nav_row.set_visible(tab_vis)
            if tab.id in self._tab_pages:
                _, sec_widgets, _ = self._tab_pages[tab.id]
                for g_widget, pred in sec_widgets:
                    g_widget.set_visible(tab_vis and self.session.is_visible(pred))

        if hasattr(self, "btn_simple_mode"):
            self.btn_simple_mode.set_visible(self.session.simple_mode_supported() and cur_page != "home")

        for rc in self._rendered_controls.values():
            rc.refresh()
        self._rebuild_hosting_page()

        if active_hidden:
            self.show_page(first_vis or "home")
            return

        for _, (arow, spec) in self._home_rows.items():
            arow.set_visible(self.session.is_visible(spec.visible_when))
            arow.set_sensitive(self._launch_state == "idle" and self.session.is_visible(spec.enabled_when))

        if self._launch_state == "idle":
            launch_label = self.manifest.home.launch_title
            self.launch_btn.set_sensitive(True)
        elif self._launch_state == "starting":
            launch_label = self.ui["ui.home.starting"]
            self.launch_btn.set_sensitive(False)
        else:
            launch_label = self.ui["ui.home.running"]
            self.launch_btn.set_sensitive(False)
        self.launch_title_lbl.set_label(launch_label)
        self.launch_btn.update_property([Gtk.AccessibleProperty.LABEL], [launch_label])

        cur_page = self.stack.get_visible_child_name()
        if cur_page and cur_page != "home":
            cur_tab = self.manifest.tab_by_id(cur_page)
            if cur_tab is not None and not self.session.is_visible(cur_tab.visible_when):
                fallback = next((t.id for t in self.manifest.tabs if self.session.is_visible(t.visible_when)), "home")
                self.show_page(fallback)

    def _set_status(self, message: str) -> None:
        if self._status_bar_label is not None:
            self._status_bar_label.set_label(message)
            self._status_bar_label.set_visible(bool(message))

    def _on_active_changed(self, _win, _pspec) -> None:
        if self.is_active():
            try:
                if self.session.reload_external_edits():
                    self._refresh_all()
            except OSError:
                pass

    def _on_nav_selected(self, _listbox, row: Gtk.ListBoxRow | None) -> None:
        if row is not None:
            self.show_page(getattr(row, "page_id", "home"))

    def show_page(self, page_id: str) -> None:
        self.stack.set_visible_child_name(page_id)
        is_home = page_id == "home"
        self.sidebar_box.set_visible(not is_home)
        self.sidebar_sep.set_visible(not is_home)
        self.btn_back.set_visible(not is_home)
        if is_home:
            self.header_title.set_label(self.ui["ui.nav.home"])
            self.btn_restore.set_visible(False)
        else:
            tab = self.manifest.tab_by_id(page_id)
            if tab is not None:
                self.header_title.set_label(tab.title)
                self.btn_restore.set_visible(tab.restore_defaults)
        nav_row = self._nav_rows.get(page_id)
        if nav_row is not None and self.nav_list.get_selected_row() is not nav_row:
            self.nav_list.select_row(nav_row)
        self._update_controller_hints()

    def show_hosting_page(self) -> None:
        hosting_tab = next((t for t in self.manifest.tabs if t.kind == "hosting"), None)
        if hosting_tab is not None:
            self.show_page(hosting_tab.id)
            return
        mp_tab = next((t for t in self.manifest.tabs if t.kind == "multiplayer"), None)
        if mp_tab is not None:
            self.show_page(mp_tab.id)
            self._set_multiplayer_sub_view("host")
            return
        if self.stack.get_child_by_name("hosting") is not None:
            self.show_page("hosting")

    def _update_controller_hints(self) -> None:
        if self._controller_hints_label is None:
            return
        if not self._controller_connected:
            self._controller_hints_label.set_visible(False)
            return
        is_home = self.stack.get_visible_child_name() == "home"
        if self._controller_style == "nintendo":
            east = self.manifest.nintendo_confirm_east
            if is_home:
                key = "ui.controller.hints_home_nintendo" if east else "ui.controller.hints_home_nintendo_south"
            else:
                key = "ui.controller.hints_pages_nintendo" if east else "ui.controller.hints_pages_nintendo_south"
            det_key = "ui.controller.detected_nintendo"
        elif self._controller_style == "playstation":
            key = "ui.controller.hints_home" if is_home else "ui.controller.hints_pages"
            det_key = "ui.controller.detected_playstation"
        else:
            key = "ui.controller.hints_home" if is_home else "ui.controller.hints_pages"
            det_key = "ui.controller.detected_xbox"
        hint = self.ui.get(key, "")
        det = self.ui.get(det_key, "")
        self._controller_hints_label.set_label(f"{det}   {hint}" if det and hint else hint)
        self._controller_hints_label.set_visible(bool(hint))

    def _on_close_request(self, _win) -> bool:
        if self._pad_source is not None:
            GLib.source_remove(self._pad_source)
            self._pad_source = None
        self._pad_poller.close()
        listener = getattr(self, "_discord_listener", None)
        if listener is not None:
            listener.stop()
            self._discord_listener = None
        psynet_src = getattr(self, "_psynet_poll_source", None)
        if psynet_src is not None:
            GLib.source_remove(psynet_src)
            self._psynet_poll_source = None
        lan_scanner = getattr(self, "_lan_scanner", None)
        if lan_scanner is not None:
            lan_scanner.stop()
            self._lan_scanner = None
        return False

    def _poll_controller(self) -> bool:
        st = self._pad_poller.poll()
        self.inject_controller_state(st)
        return True

    def sync_controller_after_capture(self) -> None:
        st = self._pad_poller.poll()
        self._pad_nav.sync_held_buttons(st)

    def inject_controller_state(
        self,
        state: ControllerState,
        now_ms: int | None = None,
        is_focused: bool | None = None,
    ) -> list[str]:
        det_changed = self.session.set_detected_controller(state.connected, state.style, state.device_name)
        if state.connected != self._controller_connected or state.style != self._controller_style:
            self._controller_connected = state.connected
            self._controller_style = state.style
            self._update_controller_hints()
        if det_changed:
            for rc in self._rendered_controls.values():
                if rc.binding.type == "controller_diagram" or (rc.binding.type == "info_row" and rc.binding.id == "controller_status"):
                    rc.refresh()
        ts = int(time.monotonic() * 1000) if now_ms is None else now_ms
        if is_focused is None:
            active_win = self._active_toplevel()
            focused = bool(active_win is not None and active_win.is_active())
        else:
            focused = is_focused
        actions = self._pad_nav.poll(
            state,
            ts,
            is_focused=focused,
            is_game_running=(self._launch_state != "idle"),
            is_capturing_binding=self._capturing_rebind,
            nintendo_confirm_east=self.manifest.nintendo_confirm_east,
        )
        for act in actions:
            self.handle_controller_action(act)
        return actions

    def _active_toplevel(self) -> Gtk.Window:
        for w in Gtk.Window.list_toplevels():
            if w is not self and w.get_visible() and w.is_active():
                return w
        for w in Gtk.Window.list_toplevels():
            if w is not self and w.get_visible() and w.get_transient_for() is self:
                return w
        return self

    @staticmethod
    def _find_ancestor_of_type(widget: Gtk.Widget | None, cls: type) -> Any:
        cur = widget
        for _ in range(6):
            if cur is None:
                return None
            if isinstance(cur, cls):
                return cur
            cur = cur.get_parent()
        return None

    def handle_controller_action(self, action: str) -> None:
        win = self._active_toplevel()
        focused = win.get_focus()
        if action in ("move_up", "move_down"):
            direction = Gtk.DirectionType.TAB_BACKWARD if action == "move_up" else Gtk.DirectionType.TAB_FORWARD
            if not win.child_focus(direction):
                win.set_focus(None)
                win.child_focus(direction)
            return

        if action in ("move_left", "move_right"):
            delta = 1 if action == "move_right" else -1
            scale = self._find_ancestor_of_type(focused, Gtk.Scale)
            if scale is not None:
                adj = scale.get_adjustment()
                step = adj.get_step_increment() or max(1.0, (adj.get_upper() - adj.get_lower()) / 20.0)
                val = max(adj.get_lower(), min(adj.get_upper(), adj.get_value() + delta * step))
                scale.set_value(val)
                return
            sw = self._find_ancestor_of_type(focused, Gtk.Switch)
            if sw is not None:
                sw.set_active(delta > 0)
                return
            dd = self._find_ancestor_of_type(focused, Gtk.DropDown)
            if dd is not None:
                model = dd.get_model()
                if model is not None:
                    n = model.get_n_items()
                    if n > 0:
                        dd.set_selected(max(0, min(n - 1, dd.get_selected() + delta)))
                return
            sb = self._find_ancestor_of_type(focused, Gtk.SpinButton)
            if sb is not None:
                adj = sb.get_adjustment()
                step = adj.get_step_increment() or 1.0
                sb.set_value(max(adj.get_lower(), min(adj.get_upper(), sb.get_value() + delta * step)))
                return
            direction = Gtk.DirectionType.TAB_BACKWARD if delta < 0 else Gtk.DirectionType.TAB_FORWARD
            win.child_focus(direction)
            return

        if action == "select":
            if isinstance(focused, Gtk.Entry) or isinstance(focused, Gtk.SearchEntry):
                if is_steam_gamepad_ui():
                    try:
                        Gio.AppInfo.launch_default_for_uri(STEAM_KEYBOARD_URI, None)
                    except GLib.Error:
                        pass
                return
            if isinstance(focused, Gtk.Switch):
                focused.set_active(not focused.get_active())
                return
            if isinstance(focused, Gtk.CheckButton):
                focused.set_active(not focused.get_active())
                return
            if isinstance(focused, (Gtk.Button, Gtk.ToggleButton, Gtk.DropDown, Gtk.ListBoxRow)):
                if isinstance(focused, Adw.ExpanderRow):
                    focused.set_expanded(not focused.get_expanded())
                    return
                focused.activate()
                return
            exp = self._find_ancestor_of_type(focused, Adw.ExpanderRow)
            arow = self._find_ancestor_of_type(focused, Adw.ActionRow)
            if exp is not None and (arow is None or arow is exp):
                exp.set_expanded(not exp.get_expanded())
                return
            if arow is not None:
                arow.activate()
            return

        if action == "back":
            if win is not self:
                win.close()
            elif self.stack.get_visible_child_name() != "home":
                self.show_page("home")
                self.launch_btn.grab_focus()
            return

        if action in ("page_prev", "page_next"):
            if win is not self or self.stack.get_visible_child_name() == "home" or not self.manifest.tabs:
                return
            tab_ids = [t.id for t in self.manifest.tabs if self.session.is_visible(t.visible_when) and not self.session.is_tab_hidden_by_simple_mode(t.id)]
            if not tab_ids:
                return
            cur = self.stack.get_visible_child_name()
            idx = tab_ids.index(cur) if cur in tab_ids else 0
            nxt = tab_ids[(idx + (-1 if action == "page_prev" else 1)) % len(tab_ids)]
            self.show_page(nxt)
            page_widget = self.stack.get_child_by_name(nxt)
            if page_widget is not None:
                page_widget.child_focus(Gtk.DirectionType.TAB_FORWARD)
            return

        if action == "launch":
            if win is self and self._launch_state == "idle":
                self._start_game()
            return

    def _on_simple_mode_toggled(self, btn: Gtk.ToggleButton) -> None:
        self.session.set_simple_mode(btn.get_active(), save=True)
        self._refresh_all()

    def _on_search_changed(self, entry: Gtk.SearchEntry) -> None:
        while (child := self.search_results_list.get_first_child()) is not None:
            self.search_results_list.remove(child)
        query = entry.get_text().strip()
        if not query:
            self.search_results_list.set_visible(False)
            return
        raw_hits = search_settings(self.manifest, query, limit=max(24, len(self.manifest.controls_by_id)))
        hits = []
        for hit in raw_hits:
            tab = self.manifest.tab_by_id(hit.tab_id)
            if tab is None or not self.session.is_visible(tab.visible_when) or self.session.is_tab_hidden_by_simple_mode(tab.id):
                continue
            sec = next((s for s in tab.sections if s.id == hit.section_id), None)
            if sec is None or not self.session.is_visible(sec.visible_when):
                continue
            ctrl = next((c for c in sec.controls if c.id == hit.control_id), None)
            if ctrl is None or not self.session.is_visible(ctrl.visible_when) or self.session.is_control_hidden_by_simple_mode(ctrl.id):
                continue
            hits.append(hit)
            if len(hits) >= 12:
                break
        if not hits:
            empty = Gtk.ListBoxRow(sensitive=False)
            empty.set_child(Gtk.Label(label=self.ui["ui.search.empty"], xalign=0.0))
            self.search_results_list.append(empty)
        else:
            for hit in hits:
                r = Gtk.ListBoxRow()
                btn = Gtk.Button(label=hit.title)
                btn.add_css_class("flat")
                btn.connect("clicked", lambda _b, h=hit: self._jump_to_hit(h.tab_id, h.control_id, h.section_id))
                r.set_child(btn)
                self.search_results_list.append(r)
        self.search_results_list.set_visible(True)

    def _jump_to_hit(self, tab_id: str, control_id: str, section_id: str = "") -> None:
        self.search_results_list.set_visible(False)
        if section_id:
            exp = self._section_expanders.get(f"{tab_id}:{section_id}")
            if exp is not None:
                exp.set_expanded(True)
        self.show_page(tab_id)
        rc = self._rendered_controls.get(control_id)
        if rc is not None:
            rc.focus_widget.grab_focus()

    def _on_restore_clicked(self, _btn) -> None:
        cur = self.stack.get_visible_child_name()
        if cur and cur != "home":
            try:
                self.session.restore_tab_defaults(cur, save=True)
            except Exception as exc:
                self._set_status(str(exc))
            self._refresh_all()
            if any(t.id == cur and t.kind == "hosting" for t in self.manifest.tabs):
                self._rebuild_hosting_page(force=True)

    def _on_home_row_activated(self, spec) -> None:
        if spec.action_kind == "open_tab" and spec.action_target:
            self.show_page(spec.action_target)
        elif spec.action_kind == "launch_mode":
            self._start_game(launch_mode=spec.action_target or "default")
        elif spec.action_kind == "adapter_action" and spec.action_target:
            self._run_adapter_action(spec.action_target)
        elif spec.action_kind == "open_link" and spec.action_target.startswith("https://"):
            Gio.AppInfo.launch_default_for_uri(spec.action_target, None)

    def _run_adapter_action(self, action_id: str) -> None:
        if self.runner is None or not action_id:
            return
        if action_id in ("prepare_install", "prepare_recomp"):
            self.start_preparation(action_id=action_id)
            return
        res = self.runner.invoke(
            "run_action",
            game_dir=str(self.session.game_dir),
            data_dir=str(self.session.data_dir),
            settings=self.session.all_settings_snapshot(include_secrets=False),
            payload={"actionId": action_id, "controller": self.session.build_controller_context()},
            secrets=self.session.collect_secret_values(),
        )
        if res.ok and res.result:
            if res.result.get("message"):
                self._set_status(str(res.result["message"]))
            if res.result.get("refreshSettings"):
                self._invalidate_edition_cache()
                self.session.reload_all_stores()
                self._refresh_all()
        elif not res.ok:
            self._set_status(res.error_message or "")

    def _on_control_action(self, binding: ControlBinding) -> None:
        if binding.builtin_action == "open_game_folder":
            self._on_open_game_folder()
        elif binding.builtin_action in ("open_saves_folder", "open_logs_folder", "open_data_folder"):
            self.session.data_dir.mkdir(parents=True, exist_ok=True)
            Gio.AppInfo.launch_default_for_uri(self.session.data_dir.as_uri(), None)
        elif binding.builtin_action == "generate_problem_report":
            self._on_generate_problem_report()
        elif binding.builtin_action == "check_for_updates":
            self._on_check_for_updates()
        elif binding.builtin_action == "create_snapshot":
            snap_cap = self.manifest.capabilities.get("snapshots")
            if not isinstance(snap_cap, dict) or snap_cap.get("enabled") is not True:
                return
            try:
                info = self.session.create_snapshot()
                self._set_status(ui_text(self.ui, "ui.snapshots.created", id=info.id))
            except Exception as exc:
                self._set_status(ui_text(self.ui, "ui.snapshots.failed", reason=str(exc)))
        elif binding.builtin_action == "manage_snapshots":
            snap_cap = self.manifest.capabilities.get("snapshots")
            if not isinstance(snap_cap, dict) or snap_cap.get("enabled") is not True:
                return
            self._open_snapshots_dialog()
        elif binding.builtin_action == "open_link":
            links = self.manifest.product.get("links") or {}
            target = links.get(binding.link_key, "") if binding.link_key else ""
            if isinstance(target, str) and target.startswith("https://"):
                Gio.AppInfo.launch_default_for_uri(target, None)
        elif binding.action_id in ("prepare_install", "prepare_recomp") and self.runner is not None:
            self.start_preparation(action_id=binding.action_id)
        elif binding.action_id and self.runner is not None:
            res = self.runner.invoke(
                "run_action",
                game_dir=str(self.session.game_dir),
                data_dir=str(self.session.data_dir),
                settings=self.session.all_settings_snapshot(include_secrets=False),
                payload={"actionId": binding.action_id, "controller": self.session.build_controller_context()},
                secrets=self.session.collect_secret_values(),
            )
            if res.ok and res.result:
                if res.result.get("message"):
                    self._set_status(str(res.result["message"]))
                if res.result.get("refreshSettings"):
                    self._invalidate_edition_cache()
                    self.session.reload_all_stores()
                    self._refresh_all()
            elif not res.ok:
                self._set_status(res.error_message or "")

    def _clear_box(self, box: Gtk.Box) -> None:
        child = box.get_first_child()
        while child is not None:
            nxt = child.get_next_sibling()
            box.remove(child)
            child = nxt

    def _merged_known_installs(self, *, include_demo_placeholder: bool = False) -> list[dict[str, str]]:
        if include_demo_placeholder:
            return [{"path": "<GAME_DIR>", "source": "steam", "label": self.manifest.product_name}]
        out: list[dict[str, str]] = []
        seen: set[str] = set()

        def _add(path_str: str, source: str, label: str) -> None:
            cleaned = str(path_str or "").strip()
            if not cleaned or cleaned in seen:
                return
            seen.add(cleaned)
            out.append({"path": cleaned, "source": source or "native", "label": label or ""})

        active = str(self.session.game_dir)
        if active and has_file_markers(self.session.game_dir, self.manifest)[0]:
            src = "native"
            lbl = ""
            for ki in self.session.launcher_state.known_installs:
                if ki.get("path") == active:
                    src = ki.get("source") or "native"
                    lbl = ki.get("label") or ""
                    break
            _add(active, src, lbl)

        for cand in self._discovered_installs:
            _add(str(cand.path), cand.source, cand.label)

        for ki in self.session.launcher_state.known_installs:
            kp = str(ki.get("path") or "").strip()
            if kp and has_file_markers(Path(kp), self.manifest)[0]:
                _add(kp, ki.get("source") or "native", ki.get("label") or "")

        return out

    def _refresh_onboarding_card(self, ready: bool) -> None:
        box = self._onboarding_box
        if box is None:
            return
        if self._is_demo or self._is_headless or ready:
            box.set_visible(False)
            return
        self._clear_box(box)
        installer_enabled = self.manifest.capability_enabled("installer")
        sub_key = "ui.onboarding.subtitle_installer" if installer_enabled else "ui.onboarding.subtitle_folder"
        group = Adw.PreferencesGroup(title=self.ui["ui.onboarding.title"], description=self.ui[sub_key])
        box.append(group)

        installs = self._merged_known_installs()
        if installs:
            inst_group = Adw.PreferencesGroup(title=self.ui["ui.onboarding.detected_installs"])
            for item in installs:
                ipath = item["path"]
                disp = display_game_path(ipath)
                src = item.get("source") or "native"
                arow = Adw.ActionRow(title=disp, subtitle=src, title_lines=0, subtitle_lines=0, use_markup=False)
                btn_use = Gtk.Button(label=self.ui["ui.onboarding.use_copy"], valign=Gtk.Align.CENTER)
                btn_use.connect("clicked", lambda _b, p=ipath: (self.session.set_game_dir(Path(p)), self._invalidate_edition_cache(), self._refresh_all()))
                arow.add_suffix(btn_use)
                inst_group.add(arow)
            box.append(inst_group)

        if installer_enabled and self._discovered_installers:
            gog_group = Adw.PreferencesGroup(title=self.ui["ui.onboarding.detected_installers"])
            for info in self._discovered_installers:
                if info.installer_exe is None:
                    continue
                exe_path = info.installer_exe
                arow = Adw.ActionRow(
                    title=exe_path.name,
                    subtitle=display_game_path(exe_path.parent),
                    title_lines=0,
                    subtitle_lines=0,
                    use_markup=False,
                )
                btn_unpack = Gtk.Button(label=self.ui["ui.onboarding.unpack_installer"], valign=Gtk.Align.CENTER)
                btn_unpack.connect("clicked", lambda _b, p=exe_path: self._handle_selected_source(p))
                arow.add_suffix(btn_unpack)
                gog_group.add(arow)
            box.append(gog_group)

        actions = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_folder = Gtk.Button(label=self.ui["ui.installer.choose_folder"])
        btn_folder.add_css_class("suggested-action")
        btn_folder.connect("clicked", lambda _b: self._pick_game_folder(self))
        actions.append(btn_folder)
        if installer_enabled:
            btn_inst = Gtk.Button(label=self.ui["ui.installer.choose_installer"])
            btn_inst.connect("clicked", lambda _b: self._pick_gog_installer(self))
            actions.append(btn_inst)
        btn_scan = Gtk.Button(label=self.ui["ui.onboarding.rescan"])
        btn_scan.connect("clicked", lambda _b: self._start_onboarding_scan())
        actions.append(btn_scan)
        box.append(actions)
        box.set_visible(True)

    def _start_onboarding_scan(self, *, on_done: Any = None) -> None:
        if self._is_demo or self._is_headless:
            if on_done is not None:
                on_done()
            return
        manifest = self.manifest
        runner = self.runner
        data_dir = self.session.data_dir
        installer_enabled = manifest.capability_enabled("installer")

        def _worker() -> None:
            found = discover_game_installs(manifest, adapter_runner=runner, data_dir=data_dir)
            installers = discover_gog_installers(manifest) if installer_enabled else []

            def _apply() -> bool:
                self._discovered_installs = list(found)
                self._discovered_installers = list(installers)
                for cand in found:
                    self.session.launcher_state.add_known_install(str(cand.path), source=cand.source, label=cand.label, save=False)
                if found:
                    self.session.launcher_state.save()
                self._refresh_all()
                if on_done is not None:
                    on_done()
                return False

            GLib.idle_add(_apply)

        threading.Thread(target=_worker, daemon=True).start()

    def _pick_game_folder(self, parent: Gtk.Window) -> None:
        fd = Gtk.FileDialog(title=self.ui["ui.installer.choose_folder"])

        def _done(d, res) -> None:
            try:
                gf = d.select_folder_finish(res)
            except GLib.Error:
                return
            if gf is not None and gf.get_path():
                self._handle_selected_source(Path(gf.get_path()))

        fd.select_folder(parent, None, _done)

    def _pick_gog_installer(self, parent: Gtk.Window) -> None:
        fd = Gtk.FileDialog(title=self.ui["ui.installer.choose_installer"])
        filters = Gio.ListStore.new(Gtk.FileFilter)
        exe_filter = Gtk.FileFilter()
        exe_filter.set_name(self.ui["ui.installer.filter_exe"])
        exe_filter.add_pattern("*.exe")
        exe_filter.add_pattern("*.EXE")
        filters.append(exe_filter)
        all_filter = Gtk.FileFilter()
        all_filter.set_name(self.ui["ui.installer.filter_all"])
        all_filter.add_pattern("*")
        filters.append(all_filter)
        fd.set_filters(filters)
        fd.set_default_filter(exe_filter)

        def _done(d, res) -> None:
            try:
                gf = d.open_finish(res)
            except GLib.Error:
                return
            if gf is not None and gf.get_path():
                self._handle_selected_source(Path(gf.get_path()))

        fd.open(parent, None, _done)

    def _handle_selected_source(self, picked: Path) -> None:
        gog = inspect_gog_installer(picked, self.manifest)
        if gog.found:
            if not gog.complete:
                missing = ", ".join(gog.missing_parts)
                self._set_status(f"{self.ui['ui.installer.missing_parts']}: {missing}")
                return
            if self._extract_in_progress:
                return
            self._extract_in_progress = True
            cancel_ev = threading.Event()
            self._extract_cancel_event = cancel_ev
            self._set_status(self.ui["ui.installer.extracting"])

            dlg = Gtk.Window(
                title=self.ui["ui.home.choose_game"],
                transient_for=self,
                modal=True,
                default_width=440,
            )
            box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
            msg_lbl = Gtk.Label(label=self.ui["ui.installer.extracting"], xalign=0.0, wrap=True)
            pb = Gtk.ProgressBar(fraction=0.05)
            btn_cancel = Gtk.Button(label=self.ui["ui.prep.cancel"], halign=Gtk.Align.END)
            btn_cancel.connect("clicked", lambda _b: cancel_ev.set())
            box.append(msg_lbl)
            box.append(pb)
            box.append(btn_cancel)
            dlg.set_child(box)
            self._extract_dialog = dlg
            dlg.present()

            def _on_progress(frac: float, text: str) -> None:
                def _upd() -> bool:
                    pb.set_fraction(max(0.0, min(1.0, frac)))
                    msg_lbl.set_label(text)
                    self._set_status(text)
                    return False

                GLib.idle_add(_upd)

            def _extract() -> None:
                try:
                    dest = extract_gog_installer(
                        picked,
                        self.manifest,
                        platform_name="linux",
                        on_progress=_on_progress,
                        cancel_event=cancel_ev,
                    )
                except InstallerCanceledError:
                    def _canceled() -> bool:
                        self._extract_in_progress = False
                        self._extract_cancel_event = None
                        if self._extract_dialog is not None:
                            self._extract_dialog.close()
                            self._extract_dialog = None
                        self._set_status(self.ui["ui.installer.canceled"])
                        return False

                    GLib.idle_add(_canceled)
                    return
                except Exception as exc:
                    err_text = str(exc)

                    def _failed() -> bool:
                        self._extract_in_progress = False
                        self._extract_cancel_event = None
                        if self._extract_dialog is not None:
                            self._extract_dialog.close()
                            self._extract_dialog = None
                        self._set_status(err_text)
                        return False

                    GLib.idle_add(_failed)
                    return

                def _done() -> bool:
                    self._extract_in_progress = False
                    self._extract_cancel_event = None
                    if self._extract_dialog is not None:
                        self._extract_dialog.close()
                        self._extract_dialog = None
                    self.session.set_game_dir(dest)
                    self._invalidate_edition_cache()
                    self._set_status(self.ui["ui.installer.complete"])
                    self._refresh_all()
                    return False

                GLib.idle_add(_done)

            threading.Thread(target=_extract, daemon=True).start()
            return

        probe_target = picked.parent if picked.is_file() else picked
        resolved = resolve_chosen_game_dir(probe_target, self.manifest)
        self.session.set_game_dir(resolved if resolved is not None else probe_target)
        self._invalidate_edition_cache()
        self._refresh_all()

    def _on_file_dropped(self, _target, value, _x, _y) -> bool:
        if isinstance(value, Gio.File) and value.get_path():
            self._handle_selected_source(Path(value.get_path()))
            return True
        return False

    def _open_choose_game_dialog(self, *, snapshot_demo: bool = False) -> Gtk.Window:
        if not snapshot_demo and self._choose_game_dialog is not None:
            self._choose_game_dialog.close()
            self._choose_game_dialog = None
        dlg = Gtk.Window(
            title=self.ui["ui.home.choose_game"],
            transient_for=self,
            modal=True,
            default_width=460,
        )
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
        installer_enabled = self.manifest.capability_enabled("installer")
        active_path = "<GAME_DIR>" if snapshot_demo else str(self.session.game_dir)
        active_ready = True if snapshot_demo else self._get_edition_verification().ready

        installs = self._merged_known_installs(include_demo_placeholder=snapshot_demo)
        if installs:
            lbl_inst = Gtk.Label(label=self.ui["ui.onboarding.detected_installs"], xalign=0.0, wrap=True)
            lbl_inst.add_css_class("heading")
            root.append(lbl_inst)
            list_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
            for item in installs:
                ipath = item["path"]
                is_active = active_ready and ipath == active_path
                row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
                tcol = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True)
                p_lbl = Gtk.Label(label=ipath if snapshot_demo else display_game_path(ipath), xalign=0.0, wrap=True)
                s_lbl = Gtk.Label(label=item.get("source") or "native", xalign=0.0, wrap=True)
                s_lbl.add_css_class("caption")
                s_lbl.add_css_class("dim-label")
                tcol.append(p_lbl)
                tcol.append(s_lbl)
                row.append(tcol)
                if is_active:
                    badge = Gtk.Label(label=self.ui["ui.onboarding.active_copy"], valign=Gtk.Align.CENTER)
                    badge.add_css_class("psylaunch-badge")
                    row.append(badge)
                else:
                    btn_use = Gtk.Button(label=self.ui["ui.onboarding.use_copy"], valign=Gtk.Align.CENTER)
                    btn_use.connect(
                        "clicked",
                        lambda _b, p=ipath: (
                            self.session.set_game_dir(Path(p)),
                            self._invalidate_edition_cache(),
                            self._refresh_all(),
                            dlg.close(),
                        ),
                    )
                    row.append(btn_use)
                list_box.append(row)
            if snapshot_demo:
                root.append(list_box)
            else:
                scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER, max_content_height=180, propagate_natural_height=True)
                scroll.set_child(list_box)
                root.append(scroll)

        runtimes = list(self.manifest.installer_runtimes)
        if len(runtimes) >= 2:
            rt_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=10)
            rt_lbl = Gtk.Label(label=self.ui["ui.onboarding.runtime_label"], xalign=0.0, hexpand=True)
            rt_model = Gtk.StringList.new([r.label for r in runtimes])
            dd = Gtk.DropDown(model=rt_model)
            cur_rt = self.session.launcher_state.preferred_runtime
            sel_idx = next((i for i, r in enumerate(runtimes) if str(r.value) == cur_rt), 0)
            dd.set_selected(sel_idx)

            def _on_rt_changed(widget, _pspec) -> None:
                pos = int(widget.get_selected())
                if 0 <= pos < len(runtimes):
                    self.session.launcher_state.set_preferred_runtime(str(runtimes[pos].value))

            dd.connect("notify::selected", _on_rt_changed)
            rt_row.append(rt_lbl)
            rt_row.append(dd)
            root.append(rt_row)

        if not snapshot_demo and installer_enabled and self._discovered_installers:
            lbl_gog = Gtk.Label(label=self.ui["ui.onboarding.detected_installers"], xalign=0.0, wrap=True)
            lbl_gog.add_css_class("heading")
            root.append(lbl_gog)
            gog_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
            for info in self._discovered_installers:
                if info.installer_exe is None:
                    continue
                exe_path = info.installer_exe
                row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
                tcol = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True)
                tcol.append(Gtk.Label(label=exe_path.name, xalign=0.0, wrap=True))
                sub = Gtk.Label(label=display_game_path(exe_path.parent), xalign=0.0, wrap=True)
                sub.add_css_class("caption")
                sub.add_css_class("dim-label")
                tcol.append(sub)
                row.append(tcol)
                btn_u = Gtk.Button(label=self.ui["ui.onboarding.unpack_installer"], valign=Gtk.Align.CENTER)
                btn_u.connect("clicked", lambda _b, p=exe_path: (dlg.close(), self._handle_selected_source(p)))
                row.append(btn_u)
                gog_box.append(row)
            root.append(gog_box)

        btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_folder = Gtk.Button(label=self.ui["ui.installer.choose_folder"])
        btn_folder.add_css_class("suggested-action")
        if not snapshot_demo:
            btn_folder.connect("clicked", lambda _b: (dlg.close(), self._pick_game_folder(self)))
        btn_row.append(btn_folder)
        if installer_enabled:
            btn_inst = Gtk.Button(label=self.ui["ui.installer.choose_installer"])
            if not snapshot_demo:
                btn_inst.connect("clicked", lambda _b: (dlg.close(), self._pick_gog_installer(self)))
            btn_row.append(btn_inst)
        spacer = Gtk.Box(hexpand=True)
        btn_row.append(spacer)
        btn_close = Gtk.Button(label=self.ui["ui.prep.close"])
        if not snapshot_demo:
            btn_close.connect("clicked", lambda _b: dlg.close())
        btn_row.append(btn_close)
        root.append(btn_row)
        dlg.set_child(root)
        if not snapshot_demo:
            self._choose_game_dialog = dlg
        dlg.present()
        return dlg

    def _on_choose_game(self, _btn) -> None:
        self._open_choose_game_dialog(snapshot_demo=False)

    def _open_snapshots_dialog(self) -> Gtk.Window:
        if self._snapshots_dialog is not None:
            self._snapshots_dialog.close()
            self._snapshots_dialog = None
        dlg = Gtk.Window(
            title=self.ui["ui.snapshots.title"],
            transient_for=self,
            modal=True,
            default_width=520,
        )
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
        list_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER, max_content_height=260, propagate_natural_height=True)
        scroll.set_child(list_box)
        root.append(scroll)

        def _populate() -> None:
            self._clear_box(list_box)
            snaps = self.session.list_snapshots()
            if not snaps:
                lbl = Gtk.Label(label=self.ui["ui.snapshots.empty"], xalign=0.0, wrap=True)
                lbl.add_css_class("dim-label")
                list_box.append(lbl)
                return
            for s in snaps:
                row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
                summary = ui_text(self.ui, "ui.snapshots.item_summary", date=s.created_at_utc, count=str(s.file_count))
                lbl = Gtk.Label(label=summary, xalign=0.0, wrap=True, hexpand=True)
                row.append(lbl)
                btn_res = Gtk.Button(label=self.ui["ui.snapshots.restore"], valign=Gtk.Align.CENTER)
                btn_res.connect("clicked", lambda _b, sid=s.id: _do_restore(sid))
                btn_del = Gtk.Button(label=self.ui["ui.snapshots.delete"], valign=Gtk.Align.CENTER)
                btn_del.connect("clicked", lambda _b, sid=s.id: _do_delete(sid))
                row.append(btn_res)
                row.append(btn_del)
                list_box.append(row)

        def _do_create(_b=None) -> None:
            try:
                info = self.session.create_snapshot()
                self._set_status(ui_text(self.ui, "ui.snapshots.created", id=info.id))
                _populate()
            except Exception as exc:
                self._set_status(ui_text(self.ui, "ui.snapshots.failed", reason=str(exc)))

        def _do_restore(sid: str) -> None:
            try:
                info = self.session.restore_snapshot(sid)
                self._invalidate_edition_cache()
                self._refresh_all()
                self._set_status(ui_text(self.ui, "ui.snapshots.restored", id=info.id))
            except Exception as exc:
                self._set_status(ui_text(self.ui, "ui.snapshots.failed", reason=str(exc)))

        def _do_delete(sid: str) -> None:
            try:
                self.session.delete_snapshot(sid)
                self._set_status(ui_text(self.ui, "ui.snapshots.deleted", id=sid))
                _populate()
            except Exception as exc:
                self._set_status(ui_text(self.ui, "ui.snapshots.failed", reason=str(exc)))

        btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_create = Gtk.Button(label=self.ui["ui.snapshots.create"])
        btn_create.add_css_class("suggested-action")
        btn_create.connect("clicked", _do_create)
        btn_row.append(btn_create)
        btn_row.append(Gtk.Box(hexpand=True))
        btn_close = Gtk.Button(label=self.ui["ui.prep.close"])
        btn_close.connect("clicked", lambda _b: dlg.close())
        btn_row.append(btn_close)
        root.append(btn_row)
        _populate()
        dlg.set_child(root)
        self._snapshots_dialog = dlg
        dlg.present()
        return dlg

    def _on_generate_problem_report(self) -> None:
        ed = self._get_edition_verification()
        report = generate_problem_report(
            self.manifest,
            data_dir=self.session.data_dir,
            game_dir=self.session.game_dir,
            edition_status=ed.status,
            edition_label=ed.subtitle,
            settings=self.session.all_settings_snapshot(include_secrets=False),
            extra_secrets=self.session.collect_secret_values(),
            adapter_runner=self.runner,
        )
        out_path = self.session.data_dir / "problem-report.txt"
        write_problem_report(out_path, report)
        self._set_status(f"{self.ui["ui.report.saved"]}: {out_path.name}")

    def _can_self_install_update(self) -> tuple[bool, str, ReleaseAsset | None]:
        upd = self._available_update
        if upd is None or self._is_demo:
            return False, "open_release_page", None
        if self._install_path is None and not flatpak_app_id():
            return False, "open_release_page", None
        mode = detect_install_mode(self._install_path or Path("/app"), platform_name="linux")
        if mode.mode == "flatpak_portal" and mode.can_self_install:
            return True, "flatpak_portal", None
        if not mode.can_self_install or self._install_path is None:
            return False, mode.mode, None
        up_cap = self.manifest.capabilities.get("updater") or {}
        prefix = str(up_cap.get("assetPrefix") or "")
        asset = select_platform_asset(upd, "linux", asset_prefix=prefix)
        return (asset is not None), mode.mode, asset

    def set_available_update(self, update: ReleaseUpdate | None) -> None:
        self._available_update = update
        if update is None:
            self.update_bar.set_visible(False)
            self.update_label.set_label("")
            return
        prefix = self.ui["ui.update.available"]
        self.update_label.set_label(f"{prefix}: {update.tag}")
        can_install, _mode, _asset = self._can_self_install_update()
        action_key = "ui.update.install_restart" if can_install else "ui.update.open_release"
        self.btn_update_action.set_label(self.ui[action_key])
        self.btn_update_dismiss.set_label(self.ui["ui.update.cancel" if self._update_in_progress else "ui.update.dismiss"])
        self.update_bar.set_visible(True)

    def _on_update_dismiss_or_cancel(self) -> None:
        if self._update_in_progress:
            if self._update_cancel_event is not None:
                self._update_cancel_event.set()
            return
        upd = self._available_update
        if upd is not None:
            try:
                self.session.launcher_state.set_dismissed_update_tag(upd.tag)
            except Exception:
                pass
            self.set_available_update(None)

    def _on_check_for_updates(self, *, quiet: bool = False) -> None:
        repo = str(self.manifest.product.get("repository") or "")
        up_cap = self.manifest.capabilities.get("updater") or {}
        if not repo or not up_cap.get("enabled"):
            if not quiet:
                self._set_status(self.ui["ui.update.up_to_date"])
            return
        prefix = str(up_cap.get("assetPrefix") or "")
        include_pre = self.session.get_value("update_channel") == "prerelease"
        cur_tag = f"v{self.manifest.product_version}"
        state = self.session.launcher_state
        etag = state.update_etag
        reset_utc = state.update_rate_limit_reset_utc
        cache_path = self.session.data_dir / "updates" / "releases-cache.json"

        def _worker() -> None:
            try:
                res = check_for_updates_detailed(
                    repo,
                    cur_tag,
                    asset_prefix=prefix,
                    include_prereleases=include_pre,
                    etag=etag,
                    rate_limit_reset_utc=reset_utc,
                    cache_path=cache_path,
                )
            except Exception as exc:
                def _on_err(msg: str = str(exc)) -> bool:
                    if quiet:
                        try:
                            self.session.launcher_state.set_last_update_check_utc()
                        except Exception:
                            pass
                    else:
                        self._set_status(msg)
                    return False

                GLib.idle_add(_on_err)
                return

            def _apply() -> bool:
                try:
                    self.session.launcher_state.set_last_update_check_utc()
                    self.session.launcher_state.set_update_etag(res.etag)
                    self.session.launcher_state.set_update_rate_limit_reset_utc(res.rate_limit_reset_utc)
                except Exception:
                    pass
                if res.status == "rate_limited":
                    if not quiet:
                        self._set_status(self.ui["ui.update.rate_limited"])
                    return False
                if res.update is None:
                    self.set_available_update(None)
                    if not quiet:
                        self._set_status(self.ui["ui.update.up_to_date"])
                elif quiet and res.update.tag == self.session.launcher_state.dismissed_update_tag:
                    self.set_available_update(None)
                else:
                    self.set_available_update(res.update)
                return False

            GLib.idle_add(_apply)

        threading.Thread(target=_worker, daemon=True).start()

    def _set_update_busy(self, busy: bool) -> None:
        self._update_in_progress = busy
        self.btn_update_action.set_sensitive(not busy)
        self.btn_update_dismiss.set_label(self.ui["ui.update.cancel" if busy else "ui.update.dismiss"])

    def _enter_external_watch_mode(self) -> None:
        self._watching_external = True
        self._launch_state = "running"
        self._last_external_scan = time.monotonic()
        self._set_status(self.ui["ui.launch.already_running"])
        self._refresh_all()
        if self._watch_source is None:
            self._watch_source = GLib.timeout_add(250, self._poll_game_process)

    def _is_game_active_or_external(self) -> bool:
        if self._launch_state != "idle":
            return True
        if self._is_demo or self._is_headless:
            return False
        return is_game_running_externally(
            self.session.data_dir,
            self.session.game_dir,
            self.manifest,
            self.runner,
            is_demo=False,
        )

    def check_external_game_on_startup(self) -> None:
        if self._is_demo or self._is_headless or self._launch_state != "idle":
            return
        dd = self.session.data_dir
        gd = self.session.game_dir
        manifest = self.manifest
        runner = self.runner

        def _worker() -> None:
            running = is_game_running_externally(dd, gd, manifest, runner, is_demo=False)
            if not running:
                return

            def _apply() -> bool:
                if self._launch_state == "idle":
                    self._enter_external_watch_mode()
                return False

            GLib.idle_add(_apply)

        threading.Thread(target=_worker, daemon=True).start()

    def _on_update_action(self) -> None:
        if self._update_in_progress:
            return
        upd = self._available_update
        if upd is None:
            return
        can_install, mode_name, asset = self._can_self_install_update()
        if can_install:
            if self._is_game_active_or_external():
                self._set_status(self.ui["ui.update.game_running"])
                return
            cancel_ev = threading.Event()
            self._update_cancel_event = cancel_ev
            self._set_update_busy(True)
            argv = (
                [sys.executable, *sys.argv[1:]]
                if getattr(sys, "frozen", False)
                else [sys.executable, "-m", "psylaunch_gtk", *sys.argv[1:]]
            )

            def _finish_err(msg: str) -> bool:
                self._update_cancel_event = None
                self._set_update_busy(False)
                self._set_status(msg)
                return False

            if mode_name == "flatpak_portal":
                self._set_status(ui_text(self.ui, "ui.update.flatpak_installing", tag=upd.tag, percent=0))
                last_pct = [-1]

                def _fp_progress(pct: int) -> None:
                    if pct == last_pct[0]:
                        return
                    last_pct[0] = pct
                    msg = ui_text(self.ui, "ui.update.flatpak_installing", tag=upd.tag, percent=pct)
                    GLib.idle_add(self._set_status, msg)

                def _fp_worker() -> None:
                    try:
                        install_flatpak_update(on_progress=_fp_progress, cancel_event=cancel_ev)
                    except UpdateCanceledError:
                        GLib.idle_add(_finish_err, self.ui["ui.update.canceled"])
                        return
                    except FlatpakNoUpdateError:
                        GLib.idle_add(_finish_err, self.ui["ui.update.flatpak_no_update"])
                        return
                    except Exception as exc:
                        raw = str(exc)
                        msg = self.ui[raw] if raw in self.ui else raw
                        GLib.idle_add(_finish_err, msg)
                        return

                    def _fp_relaunch() -> bool:
                        if self._is_game_active_or_external():
                            return _finish_err(self.ui["ui.update.game_running"])
                        try:
                            restart_flatpak(argv)
                        except Exception as exc:
                            return _finish_err(str(exc))
                        app = self.get_application()
                        if app is not None:
                            app.quit()
                        else:
                            self.close()
                        return False

                    GLib.idle_add(_fp_relaunch)

                threading.Thread(target=_fp_worker, daemon=True).start()
                return

            if mode_name == "tar_swap" and asset is not None and self._install_path is not None:
                install_dir = self._install_path
                try:
                    dl_path = safe_asset_download_path(self.session.data_dir / "updates", asset.name)
                except ValueError as exc:
                    _finish_err(str(exc))
                    return
                up_cap = self.manifest.capabilities.get("updater") or {}
                max_bytes = int(up_cap.get("maxAssetBytes") or DEFAULT_MAX_ASSET_BYTES)
                old_version = f"v{self.manifest.product_version}"
                self._set_status(ui_text(self.ui, "ui.update.downloading", tag=upd.tag))
                last_pct = [-1]

                def _dl_progress(written: int, total: int) -> None:
                    if total <= 0:
                        return
                    pct = min(100, (written * 100) // total)
                    if pct == last_pct[0]:
                        return
                    last_pct[0] = pct
                    msg = ui_text(self.ui, "ui.update.downloading_progress", tag=upd.tag, percent=pct)
                    GLib.idle_add(self._set_status, msg)

                def _install() -> None:
                    try:
                        verify_and_download_asset(
                            upd,
                            asset,
                            dl_path,
                            max_bytes=max_bytes,
                            cancel_event=cancel_ev,
                            on_progress=_dl_progress,
                        )
                        if cancel_ev.is_set():
                            raise UpdateCanceledError("Update canceled")
                        idle_ev = threading.Event()
                        is_idle = [False]

                        def _check_idle() -> bool:
                            is_idle[0] = not self._is_game_active_or_external()
                            if is_idle[0]:
                                self._set_status(ui_text(self.ui, "ui.update.installing", tag=upd.tag))
                            idle_ev.set()
                            return False

                        GLib.idle_add(_check_idle)
                        idle_ev.wait(timeout=5.0)
                        if not is_idle[0]:
                            GLib.idle_add(_finish_err, self.ui["ui.update.game_running"])
                            return
                        tx_mgr = UpdateTransactionManager(self.session.data_dir)
                        tx_mgr.apply_tar_swap(dl_path, install_dir, upd.tag)
                        bak_dir = install_dir.parent / f".{install_dir.name}.bak"
                        tx_mgr.launch_watchdog_relaunch(
                            pid=os.getpid(),
                            launch_argv=argv,
                            install_dir=install_dir,
                            backup_dir=bak_dir,
                            old_version=old_version,
                        )
                    except UpdateCanceledError:
                        GLib.idle_add(_finish_err, self.ui["ui.update.canceled"])
                        return
                    except Exception as exc:
                        GLib.idle_add(_finish_err, str(exc))
                        return
                    finally:
                        dl_path.unlink(missing_ok=True)

                    def _quit_after_watchdog() -> bool:
                        app = self.get_application()
                        if app is not None:
                            app.quit()
                        else:
                            self.close()
                        return False

                    GLib.idle_add(_quit_after_watchdog)

                threading.Thread(target=_install, daemon=True).start()
                return
            self._update_cancel_event = None
            self._set_update_busy(False)
        if is_trusted_github_url(upd.html_url):
            Gio.AppInfo.launch_default_for_uri(upd.html_url, None)

    def _on_open_game_folder(self) -> None:
        if self.session.game_dir.exists():
            Gio.AppInfo.launch_default_for_uri(self.session.game_dir.as_uri(), None)

    def _on_whats_new(self) -> None:
        if self._available_update is not None:
            whats_new = self.ui["ui.update.whats_new"]
            dlg = Gtk.Window(
                title=f"{whats_new} ({self._available_update.tag})",
                transient_for=self,
                modal=True,
                default_width=520,
                default_height=380,
            )
            box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
            header = Gtk.Label(label=self._available_update.title, xalign=0.0, wrap=True)
            header.add_css_class("title-3")
            scroll = Gtk.ScrolledWindow(vexpand=True)
            notes = Gtk.Label(label=self._available_update.notes or "", xalign=0.0, yalign=0.0, wrap=True, selectable=True)
            scroll.set_child(notes)
            btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
            can_install, _mode, _asset = self._can_self_install_update()
            action_key = "ui.update.install_restart" if can_install else "ui.update.open_release"
            btn_open = Gtk.Button(label=self.ui[action_key])
            btn_open.set_sensitive(not self._update_in_progress)
            btn_open.connect("clicked", lambda _b: self._on_update_action())
            btn_close = Gtk.Button(label=self.ui["ui.prep.close"])
            btn_close.connect("clicked", lambda _b: dlg.close())
            btns.append(btn_open)
            btns.append(btn_close)
            box.append(header)
            box.append(scroll)
            box.append(btns)
            dlg.set_child(box)
            dlg.present()
            return
        links = self.manifest.product.get("links") or {}
        url = links.get("guide")
        if isinstance(url, str) and url.startswith("https://"):
            Gio.AppInfo.launch_default_for_uri(url, None)

    def start_preparation(
        self,
        payload: dict[str, Any] | None = None,
        action_id: str | None = None,
        *,
        auto_close_on_success: bool = False,
        on_success: Any = None,
    ) -> Gtk.Window | None:
        if self.runner is None:
            return None
        if self._active_prep is not None or self._prep_dialog is not None:
            if self._prep_dialog is not None:
                self._prep_dialog.set_visible(True)
                self._prep_dialog.present()
            return self._prep_dialog
        allow_cancel = self.manifest.preparation_supports_cancel(action_id)
        allow_hide = self.manifest.preparation_supports_hide(action_id)
        pr_cap = self.manifest.capabilities.get("problemReport") or {}
        patterns = [str(p) for p in (pr_cap.get("redactPatterns") or []) if isinstance(p, str)]
        coord = PreparationCoordinator(
            self.session.data_dir,
            self.session.game_dir,
            custom_patterns=patterns,
            allow_cancel=allow_cancel,
        )
        self._active_prep = coord

        dlg = Gtk.Window(
            title=self.ui["ui.prep.title"],
            transient_for=self,
            modal=True,
            default_width=460,
            default_height=208,
        )
        self._prep_dialog = dlg
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
        step_lbl = Gtk.Label(label=self.ui["ui.prep.starting"], xalign=0.0, wrap=True)
        step_lbl.add_css_class("heading")
        msg_lbl = Gtk.Label(label="" if allow_cancel else self.ui["ui.prep.cannot_cancel"], xalign=0.0, wrap=True)
        msg_lbl.add_css_class("dim-label")
        bar = Gtk.ProgressBar(show_text=True, fraction=0.0)
        btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
        btn_export = Gtk.Button(label=self.ui["ui.prep.export_log"], visible=False)
        btn_hide = Gtk.Button(label=self.ui["ui.prep.hide"], visible=allow_hide)
        btn_cancel = Gtk.Button(label=self.ui["ui.prep.cancel"], sensitive=allow_cancel)
        finished = [False]
        btn_hide.connect("clicked", lambda _b: dlg.set_visible(False))

        def _on_close_request(_w: Gtk.Window) -> bool:
            if not finished[0]:
                if not allow_cancel:
                    return True
                coord.cancel()
                return True
            self._prep_dialog = None
            return False

        dlg.connect("close-request", _on_close_request)

        def _on_cancel_or_close(_b) -> None:
            if finished[0]:
                self._prep_dialog = None
                dlg.close()
            elif allow_cancel:
                coord.cancel()

        btn_cancel.connect("clicked", _on_cancel_or_close)

        def _export(_b) -> None:
            out = self.session.data_dir / "prepare-failure.log"
            coord.export_failure_log(out, extra_secrets=self.session.collect_secret_values())
            self._set_status(f"{self.ui['ui.prep.export_log']}: {out.name}")

        btn_export.connect("clicked", _export)
        btns.append(btn_export)
        btns.append(btn_hide)
        btns.append(btn_cancel)
        box.append(step_lbl)
        box.append(bar)
        box.append(msg_lbl)
        box.append(btns)
        dlg.set_child(box)
        dlg.present()
        if allow_cancel:
            btn_cancel.grab_focus()
        elif allow_hide:
            btn_hide.grab_focus()

        def _on_progress(frac: float, msg: str, step: str) -> None:
            def _ui() -> bool:
                bar.set_fraction(max(0.0, min(1.0, frac)))
                if step:
                    step_lbl.set_label(step)
                if not allow_cancel and not msg:
                    msg_lbl.set_label(self.ui["ui.prep.cannot_cancel"])
                else:
                    msg_lbl.set_label(msg)
                return False

            GLib.idle_add(_ui)

        def _worker() -> None:
            res = coord.run(
                self.runner,
                settings=self.session.all_settings_snapshot(include_secrets=False),
                payload=payload or {},
                secrets=self.session.collect_secret_values(),
                on_progress=_on_progress,
            )

            def _finish() -> bool:
                finished[0] = True
                self._active_prep = None
                if res.ok:
                    bar.set_fraction(1.0)
                    comp = resolve_preparation_completion(res.result, self.manifest)
                    if comp.validated_game_dir:
                        self.session.set_game_dir(Path(comp.validated_game_dir))
                    if comp.refresh_settings:
                        self.session.reload_all_stores()
                    self._invalidate_edition_cache()
                    status_text = (
                        self.ui["ui.prep.invalid_game_dir"]
                        if comp.invalid_game_dir
                        else (comp.message or self.ui["ui.home.status.ready"])
                    )
                    self._set_status(status_text)
                    self._refresh_all()
                    if auto_close_on_success and not comp.invalid_game_dir:
                        self._prep_dialog = None
                        dlg.close()
                        if on_success is not None:
                            on_success()
                    elif comp.message or comp.invalid_game_dir:
                        step_lbl.set_label(self.ui["ui.prep.complete"])
                        msg_lbl.set_label(status_text)
                        btn_hide.set_visible(False)
                        btn_cancel.set_label(self.ui["ui.prep.close"])
                        btn_cancel.set_sensitive(True)
                        dlg.set_visible(True)
                        if not comp.invalid_game_dir and on_success is not None:
                            on_success()
                    else:
                        self._prep_dialog = None
                        dlg.close()
                        if on_success is not None:
                            on_success()
                elif res.canceled:
                    self._prep_dialog = None
                    dlg.close()
                    self._set_status(self.ui["ui.prep.canceled"])
                else:
                    step_lbl.set_label(self.ui["ui.prep.failed"])
                    msg_lbl.set_label(res.error_message)
                    btn_hide.set_visible(False)
                    btn_export.set_visible(True)
                    btn_cancel.set_label(self.ui["ui.prep.close"])
                    btn_cancel.set_sensitive(True)
                    dlg.set_visible(True)
                return False

            GLib.idle_add(_finish)

        threading.Thread(target=_worker, daemon=True).start()
        return dlg

    def _on_about(self) -> None:
        dlg = Adw.AboutDialog(
            application_name=self.manifest.product_name,
            version=self.manifest.product_version,
            comments=self.manifest.product_subtitle,
        )
        dlg.present(self)

    def _write_launch_session_if_needed(self, launch_mode: str, invite: dict[str, Any] | None) -> bool:
        if self._is_demo or self._is_headless:
            return False
        payload = self.session.build_launch_session_payload(launch_mode, invite=invite)
        if payload is None:
            return False
        PsyNetFiles.write_session(self.session.data_dir, payload)
        return True

    def _delete_launch_session_quietly(self) -> None:
        try:
            PsyNetFiles.delete_session(self.session.data_dir)
        except Exception:
            pass

    def _start_game(
        self,
        launch_mode: str = "default",
        invite: dict[str, Any] | None = None,
        *,
        skip_pre_launch: bool = False,
    ) -> None:
        if self._launch_state != "idle":
            return
        ed = self._get_edition_verification()
        if not ed.ready:
            self._set_status(ed.subtitle or self.ui["ui.home.status.missing_game"])
            return
        if not self._is_demo and not self._is_headless and is_game_running_externally(
            self.session.data_dir,
            self.session.game_dir,
            self.manifest,
            self.runner,
            is_demo=False,
        ):
            self._enter_external_watch_mode()
            return
        if not self._is_demo and not self._is_headless and not self._ensure_pending_recovery_resolved():
            return
        if (
            not skip_pre_launch
            and not self._is_demo
            and not self._is_headless
            and self.runner is not None
            and needs_pre_launch_prepare(self.manifest, self.session.data_dir, self.session.game_dir)
        ):
            self._set_status(self.ui["ui.launch.rebuilding"])

            def _after_prep() -> None:
                record_pre_launch_stamp(self.manifest, self.session.data_dir, self.session.game_dir)
                self._start_game(launch_mode=launch_mode, invite=invite, skip_pre_launch=True)

            self.start_preparation(
                payload={"reason": "pre_launch", "launchMode": launch_mode or "default"},
                action_id="prepare_recomp",
                auto_close_on_success=True,
                on_success=_after_prep,
            )
            return
        mp_cap = self.manifest.capabilities.get("multiplayer") or {}
        if launch_mode == "multiplayer_host" and not self._is_demo and not self._is_headless and mp_cap.get("checkHostPort") is True:
            h_port = self.session.get_hosting_port()
            if h_port < 1 or h_port > 65535:
                self._set_status(self.ui["ui.hosting.port_invalid"])
                return
            p_check = check_udp_port_available(h_port)
            if not p_check.available and p_check.error_code == "port_in_use":
                self._set_status(ui_text(self.ui, "ui.hosting.port_in_use", port=h_port))
                return
        suspended_mods = False
        if not self._is_demo and is_multiplayer_launch_mode(launch_mode):
            try:
                susp = suspend_mods_for_mp(self.session)
                if susp.suspended_count > 0:
                    suspended_mods = True
                    self._set_status(self.ui["ui.mods.mp_suspended"])
                    self._refresh_all()
            except Exception as exc:
                self._set_status(str(exc))
                return
        try:
            wrote_session = self._write_launch_session_if_needed(launch_mode, invite)
        except Exception as exc:
            if suspended_mods:
                self._restore_mods_quietly()
            self._set_status(str(exc))
            return
        try:
            plan = self.session.assemble_launch_plan(self.runner, launch_mode=launch_mode, invite=invite)
        except Exception as exc:
            if wrote_session:
                self._delete_launch_session_quietly()
            if suspended_mods:
                self._restore_mods_quietly()
            self._set_status(str(exc))
            return
        if not plan.executable:
            if wrote_session:
                self._delete_launch_session_quietly()
            if suspended_mods:
                self._restore_mods_quietly()
            return
        if plan.preflight_warnings:
            self._confirm_preflight_warnings(
                plan,
                launch_mode=launch_mode,
                invite=invite,
                wrote_session=wrote_session,
                suspended_mods=suspended_mods,
            )
            return
        self._spawn_launch_plan(
            plan,
            launch_mode=launch_mode,
            invite=invite,
            wrote_session=wrote_session,
            suspended_mods=suspended_mods,
        )

    @staticmethod
    def _path_exists_or_inaccessible(path: Path) -> bool:
        try:
            os.lstat(path)
            return True
        except FileNotFoundError:
            return False
        except OSError:
            return True

    def _ensure_pending_recovery_resolved(self) -> bool:
        jpath = self.session.data_dir / "addons" / "journal.json"
        mpath = self.session.data_dir / "mp-mod-suspension.json"
        has_journal = self._path_exists_or_inaccessible(jpath)
        has_mp = self._path_exists_or_inaccessible(mpath)
        if not self._pending_recovery_error and not has_journal and not has_mp:
            return True
        if has_journal:
            try:
                rec = recover_interrupted_addon(self.session.data_dir, self.session.game_dir)
                if rec is not None:
                    self._set_status(
                        ui_text(self.ui, "ui.addons.staged_recovered", id=rec.id, count=rec.recovered_count)
                    )
            except Exception as exc:
                self._pending_recovery_error = str(exc)
                self._set_status(self._pending_recovery_error)
                return False
        if has_mp:
            try:
                restored = restore_suspended_mods(self.session, is_game_running=False)
                if restored.restored_count > 0:
                    self._set_status(ui_text(self.ui, "ui.mods.mp_restored", count=restored.restored_count))
                    self._refresh_all()
            except Exception as exc:
                self._pending_recovery_error = str(exc)
                self._set_status(self._pending_recovery_error)
                return False
        self._pending_recovery_error = None
        return True

    def _restore_mods_quietly(self, *, show_status: bool = True) -> int:
        try:
            res = restore_suspended_mods(self.session, is_game_running=False)
            self._pending_recovery_error = None
            if res.restored_count > 0:
                if show_status:
                    self._set_status(ui_text(self.ui, "ui.mods.mp_restored", count=res.restored_count))
                self._refresh_all()
            return res.restored_count
        except Exception as exc:
            self._pending_recovery_error = str(exc)
            if show_status:
                self._set_status(str(exc))
            return 0

    def _confirm_preflight_warnings(
        self,
        plan: Any,
        launch_mode: str = "default",
        invite: dict[str, Any] | None = None,
        *,
        wrote_session: bool = False,
        suspended_mods: bool = False,
    ) -> None:
        continued = [False]
        dlg = Gtk.Window(
            title=self.ui["ui.launch.warnings.title"],
            transient_for=self,
            modal=True,
            default_width=460,
        )
        box = Gtk.Box(
            orientation=Gtk.Orientation.VERTICAL,
            spacing=12,
            margin_top=16,
            margin_bottom=16,
            margin_start=16,
            margin_end=16,
        )
        body = Gtk.Label(label="\n".join(plan.preflight_warnings), wrap=True, xalign=0)
        box.append(body)
        btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btns.set_halign(Gtk.Align.END)
        cancel_btn = Gtk.Button(label=self.ui["ui.launch.warnings.cancel"])
        cancel_btn.connect("clicked", lambda _b: dlg.close())
        cont_btn = Gtk.Button(label=self.ui["ui.launch.warnings.continue"])
        cont_btn.add_css_class("suggested-action")

        def _on_continue(_b: Gtk.Button) -> None:
            continued[0] = True
            dlg.close()
            self._spawn_launch_plan(
                plan,
                launch_mode=launch_mode,
                invite=invite,
                wrote_session=wrote_session,
                suspended_mods=suspended_mods,
            )

        cont_btn.connect("clicked", _on_continue)
        if wrote_session or suspended_mods:
            def _on_close_req(_dlg: Gtk.Window) -> bool:
                if not continued[0]:
                    if wrote_session:
                        self._delete_launch_session_quietly()
                    if suspended_mods:
                        self._restore_mods_quietly()
                return False

            dlg.connect("close-request", _on_close_req)
        btns.append(cancel_btn)
        btns.append(cont_btn)
        box.append(btns)
        dlg.set_child(box)
        dlg.present()

    def _spawn_launch_plan(
        self,
        plan: Any,
        launch_mode: str = "default",
        invite: dict[str, Any] | None = None,
        *,
        wrote_session: bool = False,
        suspended_mods: bool = False,
    ) -> None:
        exe = resolve_launch_executable(plan.executable, plan.cwd)
        env = os.environ.copy()
        for key in plan.unset_env:
            env.pop(key, None)
        env.update(plan.env)
        if "PSYLAUNCH_DATA_DIR" not in plan.env:
            env["PSYLAUNCH_DATA_DIR"] = str(self.session.data_dir)
        if "PSYNET_SESSION_PATH" not in plan.env:
            env["PSYNET_SESSION_PATH"] = str(self.session.data_dir / PsyNetFiles.SESSION_FILENAME)
        if "PSYNET_STATUS_PATH" not in plan.env:
            env["PSYNET_STATUS_PATH"] = str(self.session.data_dir / PsyNetFiles.STATUS_FILENAME)
        env.update(plan.secret_env)
        launch_exe, launch_args, env = wrap_gamescope_command(
            exe, plan.args, env, plan.gamescope, platform_name=self.manifest.platform
        )
        eff_mode = launch_mode or "default"
        self._active_launch_mode = eff_mode
        self._watching_external = False
        self._last_psynet_status = ""
        if not wrote_session:
            try:
                wrote_session = self._write_launch_session_if_needed(eff_mode, invite)
            except Exception as exc:
                if suspended_mods:
                    self._restore_mods_quietly()
                self._active_launch_mode = "default"
                self._set_status(str(exc))
                return
        self._launch_state = "starting"
        self._refresh_all()
        run_lock = None if (self._is_demo or self._is_headless) else acquire_running_game_lock(self.session.data_dir)
        if not self._is_demo and not self._is_headless and os.name == "posix" and run_lock is None:
            if wrote_session:
                self._delete_launch_session_quietly()
            if suspended_mods:
                self._restore_mods_quietly(show_status=False)
            self._launch_state = "idle"
            self._active_launch_mode = "default"
            self._set_status(self.ui["ui.launch.already_running"])
            self._refresh_all()
            return
        pass_fds = (run_lock.fileno(),) if run_lock is not None else ()
        started_at = time.monotonic()
        try:
            self._game_proc = subprocess.Popen(
                [launch_exe, *launch_args],
                cwd=plan.cwd,
                env=env,
                start_new_session=(os.name == "posix"),
                pass_fds=pass_fds,
            )
        except OSError as exc:
            self._launch_state = "idle"
            self._active_launch_mode = "default"
            if wrote_session:
                self._delete_launch_session_quietly()
            if suspended_mods:
                self._restore_mods_quietly(show_status=False)
            self._set_status(str(exc))
            self._refresh_all()
            return
        finally:
            if run_lock is not None:
                run_lock.close()
        self._game_pid = int(self._game_proc.pid)
        self._game_started_at = started_at
        self._launch_state = "running"
        self._refresh_all()
        self._watch_source = GLib.timeout_add(250, self._poll_game_process)
        if self.runner is not None:
            runner = self.runner
            gd = str(self.session.game_dir)
            dd = str(self.session.data_dir)
            settings = self.session.all_settings_snapshot(include_secrets=False)
            secrets = self.session.collect_secret_values()
            pid = self._game_pid

            def _notify_launched() -> None:
                runner.invoke_optional(
                    "on_game_launched",
                    game_dir=gd,
                    data_dir=dd,
                    settings=settings,
                    payload={"pid": pid, "launchMode": eff_mode, "executable": exe},
                    secrets=secrets,
                )

            threading.Thread(target=_notify_launched, daemon=True).start()

    def _poll_game_process(self) -> bool:
        if self._watching_external:
            now = time.monotonic()
            if (now - self._last_external_scan) < 2.5:
                return True
            self._last_external_scan = now
            if is_game_running_externally(
                self.session.data_dir,
                self.session.game_dir,
                self.manifest,
                self.runner,
                is_demo=False,
            ):
                return True
            self._watching_external = False
            self._launch_state = "idle"
            self._last_psynet_status = ""
            self._watch_source = None
            self._restore_mods_quietly(show_status=True)
            self._refresh_all()
            return False
        if self._game_proc is not None and self._game_proc.poll() is None:
            st = PsyNetFiles.read_status(self.session.data_dir)
            text = format_psynet_status(st, self.ui)
            if text and text != self._last_psynet_status:
                self._last_psynet_status = text
                self._set_status(text)
            return True
        proc = self._game_proc
        exit_code = int(proc.returncode or 0) if proc is not None and proc.returncode is not None else 0
        pid = self._game_pid
        eff_mode = self._active_launch_mode
        duration_ms = max(0, int((time.monotonic() - self._game_started_at) * 1000)) if self._game_started_at > 0 else 0
        self._game_proc = None
        self._game_pid = 0
        self._game_started_at = 0.0
        self._launch_state = "idle"
        self._active_launch_mode = "default"
        self._last_psynet_status = ""
        self._watch_source = None
        self._delete_launch_session_quietly()
        self._restore_mods_quietly(show_status=(exit_code == 0))
        self._refresh_all()
        if self.runner is not None:
            runner = self.runner
            gd = str(self.session.game_dir)
            dd = str(self.session.data_dir)
            settings = self.session.all_settings_snapshot(include_secrets=False)
            secrets = self.session.collect_secret_values()

            def _notify_exited() -> None:
                exit_res = runner.invoke_optional(
                    "on_game_exited",
                    game_dir=gd,
                    data_dir=dd,
                    settings=settings,
                    payload={
                        "pid": pid,
                        "exitCode": exit_code,
                        "launchMode": eff_mode,
                        "durationMs": duration_ms,
                    },
                    secrets=secrets,
                )
                suppress_warning = False
                refresh_settings = False
                failure_msg = ""
                if exit_res is not None and exit_res.ok and isinstance(exit_res.result, dict):
                    suppress_warning = exit_res.result.get("suppressExitWarning") is True
                    refresh_settings = exit_res.result.get("refreshSettings") is True
                    raw_fail = exit_res.result.get("failureMessage")
                    if isinstance(raw_fail, str) and raw_fail.strip():
                        failure_msg = raw_fail.strip()

                def _apply() -> bool:
                    if refresh_settings:
                        self._invalidate_edition_cache()
                        self.session.reload_all_stores()
                        self._refresh_all()
                    if not suppress_warning:
                        if failure_msg:
                            self._set_status(ui_text(self.ui, "ui.launch.exited_failed", reason=failure_msg))
                        elif exit_code != 0:
                            self._set_status(ui_text(self.ui, "ui.launch.exited_nonzero", code=str(exit_code)))
                    return False

                GLib.idle_add(_apply)

            threading.Thread(target=_notify_exited, daemon=True).start()
        elif exit_code != 0:
            self._set_status(ui_text(self.ui, "ui.launch.exited_nonzero", code=str(exit_code)))
        return False

    def start_discord_listener_if_needed(self) -> None:
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True or self._is_demo:
            return
        discord_id = str(self.session.manifest.product.get("discordAppId") or "").strip()
        if not discord_id or getattr(self, "_discord_listener", None) is not None:
            return
        scheme = str(self.session.manifest.product.get("uriScheme") or "").strip()
        allowed = [scheme] if scheme else None
        listener = DiscordJoinListener(
            discord_id,
            lambda inv: GLib.idle_add(self.handle_incoming_invite, inv),
            allowed_schemes=allowed,
        )
        self._discord_listener = listener
        listener.start()

    def handle_incoming_invite(self, invite: PsyNetInvite) -> bool:
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True:
            return False

        def _proceed() -> None:
            if self._game_proc is not None and self._game_proc.poll() is None:
                pv = int(mp.get("protocolVersion") or 1)
                gid = str(mp.get("psynetGameId") or "demo")
                PsyNetFiles.write_session(
                    self.session.data_dir,
                    build_join_session_payload(invite, game_id=gid, protocol_version=pv),
                )
            else:
                self._start_game(launch_mode="multiplayer_join", invite=build_join_launch_invite(invite))

        configured = discover_psynet_server(
            self.session.manifest.capabilities,
            data_dir=self.session.data_dir,
            server_override=self.session.get_psynet_server_override(),
        )
        if invite_uses_custom_server(invite, configured):
            dlg = Gtk.Window(
                title=self.session.manifest.product_name,
                transient_for=self,
                modal=True,
                default_width=420,
            )
            box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
            msg = self.ui["ui.psynet.server_changed"].format(server=invite.server)
            lbl = Gtk.Label(label=msg, wrap=True, xalign=0)
            box.append(lbl)
            btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
            cancel_btn = Gtk.Button(label=self.ui["ui.launch.warnings.cancel"])
            cancel_btn.connect("clicked", lambda _b: dlg.close())
            cont_btn = Gtk.Button(label=self.ui["ui.launch.warnings.continue"])
            cont_btn.add_css_class("suggested-action")
            cont_btn.connect("clicked", lambda _b: (dlg.close(), _proceed()))
            btns.append(cancel_btn)
            btns.append(cont_btn)
            box.append(btns)
            dlg.set_child(box)
            dlg.present()
        else:
            _proceed()
        return False

    def start_psynet_polling_if_needed(self) -> None:
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True or self._is_demo:
            return
        if getattr(self, "_psynet_poll_source", None) is not None:
            return
        self._poll_psynet_once()

    def _schedule_next_psynet_poll(self) -> None:
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True or self._is_demo:
            return
        cur_page = self.stack.get_visible_child_name() or "home"
        active = (cur_page == "home") or any(
            t.id == cur_page and t.kind in ("hosting", "room_browser", "multiplayer")
            for t in self.manifest.tabs
        )
        interval_ms = 10000 if active else 30000
        self._psynet_poll_source = GLib.timeout_add(interval_ms, self._on_psynet_timer)

    def _ensure_lan_scanner_if_configured(self) -> LanBeaconScanner | None:
        if self._is_demo or self._is_headless:
            return None
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True:
            return None
        lan_cfg = mp.get("lanDiscovery")
        if not isinstance(lan_cfg, dict):
            return None
        port = lan_cfg.get("port")
        prefix = str(lan_cfg.get("prefix") or "").strip()
        if isinstance(port, bool) or not isinstance(port, int) or not (1 <= port <= 65535) or not prefix:
            return None
        if self._lan_scanner is not None:
            return self._lan_scanner
        fmt = str(lan_cfg.get("format") or "version_last")
        ttl = float(lan_cfg.get("ttlSeconds") or 6.0)
        pv = int(mp.get("protocolVersion") or 1)
        scanner = LanBeaconScanner(port=port, prefix=prefix, fmt=fmt, ttl_seconds=ttl, protocol_version=pv)
        scanner.start()
        self._lan_scanner = scanner
        return scanner

    def _set_players_online_text(self, text: str) -> None:
        clean = (text or "").strip()
        self._players_online_lbl.set_label(clean)
        self._players_online_lbl.set_visible(bool(clean))
        for badge_lbl, static_text in self._home_row_badges.values():
            effective = clean or static_text
            badge_lbl.set_label(effective)
            badge_lbl.set_visible(bool(effective))

    def _on_psynet_timer(self) -> bool:
        self._psynet_poll_source = None
        self._poll_psynet_once()
        return False

    def _poll_psynet_once(self) -> None:
        mp = self.session.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True or self._is_demo:
            return
        if self._psynet_poll_in_flight:
            return
        if (self._game_proc is not None and self._game_proc.poll() is None) or not self.get_visible():
            self._schedule_next_psynet_poll()
            return
        scanner = self._ensure_lan_scanner_if_configured()
        lan_rooms = scanner.poll() if scanner is not None else []
        game_id = str(mp.get("psynetGameId") or "").strip()
        if not game_id:
            self._players_online_lbl.set_visible(False)
            if lan_rooms and self._browser_list is not None:
                self._render_browser_lobbies(lan_rooms, status_text="")
            self._schedule_next_psynet_poll()
            return
        self._psynet_poll_in_flight = True
        pv = int(mp.get("protocolVersion") or 1)
        local_from_adapter = mp.get("localRoomsFromAdapter") is True
        caps = self.session.manifest.capabilities
        data_dir = self.session.data_dir
        game_dir = self.session.game_dir
        server_override = self.session.get_psynet_server_override()
        runner = self.runner

        def _worker() -> None:
            local_rooms: list[PsyNetLobby] = list(lan_rooms)
            if local_from_adapter and runner is not None:
                try:
                    ares = runner.invoke(
                        "list_local_rooms",
                        game_dir=str(game_dir),
                        data_dir=str(data_dir),
                        settings={},
                        payload={"gameId": game_id, "protocolVersion": pv},
                    )
                    if ares.ok and isinstance(ares.result, dict):
                        local_rooms = merge_lobbies(
                            local_rooms,
                            parse_local_rooms(ares.result.get("rooms"), protocol_version=pv),
                        )
                except Exception:
                    pass

            ep = discover_psynet_server(caps, data_dir=data_dir, server_override=server_override)
            if ep is None:
                def _clear() -> bool:
                    self._psynet_poll_in_flight = False
                    self._browser_relay_endpoint = None
                    self._set_players_online_text("")
                    if self._browser_list is not None:
                        self._render_browser_lobbies(
                            local_rooms,
                            status_text="" if local_rooms else self.ui["ui.psynet.offline"],
                        )
                    self._schedule_next_psynet_poll()
                    return False

                GLib.idle_add(_clear)
                return
            res = PsyNetClient.list_lobbies(ep.host, ep.port, game_id, timeout_seconds=1.5, protocol_version=pv)

            def _apply() -> bool:
                self._psynet_poll_in_flight = False
                if res.ok:
                    self._browser_relay_endpoint = ep
                    merged = merge_lobbies(res.lobbies, local_rooms)
                    count = compute_players_online(res.lobbies)
                    self._set_players_online_text(format_players_online(self.manifest, count))
                    if self._browser_list is not None:
                        self._render_browser_lobbies(merged, status_text="")
                else:
                    self._browser_relay_endpoint = None
                    self._set_players_online_text("")
                    if self._browser_list is not None:
                        err_key = res.error_string_key or error_key_for_code(res.error_code or "offline")
                        err_msg = self.ui.get(err_key, self.ui["ui.psynet.offline"])
                        if "{min_version}" in err_msg:
                            err_msg = err_msg.replace("{min_version}", str(res.min_version or ""))
                        self._render_browser_lobbies(
                            local_rooms,
                            status_text="" if local_rooms else err_msg,
                        )
                self._schedule_next_psynet_poll()
                return False

            GLib.idle_add(_apply)

        threading.Thread(target=_worker, daemon=True).start()

    def _on_export_hosting_setup(self) -> None:
        ctx = self.session.build_hosting_context() or {}
        has_secrets = bool(self.session.get_hosting_room_code() or self.session.get_hosting_password())

        def _do_save(include_secrets: bool) -> None:
            dlg = Gtk.FileDialog(title=self.ui["ui.hosting.export_setup"], initial_name="hosting-setup.json")

            def _on_saved(d: Gtk.FileDialog, res: Any) -> None:
                try:
                    gfile = d.save_finish(res)
                    path = gfile.get_path() if gfile else None
                    if not path:
                        return
                    extras = self.session.collect_secret_map() if include_secrets else {}
                    doc = export_hosting_setup(
                        self.manifest,
                        ctx,
                        include_secrets=include_secrets,
                        room_code=extras.get("hosting_room_code", ""),
                        password=extras.get("hosting_password", ""),
                    )
                    payload = (json.dumps(doc, indent=2) + "\n").encode("utf-8")
                    if len(payload) > HOSTING_SETUP_MAX_BYTES:
                        return
                    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
                    try:
                        os.chmod(path, 0o600)
                        with os.fdopen(fd, "wb") as fh:
                            fh.write(payload)
                    except Exception:
                        try:
                            os.close(fd)
                        except OSError:
                            pass
                except Exception:
                    pass

            dlg.save(self, None, _on_saved)

        if has_secrets:
            ask = Gtk.Window(title=self.ui["ui.hosting.export_setup"], transient_for=self, modal=True, default_width=400)
            box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
            box.append(Gtk.Label(label=self.ui["ui.hosting.include_secrets_prompt"], wrap=True, xalign=0))
            btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, halign=Gtk.Align.END)
            no_btn = Gtk.Button(label=self.ui["ui.launch.warnings.cancel"])
            no_btn.connect("clicked", lambda _b: (ask.close(), _do_save(False)))
            yes_btn = Gtk.Button(label=self.ui["ui.launch.warnings.continue"])
            yes_btn.add_css_class("suggested-action")
            yes_btn.connect("clicked", lambda _b: (ask.close(), _do_save(True)))
            btns.append(no_btn)
            btns.append(yes_btn)
            box.append(btns)
            ask.set_child(box)
            ask.present()
            no_btn.grab_focus()
        else:
            _do_save(False)

    def _on_import_hosting_setup(self) -> None:
        dlg = Gtk.FileDialog(title=self.ui["ui.hosting.import_setup"])

        def _on_opened(d: Gtk.FileDialog, res: Any) -> None:
            try:
                gfile = d.open_finish(res)
                path = gfile.get_path() if gfile else None
                if not path:
                    return
                with open(path, "rb") as fh:
                    raw = fh.read(HOSTING_SETUP_MAX_BYTES + 1)
                imp = import_hosting_setup(self.manifest, raw)
                if not imp.ok:
                    self._set_status(self.ui["ui.hosting.import_failed"].replace("{reason}", imp.error or "invalid"))
                    return
                if imp.mode is not None:
                    self.session.set_hosting_mode(imp.mode, save=False)
                if imp.world is not None:
                    self.session.set_hosting_world(imp.world, save=False)
                if imp.room_name is not None:
                    self.session.set_hosting_room_name(imp.room_name, save=False)
                if imp.visibility is not None:
                    self.session.set_hosting_visibility(imp.visibility, save=False)
                if imp.port is not None:
                    self.session.set_hosting_port(imp.port, save=False)
                if imp.save_slot is not None:
                    self.session.set_hosting_save_slot(imp.save_slot, save=False)
                if imp.room_code is not None:
                    self.session.set_hosting_room_code(imp.room_code)
                if imp.password is not None:
                    self.session.set_hosting_password(imp.password)
                for rk, rv in imp.rules.items():
                    self.session.set_hosting_rule(rk, rv, save=False)
                self.session.json_store.save()
                self._rebuild_hosting_page(force=True)
                if imp.skipped_fields:
                    self._set_status(self.ui["ui.hosting.import_skipped"].replace("{fields}", ", ".join(imp.skipped_fields)))
            except Exception as exc:
                if "dismissed" not in str(exc).lower():
                    self._set_status(self.ui["ui.hosting.import_failed"].replace("{reason}", str(exc) or "error"))

        dlg.open(self, None, _on_opened)

    @staticmethod
    def _has_focusable_descendant(widget: Gtk.Widget) -> bool:
        stack = [widget]
        while stack:
            cur = stack.pop()
            if not cur.get_visible():
                continue
            if cur is not widget and cur.get_focusable():
                return True
            ch = cur.get_first_child()
            while ch is not None:
                stack.append(ch)
                ch = ch.get_next_sibling()
        return False

    def _observe_gtk_focus_order(self, root: Gtk.Widget | None, targets: list[Gtk.Widget]) -> dict[int, int]:
        if root is None:
            return {}
        target_ids = {id(t) for t in targets}
        order_map: dict[int, int] = {}
        next_idx = 0

        def _visit(w: Gtk.Widget) -> None:
            nonlocal next_idx
            if not w.get_visible():
                return
            wid = id(w)
            if wid in target_ids and wid not in order_map:
                if w.get_focusable() or self._has_focusable_descendant(w):
                    order_map[wid] = next_idx
                    next_idx += 1
                    return
            ch = w.get_first_child()
            while ch is not None:
                _visit(ch)
                ch = ch.get_next_sibling()

        _visit(root)
        return order_map

    @staticmethod
    def _is_visible_within(widget: Gtk.Widget, stop_at: Gtk.Widget | None) -> bool:
        cur: Gtk.Widget | None = widget
        while cur is not None:
            if not cur.get_visible():
                return False
            if cur is stop_at:
                break
            cur = cur.get_parent()
        return True

    def build_verified_ui_tree(self) -> dict[str, Any]:
        tree = build_ui_tree(
            self.session,
            theme=self.theme_name if self.theme_name in ("light", "dark") else (
                "dark" if Adw.StyleManager.get_default().get_dark() else "light"
            ),
            launch_state=self._launch_state,
            update_visible=bool(self.update_bar.get_visible()),
            update_message=self.update_label.get_text(),
        )
        # Overlay live GTK widget accessibility and observed focus-order properties
        nav_targets = [self._nav_rows[n["id"]] for n in tree["navigation"] if n["id"] in self._nav_rows]
        nav_order = self._observe_gtk_focus_order(self.nav_list, nav_targets)
        for nav in tree["navigation"]:
            row = self._nav_rows.get(nav["id"])
            if row is not None:
                nav["visible"] = bool(nav["visible"]) and bool(row.get_visible())
                nav["tabOrder"] = nav_order.get(id(row), -1) if nav["visible"] else -1

        home_row_widgets = [self._home_rows[r["id"]][0] for r in tree["home"]["rows"] if r["id"] in self._home_rows]
        home_targets: list[Gtk.Widget] = [self.menu_btn, self.launch_btn, *home_row_widgets, self.btn_choose_game]
        home_order = self._observe_gtk_focus_order(self.stack.get_child_by_name("home"), home_targets)
        tree["home"]["hero"]["tabOrder"] = home_order.get(id(self.menu_btn), -1)
        tree["home"]["launchButton"]["tabOrder"] = home_order.get(id(self.launch_btn), -1)
        for r in tree["home"]["rows"]:
            pair = self._home_rows.get(r["id"])
            if pair is not None:
                r["tabOrder"] = home_order.get(id(pair[0]), -1) if pair[0].get_visible() else -1
        tree["home"]["gameCopyFooter"]["tabOrder"] = home_order.get(id(self.btn_choose_game), -1)

        saved_expanded = {k: exp.get_expanded() for k, exp in self._section_expanders.items()}
        try:
            for exp in self._section_expanders.values():
                exp.set_expanded(True)
            for tab in tree["tabs"]:
                tab_root = self.stack.get_child_by_name(tab["id"])
                tab_vis = bool(tab["visible"])
                tab_targets: list[Gtk.Widget] = []
                for sec in tab["sections"]:
                    sec_vis = tab_vis and bool(sec["visible"])
                    for ctrl in sec["controls"]:
                        rc = self._rendered_controls.get(ctrl["id"]) or self._hosting_controls.get(ctrl["id"])
                        if rc is not None and sec_vis and bool(ctrl["visible"]) and self._is_visible_within(rc.widget, tab_root):
                            tab_targets.append(rc.focus_widget)
                tab_order = self._observe_gtk_focus_order(tab_root, tab_targets)
                for sec in tab["sections"]:
                    sec_vis = tab_vis and bool(sec["visible"])
                    for ctrl in sec["controls"]:
                        rc = self._rendered_controls.get(ctrl["id"]) or self._hosting_controls.get(ctrl["id"])
                        if rc is not None:
                            eff_vis = sec_vis and bool(ctrl["visible"]) and self._is_visible_within(rc.widget, tab_root)
                            ctrl["visible"] = eff_vis
                            ctrl["enabled"] = bool(rc.widget.get_sensitive())
                            ctrl["tabOrder"] = tab_order.get(id(rc.focus_widget), -1) if eff_vis else -1
                            ctrl["accessibleLabel"] = rc.accessible_label
                            ctrl["accessibleDescription"] = rc.accessible_description
        finally:
            for k, was_exp in saved_expanded.items():
                self._section_expanders[k].set_expanded(was_exp)
        return tree

    def _walk_layout_problems(self, root: Gtk.Widget, page_id: str) -> list[str]:
        problems: list[str] = []
        if root.get_width() <= 0 or root.get_height() <= 0:
            problems.append(f"{page_id}: root widget has zero size ({root.get_width()}x{root.get_height()})")
            return problems
        require_mapped = bool(root.get_mapped())
        stack: list[Gtk.Widget] = [root]
        while stack:
            w = stack.pop()
            if not w.get_visible() or (require_mapped and not w.get_mapped()):
                continue
            if isinstance(w, Gtk.Label):
                layout = w.get_layout()
                if layout is not None and layout.is_ellipsized():
                    problems.append(f"{page_id}: ellipsized label {w.get_text()!r}")
            direct_children: list[Gtk.Widget] = []
            child = w.get_first_child()
            while child is not None:
                if child.get_visible() and (not require_mapped or child.get_mapped()):
                    direct_children.append(child)
                    stack.append(child)
                child = child.get_next_sibling()
            if isinstance(w, (Gtk.Box, Gtk.ListBox, Gtk.Grid, Gtk.FlowBox)) and not isinstance(
                w, (Gtk.Overlay, Gtk.Stack, Adw.ViewStack, Gtk.ScrolledWindow)
            ):
                child_rects: list[tuple[Gtk.Widget, Graphene.Rect]] = []
                for c in direct_children:
                    ok, rect = c.compute_bounds(root)
                    if ok and rect.get_width() > 1 and rect.get_height() > 1:
                        child_rects.append((c, rect))
                for i in range(len(child_rects)):
                    a, ra = child_rects[i]
                    for j in range(i + 1, len(child_rects)):
                        b, rb = child_rects[j]
                        if (
                            ra.get_x() < rb.get_x() + rb.get_width() - 1.5
                            and ra.get_x() + ra.get_width() > rb.get_x() + 1.5
                            and ra.get_y() < rb.get_y() + rb.get_height() - 1.5
                            and ra.get_y() + ra.get_height() > rb.get_y() + 1.5
                        ):
                            problems.append(
                                f"{page_id}: overlapping sibling widgets {type(a).__name__} and {type(b).__name__} in {type(w).__name__}"
                            )
        return problems

    def _save_png(self, out_path: Path, widget: Gtk.Widget | None = None) -> None:
        target = widget or self
        picture = Gtk.WidgetPaintable.new(target)
        w, h = picture.get_intrinsic_width(), picture.get_intrinsic_height()
        if w <= 0 or h <= 0:
            w, h = target.get_width(), target.get_height()
        snap = Gtk.Snapshot()
        picture.snapshot(snap, w, h)
        node = snap.to_node()
        if node is None:
            raise RuntimeError(f"GTK snapshot produced empty render node for {out_path.name}")
        renderer = target.get_renderer() if hasattr(target, "get_renderer") and target.get_renderer() is not None else self.get_renderer()
        tex = renderer.render_texture(node, Graphene.Rect().init(0, 0, w, h))
        tex.save_to_png(str(out_path))

    def _build_dialog_for_snapshot(self, dlg_name: str) -> Gtk.Window:
        if dlg_name == "rebind":
            from psylaunch_core.input_names import default_bindings_map
            from psylaunch_core.manifest import RebindActionSpec
            from .controls import ControlBinding, _open_rebind_dialog

            snap_actions: tuple[RebindActionSpec, ...] = ()
            for tab in self.manifest.tabs:
                for sec in tab.sections:
                    for ctrl in sec.controls:
                        if ctrl.type == "rebind_table" and ctrl.actions:
                            snap_actions = tuple(ctrl.actions[:4])
                            break
                    if snap_actions:
                        break
                if snap_actions:
                    break
            if not snap_actions:
                snap_actions = (
                    RebindActionSpec(
                        id="primary",
                        label=self.ui["ui.rebind.keyboard_slot"],
                        group="movement",
                        allowed_devices=("keyboard", "mouse", "wheel", "gamepad"),
                        default_bindings={"keyboard": "Space", "gamepad": "GamepadSouth"},
                    ),
                    RebindActionSpec(
                        id="secondary",
                        label=self.ui["ui.rebind.gamepad_slot"],
                        group="movement",
                        allowed_devices=("keyboard", "mouse"),
                        default_bindings={"keyboard": "KeyE"},
                    ),
                )
            defaults_map = default_bindings_map(snap_actions)
            binding = ControlBinding(
                id="snapshot_rebind",
                type="rebind_table",
                title=self.ui["ui.rebind.configure"],
                subtitle="",
                choices=(),
                unit="",
                button_label=self.ui["ui.rebind.configure"],
                placeholder="",
                picker_mode="",
                min_value=None,
                max_value=None,
                step=None,
                builtin_action=None,
                action_id=None,
                actions=snap_actions,
                getter=lambda: defaults_map,
                setter=lambda _v: None,
                is_visible=lambda: True,
                is_enabled=lambda: True,
            )
            return _open_rebind_dialog(self, binding, self.ui, lambda: None)

        if dlg_name == "choose-game":
            return self._open_choose_game_dialog(snapshot_demo=True)

        if dlg_name == "prep":
            dlg = Gtk.Window(
                title=self.ui["ui.prep.title"],
                transient_for=self,
                modal=True,
                default_width=460,
            )
            box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=16, margin_bottom=16, margin_start=16, margin_end=16)
            box.append(Gtk.Label(label=self.ui["ui.prep.starting"], xalign=0, wrap=True))
            pb = Gtk.ProgressBar(show_text=True, fraction=0.45)
            box.append(pb)
            btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
            btn_row.set_halign(Gtk.Align.END)
            btn_row.append(Gtk.Button(label=self.ui["ui.prep.hide"]))
            btn_row.append(Gtk.Button(label=self.ui["ui.prep.cancel"]))
            box.append(btn_row)
            dlg.set_child(box)
            dlg.present()
            return dlg

        dlg = Gtk.Window(
            title=f"{self.ui['ui.update.whats_new']} (v0.1.0)",
            transient_for=self,
            modal=True,
            default_width=480,
            default_height=340,
        )
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=14, margin_bottom=14, margin_start=14, margin_end=14)
        snap_ver = "v0.1.0"
        heading = Gtk.Label(label=snap_ver, xalign=0)
        heading.add_css_class("title-4")
        box.append(heading)
        tv = Gtk.TextView(editable=False, cursor_visible=False, wrap_mode=Gtk.WrapMode.WORD_CHAR, vexpand=True)
        tv.get_buffer().set_text(f"{self.manifest.product_name} v0.1.0")
        box.append(tv)
        btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_row.set_halign(Gtk.Align.END)
        btn_row.append(Gtk.Button(label=self.ui["ui.update.open_release"]))
        btn_row.append(Gtk.Button(label=self.ui["ui.prep.close"]))
        box.append(btn_row)
        dlg.set_child(box)
        dlg.present()
        return dlg

    def run_snapshots(self, out_dir: Path, on_done) -> None:
        out_dir.mkdir(parents=True, exist_ok=True)
        resolved_theme = "dark" if Adw.StyleManager.get_default().get_dark() else "light"
        pages = ["home"] + [tab.id for tab in self.manifest.tabs if self.session.is_visible(tab.visible_when)]
        dialogs = ["rebind", "choose-game", "prep", "whats-new"]
        problems: list[str] = []
        idx = [0]
        d_idx = [0]

        def _finish() -> bool:
            report = {
                "ok": len(problems) == 0,
                "platform": "linux",
                "theme": resolved_theme,
                "scale": 1.0,
                "pages": pages,
                "dialogs": dialogs,
                "problems": problems,
            }
            (out_dir / f"linux-layout-{resolved_theme}.json").write_text(
                json.dumps(report, indent=2) + "\n",
                encoding="utf-8",
            )
            on_done(0 if not problems else 1)
            return False

        def _tick_dialog() -> bool:
            if d_idx[0] >= len(dialogs):
                return _finish()
            dname = dialogs[d_idx[0]]
            d_idx[0] += 1
            dlg = self._build_dialog_for_snapshot(dname)

            def _cap_dlg() -> bool:
                problems.extend(self._walk_layout_problems(dlg, f"dialog-{dname}"))
                self._save_png(out_dir / f"linux-dialog-{dname}-{resolved_theme}.png", widget=dlg)
                dlg.close()
                GLib.timeout_add(120, _tick_dialog)
                return False

            GLib.timeout_add(250, _cap_dlg)
            return False

        def _tick() -> bool:
            if idx[0] >= len(pages):
                return _tick_dialog()

            page_id = pages[idx[0]]
            self.show_page(page_id)
            idx[0] += 1

            def _capture() -> bool:
                problems.extend(self._walk_layout_problems(self, page_id))
                self._save_png(out_dir / f"linux-{page_id}-{resolved_theme}.png")
                GLib.timeout_add(150, _tick)
                return False

            GLib.timeout_add(350, _capture)
            return False

        GLib.timeout_add(450, _tick)


class PsylaunchApp(Adw.Application):
    def __init__(
        self,
        session: RuntimeSession,
        runner: GameAdapterRunner | None,
        theme: str,
        dump_ui_tree: str | None,
        snapshot_dir: str | None,
        is_demo: bool = False,
        install_path: Path | None = None,
        cli_invite: PsyNetInvite | None = None,
        open_hosting: bool = False,
    ) -> None:
        app_id = str(session.manifest.product.get("appId") or "io.github.coreydwillis.Psylaunch")
        isolated = bool(is_demo or dump_ui_tree or snapshot_dir)
        flags = Gio.ApplicationFlags.NON_UNIQUE if isolated else Gio.ApplicationFlags.HANDLES_COMMAND_LINE
        super().__init__(application_id=app_id, flags=flags)
        self.session = session
        self.runner = runner
        self.theme = theme
        self.dump_ui_tree = dump_ui_tree
        self.snapshot_dir = snapshot_dir
        self.is_demo = is_demo
        self.install_path = install_path
        self.exit_code = 0
        self._main_window: PsylaunchWindow | None = None
        self._pending_invite: PsyNetInvite | None = cli_invite
        self._open_hosting = open_hosting

    def _allowed_schemes(self) -> list[str] | None:
        scheme = str(self.session.manifest.product.get("uriScheme") or "").strip()
        return [scheme] if scheme else None

    def do_command_line(self, command_line: Gio.ApplicationCommandLine) -> int:
        args = [str(a) for a in command_line.get_arguments()]
        invite = extract_invite_arg(args[1:] if len(args) > 1 else [], allowed_schemes=self._allowed_schemes())
        want_host = "--host" in args[1:]
        if self._main_window is not None:
            self._main_window.present()
            if want_host:
                self._main_window.show_hosting_page()
            elif invite is not None:
                self._main_window.handle_incoming_invite(invite)
            return 0
        if want_host:
            self._open_hosting = True
        if invite is not None:
            self._pending_invite = invite
        self.activate()
        return 0

    def do_activate(self) -> None:
        if self._main_window is not None:
            self._main_window.present()
            return
        _load_css(self.session.manifest.product_theme)
        sm = Adw.StyleManager.get_default()
        if self.theme == "dark":
            sm.set_color_scheme(Adw.ColorScheme.FORCE_DARK)
        elif self.theme == "light":
            sm.set_color_scheme(Adw.ColorScheme.FORCE_LIGHT)
        else:
            sm.set_color_scheme(Adw.ColorScheme.DEFAULT)

        if not self.is_demo and not self.dump_ui_tree and not self.snapshot_dir:
            self.session.enable_system_dynamic_choices()

        win = PsylaunchWindow(
            self,
            self.session,
            self.runner,
            self.theme,
            is_demo=self.is_demo,
            install_path=self.install_path,
            enable_pad_poll=not bool(self.dump_ui_tree or self.snapshot_dir),
        )
        self._main_window = win
        win.present()

        if self.dump_ui_tree:
            def _dump() -> bool:
                tree = win.build_verified_ui_tree()
                out = Path(self.dump_ui_tree)
                out.parent.mkdir(parents=True, exist_ok=True)
                out.write_text(json.dumps(tree, indent=2) + "\n", encoding="utf-8")
                win.close()
                self.quit()
                return False

            GLib.timeout_add(200, _dump)
        elif self.snapshot_dir:
            def _finish(code: int) -> None:
                self.exit_code = code
                win.close()
                self.quit()

            win.run_snapshots(Path(self.snapshot_dir), _finish)
        elif not self.is_demo:
            def _mark_healthy() -> bool:
                UpdateTransactionManager(self.session.data_dir).mark_startup_healthy()
                return False

            GLib.timeout_add(1000, _mark_healthy)
            win.check_external_game_on_startup()
            win.start_discord_listener_if_needed()
            win.start_psynet_polling_if_needed()
            if self._open_hosting:
                self._open_hosting = False
                GLib.idle_add(win.show_hosting_page)
            elif self._pending_invite is not None:
                inv = self._pending_invite
                self._pending_invite = None
                GLib.idle_add(win.handle_incoming_invite, inv)
            up_cap = self.session.manifest.capabilities.get("updater") or {}
            if up_cap.get("enabled") and self.session.launcher_state.should_auto_check_updates():
                win._on_check_for_updates(quiet=True)
            if not self.session.launcher_state.game_dir and not self.session.game_dir.is_dir():
                def _discover_worker() -> None:
                    installer_enabled = self.session.manifest.capability_enabled("installer")
                    verified = discover_game_installs(self.session.manifest, adapter_runner=self.runner, data_dir=self.session.data_dir)
                    installers = discover_gog_installers(self.session.manifest) if installer_enabled else []

                    def _apply_found() -> bool:
                        win._discovered_installs = list(verified)
                        win._discovered_installers = list(installers)
                        for cand in verified:
                            win.session.launcher_state.add_known_install(str(cand.path), source=cand.source, label=cand.label, save=False)
                        if verified:
                            win.session.launcher_state.save()
                        if len(verified) == 1:
                            win.session.set_game_dir(verified[0].path)
                            win._invalidate_edition_cache()
                            win._refresh_all()
                        elif len(verified) > 1:
                            win._refresh_all()
                            win._open_choose_game_dialog(snapshot_demo=False)
                        else:
                            win._refresh_all()
                        return False

                    GLib.idle_add(_apply_found)

                threading.Thread(target=_discover_worker, daemon=True).start()


def run_gtk_app(
    *,
    session: RuntimeSession,
    runner: GameAdapterRunner | None,
    theme: str,
    dump_ui_tree: str | None,
    snapshot_dir: str | None,
    is_demo: bool = False,
    install_path: Path | None = None,
    raw_argv: list[str] | None = None,
    cli_invite: PsyNetInvite | None = None,
    open_hosting: bool = False,
) -> int:
    app = PsylaunchApp(
        session,
        runner,
        theme,
        dump_ui_tree,
        snapshot_dir,
        is_demo=is_demo,
        install_path=install_path,
        cli_invite=cli_invite,
        open_hosting=open_hosting,
    )
    isolated = bool(is_demo or dump_ui_tree or snapshot_dir)
    run_args = [] if isolated else ["psylaunch", *(raw_argv or [])]
    rc = app.run(run_args)
    return app.exit_code if app.exit_code != 0 else int(rc)
