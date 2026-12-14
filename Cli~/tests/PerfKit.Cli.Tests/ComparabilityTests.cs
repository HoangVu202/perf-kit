using PerfKit.Cli.Analysis;
using PerfKit.Cli.Compare;
using Xunit;

namespace PerfKit.Cli.Tests;

public class ComparabilityTests
{
    private static AnalysisResult Make(Action<AnalysisResult>? tweak = null)
    {
        var r = new AnalysisResult();
        r.Session.DeviceModel = "SM-A055F";
        r.Session.Platform = "Android";
        r.Session.ScenarioId = "level3";
        r.Session.ScenarioResult = "completed";
        r.Session.ScriptingBackend = "IL2CPP";
        r.Session.TargetFrameRate = 60;
        r.Session.ApiLevel = 34;
        r.Session.DurationSeconds = 100;
        r.Session.Version = "1.0";
        tweak?.Invoke(r);
        return r;
    }

    private static ComparabilityResult Check(Action<AnalysisResult>? b, Action<AnalysisResult>? c) =>
        Comparability.Check(Make(b), Make(c));

    private static void Has(ComparabilityResult res, string code, ComparabilityLevel level)
    {
        var reason = Assert.Single(res.Reasons, x => x.Code == code);
        Assert.Equal(level, reason.Level);
        Assert.False(string.IsNullOrWhiteSpace(reason.Message));
    }

    [Fact]
    public void Identical_IsOk()
    {
        var res = Check(null, null);
        Assert.Equal(ComparabilityLevel.Ok, res.Level);
        Assert.Empty(res.Reasons);
        Assert.False(res.IsManual);
    }

    [Fact]
    public void DeviceModel_Blocked()
    {
        var res = Check(null, r => r.Session.DeviceModel = "SM-S918B");
        Assert.Equal(ComparabilityLevel.Blocked, res.Level);
        Has(res, "device_model", ComparabilityLevel.Blocked);
        Assert.Contains("SM-A055F", res.Reasons[0].Message);
        Assert.Contains("SM-S918B", res.Reasons[0].Message);
    }

    [Fact]
    public void Platform_Blocked() =>
        Has(Check(null, r => r.Session.Platform = "iOS"), "platform", ComparabilityLevel.Blocked);

    [Fact]
    public void Scenario_Blocked() =>
        Has(Check(null, r => r.Session.ScenarioId = "other"), "scenario", ComparabilityLevel.Blocked);

    [Fact]
    public void BuildType_Blocked() =>
        Has(Check(null, r => r.Session.IsDevelopmentBuild = true), "build_type", ComparabilityLevel.Blocked);

    [Fact]
    public void Editor_Blocked_EitherSide()
    {
        Has(Check(r => r.Session.IsEditor = true, null), "editor", ComparabilityLevel.Blocked);
        Has(Check(null, r => r.Session.IsEditor = true), "editor", ComparabilityLevel.Blocked);
    }

    [Fact]
    public void ScriptingBackend_Blocked() =>
        Has(Check(null, r => r.Session.ScriptingBackend = "Mono"), "scripting_backend", ComparabilityLevel.Blocked);

    [Fact]
    public void TargetFps_Blocked() =>
        Has(Check(null, r => r.Session.TargetFrameRate = 30), "target_fps", ComparabilityLevel.Blocked);

    [Fact]
    public void ScenarioAborted_Blocked_EitherSide()
    {
        Has(Check(r => r.Session.ScenarioResult = "aborted", null), "scenario_aborted", ComparabilityLevel.Blocked);
        Has(Check(null, r => r.Session.ScenarioResult = "aborted"), "scenario_aborted", ComparabilityLevel.Blocked);
    }

    [Fact]
    public void Manual_BothNullScenario_IsCaution()
    {
        void M(AnalysisResult r) { r.Session.ScenarioId = null; r.Session.ScenarioResult = null; }
        var res = Check(M, M);
        Has(res, "manual", ComparabilityLevel.Caution);
        Assert.True(res.IsManual);
    }

    [Fact]
    public void ManualVsManual_IsCautionNotBlocked()
    {
        void M(AnalysisResult r) { r.Session.ScenarioId = null; r.Session.ScenarioResult = null; }
        var res = Check(M, M);
        Assert.Equal(ComparabilityLevel.Caution, res.Level);
        Assert.DoesNotContain(res.Reasons, x => x.Code == "scenario");
    }

    [Fact]
    public void ManualVsScenario_IsBlocked()
    {
        var res = Check(r => { r.Session.ScenarioId = null; r.Session.ScenarioResult = null; }, null);
        Assert.Equal(ComparabilityLevel.Blocked, res.Level);
        Has(res, "scenario", ComparabilityLevel.Blocked);
        Assert.False(res.IsManual);
    }

    [Fact]
    public void ScenarioResultNullOnManual_DoesNotBlock()
    {
        void M(AnalysisResult r) { r.Session.ScenarioId = null; r.Session.ScenarioResult = null; }
        Assert.NotEqual(ComparabilityLevel.Blocked, Check(M, M).Level);
    }

    [Fact]
    public void ThermalStatus_Caution() =>
        Has(Check(r => r.Thermal = new ThermalStats { MaxStatus = 0 }, r => r.Thermal = new ThermalStats { MaxStatus = 2 }),
            "thermal_status", ComparabilityLevel.Caution);

    [Fact]
    public void BatteryDelta3_IsOk_3point1_IsCaution()
    {
        static Action<AnalysisResult> Bat(double c) => r => r.Thermal = new ThermalStats { BatteryStartC = c };
        var ok = Check(Bat(20), Bat(23));
        Assert.DoesNotContain(ok.Reasons, x => x.Code == "battery_start");
        Has(Check(Bat(20), Bat(23.1)), "battery_start", ComparabilityLevel.Caution);
    }

    [Fact]
    public void Duration_Caution_Over20Percent()
    {
        Assert.DoesNotContain(Check(null, r => r.Session.DurationSeconds = 120).Reasons, x => x.Code == "duration");
        Has(Check(null, r => r.Session.DurationSeconds = 121), "duration", ComparabilityLevel.Caution);
    }

    [Fact]
    public void ApiLevel_Caution() =>
        Has(Check(null, r => r.Session.ApiLevel = 33), "api_level", ComparabilityLevel.Caution);

    [Fact]
    public void VersionDiff_IsOkWithNote()
    {
        var res = Check(null, r => r.Session.Version = "1.1");
        Assert.Equal(ComparabilityLevel.Ok, res.Level);
        var reason = Assert.Single(res.Reasons);
        Assert.Equal("version", reason.Code);
        Assert.Equal(ComparabilityLevel.Ok, reason.Level);
        Assert.Equal("Khác version — trường hợp trước/sau sửa", reason.Message);
    }

    [Fact]
    public void MissingOnBothSides_NeverTriggers()
    {
        void N(AnalysisResult r)
        {
            r.Session.DeviceModel = null; r.Session.Platform = null; r.Session.ScriptingBackend = null;
            r.Session.TargetFrameRate = null; r.Session.ApiLevel = null; r.Session.Version = null;
            r.Thermal = null;
        }
        var res = Check(N, N);
        Assert.Equal(ComparabilityLevel.Ok, res.Level);
        Assert.Empty(res.Reasons);
    }

    [Fact]
    public void Level_IsWorstReason()
    {
        var res = Check(null, r => { r.Session.ApiLevel = 33; r.Session.Platform = "iOS"; r.Session.Version = "2"; });
        Assert.Equal(ComparabilityLevel.Blocked, res.Level);
        Assert.Equal(3, res.Reasons.Count);
    }
}
