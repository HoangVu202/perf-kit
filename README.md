# PerfKit — đo hiệu năng game Unity trên Android

PerfKit gồm 2 phần:

- **Package Unity** (`com.bravestars.perfkit` + `com.bravestars.automation`): cài vào game, đo frame time, hitch, GC,
  memory, lỗi, ANR... ngay trên máy và ghi ra session.
- **Công cụ trên máy tính** (trong `Cli~/`): lấy session từ điện thoại về, phân tích, tạo report HTML, so sánh, xem
  memory snapshot. Có 3 bản dùng chung lõi: **PerfKit Web** (khuyên dùng), PerfKit Desktop và CLI `perfkit`.

Thiết kế chi tiết: `PERFKIT_OVERVIEW.md` (ưu tiên) và `PERFKIT_SPEC.md`. Phiên bản hiện tại: **0.1.0**.

- [1. Cài vào project Unity](#1-cài-vào-project-unity)
- [2. Dùng PerfKit Web](#2-dùng-perfkit-web)
- [3. Tham chiếu](#3-tham-chiếu) — bật/tắt, command/scenario, profile, chẩn đoán, CLI

---

## 1. Cài vào project Unity

### Yêu cầu

- Unity **2022.3** trở lên (đã kiểm tra trên **6000.0.66f2**), build Android.
- Phải cài **cả 2 package**: `com.bravestars.perfkit` dùng `com.bravestars.automation` (chưa khai báo dependency
  trong `package.json` vì UPM không cho package khai báo dependency dạng Git URL).

### Cài qua Package Manager (Git URL)

Trong Unity: **Window → Package Manager → `+` → Add package from git URL…**, thêm lần lượt (Automation trước):

```
https://github.com/HoangVu202/perf-kit.git?path=com.bravestars.automation
https://github.com/HoangVu202/perf-kit.git?path=com.bravestars.perfkit
```

Hoặc sửa thẳng `Packages/manifest.json` của game:

```json
{
  "dependencies": {
    "com.bravestars.automation": "https://github.com/HoangVu202/perf-kit.git?path=com.bravestars.automation",
    "com.bravestars.perfkit": "https://github.com/HoangVu202/perf-kit.git?path=com.bravestars.perfkit"
  }
}
```

- Ghim phiên bản: thêm `#<tag hoặc commit>` vào cuối URL, ví dụ `...?path=com.bravestars.perfkit#v0.1.0`. Không ghim
  thì Unity khoá theo commit lúc cài (ghi trong `Packages/packages-lock.json`); muốn lấy bản mới thì bấm **Update**
  trong Package Manager hoặc xoá mục tương ứng trong `packages-lock.json`.
- Repo private: máy cần đăng nhập được Git với GitHub (Git Credential Manager hoặc SSH). Với SSH dùng URL
  `git@github.com:HoangVu202/perf-kit.git?path=...`.
- Package cài theo cách này là chỉ đọc; mọi file của game (command, scenario, config) được tạo trong `Assets/`.

### Setup lần đầu trong project

1. Bật cờ: **Tools → PerfKit → Enable PERFKIT_ENABLED** (tự thêm cả `PERFKIT_ENABLED` và `AUTOMATION_ENABLED`), đợi
   compile. Nên chỉ bật trong Build Profile dùng để đo, không bật ở profile release.
2. **Tools → PerfKit → Setup Project** — chạy luôn `Tools/Automation/Setup Project` (tạo `Assets/Automation/Commands`
   và registry rỗng `Assets/Automation/Generated/AutomationGeneratedRegistry.cs`), tạo `Assets/PerfKit/` (Scenarios,
   Events, Generated, Resources), registry rỗng, `perfkit.budget.json`, `PerfKitConfig.asset`, và copy 2 skill
   `perfkit-analysis`, `perfkit-authoring` (kèm template của cả hai package) vào `.claude/skills/`. Chạy lại an toàn:
   không ghi đè file đã có. `Tools/PerfKit/Update Agent Skills` chỉ cập nhật skill.
3. Chỉnh ngưỡng trong `Assets/PerfKit/perfkit.budget.json`; chọn profile (QA / Dev / CI) trong
   `Assets/PerfKit/Resources/PerfKitConfig.asset` (xem [Profile](#profile-trong-perfkitconfig)).
4. Build `.apk` (development build để có đủ counter, marker, snapshot, profiler; release build vẫn đo được frame
   time/hitch/GC count/lỗi/freeze). Build `.aab` **luôn bị chặn** khi còn cờ — không lo lọt lên store.
5. Trên máy: nút **PK** góc trái trên (hoặc chạm 3 ngón) → **Bắt đầu đo** → chơi → **Kết thúc đo** → **Chia sẻ**.
   Artifact ở `Android/data/<package>/files/PerfKit/<gameId>/<version>/<session>/`. Lấy về máy tính bằng
   [PerfKit Web](#2-dùng-perfkit-web) (trang **Thiết bị → Pull**).

Gọi từ code game (không cần `#if`, tuỳ chọn; khi tắt cờ các lời gọi này bị xoá lúc compile):

```csharp
using Bravestars.Perf;

PerfKit.Mark("boss_spawn");
PerfKit.Raise<LevelStartedEvent>(("level", 12));   // class LevelStartedEvent : PerfEvent {}  → id "level.started"
PerfKit.StartMeasuring("level_12"); PerfKit.StopMeasuring();
```

### Gỡ khỏi project

1. **Tools → PerfKit → Disable PERFKIT_ENABLED** và **Tools → Automation → Disable AUTOMATION_ENABLED**.
2. Xoá 2 package (Package Manager → Remove, hoặc xoá 2 dòng trong `Packages/manifest.json`).
3. Xoá `Assets/PerfKit/`, `Assets/Automation/` nếu không dùng nữa. Lời gọi `PerfKit.*` trong code game phải xoá hoặc
   giữ lại package (chỉ phần Facade, không bật cờ) để vẫn compile.

---

## 2. Dùng PerfKit Web

Giao diện web chạy trên **localhost**, mở bằng trình duyệt: xem thiết bị adb, pull session, tạo report, so sánh 2
session, xem memory snapshot, cài đặt, panel Claude. Một file chạy duy nhất, không cần cài .NET, Node hay internet.

### Lấy bản chạy

- Tải file zip `perfkit-web-<version>-<rid>.zip` (`win-x64`, `osx-arm64`, `osx-x64`) và giải nén. Giữ thư mục
  `SnapshotReader~` cạnh file chạy (dùng để xuất memory snapshot).
- Hoặc tự build (cần .NET SDK 10), từ thư mục `Cli~`:

  ```powershell
  ./tools/publish-web.ps1 -Version 1.0.0
  ```

  macOS/Linux: `./tools/publish-web.sh`. Kết quả ở `Cli~/dist/<rid>/perfkit-web(.exe)` và zip ở `Cli~/dist/`. Script
  **xoá cả `Cli~/dist/`** trước khi build (kể cả bản Desktop).
- Chạy nhanh từ mã nguồn khi phát triển: `dotnet run --project Cli~/src/PerfKit.Web`.

Lần đầu trên macOS: `chmod +x perfkit-web`, rồi `xattr -d com.apple.quarantine perfkit-web` (hoặc chuột phải →
**Open**), sau đó chạy `./perfkit-web` trong Terminal.

### Yêu cầu trên máy tính

- `adb` (tự dò trong PATH, `ANDROID_HOME`, SDK của Unity Hub; hoặc chỉ đường dẫn trong Cài đặt).
- Unity **6000.0.66f2** nếu muốn xuất memory snapshot (`.snap`).
- Claude Code nếu dùng panel Claude.

### Chạy

```powershell
perfkit-web.exe
```

Tuỳ chọn: `--port <số>` (mặc định **7720**, bận thì tự lấy cổng kế tiếp), `--no-browser` (chỉ in link),
`--perf-data <thư mục>` (thư mục dữ liệu chỉ cho lần chạy này).

Console in link dạng `http://localhost:7720/?t=<token>` và tự mở trình duyệt. Đóng tab không tắt server — mở lại link
là thấy đúng trạng thái. Tắt bằng **Ctrl+C** trong console. Token đổi mỗi lần chạy, nên sau khi chạy lại phải mở link
mới.

### Lần đầu: trang Cài đặt

| Mục | Ghi chú |
|---|---|
| Thư mục perf-data | Nơi lưu mọi session đã pull, report, snapshot |
| Đường dẫn adb / Unity / claude | Để trống = tự dò. Bấm **Kiểm tra** để xác nhận |
| Dự án SnapshotReader | Để trống = dùng bản `SnapshotReader~` đi kèm |
| Tự động xuất snapshot memory | Sau khi pull, tự chuyển `.snap` sang dữ liệu đọc được |
| Repo của game | Khai báo `gameId` → đường dẫn repo, để panel Claude đọc code game khi phân tích |

Bấm **Lưu**. Các nút **Duyệt… / Chọn thư mục…** mở hộp chọn file của hệ điều hành trên chính máy đang chạy.

### Quy trình hằng ngày

1. **Thiết bị** — cắm USB (bật USB debugging). Máy hiện trong danh sách cùng các session chưa pull. Bấm
   **Pull tất cả mới** hoặc chọn rồi **Pull đã chọn**; xong có thể **Xoá trên máy** cho đỡ đầy bộ nhớ. Muốn đo pin /
   công suất thì bấm **Chuyển sang WiFi** rồi rút cáp (dữ liệu điện năng chỉ có khi máy chạy bằng pin).
2. **Sessions** — danh sách session trong perf-data (hoặc **Chọn thư mục…** để mở thư mục khác). Chọn 1 session →
   xem kết quả kiểm tra, bấm **Tạo report** rồi **Mở report** (file `report.html` trong thư mục session). Chọn đúng
   2 session → so sánh.
3. **So sánh** — chọn session trước / sau, xem chênh lệch, **Mở report** so sánh.
4. **Memory** — chọn session có `.snap` (hoặc file `meta.json` / `.snap`), xem object native, persistent / DDOL,
   asset trùng, leak giữa 2 snapshot. Nếu snapshot chưa được xuất, trang sẽ hỏi **Export snapshot trước**.
5. **Panel Claude** — hỏi Claude phân tích session đang chọn (dùng skill `perfkit-analysis` đã copy khi Setup).

### Bảo mật

Server chỉ nghe `127.0.0.1` / `::1`, máy khác không truy cập được. Request không có cookie token bị từ chối (401),
header `Host` phải là localhost đúng cổng. Chi tiết: `Cli~/src/PerfKit.Web/README.md`.

---

## 3. Tham chiếu

```
<repo>/
  com.bravestars.automation/       package khung command dùng chung (PerfKit và package khác), xem README trong đó
    Runtime/                       Bravestars.Automation — chỉ compile khi có AUTOMATION_ENABLED: command, registry, executor, command chung
    Editor/                        Bravestars.Automation.Editor — menu Tools/Automation, chặn build .aab
    Editor/CodeGen/                Bravestars.Automation.Editor.CodeGen — codegen registry command (chỉ khi có cờ)
    Tests/Editor/                  test EditMode (cần AUTOMATION_ENABLED)
    Samples~/Templates/            template command cho agent
  com.bravestars.perfkit/          package
    Runtime/Facade/                PerfKit.Facade   — luôn compile: PerfKit, PerfEvent, PerfKitConfig
      Shared/                      hợp đồng artifact, dùng chung nguồn với CLI (không dùng UnityEngine)
    Runtime/                       PerfKit.Runtime  — chỉ compile khi có PERFKIT_ENABLED + AUTOMATION_ENABLED
    Editor/                        PerfKit.Editor   — menu, chặn build .aab
    Editor/Automation/             PerfKit.Editor.Automation — codegen registry scenario/event (chỉ khi có cờ)
    Tests/Editor/                  test EditMode (cần PERFKIT_ENABLED)
    Samples~/Budget/               perfkit.budget.json mẫu
    Samples~/Templates/            template scenario/event cho agent
    Samples~/Skill/                skill perfkit-analysis + perfkit-authoring cho agent
  Cli~/                            .NET 10 (Unity bỏ qua thư mục có "~")
    src/PerfKit.Core/              lõi dùng chung: adb, phân tích, report, so sánh, snapshot
    src/PerfKit.Web/               perfkit-web — giao diện web localhost
    src/PerfKit.Desktop/           PerfKit Desktop (Avalonia)
    src/PerfKit.Cli/               perfkit.exe
    tests/                         xUnit
    tools/                         script publish Web/Desktop
    samples/sessions/              session mẫu để thử không cần máy
  SnapshotReader~/                 dự án Unity nhỏ dùng để xuất memory snapshot
```

## Bật/tắt

| | |
|---|---|
| Bật | `Tools/PerfKit/Enable PERFKIT_ENABLED` (thêm cả `PERFKIT_ENABLED` và `AUTOMATION_ENABLED`), hoặc thêm cả hai vào scripting defines của Build Profile đo hiệu năng. Chỉ có `PERFKIT_ENABLED` thì Editor tự thêm `AUTOMATION_ENABLED` |
| Tắt | `Tools/PerfKit/Disable PERFKIT_ENABLED` / bỏ khỏi Build Profile. Chỉ gỡ `PERFKIT_ENABLED`; `AUTOMATION_ENABLED` gỡ bằng `Tools/Automation/Disable AUTOMATION_ENABLED` |
| Không có cờ | `PerfKit.Runtime` không compile; lời gọi `PerfKit.Mark/Raise/...` trong code game bị xoá lúc compile |
| Có cờ | Tự tạo `[PerfKit]` (DontDestroyOnLoad) sau khi load scene đầu, không cần prefab |
| Build `.aab` | **Luôn bị chặn** khi còn cờ: kiểm tra define trước build, và kiểm tra `PerfKit.Runtime.dll` sau khi compile script. Package Automation chặn tương tự với `AUTOMATION_ENABLED` / `Bravestars.Automation.dll` |

## Command, scenario, event của game

Command nằm ở `Assets/Automation/Commands/` (package Automation, bọc `#if AUTOMATION_ENABLED`, namespace
`Automation.Game`); scenario, event, listener nằm ở `Assets/PerfKit/` (bọc `#if PERFKIT_ENABLED`, namespace
`PerfKit.Game`). Cả hai không có asmdef, compile vào `Assembly-CSharp`, do agent sinh theo skill `perfkit-authoring`.

Event của game (`level.*`, `popup.*`, `shop.opened`, `booster.used`, `ad.*`, `home.*`) do
`Assets/PerfKit/Listeners/GameEventListener.cs` bắn: nghe hook có sẵn của game (`CommonHook`, callback MAX) hoặc đọc
trạng thái định kỳ. Vì vậy chơi tay hay chạy scenario đều có cùng event; command không tự bắn event.

```csharp
// Assets/Automation/Commands/OpenLevelCommand.cs — #if AUTOMATION_ENABLED, using Bravestars.Automation;
public sealed class OpenLevelCommand : AutomationCommand      // id "level.open"
{
    public override string Id => "level.open";
    public override CommandParam[] Parameters => new[] { CommandParam.Int("level", "Level") };
    public override IEnumerator Execute(CommandContext ctx) { /* ... */ yield return ctx.WaitUntil(() => ..., 10, "level loaded"); }
}

// Assets/PerfKit/Scenarios/LevelSoakScenario.cs — #if PERFKIT_ENABLED, using Bravestars.Perf;
public sealed class LevelSoakScenario : PerfScenario          // lặp: open → play → back home, đo memory cuối mỗi vòng
{
    public override string Id => "level_soak";
    public override IEnumerator Run(ScenarioContext ctx)
    {
        yield return ctx.Step("home", ctx.Run("scene.load", ("scene", "Home")));
        yield return ctx.Warmup();
        while (ctx.ShouldContinue)
        {
            yield return ctx.Step("open_level", ctx.Run("level.open", ("level", 5)));
            yield return ctx.Step("play", ctx.Run("level.autoplay"));
            yield return ctx.EndOfLoop();
        }
    }
}
```

- Registry: Editor tìm bằng reflection; player dùng 2 file sinh (`[Preserve]`, tự sinh lại sau mỗi lần compile, build
  bị chặn nếu file cũ): command ở `Assets/Automation/Generated/AutomationGeneratedRegistry.cs` (menu
  `Tools/Automation/Regenerate Registry`), scenario/event ở `Assets/PerfKit/Generated/PerfKitGeneratedRegistry.cs`
  (menu `Tools/PerfKit/Regenerate Registry`). `Assets/PerfKit/Generated/manifest.json` vẫn liệt kê đủ command,
  scenario, event.
- Command có sẵn: của Automation `app.wait`, `app.wait_frames`, `app.gc_collect`, `app.unload_unused`,
  `app.set_fps_cap`, `app.set_quality`, `scene.load`, `ads.max_debugger`; của PerfKit `perf.snapshot`, `perf.profile`,
  `perf.screenshot`, `perf.mark`.
- Step lỗi: theo `FailPolicy` (Abort / SkipLoop / Continue, tuỳ chọn command khôi phục); lỗi trước warmup hoặc
  quá `MaxConsecutiveFailedLoops` vòng lỗi liên tiếp thì dừng kịch bản.

## Profile trong `PerfKitConfig`

Đổi profile trong Inspector sẽ đặt lại các công tắc module theo preset. Ngưỡng, giới hạn và rule snapshot giữ nguyên.
Sau đó vẫn sửa tay từng ô được.

| | QA | Dev | CI |
|---|---|---|---|
| Dùng khi | Tester cầm máy, bấm nút PK | Đang tìm nguyên nhân | Máy tính điều khiển (`launch`/`remote`) |
| Overlay mở lúc vào game | tắt | bật | tắt |
| Nút PK, chạm 3 ngón | có | có | **không** |
| Memory snapshot tự động | tắt | bật | bật |
| Profiler sau hitch | tắt | bật | tắt |
| Remote control | bật | bật | bật |
| Hitch, GC, counter, ANR, lỗi, ảnh chụp | bật | bật | bật |

Profile CI ẩn hẳn nút PK, nên trên máy chỉ mở được overlay bằng `perfkit remote overlay show` hoặc
`perfkit launch --overlay true`.

### Công tắc chỉnh trên máy được giữ lại

Đổi công tắc nào ở tab Chung (kể cả "Tự bắt đầu đo khi mở app" và Remote control) là lưu ngay vào
`<persistentDataPath>/PerfKit/settings.json`, và lần mở app sau sẽ dùng lại. Thứ tự ưu tiên khi mở app: launch
argument (`perfkit launch ...`) > `settings.json` > asset `PerfKitConfig`. File chỉ chứa công tắc bật/tắt; ngưỡng,
giới hạn và rule snapshot luôn lấy từ asset. Nút "Về mặc định của config" xoá file và trả công tắc về giá trị trong
asset; nếu đã đổi profile hoặc asset mà máy vẫn chạy công tắc cũ, bấm nút này. Runtime chạy trên bản sao của config, nên
bật/tắt trong Play mode không sửa vào asset. Gỡ app sẽ xoá luôn file này.

## Chẩn đoán (bật/tắt trong `PerfKitConfig` hoặc tab Chung của overlay)

| Module | Ghi ra |
|---|---|
| Memory snapshot theo luật (mỗi N vòng, step, event, ngưỡng memory) | `snapshots/*.snap` (+ ảnh) |
| ANR watchdog (thread nền, main thread kẹt ≥ 3 s) | `watchdog.jsonl`, ảnh ring buffer lúc kẹt `screenshots/freeze_*.jpg` |
| ErrorWatcher (gộp theo hash stack) | `errors.jsonl` |
| ApplicationExitInfo (Android 11+): lần chạy trước chết vì gì, trace ANR | `meta.previousExit`, `exit.json`, `anr_trace.txt` |
| Screenshot khi lỗi / theo lệnh | `screenshots/*.jpg` (thu nhỏ còn cạnh dài `screenshotMaxSize` = 720 px, giữ tỉ lệ, JPG chất lượng `screenshotJpegQuality` = 70) |
| Profiler tự ghi sau hitch (development build) | `profiler/*.raw` |
| Nhiệt độ máy (Android, mỗi `thermalIntervalSeconds` = 5 s): nhiệt độ pin, thermal status của `PowerManager` (API 29+), thermal headroom (API 30+) | event `thermal.sampled`, `thermal.status_changed`; report: biểu đồ nhiệt độ pin (dải đỏ = đang hạ xung) và headroom |
| Remote control TCP `127.0.0.1:7710` (mặc định bật; tắt/bật trên overlay hoặc `perfkit launch --remote`) | — |

## CLI

Build (cần .NET SDK 10):

```bash
cd Cli~
dotnet test                                    # 69 test
dotnet publish src/PerfKit.Cli -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

Dùng:

```bash
perfkit launch  --package puzzle.yarn.fever.unravel.puzzle --remote --scenario level_soak --duration 900 --quit   # chạy lại app kèm intent extra
perfkit remote  status                                                    # adb forward + gửi 1 lệnh
perfkit remote  scenario level_soak 600 · remote mark "boss fight" · remote snapshot · remote stop
perfkit pull    --package com.bravestars.threadscrew --out perf-data     # adb tự tìm (PATH, ANDROID_HOME, SDK của Unity Hub)
perfkit list    perf-data
perfkit analyze perf-data --budget Assets/PerfKit/perfkit.budget.json   # → analysis.json, digest.md
perfkit report  perf-data --budget Assets/PerfKit/perfkit.budget.json [--compare <session cũ>]   # → report.html
```

### Quảng cáo

```bash
perfkit max-test-mode --package <id> [--off]          # bật/tắt test mode của AppLovin MAX cho máy này, khởi động lại app, kiểm tra lại
perfkit ads    --package <id> [--allow-ad-clicks]      # canh và tự đóng quảng cáo full-screen (mọi SDK, chỉ dùng adb)
perfkit launch --package <id> --scenario level_loop --duration 1800 --close-ads   # chạy scenario + đóng quảng cáo đến khi app thoát
```

- `max-test-mode` mở Mediation Debugger bằng command `ads.max_debugger` trong app (cần bản build có PerfKit và
  remote), bấm công tắc Test Mode, khởi động lại app rồi đọc lại công tắc. Dùng được cho mọi game có MAX, không sửa
  code game. Không tìm thấy công tắc thì lưu UI dump vào `perf-data/` để chỉnh lại.
- `ads` đóng quảng cáo theo thứ tự: nút X/close/skip → BACK → bấm mù góc trên. Quảng cáo mở store thì kéo app về.
  Trong playable (WebView) chỉ đoán nút X ở góc phải trên. Mỗi quảng cáo được ghi vào `ads_*.jsonl` và đánh dấu vào
  session.
- `--allow-ad-clicks`: một số playable (AppLovin) chỉ hiện X sau khi vào store rồi quay lại, nên watcher bấm nút
  cài đặt/chơi để mở store. **Đó là một lượt click: chỉ dùng với test ads** (máy đã bật `max-test-mode`). Trên quảng
  cáo thật, click/impression tự động là invalid traffic theo policy của các ad network.
- Sau khi dùng `ads`/`remote` với điện thoại, cổng 7710 trên máy tính vẫn bị `adb forward` giữ, nên Editor không mở
  được remote. Chạy `adb forward --remove-all` trước khi dùng `remote --local`.

Truyền thư mục cha thì CLI lấy session mới nhất. Exit code: `0` đạt/không có budget, `1` trượt budget, `2` lỗi.
`pull` đọc `/sdcard/Android/data/<package>/files/PerfKit`, không được thì thử `run-as` (cần debuggable build).
`remote --local` nói chuyện thẳng với Editor/standalone (không adb). Trong Editor/standalone, launch arg là
`-perfkit.scenario level_soak` hoặc `--perfkit.scenario=level_soak`.

## Trạng thái

Đã có:
- Giai đoạn 1: facade + define + bootstrap, chặn `.aab`, config, CounterCatalog, FrameSampler, hitch detector
  (median động + top 3 marker), GC spike/drip, segment, PerfWriter, giới hạn dung lượng, overlay, export `.zip`.
- Giai đoạn 2: command/scenario/registry (reflection + codegen), coroutine driver (timeout, stop, lỗi → fail),
  FailPolicy, memory cuối mỗi vòng, tab Automation/Memory/Log trên overlay, launch arg (intent / command line),
  remote control TCP.
- Giai đoạn 4: snapshot theo luật, ANR watchdog + ring buffer ảnh, ErrorWatcher, ApplicationExitInfo,
  screenshot, profiler sau hitch, share sheet Android (MediaStore Downloads + ACTION_SEND).
- CLI: `pull`, `list`, `analyze` (step gộp theo tên, xu hướng memory theo vòng, lỗi/freeze/exit, budget mới),
  `report` (biểu đồ memory theo vòng, mục ổn định), `launch`, `remote`.

Đã kiểm tra: compile trong Unity 6000.0.66f2 với cờ bật (Facade/Runtime/Editor/Tests), test EditMode
`PerfWriterTests`, Play mode không exception; CLI 50 test; build dotnet riêng cho cấu hình Android IL2CPP
(có/không `ENABLE_PROFILER`).

Chưa kiểm tra trên máy thật: build IL2CPP, các đường JNI (ExitInfo, share, intent extra), snapshot API trên
Android, chiều lật ảnh ring buffer trên từng GPU, `adb forward` + remote.
