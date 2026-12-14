---
name: finding-root-cause
description: Use when a PerfKit session shows a performance bottleneck (low FPS, GPU busy near 100 %, frame time above target) and the question is why — which rendering feature, object group, shader or setting causes it, how to measure that on one build (GPU root-cause sweep), and how to read the sweep results (digest "Tìm nguyên nhân GPU", analysis.json gpuSweep). Starts with GPU bottlenecks.
---

# Finding the root cause of a bottleneck

Read results with the perfkit-analysis skill first (digest.md, analysis.json). This skill starts once you know
**which resource** limits the frame and need to know **what in the game** causes it. GPU is covered now; CPU, memory and
thermal sections will follow.

Never name a cause without evidence from a measurement that isolates it. "Draw calls are high" is not a cause until
switching something off moves the frame time or GPU busy %.

## 1. Which resource is the bottleneck

| Evidence (analysis.json) | Bottleneck |
|---|---|
| `gpuBusy.avg` ≥ ~85 % and FPS below target, main thread work (main minus `wait`) well under frame time | **GPU** → §2 |
| main thread work ≈ frame time, `gpuBusy` well below 85 % | CPU main thread (perfkit-analysis §4: categories, markers) |
| render thread p95 ≈ frame time while main waits | CPU render thread (draw calls / SetPass, batching) |
| FPS drops late in the session, GPU clock (`system.gpuMhzMax` / host gpu_mhz) falls, `thermal.secondsThrottled` > 0 | **Thermal**: the device lowers clocks; reduce total load, compare runs only at the same start temperature |
| No `gpuBusy` (no PerfKit Desktop during the run) | Unknown: Unity `gpu` ms overlaps frames on mobile, trend only. Ask for a run with PerfKit Desktop connected (it reads gpubusy over adb) |

## 2. GPU: what can cause it

| Group | Typical causes | What the sweep shows |
|---|---|---|
| Fill rate (most common on mid/low Adreno/Mali) | overdraw (stacked transparent UI, particles, sprites, full-screen backgrounds), high render resolution, heavy fragment shaders, full-screen effects | `scale_075` / `scale_050` save roughly in proportion to pixels (−44 % / −75 % of the GPU load); `hide.transparent`, `hide.particle`, `hide.ui`, a `hide.shader:*` save a lot |
| Memory bandwidth | large / uncompressed textures, no mipmaps on 3D textures, HDR, MSAA, render-target switches, depth texture, extra cameras, `ReadPixels` / grab passes | `texture_mip2`, `no_msaa`, `no_depth_texture`, `hide.camera:*` save; device heats quickly |
| Vertex | many triangles (spline / generated meshes, no LOD), skinning, heavy vertex shaders, shadow pass re-drawing the scene | resolution saves little; `hide.mesh` / a shader saves a lot with a large negative `trianglesDelta`; `no_shadows` saves |
| Draw submission | many draw calls and state changes (mostly CPU, a little GPU) | `drawCallsDelta` large where the saving is; render thread high |
| Thermal | clocks lowered | baseline_end clearly above baseline (`driftGpuBusyPct`), GPU clock falling |

## 3. Measure on one build: the GPU root-cause sweep

Everything is switched at runtime by Automation commands, so **one development build** is enough:

| Command | Does |
|---|---|
| `render.list_groups` | logs visible renderers by kind and shader, transparent count, layers, cameras, pipeline, Quality settings |
| `display.set_render_scale scale=0.5..1` | renders the whole game at a fraction of the panel resolution |
| `render.set setting=<name> value=<v>` | `shadows off`, `shadow_distance`, `texture_mip 0..3`, `msaa 0`, `lod_bias`, `max_lod`, `pixel_lights`, `anisotropic off`, `soft_particles off`, `depth_texture off` (shadows / msaa / pixel_lights / soft_particles / depth_texture: Built-in pipeline only) |
| `render.hide_group group=<g> hidden=true` | `transparent`, `particle`, `sprite`, `spine`, `mesh`, `ui`, `shader:<name>`, `layer:<name>`, `camera:<name>` / `camera:extra` |
| `render.reset` | undoes all of the above |

Scenarios (run with PerfKit Desktop connected so GPU busy % is read per step):
- `gpu_root_cause` — ships with PerfKit, works in any game: open the screen to measure (e.g. a heavy level), start it,
  do not touch the screen. ~15 s per variant, 6–10 min in total.
- A game scenario can enter its own heavy screen first and call `GpuSweep.Run(c, seconds, extraGroups)` with its own
  groups (in this repo: `render_group_sweep`, `Assets/PerfKit/Scenarios/RenderGroupSweepScenario.cs`, which enters the
  current level and adds the game's shaders). Run `game.set_level` first so two runs measure the same level.
- One manual check from the terminal while the app runs: `perfkit remote run render.set setting=shadows value=off`.

Only switch features **off**: switching on something the build stripped (shader variants) can render wrongly.

Conditions for a trustworthy sweep: device cool at start, brightness fixed, nothing else running, a static or repeatable
screen (an idle level, no animations starting halfway). If you suggest a sweep, state these.

## 4. Read the sweep

`digest.md` → "Tìm nguyên nhân GPU", `analysis.json` → `gpuSweep`:
- `basis`: `gpuBusy` (ranked by GPU busy % change, reliable) or `frameTime` (no gpubusy: weaker; useless when
  `fpsCapped`, since a capped frame rate cannot get faster).
- `baselineGpuBusyPct`, `driftGpuBusyPct` (baseline_end − baseline), `noiseGpuBusyPct` (max of 3 points and 2× drift).
  `rows[]` sorted by saving: `gpuBusyDelta` (negative = saving), `gpuShareOfLoadPct` (share of the GPU load that feature
  costs), `frameMsDelta`, `drawCallsDelta`, `trianglesDelta`, `significant` (beyond noise), `failed`.
- Rows are not additive: groups overlap (a sprite can also be transparent, a shader spans several kinds).

Decide in this order:
1. **Is it GPU at all?** Baseline GPU busy < ~70 % and no row significant → not GPU bound; go back to §1.
2. **Pixels or geometry?** `scale_050` saving ≥ ~50 % of the load → per-pixel cost (fill rate / bandwidth). Saving
   small (< ~20 %) → per-vertex or per-draw cost.
3. **Which content?** The largest significant `hide.*` rows name the group: a shader, transparent objects, particles,
   UI, a camera. For per-pixel cost, transparent / particle / UI rows mean overdraw; a `shader:*` row with a large saving
   and few renderers means an expensive fragment shader covering much of the screen.
4. **Which setting?** `texture_mip2` → texture bandwidth; `no_shadows` → shadow pass; `no_msaa` / `no_depth_texture` →
   render targets; `hide.camera:*` → an extra camera pass.
5. **Cross-check** with `drawCallsDelta` / `trianglesDelta`: a row that saves GPU while removing few draw calls and
   triangles points at fragment cost (screen area × shader).
6. Report a cause only for significant rows; label others "within noise". `failed` rows measured nothing.

## 5. From cause to code

| Cause | Where to look | Typical fix |
|---|---|---|
| Expensive shader (`hide.shader:X`) | find the shader file (`Shader "X"`), materials using it (`Grep` the shader GUID from its `.meta` in `*.mat`) | fewer texture samples, simpler lighting, move work to vertex shader, opaque/cutout instead of blend, LOD shader for small objects |
| Overdraw (transparent / particle / UI / sprite) | prefabs with large transparent sprites or full-screen images, particle systems (max particles, size), Canvases with stacked panels | trim transparent areas (tight sprite meshes), fewer layers, disable hidden full-screen UI, opaque background, smaller/fewer particles |
| Resolution (large scale saving) | Player Settings / code setting resolution | lower render scale on weak devices (`Screen.SetResolution` or a device-tier setting), keep UI sharp where possible |
| Texture bandwidth (`texture_mip2`) | texture `.meta` Android overrides: `textureFormat`, `maxTextureSize`, `enableMipMap` | ASTC compression, smaller max size, mipmaps on 3D textures |
| Shadows | Quality level for Android (`ProjectSettings/QualitySettings.asset`), lights' shadow type, renderers' cast/receive | shorter shadow distance, cast shadows only on key objects, blob shadows |
| Extra camera / depth texture | cameras in scenes and prefabs: `depthTextureMode`, clear flags, render textures | merge cameras, render a static background once into a texture, drop the depth texture if no shader reads it |
| Triangles (vertex bound) | generated / spline meshes (resolution settings), imported models | fewer segments, LOD, mesh simplification |

Name the file, the asset and the number (e.g. "hiding shader ToonyColor_Glass saves 18 points of GPU busy, 25 % of the
load; it is used by …"). Say what is a guess.

## 6. Confirm the fix

Re-run the same sweep (or just the baseline) on the same device, same level, cooled down, and compare:
`perfkit report <new> --compare <old>`. A fix is confirmed when baseline GPU busy drops by more than the noise of
both runs.
