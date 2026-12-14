using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bravestars.Automation
{
    /// <summary>
    /// What is drawn right now and what the render.* commands changed, so one build can switch rendering features off
    /// at runtime (to find what costs the GPU) and put everything back with <see cref="ResetAll"/>. Test only.
    /// </summary>
    public static class RenderInspect
    {
        public const string Transparent = "transparent";
        public const int TransparentQueue = 3000;

        static readonly Dictionary<string, List<Behaviour>> HiddenBehaviours = new Dictionary<string, List<Behaviour>>();
        static readonly Dictionary<string, List<Renderer>> HiddenRenderers = new Dictionary<string, List<Renderer>>();
        /// <summary>Setting name → how to put back the value it had before the first render.set.</summary>
        static readonly Dictionary<string, Action> Restores = new Dictionary<string, Action>();
        static bool resolutionChanged;

        /// <summary>True for the Built-in Render Pipeline, where QualitySettings shadows / MSAA and camera depth textures apply.</summary>
        public static bool IsBuiltinPipeline => GraphicsSettings.currentRenderPipeline == null;

        public static bool IsHidden(string group) => HiddenRenderers.ContainsKey(group);

        // ---- groups ----------------------------------------------------------------------------------------------

        /// <summary>Renderers the camera draws now (enabled and visible).</summary>
        public static List<Renderer> VisibleRenderers()
        {
            var list = new List<Renderer>();
            foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (r.enabled && r.isVisible)
                    list.Add(r);
            }
            return list;
        }

        /// <summary>Enabled cameras other than Camera.main, by name: camera:&lt;name&gt; targets.</summary>
        public static List<Camera> ExtraCameras()
        {
            var main = Camera.main;
            var list = new List<Camera>();
            foreach (var cam in Camera.allCameras)
            {
                if (cam != main && cam.enabled)
                    list.Add(cam);
            }
            return list;
        }

        /// <summary>Shader names of the visible renderers, most renderers first.</summary>
        public static List<KeyValuePair<string, int>> VisibleShaders()
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var r in VisibleRenderers())
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null || !seen.Add(m.shader.name))
                        continue;
                    counts.TryGetValue(m.shader.name, out var n);
                    counts[m.shader.name] = n + 1;
                }
            }
            var list = new List<KeyValuePair<string, int>>(counts);
            list.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            return list;
        }

        /// <summary>How many objects a group would hide now (root canvases for ui, cameras for camera:*).</summary>
        public static int Count(string group)
        {
            if (group == "ui")
                return RootCanvases().Count;
            if (group.StartsWith("camera:", StringComparison.Ordinal))
                return MatchCameras(group).Count;
            var match = Matcher(group);
            if (match == null)
                return 0;
            var n = 0;
            foreach (var r in VisibleRenderers())
            {
                if (match(r))
                    n++;
            }
            return n;
        }

        /// <summary>Hides a group. Returns null on success, else why it could not.</summary>
        public static string Hide(string group, out int hidden)
        {
            hidden = 0;
            if (group == "all")
                return "group 'all' chỉ dùng để hiện lại (hidden=false)";
            if (HiddenRenderers.ContainsKey(group))
                return "nhóm " + group + " đang ẩn rồi";

            var renderers = new List<Renderer>();
            var behaviours = new List<Behaviour>();
            if (group == "ui")
            {
                behaviours.AddRange(RootCanvases());
            }
            else if (group.StartsWith("camera:", StringComparison.Ordinal))
            {
                var cams = MatchCameras(group);
                if (cams.Count == 0)
                    return "không có camera đang bật khớp " + group;
                behaviours.AddRange(cams);
            }
            else
            {
                var match = Matcher(group);
                if (match == null)
                    return "group không hợp lệ: " + group;
                foreach (var r in VisibleRenderers())
                {
                    if (match(r))
                        renderers.Add(r);
                }
            }

            foreach (var r in renderers)
                r.enabled = false;
            foreach (var b in behaviours)
                b.enabled = false;
            HiddenRenderers[group] = renderers;
            HiddenBehaviours[group] = behaviours;
            hidden = renderers.Count + behaviours.Count;
            return null;
        }

        /// <summary>Shows again what <see cref="Hide"/> hid for one group, or for every group with "all".</summary>
        public static int Show(string group)
        {
            var restored = 0;
            foreach (var key in new List<string>(HiddenRenderers.Keys))
            {
                if (group != "all" && key != group)
                    continue;
                foreach (var r in HiddenRenderers[key])
                    if (r != null) { r.enabled = true; restored++; }
                foreach (var b in HiddenBehaviours[key])
                    if (b != null) { b.enabled = true; restored++; }
                HiddenRenderers.Remove(key);
                HiddenBehaviours.Remove(key);
            }
            return restored;
        }

        static List<Canvas> RootCanvases()
        {
            var list = new List<Canvas>();
            foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (canvas.isRootCanvas && canvas.enabled)
                    list.Add(canvas);
            }
            return list;
        }

        static List<Camera> MatchCameras(string group)
        {
            var name = group.Substring("camera:".Length);
            if (name == "extra")
                return ExtraCameras();
            var list = new List<Camera>();
            foreach (var cam in Camera.allCameras)
            {
                if (cam.enabled && cam.name == name)
                    list.Add(cam);
            }
            return list;
        }

        static Func<Renderer, bool> Matcher(string group)
        {
            const string shaderPrefix = "shader:";
            const string layerPrefix = "layer:";
            if (group.StartsWith(shaderPrefix, StringComparison.Ordinal))
            {
                var shaderName = group.Substring(shaderPrefix.Length);
                return r => UsesShader(r, shaderName);
            }
            if (group.StartsWith(layerPrefix, StringComparison.Ordinal))
            {
                var layer = LayerMask.NameToLayer(group.Substring(layerPrefix.Length));
                return layer < 0 ? null : (Func<Renderer, bool>)(r => r.gameObject.layer == layer);
            }
            switch (group)
            {
                case "particle": return r => r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer;
                case "sprite": return r => r is SpriteRenderer;
                case "spine": return IsSpine;
                case "mesh": return r => (r is MeshRenderer || r is SkinnedMeshRenderer) && !IsSpine(r);
                case Transparent: return IsTransparent;
                default: return null;
            }
        }

        static bool UsesShader(Renderer r, string shaderName)
        {
            foreach (var m in r.sharedMaterials)
            {
                if (m != null && m.shader != null && m.shader.name == shaderName)
                    return true;
            }
            return false;
        }

        /// <summary>Drawn in the transparent queue (blended, so every layer is shaded again: overdraw).</summary>
        public static bool IsTransparent(Renderer r)
        {
            foreach (var m in r.sharedMaterials)
            {
                if (m != null && m.renderQueue >= TransparentQueue)
                    return true;
            }
            return false;
        }

        /// <summary>Spine draws through a MeshRenderer driven by SkeletonRenderer (or a subclass such as SkeletonAnimation).</summary>
        public static bool IsSpine(Renderer r)
        {
            if (!(r is MeshRenderer))
                return false;
            foreach (var b in r.GetComponents<MonoBehaviour>())
            {
                for (var t = b != null ? b.GetType() : null; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                {
                    if (t.Name == "SkeletonRenderer")
                        return true;
                }
            }
            return false;
        }

        // ---- settings --------------------------------------------------------------------------------------------

        public static readonly string[] SettingNames =
        {
            "shadows", "shadow_distance", "texture_mip", "msaa", "lod_bias", "max_lod", "pixel_lights", "anisotropic",
            "soft_particles", "depth_texture",
        };

        /// <summary>Changes one rendering setting. Returns null on success, else why it could not.</summary>
        public static string Set(string setting, string value, out string applied)
        {
            applied = null;
            var builtinOnly = setting == "shadows" || setting == "shadow_distance" || setting == "msaa" || setting == "pixel_lights"
                              || setting == "soft_particles" || setting == "depth_texture";
            if (builtinOnly && !IsBuiltinPipeline)
                return setting + " chỉ có tác dụng với Built-in Render Pipeline (project đang dùng " + GraphicsSettings.currentRenderPipeline.GetType().Name + ")";

            var inv = CultureInfo.InvariantCulture;
            switch (setting)
            {
                case "shadows":
                {
                    ShadowQuality q;
                    switch (value)
                    {
                        case "off": q = ShadowQuality.Disable; break;
                        case "hard": q = ShadowQuality.HardOnly; break;
                        case "all": q = ShadowQuality.All; break;
                        default: return "shadows: off | hard | all";
                    }
                    Remember(setting, QualitySettings.shadows, v => QualitySettings.shadows = v);
                    QualitySettings.shadows = q;
                    applied = q.ToString();
                    return null;
                }
                case "shadow_distance":
                    return SetFloat(setting, value, 0f, 1000f, () => QualitySettings.shadowDistance, v => QualitySettings.shadowDistance = v, out applied);
                case "texture_mip":
                    return SetInt(setting, value, 0, 3, () => QualitySettings.globalTextureMipmapLimit, v => QualitySettings.globalTextureMipmapLimit = v, out applied);
                case "msaa":
                {
                    if (!int.TryParse(value, NumberStyles.Integer, inv, out var samples) || (samples != 0 && samples != 2 && samples != 4 && samples != 8))
                        return "msaa: 0 | 2 | 4 | 8";
                    Remember(setting, QualitySettings.antiAliasing, v => QualitySettings.antiAliasing = v);
                    QualitySettings.antiAliasing = samples;
                    applied = samples.ToString(inv);
                    return null;
                }
                case "lod_bias":
                    return SetFloat(setting, value, 0.1f, 10f, () => QualitySettings.lodBias, v => QualitySettings.lodBias = v, out applied);
                case "max_lod":
                    return SetInt(setting, value, 0, 7, () => QualitySettings.maximumLODLevel, v => QualitySettings.maximumLODLevel = v, out applied);
                case "pixel_lights":
                    return SetInt(setting, value, 0, 8, () => QualitySettings.pixelLightCount, v => QualitySettings.pixelLightCount = v, out applied);
                case "anisotropic":
                {
                    AnisotropicFiltering a;
                    switch (value)
                    {
                        case "off": a = AnisotropicFiltering.Disable; break;
                        case "on": a = AnisotropicFiltering.Enable; break;
                        case "forced": a = AnisotropicFiltering.ForceEnable; break;
                        default: return "anisotropic: off | on | forced";
                    }
                    Remember(setting, QualitySettings.anisotropicFiltering, v => QualitySettings.anisotropicFiltering = v);
                    QualitySettings.anisotropicFiltering = a;
                    applied = a.ToString();
                    return null;
                }
                case "soft_particles":
                {
                    if (value != "on" && value != "off")
                        return "soft_particles: on | off";
                    Remember(setting, QualitySettings.softParticles, v => QualitySettings.softParticles = v);
                    QualitySettings.softParticles = value == "on";
                    applied = value;
                    return null;
                }
                case "depth_texture":
                {
                    if (value != "off")
                        return "depth_texture: off (chỉ tắt được; bật lại bằng render.reset)";
                    var changed = 0;
                    foreach (var cam in Camera.allCameras)
                    {
                        if (cam.depthTextureMode == DepthTextureMode.None)
                            continue;
                        var camera = cam;
                        var mode = cam.depthTextureMode;
                        Restores["depth_texture:" + cam.GetInstanceID()] = () => { if (camera != null) camera.depthTextureMode = mode; };
                        cam.depthTextureMode = DepthTextureMode.None;
                        changed++;
                    }
                    applied = changed + " camera";
                    return null;
                }
                default:
                    return "setting không hợp lệ: " + setting + " (" + string.Join(", ", SettingNames) + ")";
            }
        }

        static void Remember<T>(string key, T original, Action<T> restore)
        {
            if (!Restores.ContainsKey(key))
                Restores[key] = () => restore(original);
        }

        static string SetFloat(string key, string value, float min, float max, Func<float> get, Action<float> set, out string applied)
        {
            applied = null;
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < min || v > max)
                return key + ": số trong " + min.ToString(CultureInfo.InvariantCulture) + " .. " + max.ToString(CultureInfo.InvariantCulture);
            Remember(key, get(), set);
            set(v);
            applied = v.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        static string SetInt(string key, string value, int min, int max, Func<int> get, Action<int> set, out string applied)
        {
            applied = null;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < min || v > max)
                return key + ": số nguyên trong " + min + " .. " + max;
            Remember(key, get(), set);
            set(v);
            applied = v.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        // ---- resolution ------------------------------------------------------------------------------------------

        /// <summary>Renders the whole game at scale × the panel resolution. Returns the target size.</summary>
        public static Vector2Int SetRenderScale(float scale)
        {
            var width = Mathf.RoundToInt(Display.main.systemWidth * scale);
            var height = Mathf.RoundToInt(Display.main.systemHeight * scale);
            // keep the refresh rate the game chose (e.g. 60 Hz on a 90 Hz panel), so the sweep measures at the same pacing
            Screen.SetResolution(width, height, FullScreenMode.FullScreenWindow, Screen.currentResolution.refreshRateRatio);
            resolutionChanged = !Mathf.Approximately(scale, 1f);
            return new Vector2Int(width, height);
        }

        // ---- reset / describe ------------------------------------------------------------------------------------

        /// <summary>Shows every hidden group, restores every changed setting and the full resolution. Returns what it did.</summary>
        public static string ResetAll(out Vector2Int? resolution)
        {
            var shown = Show("all");
            var settings = Restores.Count;
            foreach (var restore in Restores.Values)
                restore();
            Restores.Clear();
            resolution = null;
            if (resolutionChanged)
                resolution = SetRenderScale(1f);
            return "hiện lại " + shown + " đối tượng, trả " + settings + " cài đặt" + (resolution != null ? ", độ phân giải gốc" : "");
        }

        /// <summary>Visible renderers by kind and shader, cameras, layers and the current quality settings.</summary>
        public static string Describe()
        {
            var visible = VisibleRenderers();
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var layers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var transparent = 0;
            foreach (var r in visible)
            {
                var kind = IsSpine(r) ? "spine" : r.GetType().Name;
                var shader = r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "-";
                Increment(counts, kind + " · " + shader);
                Increment(layers, LayerMask.LayerToName(r.gameObject.layer));
                if (IsTransparent(r))
                    transparent++;
            }

            var sb = new StringBuilder();
            sb.Append("renderer: ");
            foreach (var pair in counts)
                sb.Append(pair.Value).Append("× ").Append(pair.Key).Append("; ");
            sb.Append("| transparent: ").Append(transparent).Append(" | layer: ");
            foreach (var pair in layers)
                sb.Append(pair.Key).Append(' ').Append(pair.Value).Append("; ");
            sb.Append("| camera: ");
            foreach (var cam in Camera.allCameras)
            {
                sb.Append(cam.name).Append(cam == Camera.main ? " (main" : " (").Append(" depth ").Append(cam.depth.ToString(CultureInfo.InvariantCulture))
                  .Append(", clear ").Append(cam.clearFlags).Append(cam.targetTexture != null ? ", RT" : "")
                  .Append(cam.depthTextureMode != DepthTextureMode.None ? ", depthTexture " + cam.depthTextureMode : "").Append("); ");
            }
            sb.Append("| ui canvas: ").Append(RootCanvases().Count);
            sb.Append(" | pipeline: ").Append(IsBuiltinPipeline ? "Built-in" : GraphicsSettings.currentRenderPipeline.GetType().Name);
            sb.Append(" | quality ").Append(QualitySettings.names[QualitySettings.GetQualityLevel()])
              .Append(": shadows ").Append(QualitySettings.shadows)
              .Append(", shadowDistance ").Append(QualitySettings.shadowDistance.ToString(CultureInfo.InvariantCulture))
              .Append(", msaa ").Append(QualitySettings.antiAliasing)
              .Append(", textureMip ").Append(QualitySettings.globalTextureMipmapLimit)
              .Append(", lodBias ").Append(QualitySettings.lodBias.ToString(CultureInfo.InvariantCulture))
              .Append(", pixelLights ").Append(QualitySettings.pixelLightCount)
              .Append(" | screen ").Append(Screen.width).Append('x').Append(Screen.height)
              .Append(" / panel ").Append(Display.main.systemWidth).Append('x').Append(Display.main.systemHeight);
            return sb.ToString();
        }

        static void Increment(SortedDictionary<string, int> counts, string key)
        {
            counts.TryGetValue(key, out var n);
            counts[key] = n + 1;
        }
    }

    /// <summary>Renders the whole game (3D and UI) at a fraction of the panel resolution, to see how much the GPU gains.</summary>
    internal sealed class DisplaySetRenderScaleCommand : AutomationCommand
    {
        public override string Id => "display.set_render_scale";
        public override string Description =>
            "Render toàn bộ game (3D + UI) ở scale × độ phân giải màn hình (Screen.SetResolution), 1 = gốc. Giữ đến khi " +
            "app khởi động lại hoặc render.reset. Xong khi Screen.width/height đã đổi.";
        public override CommandParam[] Parameters => new[] { CommandParam.Float("scale", "0.5 .. 1, tỉ lệ mỗi cạnh") };
        public override float DefaultTimeout => 10f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            var scale = ctx.Arg<float>("scale");
            if (ctx.Failed)
                yield break;
            if (scale < 0.5f || scale > 1f)
            {
                ctx.Fail("scale must be in 0.5 .. 1 (got " + scale + ")");
                yield break;
            }

            var size = RenderInspect.SetRenderScale(scale);
            yield return ctx.WaitUntil(() => Screen.width == size.x && Screen.height == size.y, 5f, "screen " + size.x + "x" + size.y);
            if (!ctx.Failed)
                ctx.Log("render " + size.x + "x" + size.y + " (màn hình " + Display.main.systemWidth + "x" + Display.main.systemHeight + ", scale " + scale + ")");
        }
    }

    /// <summary>Hides (or shows again) one group of renderers, to see how much GPU time each group costs.</summary>
    internal sealed class RenderHideGroupCommand : AutomationCommand
    {
        public override string Id => "render.hide_group";
        public override string Description =>
            "Ẩn / hiện lại một nhóm để đo GPU tốn bao nhiêu cho nhóm đó. group: particle, sprite, spine, mesh " +
            "(MeshRenderer / SkinnedMeshRenderer khác), transparent (material queue ≥ 3000), ui (Canvas gốc), " +
            "shader:<tên shader>, layer:<tên layer>, camera:<tên camera> hoặc camera:extra (mọi camera trừ Camera.main), " +
            "all (chỉ để hiện lại). Chỉ ẩn những gì đang hiện lúc chạy; vật sinh ra sau vẫn hiện. Xong sau 2 frame.";
        public override CommandParam[] Parameters => new[]
        {
            CommandParam.String("group", "particle | sprite | spine | mesh | transparent | ui | shader:<tên> | layer:<tên> | camera:<tên>|extra | all"),
            CommandParam.Bool("hidden", "true = ẩn, false = hiện lại"),
        };

        public override IEnumerator Execute(CommandContext ctx)
        {
            var group = ctx.Arg<string>("group");
            var hidden = ctx.Arg<bool>("hidden");
            if (ctx.Failed)
                yield break;
            group = group.Trim();

            if (!hidden)
            {
                ctx.Log("hiện lại " + group + ": " + RenderInspect.Show(group) + " đối tượng");
                yield return ctx.WaitFrames(2);
                yield break;
            }

            var error = RenderInspect.Hide(group, out var count);
            if (error != null)
            {
                ctx.Fail(error);
                yield break;
            }
            ctx.Log("ẩn " + group + ": " + count + " đối tượng");
            yield return ctx.WaitFrames(2);
        }
    }

    /// <summary>Logs what is visible: which render.hide_group groups exist, cameras and quality settings.</summary>
    internal sealed class RenderListGroupsCommand : AutomationCommand
    {
        public override string Id => "render.list_groups";
        public override string Description =>
            "Ghi log renderer đang hiện (gộp theo loại và shader), số vật trong suốt, layer, camera, Canvas, pipeline và " +
            "cài đặt Quality hiện tại, để biết nhóm nào có thể ẩn bằng render.hide_group và cài đặt nào đổi được bằng render.set.";

        public override IEnumerator Execute(CommandContext ctx)
        {
            ctx.Log(RenderInspect.Describe());
            yield return null;
        }
    }

    /// <summary>Changes one rendering setting at runtime; render.reset puts it back.</summary>
    internal sealed class RenderSetCommand : AutomationCommand
    {
        public override string Id => "render.set";
        public override string Description =>
            "Đổi một cài đặt render lúc đang chạy để đo GPU (render.reset trả lại giá trị cũ). setting: shadows (off|hard|all), " +
            "shadow_distance (số), texture_mip (0..3, bỏ bớt mip lớn nhất = texture nhỏ hơn), msaa (0|2|4|8), lod_bias, " +
            "max_lod, pixel_lights, anisotropic (off|on|forced), soft_particles (on|off), depth_texture (off: tắt depth " +
            "texture của mọi camera). shadows / shadow_distance / msaa / pixel_lights / soft_particles / depth_texture chỉ " +
            "có tác dụng với Built-in. Nên chỉ tắt bớt: bật thêm tính năng mà bản build đã bỏ shader variant có thể vẽ sai.";
        public override CommandParam[] Parameters => new[]
        {
            CommandParam.String("setting", string.Join(" | ", RenderInspect.SettingNames)),
            CommandParam.String("value", "giá trị mới"),
        };

        public override IEnumerator Execute(CommandContext ctx)
        {
            var setting = ctx.Arg<string>("setting");
            var value = ctx.Arg<string>("value");
            if (ctx.Failed)
                yield break;
            var error = RenderInspect.Set(setting.Trim(), value.Trim(), out var applied);
            if (error != null)
            {
                ctx.Fail(error);
                yield break;
            }
            ctx.Log(setting + " = " + applied);
            yield return ctx.WaitFrames(2);
        }
    }

    /// <summary>Undoes every render.* change: hidden groups, settings and the render scale.</summary>
    internal sealed class RenderResetCommand : AutomationCommand
    {
        public override string Id => "render.reset";
        public override string Description =>
            "Trả lại mọi thứ các lệnh render.* đã đổi: hiện lại các nhóm đã ẩn, trả cài đặt render.set, về độ phân giải gốc.";
        public override float DefaultTimeout => 10f;

        public override IEnumerator Execute(CommandContext ctx)
        {
            ctx.Log(RenderInspect.ResetAll(out var resolution));
            if (resolution is { } size)
                yield return ctx.WaitUntil(() => Screen.width == size.x && Screen.height == size.y, 5f, "screen " + size.x + "x" + size.y);
            yield return ctx.WaitFrames(2);
        }
    }
}
