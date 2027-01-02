# Controller Support Guide

Psylaunch provides a shared, game-agnostic controller framework across Windows (WinForms), macOS (SwiftUI), and Linux (GTK4 + libadwaita). A consumer declares which controller types and input backends its game or recomp supports in `launcher.json`, plugs in its own bindable actions with `rebind_table`, and lets the launcher handle device detection, prompt choices, vector diagrams, live callout syncing, and menu navigation.

## Quick-Start Template

Add a `controller` capability block to `launcher.json` and wire the standard controls inside a Controller tab:

```json
{
  "capabilities": {
    "controller": {
      "enabled": true,
      "supportedTypes": ["xbox", "playstation", "nintendo"],
      "defaultLayout": "auto",
      "nintendoConfirmStyle": "east",
      "recomp": {
        "xbox": "xinput",
        "playstation": "hid_sony",
        "nintendo": "sdl_gamepad"
      }
    }
  },
  "tabs": [
    {
      "id": "controller",
      "titleKey": "tab.controller",
      "icon": "controller",
      "kind": "settings",
      "restoreDefaults": true,
      "sections": [
        {
          "id": "controller_main",
          "titleKey": "section.controller.main",
          "controls": [
            {
              "id": "controller_enabled",
              "use": "std.controls.controller_enabled",
              "bind": { "driver": "launcher_json", "key": "controller.enabled" }
            },
            {
              "id": "prompt_icons",
              "use": "std.controls.prompt_icons",
              "bind": { "driver": "launcher_json", "key": "controller.prompts" }
            },
            {
              "id": "controller_diagram",
              "use": "std.controls.controller_diagram",
              "bindingControlId": "prompt_icons",
              "rebindControlId": "rebind_table",
              "callouts": {
                "LeftStick": "callout.left_stick",
                "RightStick": "callout.right_stick"
              }
            },
            {
              "id": "controller_status",
              "use": "std.controls.controller_status"
            },
            {
              "id": "stick_deadzone",
              "use": "std.controls.stick_deadzone",
              "bind": { "driver": "launcher_json", "key": "controller.deadzone" }
            },
            {
              "id": "stick_sensitivity",
              "use": "std.controls.stick_sensitivity",
              "bind": { "driver": "launcher_json", "key": "controller.sensitivity" }
            },
            {
              "id": "stick_curve",
              "use": "std.controls.stick_curve",
              "bind": { "driver": "launcher_json", "key": "controller.curve" }
            },
            {
              "id": "controller_rumble",
              "use": "std.controls.controller_rumble",
              "bind": { "driver": "launcher_json", "key": "controller.rumble" }
            }
          ]
        }
      ]
    }
  ]
}
```

### Key Fields

- `capabilities.controller.enabled` (`bool`): Enables controller capability predicates (`visibleWhen: { "capability": "controller", "equals": true }`).
- `capabilities.controller.supportedTypes` (`string[]`): Non-empty subset of `["xbox", "playstation", "nintendo"]`. Drives:
  - Auto-generated options on `std.controls.prompt_icons` when the adapter does not return custom prompt packs from `list_prompt_packs`.
  - Which layout toggle buttons appear on `controller_diagram` (hidden automatically when only one type is supported).
  - Capability predicates `controller_xbox`, `controller_playstation`, and `controller_nintendo` for hiding or showing per-type tuning controls.
  - Unsupported-controller warning suffix on unbound `controller_status` (`ui.controller.detected_unsupported_suffix`) when a player plugs in a controller family that is not listed in `supportedTypes`.
- `capabilities.controller.defaultLayout` (`"auto" | "xbox" | "playstation" | "nintendo"`): Initial diagram layout when `prompt_icons` is `"auto"` and no matching controller is connected.
- `capabilities.controller.nintendoConfirmStyle` (`"east" | "south"`, default `"east"`): Controls launcher UI navigation confirm/back mapping for Nintendo controllers (see below).
- `capabilities.controller.recomp` (`object`): Optional map from controller type (`xbox`, `playstation`, `nintendo`) to backend identifier (`xinput`, `directinput`, `hid_sony`, `hid_nintendo`, `sdl_gamepad`, `gamecontroller`, `native_recomp`, `adapter_managed`, `none`). Documents clearly which runtime path handles each family.

## Supported Controller Types and Backends

| Controller Family | Canonical Names / VID | Recommended Native / Patch Backend | Recommended Recomp Backend | Launcher Polling |
| :--- | :--- | :--- | :--- | :--- |
| Xbox | XInput, `0x045E` (and XInput-compatible pads) | `xinput` (Windows), `sdl_gamepad` (Linux), `gamecontroller` (macOS) | `xinput` or `sdl_gamepad` / `native_recomp` | XInput 1.4/1.3/9.1.0 (Win), `GCController` (macOS), `/dev/input/js*` ioctl map (Linux) |
| PlayStation | Sony DS4 / DualSense, `0x054C` (`05C4`, `09CC`, `0BA0`, `0CE6`, `0DF2`) | `hid_sony` (Windows raw HID), `sdl_gamepad` (Linux), `gamecontroller` (macOS) | `sdl_gamepad`, `gamecontroller`, or `hid_sony` | Overlapped Win32 HID reader (Win), `GCController` (macOS), `/dev/input/js*` ioctl map (Linux) |
| Nintendo | Switch Pro / Joy-Con / NSO, `0x057E` (`2009`, `2006`, `2007`, `200E`, `2017`, `2019`) | `hid_nintendo` (Windows raw HID) or `sdl_gamepad` | `sdl_gamepad`, `gamecontroller`, or `native_recomp` | Overlapped Win32 HID reader with USB init handshake for Pro (`0x30`, `0x21`, `0x31`, and BT `0x3F`) (Win), `GCController` (macOS), `/dev/input/js*` ioctl map (Linux) |

### Backend Enum Values

- `xinput`: Windows XInput (Xbox One/Series, XInput-mode controllers).
- `directinput`: Legacy Windows DirectInput API.
- `hid_sony`: Direct Win32/HID parsing for DualShock 4 and DualSense (USB and Bluetooth).
- `hid_nintendo`: Direct Win32/HID parsing for Switch Pro and Joy-Con (report `0x3F` BT simple and `0x30`/`0x21`/`0x31` full USB/BT reports).
- `sdl_gamepad`: SDL2/SDL3 Gamepad abstraction covering Xbox, PlayStation, and Nintendo uniformly.
- `gamecontroller`: Apple `GameController.framework` (`GCController`) on macOS.
- `native_recomp`: Built-in controller stack owned by the recompilation runtime.
- `adapter_managed`: Handled and reported through the game adapter (`read_settings` / `list_prompt_packs`).
- `none`: Explicitly unsupported for this controller type.

### Per-Type Conditional Controls

Use `visibleWhen` predicates to show controls specific to one family (for example, touchpad cursor options on PlayStation or Nintendo confirm style notes):

```json
"visibleWhen": {
  "capability": "controller_playstation",
  "equals": true
}
```

Valid capability keys are `controller`, `controller_xbox`, `controller_playstation`, and `controller_nintendo`.

## Live `rebind_table` and `slotControls` to `controller_diagram` Syncing

Set `"rebindControlId"` on a `controller_diagram` control to the ID of a `rebind_table` control in the same manifest. Gate 1 (`tools/lint_manifest.py`) verifies that the referenced ID exists and has `"type": "rebind_table"`.

You can also set `"slotControls"` on `controller_diagram` to map canonical gamepad slot names (`GamepadL2`, `GamepadL1`, `GamepadSelect`, `GamepadR2`, `GamepadR1`, `GamepadStart`, `GamepadL3`, `GamepadR3`, `GamepadNorth`, `GamepadWest`, `GamepadSouth`, `GamepadEast`, `GamepadDpadUp`, `GamepadDpadDown`, `GamepadDpadLeft`, `GamepadDpadRight`) to `choice` or `segmented` controls in the same manifest. At runtime, selected option labels populate diagram callouts after `rebindControlId` using the same slot mapping rules (direct override for shoulder/menu slots, append with `·` for stick clicks, and merged `Face`/`Dpad` summaries).

Optional `"extraHints"` entries add wrapping dynamic hint lines above the menu navigation hint below the diagram. Each entry specifies `templateKey`, optional `layouts` (`["xbox" | "playstation" | "nintendo"]`), optional `visibleWhen` predicate, and optional `vars` mapping `{varName}` placeholders to control IDs whose resolved choice display label is substituted live.

At runtime, `resolve_diagram_callouts` / `ResolveDiagramCallouts` maps canonical gamepad bindings to diagram slots automatically:

| Canonical Input | Diagram Slot |
| :--- | :--- |
| `GamepadL2` | `L2` (LT / L2 / ZL) |
| `GamepadL1` | `L1` (LB / L1 / L) |
| `GamepadSelect` | `View` (View / Share / Minus) |
| `GamepadR2` | `R2` (RT / R2 / ZR) |
| `GamepadR1` | `R1` (RB / R1 / R) |
| `GamepadStart` | `Menu` (Menu / Options / Plus) |
| `GamepadL3` | `LeftStick` (appended after existing label) |
| `GamepadR3` | `RightStick` (appended after existing label) |
| `GamepadNorth` / `GamepadWest` / `GamepadSouth` / `GamepadEast` | `Face` (joined in N/W/S/E order) |
| `GamepadDpadUp` / `Down` / `Left` / `Right` | `Dpad` (joined with `/`) |

Whenever a player rebinds an action, changes a linked `slotControls` or `extraHints` control, applies a preset, or clicks Reset in the rebind dialog, the diagram callouts and dynamic hints update live across all three OS shells. Static entries in `callouts` (such as `LeftStick` movement or `RightStick` camera look) remain visible as base labels.

On Windows, `ControllerDiagramControl` renders the extra hints and menu navigation hint in a wrapping label below the canvas and measures its height dynamically so wrapped lines never clip.

Note: Set `"supportedTypes"` on `controller_diagram` only when restricting the diagram to a narrower subset of `capabilities.controller.supportedTypes`. Gate 1 rejects any entry not present in `capabilities.controller.supportedTypes`.

## Nintendo Physical Layout and Confirm Style

Psylaunch stores gamepad bindings using **positional canonical names** so saved configs transfer cleanly between Xbox, PlayStation, and Nintendo hardware:

| Position | Canonical Name | Xbox Label | PlayStation Label | Nintendo Label |
| :--- | :--- | :--- | :--- | :--- |
| Bottom | `GamepadSouth` | A | Cross | B |
| Right | `GamepadEast` | B | Circle | A |
| Left | `GamepadWest` | X | Square | Y |
| Top | `GamepadNorth` | Y | Triangle | X |
| Left Shoulder | `GamepadL1` | LB | L1 | L |
| Right Shoulder | `GamepadR1` | RB | R1 | R |
| Left Trigger | `GamepadL2` | LT | L2 | ZL |
| Right Trigger | `GamepadR2` | RT | R2 | ZR |
| Left Menu | `GamepadSelect` | View | Share / Create | Minus (-) |
| Right Menu | `GamepadStart` | Menu | Options | Plus (+) |
| Left Stick Click | `GamepadL3` | L3 | L3 | LS |
| Right Stick Click | `GamepadR3` | R3 | R3 | RS |

Because physical `A` sits on the East (right) face button and physical `B` sits on the South (bottom) face button on Nintendo controllers:

- `"nintendoConfirmStyle": "east"` (default): physical `A` (East) confirms (`select`) and physical `B` (South) goes back (`back`) inside the launcher UI, matching Nintendo console conventions. Uses `ui.controller.hints_home_nintendo`, `ui.controller.hints_pages_nintendo`, and `ui.controller.diagram_hint_nintendo`.
- `"nintendoConfirmStyle": "south"`: physical `B` (South) confirms and physical `A` (East) goes back, matching Xbox/PlayStation positional muscle memory. Uses `ui.controller.hints_home_nintendo_south`, `ui.controller.hints_pages_nintendo_south`, and `ui.controller.diagram_hint_nintendo_south`.

On Linux, `/dev/input/js*` metadata is read via `JSIOCGBTNMAP` and `JSIOCGAXMAP` using positional `BTN_SOUTH` / `BTN_EAST` / `BTN_WEST` / `BTN_NORTH` codes (remember Linux defines `BTN_X == BTN_NORTH` and `BTN_Y == BTN_WEST`), and `/sys/class/input/js*/device/id/bustype` appends `(USB)` or `(Bluetooth)` when absent from the device name. On all three OSes, Bluetooth `"Wireless Controller"` names (when not containing `"xbox"` or `"microsoft"`) are detected as PlayStation controllers. On Windows, `ControllerHid.IsGamepadUsage` checks HID usage page `0x01` with usage `0x04` (joystick) or `0x05` (gamepad) so non-gamepad HID collections on composite pads are skipped and disposed instead of falling back to them, Sony (`0x054C`) paths are ordered before Nintendo (`0x057E`) paths, `ControllerHid.ParseNintendoReport` decodes Bluetooth simple reports (`0x3F`) and full USB/BT reports (`0x30`, `0x21`, `0x31`), and `GamepadHid` sends a best-effort USB Switch Pro initialization handshake (`0x80 0x02`, `0x80 0x04`) when opening PID `0x2009` over USB. On macOS, `GCController` handles Xbox, PlayStation, and Nintendo Switch Pro / Joy-Con devices natively.
