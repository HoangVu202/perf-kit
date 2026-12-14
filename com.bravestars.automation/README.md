# Automation — khung command dùng chung

Package `com.bravestars.automation`: command điều khiển game từ tool (tham số có kiểu, registry, chạy có timeout và
huỷ). Tách ra từ PerfKit để package khác cũng dùng được command; PerfKit là package đầu tiên dùng nó.

```
com.bravestars.automation/
  Runtime/              Bravestars.Automation — chỉ compile khi có AUTOMATION_ENABLED
    Commands/           command chung: app.*, scene.load, ads.max_debugger
  Editor/               Bravestars.Automation.Editor — luôn compile: menu, chặn build .aab, tiện ích cho package khác
    CodeGen/            Bravestars.Automation.Editor.CodeGen — sinh registry command (chỉ khi có cờ)
  Tests/Editor/         Bravestars.Automation.Tests.Editor — test EditMode (cần AUTOMATION_ENABLED)
  Samples~/Templates/   CommandTemplate.cs.txt cho agent
```

## Bật/tắt

| | |
|---|---|
| Bật | `Tools/Automation/Enable AUTOMATION_ENABLED`, hoặc thêm `AUTOMATION_ENABLED` vào scripting defines của Build Profile. `Tools/PerfKit/Enable PERFKIT_ENABLED` cũng thêm cờ này |
| Tắt | `Tools/Automation/Disable AUTOMATION_ENABLED` (tắt PerfKit không gỡ cờ này) |
| Không có cờ | `Bravestars.Automation` không compile; command của game bọc `#if AUTOMATION_ENABLED` nên cũng bị bỏ |
| Build `.aab` | **Luôn bị chặn** khi còn `AUTOMATION_ENABLED` hoặc có `Bravestars.Automation.dll` |

## Setup

`Tools/Automation/Setup Project` (hoặc `Tools/PerfKit/Setup Project`, chạy luôn bước này) tạo
`Assets/Automation/Commands/` và registry rỗng `Assets/Automation/Generated/AutomationGeneratedRegistry.cs`. Chạy lại an
toàn.

## Viết command

File ở `Assets/Automation/Commands/<Domain><Verb>Command.cs` (không asmdef, compile vào `Assembly-CSharp`), namespace
`Automation.Game`, theo `Samples~/Templates/CommandTemplate.cs.txt`:

```csharp
#if AUTOMATION_ENABLED
using System.Collections;
using Bravestars.Automation;
namespace Automation.Game
{
    public sealed class OpenLevelCommand : AutomationCommand            // id "level.open"
    {
        public override string Id => "level.open";
        public override CommandParam[] Parameters => new[] { CommandParam.Int("level", "Level") };
        public override IEnumerator Execute(CommandContext ctx) { /* ... */ yield return ctx.WaitUntil(() => ..., 10, "level loaded"); }
    }
}
#endif
```

- `Execute` chỉ kết thúc khi trạng thái đã thật sự đạt; không throw, lỗi thì `ctx.Fail("lý do")`.
- Tham số chỉ `int`, `float`, `string`, `bool` (`CommandParam.*`), đọc bằng `ctx.Arg<T>` / `ctx.ArgOr<T>`.
- `CommandContext` kế thừa `AutomationContext` (`Fail`, `Failed`, `FailReason`, `Cancelled`, `Log`, `WaitSeconds`,
  `WaitFrames`, `WaitUntil`). Tool khác dựng context riêng trên cùng base (ví dụ `ScenarioContext` của PerfKit).

## Registry và chạy command

- `CommandRegistry.Build(toolBuiltins)`: command chung + command dựng sẵn của tool gọi nó + command của game. Editor
  tìm bằng reflection; player dùng `Automation.Generated.AutomationGeneratedRegistry` (`IGeneratedCommandRegistry`).
- File sinh tự cập nhật sau mỗi lần compile (menu `Tools/Automation/Regenerate Registry`); build bị chặn nếu file cũ.
  Không sửa tay `Assets/Automation/Generated/*`.
- Assembly tự đăng ký command trong code (ví dụ `PerfKit.Runtime` với `perf.*`) gắn
  `[assembly: SelfRegisteredCommands]` để reflection và codegen bỏ qua.
- `CommandExecutor` chạy command có timeout (sự kiện `Started`/`Finished`, `LogSink`, `StartStandalone`) trên
  `CoroutineDriver`.
- Editor cho package khác dùng lại: `ScriptingDefines`, `CodeGenUtil`, `AutomationPaths`,
  `GeneratedRegistryRecovery.Watch(path, emptySource)`.
