using System.Collections;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>PerfKit commands (perf.*). They need the running services, so PerfKit registers them itself.</summary>
    internal static class PerfCommands
    {
        public static IAutomationCommand[] Create(PerfKitServices services) => new IAutomationCommand[]
        {
            new PerfSnapshotCommand(services),
            new PerfProfileCommand(services),
            new PerfScreenshotCommand(services),
            new PerfMarkCommand(services),
        };
    }

    internal abstract class PerfServicesCommand : AutomationCommand
    {
        protected PerfServicesCommand(PerfKitServices services)
        {
            Services = services;
        }

        protected PerfKitServices Services { get; }
    }

    internal sealed class PerfProfileCommand : PerfServicesCommand
    {
        public PerfProfileCommand(PerfKitServices services) : base(services) { }

        public override string Id => "perf.profile";
        public override string Description =>
            "Ghi Profiler ra file .raw trong thư mục profiler/ của phiên (Profiler → Load) trong N giây, kèm call stack của " +
            "từng GC.Alloc nếu bật (xem ai cấp phát). Cần development build trên máy. Frame lúc ghi bị loại khỏi thống kê. " +
            "Xong khi ghi xong.";
        public override CommandParam[] Parameters => new[]
        {
            CommandParam.Float("seconds", "Số giây ghi", 5f),
            CommandParam.String("label", "Tên gắn vào file", "manual"),
            CommandParam.Bool("alloc_callstacks", "Ghi call stack cho mỗi GC.Alloc", true),
        };
        public override float DefaultTimeout => 600f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var profiler = Services.Profiler;
            var seconds = ctx.ArgOr("seconds", 5f);
            if (!profiler.StartManual(ctx.ArgOr("label", "manual"), seconds, ctx.ArgOr("alloc_callstacks", true), out var error))
            {
                ctx.Fail(error);
                yield break;
            }
            while (profiler.Recording && !ctx.Cancelled)
                yield return null;
        }
    }

    internal sealed class PerfSnapshotCommand : PerfServicesCommand
    {
        public PerfSnapshotCommand(PerfKitServices services) : base(services) { }

        public override string Id => "perf.snapshot";
        public override string Description => "Chụp memory snapshot ngay (cần development build và bật module snapshot), chờ chụp xong.";
        public override CommandParam[] Parameters => new[]
        {
            CommandParam.String("reason", "Tên gắn vào file", "command"),
            CommandParam.Bool("optional", "Không chụp được (module tắt, hết lượt, thiếu dung lượng) thì chỉ ghi log, không báo lỗi", false),
        };
        public override float DefaultTimeout => 120f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var snapshots = Services.Snapshots;
            if (!snapshots.TryRequest(ctx.ArgOr("reason", "command"), SnapshotTiming.Immediate, CaptureDepth.Full, null, out var error))
            {
                if (ctx.ArgOr("optional", false))
                    ctx.Log("snapshot skipped: " + error);
                else
                    ctx.Fail(error);
                yield break;
            }
            yield return snapshots.RunDeferred();
        }
    }

    internal sealed class PerfScreenshotCommand : PerfServicesCommand
    {
        public PerfScreenshotCommand(PerfKitServices services) : base(services) { }

        public override string Id => "perf.screenshot";
        public override string Description => "Chụp ảnh màn hình vào screenshots/ của session.";
        public override CommandParam[] Parameters => new[] { CommandParam.String("reason", "Tên gắn vào file", "command") };

        public override IEnumerator Execute(CommandContext ctx)
        {
            if (!Services.Screenshots.TryCapture(ctx.ArgOr("reason", "command"), ignoreCooldown: true, out var error))
            {
                ctx.Fail(error);
                yield break;
            }
            yield return ctx.WaitUntil(() => !Services.Screenshots.Busy, 10f, "screenshot");
        }
    }

    internal sealed class PerfMarkCommand : PerfServicesCommand
    {
        public PerfMarkCommand(PerfKitServices services) : base(services) { }

        public override string Id => "perf.mark";
        public override string Description => "Ghi một mốc (event mark) vào events.jsonl.";
        public override CommandParam[] Parameters => new[] { CommandParam.String("label", "Tên mốc") };

        public override IEnumerator Execute(CommandContext ctx)
        {
            var label = ctx.Arg<string>("label");
            if (!ctx.Failed)
                Services.Mark(label);
            yield break;
        }
    }
}
