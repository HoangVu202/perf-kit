---
name: perfkit-authoring
description: Use when asked to create or change PerfKit commands, scenarios or events for a game (e.g. "tạo kịch bản vào level 3 rồi thoát, lặp 10 phút", "add a command that opens the shop", "chụp memory mỗi lần vào level"), or to make a scenario runnable on device.
---

# PerfKit authoring

PerfKit measures performance on device. Commands come from the separate Automation package
(`com.bravestars.automation`, namespace `Bravestars.Automation`, define `AUTOMATION_ENABLED`); the game's commands live
in `Assets/Automation/Commands/`. Scenarios, events and listeners live in `Assets/PerfKit/`. Neither folder has an
asmdef when the game code is in `Assembly-CSharp`; never put game code inside the packages. Templates: `templates/`
next to this file (`CommandTemplate.cs.txt` from Automation, `ScenarioTemplate.cs.txt`, `EventTemplate.cs.txt`).

## 0. Before writing code

1. `Assets/PerfKit/` or `Assets/Automation/` missing → ask the user to run `Tools/PerfKit/Setup Project` (it also
   runs `Tools/Automation/Setup Project`).
2. Read `Assets/PerfKit/Generated/manifest.json` (if present): existing commands, scenarios, events, and
   `missingCommands`. Reuse a command before writing a new one. Built-ins from Automation: `app.wait`,
   `app.wait_frames`, `app.gc_collect`, `app.unload_unused`, `app.set_fps_cap`, `app.set_quality`, `scene.load`,
   `display.set_render_scale`, `render.list_groups`, `render.hide_group`, `render.set`, `render.reset`, `ads.max_debugger`;
   from PerfKit: `perf.snapshot`, `perf.profile`, `perf.screenshot`, `perf.mark`, and the scenario `gpu_root_cause` (a
   game scenario can enter its own screen and call `GpuSweep.Run`; see the finding-root-cause skill).
3. Find the game's real entry points: the method the UI button calls, the scene/screen manager, the flag or event that
   says "done" (loaded, popup shown, level ready). Search for the button handler first, then the manager it calls.

## 1. Commands (`Assets/Automation/Commands/<Domain><Verb>Command.cs`)

- `public sealed class XCommand : AutomationCommand`, `Execute(CommandContext ctx)`, namespace `Automation.Game`,
  `using Bravestars.Automation;`. Shared game helpers: `Assets/Automation/Commands/GameAutomation.cs` (take
  `AutomationContext ctx`).
- Id `<domain>.<verb>`, lower case: `level.start`, `home.open_shop`, `game.return_to_home`.
- **Ends only when the state is really reached** — wait on a completion flag with `ctx.WaitUntil(cond, timeout, what)`.
  If no flag exists, `ctx.WaitFrames(n)` and write that in `Description`. Returning right after calling the game moves
  the cost into the next step and makes every number wrong.
- Never throw: `ctx.Fail("reason")` and `yield break`. Check preconditions (manager null, wrong screen) and fail with a
  clear reason.
- Parameters only `int`, `float`, `string`, `bool` via `CommandParam.*`; read with `ctx.Arg<T>` / `ctx.ArgOr<T>`.
- `DefaultTimeout` covers the slowest realistic case (scene loads on a low-end device).

## 2. Scenarios (`Assets/PerfKit/Scenarios/<Name>Scenario.cs`)

- Follow `ScenarioTemplate.cs.txt` exactly: setup steps → `c.Warmup()` → `while (c.ShouldContinue) { steps…; c.EndOfLoop(); }`.
- Every measured action is a `c.Step("name", c.Run("command.id", ("arg", value)))`. Step names are stable snake_case:
  they become the rows of `steps.json` and the budget's `steps` keys.
- `EndOfLoop()` records memory: every loop must end in the **same game state** (e.g. back on Home).
- `RequiredCommands` lists every command the scenario runs (missing ones grey it out with the reason).
- `RecoveryCommand` brings the game back to the loop's start state after a failed step (`FailPolicy.SkipLoop`).
- Snapshots: `SnapshotEveryLoops = N`, or a config rule (`PerfKitConfig.snapshotRules`, e.g. kind `Event`,
  eventId `level.started`). Snapshots need a development build.

## 3. Events (`Assets/PerfKit/Events/<Name>Event.cs`)

- Empty class deriving `PerfEvent`; id from the class name, one dot per word (`LevelStartedEvent` → `level.started`,
  `HomeTabChangedEvent` → `home.tab.changed`). `Source = "GameEventListener"` in `[PerfEventInfo]`.
- **Raise game moments from the listener, never from a command.** `Assets/PerfKit/Listeners/GameEventListener.cs`
  (created by `[RuntimeInitializeOnLoadMethod]`, `DontDestroyOnLoad`, hidden) raises them whether a scenario drives the
  game or a person plays by hand, so manual sessions get the same chart markers. A command raising the same event
  would record it twice. Commands only log (`ctx.Log`); `CommandContext` has no `Raise`/`Mark` (only
  `ScenarioContext` does). If a command really must, use the facade `PerfKit.Raise<T>()` / `PerfKit.Mark()`
  (`Bravestars.Perf`).
- Listener rules:
  1. Subscribe to a hook the game already has, in `OnEnable`; unsubscribe in `OnDisable`.
  2. No hook → poll in `Update`: cheap bool/int reads every frame, anything that walks objects at `PollInterval`
     (0.25 s). Raise on the edge (state changed), not while the state holds.
  3. Do nothing unless `PK.IsMeasuring && TempData.IsDoneLoading` (`using PK = Bravestars.Perf.PerfKit;` — inside
     `namespace PerfKit.Game` the bare name `PerfKit` is the namespace).
  4. No allocation per poll (reuse lists; `GameAutomation.CollectActiveFrames(list)`), or the tool shows up in the
     GC alloc numbers it measures.
  5. Read Dreamteck singletons (`FrameManager.instance`, `MenuBarManager.instance`) only in the scene that owns
     them: when unset they search the whole scene.
  6. Never call game logic from the listener; only read state.
- Payload: put the short human text in `label` (the report shows `id · label` on chart markers), numbers in `level`.
- Current ThreadScrew sources:

  | Event id | Source |
  |---|---|
  | `level.started` / `level.finished` (`result` win/lose) / `level.failed` / `level.retried` | `CommonHook.RegisterOnStartLevel` / `OnWin` + `OnLose` / `OnFailed` / `OnRetryLevel` |
  | `level.revived` | poll `TempData.TotalRevive` (reset by `LoadLevel`) |
  | `booster.used` (`label` = BoosterType, `source` inventory/coin) | poll `GameData.GetCount(BoosterType)` decrease; `BoosterManager.IsLockByUsingBooster` rising edge with no decrease = bought with coins |
  | `popup.opened` / `popup.closed` (`label` = FrameBase type) | poll `GameAutomation.CollectActiveFrames` |
  | `shop.opened` (`label` tab/popup) | Home tab = Shop, or `ShopPopup` opened |
  | `home.tab.changed` | poll `MenuBarManager.instance.OptionMenu` |
  | `home.ready` | first `GameAutomation.IsHomeInteractive` per Home scene load |
  | `ad.shown` / `ad.closed` (`label` rewarded/interstitial/app_open, `network`) | `MaxSdkCallbacks.Rewarded/Interstitial/AppOpen.OnAdDisplayedEvent/OnAdHiddenEvent` |

  No hook exists for revive, booster use, popups and Home tab — that is why they are polled.
- `PerfKit.Raise<T>()` from game code also works without `#if` (removed by the compiler when PerfKit is off); only
  suggest it when neither a hook nor a pollable state exists, and ask the user first (game code change).

## 4. Hard rules

- Wrap **every** command file in `#if AUTOMATION_ENABLED … #endif` (Bravestars.Automation does not exist without the
  define), and every scenario/event/listener file in `#if PERFKIT_ENABLED … #endif` (PerfKit.Runtime needs both
  defines).
- Classes `public sealed`, public parameterless constructor (the generated registry creates them with `new`).
- Do not edit `Assets/Automation/Generated/*` or `Assets/PerfKit/Generated/*` — they regenerate after each
  compilation (`Tools/Automation/Regenerate Registry` for commands, `Tools/PerfKit/Regenerate Registry` for
  scenarios/events force it; builds fail if they are stale).
- Do not modify game code unless the user agrees; prefer observing state from the command.

## 5. Verify

1. PERFKIT_ENABLED on (`Tools/PerfKit/Enable PERFKIT_ENABLED`, adds AUTOMATION_ENABLED too), scripts compile, `Generated/manifest.json` lists the new
   ids and the scenario has an empty `missingCommands`.
   New listener event → run a session and `grep '"id":"<id>"' events.jsonl`: it must appear once per moment, never
   twice. To put it on the report charts, add it to `Assets/PerfKit/perfkit.report.json` (`chartEvents`, max 5
   coloured entries, `"x.*"` = prefix).
2. Play Mode → overlay → tab Automation → run the scenario for ~60 s → check `steps.json` has the steps with
   `failed: false`, and `loops` has entries.
3. On device: `perfkit launch --package <id> --scenario <id> --duration 600 --quit`, then `perfkit pull` + `perfkit analyze`.

## 6. Report back

List the files created, each command's completion condition, and **every guess** (no completion flag found, a method
chosen among several candidates, a fixed wait). The user must confirm those before trusting the numbers.
