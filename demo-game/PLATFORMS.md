# Platform Differences: Skyline Sample

Generated automatically by `tools/lint_manifest.py` from `platformReason` annotations. Do not edit by hand.

| Scope | Item | Windows | macOS | Linux | Reason |
| :--- | :--- | :---: | :---: | :---: | :--- |
| Choice | Anti-Aliasing: 4x MSAA | Yes | No | Yes | Uses MSAA on Direct3D and Vulkan backends. |
| Choice | Anti-Aliasing: MetalFX Upscaling | No | Yes | No | Uses Apple Silicon MetalFX upscaling. |
| Choice | Window Mode: Borderless Window | Yes | No | No | macOS and Linux native fullscreen modes already behave as borderless windows. |
| Control | Gamescope Compositor | No | No | Yes | Uses the Linux Gamescope micro-compositor. |
| Hosting Choice | Hosting: Weather Mode: Volumetric Fog | Yes | No | Yes | Requires desktop shader path in the sample fixture. |
