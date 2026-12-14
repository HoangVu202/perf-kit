using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bravestars.Automation
{
    /// <summary>Generic commands shipped with the package (app.*, scene.*, display.*, render.*, ads.*). They know nothing about any game.</summary>
    internal static class BuiltinCommands
    {
        public static IAutomationCommand[] Create() => new IAutomationCommand[]
        {
            new AppWaitCommand(),
            new AppWaitFramesCommand(),
            new AppGcCollectCommand(),
            new AppUnloadUnusedCommand(),
            new AppSetFpsCapCommand(),
            new AppSetQualityCommand(),
            new SceneLoadCommand(),
            new DisplaySetRenderScaleCommand(),
            new RenderListGroupsCommand(),
            new RenderHideGroupCommand(),
            new RenderSetCommand(),
            new RenderResetCommand(),
            new MaxDebuggerCommand(),
        };
    }

    internal sealed class AppWaitCommand : AutomationCommand
    {
        public override string Id => "app.wait";
        public override string Description => "Chờ một số giây (thời gian thực, không bị Time.timeScale ảnh hưởng).";
        public override CommandParam[] Parameters => new[] { CommandParam.Float("seconds", "Số giây chờ", 1f) };
        public override float DefaultTimeout => 3600f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            yield return ctx.WaitSeconds(Mathf.Max(0f, ctx.Arg<float>("seconds")));
        }
    }

    internal sealed class AppWaitFramesCommand : AutomationCommand
    {
        public override string Id => "app.wait_frames";
        public override string Description => "Chờ một số frame.";
        public override CommandParam[] Parameters => new[] { CommandParam.Int("frames", "Số frame chờ", 30) };
        public override float DefaultTimeout => 600f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            yield return ctx.WaitFrames(Mathf.Max(0, ctx.Arg<int>("frames")));
        }
    }

    internal sealed class AppGcCollectCommand : AutomationCommand
    {
        public override string Id => "app.gc_collect";
        public override string Description => "GC.Collect hai lần (kèm chờ finalizer) rồi chờ 1 frame. Dùng trước khi ghi mức memory.";

        public override IEnumerator Execute(CommandContext ctx)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            yield return null;
        }
    }

    internal sealed class AppUnloadUnusedCommand : AutomationCommand
    {
        public override string Id => "app.unload_unused";
        public override string Description => "Resources.UnloadUnusedAssets và chờ xong.";
        public override float DefaultTimeout => 60f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var operation = Resources.UnloadUnusedAssets();
            yield return ctx.WaitUntil(() => operation.isDone, 60f, "UnloadUnusedAssets");
        }
    }

    internal sealed class AppSetFpsCapCommand : AutomationCommand
    {
        public override string Id => "app.set_fps_cap";
        public override string Description => "Đặt Application.targetFrameRate (-1 = mặc định của nền tảng).";
        public override CommandParam[] Parameters => new[] { CommandParam.Int("fps", "FPS mục tiêu") };

        public override IEnumerator Execute(CommandContext ctx)
        {
            var fps = ctx.Arg<int>("fps");
            if (ctx.Failed)
                yield break;
            Application.targetFrameRate = fps;
            ctx.Log("targetFrameRate = " + fps);
            yield return null;
        }
    }

    internal sealed class AppSetQualityCommand : AutomationCommand
    {
        public override string Id => "app.set_quality";
        public override string Description => "Đổi Quality level (chỉ số trong QualitySettings.names).";
        public override CommandParam[] Parameters => new[] { CommandParam.Int("level", "Chỉ số quality level") };

        public override IEnumerator Execute(CommandContext ctx)
        {
            var level = ctx.Arg<int>("level");
            if (ctx.Failed)
                yield break;
            if (level < 0 || level >= QualitySettings.names.Length)
            {
                ctx.Fail("quality level " + level + " does not exist (0.." + (QualitySettings.names.Length - 1) + ")");
                yield break;
            }
            QualitySettings.SetQualityLevel(level, true);
            yield return null;
        }
    }

    internal sealed class SceneLoadCommand : AutomationCommand
    {
        public override string Id => "scene.load";
        public override string Description => "Load scene theo tên hoặc đường dẫn trong Build Settings, chờ load xong và thêm 1 frame.";
        public override CommandParam[] Parameters => new[]
        {
            CommandParam.String("scene", "Tên scene"),
            CommandParam.Bool("additive", "Load additive", false),
        };
        public override float DefaultTimeout => 60f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var scene = ctx.Arg<string>("scene");
            if (ctx.Failed)
                yield break;
            if (!Application.CanStreamedLevelBeLoaded(scene))
            {
                ctx.Fail("scene '" + scene + "' is not in the build");
                yield break;
            }

            var operation = SceneManager.LoadSceneAsync(scene, ctx.ArgOr("additive", false) ? LoadSceneMode.Additive : LoadSceneMode.Single);
            if (operation == null)
            {
                ctx.Fail("LoadSceneAsync returned null for '" + scene + "'");
                yield break;
            }
            yield return ctx.WaitUntil(() => operation.isDone, 60f, "scene " + scene);
            yield return null;
        }
    }
}
