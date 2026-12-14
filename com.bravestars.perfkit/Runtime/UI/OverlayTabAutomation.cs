using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>Tab "Automation": pick a scenario (greyed with the reason when commands are missing), run single commands.</summary>
    internal sealed class OverlayTabAutomation : IPerfOverlayTab
    {
        readonly PerfKitServices services;
        readonly Dictionary<string, string[]> commandInputs = new Dictionary<string, string[]>();
        string durationText = "";
        string status;
        bool showCommands;

        public OverlayTabAutomation(PerfKitServices services)
        {
            this.services = services;
        }

        public string Title => "Automation";

        public void Draw(OverlayStyle style)
        {
            var runner = services.Scenarios;
            var registry = services.Registry;

            if (runner.IsRunning)
            {
                var ctx = runner.Context;
                GUILayout.Label(ctx.Scenario.DisplayName ?? ctx.Scenario.Id, style.Title);
                GUILayout.Label(
                    $"{ctx.Elapsed:0}/{ctx.DurationSeconds:0} s · vòng {ctx.LoopIndex} · step {ctx.CurrentStep ?? "-"}",
                    style.Status);
                if (GUILayout.Button("Dừng kịch bản", style.BigButton))
                    runner.Cancel();
                GUILayout.Space(8);
            }
            else if (!string.IsNullOrEmpty(runner.LastResult))
            {
                GUILayout.Label("Lần chạy trước: " + runner.LastResult, style.Small);
            }

            GUILayout.Label("Kịch bản (" + registry.Scenarios.Count + ")", style.Label);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Thời lượng (s, trống = mặc định)", style.Small);
            durationText = GUILayout.TextField(durationText, style.TextField, GUILayout.Width(100));
            GUILayout.EndHorizontal();

            if (registry.Scenarios.Count == 0)
                GUILayout.Label("Chưa có kịch bản. Tạo trong Assets/PerfKit/Scenarios (skill perfkit-authoring).", style.Small);

            foreach (var scenario in registry.Scenarios)
                DrawScenario(style, runner, scenario);

            if (!string.IsNullOrEmpty(status))
                GUILayout.Label(status, style.Reason);

            GUILayout.Space(10);
            showCommands = GUILayout.Toggle(showCommands, " Command (" + registry.Commands.Count + ")", style.Toggle);
            if (showCommands)
            {
                var standalone = services.Commands.Standalone;
                if (standalone != null)
                {
                    GUILayout.Label(standalone.CommandId + ": " + (!standalone.Done ? "đang chạy" : standalone.Failed ? "lỗi " + standalone.FailReason
                        : "xong " + (standalone.EndTime - standalone.StartTime).ToString("0.00", CultureInfo.InvariantCulture) + " s"),
                        standalone.Failed ? style.Reason : style.Small);
                }
                foreach (var command in registry.Commands)
                    DrawCommand(style, command);
            }

            GUILayout.Space(8);
            GUILayout.Label("Registry: " + registry.Source, style.Small);
            foreach (var error in registry.Errors)
                GUILayout.Label(error, style.Reason);
        }

        void DrawScenario(OverlayStyle style, ScenarioRunner runner, IPerfScenario scenario)
        {
            var missing = runner.MissingCommands(scenario);
            GUI.enabled = missing.Count == 0 && !runner.IsRunning;
            if (GUILayout.Button(scenario.DisplayName ?? scenario.Id, style.Button))
            {
                var seconds = float.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0f;
                status = runner.TryStart(scenario.Id, seconds, null, false, out var error) ? null : error;
            }
            GUI.enabled = true;

            var options = SafeOptions(scenario);
            GUILayout.Label(scenario.Id + " · " + (options?.DefaultDurationSeconds ?? 0) + " s · " + (scenario.Description ?? ""), style.Small);
            if (missing.Count > 0)
                GUILayout.Label("Thiếu command: " + string.Join(", ", missing), style.Reason);
            GUILayout.Space(4);
        }

        void DrawCommand(OverlayStyle style, IAutomationCommand command)
        {
            var parameters = command.Parameters ?? Array.Empty<CommandParam>();
            if (!commandInputs.TryGetValue(command.Id, out var inputs) || inputs.Length != parameters.Length)
            {
                inputs = new string[parameters.Length];
                for (var i = 0; i < parameters.Length; i++)
                    inputs[i] = parameters[i]?.DefaultValue != null ? Convert.ToString(parameters[i].DefaultValue, CultureInfo.InvariantCulture) : "";
                commandInputs[command.Id] = inputs;
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label(command.Id, style.Label);
            var busy = services.Commands.Standalone != null && !services.Commands.Standalone.Done;
            GUI.enabled = !busy && !services.Scenarios.IsRunning;
            if (GUILayout.Button("Chạy", style.Button, GUILayout.Width(90)))
                RunCommand(command, parameters, inputs);
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(command.Description))
                GUILayout.Label(command.Description, style.Small);
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (p == null)
                    continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label(p.Name + " (" + p.TypeName + (p.Required ? "" : ", tuỳ chọn") + ")", style.Small, GUILayout.Width(200));
                inputs[i] = GUILayout.TextField(inputs[i] ?? "", style.TextField);
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(4);
        }

        void RunCommand(IAutomationCommand command, CommandParam[] parameters, string[] inputs)
        {
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (p == null || string.IsNullOrEmpty(inputs[i]))
                    continue;
                if (!p.TryParse(inputs[i], out var value))
                {
                    status = command.Id + ": '" + p.Name + "' phải là " + p.TypeName;
                    return;
                }
                args[p.Name] = value;
            }
            status = services.Commands.StartStandalone(command.Id, args, null) ? null : "Đang có command khác chạy";
        }

        static ScenarioOptions SafeOptions(IPerfScenario scenario)
        {
            try { return scenario.Options; }
            catch (Exception) { return null; }
        }
    }
}
