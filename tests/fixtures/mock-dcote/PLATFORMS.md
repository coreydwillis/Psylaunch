# Platform Differences: Mock Coastal Haunting

Generated automatically by `tools/lint_manifest.py` from `platformReason` annotations. Do not edit by hand.

| Scope | Item | Windows | macOS | Linux | Reason |
| :--- | :--- | :---: | :---: | :---: | :--- |
| Choice | Anti-Aliasing: MetalFX (macOS) | No | Yes | No | Uses MetalFX upscaling on macOS. |
| Choice | Anti-Aliasing: Shader AA (Win/Linux) | Yes | No | Yes | Uses shader anti-aliasing on Windows and Linux. |
| Choice | Window Mode: Borderless Window | Yes | No | No | macOS and Linux native fullscreen modes already behave as borderless windows. |
| Tab | Compatibility | Yes | No | No | Applies Windows DirectX compatibility flags. |
| Tab | ReShade | Yes | No | No | Uses Direct3D ReShade shaders on Windows. |
