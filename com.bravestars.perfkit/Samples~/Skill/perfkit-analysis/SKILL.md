---
name: perfkit-analysis
description: Use when asked to read, explain or act on PerfKit performance results (digest.md, analysis.json, report.html, a perf-data folder or a PerfKit session), or to propose performance fixes from a measured session.
---

# PerfKit analysis

PerfKit sessions are measured on device and analyzed by the deterministic `perfkit` CLI. Your job is to turn
its output into concrete, code-level suggestions. **You never decide pass/fail** — the budget file does.

## 1. Get an analyzed session

- If the user gives a session folder or `perf-data/`, check for `digest.md` in it.
- No `digest.md` (or it is older than `meta.json`)? Run:
  `perfkit analyze <session-or-perf-data> --budget Assets/PerfKit/perfkit.budget.json`
  (omit `--budget` if the project has none; the verdict is then "no-budget").
- Need fresh data from a device? `perfkit pull --package <applicationId>` first. To produce a session yourself:
  `perfkit launch --package <id> --scenario <scenarioId> --duration <s> --quit`, wait, then `pull`. While the app
  runs (remote control is on by default; `launch --remote` forces it), `perfkit remote status` / `remote snapshot` /
  `remote mark <label>` talk to it.

## 2. Read in this order — stop as soon as you have enough

1. `digest.md` — verdict, ranked issues, key numbers, worst hitches, steps grouped by name, end-of-loop memory,
   stability (freezes, C# errors, how the app exited) and the list of diagnostic files. Always read it fully.
2. `analysis.json` — only the sections the digest points at (`topHitches`, `stepGroups`/`steps`, `loops.points`,
   `diagnostics.errors.top`, `diagnostics.freezes.items`, `budget.checks`, `timeline` around a timestamp, `warnings`).
3. `events.jsonl` — only to see what happened around a given `t`. `errors.jsonl` — full stack of one error hash.
   `watchdog.jsonl` — freeze timeline. `anr_trace.txt` — the Android ANR trace (main thread stack first).
4. **Never read `frames.csv` whole** (tens of thousands of lines). If unavoidable, read a narrow line range.
5. Binary files are for the user, not you: `snapshots/*.snap` (Memory Profiler: compare first vs last),
   `profiler/*.raw` (Profiler → Load, recorded right after a hitch), `screenshots/*.jpg` (you may view one image
   when it explains a freeze or an error).

## 3. Check comparability before concluding

- `session.isEditor` true → numbers are not representative; say so.
- **FPS locked by a display refresh mismatch** — check this before calling low FPS a performance problem. A frame
  can only be shown on a vsync, so when `session.refreshRateHz` is not a whole multiple of the target
  (`session.targetFrameRate`, -1 = 30 on mobile), FPS sits flat at refresh ÷ ceil(refresh ÷ target): a 60 FPS game on
  a 90 Hz panel runs at 45 (on 60 / 120 Hz it reaches 60; a 30 FPS game is fine on 60 / 90 / 120 Hz). Signs: FPS flat at that value with almost
  no jank, frame time steady at 2 vsyncs (22.2 ms on 90 Hz), main thread mostly `wait`, GPU busy well below 90 %.
  Say "FPS bị khoá do tần số màn hình không khớp" and do not propose CPU/GPU optimisations for it. Fix in the game:
  `KitDisplayRefresh.Match(Application.targetFrameRate)` (`Assets/_KIT/Scripts/Runtime/KitDisplayRefresh.cs`, called
  from `GameEntry` / `KitEntryScene`) picks a supported refresh rate that is a whole multiple of the target; builds
  before it, or devices with no such mode (the device log says `[KitDisplayRefresh] … no supported rate fits`), stay
  locked. Re-measure after the fix before judging FPS.
- Release build → no markers / GC alloc per frame; do not compare absolute numbers with development builds.
- Comparing two sessions → same device model and same build type, otherwise say the comparison is unreliable.
- `session.scenarioResult` = `aborted` → the run stopped early (`scenarioReason`); numbers cover only what ran.
- Loop memory trend needs ≥ 3 successful loops; the first loop is skipped when there are ≥ 4 (warm-up). A few MB
  per 10 loops can be noise on Android (system memory); trust it more when `managedGrowthMBPer10Loops` agrees, or
  when it grows across several runs.
- `diagnostics.previousExit` is about the app run *before* this session (e.g. a crash during the last test) —
  mention it, but do not blame this session for it. `diagnostics.sessionExit` is this session dying.
- Smoothness uses PerfDog's rules (`frames.janks`, `bigJanks`, `janksPer10Min`, `stutterPercent`, also per step and
  per second): Jank = frame > 2× the average of the previous 3 frames and > 83.3 ms; BigJank the same with 125 ms (a
  BigJank is also a Jank); Stutter = Jank frame time ÷ total time. Lead with these when talking about smoothness;
  hitches (median-relative, from 50 ms) are finer-grained and mainly point at the profiler captures and markers.
- `system` (Android system monitor, plus `host_stats.csv` read over adb by PerfKit Desktop): `appCpuAvg` is the game's CPU
  ÷ all cores, so one fully busy core is only 100 ÷ `cores` % — a low App CPU % never rules out a main-thread bottleneck
  (check main thread ms). `totalCpuAvg` far above App CPU means other processes disturbed the run. `pssPeakMB` is what
  Android kills on; "Untracked" in the report = resident − Unity Total Reserved (plugins, ad SDKs, .so, driver), an
  estimate. Power (`powerAvgMW`, `energyMWh`) is whole-device draw on battery only; compare it only between runs with the
  same brightness and network. Unity `gpu` time can exceed frame time on mobile GPUs (frames overlap): use it for trends,
  `gpuBusy` for how loaded the GPU is.
- `threadTime` (builds that read thread CPU time from `/proc/self/task/<tid>/schedstat`, no adb needed): on OpenGL ES the driver waits for the GPU *inside* draw calls, so the render-thread item "Driver thực thi draw call" (`Camera.Render`) holds work and waiting. `driverWorkMs` (CPU work: draw calls, SetPass, uploads) vs `driverWaitMs` (sleeping inside the driver, mostly for the GPU), per second in `timeline[].driverWorkMs / driverWaitMs`. Estimate per ~1 s window, not per frame. Large wait → reduce GPU load (finding-root-cause); large work → fewer draw calls / material switches. Older sessions lack it: then never read that item as pure CPU cost.

## 4. From finding to code

| Finding | Where to look in the game code |
|---|---|
| Hitch with marker `Loading.UpdatePreloading` / `Loading.*` | synchronous `Resources.Load`, `Addressables.WaitForCompletion`, scene loads near `nearestEvent` |
| `GC.Alloc`, `GarbageCollector.*`, high `gcAllocKBPerFrame` | allocations in `Update`/`LateUpdate`: LINQ, string concat/format, boxing, `new List` per frame, closures |
| `Canvas.SendWillRenderCanvases` | UI rebuilds: text/layout changes every frame, large dirty canvases |
| `Animators.Update`, `ParticleSystem.Update` | many active animators/particles, culling mode |
| `Gfx.WaitForPresentOnGfxThread`, main `wait` large while GPU ms ≈ frame time | GPU bound: overdraw, shaders, resolution, post-processing. On Android the *main* thread does the waiting, so the render thread then shows a large "Chờ main thread gửi lệnh" (`rt_idle`) — that is idle time, not a CPU bottleneck. CPU bound only when main thread work (main minus `wait`) ≈ frame time. To find *what* the GPU spends on, follow the finding-root-cause skill (sweep results in `gpuSweep`, digest "Tìm nguyên nhân GPU") |
| `Physics.*` | collider counts, FixedUpdate rate |
| Managed heap / system memory growing | caches, event subscriptions not removed, textures not unloaded — confirm with a looping scenario |
| `memory-leak` issue / `loops.memoryGrowthMBPer10Loops` | managed also grows → references kept (static caches, events not unsubscribed, pooled objects never released); only native grows → textures/assets/AudioClips not unloaded, `Resources.UnloadUnusedAssets` never reached. Compare the first and last `*.memory.json` (§5); the user can diff the `.snap` files in Memory Profiler |
| `freeze` issue (main thread blocked ≥ threshold) | synchronous I/O, `WaitForCompletion`, huge JSON parse, deadlock waiting for a thread; check `screenshots/freeze_*` and `anr_trace.txt` |
| `errors` issue | open the stack in `errors.jsonl` for that hash; fix the throw site, not the symptom. Errors in a scenario often come from a broken game command (`Assets/Automation/Commands`) — say which |
| Failed step (`stepGroups[].failReasons`) | timeout waiting for UI/state → either a real game bug or a command that waits on the wrong condition; read the command source before blaming the game |

Use `nearestEvent` and the game events (`level.started/finished/failed`, `popup.opened`, `shop.opened`,
`booster.used`, `ad.shown/closed`, `scene.loaded`, `mark`) to tie a hitch to a game action, then search the code for
that action. Game events come from `Assets/PerfKit/Listeners/GameEventListener.cs`, so manual sessions have them too.

**Main thread by category** (`analysis.json` → `cpu`, digest "Main thread theo hạng mục", development builds only):
categories sum to the main thread; `other` = main thread minus all of them, `gc` is nested inside the others and not
stacked. Markers per category: `meta.json` → `cpuCategories`. Hitches also list their two largest categories
(`topHitches[].cpu`).
- `editor` large → Editor session: Editor repaint and VSync wait; ignore it and look at the game categories.
- `wait` large on device → CPU has headroom (VSync / target FPS) or waits for the GPU (check render thread p95).
- `scripts` → `Update`/`LateUpdate`/coroutines, including DOTween and Spine. `ui` → Canvas rebuilds.
  `loading` → synchronous loads at scene change. `other` > ~15 % → work outside the PlayerLoop phases listed; open a
  Profiler capture.

**Thermal** (`analysis.json` → `thermal`, Android device only, from `thermal.sampled` events): battery °C
start/end/max and rise per 10 min, max `PowerManager` status (0 none … 6 shutdown), `secondsThrottled` (status ≥ 2
moderate), `headroomMax` (≥ 1.0 = throttling). Budget metrics: `maxBatteryTempC`, `batteryTempRiseC`,
`maxThermalStatus`, `thermalThrottledSeconds`.
- FPS dropping late in a long session while CPU categories stay flat and status ≥ 2 → the device throttled. Compare
  sessions only at a similar start temperature, and let the device cool between runs.
- Battery °C lags the SoC: use status/headroom for "throttling now", battery rise for "the game heats the phone".

**Report charts**: events drawn as markers come from `--chart-events` / `--report-config` /
`Assets/PerfKit/perfkit.report.json`; render counters have min/avg/p95/max (`render`).

## 5. Memory: what can still be cut

Do this when the request is about memory and the session has `snapshots/*.memory.json` (exported from each `.snap` by `perfkit snapshot`);
for a whole-session analysis see §6 (memory is only a short part there). The goal is a list of concrete savings — which object/asset, how many MB, what to change —
biggest first, not a description of where memory goes.

**Reading an export.** `nativeObjects` has one object per line, sorted by size (largest first); a file has 30k+
lines, so **never read it whole**. Read the first ~70 lines (`captureFlags`, `totals`, `nativeTypes` = per-type
totals), then `Grep` it: `"type":"Texture2D"` with a head limit of 30 gives the 30 largest textures; a name finds one
asset in every snapshot. Fields:
- `persistent: true` = loaded from an asset file; `false` = created at runtime (RenderTexture, `new Texture2D`,
  instantiated material/mesh). `dontDestroyOnLoad: true` = survives scene changes.
- `totals.residentBytes` = RAM really used on the device — the number to reduce. `totalCommittedBytes` (Allocated) is
  virtual and includes Android Runtime / mapped files (their sizes are in `warnings`): never present it as RAM use.
  `native/managed/graphics/untrackedBytes` split it; `-1` = not in this capture (not captured at Full depth).
- `managedTypes` = C# heap by type (count, bytes).
- `report.html` → Memory already lists duplicates, asset-config findings (read/write, uncompressed, mipmaps on UI,
  audio decompress-on-load, large font atlas, oversized) and leak suspects computed by the CLI; reuse those numbers.

**Candidates, with the evidence that proves each:**

| Candidate | Evidence in the export | Confirm in the repo / fix |
|---|---|---|
| Same asset loaded twice | same `type` + `name` + `bytes` two or more times | asset both in `Resources` and a bundle/Addressables group, or one texture packed into two atlases → keep one reference |
| Texture too big / not compressed | Texture2D bytes ≈ w×h×4 (RGBA32), or larger than it is ever shown | `.meta`: Android override `textureFormat`, `maxTextureSize` → ASTC, smaller max size |
| Read/Write enabled | texture/mesh about 2× its expected size (CPU copy kept) | `.meta` `isReadable: 1` / model `m_IsReadable` → off unless code reads pixels/vertices |
| Mipmaps on UI/sprites | UI texture ~33 % larger than w×h×bpp | `.meta` `enableMipMap: 1` → off for UI |
| Audio decompressed on load | AudioClip far larger than the file | `.meta` `loadType: 0` on long clips → Compressed In Memory, Streaming for music |
| Large font atlas | font / TMP atlas texture ≥ 4 MB | atlas size, dynamic atlas growth, unused fallback fonts |
| Loaded but not needed now | assets of another screen/feature (a popup's or event's art, another scene's atlas) present in a snapshot taken elsewhere | `Grep` the asset's GUID (from its `.meta`) in scenes, prefabs, ScriptableObjects and code (`Resources.Load` paths, Addressables keys). Used only by one popup/event → load on open, release on close (`Addressables.Release`, `Resources.UnloadUnusedAssets` after scene change) |
| Kept alive across scenes | `dontDestroyOnLoad: true` objects; singletons holding sprites/textures/lists | managers caching assets → clear or bound the cache on scene change |
| Runtime objects piling up | `persistent: false` RenderTexture / Texture2D / Material / Mesh whose count grows across snapshots | `RenderTexture` never released, `new Texture2D` without `Destroy`, `renderer.material` (copies) instead of `sharedMaterial` |
| Managed growth | `managedTypes` or `totals.managedBytes` growing across snapshots | static lists/dictionaries, event subscriptions never removed, caches without a limit |
| SDKs | large `untrackedBytes`; objects from SDK folders | name the SDK; savings are configuration (e.g. ads preloaded), rarely game code |
| PerfKit itself | names starting with `PerfKit` (e.g. `PerfKitScreen`) | measurement overhead, absent from release builds → never count as a saving |

Compare snapshots: the same game state captured later with more memory = leak; objects of Home still present in a
Gameplay snapshot (or the reverse) = not released on scene change. Unnamed objects (`"name":""`) cannot be traced to an
asset: group them by type and size and say so. "Unused" needs repo evidence ("no reference to GUID … in scenes,
prefabs or code"); without it, label the item a guess.

**Verify every problem before you report it.** The report's Memory → "Vấn đề" table (leak, duplicate, oversize, asset
settings, growth) is rule-based and labels items "Chắc chắn" / "Nghi ngờ"; treat it as a list of candidates, not as
conclusions. For each item you mention:
1. **Is it real?** Re-check it in the export (Grep the name in each `*.memory.json`) and in the repo. Duplicated
   components (ParticleSystem, RectTransform, Image…) are usually instances of one prefab, not waste — only call them a
   problem when the count is unexpected for that screen. A leak needs snapshots of the same game state. "Oversized" is
   ≥ 4× the median of its type and may be intended (backgrounds, atlases). An asset-setting finding must match the
   actual `.meta` value (open it). Drop items that fail the check and say why in one line.
2. **Where exactly?** Name the asset path (find it by name: Glob `**/<name>.*` under `Assets/`, then its `.meta`
   GUID), who loads it (Grep the GUID in `*.unity`, `*.prefab`, `*.asset`; Grep the name / `Resources.Load` path /
   Addressables key in `*.cs`), and which screen / feature / event that is (e.g. `Assets/_Game/Prefab/UI/Popup/…`,
   `Event/<EventName>/…`). For runtime objects (`persistent: false`) name the script and method that creates them.
   Assets under SDK folders (`MaxSdk`, `Firebase`, `GoogleMobileAds`, `Spine`…) → say it is the SDK's and only
   configuration can change it.
3. **How to fix it**, concretely: the import setting to change in which `.meta` (with the target value, e.g. Android
   override `textureFormat: ASTC 6x6`, `maxTextureSize: 1024`, `isReadable: 0`, `enableMipMap: 0`, `loadType: 1`), or
   the code change at `file:line` (load on open / release on close, `sharedMaterial`, `Destroy` / `Release` the
   RenderTexture, clear the cache on scene change).
4. **Confidence**: Chắc chắn only when steps 1–2 found direct evidence (the `.meta` value, one asset file loaded twice,
   a GUID referenced by exactly that screen); otherwise Nghi ngờ, with what is missing to confirm it.

End a memory analysis with a savings table: object/asset (path) · type · MB now · estimated MB saved · where it is
loaded (prefab / scene / script) · fix · confidence (Chắc chắn / Nghi ngờ). Add up only the certain savings and relate
them to `residentBytes`.

## 6. Report back

- One line: the verdict as the CLI states it (never upgrade or downgrade it).
- The top 3–5 problems, each with: evidence (numbers + file/field), likely cause, concrete fix with file paths.
- Memory scope: when the request is about memory (memory analysis, "what can be cut"), end with the full §5 savings
  table. In a whole-session analysis memory is one part among the others (FPS, bottleneck, hitches, CPU, GPU,
  stability): summarise its trend and at most the 3 largest savings, without the full §5 pass — but still verify
  those 3 (§5 steps 1–4: real or not, which asset / prefab / script, how to fix, confidence).
- When FPS is locked by the display refresh (§3), say so first, before any other FPS finding.
- Say explicitly what is a guess (e.g. no marker data in release builds).
- Suggest the next measurement that would confirm the fix (e.g. re-run and `perfkit report --compare <old>`).
