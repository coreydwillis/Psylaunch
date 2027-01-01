# Platform Differences: Starlight Odyssey

Generated automatically by `tools/lint_manifest.py` from `platformReason` annotations. Do not edit by hand.

| Scope | Item | Windows | macOS | Linux | Reason |
| :--- | :--- | :---: | :---: | :---: | :--- |
| Choice | Anti-Aliasing: 4x MSAA | Yes | No | Yes | Uses hardware MSAA on Direct3D and Vulkan backends. |
| Choice | Anti-Aliasing: MetalFX Upscaling | No | Yes | No | Uses Apple Silicon MetalFX upscaling on macOS. |
| Choice | Window Mode: Borderless Window | Yes | No | No | macOS and Linux native fullscreen modes already behave as borderless windows. |
| Control | Gamescope Compositor | No | No | Yes | Uses the Linux Gamescope micro-compositor for nested scaling. |
| Hosting Choice | Hosting: Atmosphere Rendering: Volumetric Nebula | Yes | No | Yes | Uses compute-shader nebula rendering on desktop Vulkan and Direct3D. |
