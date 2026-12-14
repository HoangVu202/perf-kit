# PerfKit — Tổng quan hệ thống

Tài liệu tổng quan, bổ sung và điều chỉnh cho `Assets/PerfToolKit/PERFKIT_SPEC.md`. Chỗ nào hai tài liệu mâu
thuẫn thì tài liệu này được ưu tiên (các quyết định ở mục 9).

---

## 1. PerfKit là gì

Bộ công cụ đo hiệu năng **chạy ngay trong app trên thiết bị Android**, gồm 3 mảnh tách rời:

| Mảnh | Chạy ở đâu | Làm gì |
|---|---|---|
| **Package Unity** (`com.bravestars.perfkit`, khung command ở `com.bravestars.automation`) | Trong app trên thiết bị | Thu thập số đo, chạy kịch bản tự động, ghi artifact ra file |
| **CLI desktop** (`perfkit.exe`) | Máy dev / CI | Kéo file từ máy, phân tích tất định, chấm pass/fail theo budget, xuất báo cáo HTML |
| **Skill cho agent** (2 skill) | Claude Code / Codex | (a) Sinh command/scenario cho game cụ thể, (b) đọc kết quả phân tích và đề xuất tối ưu |

Ba mảnh nối với nhau qua **hai hợp đồng file**, ngoài ra không phụ thuộc gì vào nhau:

```
 Thiết bị                          Máy dev                              Agent
┌──────────────┐  artifact     ┌─────────────────┐  analysis.json   ┌──────────────┐
│ Package      │ ───────────►  │ perfkit pull    │  digest.md       │ skill        │
│ (trong game) │  (hợp đồng 1) │ perfkit analyze │ ───────────────► │ perfkit-     │
│              │               │ perfkit report  │  (hợp đồng 2)    │ analysis     │
└──────────────┘               └─────────────────┘                  └──────────────┘
                                    │ report.html → gửi team
```

Không có desktop app giao diện. CLI là đủ; nếu sau này cần GUI thì chỉ là lớp vỏ gọi CLI.

---

## 2. Hệ thống làm được gì

### 2.1. Đo thủ công
Bật overlay trên máy → bấm **Bắt đầu đo** → chơi bình thường → **Kết thúc đo**. Ra một session gồm:

- Frame time từng frame, FPS, min/median/p95/p99/max.
- Phát hiện hitch theo median động (đúng cho cả game 30fps và 60fps), kèm top 3 marker gây hitch (dev build).
- GC: số lần GC, managed heap; alloc mỗi frame, cảnh báo alloc spike và alloc drip (dev build).
- Counter render/memory: draw call, batch, SetPass, tris, verts, memory native/GFX (dev build).
- Log lỗi C# (dedupe theo stack), freeze/ANR watchdog, ảnh chụp lúc lỗi/freeze.
- Lý do app chết ở lần chạy trước (ANR, crash native, bị kill vì thiếu RAM) qua `ApplicationExitInfo`.

### 2.2. Đo tự động bằng kịch bản
Chọn kịch bản trên tab Automation (hoặc qua intent `adb`), nhập thời lượng, chạy. Kịch bản lặp các step (ví dụ
vào level → chơi → thoát), mỗi step là một segment có số đo riêng. Cuối mỗi vòng ghi mức memory ở **cùng một
trạng thái game** → dựng được đường cong rò rỉ memory theo vòng.

### 2.3. Memory snapshot có điều kiện
Chụp `.snap` theo chu kỳ, theo event (`level.started`…), theo số vòng, theo ngưỡng memory, hoặc thủ công. Mặc
định hoãn tới cuối step để không làm hỏng số đo. Mỗi file có metadata (session, scenario, step, loop, máy,
version) để mở và diff trong Memory Profiler.

### 2.4. Phân tích và báo cáo (CLI)
- Tính lại toàn bộ thống kê từ dữ liệu thô, loại các frame do tool tự gây chậm (`tool.freeze`) và frame warmup.
- So với **file budget** → **pass/fail tất định** từng metric, từng step.
- So sánh hai session (trước/sau khi sửa), cảnh báo nếu so dev build với release build hoặc khác máy.
- Xuất `report.html` (biểu đồ frame time, memory theo vòng, hitch timeline, bảng step) để gửi team.

### 2.5. Agent
- **Sinh code**: người dùng nói "tạo kịch bản vào level 3 rồi thoát, lặp 10 phút, chụp memory mỗi lần vào
  level" → agent tìm hàm của game, tìm điều kiện hoàn tất, sinh command/event/scenario, báo lại chỗ phải đoán.
- **Đề xuất tối ưu**: đọc `digest.md` + `analysis.json`, lần từ marker/step tệ nhất về code game, đề xuất sửa.
  Agent **không** quyết định pass/fail.

### 2.6. Khả dụng theo loại build

| Chức năng | Development | Release |
|---|---|---|
| Frame time, FPS, hitch (không quy trách nhiệm marker) | có | có |
| Quy trách nhiệm hitch theo marker | có | không |
| GC alloc mỗi frame, counter render/native | có | không |
| `GC.CollectionCount`, `GC.GetTotalMemory` | có | có |
| Memory snapshot, profiler `.raw` | có | không |
| ANR watchdog, log lỗi, ảnh chụp, `ApplicationExitInfo` | có | có |
| Command và scenario | có | có |

Overlay tự làm xám chức năng không khả dụng, lấy từ `CounterCatalog.IsAvailable` và `Debug.isDebugBuild`.

---

## 3. Bật/tắt bằng define `PERFKIT_ENABLED`

Không kéo prefab vào scene nữa. Toàn bộ tool sống hay chết theo một scripting define. Khung command nằm ở package
riêng `com.bravestars.automation` với define `AUTOMATION_ENABLED`; `PERFKIT_ENABLED` luôn đi kèm `AUTOMATION_ENABLED`
(menu bật PerfKit thêm cả hai, Editor tự thêm `AUTOMATION_ENABLED` nếu thiếu).

| | Không có define | Có define |
|---|---|---|
| Code runtime của tool | **Không compile** vào build | Compile |
| Khởi động | Không có gì | Tự tạo `PerfKitRoot` (DontDestroyOnLoad) lúc load scene đầu |
| `PerfKit.Mark/Raise/TakeSnapshot` trong code game | Lời gọi bị **xoá lúc compile** (`[Conditional]`), chi phí = 0 | Hoạt động |
| Command/scenario riêng của game | Không compile (bọc `#if AUTOMATION_ENABLED` / `#if PERFKIT_ENABLED`) | Compile, đăng ký qua registry |

### Cách hiện thực

Package chia thành 2 assembly, cộng assembly runtime của package Automation:

```
PerfKit.Facade   (luôn compile, rất nhỏ)
    PerfKit (static facade), PerfEvent, IPerfKitBackend
    Hàm void gắn [Conditional("PERFKIT_ENABLED")]
    Hàm có giá trị trả về (StartScenario…) → trả false khi backend null

PerfKit.Runtime  (asmdef: defineConstraints = ["PERFKIT_ENABLED", "AUTOMATION_ENABLED"], tham chiếu Bravestars.Automation)
    Toàn bộ sampler, writer, overlay, scenario, command perf.*, snapshot, diagnostics
    PerfKitBootstrap: [RuntimeInitializeOnLoadMethod(AfterSceneLoad)] tạo PerfKitRoot
    Đăng ký mình vào facade qua IPerfKitBackend

Bravestars.Automation  (package com.bravestars.automation, defineConstraints = ["AUTOMATION_ENABLED"])
    AutomationCommand, CommandContext, CommandRegistry, CommandExecutor, command chung app.* / scene.load / ads.max_debugger
```

Như vậy nguyên tắc 1 cũ ("không tự khởi động") đổi thành: **không tự khởi động khi chưa bật define**. Khi tắt
define, build ra không có một byte code nào của runtime.

### Bật define ở đâu
- `PERFKIT_ENABLED` là **cờ duy nhất** quyết định tool có trong build hay không (cần `AUTOMATION_ENABLED` đi kèm). Không
  phân biệt development build hay release build: build `.apk` nào có cờ thì có tool, không có cờ thì không.
- Unity 6 có **Build Profiles** với scripting define riêng → tạo profile `Android Perf` (xuất `.apk` +
  `PERFKIT_ENABLED` + `AUTOMATION_ENABLED`). Build bản đo = chọn profile đó, không đụng Player Settings chung.
- Menu `Tools/PerfKit/Enable PERFKIT_ENABLED` / `Disable PERFKIT_ENABLED` để bật/tắt define cho Editor khi viết
  command/scenario. Enable thêm cả `AUTOMATION_ENABLED`; Disable chỉ gỡ `PERFKIT_ENABLED` (gỡ `AUTOMATION_ENABLED`
  bằng `Tools/Automation/Disable AUTOMATION_ENABLED`).
- Loại build (development/release) chỉ ảnh hưởng **số liệu nào đo được** (bảng 2.6), không ảnh hưởng việc bật
  tool. Loại build vẫn được ghi vào `meta.json` để CLI cảnh báo khi so nhầm.

### Build `.aab` luôn tắt
`.aab` là bản lên store, tool **không bao giờ** được có mặt. `IPreprocessBuildWithReport` của package:
- Build Android với `EditorUserBuildSettings.buildAppBundle == true` mà đang có `PERFKIT_ENABLED` → **fail build**
  kèm thông báo "Tắt PERFKIT_ENABLED trước khi build .aab". Không có ngoại lệ, không có cờ config nào bỏ qua được.
- Fail build thay vì tự gỡ define giữa chừng, vì đổi define trong lúc build không đảm bảo script được compile
  lại kịp — fail là cách duy nhất chắc chắn `.aab` không chứa tool.
- Package Automation có build guard riêng: `.aab` khi còn `AUTOMATION_ENABLED` hoặc có `Bravestars.Automation.dll`
  → fail build.
- Kiểm tra registry đã sinh có khớp code hiện tại (xem mục 4.3).

---

## 4. Phân tách core và phần riêng của game

### 4.1. Core (trong package, dùng chung mọi project)

| Nhóm | Nội dung |
|---|---|
| Đo đạc | CounterCatalog, FrameSampler, HitchDetector, SegmentScope, Stats |
| Ghi file | PerfWriter, ArtifactPaths, ManifestWriter |
| Diagnostics | AnrWatchdog, ErrorWatcher, ExitInfoReader, ScreenshotService, SnapshotService |
| Khung tự động | `IPerfScenario`/`PerfScenario`, ScenarioRunner, PerfRegistry (scenario + event; command lấy từ `CommandRegistry` của Automation) |
| Khung command (package `com.bravestars.automation`) | `IAutomationCommand`/`AutomationCommand`, `CommandContext`, `AutomationContext` (base của `CommandContext` và `ScenarioContext`), `CommandParam`, `CommandRegistry`, `CommandExecutor` |
| Command chung | Automation: `app.wait`, `app.wait_frames`, `app.gc_collect`, `app.unload_unused`, `app.set_fps_cap`, `app.set_quality`, `scene.load`, `ads.max_debugger`. PerfKit: `perf.snapshot`, `perf.profile`, `perf.screenshot`, `perf.mark` |
| Event dựng sẵn | `scenario.*`, `step.*`, `loop.ended`, `scene.loaded`, `hitch.detected`, `memory.threshold`, `error.logged`, `app.paused/resumed` |
| UI | Overlay IMGUI: tab Chung, tab Automation (cho phép thêm tab sau) |
| Editor | Menu, RegistryCodeGen (scenario/event; codegen command nằm ở Automation), build check, template, skill mẫu trong `Samples~` |

Core **không biết gì về game**: không tham chiếu `Assembly-CSharp`, không có tên class/scene của game nào.

### 4.2. Phần riêng của game (agent sinh, nằm ngoài package)

```
Assets/Automation/                KHÔNG có .asmdef → compile vào Assembly-CSharp, gọi thẳng được code game
  Commands/    LevelStartCommand.cs, HomeOpenShopCommand.cs, GameAutomation.cs (helper) …
  Generated/   AutomationGeneratedRegistry.cs   (tự sinh, không sửa tay)
Assets/PerfKit/                   KHÔNG có .asmdef
  Events/      LevelStartedEvent.cs …
  Listeners/   GameEventListener.cs             (bắn event của game)
  Scenarios/   LevelSoakScenario.cs …
  Generated/   PerfKitGeneratedRegistry.cs, manifest.json   (tự sinh, không sửa tay)
  Resources/PerfKitConfig.asset  (nạp bằng Resources.Load vì không còn prefab trong scene)
  perfkit.budget.json
```

- Lý do không có asmdef: code game của project này nằm trong `Assembly-CSharp`, mà asmdef không tham chiếu
  được `Assembly-CSharp`.
- Mọi file trong `Assets/Automation/` (namespace `Automation.Game`) bọc toàn file trong `#if AUTOMATION_ENABLED … #endif`;
  mọi file trong `Assets/PerfKit/` (namespace `PerfKit.Game`) bọc trong `#if PERFKIT_ENABLED … #endif` (kể cả
  template), vì khi tắt define thì `Bravestars.Automation` / `PerfKit.Runtime` không tồn tại.
- Event của game do `Assets/PerfKit/Listeners/GameEventListener.cs` bắn, command không tự bắn event (`CommandContext`
  không có `Raise`/`Mark`). Code game có thể gọi `PerfKit.Raise<LevelStartedEvent>()` ở bất kỳ đâu, không cần `#if`,
  vì lời gọi tự bị xoá khi tắt define. **Đây là tuỳ chọn** — nguyên tắc vẫn là ưu tiên không sửa code game.

### 4.3. Registry

- **Editor/Play Mode**: quét reflection, thêm file là dùng được ngay.
- **Sinh file**: hai registry được sinh **sau mỗi lần compile trong Editor**, không sinh trong lúc build vì script
  sinh ra giữa build thường không được compile kịp:
  - `Assets/Automation/Generated/AutomationGeneratedRegistry.cs` — command (menu `Tools/Automation/Regenerate Registry`).
  - `Assets/PerfKit/Generated/PerfKitGeneratedRegistry.cs` — scenario và event (menu `Tools/PerfKit/Regenerate Registry`).
    `manifest.json` cạnh nó vẫn liệt kê đủ command + scenario + event (thêm trường `commandRegistrySource`).
- **Lúc build**: preprocess chỉ kiểm tra file sinh còn khớp; lệch thì fail build kèm hướng dẫn.
- Class registry gắn `[UnityEngine.Scripting.Preserve]`. `Bravestars.Automation` tìm
  `Automation.Generated.AutomationGeneratedRegistry`, `PerfKit.Runtime` tìm
  `PerfKit.Generated.PerfKitGeneratedRegistry` (trong `Assembly-CSharp`). Các command/scenario được registry `new`
  trực tiếp nên linker giữ lại, không cần `[Preserve]` riêng. Assembly tự đăng ký command trong code (như
  `PerfKit.Runtime` với `perf.*`) gắn `[assembly: SelfRegisteredCommands]` để reflection và codegen bỏ qua.

---

## 5. Tái sử dụng trên nhiều project

| Thành phần | Dùng chung | Riêng từng project |
|---|---|---|
| Package Unity (`com.bravestars.perfkit` + `com.bravestars.automation`) | ✔ copy thư mục hoặc git URL `?path=` | |
| CLI `perfkit.exe` | ✔ một bản cho mọi game | |
| Skill `perfkit-authoring`, `perfkit-analysis` | ✔ copy từ `Samples~/Skill` | Có thể bổ sung ghi chú riêng của game |
| Command/event/scenario | Command chung trong Automation và PerfKit | ✔ command ở `Assets/Automation/`, event/scenario ở `Assets/PerfKit/` |
| Config (`PerfKitConfig.asset`) | Có preset QA/Dev/CI | ✔ marker theo dõi, ngưỡng, rule snapshot |
| Budget (`perfkit.budget.json`) | Schema chung | ✔ ngưỡng theo game, theo hạng máy |
| Artifact | Cấu trúc cố định | Tự tách theo `<gameId>/<version>/<session>` |

Điều kiện để một project mới dùng được:
- Unity 2022.2 trở lên (đã có nhánh dự phòng cho bản cũ hơn nhưng không ưu tiên kiểm thử).
- Android (iOS chưa nằm trong phạm vi; phần lớn core vẫn chạy được, trừ `ExitInfoReader` và export share sheet).
- Project có hay không có asmdef riêng đều được: nếu game có asmdef thì `Assets/Automation/` và `Assets/PerfKit/` nên
  có asmdef tham chiếu nó; nếu game nằm trong `Assembly-CSharp` (như ThreadScrew) thì không đặt asmdef.

### Vị trí mã nguồn

Package và CLI nằm **cùng chỗ**, trong project yarnAnd (không tách package ra repo riêng):

```
Assets/PerfToolKit/
  com.bravestars.automation/          package khung command (PerfKit phụ thuộc; package khác cũng dùng được)
  com.bravestars.perfkit/             package (project khác copy thư mục này, hoặc tham chiếu bằng git URL ?path=)
  Cli~/                               CLI perfkit.exe (.NET 10); "~" để Unity không import
    samples/sessions/                 session mẫu để test CLI không cần thiết bị
```

Lợi ích của việc để chung:
- Đổi hợp đồng artifact thì package và CLI sửa trong **cùng một commit**, không bao giờ lệch nhau
  (`Runtime/Facade/Shared/` compile chung nguồn cho cả hai).
- CLI đọc `meta.json` và cảnh báo nếu session được ghi bởi package mới hơn CLI.
- Test CLI dùng `samples/sessions/` sinh ra từ chính code ghi của package, chạy được mà không cần máy Android.

Versioning: hợp đồng artifact và hợp đồng phân tích có trường `schemaVersion`. CLI đọc được mọi phiên bản cũ hơn;
package đổi schema → tăng major version.

---

## 6. Cách setup

### 6.1. Lần đầu cho một project

1. Thêm cả hai package vào `Packages/manifest.json`:
   ```json
   "com.bravestars.automation": "https://<git-host>/perfkit.git?path=/Packages/com.bravestars.automation#v1.0.0",
   "com.bravestars.perfkit": "https://<git-host>/perfkit.git?path=/Packages/com.bravestars.perfkit#v1.0.0"
   ```
2. `Tools/PerfKit/Setup Project` — chạy luôn `Tools/Automation/Setup Project` (tạo `Assets/Automation/Commands`,
   `Assets/Automation/Generated/AutomationGeneratedRegistry.cs`), tạo `Assets/PerfKit/` (các thư mục con,
   `PerfKitConfig.asset`, `perfkit.budget.json` mẫu), copy 2 skill (kèm template của cả hai package) vào
   `.claude/skills/`, tạo Build Profile `Android Perf`.
3. `Tools/PerfKit/Enable PERFKIT_ENABLED` để bật define (kèm `AUTOMATION_ENABLED`) khi viết command/scenario.
4. Nhờ agent sinh command/scenario đầu tiên (skill `perfkit-authoring`).
5. Chạy thử trong Play Mode → overlay hiện, chạy kịch bản, xem artifact trong `persistentDataPath`.

### 6.2. Mỗi lần đo

```bash
# 1. Build với profile "Android Perf" và cài lên máy
# 2. Chạy kịch bản (hoặc bấm trên overlay)
adb shell am start -n <pkg>/<activity> -e perfkit.scenario level_soak -e perfkit.duration 600
# 3. Kéo file, phân tích, xuất báo cáo
perfkit pull    --package <pkg> --out ./perf-data
perfkit analyze ./perf-data/<gameId>/<version>/<session> --budget Assets/PerfKit/perfkit.budget.json
perfkit report  ./perf-data/<gameId>/<version>/<session> --compare <session-trước>
# 4. Nhờ agent đọc digest.md và đề xuất (skill perfkit-analysis)
```

`perfkit pull` dùng `adb pull` thư mục `Android/data/<pkg>/files/PerfKit/`; nếu máy chặn quyền đọc thư mục đó
thì tự chuyển sang `adb shell run-as <pkg>` (cần debuggable build). Không có máy tính thì dùng nút Export trên
overlay (zip + share sheet).

### 6.3. Gỡ khỏi build
Chỉ cần build bằng profile không có `PERFKIT_ENABLED` và `AUTOMATION_ENABLED`. Không phải xoá file hay prefab nào. Build `.aab` thì bắt buộc không có cờ nào, nếu quên thì build bị fail (mục 3).

---

## 7. Hai hợp đồng file

### 7.1. Hợp đồng 1 — artifact (package → CLI)
Giữ nguyên mục 12 của spec: `meta.json`, `manifest.json`, `frames.csv`, `events.jsonl`, `errors.jsonl`,
`steps.json`, `summary.json`, `snapshots/`, `screenshots/`, `profiler/`. Bổ sung `schemaVersion` vào `meta.json`.
Cờ `analyzed` do CLI ghi vào **bản copy trên máy dev**, không ghi ngược lên thiết bị.

### 7.2. Hợp đồng 2 — kết quả phân tích (CLI → agent/người)
CLI ghi thêm vào thư mục session:

| File | Ai đọc | Nội dung |
|---|---|---|
| `analysis.json` | Agent, CI | Pass/fail từng budget, thống kê theo step, top hitch kèm marker, xu hướng memory theo vòng, lỗi đã dedupe |
| `digest.md` | Agent, người | Bản tóm tắt ngắn (mục tiêu < 200 dòng): kết luận, 5 vấn đề nặng nhất, số liệu chính, đường dẫn tới dữ liệu chi tiết |
| `report.html` | Người | Báo cáo trực quan, tự chứa, gửi được |

Agent đọc `digest.md` trước, `analysis.json` khi cần chi tiết, **không đọc `frames.csv` thô** (10 phút ở 60fps
≈ 36.000 dòng).

### 7.3. File budget (chưa có trong spec cũ)

```json
{
  "schemaVersion": 1,
  "deviceTiers": { "low": ["SM-A0*", "Redmi 9*"], "mid": ["*"] },
  "global": {
    "p95FrameMs":        { "low": 40, "mid": 25 },
    "hitchesPerMinute":  { "low": 6,  "mid": 3 },
    "memoryGrowthMBPer10Loops": 10
  },
  "steps": {
    "level_soak/play": { "p95FrameMs": { "low": 33, "mid": 20 } }
  }
}
```

---

## 8. Lộ trình

| Giai đoạn | Nội dung | Nghiệm thu chính | Trạng thái (2026-10-15) |
|---|---|---|---|
| 1. Nền móng | 2 assembly Facade/Runtime, define + bootstrap, build check, config, CounterCatalog, FrameSampler, hitch, PerfWriter, tab Chung | Build có define → đo 60s ra đủ artifact. Build không define → không có file, không có log, `PerfKit.Mark` trong code game không gây lỗi. Build `.aab` khi đang có cờ → build fail | Xong, đã compile + chạy Play mode trong Editor; chưa build máy thật |
| 2. Tự động | Registry + codegen, command/scenario core, ScenarioRunner, tab Automation, event bus, skill `perfkit-authoring`, template | Scenario dùng 3 command core chạy 2 phút ra `steps.json`. Xoá command bắt buộc → scenario xám đúng lý do. Build IL2CPP vẫn thấy scenario | Code xong (+ launch arg, remote TCP); chưa chạy scenario thật, chưa build IL2CPP |
| 3. CLI | `pull`, `analyze`, `report`, budget, so sánh session, skill `perfkit-analysis` | Từ một session thật → ra `analysis.json`, `digest.md`, `report.html`; vượt budget thì exit code ≠ 0 | Xong + `launch`, `remote`; 53 test |
| 4. Snapshot và diagnostics | SnapshotService, AnrWatchdog, ErrorWatcher, ExitInfoReader, ScreenshotService | Theo nghiệm thu giai đoạn 3 của spec cũ | Code xong; JNI/snapshot/ring buffer chưa thử trên máy |
| 5. Phần còn lại | Profiler `.raw` tự arm sau hitch, điều khiển qua `adb forward`, tab phụ | — | Profiler sau hitch, remote, tab Memory/Log đã có |

CLI được đưa lên trước snapshot/diagnostics để vòng đo → phân tích → đề xuất chạy được sớm.

---

## 9. Các quyết định so với spec cũ

| # | Spec cũ | Quyết định mới |
|---|---|---|
| 1 | Kéo `PerfKitRoot` vào scene mới chạy | Bật/tắt bằng define `PERFKIT_ENABLED`; có define thì tự khởi động |
| 2 | Facade luôn compile, no-op khi vắng tool | Tách `PerfKit.Facade` (luôn có, `[Conditional]`) và `PerfKit.Runtime` (`defineConstraints`) |
| 3 | `Assets/PerfKit/` có asmdef riêng | Không có asmdef khi game nằm trong `Assembly-CSharp` |
| 4 | Không cần `[Preserve]` | Gắn `[Preserve]` lên class registry |
| 5 | Sinh registry trong `IPreprocessBuildWithReport` | Sinh sau compile trong Editor; preprocess chỉ kiểm tra |
| 6 | Command trong package + agent sinh | Core chỉ chứa command chung; command gọi code game do agent sinh ở `Assets/Automation/Commands/` |
| 7 | Công cụ desktop là dự án riêng chưa định nghĩa | CLI `pull/analyze/report`, không có GUI; agent đọc kết quả qua skill riêng |
| 8 | Có nhắc budget nhưng chưa định nghĩa | `perfkit.budget.json` + hợp đồng phân tích (mục 7) |
| 9 | (Bản đề xuất trước) chặn build không phải development, có cờ `allowInNonDevelopmentBuild` | Chỉ một cờ `PERFKIT_ENABLED`, không phân biệt dev/release; build `.aab` luôn bị chặn |
| 10 | Công cụ desktop là dự án riêng | CLI nằm chung chỗ với package (`Assets/PerfToolKit/Cli~/`), không tách package ra repo riêng |
| 11 | — | CLI viết bằng **.NET 10**; file hợp đồng (`Runtime/Facade/Shared/`) compile chung nguồn cho package và CLI. Giai đoạn đầu package + CLI nằm trong `Assets/PerfToolKit/` của yarnAnd (`com.bravestars.perfkit/` và `Cli~/`) |
| 12 | Config gắn trên PerfKitRoot | `PerfKitConfig` nằm trong assembly Facade (luôn compile) để asset không bị missing script khi tắt cờ; asset nằm trong Resources nên vẫn đi vào build `.aab` (chỉ là dữ liệu, không có code) |
| 13 | Khung command nằm trong PerfKit | Tách ra package `com.bravestars.automation` (define `AUTOMATION_ENABLED`) để package khác dùng lại command; PerfKit giữ scenario, event, listener, budget, config và command `perf.*` |

## 10. Còn cần chốt

- Danh sách máy chuẩn và cách chia hạng máy trong budget.
