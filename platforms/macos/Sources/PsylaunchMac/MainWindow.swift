import AppKit
import PsylaunchCore
import SwiftUI
import UniformTypeIdentifiers

private func sfSymbol(for key: String) -> String {
    switch key {
    case "home": return "house"
    case "display": return "display"
    case "graphics": return "paintbrush"
    case "audio": return "speaker.wave.2"
    case "controller": return "gamecontroller"
    case "keyboard": return "keyboard"
    case "accessibility": return "accessibility"
    case "gameplay": return "dice"
    case "fixes": return "wrench.and.screwdriver"
    case "cheats": return "star"
    case "mods": return "puzzlepiece.extension"
    case "launch": return "play.circle"
    case "people": return "person.2"
    case "globe": return "globe"
    case "museum": return "photo.on.rectangle"
    case "info": return "info.circle"
    case "settings": return "gearshape"
    default: return "square.grid.2x2"
    }
}

struct MainLauncherView: View {
    @ObservedObject var vm: LauncherViewModel

    var body: some View {
        HStack(spacing: 0) {
            if vm.activePage != "home" {
                sidebar
                    .frame(width: 220)
                    .background(Color(nsColor: .controlBackgroundColor))
                Divider()
            }
            detailPane
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(Color(nsColor: .windowBackgroundColor))
        }
        .frame(minWidth: 820, minHeight: 560)
        .sheet(isPresented: $vm.showingWhatsNew) {
            whatsNewSheet
        }
        .sheet(isPresented: $vm.showingPrep, onDismiss: { vm.onPrepSheetDismissed() }) {
            prepSheet
        }
        .sheet(isPresented: $vm.showingChooseGame) {
            chooseGameSheet(snapshotDemo: false)
        }
        .sheet(isPresented: $vm.showingSnapshots) {
            snapshotsSheet
        }
        .sheet(isPresented: $vm.showingExtractProgress) {
            extractProgressSheet
        }
    }

    private var extractProgressSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.ui("ui.home.choose_game"))
                .font(.headline)
            Text(vm.extractMessage.isEmpty ? vm.ui("ui.installer.extracting") : vm.extractMessage)
                .font(.subheadline)
                .fixedSize(horizontal: false, vertical: true)
            ProgressView(value: vm.extractProgress)
                .progressViewStyle(.linear)
            HStack {
                Spacer()
                Button(vm.ui("ui.prep.cancel")) {
                    vm.cancelExtract()
                }
                .buttonStyle(.borderedProminent)
            }
        }
        .padding(20)
        .frame(width: 440)
    }

    private func chooseGameSheet(snapshotDemo: Bool) -> some View {
        let installerEnabled = vm.manifest.capabilityEnabled("installer")
        let activePath = snapshotDemo ? "<GAME_DIR>" : vm.effectiveGameDir.path
        let activeReady = snapshotDemo ? true : vm.editionStatus.ready
        let installs = vm.mergedKnownInstalls(snapshotDemo: snapshotDemo)
        let runtimes = vm.manifest.installerRuntimes
        return VStack(alignment: .leading, spacing: 12) {
            Text(vm.ui("ui.home.choose_game"))
                .font(.headline)
            if !installs.isEmpty {
                Text(vm.ui("ui.onboarding.detected_installs"))
                    .font(.subheadline.weight(.semibold))
                let rowsView = VStack(alignment: .leading, spacing: 8) {
                    ForEach(Array(installs.enumerated()), id: \.offset) { _, item in
                        let isActive = activeReady && item.path == activePath
                        let disp = snapshotDemo ? item.path : GameInstaller.displayGamePath(URL(fileURLWithPath: item.path))
                        HStack(alignment: .center, spacing: 8) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(disp)
                                    .font(.body)
                                    .fixedSize(horizontal: false, vertical: true)
                                Text(item.source)
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            if isActive {
                                Text(vm.ui("ui.onboarding.active_copy"))
                                    .font(.caption.weight(.semibold))
                                    .padding(.horizontal, 8)
                                    .padding(.vertical, 3)
                                    .background(accentOverrideColor.opacity(0.16), in: Capsule())
                                    .foregroundStyle(accentOverrideColor)
                            } else {
                                Button(vm.ui("ui.onboarding.use_copy")) {
                                    vm.useKnownInstall(item.path)
                                }
                                .buttonStyle(.bordered)
                            }
                        }
                    }
                }
                if snapshotDemo {
                    rowsView
                } else {
                    ScrollView {
                        rowsView
                    }
                    .frame(maxHeight: 160)
                }
            }
            if runtimes.count >= 2 {
                HStack(spacing: 10) {
                    Text(vm.ui("ui.onboarding.runtime_label"))
                        .font(.subheadline)
                    Spacer()
                    Picker(
                        vm.ui("ui.onboarding.runtime_label"),
                        selection: Binding(
                            get: {
                                let cur = vm.preferredRuntime
                                if runtimes.contains(where: { String(describing: $0.value) == cur }) {
                                    return cur
                                }
                                return String(describing: runtimes[0].value)
                            },
                            set: { vm.updatePreferredRuntime($0) }
                        )
                    ) {
                        ForEach(Array(runtimes.enumerated()), id: \.offset) { _, opt in
                            Text(opt.label).tag(String(describing: opt.value))
                        }
                    }
                    .labelsHidden()
                }
            }
            if !snapshotDemo && installerEnabled && !vm.discoveredInstallers.isEmpty {
                Text(vm.ui("ui.onboarding.detected_installers"))
                    .font(.subheadline.weight(.semibold))
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(Array(vm.discoveredInstallers.enumerated()), id: \.offset) { _, info in
                        if let exe = info.installerExe {
                            HStack(spacing: 8) {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(exe.lastPathComponent)
                                        .fixedSize(horizontal: false, vertical: true)
                                    Text(GameInstaller.displayGamePath(exe.deletingLastPathComponent()))
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                        .fixedSize(horizontal: false, vertical: true)
                                }
                                Spacer()
                                Button(vm.ui("ui.onboarding.unpack_installer")) {
                                    vm.showingChooseGame = false
                                    vm.selectGameFolder(exe)
                                }
                                .buttonStyle(.bordered)
                            }
                        }
                    }
                }
            }
            HStack(spacing: 8) {
                Button(vm.ui("ui.installer.choose_folder")) {
                    if !snapshotDemo { vm.pickGameFolderFromDialog() }
                }
                .buttonStyle(.borderedProminent)
                if installerEnabled {
                    Button(vm.ui("ui.installer.choose_installer")) {
                        if !snapshotDemo { vm.pickGogInstallerFromDialog() }
                    }
                    .buttonStyle(.bordered)
                }
                Spacer()
                Button(vm.ui("ui.prep.close")) {
                    if !snapshotDemo { vm.showingChooseGame = false }
                }
                .buttonStyle(.bordered)
            }
        }
        .padding(20)
        .frame(width: 460)
    }

    private var snapshotsSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.ui("ui.snapshots.title"))
                .font(.headline)
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    if vm.snapshots.isEmpty {
                        Text(vm.ui("ui.snapshots.empty"))
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    } else {
                        ForEach(vm.snapshots, id: \.id) { snap in
                            HStack(spacing: 8) {
                                Text(ManifestLoader.uiText(vm.manifest.uiStrings, "ui.snapshots.item_summary", [
                                    "date": snap.createdAtUtc,
                                    "count": String(snap.fileCount),
                                ]))
                                .fixedSize(horizontal: false, vertical: true)
                                Spacer()
                                Button(vm.ui("ui.snapshots.restore")) {
                                    vm.restoreSnapshotItem(snap.id)
                                }
                                .buttonStyle(.bordered)
                                Button(vm.ui("ui.snapshots.delete")) {
                                    vm.deleteSnapshotItem(snap.id)
                                }
                                .buttonStyle(.bordered)
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(minHeight: 120, maxHeight: 240)
            HStack(spacing: 8) {
                Button(vm.ui("ui.snapshots.create")) {
                    vm.createNewSnapshot()
                }
                .buttonStyle(.borderedProminent)
                Spacer()
                Button(vm.ui("ui.prep.close")) {
                    vm.showingSnapshots = false
                }
                .buttonStyle(.bordered)
            }
        }
        .padding(20)
        .frame(width: 500)
    }

    private var whatsNewSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("\(vm.ui("ui.update.whats_new")) (\(vm.availableUpdate?.tag ?? ""))")
                .font(.headline)
            if let title = vm.availableUpdate?.title, !title.isEmpty {
                Text(title).font(.title3.weight(.semibold))
            }
            ScrollView {
                Text(vm.availableUpdate?.notes ?? "")
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .textSelection(.enabled)
            }
            .frame(minHeight: 180, maxHeight: 280)
            HStack {
                Spacer()
                Button(
                    vm.canSelfInstallUpdate
                        ? vm.ui("ui.update.install_restart")
                        : vm.ui("ui.update.open_release")
                ) {
                    vm.openUpdateAction()
                }
                .buttonStyle(.bordered)
                .disabled(vm.updateInProgress)
                Button(vm.ui("ui.prep.close")) {
                    vm.showingWhatsNew = false
                }
                .buttonStyle(.borderedProminent)
            }
        }
        .padding(20)
        .frame(width: 480)
    }

    private var prepSheet: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(vm.ui("ui.prep.title"))
                .font(.headline)
            Text(vm.prepStep)
                .font(.subheadline.weight(.semibold))
            ProgressView(value: vm.prepProgress)
                .progressViewStyle(.linear)
            if !vm.prepMessage.isEmpty {
                Text(vm.prepMessage)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                Spacer()
                if vm.prepFailed {
                    Button(vm.ui("ui.prep.export_log")) {
                        vm.exportPrepFailureLog()
                    }
                    .buttonStyle(.bordered)
                }
                if vm.prepAllowHide && !vm.prepFinished {
                    Button(vm.ui("ui.prep.hide")) {
                        vm.showingPrep = false
                    }
                    .buttonStyle(.bordered)
                }
                Button(vm.prepFinished ? vm.ui("ui.prep.close") : vm.ui("ui.prep.cancel")) {
                    vm.cancelOrClosePrep()
                }
                .buttonStyle(.borderedProminent)
                .disabled(!vm.prepFinished && !vm.prepAllowCancel)
            }
        }
        .padding(20)
        .frame(width: 440)
        .interactiveDismissDisabled(!vm.prepFinished && !vm.prepAllowCancel)
    }

    private func snapshotRebindDescriptor() -> GenericControlDescriptor {
        var snapActions: [RebindActionSpec] = []
        outer: for tab in vm.manifest.tabs {
            for sec in tab.sections {
                for ctrl in sec.controls {
                    if ctrl.type == "rebind_table" && !ctrl.actions.isEmpty {
                        snapActions = Array(ctrl.actions.prefix(4))
                        break outer
                    }
                }
            }
        }
        if snapActions.isEmpty {
            snapActions = [
                RebindActionSpec(id: "primary", label: vm.ui("ui.rebind.keyboard_slot"), group: "movement", allowedDevices: ["keyboard", "mouse", "wheel", "gamepad"], defaultBindings: ["keyboard": "Space", "gamepad": "GamepadSouth"], allowEmpty: true),
                RebindActionSpec(id: "secondary", label: vm.ui("ui.rebind.gamepad_slot"), group: "movement", allowedDevices: ["keyboard", "mouse"], defaultBindings: ["keyboard": "KeyE"], allowEmpty: true),
            ]
        }
        let defaults = InputNames.defaultBindingsMap(snapActions)
        return GenericControlDescriptor(
            id: "snapshot_rebind",
            type: "rebind_table",
            title: vm.ui("ui.rebind.configure"),
            subtitle: "",
            choices: [],
            unit: "",
            buttonLabel: vm.ui("ui.rebind.configure"),
            placeholder: "",
            pickerMode: "",
            minValue: nil,
            maxValue: nil,
            step: nil,
            builtinAction: nil,
            actionId: nil,
            visible: true,
            enabled: true,
            getValue: { defaults },
            setValue: { _ in },
            actions: snapActions
        )
    }

    @ViewBuilder
    func snapshotDialogView(kind: String) -> some View {
        switch kind {
        case "rebind":
            RebindSheetView(desc: snapshotRebindDescriptor(), vm: vm)
        case "choose-game":
            chooseGameSheet(snapshotDemo: true)
        case "prep":
            prepSheet
        default:
            whatsNewSheet
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(vm.manifest.productName)
                .font(.headline)
                .padding(.horizontal, 12)
                .padding(.top, 14)

            TextField(vm.ui("ui.search.placeholder"), text: $vm.searchQuery)
                .textFieldStyle(.roundedBorder)
                .padding(.horizontal, 10)
                .accessibilityLabel(vm.ui("ui.search.placeholder"))

            if !vm.searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                searchResultsList
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(vm.visibleTabs, id: \.id) { tab in
                            sidebarButton(id: tab.id, title: tab.title, icon: tab.icon)
                        }
                    }
                    .padding(.horizontal, 8)
                }
            }
            Spacer()
        }
    }

    private var searchResultsList: some View {
        let hits = vm.searchHits
        return ScrollView {
            VStack(alignment: .leading, spacing: 4) {
                if hits.isEmpty {
                    Text(vm.ui("ui.search.empty"))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 10)
                } else {
                    ForEach(hits, id: \.controlId) { hit in
                        Button {
                            vm.searchQuery = ""
                            vm.setSectionExpanded(tabId: hit.tabId, sectionId: hit.sectionId, expanded: true)
                            vm.showPage(hit.tabId)
                        } label: {
                            HStack {
                                Text(hit.title)
                                    .font(.callout)
                                Spacer()
                            }
                            .padding(.vertical, 5)
                            .padding(.horizontal, 10)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
            .padding(.horizontal, 8)
        }
    }

    private func sidebarButton(id: String, title: String, icon: String) -> some View {
        let selected = vm.activePage == id
        return Button {
            vm.showPage(id)
        } label: {
            HStack(spacing: 8) {
                Image(systemName: sfSymbol(for: icon))
                    .frame(width: 18)
                Text(title)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer()
            }
            .padding(.vertical, 7)
            .padding(.horizontal, 10)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(selected ? accentOverrideColor.opacity(0.18) : Color.clear)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .accessibilityIdentifier("nav_\(id)")
    }

    private var detailPane: some View {
        VStack(spacing: 0) {
            if vm.activePage != "home" {
                HStack(spacing: 12) {
                    Button {
                        vm.showPage("home")
                    } label: {
                        Label(vm.ui("ui.nav.back"), systemImage: "chevron.left")
                    }
                    .buttonStyle(.bordered)
                    .accessibilityLabel(vm.ui("ui.nav.back"))
                    .accessibilityIdentifier("back_button")

                    Text(vm.activeTab?.title ?? "")
                        .font(.headline)
                    Spacer()
                    if vm.simpleModeSupported {
                        Toggle(isOn: Binding(
                            get: { vm.simpleModeEnabled },
                            set: { vm.setSimpleMode($0) }
                        )) {
                            Text(vm.ui("ui.simple_mode.label"))
                        }
                        .toggleStyle(.button)
                        .help(vm.ui("ui.simple_mode.tooltip"))
                        .accessibilityLabel(vm.ui("ui.simple_mode.label"))
                        .accessibilityIdentifier("simple_mode_toggle")
                    }
                    if let tab = vm.activeTab, tab.restoreDefaults {
                        Button(vm.ui("ui.tab.restore_defaults")) {
                            vm.restoreCurrentTabDefaults()
                        }
                        .buttonStyle(.bordered)
                        .accessibilityIdentifier("restore_defaults")
                    }
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
                Divider()
            }

            if vm.activePage == "home" {
                homeView
            } else if let tab = vm.activeTab {
                if tab.kind == "hosting" {
                    hostingTabView
                } else if tab.kind == "room_browser" {
                    roomBrowserTabView
                } else if tab.kind == "multiplayer" {
                    multiplayerTabView
                } else {
                    settingsTabView(tab)
                }
            }

            if !vm.statusMessage.isEmpty {
                Divider()
                HStack {
                    Text(vm.statusMessage)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Spacer()
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 6)
            }

            if vm.controllerConnected {
                let isNintendo = vm.controllerStyle == "nintendo"
                let east = vm.manifest.nintendoConfirmEast
                let hintKey = isNintendo
                    ? (vm.activePage == "home"
                        ? (east ? "ui.controller.hints_home_nintendo" : "ui.controller.hints_home_nintendo_south")
                        : (east ? "ui.controller.hints_pages_nintendo" : "ui.controller.hints_pages_nintendo_south"))
                    : (vm.activePage == "home" ? "ui.controller.hints_home" : "ui.controller.hints_pages")
                let detKey = isNintendo
                    ? "ui.controller.detected_nintendo"
                    : (vm.controllerStyle == "playstation" ? "ui.controller.detected_playstation" : "ui.controller.detected_xbox")
                let hintText = "\(vm.ui(detKey))   \(vm.ui(hintKey))"
                if !vm.ui(hintKey).isEmpty {
                    Divider()
                    HStack {
                        Text(hintText)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Spacer()
                    }
                    .padding(.horizontal, 20)
                    .padding(.vertical, 6)
                }
            }
        }
    }

    private var homeView: some View {
        let status = vm.editionStatus
        return ScrollView {
            VStack(spacing: 16) {
                heroBanner
                if vm.updateVisible && !vm.updateMessage.isEmpty {
                    HStack(spacing: 8) {
                        Image(systemName: "arrow.down.circle.fill")
                            .foregroundStyle(accentOverrideColor)
                        Text(vm.updateMessage)
                            .font(.subheadline)
                        Spacer()
                        Button(vm.ui("ui.update.whats_new")) {
                            vm.showingWhatsNew = true
                        }
                        .buttonStyle(.bordered)
                        Button(
                            vm.canSelfInstallUpdate
                                ? vm.ui("ui.update.install_restart")
                                : vm.ui("ui.update.open_release")
                        ) {
                            vm.openUpdateAction()
                        }
                        .buttonStyle(.borderedProminent)
                        .disabled(vm.updateInProgress)
                        Button(
                            vm.updateInProgress
                                ? vm.ui("ui.update.cancel")
                                : vm.ui("ui.update.dismiss")
                        ) {
                            vm.dismissOrCancelUpdate()
                        }
                        .buttonStyle(.bordered)
                    }
                    .padding(12)
                    .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 8))
                }
                if let online = vm.playersOnlineText, !online.isEmpty {
                    Text(online)
                        .font(.caption.weight(.semibold))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 4)
                        .background(accentOverrideColor.opacity(0.18), in: Capsule())
                }
                launchButton
                VStack(spacing: 0) {
                    let rows = vm.manifest.home.rows.filter { vm.session.isVisible($0.visibleWhen) }
                    ForEach(Array(rows.enumerated()), id: \.element.id) { idx, row in
                        Button {
                            vm.handleHomeRow(row)
                        } label: {
                            HStack(spacing: 12) {
                                Image(systemName: sfSymbol(for: row.icon))
                                    .frame(width: 24)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(row.title)
                                        .font(.body.weight(.medium))
                                    if !row.subtitle.isEmpty {
                                        Text(row.subtitle)
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                Spacer()
                                let effectiveBadge = (row.dynamicBadge == "psynet_online_players" && !(vm.playersOnlineText ?? "").isEmpty)
                                    ? (vm.playersOnlineText ?? "")
                                    : row.badge
                                if !effectiveBadge.isEmpty {
                                    Text(effectiveBadge)
                                        .font(.caption.weight(.semibold))
                                        .padding(.horizontal, 9)
                                        .padding(.vertical, 3)
                                        .background(accentOverrideColor.opacity(0.16), in: Capsule())
                                        .foregroundStyle(accentOverrideColor)
                                }
                                Image(systemName: "chevron.right")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            .padding(.horizontal, 14)
                            .padding(.vertical, 12)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .disabled(vm.launchState != .idle || !vm.session.isVisible(row.enabledWhen))
                        .accessibilityLabel(row.title)
                        .accessibilityHint(row.subtitle)
                        .accessibilityIdentifier("home_row_\(row.id)")
                        if idx + 1 < rows.count { Divider().padding(.leading, 50) }
                    }
                }
                .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 10))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(Color(nsColor: .separatorColor).opacity(0.6)))

                if !vm.isHeadlessOrDemo && !status.ready {
                    onboardingCard
                }

                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(status.title).font(.subheadline.weight(.semibold))
                        if !status.subtitle.isEmpty {
                            Text(status.subtitle)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    Spacer()
                    Button(vm.ui("ui.home.choose_game")) {
                        vm.chooseGameFolder()
                    }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("home_choose_game")
                }
                .padding(14)
                .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 10))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(Color(nsColor: .separatorColor).opacity(0.6)))
            }
            .frame(maxWidth: 660)
            .padding(20)
            .frame(maxWidth: .infinity)
        }
        .onDrop(of: [.fileURL], isTargeted: nil) { providers in
            guard let provider = providers.first else { return false }
            provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
                guard let data = item as? Data,
                      let url = URL(dataRepresentation: data, relativeTo: nil) else { return }
                Task { @MainActor in
                    vm.selectGameFolder(url)
                }
            }
            return true
        }
    }

    private var onboardingCard: some View {
        let installerEnabled = vm.manifest.capabilityEnabled("installer")
        let installs = vm.mergedKnownInstalls(snapshotDemo: false)
        return VStack(alignment: .leading, spacing: 10) {
            Text(vm.ui("ui.onboarding.title"))
                .font(.headline)
            Text(vm.ui(installerEnabled ? "ui.onboarding.subtitle_installer" : "ui.onboarding.subtitle_folder"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            if !installs.isEmpty {
                Text(vm.ui("ui.onboarding.detected_installs"))
                    .font(.subheadline.weight(.semibold))
                ForEach(Array(installs.enumerated()), id: \.offset) { _, item in
                    HStack(spacing: 8) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(GameInstaller.displayGamePath(URL(fileURLWithPath: item.path)))
                                .fixedSize(horizontal: false, vertical: true)
                            Text(item.source)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button(vm.ui("ui.onboarding.use_copy")) {
                            vm.useKnownInstall(item.path)
                        }
                        .buttonStyle(.bordered)
                    }
                }
            }
            if installerEnabled && !vm.discoveredInstallers.isEmpty {
                Text(vm.ui("ui.onboarding.detected_installers"))
                    .font(.subheadline.weight(.semibold))
                ForEach(Array(vm.discoveredInstallers.enumerated()), id: \.offset) { _, info in
                    if let exe = info.installerExe {
                        HStack(spacing: 8) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(exe.lastPathComponent)
                                    .fixedSize(horizontal: false, vertical: true)
                                Text(GameInstaller.displayGamePath(exe.deletingLastPathComponent()))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            Spacer()
                            Button(vm.ui("ui.onboarding.unpack_installer")) {
                                vm.selectGameFolder(exe)
                            }
                            .buttonStyle(.bordered)
                        }
                    }
                }
            }
            HStack(spacing: 8) {
                Button(vm.ui("ui.installer.choose_folder")) {
                    vm.pickGameFolderFromDialog()
                }
                .buttonStyle(.borderedProminent)
                if installerEnabled {
                    Button(vm.ui("ui.installer.choose_installer")) {
                        vm.pickGogInstallerFromDialog()
                    }
                    .buttonStyle(.bordered)
                }
                Button(vm.ui("ui.onboarding.rescan")) {
                    vm.startOnboardingScan()
                }
                .buttonStyle(.bordered)
                Spacer()
            }
        }
        .padding(14)
        .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 10))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(Color(nsColor: .separatorColor).opacity(0.6)))
    }

    private static func hexColor(_ raw: String?) -> Color? {
        guard let raw = raw, raw.count == 7, raw.hasPrefix("#") else { return nil }
        let hex = String(raw.dropFirst())
        guard let value = UInt32(hex, radix: 16) else { return nil }
        let r = Double((value >> 16) & 0xFF) / 255.0
        let g = Double((value >> 8) & 0xFF) / 255.0
        let b = Double(value & 0xFF) / 255.0
        return Color(red: r, green: g, blue: b)
    }

    private var accentOverrideColor: Color {
        Self.hexColor(vm.manifest.productTheme["accent"]) ?? .accentColor
    }

    private var heroBanner: some View {
        let heroStart = Self.hexColor(vm.manifest.productTheme["heroStart"]) ?? Color(red: 0.11, green: 0.16, blue: 0.22)
        let heroEnd = Self.hexColor(vm.manifest.productTheme["heroEnd"]) ?? Color(red: 0.06, green: 0.09, blue: 0.16)
        let pillBg = Self.hexColor(vm.manifest.productTheme["pillBackground"]) ?? Color.orange.opacity(0.28)
        let pillFg = Self.hexColor(vm.manifest.productTheme["pillForeground"]) ?? Color.white
        return HStack(spacing: 16) {
            if let iconURL = vm.manifest.productIconURL, let img = NSImage(contentsOf: iconURL) {
                Image(nsImage: img)
                    .resizable()
                    .aspectRatio(contentMode: .fit)
                    .frame(width: 56, height: 56)
            }
            VStack(alignment: .leading, spacing: 3) {
                if !vm.manifest.productEyebrow.isEmpty {
                    Text(vm.manifest.productEyebrow)
                        .font(.caption)
                        .opacity(0.8)
                }
                HStack(spacing: 8) {
                    Text(vm.manifest.productName)
                        .font(.title2.weight(.bold))
                    if !vm.manifest.productVersion.isEmpty {
                        Text("v\(vm.manifest.productVersion)")
                            .font(.caption.weight(.bold))
                            .padding(.horizontal, 8)
                            .padding(.vertical, 2)
                            .foregroundStyle(pillFg)
                            .background(pillBg, in: Capsule())
                    }
                }
                if !vm.manifest.productSubtitle.isEmpty {
                    Text(vm.manifest.productSubtitle)
                        .font(.subheadline)
                        .opacity(0.85)
                }
            }
            Spacer()
            Menu(vm.ui("ui.home.menu")) {
                Button(vm.ui("ui.home.menu.settings")) {
                    if let first = vm.visibleTabs.first {
                        vm.showPage(first.id)
                    }
                }
                Button(vm.ui("ui.home.menu.whats_new")) { vm.openGuideLink() }
                Button(vm.ui("ui.home.menu.problem_report")) { vm.runAction(builtinAction: "generate_problem_report", actionId: nil) }
                Button(vm.ui("ui.home.menu.open_game_folder")) { vm.openGameFolder() }
                Divider()
                Button(vm.ui("ui.home.menu.about")) {
                    NSApp.orderFrontStandardAboutPanel(nil)
                }
            }
            .menuStyle(.borderedButton)
            .fixedSize()
            .accessibilityIdentifier("home_menu")
        }
        .foregroundStyle(.white)
        .padding(.horizontal, 20)
        .padding(.vertical, 16)
        .background(
            LinearGradient(
                colors: [heroStart, heroEnd],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            ),
            in: RoundedRectangle(cornerRadius: 12, style: .continuous)
        )
    }

    private var launchButton: some View {
        let title: String = {
            switch vm.launchState {
            case .idle: return vm.manifest.home.launchTitle
            case .starting: return vm.ui("ui.home.starting")
            case .running: return vm.ui("ui.home.running")
            }
        }()
        return Button {
            vm.launchGame()
        } label: {
            HStack(spacing: 14) {
                if vm.launchState == .starting {
                    ProgressView().controlSize(.small)
                } else {
                    Image(systemName: "play.fill").font(.system(size: 20, weight: .bold))
                }
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.system(size: 22, weight: .bold))
                    if !vm.manifest.home.launchSubtitle.isEmpty {
                        Text(vm.manifest.home.launchSubtitle).font(.callout).opacity(0.9)
                    }
                }
            }
            .foregroundStyle(.white)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 16)
            .padding(.horizontal, 20)
            .background(accentOverrideColor, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
        }
        .buttonStyle(.plain)
        .disabled(vm.launchState != .idle)
        .keyboardShortcut(.defaultAction)
        .accessibilityLabel(title)
        .accessibilityHint(vm.manifest.home.launchSubtitle)
        .accessibilityIdentifier("home_launch")
    }

    @ViewBuilder
    private func settingsSectionControls(_ tab: TabSpec, _ sec: SectionSpec) -> some View {
        ForEach(sec.controls.filter { vm.session.isVisible($0.visibleWhen) && !vm.session.isControlHiddenBySimpleMode($0.id) }, id: \.id) { ctrl in
            let desc = GenericControlDescriptor(
                id: ctrl.id,
                type: ctrl.type,
                title: ctrl.title,
                subtitle: ctrl.subtitle,
                choices: vm.session.resolveChoices(ctrl),
                unit: ctrl.unit,
                buttonLabel: ctrl.buttonLabel,
                placeholder: ctrl.placeholder,
                pickerMode: ctrl.pickerMode,
                minValue: ctrl.minValue,
                maxValue: ctrl.maxValue,
                step: ctrl.step,
                builtinAction: ctrl.builtinAction,
                actionId: ctrl.actionId,
                visible: true,
                enabled: vm.session.isControlEnabled(ctrl),
                getValue: { vm.session.getValue(ctrl.id) },
                setValue: { vm.setControlValue(ctrl.id, value: $0) },
                actions: ctrl.actions,
                presets: ctrl.presets,
                callouts: ctrl.callouts,
                linkKey: ctrl.linkKey,
                bindingControlId: ctrl.bindingControlId,
                subtitlePreview: ctrl.subtitlePreview,
                supportedTypes: ctrl.type == "controller_diagram" ? vm.session.resolveDiagramSupportedTypes(ctrl) : [],
                diagramLayout: ctrl.type == "controller_diagram" ? { vm.session.resolveDiagramLayout(ctrl) } : nil,
                diagramCallouts: ctrl.type == "controller_diagram" ? { vm.session.resolveDiagramCallouts(ctrl) } : nil,
                diagramExtraHints: ctrl.type == "controller_diagram" ? { lay in vm.session.resolveDiagramExtraHints(ctrl, layout: lay) } : nil,
                nintendoConfirmEast: vm.manifest.nintendoConfirmEast,
                detailsPane: ctrl.detailsPane,
                showConflicts: ctrl.showConflicts,
                allowZipDrop: ctrl.allowZipDrop,
                onStatus: { vm.statusMessage = $0 }
            )
            GenericControlRow(desc: desc, vm: vm)
        }
    }

    private func settingsTabView(_ tab: TabSpec) -> some View {
        Form {
            ForEach(tab.sections.filter { vm.session.isVisible($0.visibleWhen) }, id: \.id) { sec in
                if sec.collapsible {
                    Section {
                        DisclosureGroup(
                            isExpanded: Binding(
                                get: { vm.isSectionExpanded(tabId: tab.id, section: sec) },
                                set: { vm.setSectionExpanded(tabId: tab.id, sectionId: sec.id, expanded: $0) }
                            )
                        ) {
                            settingsSectionControls(tab, sec)
                        } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(sec.title).font(.headline)
                                if !sec.subtitle.isEmpty {
                                    Text(sec.subtitle)
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                        .fixedSize(horizontal: false, vertical: true)
                                }
                            }
                        }
                    }
                } else {
                    Section {
                        settingsSectionControls(tab, sec)
                    } header: {
                        Text(sec.title)
                    } footer: {
                        if !sec.subtitle.isEmpty { Text(sec.subtitle) }
                    }
                }
            }
        }
        .formStyle(.grouped)
    }

    private var hostingTabView: some View {
        let sections = UITreeBuilder.synthesizeHostingSections(session: vm.session)
            .filter { sec in sec.controls.contains { $0.visible && !vm.session.isControlHiddenBySimpleMode($0.id) } }
        return Form {
            ForEach(sections, id: \.id) { sec in
                Section {
                    ForEach(sec.controls.filter { $0.visible && !vm.session.isControlHiddenBySimpleMode($0.id) }, id: \.id) { c in
                        let desc = GenericControlDescriptor(
                            id: c.id,
                            type: c.type,
                            title: c.title,
                            subtitle: c.subtitle,
                            choices: c.choices,
                            unit: c.unit,
                            buttonLabel: c.buttonLabel,
                            placeholder: c.placeholder,
                            pickerMode: "",
                            minValue: c.minValue,
                            maxValue: c.maxValue,
                            step: c.step,
                            builtinAction: nil,
                            actionId: nil,
                            visible: c.visible,
                            enabled: c.enabled,
                            getValue: {
                                if c.id == "hosting_mode" { return vm.session.getHostingMode() }
                                if c.id == "hosting_world" { return vm.session.getHostingWorld() }
                                if c.id == "hosting_room_name" { return vm.session.getHostingRoomName() }
                                if c.id == "hosting_visibility" { return vm.session.getHostingVisibility() }
                                if c.id == "hosting_room_code" { return vm.session.getHostingRoomCode() }
                                if c.id == "hosting_password" { return vm.session.getHostingPassword() }
                                if c.id == "hosting_port" { return vm.session.getHostingPort() }
                                if c.id == "hosting_save_slot" { return vm.session.getHostingSaveSlot() }
                                if c.id == "hosting_lan_ip" { return PsyNetClient.detectLanIp() }
                                if let rk = c.ruleKey { return vm.session.getHostingRule(rk) }
                                return nil
                            },
                            setValue: { val in
                                if c.id == "hosting_mode" { vm.setHostingMode(String(describing: val ?? "")) }
                                else if c.id == "hosting_world" { vm.setHostingWorld(String(describing: val ?? "")) }
                                else if c.id == "hosting_room_name" { try? vm.session.setHostingRoomName(String(describing: val ?? "")); vm.bump() }
                                else if c.id == "hosting_visibility" { try? vm.session.setHostingVisibility(String(describing: val ?? "")); vm.bump() }
                                else if c.id == "hosting_room_code" { vm.session.setHostingRoomCode(String(describing: val ?? "")); vm.bump() }
                                else if c.id == "hosting_password" { vm.session.setHostingPassword(String(describing: val ?? "")); vm.bump() }
                                else if c.id == "hosting_port" {
                                    if let p = JsonValues.asInt(val) { try? vm.session.setHostingPort(p); vm.bump() }
                                }
                                else if c.id == "hosting_save_slot" { try? vm.session.setHostingSaveSlot(String(describing: val ?? "")); vm.bump() }
                                else if c.id == "hosting_lan_ip" { }
                                else if let rk = c.ruleKey { vm.setHostingRule(rk, value: val) }
                            }
                        )
                        GenericControlRow(desc: desc, vm: vm)
                    }
                } header: {
                    Text(sec.title)
                }
            }
            Section {
                HStack {
                    Button(vm.ui("ui.hosting.import_setup")) {
                        vm.importHostingSetup()
                    }
                    Button(vm.ui("ui.hosting.export_setup")) {
                        vm.exportHostingSetup()
                    }
                    Spacer()
                    Button(vm.ui("ui.hosting.start")) {
                        vm.launchGame(launchMode: "multiplayer_host")
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(!vm.editionStatus.ready || vm.launchState != .idle)
                }
            }
        }
        .formStyle(.grouped)
    }

    private var multiplayerTabView: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Picker("", selection: $vm.multiplayerSubView) {
                    Text(vm.ui("ui.multiplayer.view_join")).tag("join")
                    Text(vm.ui("ui.multiplayer.view_host")).tag("host")
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .frame(maxWidth: 340)
                Spacer()
            }
            .padding(.horizontal, 20)
            .padding(.top, 12)
            .padding(.bottom, 4)

            if vm.multiplayerSubView == "host" && vm.manifest.hosting != nil {
                hostingTabView
            } else {
                roomBrowserTabView
            }
        }
    }

    private var roomBrowserTabView: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                Text(vm.ui("ui.browser.title"))
                    .font(.title2.weight(.semibold))
                Spacer()
                Button(vm.ui("ui.browser.refresh")) {
                    vm.refreshBrowser()
                }
                Button(vm.ui("ui.browser.host")) {
                    vm.hostFromBrowser()
                }
                Button(vm.ui("ui.browser.join")) {
                    vm.joinSelectedLobby()
                }
                .buttonStyle(.borderedProminent)
                .disabled(!vm.canJoinSelectedLobby || !vm.editionStatus.ready || vm.launchState != .idle)
            }
            HStack(spacing: 8) {
                TextField(vm.ui("ui.browser.direct_placeholder"), text: $vm.directJoinText)
                    .textFieldStyle(.roundedBorder)
                    .accessibilityLabel(vm.ui("ui.browser.direct_placeholder"))
                    .onSubmit {
                        vm.directJoinLobby()
                    }
                Button(vm.ui("ui.browser.direct_join")) {
                    vm.directJoinLobby()
                }
                .buttonStyle(.bordered)
                .disabled(vm.directJoinText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || !vm.editionStatus.ready || vm.launchState != .idle)
            }
            HStack(spacing: 12) {
                Picker("", selection: Binding(
                    get: { vm.browserFilterMode },
                    set: { vm.setBrowserFilter($0) }
                )) {
                    Text(vm.ui("ui.browser.filter_all")).tag("all")
                    Text(vm.ui("ui.browser.filter_online")).tag("online")
                    Text(vm.ui("ui.browser.filter_local")).tag("local")
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .frame(maxWidth: 320)
                Spacer()
            }
            DisclosureGroup(vm.ui("ui.browser.advanced"), isExpanded: $vm.browserAdvancedExpanded) {
                HStack(spacing: 8) {
                    Text(vm.ui("ui.browser.server_label"))
                        .font(.subheadline.weight(.medium))
                    TextField(vm.ui("ui.browser.server_placeholder"), text: $vm.browserServerText)
                        .textFieldStyle(.roundedBorder)
                        .accessibilityLabel(vm.ui("ui.browser.server_label"))
                        .onSubmit {
                            vm.applyBrowserServerOverride()
                        }
                    Button(vm.ui("ui.browser.ping_server")) {
                        vm.pingBrowserServer()
                    }
                    .buttonStyle(.bordered)
                    Button(vm.ui("ui.browser.server_apply")) {
                        vm.applyBrowserServerOverride()
                    }
                    .buttonStyle(.borderedProminent)
                    Button(vm.ui("ui.browser.server_reset")) {
                        vm.resetBrowserServerOverride()
                    }
                    .buttonStyle(.bordered)
                }
                .padding(.top, 6)
            }
            if !vm.browserStatus.isEmpty {
                Text(vm.browserStatus)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            List(vm.browserLobbies, id: \.selfKey, selection: $vm.selectedLobbyKey) { lobby in
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 6) {
                            Text(lobby.hostName.isEmpty ? (lobby.serverName.isEmpty ? lobby.code : lobby.serverName) : lobby.hostName)
                                .font(.headline)
                            let badgeText = lobby.isLan ? vm.ui("ui.browser.badge_local") : vm.ui("ui.browser.badge_online")
                            let badgeColor: Color = lobby.isLan ? .green : .accentColor
                            Text(badgeText)
                                .font(.caption2.weight(.semibold))
                                .padding(.horizontal, 7)
                                .padding(.vertical, 2)
                                .background(badgeColor.opacity(0.16), in: Capsule())
                                .foregroundStyle(badgeColor)
                        }
                        let parts: [String] = [
                            lobby.mode,
                            lobby.level,
                            "\(lobby.players)/\(lobby.maxPlayers)",
                            lobby.hasPassword ? vm.ui("ui.hosting.password") : "",
                            !lobby.isCompatible ? vm.ui("ui.browser.incompatible") : ((lobby.maxPlayers > 0 && lobby.players >= lobby.maxPlayers) ? vm.ui("ui.browser.full") : "")
                        ].filter { !$0.isEmpty }
                        Text(parts.joined(separator: " - "))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    if let ping = lobby.pingMs, ping >= 0 {
                        let pingText = "\(ping) ms"
                        Text(pingText)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                .tag(vm.lobbyKey(lobby))
            }
            .listStyle(.inset)
        }
        .padding(20)
    }
}

private extension PsyNetLobby {
    var selfKey: String { "\(code)|\(hostIp)|\(port)" }
}
