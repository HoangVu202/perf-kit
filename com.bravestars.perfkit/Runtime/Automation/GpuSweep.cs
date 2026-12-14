using System.Collections;
using System.Collections.Generic;
using Bravestars.Automation;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Finds what the GPU spends its time on, in one build: on the current screen, measures a baseline, then switches one
    /// rendering feature off at a time (lower resolution, shadows, texture mips, depth texture, MSAA, then hides
    /// transparent objects, particles, UI, sprites, Spine, meshes, extra cameras and the most used shaders), each for
    /// <c>seconds</c>, and a baseline again at the end. Measured steps are named <c>gpu.&lt;variant&gt;</c>; the CLI ranks
    /// them against <c>gpu.baseline</c> / <c>gpu.baseline_end</c> (GPU busy % needs PerfKit Desktop reading gpubusy over
    /// adb). Helper steps (gpu_apply, gpu_settle, gpu_restore) are not ranked. Only switches features off: switching on
    /// something the build stripped can render wrongly.
    /// </summary>
    public static class GpuSweep
    {
        public const string StepPrefix = "gpu.";
        public const int MaxShaders = 8;

        public static readonly string[] RequiredCommands =
        {
            "app.wait", "render.reset", "render.list_groups", "render.hide_group", "render.set", "display.set_render_scale",
        };

        struct Variant
        {
            public string Name;
            public string Command;
            public (string key, object value)[] Args;
        }

        /// <param name="extraGroups">Game-specific render.hide_group groups (e.g. a layer) to try too, with their step name.</param>
        public static IEnumerator Run(ScenarioContext c, float seconds, IEnumerable<(string group, string name)> extraGroups = null)
        {
            yield return c.Step("gpu_restore", c.Run("render.reset"));
            yield return c.Step("gpu_list", c.Run("render.list_groups"));
            yield return c.Step(StepPrefix + "baseline", c.Run("app.wait", ("seconds", seconds)));

            // Built from what is on screen now, after the baseline (spawned objects settled).
            foreach (var v in Variants(extraGroups))
            {
                if (!c.ShouldContinue)
                    break;
                yield return c.Step("gpu_apply", c.Run(v.Command, v.Args));
                yield return c.Step("gpu_settle", c.Run("app.wait", ("seconds", 1f)));
                yield return c.Step(StepPrefix + v.Name, c.Run("app.wait", ("seconds", seconds)));
                yield return c.Step("gpu_restore", c.Run("render.reset"));
            }

            yield return c.Step("gpu_settle", c.Run("app.wait", ("seconds", 1f)));
            yield return c.Step(StepPrefix + "baseline_end", c.Run("app.wait", ("seconds", seconds)));
        }

        static List<Variant> Variants(IEnumerable<(string group, string name)> extraGroups)
        {
            var list = new List<Variant>
            {
                Cmd("scale_075", "display.set_render_scale", ("scale", 0.75f)),
                Cmd("scale_050", "display.set_render_scale", ("scale", 0.5f)),
            };

            var builtin = RenderInspect.IsBuiltinPipeline;
            if (builtin && QualitySettings.shadows != ShadowQuality.Disable)
                list.Add(Set("no_shadows", "shadows", "off"));
            if (QualitySettings.globalTextureMipmapLimit < 2)
                list.Add(Set("texture_mip2", "texture_mip", "2"));
            if (builtin && QualitySettings.antiAliasing > 1)
                list.Add(Set("no_msaa", "msaa", "0"));
            if (builtin && AnyDepthTexture())
                list.Add(Set("no_depth_texture", "depth_texture", "off"));

            foreach (var group in new[] { RenderInspect.Transparent, "particle", "ui", "sprite", "spine", "mesh" })
            {
                if (RenderInspect.Count(group) > 0)
                    list.Add(Hide("hide." + group, group));
            }
            foreach (var cam in RenderInspect.ExtraCameras())
                list.Add(Hide("hide.camera:" + cam.name, "camera:" + cam.name));

            var shaders = RenderInspect.VisibleShaders();
            for (var i = 0; i < shaders.Count && i < MaxShaders; i++)
                list.Add(Hide("hide.shader:" + shaders[i].Key, "shader:" + shaders[i].Key));

            if (extraGroups != null)
            {
                foreach (var (group, name) in extraGroups)
                {
                    // Skips what the automatic list already has (e.g. a game shader that is also among the most used).
                    if (!list.Exists(v => v.Name == "hide." + name) && RenderInspect.Count(group) > 0)
                        list.Add(Hide("hide." + name, group));
                }
            }
            return list;
        }

        static bool AnyDepthTexture()
        {
            foreach (var cam in Camera.allCameras)
            {
                if (cam.depthTextureMode != DepthTextureMode.None)
                    return true;
            }
            return false;
        }

        static Variant Cmd(string name, string command, params (string key, object value)[] args) =>
            new Variant { Name = name, Command = command, Args = args };

        static Variant Set(string name, string setting, string value) =>
            Cmd(name, "render.set", ("setting", setting), ("value", value));

        static Variant Hide(string name, string group) =>
            Cmd(name, "render.hide_group", ("group", group), ("hidden", true));
    }

    /// <summary>Generic GPU root-cause sweep on whatever screen is open when it starts. Ships with PerfKit.</summary>
    public sealed class GpuRootCauseScenario : PerfScenario
    {
        const float MeasureSeconds = 15f;

        public override string Id => "gpu_root_cause";
        public override string DisplayName => "Tìm nguyên nhân nghẽn GPU (màn hiện tại)";
        public override string Description =>
            "Mở sẵn màn cần đo (ví dụ một level nặng) rồi chạy, không chạm màn hình. Đo baseline, rồi lần lượt tắt từng thứ " +
            "mỗi thứ " + MeasureSeconds + " s: độ phân giải 75 % / 50 %, bóng đổ, texture mip, MSAA, depth texture, ẩn vật " +
            "trong suốt, particle, UI, sprite, Spine, mesh, camera phụ, từng shader dùng nhiều nhất; cuối cùng baseline lần " +
            "nữa. Kết nối PerfKit Desktop (đọc GPU bận qua adb) để report xếp hạng theo GPU bận %.";

        public override ScenarioOptions Options => new ScenarioOptions
        {
            DefaultDurationSeconds = 1200,
            WarmupSeconds = 3f,
            SettleFramesAtLoopEnd = 0,
            MaxLoops = 1,
            OnStepFailed = FailPolicy.Continue,
            RequiredCommands = GpuSweep.RequiredCommands,
        };

        public override IEnumerator Run(ScenarioContext c)
        {
            yield return c.Warmup();
            yield return GpuSweep.Run(c, MeasureSeconds);
            yield return c.Step("gpu_restore", c.Run("render.reset"));
        }
    }
}
