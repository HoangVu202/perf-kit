using PerfKit.App;
using PerfKit.App.ViewModels;

namespace PerfKit.Web;

/// <summary>
/// Plain-object snapshots of each page view model for the browser. Fields mirror the bindings of the matching
/// Desktop view (src/PerfKit.Desktop/Views/[Page].axaml). Read-only; call on the UiLoop only.
/// ViewModels are never serialized directly.
/// </summary>
public static class PageProjections
{
    public const int MaxMemoryRows = 1000;

    public static IReadOnlyList<T> Cap<T>(IReadOnlyList<T> rows, int max) =>
        rows.Count <= max ? rows : rows.Take(max).ToList();

    public static object Devices(DevicesViewModel vm) => new
    {
        packageId = vm.PackageId,
        adbMissing = vm.AdbMissing,
        adbOk = vm.AdbOk,
        adbMessage = vm.AdbMessage,
        status = vm.Status,
        progress = vm.Progress,
        error = vm.Error,
        hasError = vm.HasError,
        busy = vm.Busy,
        canAct = vm.CanAct,
        noDevices = vm.NoDevices,
        hasChecks = vm.HasChecks,
        checks = vm.Checks.ToArray(),
        selectedSerial = vm.SelectedDevice?.Serial,
        devices = vm.Devices.Select(d => new
        {
            serial = d.Serial,
            model = d.Model,
            state = d.State,
            hint = d.Hint,
            isWifi = d.IsWifi,
            connection = d.Connection,
            display = d.Display,
            canSwitchToWifi = d.CanSwitchToWifi,
            canDisconnect = d.CanDisconnect,
            hostStatus = d.HostStatus,
            hasHostStatus = d.HasHostStatus,
        }).ToArray(),
        sessions = vm.Sessions.Select(s => new
        {
            relativePath = s.RelativePath,
            isSelected = s.IsSelected,
            isLocal = s.IsLocal,
            localText = s.LocalText,
            check = s.Check,
        }).ToArray(),
        pairEndpoint = vm.PairEndpoint,
        pairCode = vm.PairCode,
        connectEndpoint = vm.ConnectEndpoint,
        wifiDetails = vm.WifiDetails,
        hasWifiDetails = vm.HasWifiDetails,
        autoReconnectWifi = vm.AutoReconnectWifi,
        rememberedWifiText = vm.RememberedWifiText,
        hasRememberedWifi = vm.HasRememberedWifi,
        hasPendingDelete = vm.HasPendingDelete,
        pendingDeleteText = vm.PendingDeleteText,
    };

    public static object Sessions(SessionsViewModel vm) => new
    {
        status = vm.Status,
        progress = vm.Progress,
        error = vm.Error,
        hasError = vm.HasError,
        busy = vm.Busy,
        canAct = vm.CanAct,
        canCompare = vm.CanCompare,
        canOpenReport = vm.CanOpenReport,
        canDelete = vm.CanDelete,
        hasTarget = vm.HasTarget,
        targetDir = vm.TargetDir,
        hasPicked = vm.HasPicked,
        pickedText = vm.PickedText,
        showExportPrompt = vm.ShowExportPrompt,
        exportPromptText = vm.ExportPromptText,
        issuesTitle = vm.IssuesTitle,
        hasIssues = vm.HasIssues,
        selectedDirs = vm.SelectedDirs.ToArray(),
        rows = vm.Rows.Select(r => new
        {
            directory = r.Directory,
            game = r.Game,
            version = r.Version,
            date = r.Date,
            scenario = r.Scenario,
            device = r.Device,
            snapshot = r.HasSnapshotMark,
            devBuild = r.DevBuild,
            deviceStats = r.DeviceStats,
            gpuBusy = r.GpuBusy,
            power = r.Power,
            thermal = r.Thermal,
            validation = r.Validation,
            hasReport = r.HasReport,
        }).ToArray(),
        issues = vm.Issues.Select(i => new
        {
            severity = i.Severity,
            isError = i.IsError,
            code = i.Code,
            message = i.Message,
        }).ToArray(),
    };

    public static object Compare(CompareViewModel vm) => new
    {
        status = vm.Status,
        progress = vm.Progress,
        error = vm.Error,
        hasError = vm.HasError,
        busy = vm.Busy,
        canAct = vm.CanAct,
        canCompare = vm.CanCompare,
        canReport = vm.CanReport,
        canCancel = vm.CanCancel,
        canOpenReport = vm.CanOpenReport,
        baselineText = vm.BaselineText,
        currentText = vm.CurrentText,
        hasResult = vm.HasResult,
        hasBanner = vm.HasBanner,
        isBlocked = vm.IsBlocked,
        isCaution = vm.IsCaution,
        isComparable = vm.IsComparable,
        bannerText = vm.BannerText,
        bannerMessages = vm.BannerMessages.ToArray(),
        memoryMessage = vm.MemoryMessage,
        hasMemoryMessage = vm.HasMemoryMessage,
        hasMemoryTotals = vm.HasMemoryTotals,
        hasMemoryRows = vm.HasMemoryRows,
        allocatedNote = vm.AllocatedNote,
        sections = vm.Sections.Select(s => new
        {
            title = s.Title,
            rows = s.Rows.Select(r => new
            {
                name = r.Name,
                before = r.Before,
                after = r.After,
                delta = r.Delta,
                colour = r.Colour.ToString(),
            }).ToArray(),
        }).ToArray(),
        memoryTotals = vm.MemoryTotals.Select(r => new
        {
            name = r.Name,
            before = r.Before,
            after = r.After,
            delta = r.Delta,
            colour = r.Colour.ToString(),
        }).ToArray(),
        memoryRows = vm.MemoryRows.Select(r => new
        {
            kind = r.Kind,
            type = r.Type,
            name = r.Name,
            displayName = r.DisplayName,
            isPerfKit = r.IsPerfKit,
            counts = r.Counts,
            sizes = r.Sizes,
            delta = r.Delta,
        }).ToArray(),
    };

    public static object Memory(MemoryViewModel vm)
    {
        var rows = Cap(vm.Rows, MaxMemoryRows);
        return new
        {
            status = vm.Status,
            progress = vm.Progress,
            error = vm.Error,
            hasError = vm.HasError,
            busy = vm.Busy,
            canAct = vm.CanAct,
            sessionText = vm.SessionText,
            warningsText = vm.WarningsText,
            hasWarnings = vm.HasWarnings,
            nativeText = vm.NativeText,
            managedText = vm.ManagedText,
            graphicsText = vm.GraphicsText,
            untrackedText = vm.UntrackedText,
            allocatedText = vm.AllocatedText,
            residentText = vm.ResidentText,
            residentLabel = vm.ResidentLabel,
            allocatedLabel = vm.AllocatedLabel,
            allocatedNote = vm.AllocatedNote,
            showExport = vm.ShowExport,
            exportText = vm.ExportText,
            rowsSummary = vm.RowsSummary,
            findingsMessage = vm.FindingsMessage,
            hasFindingsMessage = vm.HasFindingsMessage,
            leakMessage = vm.LeakMessage,
            hasLeakMessage = vm.HasLeakMessage,
            hasLeakData = vm.HasLeakData,
            leakSummary = vm.LeakSummary,
            selectedSnapshotId = vm.SelectedSnapshot?.SnapPath,
            selectedType = vm.SelectedType,
            nameFilter = vm.NameFilter,
            types = vm.Types.ToArray(),
            snapshots = vm.Snapshots.Select(s => new { id = s.SnapPath, name = s.Name, stale = s.Stale }).ToArray(),
            rows = rows.Select(r => new
            {
                type = r.Type,
                name = r.Name,
                displayName = r.DisplayName,
                isPerfKit = r.IsPerfKit,
                bytes = r.Bytes,
                size = r.Size,
                flags = r.Flags,
            }).ToArray(),
            rowsTotal = vm.Rows.Count,
            duplicates = vm.Duplicates.Select(d => new
            {
                type = d.Type,
                displayName = d.DisplayName,
                count = d.Count,
                each = d.Each,
                wasted = d.Wasted,
            }).ToArray(),
            findings = vm.Findings.Select(f => new
            {
                kind = f.Kind,
                type = f.Type,
                displayName = f.DisplayName,
                size = f.Size,
                paths = f.Paths,
                detail = f.Detail,
                flags = f.Flags,
            }).ToArray(),
            changes = vm.Changes.Select(c => new
            {
                kind = c.Kind,
                type = c.Type,
                name = c.Name,
                displayName = c.DisplayName,
                isPerfKit = c.IsPerfKit,
                counts = c.Counts,
                sizes = c.Sizes,
                deltaText = c.DeltaText,
            }).ToArray(),
            suspects = vm.Suspects.Select(s => new
            {
                type = s.Type,
                displayName = s.DisplayName,
                kind = s.Kind,
                counts = s.Counts,
                sizes = s.Sizes,
            }).ToArray(),
        };
    }

    public static object Settings(SettingsViewModel vm) => new
    {
        perfDataDir = vm.PerfDataDir,
        adbPath = vm.AdbPath,
        unityPath = vm.UnityPath,
        claudePath = vm.ClaudePath,
        readerProjectPath = vm.ReaderProjectPath,
        lastPackageId = vm.LastPackageId,
        autoExportSnapshots = vm.AutoExportSnapshots,
        claudeInTerminal = vm.ClaudeInTerminal,
        claudeInDesktop = vm.ClaudeInDesktop,
        adbResult = vm.AdbResult,
        unityResult = vm.UnityResult,
        claudeResult = vm.ClaudeResult,
        saveResult = vm.SaveResult,
        repos = vm.Repos.Select((r, i) => new { index = i, gameId = r.GameId, path = r.Path }).ToArray(),
    };

    public static object Claude(ClaudePanelViewModel vm) => new
    {
        isOpen = vm.IsOpen,
        busy = vm.Busy,
        title = vm.Title,
        text = vm.Text,
        status = vm.Status,
        progress = vm.Progress,
        error = vm.Error,
        hasError = vm.HasError,
        canSend = vm.CanSend,
        canOpenTerminal = vm.CanOpenTerminal,
        hasChoice = vm.HasChoice,
        choiceText = vm.ChoiceText,
        followUp = vm.FollowUp,
    };

    public static object App(AppShell shell, string currentPage, int port = 0)
    {
        var busy = new List<string>();
        if (shell.Devices.Busy) busy.Add("devices");
        if (shell.Sessions.Busy) busy.Add("sessions");
        if (shell.Compare.Busy) busy.Add("compare");
        if (shell.Memory.Busy) busy.Add("memory");
        if (shell.Claude.Busy) busy.Add("claude");
        return new { currentPage, busyPages = busy.ToArray(), port };
    }
}
