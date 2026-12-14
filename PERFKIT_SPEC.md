# PerfKit — Đặc tả triển khai

Tài liệu này là bản giao việc cho agent. Đọc hết trước khi viết dòng code đầu tiên.

Phạm vi: package Unity chạy trên thiết bị Android. Công cụ desktop phân tích (exe) là dự án riêng, không nằm trong tài liệu này, nhưng phần **Hợp đồng artifact** ở mục 12 là giao diện giữa hai bên và không được đổi tuỳ tiện.

---

## 0. Bảy nguyên tắc bất biến

Mọi quyết định thiết kế phía sau đều bắt nguồn từ đây. Nếu một yêu cầu mâu thuẫn với các nguyên tắc này, dừng lại và hỏi trước khi làm.

1. **Không tự khởi động.** Tool chỉ sống khi có `PerfKitRoot` được thả trong scene và đang active. Không dùng `[RuntimeInitializeOnLoadMethod]`, không dùng static constructor có tác dụng phụ.
2. **Không sửa code game.** Package không bao giờ đụng vào file của project. Mọi tích hợp đi qua interface. Command và scenario là file mới do project (hoặc agent) tạo.
3. **Đo trong tiến trình.** Toàn bộ việc thu thập chạy trong app trên thiết bị, ghi file xuống thẻ nhớ. Không cần Unity Editor, không cần kết nối, không cần mạng.
4. **Facade phải an toàn khi tool vắng mặt.** Game gọi `PerfKit.Raise<T>()` hay `PerfKit.Mark()` khi không có `PerfKitRoot` phải trả về ngay lập tức, không throw, không alloc.
5. **Tất định trước, agent sau.** Phân tích chính là code tất định. Agent nằm ở tầng ngoài, đọc kết quả đã cô đặc, không bao giờ quyết định pass/fail.
6. **Mọi chức năng gọi được bằng dòng lệnh.** UI chỉ là lớp vỏ. Không có bước nào bắt buộc phải bấm chuột.
7. **Overhead của tool phải đo được và tắt được.** Mọi frame bị tool làm chậm đều phải ghi lại event để analyzer loại ra.

---

## 1. Cấu trúc

### Package (read-only khi cài qua UPM)

```
com.<org>.perfkit/
  package.json
  link.xml                       chỉ giữ type của PerfKit.Runtime
  Runtime/
    PerfKit.Runtime.asmdef
    Core/         PerfKitRoot.cs, PerfKit.cs, PerfKitConfig.cs, PerfKitServices.cs, PerfSession.cs
    Sampling/     CounterCatalog.cs, FrameSampler.cs, HitchDetector.cs, SegmentScope.cs, Stats.cs
    Memory/       SnapshotService.cs, SnapshotRule.cs
    Diagnostics/  AnrWatchdog.cs, ErrorWatcher.cs, ExitInfoReader.cs, ScreenshotService.cs
    Events/       PerfEvent.cs, PerfEventBus.cs, BuiltinEvents.cs
    Commands/     command perf.* (khung command nằm ở package com.bravestars.automation, xem dưới)
    Scenario/     IPerfScenario.cs, PerfScenario.cs, ScenarioContext.cs, ScenarioRunner.cs, ScenarioOptions.cs
    Registry/     PerfRegistry.cs, IGeneratedRegistry.cs
    Reporting/    PerfWriter.cs, ArtifactPaths.cs, ManifestWriter.cs
    UI/           PerfOverlay.cs, OverlayTabGeneral.cs, OverlayTabAutomation.cs, OverlayStyle.cs
  Editor/
    PerfKit.Editor.asmdef
    RegistryCodeGen.cs           IPreprocessBuildWithReport
    PerfKitMenu.cs               menu tạo PerfKitRoot trong scene
  Samples~/
    Skill/                       file skill để copy vào project
    Templates/                   template scenario / event

com.bravestars.automation/       khung command dùng chung (define AUTOMATION_ENABLED)
  Runtime/        Bravestars.Automation.asmdef, AutomationCommand.cs (IAutomationCommand), AutomationContext.cs,
                  CommandContext.cs, CommandParam.cs, CommandRegistry.cs (IGeneratedCommandRegistry),
                  CommandExecutor.cs, CoroutineDriver.cs, Commands/ (app.*, scene.load, ads.max_debugger)
  Editor/         Bravestars.Automation.Editor.asmdef, menu Tools/Automation, build guard; CodeGen/ sinh registry command
  Samples~/Templates/            template command
```

### Trong project của game (ghi được)

```
Assets/Automation/
  Commands/                      agent sinh command vào đây
  Generated/
    AutomationGeneratedRegistry.cs  file tự sinh, không sửa tay
Assets/PerfKit/
  Scenarios/                     agent sinh file vào đây
  Events/                        agent sinh file vào đây
  Generated/
    PerfKitGeneratedRegistry.cs  file tự sinh lúc build, không sửa tay
  PerfKitConfig.asset
.claude/skills/perfkit-authoring/SKILL.md
```

Thư mục `Assets/PerfKit/` phải có `.asmdef` riêng tham chiếu tới `PerfKit.Runtime` và tới assembly của game.

---

## 2. Khởi động qua PerfKitRoot

```csharp
[DisallowMultipleComponent]
public sealed class PerfKitRoot : MonoBehaviour
{
    [SerializeField] PerfKitConfig config;
    [SerializeField] bool dontDestroyOnLoad = true;
    [SerializeField] bool showOverlayOnStart = true;
    [SerializeField] bool autoStartMeasuring = false;
}
```

Hành vi:

- `Awake()` khởi tạo `PerfKitServices` và gán vào facade tĩnh `PerfKit`. Nếu `config` null thì nạp từ `Resources/PerfKitConfig`, vẫn null thì dùng giá trị mặc định và log warning.
- Nếu đã có instance khác đang sống thì `Destroy(gameObject)` và log warning, không throw.
- `OnDestroy()` phải dọn sạch: dispose toàn bộ `ProfilerRecorder`, join thread watchdog, flush và đóng file, gỡ mọi event handler, gán facade về null. Sau khi destroy, gọi API của PerfKit phải là no-op chứ không phải exception.
- `OnApplicationPause` và `OnApplicationFocus` chuyển tiếp cho các service, dùng để tạm dừng watchdog.
- Không tự bắt đầu đo. Việc đo bắt đầu khi người dùng bấm Start ở overlay, hoặc khi `autoStartMeasuring = true`, hoặc khi có tham số dòng lệnh.

Facade:

```csharp
public static class PerfKit
{
    public static bool IsActive => _services != null;

    public static void Mark(string label);
    public static void Raise<T>(params (string key, object value)[] payload) where T : PerfEvent, new();
    public static void TakeSnapshot(string reason);
    public static void StartMeasuring(string label = null);
    public static void StopMeasuring();
    public static bool StartScenario(string scenarioId, float durationSeconds);
    public static void StopScenario();
}
```

Mọi hàm bắt đầu bằng `if (_services == null) return;`. Đây là điều kiện để code game gọi vào PerfKit mà không cần `#if`.

Kèm một menu item Editor: `Tools/PerfKit/Add PerfKit Root to Scene`, và một prefab trong `Samples~/`.

---

## 3. Config và profile

`PerfKitConfig` là `ScriptableObject`. Ba profile với preset ghi đè: `QA`, `Dev`, `CI`.

Các nhóm trường:

- **Chung**: profile, danh sách module bật mặc định, thư mục artifact, giới hạn dung lượng tổng.
- **Frame**: kích thước ring buffer, ngưỡng hitch tuyệt đối (ms), tỉ lệ hitch so với median, độ dài cửa sổ median, danh sách tên marker cần theo dõi.
- **GC**: ngưỡng alloc spike mỗi frame (KB), ngưỡng alloc drip trung bình (KB/frame).
- **Snapshot**: danh sách `SnapshotRule`, trần số lượng, trần dung lượng, độ sâu mặc định.
- **Diagnostics**: bật ANR watchdog, ngưỡng freeze (giây), chu kỳ ring buffer ảnh, độ phân giải ảnh, cooldown ảnh, số ảnh tối đa.
- **Ghi file**: chu kỳ flush, có ghi CSV mỗi frame hay chỉ ghi tổng hợp.

---

## 4. CounterCatalog

Lớp cách ly khác biệt giữa các phiên bản Unity. Không module nào khác được nhắc tên counter dạng chuỗi.

```csharp
public enum Metric {
    MainThreadTime, RenderThreadTime,
    GcAllocPerFrame, GcAllocCountPerFrame,
    SystemUsedMemory, TotalReservedMemory, GcReservedMemory, GfxUsedMemory,
    DrawCalls, SetPassCalls, Batches, Triangles, Vertices
}
```

Cách làm:

1. Lúc khởi tạo, gọi `ProfilerRecorderHandle.GetAvailable(list)`.
2. Với mỗi `Metric`, duyệt danh sách tên ứng viên theo thứ tự ưu tiên, khớp với `ProfilerRecorderHandle.GetDescription(h).Name`, lấy cái đầu tiên khớp.
3. Lưu cả `UnitType` để biết đổi ns sang ms hay không.
4. Ghi bảng kết quả bind vào `meta.json`: metric nào bind được, bind vào tên gì, metric nào thiếu.
5. `Catalog.Get(Metric.X)` trả `ProfilerRecorder`. `Catalog.IsAvailable(Metric.X)` cho UI biết để làm xám.

Quét lại một lần nữa sau khoảng 3 giây kể từ khi bắt đầu đo, vì một số marker đăng ký muộn.

Trên release build gần như toàn bộ sẽ không bind được. Đó là hành vi đúng, không phải lỗi.

**Fallback không phụ thuộc profiler**, luôn có ở mọi loại build: frame time đo bằng `Time.unscaledDeltaTime`, managed heap bằng `GC.GetTotalMemory(false)`, số lần GC bằng `GC.CollectionCount(0)`.

---

## 5. FrameSampler

Chạy mỗi frame trong `Update` của `PerfKitRoot` khi đang ở trạng thái đo.

Mỗi frame tạo một `FrameSample` (struct, không alloc) gồm: chỉ số frame, thời điểm, delta ms, main thread ms, render thread ms, GC alloc bytes, GC alloc count, số lần GC tích luỹ, các mức memory, draw call, batch, tris, verts. Đẩy vào ring buffer và chuyển cho `PerfWriter`.

**Phát hiện hitch**: giữ cửa sổ trượt N frame gần nhất (mặc định 63), tính median, hitch khi `deltaMs > max(hitchThresholdMs, median * hitchRatio)`. Tính lại median mỗi 15 frame để tiết kiệm. Không dùng ngưỡng cố định vì game 30fps và 60fps khác nhau.

**Quy trách nhiệm hitch**: tạo `ProfilerRecorder` cho các marker trong config với `ProfilerRecorderOptions.SumAllSamplesInFrame`. Khi phát hiện hitch, xếp hạng và ghi top 3 marker tốn nhất của đúng frame đó vào event.

Danh sách marker mặc định: `BehaviourUpdate`, `PhysicsFixedUpdate`, `Physics.Processing`, `Camera.Render`, `RenderPipelineManager.DoRenderLoop_Internal`, `Gfx.WaitForPresentOnGfxThread`, `Semaphore.WaitForSignal`, `GC.Alloc`, `GarbageCollector.CollectIncremental`, `Animators.Update`, `ParticleSystem.Update`, `Canvas.SendWillRenderCanvases`, `Loading.UpdatePreloading`. Tên nào không bind được thì bỏ qua im lặng.

**GC**: hai cảnh báo riêng biệt. Alloc spike là một frame vượt ngưỡng KB. Alloc drip là trung bình mỗi frame vượt ngưỡng liên tục trong cửa sổ dài. Ghi cả hai loại vào events.

**Segment**: `SegmentScope` là đơn vị cộng dồn. Sampler giữ danh sách segment đang mở và đẩy mỗi sample vào tất cả. Khi đóng, segment trả về: số frame, thời lượng, min/median/p95/p99/max frame time, số hitch, tổng và trung bình GC alloc, số lần GC, memory đầu và cuối. Scenario dùng segment cho mỗi step; nút Start/Stop ở tab chung cũng mở một segment gốc.

**Loại nhiễu do tool**: bất kỳ frame nào tool chủ động gây chậm (chụp snapshot, chụp màn hình, flush file lớn) phải được đánh dấu và loại khỏi thống kê hitch, đồng thời ghi event `tool.freeze`.

---

## 6. Event

```csharp
public abstract class PerfEvent
{
    public virtual string Id => null;   // null thì suy ra từ tên class
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class PerfEventInfoAttribute : Attribute
{
    public string DisplayName;
    public string Source;               // chỉ để hiển thị, ví dụ "ui.open"
}
```

Quy tắc suy ra Id: `ShopOpenedEvent` thành `shop.opened`. Bỏ hậu tố `Event`, tách PascalCase, nối bằng dấu chấm, chữ thường. Id đã suy ra phải được ghi cứng vào `PerfKitGeneratedRegistry.cs` và `manifest.json` lúc build, để đổi tên class sau này không làm gãy các rule đã lưu.

Bắn event:

```csharp
c.Raise<BossSpawnedEvent>();                       // trong scenario
PerfKit.Raise<TutorialDoneEvent>();                // từ code game bất kỳ, hoặc từ listener Assets/PerfKit/Listeners
```

Command không bắn event (`CommandContext` không có `Raise`/`Mark`): event của game do listener bắn để chơi tay và chạy
scenario ra cùng event.

`PerfEventBus` nhận event, ghi vào `events.jsonl` kèm frame và timestamp, rồi thông báo cho các subscriber. `SnapshotService` và `ScreenshotService` là subscriber. Event bus phải chịu được việc bị gọi từ thread khác: đẩy vào hàng đợi và xử lý ở main thread.

**Event dựng sẵn** trong package, luôn hiện ở nhóm riêng trên UI: `scenario.started`, `scenario.finished`, `step.started`, `step.finished`, `loop.ended`, `scene.loaded`, `hitch.detected`, `memory.threshold`, `error.logged`, `app.paused`, `app.resumed`.

---

## 7. Command

Khung command nằm ở package `com.bravestars.automation` (namespace `Bravestars.Automation`, chỉ compile khi có `AUTOMATION_ENABLED`). Command của game nằm ở `Assets/Automation/Commands/`, namespace `Automation.Game`, bọc `#if AUTOMATION_ENABLED`.

```csharp
public interface IAutomationCommand
{
    string Id { get; }
    string Description { get; }
    CommandParam[] Parameters { get; }
    float DefaultTimeout { get; }
    IEnumerator Execute(CommandContext ctx);
}
```

Kế thừa `AutomationCommand` để có mặc định. Id theo quy ước `<domain>.<verb>`, chữ thường, ví dụ `ui.open`, `battle.start`, `scene.load`, `game.boot_to_lobby`.

Tham số chỉ dùng `int`, `float`, `string`, `bool`. Khai báo qua `CommandParam.String(name, desc)` và các biến thể. Có kiểu đơn giản thì overlay dựng được ô nhập, kịch bản mô tả được bằng dữ liệu, agent sinh code không phải đoán.

`CommandContext` (kế thừa `AutomationContext`, cũng là base của `ScenarioContext`) cung cấp: `Arg<T>(name)`, `ArgOr<T>(name, fallback)`, `WaitUntil(Func<bool>, timeout, what)`, `WaitSeconds(float)`, `WaitFrames(int)`, `Fail(string)`, `Failed`, `FailReason`, `Log(string)`, `Cancelled` (bool). Không có `Raise<T>`/`Mark`: command không bắn event; thật sự cần thì gọi facade `PerfKit.Raise<T>()` / `PerfKit.Mark()` (`Bravestars.Perf`).

**Ba quy tắc bắt buộc:**

1. `Execute` chỉ được kết thúc khi trạng thái đã thật sự đạt. Nếu trả về ngay sau khi gọi hàm của game, chi phí sẽ rơi sang step kế tiếp và mọi số đo mất nghĩa. Không tìm được cờ hoàn tất thì chờ số frame cố định và ghi rõ điều đó trong `Description`.
2. Phải có timeout. Hết giờ thì `ctx.Fail` và runner xử lý theo `FailPolicy`.
3. Không được throw. Lỗi thì gọi `ctx.Fail`.

**Command dựng sẵn**: trong package Automation `app.wait`, `app.wait_frames`, `app.gc_collect`, `app.unload_unused`, `app.set_fps_cap`, `app.set_quality`, `scene.load`, `ads.max_debugger`; trong PerfKit `perf.snapshot`, `perf.profile`, `perf.screenshot`, `perf.mark`.

Template file để agent sinh nằm ở `Samples~/Templates/CommandTemplate.cs.txt` của package Automation.

---

## 8. Scenario

```csharp
public interface IPerfScenario
{
    string Id { get; }
    string DisplayName { get; }
    string Description { get; }
    ScenarioOptions Options { get; }
    IEnumerator Run(ScenarioContext ctx);
}

public sealed class ScenarioOptions
{
    public int   DefaultDurationSeconds = 300;
    public float WarmupSeconds          = 5f;
    public int   SettleFramesAtLoopEnd  = 30;
    public int   SnapshotEveryLoops     = 0;
    public FailPolicy OnStepFailed      = FailPolicy.SkipLoop;
    public string RecoveryCommand       = null;
    public string[] RequiredCommands    = Array.Empty<string>();
}

public enum FailPolicy { Abort, SkipLoop, Continue }
```

`ScenarioContext` cung cấp:

| Thành viên | Ý nghĩa |
|---|---|
| `ShouldContinue` | gói mọi điều kiện dừng: hết thời lượng, người dùng bấm Stop, quá số vòng tối đa, lỗi nghiêm trọng |
| `Step(name, body)` | mở segment, chạy body, đóng segment, ghi `StepResult` |
| `Run(cmdId, args...)` | gọi command qua registry, áp timeout |
| `Warmup()` | chờ hết warmup, số liệu trong khoảng này bị đánh dấu loại khỏi thống kê |
| `EndOfLoop()` | chờ settle frames, ghi mức memory cuối vòng, chụp snapshot nếu tới chu kỳ, tăng `LoopIndex` |
| `Log()`, `Fail()`, `WaitUntil/WaitSeconds/WaitFrames` | như context của command (chung base `AutomationContext`) |
| `Raise<T>()`, `Mark()` | chỉ có ở scenario |
| `LoopIndex`, `Elapsed`, `Cancelled` | trạng thái |

Mẫu chuẩn mà agent phải theo:

```csharp
public sealed class ShopLoopScenario : PerfScenario
{
    public override string Id => "shop_loop";
    public override string DisplayName => "Vòng lặp mở đóng shop";
    public override string Description => "Mở shop, cuộn danh sách, đóng shop, lặp lại";

    public override ScenarioOptions Options => new ScenarioOptions {
        DefaultDurationSeconds = 300,
        WarmupSeconds          = 5,
        SnapshotEveryLoops     = 10,
        OnStepFailed           = FailPolicy.SkipLoop,
        RecoveryCommand        = "game.return_to_lobby",
        RequiredCommands       = new[] { "game.boot_to_lobby", "ui.open", "ui.close", "ui.scroll" }
    };

    public override IEnumerator Run(ScenarioContext c)
    {
        yield return c.Step("boot", c.Run("game.boot_to_lobby"));
        yield return c.Warmup();

        while (c.ShouldContinue)
        {
            yield return c.Step("open_shop",  c.Run("ui.open",   ("screen", "Shop")));
            yield return c.Step("scroll",     c.Run("ui.scroll", ("px", 400)));
            yield return c.Step("close_shop", c.Run("ui.close",  ("screen", "Shop")));
            yield return c.EndOfLoop();
        }
    }
}
```

`ScenarioRunner` kiểm tra `RequiredCommands` trước khi chạy. Thiếu thì không chạy, báo rõ thiếu command nào. Trên danh sách xổ ở overlay, kịch bản thiếu command bị làm xám kèm lý do.

Điểm đo memory ở cuối mỗi vòng phải luôn ở cùng một trạng thái game, vì đó là dữ liệu dựng đường cong rò rỉ.

---

## 9. Registry và codegen

Đây là phần thay thế cho `link.xml` đối với type của project.

**Trong Editor và Play Mode**: quét assembly bằng reflection để lặp nhanh, không cần regenerate mỗi lần thêm file.

**Khi build**: `RegistryCodeGen` implement `IPreprocessBuildWithReport`, chạy trước build, quét toàn bộ project rồi sinh file. Command và scenario/event nằm ở hai registry riêng: command do package Automation sinh (`CommandRegistryCodeGen`), scenario/event do PerfKit sinh.

```csharp
// Assets/Automation/Generated/AutomationGeneratedRegistry.cs
// FILE TỰ SINH — KHÔNG SỬA TAY
namespace Automation.Generated
{
    public sealed class AutomationGeneratedRegistry : IGeneratedCommandRegistry
    {
        public void Register(CommandRegistry r)
        {
            r.AddCommand(new UiOpenCommand());
            r.AddCommand(new UiCloseCommand());
        }
    }
}

// Assets/PerfKit/Generated/PerfKitGeneratedRegistry.cs
// FILE TỰ SINH — KHÔNG SỬA TAY
namespace PerfKit.Generated
{
    public sealed class PerfKitGeneratedRegistry : IGeneratedRegistry
    {
        public void Register(PerfRegistry r)
        {
            r.AddScenario(new ShopLoopScenario());
            r.AddEvent<ShopOpenedEvent>("shop.opened");
        }
    }
}
```

Vì đây là tham chiếu trực tiếp bằng `new`, linker giữ lại, không cần `link.xml`, không cần `[Preserve]`, không cần reflection trên thiết bị. Lợi ích kèm theo: khởi động nhanh hơn, sai sót lộ ra lúc compile, và `manifest.json` sinh được ngay ở bước build.

`CommandRegistry` / `PerfRegistry` phải báo lỗi rõ ràng khi có id trùng, và khi scenario khai báo `RequiredCommands` trỏ tới command không tồn tại.

`link.xml` trong package chỉ giữ type của `PerfKit.Runtime`. Unity hợp nhất mọi `link.xml` từ Assets và từ tất cả package, nên file trong package read-only vẫn có tác dụng và không cần sửa.

---

## 10. SnapshotService

```csharp
public enum SnapshotTriggerKind { Interval, Event, LoopEvery, MemoryThreshold, Manual }
public enum SnapshotTiming      { Immediate, AtEndOfStep }
public enum CaptureDepth        { ManagedOnly, Full }

[Serializable]
public sealed class SnapshotRule
{
    public bool   enabled;
    public SnapshotTriggerKind kind;
    public float  intervalSeconds;
    public string eventId;
    public int    everyNLoops;
    public int    thresholdMB;
    public int    maxCaptures;
    public float  minSecondsBetween;
    public SnapshotTiming timing = SnapshotTiming.AtEndOfStep;
    public CaptureDepth   depth  = CaptureDepth.ManagedOnly;
}
```

Gọi `MemoryProfiler.TakeSnapshot(path, callback, flags)`. Namespace khác nhau giữa các bản, bọc bằng `#if UNITY_2022_2_OR_NEWER` (`Unity.Profiling.Memory`) và nhánh còn lại (`UnityEngine.Profiling.Memory.Experimental`). Toàn bộ nằm trong `#if ENABLE_PROFILER`.

Bắt buộc làm đúng:

- Gắn metadata qua `MemoryProfiler.CreatingMetadata`: session, scenario, step, loop index, model máy, version game. Không có việc này thì hai mươi file `.snap` sẽ không phân biệt được.
- `depth = ManagedOnly` là mặc định. `Full` chỉ khi người dùng chọn, vì file phình lên nhiều lần.
- Dùng overload có screenshot khi bản Unity hỗ trợ, ảnh này hiện cạnh snapshot trong Memory Profiler và rất hữu ích khi so nhiều file.
- `timing = AtEndOfStep` là mặc định. Event bắn giữa command thì hoãn snapshot tới ranh giới step gần nhất, vì chụp giữa command sẽ đóng băng vài trăm ms và làm hỏng chính số đo của step đó.
- Chỉ một snapshot chạy tại một thời điểm. Kiểm tra dung lượng trống trước khi chụp. Tôn trọng `maxCaptures` và `minSecondsBetween`.
- Tạm dừng ANR watchdog trong lúc chụp, và luôn ghi event `tool.freeze` để analyzer loại frame đó khỏi thống kê.

Đường dẫn: `<session>/snapshots/<index>_<reason>.snap`.

---

## 11. Diagnostics

**ErrorWatcher**: đăng ký `Application.logMessageReceivedThreaded`, bắt Error, Exception, Assert. Dedupe theo hash của stack trace đã rút gọn, giữ đếm số lần. Ghi `errors.jsonl`. Yêu cầu chụp màn hình theo cooldown.

**AnrWatchdog**: main thread cập nhật heartbeat mỗi frame bằng `Interlocked.Exchange`. Một thread nền kiểm tra định kỳ, quá ngưỡng (mặc định 3 giây, ANR thật của Android là 5) thì ghi event freeze. Khi main thread hồi phục thì ghi tiếp thời lượng thật. Phải tự im lặng khi app bị pause, mất focus, hoặc khi tool đang chủ động block. Thread nền chỉ được ghi file và `Debug.Log`, không gọi API Unity khác. Chạy được ở mọi loại build.

**ExitInfoReader**: từ Android 11 trở lên, gọi `ApplicationExitInfo` qua JNI lúc khởi động để biết lần chạy trước kết thúc vì lý do gì: ANR, crash native, bị hệ thống kill do thiếu RAM, hay người dùng tự tắt. Với ANR còn lấy được trace do hệ thống ghi. Đây là nguồn thông tin duy nhất trả lời được câu hỏi "lần trước app chết vì cái gì", và nó chạy trên release build. Kèm theo cơ chế dự phòng cho máy cũ: ghi `alive.flag` khi bắt đầu, xoá khi thoát sạch, lần sau thấy flag còn sót thì đánh dấu session trước kết thúc bất thường.

**ScreenshotService**: hai chế độ. Ảnh thường dùng `ScreenCapture.CaptureScreenshot` với cooldown và giới hạn số lượng. Ring buffer dùng `AsyncGPUReadback` chụp bản thu nhỏ định kỳ giữ trong RAM, khi phát hiện freeze thì flush ảnh gần nhất ra đĩa. Lý do phải có ring buffer: khi main thread đã đóng băng thì `CaptureScreenshot` không chạy được nữa.

---

## 12. Hợp đồng artifact

Đây là giao diện với công cụ desktop. Đổi cấu trúc này là breaking change.

Trên thiết bị, gốc là `Application.persistentDataPath`:

```
PerfKit/
  <gameId>/                      từ Application.productName, đã lọc ký tự
    <version>/                   từ Application.version + "_" + buildGuid rút gọn
      <sessionId>/               yyyyMMdd_HHmmss
        meta.json
        manifest.json
        frames.csv
        events.jsonl
        errors.jsonl
        steps.json
        summary.json             ghi khi kết thúc phiên
        snapshots/
        screenshots/
        profiler/                file .raw nếu có bật tầng 2
```

`meta.json` là thứ công cụ desktop đọc đầu tiên, phải chứa: gameId, version, buildGuid, sessionId, thời điểm bắt đầu và kết thúc, scenarioId và displayName (null nếu là phiên đo thủ công), thời lượng, profile, có phải development build không, bảng bind của CounterCatalog, thông tin thiết bị đầy đủ (model, chipset, GPU, RAM, API level, độ phân giải, refresh rate), và cờ `analyzed` để công cụ biết đã phân tích chưa.

`frames.csv` có header cố định, một dòng một frame, dấu chấm là dấu thập phân, không có dấu phân cách hàng nghìn.

`events.jsonl` một dòng một JSON, mọi dòng đều có `t`, `frame`, `type`, `id`, phần còn lại tuỳ loại.

`steps.json` chứa kết quả từng step từng vòng, là dữ liệu chính để dựng báo cáo.

`summary.json` là bản tổng hợp cuối phiên, có thể tính lại từ dữ liệu thô nếu thiếu.

Ghi file: giữ `StreamWriter` mở, flush theo chu kỳ. Mọi lời gọi từ thread khác phải qua hàng đợi hoặc lock. Kiểm tra dung lượng trống, gần hết thì dừng ghi CSV và ghi cảnh báo vào meta thay vì để app crash.

---

## 13. Overlay UI

Dùng IMGUI. Lý do: không cần prefab, không cần font, không tạo Canvas làm ảnh hưởng batching của game, không xung đột với UI hiện có. Scale `GUI.matrix` theo `Screen.dpi` để đọc được trên điện thoại. Tôn trọng safe area. Chỉ tính toán cho tab đang mở.

Bật tắt bằng nút nhỏ ở góc, cộng thêm gesture ba ngón chạm.

### Tab Chung

Danh sách toggle theo dõi, mỗi dòng gồm tên, mô tả ngắn, checkbox:

| Toggle | Cần development build |
|---|---|
| Frame time và FPS | không |
| Hitch detection | không (bản đầy đủ có quy trách nhiệm marker thì cần) |
| GC và managed memory | không |
| Counter chi tiết (draw call, tris, memory native) | **có** |
| Memory snapshot | **có** |
| ANR watchdog | không |
| Log lỗi và crash | không |
| Ảnh chụp màn hình | không |

Toggle nào không khả dụng thì tự động xám, không bấm được, và hiện dòng lý do ngay bên dưới, ví dụ "cần development build" hoặc "counter không có trên bản Unity này". Trạng thái này lấy từ `CounterCatalog.IsAvailable` và `Debug.isDebugBuild`, không hardcode.

Khi bật toggle Memory snapshot thì mở ra khu cấu hình trigger:

- Ô số chu kỳ giây, kèm checkbox bật riêng.
- Danh sách event lấy động từ registry, chia hai nhóm "Có sẵn" và "Của game này", mỗi dòng một checkbox kèm tên hiển thị và nguồn.
- Hai ô trần an toàn: số snapshot tối đa, khoảng cách tối thiểu giữa hai lần chụp.
- Chọn độ sâu: chỉ managed, hoặc đầy đủ.

Cuối tab là hai nút **Bắt đầu đo** và **Kết thúc đo**. Bắt đầu thì mở session mới, tạo thư mục, mở segment gốc. Kết thúc thì đóng segment, ghi `summary.json`, flush, và hiện đường dẫn thư mục session cùng nút Export để nén và mở share sheet của Android.

Khi đang đo, hiện một dòng trạng thái gọn: thời gian đã đo, số frame, fps trung bình, số hitch, số snapshot đã chụp.

### Tab Automation

- Danh sách xổ chọn kịch bản, lấy từ registry. Mỗi dòng hiện `DisplayName`. Kịch bản thiếu command thì xám và hiện lý do.
- Ô mô tả ngắn của kịch bản đang chọn.
- Ô nhập thời lượng chạy tính bằng giây hoặc phút, mặc định lấy `DefaultDurationSeconds` của kịch bản.
- Ô hiển thị thời gian đang chạy khi đã bắt đầu, kèm số vòng lặp đã xong và tên step hiện tại.
- Nút **Bắt đầu** và **Dừng**.
- Bảng kết quả các step gần nhất: tên step, số frame, fps trung bình, p95, số hitch, GC alloc.

Bắt đầu kịch bản tự động mở session mới nếu chưa đo, để mọi phiên automation luôn có artifact.

### Các tab khác (làm sau, không thuộc yêu cầu hiện tại)

Tab Memory, tab Log, tab Commands (chạy lẻ từng command để đo chi phí của nó). Thiết kế UI phải cho phép thêm tab mà không sửa hai tab trên.

---

## 14. File skill cho agent

Đặt tại `.claude/skills/perfkit-authoring/SKILL.md` trong project. Nhiệm vụ: dạy agent tự sinh command, event, scenario từ câu nói của người dùng.

Nội dung skill phải bao gồm:

**Bước 1, khảo sát.** Đọc `Assets/PerfKit/Generated/manifest.json` nếu có, hoặc quét `Assets/Automation/Commands/` và `Assets/PerfKit/Scenarios/` để biết đã có gì, tránh sinh trùng id.

**Bước 2, tìm cách gọi.** Tìm trong mã nguồn game hàm thực hiện thao tác người dùng mô tả.

**Bước 3, tìm điều kiện hoàn tất.** Đây là bước quan trọng nhất và cũng là chỗ agent hay làm ẩu. Phải tìm được cờ, property, event hoặc callback để biết thao tác đã xong. Không tìm được thì dùng `WaitFrames` và ghi rõ trong `Description` rằng điều kiện này là ước lượng.

**Bước 4, sinh file.** Mỗi command một file trong `Assets/Automation/Commands/`. Mỗi event một file trong `Assets/PerfKit/Events/`. Mỗi kịch bản một file trong `Assets/PerfKit/Scenarios/`. Theo đúng template. Không sửa file của game.

**Bước 5, khai báo phụ thuộc.** Kịch bản phải liệt kê đủ `RequiredCommands`.

**Bước 6, báo cáo.** Liệt kê file đã tạo, và nêu rõ những chỗ agent phải đoán, đặc biệt là điều kiện hoàn tất không chắc chắn.

Ví dụ luồng mong muốn, đưa vào skill làm mẫu: người dùng nói "tạo kịch bản vào trận đánh level 3 rồi thoát ra, lặp trong 10 phút, chụp memory mỗi lần vào trận". Agent tìm được `BattleManager.StartBattle(int)` và `BattleManager.State`, rồi sinh `BattleStartCommand.cs`, `BattleExitCommand.cs`, `BattleEnteredEvent.cs`, `BattleSoakScenario.cs`, bật sẵn rule snapshot theo `battle.entered` trong config mặc định của kịch bản, và báo lại "đã tạo 4 file, điều kiện hoàn tất của battle.start dựa vào State == Playing, nhờ bạn kiểm tra".

Skill cũng phải nhắc agent: không được đặt logic đo trong command, command chỉ điều khiển game; không được gọi `Time.timeScale`; không được throw.

---

## 15. Bảng khả dụng theo loại build

Agent phải hiện thực đúng bảng này, và UI phải phản ánh nó tự động.

| Chức năng | Development build | Release build |
|---|---|---|
| Frame time thô, FPS, hitch | có | có |
| Quy trách nhiệm hitch cho marker | có | không |
| GC alloc mỗi frame | có | không |
| `GC.CollectionCount`, `GC.GetTotalMemory` | có | có |
| Counter draw call, tris, memory native | có | không |
| Memory snapshot | có | không |
| Binary profiler log `.raw` | có | không |
| ANR watchdog | có | có |
| Log lỗi C#, ảnh chụp | có | có |
| `ApplicationExitInfo` | có | có |
| Command và scenario | có | có |

---

## 16. Thứ tự làm và tiêu chí nghiệm thu

**Giai đoạn 1 — nền móng.** `PerfKitRoot`, facade, config, `CounterCatalog`, `FrameSampler`, hitch detector, `PerfWriter`, cấu trúc artifact, tab Chung với nút Start/Stop.

Nghiệm thu: thả `PerfKitRoot` vào scene trống, build development lên máy thật, bấm Bắt đầu đo, chạy 60 giây, bấm Kết thúc, thấy đủ thư mục theo mục 12 với `frames.csv` có đúng số dòng và `meta.json` có bảng bind counter. Xoá `PerfKitRoot` khỏi scene, build lại, xác nhận không có file nào được tạo và không có log nào của tool.

**Giai đoạn 2 — command và scenario.** Registry, codegen, `AutomationCommand` (package Automation), `PerfScenario`, `ScenarioRunner`, tab Automation, event bus, file skill và template.

Nghiệm thu: viết một scenario dùng ba command dựng sẵn, chọn trên tab Automation, chạy 2 phút, xem `steps.json` có kết quả từng vòng. Xoá một command mà scenario cần, xác nhận nó bị xám kèm đúng lý do. Build IL2CPP và xác nhận scenario vẫn xuất hiện trong danh sách.

**Giai đoạn 3 — snapshot và diagnostics.** `SnapshotService` với đủ loại rule, `AnrWatchdog`, `ErrorWatcher`, `ExitInfoReader`, `ScreenshotService`.

Nghiệm thu: chạy scenario 10 vòng với rule chụp mỗi 5 vòng, được đúng 2 file `.snap`, mở trong Memory Profiler thấy metadata đúng, diff được hai file. Cố tình `Thread.Sleep(6000)` trên main thread, xác nhận có event freeze kèm ảnh chụp của khoảnh khắc trước đó. Cố tình crash native, khởi động lại, xác nhận đọc được lý do từ `ApplicationExitInfo`.

**Giai đoạn 4 — phần còn lại.** Binary profiler log tự arm sau hitch, socket điều khiển từ xa qua `adb forward`, các tab phụ, tham số dòng lệnh.

---

## 17. Những điều tuyệt đối không làm

- Không dùng `[RuntimeInitializeOnLoadMethod]` để tự khởi động.
- Không dùng `localStorage`, `PlayerPrefs` cho dữ liệu đo. Mọi thứ ra file.
- Không sửa bất kỳ file nào ngoài `Assets/PerfKit/`, `Assets/Automation/` và package.
- Không để tool throw exception làm gãy game. Mọi lỗi của tool đều là log warning và tự tắt module tương ứng.
- Không alloc trong `Update` của sampler. Dùng struct và buffer cấp phát sẵn.
- Không so số tuyệt đối giữa development build và release build. Ghi rõ loại build vào `meta.json` và để công cụ desktop cảnh báo khi người dùng so nhầm.
- Không để agent quyết định pass hay fail. Ngưỡng do file budget tất định gác.
