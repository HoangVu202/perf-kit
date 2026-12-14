// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
namespace Bravestars.Perf
{
    /// <summary>
    /// Main-thread time split by what the PlayerLoop was doing. Each category is the sum of its marker groups; a
    /// group is a list of alternative marker names (first available wins), so a parent and its child are never both
    /// counted. Markers only record in development builds. "Other" (not stored) = main thread − every category
    /// except <see cref="Gc"/>, which runs nested inside the others.
    /// </summary>
    public static class CpuCategories
    {
        public sealed class Category
        {
            public readonly string Id;
            /// <summary>frames.csv column.</summary>
            public readonly string Column;
            public readonly string Label;
            public readonly string[][] Groups;

            public Category(string id, string label, params string[][] groups)
            {
                Id = id;
                Column = "cpu_" + id + "_ms";
                Label = label;
                Groups = groups;
            }
        }

        public const int Scripts = 0;
        public const int Rendering = 1;
        public const int Ui = 2;
        public const int Physics = 3;
        public const int Animation = 4;
        public const int Loading = 5;
        public const int Wait = 6;
        public const int Gc = 7;
        /// <summary>Editor work on the main thread while in Play mode (repaint, inspectors, VSync wait). 0 in players.</summary>
        public const int Editor = 8;

        public static readonly Category[] All =
        {
            new Category("scripts", "Scripts (Update, LateUpdate, coroutine, tween, Spine)",
                new[] { "Update.ScriptRunBehaviourUpdate" },
                new[] { "PreLateUpdate.ScriptRunBehaviourLateUpdate" },
                new[] { "FixedUpdate.ScriptRunBehaviourFixedUpdate" },
                new[] { "Update.ScriptRunDelayedDynamicFrameRate" },
                new[] { "PostLateUpdate.ScriptRunDelayedDynamicFrameRate" },
                new[] { "FixedUpdate.ScriptRunDelayedFixedFrameRate" },
                new[] { "Update.ScriptRunDelayedTasks" },
                new[] { "EarlyUpdate.ScriptRunDelayedStartupFrame" }),
            new Category("render", "Rendering (camera, renderer)",
                new[] { "PostLateUpdate.FinishFrameRendering", "Camera.Render" },
                new[] { "PostLateUpdate.UpdateAllRenderers" },
                new[] { "PostLateUpdate.UpdateAllSkinnedMeshes" }),
            new Category("ui", "UI (Canvas)",
                new[] { "PostLateUpdate.PlayerUpdateCanvases" },
                new[] { "PostLateUpdate.PlayerEmitCanvasGeometry", "UGUI.Rendering.UpdateBatches" },
                new[] { "PostLateUpdate.UpdateRectTransform" }),
            new Category("physics", "Physics",
                new[] { "FixedUpdate.PhysicsFixedUpdate" },
                new[] { "FixedUpdate.Physics2DFixedUpdate" },
                new[] { "PreUpdate.PhysicsUpdate" },
                new[] { "PreUpdate.Physics2DUpdate" },
                new[] { "PreLateUpdate.PhysicsLateUpdate" },
                new[] { "PreLateUpdate.Physics2DLateUpdate" }),
            new Category("anim", "Animator, particle",
                new[] { "PreLateUpdate.DirectorUpdateAnimationBegin" },
                new[] { "PreLateUpdate.DirectorUpdateAnimationEnd" },
                new[] { "PreLateUpdate.LegacyAnimationUpdate" },
                new[] { "PreLateUpdate.ParticleSystemBeginUpdateAll" },
                new[] { "PostLateUpdate.ParticleSystemEndUpdateAll" }),
            new Category("loading", "Loading (scene, asset)",
                new[] { "EarlyUpdate.UpdatePreloading", "Loading.UpdatePreloading" }),
            new Category("wait", "Chờ VSync / target FPS / GPU",
                new[] { "TimeUpdate.WaitForLastPresentationAndUpdateTime", "WaitForTargetFPS" },
                // Separate waits, not alternatives of the above: the main thread blocked until the render thread (and so
                // the GPU) is done with an earlier frame. Large when GPU-bound.
                new[] { "Gfx.WaitForPresentOnGfxThread" },
                new[] { "Gfx.WaitForRenderThread" }),
            new Category("gc", "GC.Collect (nằm trong các mục khác)",
                new[] { "GC.Collect" }),
            // Appended last: frames.csv columns follow this order and are only ever appended.
            new Category("editor", "Editor (chỉ khi đo trong Unity Editor)",
                new[] { "EditorLoop" }),
        };

        public static int Count => All.Length;
    }
}
