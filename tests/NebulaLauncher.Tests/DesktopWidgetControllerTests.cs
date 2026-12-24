using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class DesktopWidgetControllerTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ModuleEnableCreatesPausedTimerOnlyAfterSaveAndRetainsConfigurationThroughToggle()
    {
        var pending = NewCompletion();
        IReadOnlyList<DesktopWidget>? snapshot = null;
        var script = new ScriptFixture();
        var saves = 0;
        var controller = new DesktopWidgetController([], async items =>
        { snapshot = items; if (++saves == 1) await pending.Task; }, script, new Clock(Start));
        Assert.Null(controller.ModuleItem(DesktopWidgetKind.Timer));
        var enabling = controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true);
        Assert.Empty(controller.Items);
        Assert.Null(controller.ModuleItem(DesktopWidgetKind.Timer));
        var created = Assert.Single(snapshot!);
        Assert.Equal(1500, created.DurationSeconds);
        Assert.Equal(1500, created.RemainingSeconds);
        Assert.Equal(1, created.Scale);
        Assert.Null(created.EndsAtUtc);
        Assert.Empty(script.Actions);
        pending.SetResult();
        Assert.True(await enabling);
        Assert.Equal(created.Id, controller.ModuleItem(DesktopWidgetKind.Timer)!.Id);
        Assert.True(await controller.UpdateAsync(created with { Title = "专注", DurationSeconds = 600 }));
        Assert.True(await controller.StartAsync(created.Id));
        var deadline = controller.ModuleItem(DesktopWidgetKind.Timer)!.EndsAtUtc;
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false));
        Assert.False(controller.ModuleItem(DesktopWidgetKind.Timer)!.IsVisible);
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true));
        var restored = Assert.Single(controller.Items);
        Assert.Equal(created.Id, restored.Id);
        Assert.Equal("专注", restored.Title);
        Assert.Equal(600, restored.DurationSeconds);
        Assert.Equal(deadline, restored.EndsAtUtc);
    }

    [Fact]
    public async Task DateModuleDefaultsToThirtyLocalCalendarDaysWithoutStartingTimer()
    {
        var clock = new Clock(new DateTimeOffset(2026, 10, 24, 23, 0, 0, TimeSpan.Zero))
        { Zone = TimeZoneInfo.CreateCustomTimeZone("fixture+08", TimeSpan.FromHours(8), "Fixture", "Fixture") };
        var script = new ScriptFixture();
        var controller = new DesktopWidgetController([], _ => Task.CompletedTask, script, clock);
        Assert.False(await controller.SetKindEnabledAsync(DesktopWidgetKind.Date, false));
        Assert.Empty(controller.Items);
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Date, true));
        var date = Assert.Single(controller.Items);
        Assert.Equal(new DateOnly(2026, 11, 24), date.TargetDate);
        Assert.Equal(DesktopWidgetKind.Date, date.Kind);
        Assert.Null(date.EndsAtUtc);
        Assert.Empty(script.Actions);
    }

    [Fact]
    public async Task SystemStatusEnableWaitsForPersistenceAndKeepsSingleIdentityThroughToggle()
    {
        var pending = NewCompletion();
        IReadOnlyList<DesktopWidget>? saving = null;
        var saves = 0;
        var script = new ScriptFixture();
        var controller = new DesktopWidgetController([], async items =>
        { saving = items; if (++saves == 1) await pending.Task; }, script);
        Assert.False(await controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, false));
        var enabling = controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, true);
        var repeated = controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, true);
        Assert.Null(controller.ModuleItem(DesktopWidgetKind.SystemStatus));
        Assert.Empty(controller.Items);
        var created = Assert.Single(saving!);
        Assert.Equal("系统状态", created.Title);
        Assert.Equal(DesktopWidgetKind.SystemStatus, created.Kind);
        Assert.Equal(1, created.Scale);
        Assert.Null(created.EndsAtUtc);
        Assert.Null(created.TargetDate);
        Assert.Empty(script.Actions);
        pending.SetResult();
        Assert.True(await enabling);
        Assert.False(await repeated);
        Assert.Equal(1, saves);
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, false));
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, true));
        Assert.Equal(created, Assert.Single(controller.Items));
        Assert.Empty(script.Actions);
    }

    [Fact]
    public async Task SystemStatusRejectsTimerActionsAndRetainsUnknownConfigurationOnNameEdit()
    {
        var item = new DesktopWidget
        {
            Id = "status", Kind = DesktopWidgetKind.SystemStatus, Title = "系统状态", Left = -40, Top = 150, Scale = 1.3,
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(new { keep = true }) }
        };
        var saves = 0;
        var script = new ScriptFixture();
        var controller = new DesktopWidgetController([item], _ => { saves++; return Task.CompletedTask; }, script);
        Assert.False(await controller.StartAsync(item.Id));
        Assert.False(await controller.PauseAsync(item.Id));
        Assert.False(await controller.ResetAsync(item.Id));
        Assert.Equal(0, saves);
        Assert.Empty(script.Actions);
        Assert.True(await controller.SetVisibleAsync(item.Id, false));
        Assert.True(await controller.ResizeAsync(item.Id, 1.6));
        Assert.True(await controller.UpdateAsync(item with { Title = "  设备状态  ", AdditionalData = null,
            DurationSeconds = 1, TargetDate = new DateOnly(2027, 1, 1) }));
        var updated = Assert.Single(controller.Items);
        Assert.Equal("设备状态", updated.Title);
        Assert.False(updated.IsVisible);
        Assert.Equal(1.6, updated.Scale);
        Assert.Equal(item.Left, updated.Left);
        Assert.Equal(item.Top, updated.Top);
        Assert.Equal(item.DurationSeconds, updated.DurationSeconds);
        Assert.Null(updated.TargetDate);
        Assert.True(updated.AdditionalData!["future"].GetProperty("keep").GetBoolean());
    }

    [Fact]
    public async Task SystemStatusSqliteRoundTripKeepsExistingModulesAndSchemaOne()
    {
        var database = DatabasePath();
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var original = new LauncherSettings
        {
            TransparencyPercent = 34,
            Widgets = [Timer()],
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(new { keep = true }) }
        };
        await store.SaveSettingsAsync(original);
        var controller = new DesktopWidgetController(original.Widgets, async widgets =>
        {
            var settings = (await store.LoadSettingsAsync())!;
            await store.SaveSettingsAsync(settings with { Widgets = widgets });
        }, new ScriptFixture());
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, true));
        var status = controller.ModuleItem(DesktopWidgetKind.SystemStatus)!;
        Assert.True(await controller.MoveAsync(status.Id, -100, 230));
        Assert.True(await controller.ResizeAsync(status.Id, 0.8));
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.SystemStatus, false));
        var restarted = (await new SqliteLauncherStore(database).LoadSettingsAsync())!;
        Assert.Equal(34, restarted.TransparencyPercent);
        Assert.True(restarted.AdditionalData!["future"].GetProperty("keep").GetBoolean());
        Assert.Equal(Timer(), restarted.Widgets.Single(item => item.Kind == DesktopWidgetKind.Timer));
        var persisted = restarted.Widgets.Single(item => item.Kind == DesktopWidgetKind.SystemStatus);
        Assert.Equal(status.Id, persisted.Id);
        Assert.False(persisted.IsVisible);
        Assert.Equal(-100, persisted.Left);
        Assert.Equal(230, persisted.Top);
        Assert.Equal(0.8, persisted.Scale);
        AssertSchemaOne(database);
    }

    [Fact]
    public async Task LegacyDuplicateModulesKeepChosenIdentityAndAllPayloadsAcrossDisableAndRestart()
    {
        var hidden = Timer() with { Id = "old-hidden", IsVisible = false, Title = "旧配置" };
        var selected = Timer() with
        {
            Id = "active", Title = "正在使用", EndsAtUtc = Start.AddSeconds(70), RemainingSeconds = 70,
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(new { keep = true }) }
        };
        var extra = Timer() with { Id = "extra", Title = "保留配置", DurationSeconds = 400, RemainingSeconds = 300, Left = -50, Scale = 1.5 };
        var controller = new DesktopWidgetController([hidden, selected, extra], _ => Task.CompletedTask, new ScriptFixture(), new Clock(Start));
        Assert.Equal("active", controller.ModuleItem(DesktopWidgetKind.Timer)!.Id);
        Assert.Equal(3, controller.Items.Count);
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false));
        Assert.Equal("active", controller.Items[0].Id);
        Assert.All(controller.Items, item => Assert.False(item.IsVisible));
        var retained = controller.Items.Single(item => item.Id == "extra");
        Assert.Equal(extra with { IsVisible = false }, retained);
        var restarted = new DesktopWidgetController(controller.Items, _ => Task.CompletedTask, new ScriptFixture(), new Clock(Start));
        Assert.Equal("active", restarted.ModuleItem(DesktopWidgetKind.Timer)!.Id);
        Assert.True(await restarted.SetKindEnabledAsync(DesktopWidgetKind.Timer, true));
        Assert.Equal("active", Assert.Single(restarted.Items, item => item.IsVisible).Id);
        Assert.True(restarted.ModuleItem(DesktopWidgetKind.Timer)!.AdditionalData!["future"].GetProperty("keep").GetBoolean());
        Assert.Equal(selected.EndsAtUtc, restarted.ModuleItem(DesktopWidgetKind.Timer)!.EndsAtUtc);
    }

    [Fact]
    public async Task FailedModuleEnableDoesNotPublishIdentityOrDiscardStoredRecords()
    {
        var fail = true;
        var controller = new DesktopWidgetController([], _ => fail ? throw new IOException("fixture toggle failure") : Task.CompletedTask, new ScriptFixture());
        Assert.False(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true));
        Assert.Null(controller.ModuleItem(DesktopWidgetKind.Timer));
        Assert.Empty(controller.Items);
        fail = false;
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true));
        var item = controller.ModuleItem(DesktopWidgetKind.Timer)!;
        fail = true;
        Assert.False(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false));
        Assert.Same(item, controller.ModuleItem(DesktopWidgetKind.Timer));
        Assert.True(item.IsVisible);
    }

    [Fact]
    public async Task QueuedModuleEnablesDoNotCreateDuplicateInstances()
    {
        var pending = NewCompletion();
        var saves = 0;
        var controller = new DesktopWidgetController([], async _ => { saves++; await pending.Task; }, new ScriptFixture());
        var first = controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true);
        var second = controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true);
        Assert.Empty(controller.Items);
        pending.SetResult();
        Assert.True(await first);
        Assert.False(await second);
        Assert.Single(controller.Items);
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task FailedLegacyNormalizationLeavesPrimarySelectionAndAllStoredVisibilityUntouched()
    {
        var hidden = Timer() with { Id = "hidden", IsVisible = false };
        var active = Timer() with { Id = "active" };
        var extra = Timer() with { Id = "extra" };
        var controller = new DesktopWidgetController([hidden, active, extra], _ => throw new IOException("fixture save failure"), new ScriptFixture());
        Assert.False(await controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false));
        Assert.Equal(new[] { hidden, active, extra }, controller.Items);
        Assert.Equal("active", controller.ModuleItem(DesktopWidgetKind.Timer)!.Id);
        var restarted = new DesktopWidgetController(controller.Items, _ => Task.CompletedTask, new ScriptFixture());
        Assert.Equal("active", restarted.ModuleItem(DesktopWidgetKind.Timer)!.Id);
    }

    [Fact]
    public async Task LegacyRecordCapacityDoesNotPreventEnablingTheOtherBuiltInModule()
    {
        var items = Enumerable.Range(0, 20).Select(index => Timer() with { Id = "legacy-" + index }).ToArray();
        var controller = new DesktopWidgetController(items, _ => Task.CompletedTask, new ScriptFixture());
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.Date, true));
        Assert.Equal(21, controller.Items.Count);
        Assert.NotNull(controller.ModuleItem(DesktopWidgetKind.Date));
        Assert.Single(controller.Items, item => item.Kind == DesktopWidgetKind.Timer && item.IsVisible);
        Assert.False(await controller.SetKindEnabledAsync((DesktopWidgetKind)99, true));
    }

    [Theory]
    [InlineData(0.649)]
    [InlineData(2.001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task InvalidScaleCannotReachPersistence(double scale)
    {
        var item = Timer();
        var controller = new DesktopWidgetController([item], _ => throw new Xunit.Sdk.XunitException("Invalid scale persisted."), new ScriptFixture());
        Assert.False(await controller.ResizeAsync(item.Id, scale));
        Assert.Same(item, controller.Items[0]);
        Assert.NotNull(controller.Error);
    }

    [Fact]
    public async Task ResizeOnlyPatchesScaleAndSaveFailureRetainsPreviousSize()
    {
        var item = Timer() with
        {
            EndsAtUtc = Start.AddSeconds(100), Left = -120, Top = 300,
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(new { keep = true }) }
        };
        var fail = false;
        var controller = new DesktopWidgetController([item], _ => fail ? throw new IOException("fixture resize failure") : Task.CompletedTask, new ScriptFixture());
        Assert.True(await controller.ResizeAsync(item.Id, 1.6));
        Assert.Equal(item with { Scale = 1.6 }, controller.Items[0]);
        fail = true;
        Assert.False(await controller.ResizeAsync(item.Id, 0.8));
        Assert.Equal(1.6, controller.Items[0].Scale);
        Assert.Equal(item.EndsAtUtc, controller.Items[0].EndsAtUtc);
        Assert.Equal(item.Left, controller.Items[0].Left);
    }

    [Fact]
    public async Task NewTimerStartsThroughScriptBeforeItsSingleAtomicSave()
    {
        var pending = NewCompletion();
        IReadOnlyList<DesktopWidget>? snapshot = null;
        var saves = 0;
        var script = new ScriptFixture();
        var controller = new DesktopWidgetController([], async items =>
        {
            snapshot = items; saves++; await pending.Task;
        }, script, new Clock(Start));
        var adding = controller.AddAsync(DesktopWidgetKind.Timer, "专注", 1500, null);
        Assert.Empty(controller.Items);
        Assert.True(controller.IsSaving);
        var saved = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<DesktopWidget>>(snapshot));
        Assert.Equal(Start.AddMinutes(25), saved.EndsAtUtc);
        Assert.Equal(1500, saved.RemainingSeconds);
        Assert.True(saved.IsVisible);
        Assert.Equal(new[] { "start" }, script.Actions);
        pending.SetResult();
        Assert.True(await adding);
        Assert.Equal(saved, Assert.Single(controller.Items));
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task FailedCreationDoesNotLeaveAnUnpersistedRunningTimer()
    {
        var controller = new DesktopWidgetController([], _ => throw new IOException("save fixture failure"), new ScriptFixture(), new Clock(Start));
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Timer, "专注", 60, null));
        Assert.Empty(controller.Items);
        Assert.Contains("save fixture failure", controller.Error);
        await controller.FlushAsync();
        Assert.False(controller.IsSaving);

        var scriptFailure = new DesktopWidgetController([], _ => throw new Xunit.Sdk.XunitException("Broken script reached persistence."),
            new ScriptFixture { Throw = true }, new Clock(Start));
        Assert.False(await scriptFailure.AddAsync(DesktopWidgetKind.Timer, "专注", 60, null));
        Assert.Empty(scriptFailure.Items);
        Assert.Contains("script fixture", scriptFailure.Error);
    }

    [Fact]
    public async Task NewDateWidgetDoesNotInvokeTimerActions()
    {
        var script = new ScriptFixture();
        var controller = new DesktopWidgetController([], _ => Task.CompletedTask, script, new Clock(Start));
        Assert.True(await controller.AddAsync(DesktopWidgetKind.Date, "纪念日", 1500, new(2026, 12, 1)));
        Assert.Empty(script.Actions);
        var item = Assert.Single(controller.Items);
        Assert.Null(item.EndsAtUtc);
        Assert.Equal(new DateOnly(2026, 12, 1), item.TargetDate);
    }

    [Fact]
    public async Task TimerActionsUseScriptAndRetainAbsoluteDeadlineAcrossRestartAndSleep()
    {
        var clock = new Clock(Start);
        var script = new ScriptFixture();
        var snapshots = new List<IReadOnlyList<DesktopWidget>>();
        var controller = new DesktopWidgetController([Timer()], items => { snapshots.Add(items); return Task.CompletedTask; }, script, clock);
        Assert.True(await controller.StartAsync("timer"));
        Assert.Equal(Start.AddSeconds(120), controller.Items[0].EndsAtUtc);
        clock.Now = Start.AddSeconds(45.2);
        Assert.True(await controller.PauseAsync("timer"));
        Assert.Null(controller.Items[0].EndsAtUtc);
        Assert.Equal(75, controller.Items[0].RemainingSeconds);
        clock.Now = Start.AddHours(1);
        Assert.True(await controller.StartAsync("timer"));
        var deadline = clock.Now.AddSeconds(75);
        Assert.Equal(deadline, controller.Items[0].EndsAtUtc);
        var restarted = new DesktopWidgetController(snapshots[^1], _ => Task.CompletedTask, script, clock);
        clock.Now = deadline.AddHours(3);
        Assert.True(restarted.Render(restarted.Items[0]).IsComplete);
        Assert.Equal("0", restarted.Render(restarted.Items[0]).Value);
        Assert.Equal(3, snapshots.Count); // Time passing and rendering do not write settings.
        Assert.True(await restarted.ResetAsync("timer"));
        Assert.Equal(120, restarted.Items[0].RemainingSeconds);
        Assert.Null(restarted.Items[0].EndsAtUtc);
        Assert.Equal(new[] { "start", "pause", "start", "reset" }, script.Actions);
    }

    [Fact]
    public async Task SaveBeforePublishAndFlushIncludeAllAlreadyQueuedChanges()
    {
        var pending = NewCompletion();
        var saves = 0;
        var controller = new DesktopWidgetController([Timer()], async _ => { if (++saves == 1) await pending.Task; }, new ScriptFixture());
        var moving = controller.MoveAsync("timer", -100, 230);
        var hiding = controller.SetVisibleAsync("timer", false);
        var flush = controller.FlushAsync();
        Assert.True(controller.IsSaving);
        Assert.False(flush.IsCompleted);
        Assert.Null(controller.Items[0].Left);
        Assert.True(controller.Items[0].IsVisible);
        Assert.Equal(1, saves);
        pending.SetResult();
        Assert.True(await moving);
        Assert.True(await hiding);
        await flush;
        Assert.False(controller.IsSaving);
        Assert.Equal(2, saves);
        Assert.Equal(-100, controller.Items[0].Left);
        Assert.Equal(230, controller.Items[0].Top);
        Assert.False(controller.Items[0].IsVisible);
    }

    [Fact]
    public async Task PresentationFailureCannotStrandPendingSavesOrPreventOtherSubscribers()
    {
        var saves = 0;
        var notifications = 0;
        var controller = new DesktopWidgetController([Timer()], _ => { saves++; return Task.CompletedTask; }, new ScriptFixture());
        EventHandler failedView = (_, _) => throw new InvalidOperationException("view fixture failure");
        controller.Changed += failedView;
        controller.Changed += (_, _) => notifications++;

        Assert.True(await controller.MoveAsync("timer", 100, 200));
        Assert.True(controller.FlushAsync().IsCompleted);
        Assert.False(controller.IsSaving);
        Assert.Equal(100, controller.Items[0].Left);
        Assert.Equal(2, notifications);
        Assert.Contains("view fixture failure", controller.Error);

        controller.Changed -= failedView;
        Assert.True(await controller.SetVisibleAsync("timer", false));
        Assert.True(controller.FlushAsync().IsCompleted);
        Assert.False(controller.IsSaving);
        Assert.False(controller.Items[0].IsVisible);
        Assert.Equal(2, saves);
        Assert.Equal(4, notifications);
        Assert.Null(controller.Error);
    }

    [Fact]
    public async Task PresentationFailureDoesNotReplaceTheSaveFailureReason()
    {
        var controller = new DesktopWidgetController([Timer()], _ => throw new IOException("save fixture failure"), new ScriptFixture());
        controller.Changed += (_, _) => throw new InvalidOperationException("view fixture failure");
        Assert.False(await controller.MoveAsync("timer", 100, 200));
        Assert.True(controller.FlushAsync().IsCompleted);
        Assert.False(controller.IsSaving);
        Assert.Null(controller.Items[0].Left);
        Assert.Contains("save fixture failure", controller.Error);
        Assert.DoesNotContain("view fixture failure", controller.Error);
    }

    [Fact]
    public async Task SaveFailureRetainsCommittedStateAndNextActionCanRetry()
    {
        var fail = true;
        var item = Timer();
        var controller = new DesktopWidgetController([item], _ => fail ? throw new IOException("fixture failure") : Task.CompletedTask, new ScriptFixture());
        Assert.False(await controller.SetVisibleAsync(item.Id, false));
        Assert.Same(item, controller.Items[0]);
        Assert.Contains("fixture failure", controller.Error);
        Assert.False(controller.IsSaving);
        fail = false;
        Assert.True(await controller.SetVisibleAsync(item.Id, false));
        Assert.False(controller.Items[0].IsVisible);
        Assert.Null(controller.Error);
    }

    [Fact]
    public async Task QueuedEditAndMoveCannotResurrectRemovedWidget()
    {
        var pending = NewCompletion();
        var saves = 0;
        var item = Timer();
        var controller = new DesktopWidgetController([item], async _ => { saves++; await pending.Task; }, new ScriptFixture());
        var removing = controller.RemoveAsync(item.Id);
        var updating = controller.UpdateAsync(item with { Title = "stale" });
        var moving = controller.MoveAsync(item.Id, 10, 20);
        var starting = controller.StartAsync(item.Id);
        pending.SetResult();
        Assert.True(await removing);
        Assert.False(await updating);
        Assert.False(await moving);
        Assert.False(await starting);
        Assert.Empty(controller.Items);
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task EditingOldSnapshotPreservesLatestRuntimeVisibilityPositionAndUnknownFields()
    {
        var item = Timer() with { AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(new { threshold = 3 }) } };
        var clock = new Clock(Start);
        var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, new ScriptFixture(), clock);
        Assert.True(await controller.StartAsync(item.Id));
        Assert.True(await controller.MoveAsync(item.Id, 300, -200));
        Assert.True(await controller.ResizeAsync(item.Id, 1.4));
        Assert.True(await controller.SetVisibleAsync(item.Id, false));
        Assert.True(await controller.UpdateAsync(item with { Title = "  专注时间  ", AdditionalData = null }));
        var updated = Assert.Single(controller.Items);
        Assert.Equal("专注时间", updated.Title);
        Assert.Equal(300, updated.Left);
        Assert.Equal(-200, updated.Top);
        Assert.False(updated.IsVisible);
        Assert.Equal(1.4, updated.Scale);
        Assert.Equal(Start.AddSeconds(120), updated.EndsAtUtc);
        Assert.Equal(3, updated.AdditionalData!["future"].GetProperty("threshold").GetInt32());
        Assert.True(await controller.UpdateAsync(updated with { DurationSeconds = 300 }));
        Assert.Null(controller.Items[0].EndsAtUtc);
        Assert.Equal(300, controller.Items[0].RemainingSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(604801)]
    public async Task InvalidDurationDoesNotReachSave(int seconds)
    {
        var controller = new DesktopWidgetController([], _ => throw new Xunit.Sdk.XunitException("Invalid data was persisted."), new ScriptFixture());
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Timer, "test", seconds, null));
        Assert.Empty(controller.Items);
        Assert.NotNull(controller.Error);
    }

    [Fact]
    public async Task CreationValidatesTitlesDateAndBoundedCapacityWithoutOverwritingExistingWidgets()
    {
        var saved = 0;
        var controller = new DesktopWidgetController([], _ => { saved++; return Task.CompletedTask; }, new ScriptFixture());
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Timer, " ", 60, null));
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Timer, new string('a', 81), 60, null));
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Date, "test", 60, null));
        Assert.False(await controller.AddAsync((DesktopWidgetKind)123, "future", 60, null));
        for (var i = 0; i < 20; i++) Assert.True(await controller.AddAsync(DesktopWidgetKind.Timer, "test", i + 1, null));
        Assert.False(await controller.AddAsync(DesktopWidgetKind.Timer, "overflow", 60, null));
        Assert.Equal(20, controller.Items.Select(widget => widget.Id).Distinct().Count());
        Assert.Equal(20, saved);
    }

    [Fact]
    public async Task ScriptFailureDoesNotChangeStoredTimerOrCrashRendering()
    {
        var item = Timer();
        var controller = new DesktopWidgetController([item], _ => throw new Xunit.Sdk.XunitException("Invalid script result reached persistence."), new ScriptFixture { Throw = true });
        Assert.False(await controller.StartAsync(item.Id));
        Assert.Same(item, controller.Items[0]);
        Assert.Contains("script fixture", controller.Error);
        var events = 0;
        controller.Changed += (_, _) => events++;
        Assert.Equal("—", controller.Render(item).Value);
        Assert.Equal(0, events);
        Assert.Contains("script fixture", controller.Error);
    }

    [Fact]
    public async Task ScriptCannotReplaceIdentityOrOtherCustomizationWhenApplyingActions()
    {
        var item = Timer();
        var script = new ScriptFixture { UnexpectedChanges = true };
        var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, script, new Clock(Start));
        Assert.True(await controller.StartAsync(item.Id));
        Assert.Equal(item.Id, controller.Items[0].Id);
        Assert.Equal(item.Title, controller.Items[0].Title);
        Assert.True(controller.Items[0].IsVisible);
        Assert.Null(controller.Items[0].Left);
        Assert.Equal(Start.AddSeconds(120), controller.Items[0].EndsAtUtc);
    }

    [Theory]
    [InlineData(2028, 2, 28, 2028, 3, 1, 2)]
    [InlineData(2026, 10, 24, 2026, 10, 24, 0)]
    [InlineData(2026, 10, 24, 2026, 10, 20, -4)]
    public void DateCountdownUsesCalendarDatesIncludingLeapYearAndPastDate(int year, int month, int day, int targetYear, int targetMonth, int targetDay, int expected)
    {
        var clock = new Clock(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero));
        var item = new DesktopWidget { Id = "date", Kind = DesktopWidgetKind.Date, Title = "日期", TargetDate = new(targetYear, targetMonth, targetDay) };
        var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, new ScriptFixture(), clock);
        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), controller.Render(item).Value);
    }

    [Fact]
    public void RenderUsesInjectedLocalCalendarDateAndUtcDeadline()
    {
        var clock = new Clock(new DateTimeOffset(2026, 10, 24, 23, 0, 0, TimeSpan.Zero))
        { Zone = TimeZoneInfo.CreateCustomTimeZone("fixture+08", TimeSpan.FromHours(8), "Fixture", "Fixture") };
        var script = new ScriptFixture();
        var item = new DesktopWidget { Id = "date", Kind = DesktopWidgetKind.Date, TargetDate = new(2026, 10, 26) };
        var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, script, clock);
        Assert.Equal("1", controller.Render(item).Value);
        Assert.Equal(clock.Now, script.LastRenderNow);
        Assert.Equal(new DateOnly(2026, 10, 25), script.LastRenderToday);
    }

    [Fact]
    public async Task InvalidPositionAndWrongKindOperationsDoNotWrite()
    {
        var item = Timer();
        var date = new DesktopWidget { Id = "date", Kind = DesktopWidgetKind.Date, TargetDate = new(2026, 12, 1) };
        var controller = new DesktopWidgetController([item, date], _ => throw new Xunit.Sdk.XunitException("Invalid mutation persisted."), new ScriptFixture());
        Assert.False(await controller.MoveAsync(item.Id, double.NaN, 0));
        Assert.False(await controller.MoveAsync(item.Id, 0, double.PositiveInfinity));
        Assert.False(await controller.StartAsync(date.Id));
        Assert.False(await controller.UpdateAsync(item with { Kind = DesktopWidgetKind.Date }));
    }

    [Fact]
    public async Task SchemaOneWithoutWidgetsDefaultsToEmptyAndKeepsUnknownSettings()
    {
        var database = DatabasePath();
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        using (var connection = new SqliteConnection("Data Source=" + database))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO settings (id, payload) VALUES (1, $payload)";
            command.Parameters.AddWithValue("$payload", """{"TransparencyPercent":37,"FutureSettings":{"Keep":true}}""");
            command.ExecuteNonQuery();
        }
        var initial = (await store.LoadSettingsAsync())!;
        Assert.Empty(initial.Widgets);
        var controller = new DesktopWidgetController(initial.Widgets, async widgets =>
        {
            var current = (await store.LoadSettingsAsync())!;
            await store.SaveSettingsAsync(current with { Widgets = widgets });
        }, new ScriptFixture());
        Assert.True(await controller.AddAsync(DesktopWidgetKind.Timer, "test", 120, null));
        var restarted = (await new SqliteLauncherStore(database).LoadSettingsAsync())!;
        Assert.Single(restarted.Widgets);
        Assert.Equal(37, restarted.TransparencyPercent);
        Assert.True(restarted.AdditionalData!["FutureSettings"].GetProperty("Keep").GetBoolean());
        AssertSchemaOne(database);
    }

    [Fact]
    public async Task SqliteRoundTripPreservesFutureWidgetKindsNestedUnknownJsonAndOtherSettings()
    {
        var database = DatabasePath();
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"TransparencyPercent":31,"ScreenLockEnabled":false,"CustomWallpaperPath":"wallpapers/custom/fixture.png",
             "RecentApplicationIds":["app-a"],"ProxyConnection":{"Endpoint":"http://127.0.0.1:9097","ProtectedSecret":"fixture","FutureProxy":{"keep":true}},
             "Widgets":[{"Id":"timer","Kind":0,"Title":"计时","DurationSeconds":120,"RemainingSeconds":80,"EndsAtUtc":"2026-10-24T11:00:00+00:00","Left":-50,"Top":100,"FutureWidget":{"color":"cyan","nested":{"x":1}}},
                        {"Id":"future","Kind":99,"Title":"未知组件","Future":{"configuration":[1,2,3]}}],"FutureSettings":42}
            """)!;
        await store.SaveSettingsAsync(settings);
        var initial = (await store.LoadSettingsAsync())!;
        Assert.Equal(1, initial.Widgets[0].Scale);
        var controller = new DesktopWidgetController(initial.Widgets, async widgets =>
        {
            var current = (await store.LoadSettingsAsync())!;
            await store.SaveSettingsAsync(current with { Widgets = widgets });
        }, new ScriptFixture());
        Assert.True(await controller.UpdateAsync(initial.Widgets[0] with { Title = "新的名字" }));
        Assert.True(await controller.MoveAsync("timer", 100, 200));
        Assert.True(await controller.ResizeAsync("timer", 1.7));
        var restarted = (await new SqliteLauncherStore(database).LoadSettingsAsync())!;
        Assert.Equal(31, restarted.TransparencyPercent);
        Assert.False(restarted.ScreenLockEnabled);
        Assert.Equal(settings.CustomWallpaperPath, restarted.CustomWallpaperPath);
        Assert.Equal(settings.RecentApplicationIds, restarted.RecentApplicationIds);
        Assert.Equal("fixture", restarted.ProxyConnection.ProtectedSecret);
        Assert.True(restarted.ProxyConnection.AdditionalData!["FutureProxy"].GetProperty("keep").GetBoolean());
        Assert.Equal(42, restarted.AdditionalData!["FutureSettings"].GetInt32());
        var timer = restarted.Widgets[0];
        Assert.Equal("新的名字", timer.Title);
        Assert.Equal(100, timer.Left);
        Assert.Equal(200, timer.Top);
        Assert.Equal(1.7, timer.Scale);
        Assert.Equal(initial.Widgets[0].EndsAtUtc, timer.EndsAtUtc);
        Assert.Equal(1, timer.AdditionalData!["FutureWidget"].GetProperty("nested").GetProperty("x").GetInt32());
        Assert.Equal((DesktopWidgetKind)99, restarted.Widgets[1].Kind);
        Assert.Equal(3, restarted.Widgets[1].AdditionalData!["Future"].GetProperty("configuration").GetArrayLength());
        AssertSchemaOne(database);
    }

    private static DesktopWidget Timer() => new() { Id = "timer", Title = "计时", Kind = DesktopWidgetKind.Timer, DurationSeconds = 120, RemainingSeconds = 120 };
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static string DatabasePath()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "widgets-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        return Path.Combine(root, "fixture.db");
    }
    private static void AssertSchemaOne(string database)
    {
        using var connection = new SqliteConnection("Data Source=" + database);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => Zone;
    }

    private sealed class ScriptFixture : IWidgetScriptEngine
    {
        public bool Throw { get; init; }
        public bool UnexpectedChanges { get; init; }
        public List<string> Actions { get; } = [];
        public DateTimeOffset LastRenderNow { get; private set; }
        public DateOnly LastRenderToday { get; private set; }
        public WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today)
        {
            if (Throw) throw new InvalidOperationException("script fixture failure");
            LastRenderNow = now; LastRenderToday = today;
            var value = widget.Kind == DesktopWidgetKind.Timer ? DesktopWidgetController.Remaining(widget, now) : DesktopWidgetController.DaysRemaining(widget, today);
            return new WidgetDisplay(value.ToString(System.Globalization.CultureInfo.InvariantCulture), "fixture", 0, value == 0);
        }
        public DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now)
        {
            if (Throw) throw new InvalidOperationException("script fixture failure");
            Actions.Add(action);
            var remaining = DesktopWidgetController.Remaining(widget, now);
            var result = action switch
            {
                "start" => widget with { EndsAtUtc = now.AddSeconds(remaining > 0 ? remaining : widget.DurationSeconds) },
                "pause" => widget with { EndsAtUtc = null, RemainingSeconds = remaining },
                "reset" => widget with { EndsAtUtc = null, RemainingSeconds = widget.DurationSeconds },
                _ => throw new InvalidOperationException("unexpected action")
            };
            return UnexpectedChanges ? result with { Id = "unexpected", Title = "unexpected", IsVisible = false, Left = 999 } : result;
        }
    }
}
