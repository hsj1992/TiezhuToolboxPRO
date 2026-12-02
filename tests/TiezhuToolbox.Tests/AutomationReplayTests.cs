using OpenCvSharp;
using TiezhuToolbox.Modules.Automation;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class AutomationReplayTests
{
    private static AutoEnhancementOptions Options => AutoEnhancementOptions.CreateDefault(1, 200, 200,
        minimumDemandMatchScore: 0, level88Threshold: 28) with
        { UiTimeout = TimeSpan.FromSeconds(1), AnimationMinimumWait = TimeSpan.FromSeconds(1) };
    private static AutoEnhancementOptions EarlyCheckOptions => Options with
    {
        HeroicOnlyGambleSpeed = true,
        AnimationMinimumWait = TimeSpan.FromSeconds(4),
        AnimationEarlyCheckAfter = TimeSpan.FromSeconds(3),
    };

    [Theory]
    [InlineData(ProgressionPreset.Early)]
    [InlineData(ProgressionPreset.Standard)]
    public async Task Automatic_disposal_respects_the_equipment_page_progression_snapshot(ProgressionPreset preset)
    {
        var gear = Kept();
        gear.Level = 85;
        gear.SubStats[0].Value = "18%";
        var evaluation = Options.CaptureEvaluation() with { ProgressionPreset = preset };
        var shouldKeep = preset == ProgressionPreset.Early;
        Assert.Equal(shouldKeep ? EnhanceAdvice.Reforge : EnhanceAdvice.GiveUp,
            EquipmentEvaluationService.AnalyzeAdvice(gear, evaluation).Advice);
        var views = new List<View>
        {
            new("entry", AutomationGameScreen.EnhanceEquipment),
            new("decision", AutomationGameScreen.EnhanceEquipment, gear),
        };
        if (!shouldKeep)
        {
            views.Add(new("confirm", AutomationGameScreen.SellConfirmation));
            views.Add(new("end", AutomationGameScreen.Backpack));
        }

        using var replay = new Replay(views);
        using var runner = replay.Runner(Options with { EvaluationSnapshot = evaluation });
        var result = await runner.RunAsync(default);
        Assert.Equal(shouldKeep, result.StoppedForValuableEquipment);
        Assert.Equal(shouldKeep ? 0 : 1, result.Sold);
        Assert.Equal(shouldKeep ? [] : new[] { "decision:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData(EquipmentDisposalMethod.Sell, AutomationGameScreen.SellConfirmation, AutomationTemplate.Sell, AutomationTemplate.SellConfirmButton)]
    [InlineData(EquipmentDisposalMethod.Extract, AutomationGameScreen.ExtractConfirmation, AutomationTemplate.Extract, AutomationTemplate.ExtractConfirmButton)]
    public async Task Disposal_requires_the_matching_confirmation_and_a_new_frame(EquipmentDisposalMethod method,
        AutomationGameScreen confirmation, AutomationTemplate action, AutomationTemplate confirm)
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("decision", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("confirmation", confirmation), new("backpack", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options with { DisposalMethod = method });
        var result = await runner.RunAsync(default);
        Assert.Equal(1, result.Processed);
        Assert.Equal(method == EquipmentDisposalMethod.Sell ? 1 : 0, result.Sold);
        Assert.Equal(new[] { $"decision:{action}", $"confirmation:{confirm}" }, replay.Actions);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Disposal_reuses_both_navigation_frames_for_the_next_item()
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment),
            new("first", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("first-confirm", AutomationGameScreen.SellConfirmation),
            new("returned", AutomationGameScreen.Backpack),
            new("opened", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("second-confirm", AutomationGameScreen.SellConfirmation),
            new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options with { MaxEquipment = 2 });
        Assert.Equal(2, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { "first:Sell", "first-confirm:SellConfirmButton", "returned:BackpackEnhance",
            "opened:Sell", "second-confirm:SellConfirmButton" }, replay.Actions);
        Assert.Equal(new[] { "first", "opened" }, replay.RecognitionFrames);
        Assert.Equal(7, replay.CaptureBudgets.Count);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData("missing-button")]
    [InlineData("locked")]
    [InlineData("incomplete")]
    [InlineData("uncertain")]
    public async Task Navigation_frame_must_be_ready_and_trusted_before_it_can_drive_an_action(string condition)
    {
        var incomplete = new EquipmentInfo();
        var uncertain = Rejected();
        uncertain.OcrEvidence.Add(new("强化", "+0", "徽章", "+0", default, .5f, .5f, .99f,
            OcrFieldReviewState.NeedsReview));
        using var replay = new Replay([
            new("entry", AutomationGameScreen.Backpack),
            new("opened", AutomationGameScreen.EnhanceEquipment, condition == "uncertain" ? uncertain : incomplete,
                MissingButton: condition == "missing-button",
                LockButton: condition == "locked" ? new Rectangle(172, 632, 64, 62) : null),
            new("fresh", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("confirm", AutomationGameScreen.SellConfirmation),
            new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options);
        Assert.Equal(1, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { "entry:BackpackEnhance", "fresh:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        Assert.Equal(condition is "incomplete" or "uncertain" ? new[] { "opened", "fresh" } : new[] { "fresh" },
            replay.RecognitionFrames);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Successful_review_uses_its_own_frame_for_the_action()
    {
        var suspicious = Rejected();
        suspicious.OcrEvidence.Add(new("副属性1", "4%", "面板", "4%", default, .5f, .5f, .99f,
            OcrFieldReviewState.NeedsReview));
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("old", AutomationGameScreen.EnhanceEquipment, suspicious),
            new("review", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("confirm", AutomationGameScreen.SellConfirmation), new("backpack", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options);
        await runner.RunAsync(default);
        Assert.Equal(new[] { "review:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        Assert.DoesNotContain("old", replay.ButtonEvidence);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData(AutomationGameScreen.EnhanceEquipment)]
    [InlineData(AutomationGameScreen.Backpack)]
    [InlineData(AutomationGameScreen.Unknown)]
    public async Task Failed_review_or_changed_screen_never_clicks(AutomationGameScreen reviewScreen)
    {
        var invalid = Rejected();
        invalid.SubStats[0].Value = "99%";
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("bad", AutomationGameScreen.EnhanceEquipment, invalid),
            new("review", reviewScreen, invalid),
        ]);
        using var runner = replay.Runner(Options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(default));
        Assert.Empty(replay.Actions);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Enhancement_reuses_the_latest_settled_frame_after_closing_the_reward()
    {
        var before = OcrConfidenceTests.ValidGear();
        var after = Rejected();
        after.EnhanceLevel = 3;
        after.SubStats[0].RollCount = 1;
        after.SubStats[0].Value = "8%";
        using var replay = new Replay([
            new("entry", AutomationGameScreen.Backpack),
            new("before", AutomationGameScreen.EnhanceEquipment, before), new("popup", AutomationGameScreen.AutoRegisterPopup),
            new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true), new("animation", AutomationGameScreen.Unknown),
            new("reward", AutomationGameScreen.EnhancementRewardPopup), new("ready", AutomationGameScreen.EnhanceEquipment, after),
            new("confirm", AutomationGameScreen.SellConfirmation),
            new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options);
        var result = await runner.RunAsync(default);
        Assert.Equal(1, result.Enhanced);
        Assert.Equal(1, result.Sold);
        Assert.Equal(new[] { "entry:BackpackEnhance", "before:AutoRegister", "popup:Target3", "materials:ReadyEnhance",
            "reward:RewardClose", "ready:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        Assert.Equal(new[] { "before", "ready" }, replay.RecognitionFrames);
        Assert.Equal(9, replay.CaptureBudgets.Count);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unreliable_or_still_old_settled_reading_recaptures_before_an_action(bool uncertain)
    {
        var before = OcrConfidenceTests.ValidGear();
        var after = Rejected();
        after.EnhanceLevel = 3;
        after.SubStats[0].RollCount = 1;
        after.SubStats[0].Value = "8%";
        var settled = uncertain ? after.Copy() : before;
        if (uncertain)
            settled.OcrEvidence.Add(new("强化", "+3", "徽章", "+3", default, .5f, .5f, .99f,
                OcrFieldReviewState.NeedsReview));

        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("before", AutomationGameScreen.EnhanceEquipment, before),
            new("popup", AutomationGameScreen.AutoRegisterPopup), new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true),
            new("settled", AutomationGameScreen.EnhanceEquipment, settled), new("fresh", AutomationGameScreen.EnhanceEquipment, after),
            new("confirm", AutomationGameScreen.SellConfirmation), new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options);
        Assert.Equal(1, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { "before", "settled", "fresh" }, replay.RecognitionFrames);
        Assert.Equal(new[] { "before:AutoRegister", "popup:Target3", "materials:ReadyEnhance", "fresh:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Early_completion_can_continue_after_three_seconds_with_one_trusted_read()
    {
        var (before, after) = SpeedGambleEquipment();
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("before", AutomationGameScreen.EnhanceEquipment, before),
            new("popup", AutomationGameScreen.AutoRegisterPopup), new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true),
            new("early", AutomationGameScreen.EnhanceEquipment, after),
            new("confirm", AutomationGameScreen.SellConfirmation), new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(EarlyCheckOptions);
        Assert.Equal(1, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { TimeSpan.FromSeconds(3) }, replay.Delays);
        Assert.Equal(new[] { "before", "early" }, replay.RecognitionFrames);
        Assert.Equal(new[] { "before:AutoRegister", "popup:Target3", "materials:ReadyEnhance", "early:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData("old-level")]
    [InlineData("uncertain")]
    [InlineData("other-set")]
    [InlineData("reward")]
    [InlineData("materials")]
    [InlineData("missing-register")]
    public async Task Inconclusive_early_check_falls_back_before_it_can_click(string condition)
    {
        var (before, after) = SpeedGambleEquipment();
        var candidate = condition == "old-level" ? before : after.Copy();
        if (condition == "uncertain")
            candidate.OcrEvidence.Add(new("强化", "+3", "徽章", "+3", default, .5f, .5f, .99f,
                OcrFieldReviewState.NeedsReview));
        if (condition == "other-set")
            candidate.SetName = "免疫套装";
        var earlyScreen = condition == "reward" ? AutomationGameScreen.EnhancementRewardPopup : AutomationGameScreen.EnhanceEquipment;

        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("before", AutomationGameScreen.EnhanceEquipment, before),
            new("popup", AutomationGameScreen.AutoRegisterPopup), new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true),
            new("early", earlyScreen, candidate, Materials: condition == "materials", MissingButton: condition == "missing-register"),
            new("after", AutomationGameScreen.EnhanceEquipment, after),
            new("confirm", AutomationGameScreen.SellConfirmation), new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(EarlyCheckOptions);
        Assert.Equal(1, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(990) }, replay.Delays);
        Assert.Equal(new[] { "before:AutoRegister", "popup:Target3", "materials:ReadyEnhance", "after:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        replay.AssertReleased();
    }

    private static (EquipmentInfo Before, EquipmentInfo After) SpeedGambleEquipment()
    {
        var before = OcrConfidenceTests.ValidGear();
        before.Quality = "英雄武器";
        before.SubStats.RemoveAt(3);
        before.Score = EquipmentScoreCalculator.Calculate(before.SubStats);
        var after = before.Copy();
        after.EnhanceLevel = 3;
        after.SubStats[1].Value = "9%";
        after.SubStats[1].RollCount = 1;
        after.Score = EquipmentScoreCalculator.Calculate(after.SubStats);
        return (before, after);
    }

    [Fact]
    public async Task Wrong_confirmation_or_missing_button_stops_before_confirmation()
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("bad", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("wrong", AutomationGameScreen.ExtractConfirmation),
        ]);
        using var runner = replay.Runner(Options);
        await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(default));
        Assert.Equal(new[] { "bad:Sell" }, replay.Actions);
        replay.AssertReleased();
        using var missing = new Replay([new("entry", AutomationGameScreen.Backpack, MissingButton: true)]);
        using var other = missing.Runner(Options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.RunAsync(default));
        Assert.Empty(missing.Actions);
        missing.AssertReleased();
    }

    [Fact]
    public async Task Polling_passes_remaining_budget_and_rejects_a_late_matching_frame()
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.Backpack),
            new("still", AutomationGameScreen.Backpack),
            new("late", AutomationGameScreen.EnhanceEquipment, CaptureDuration: TimeSpan.FromMilliseconds(700)),
        ]);
        using var runner = replay.Runner(Options);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(default));
        Assert.Contains("等待强化装备界面超时", error.Message);
        Assert.Equal(new[] { TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(640) }, replay.CaptureBudgets);
        Assert.Equal(new[] { "entry:BackpackEnhance" }, replay.Actions);
        Assert.Empty(replay.RecognitionFrames);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Cancellation_and_disconnect_do_not_leave_frames_or_click_after_stop()
    {
        using var cts = new CancellationTokenSource();
        using var replay = new Replay([new("entry", AutomationGameScreen.Backpack)]) { CancelOnFind = cts };
        using var runner = replay.Runner(Options);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cts.Token));
        Assert.Empty(replay.Actions);
        replay.AssertReleased();
        using var offline = new Replay([new("entry", AutomationGameScreen.EnhanceEquipment)]) { FailCaptureNumber = 2 };
        using var disconnected = offline.Runner(Options);
        await Assert.ThrowsAsync<IOException>(() => disconnected.RunAsync(default));
        Assert.Empty(offline.Actions);
        offline.AssertReleased();
    }

    [Fact]
    public async Task Keeping_at_the_processing_limit_does_not_select_another_item()
    {
        var keep = Kept();
        using var replay = new Replay([new("entry", AutomationGameScreen.EnhanceEquipment), new("keep", AutomationGameScreen.EnhanceEquipment, keep)]);
        using var runner = replay.Runner(Options);
        Assert.True((await runner.RunAsync(default)).StoppedForValuableEquipment);
        Assert.Empty(replay.Actions);
        replay.AssertReleased();
        using var returning = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("keep", AutomationGameScreen.EnhanceEquipment, keep),
        ]);
        using var continued = returning.Runner(Options with { StopOnValuableEquipment = false });
        Assert.Equal(1, (await continued.RunAsync(default)).Processed);
        Assert.Empty(returning.Actions);
        returning.AssertReleased();
        using var stuck = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("keep", AutomationGameScreen.EnhanceEquipment, keep),
            new("before-back", AutomationGameScreen.EnhanceEquipment), new("stuck", AutomationGameScreen.Unknown),
        ]);
        using var stuckRunner = stuck.Runner(Options with { StopOnValuableEquipment = false, MaxEquipment = 2 });
        await Assert.ThrowsAsync<TimeoutException>(() => stuckRunner.RunAsync(default));
        Assert.Equal(new[] { "before-back:Back" }, stuck.Actions);
        stuck.AssertReleased();
    }

    [Fact]
    public async Task Keeping_continues_with_the_gear_the_backpack_already_selected()
    {
        using var replay = new Replay([
            .. AfterKeeping(Kept(), Rejected()),
            new("confirm", AutomationGameScreen.SellConfirmation), new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options with { StopOnValuableEquipment = false, MaxEquipment = 2 });
        var result = await runner.RunAsync(default);
        Assert.Equal(2, result.Processed);
        Assert.Equal(1, result.Sold);
        Assert.Equal(new[] { "before-back:Back", "returned:BackpackEnhance", "current:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Same_retained_gear_advances_to_the_verified_next_slot_without_disposing_it()
    {
        var keep = Kept();
        using var replay = new Replay([
            .. AfterKeeping(keep, keep),
            new("before-next", AutomationGameScreen.EnhanceEquipment),
            new("old-slot", AutomationGameScreen.Backpack, Selection: new BackpackSelection(0, new System.Drawing.Point(360, 194))),
            new("new-slot", AutomationGameScreen.Backpack, Selection: new BackpackSelection(1, null)),
            new("different", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("confirm", AutomationGameScreen.SellConfirmation), new("end", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options with { StopOnValuableEquipment = false, MaxEquipment = 2 });
        Assert.Equal(2, (await runner.RunAsync(default)).Processed);
        Assert.Equal(new[] { "before-back:Back", "returned:BackpackEnhance", "before-next:Back", "old-slot:SelectNext",
            "new-slot:BackpackEnhance", "different:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        Assert.Contains(new System.Drawing.Point(360, 194), replay.Taps);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Matching_attributes_in_the_next_slot_and_a_reset_selection_stop_without_processing_again()
    {
        var keep = Kept();
        var first = new BackpackSelection(0, new System.Drawing.Point(360, 194));
        using var replay = new Replay([
            .. AfterKeeping(keep, keep),
            new("before-next", AutomationGameScreen.EnhanceEquipment),
            new("old-slot", AutomationGameScreen.Backpack, Selection: first),
            new("new-slot", AutomationGameScreen.Backpack, Selection: new BackpackSelection(1, null)),
            new("match", AutomationGameScreen.EnhanceEquipment, keep),
            new("before-reset", AutomationGameScreen.EnhanceEquipment),
            new("reset-slot", AutomationGameScreen.Backpack, Selection: first),
        ]);
        using var runner = replay.Runner(Options with { StopOnValuableEquipment = false, MaxEquipment = 2 });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(default));
        Assert.Contains("选中位置已回退", error.Message);
        Assert.Equal(new[] { "before-back:Back", "returned:BackpackEnhance", "before-next:Back", "old-slot:SelectNext",
            "new-slot:BackpackEnhance", "before-reset:Back" }, replay.Actions);
        Assert.Equal(1, runner.GetSummary().Processed);
        replay.AssertReleased();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("last-visible")]
    [InlineData("wrong-slot")]
    [InlineData("unchanged-slot")]
    public async Task Unconfirmed_next_selection_never_continues_processing(string condition)
    {
        var keep = Kept();
        BackpackSelection? original = condition switch
        {
            "missing" => null,
            "last-visible" => new BackpackSelection(15, null),
            _ => new BackpackSelection(0, new System.Drawing.Point(360, 194)),
        };
        var actual = new BackpackSelection(condition == "wrong-slot" ? 2 : 0, null);
        using var replay = new Replay([
            .. AfterKeeping(keep, keep),
            new("before-next", AutomationGameScreen.EnhanceEquipment),
            new("old-slot", AutomationGameScreen.Backpack, Selection: original),
            new("after-selection", AutomationGameScreen.Backpack, Selection: actual),
        ]);
        using var runner = replay.Runner(Options with { StopOnValuableEquipment = false, MaxEquipment = 2 });
        if (condition == "unchanged-slot")
            await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(default));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(default));
        var expected = new List<string> { "before-back:Back", "returned:BackpackEnhance", "before-next:Back" };
        if (condition is "wrong-slot" or "unchanged-slot") expected.Add("old-slot:SelectNext");
        Assert.Equal(expected, replay.Actions);
        Assert.Equal(1, runner.GetSummary().Processed);
        replay.AssertReleased();
    }

    private static View[] AfterKeeping(EquipmentInfo kept, EquipmentInfo current) =>
    [
        new("entry", AutomationGameScreen.EnhanceEquipment), new("keep", AutomationGameScreen.EnhanceEquipment, kept),
        new("before-back", AutomationGameScreen.EnhanceEquipment), new("returned", AutomationGameScreen.Backpack),
        new("current", AutomationGameScreen.EnhanceEquipment, current),
    ];

    private static EquipmentInfo Kept()
    {
        var keep = Rejected();
        keep.Level = 90;
        keep.EnhanceLevel = 15;
        keep.SubStats = [new() { Name = "攻击力", Value = "32%", RollCount = 3 },
            new() { Name = "生命值", Value = "14%", RollCount = 1 }, new() { Name = "暴击率", Value = "8%", RollCount = 1 },
            new() { Name = "效果命中", Value = "8%" }];
        keep.Score = EquipmentScoreCalculator.Calculate(keep.SubStats);
        return keep;
    }

    [Fact]
    public async Task Locked_icon_is_unlocked_on_its_own_frame_before_level_recognition()
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment),
            new("locked", AutomationGameScreen.EnhanceEquipment, LockButton: new Rectangle(172, 632, 64, 62)),
            new("clear", AutomationGameScreen.EnhanceEquipment, Rejected()),
            new("confirm", AutomationGameScreen.SellConfirmation),
            new("backpack", AutomationGameScreen.Backpack),
        ]);
        using var runner = replay.Runner(Options);
        Assert.Equal(1, (await runner.RunAsync(default)).Sold);
        Assert.Equal(new[] { "locked:Unlock", "clear:Sell", "confirm:SellConfirmButton" }, replay.Actions);
        Assert.DoesNotContain("locked", replay.ButtonEvidence);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Reading_lock_is_restored_when_the_equipment_is_kept()
    {
        var keep = Rejected();
        keep.Level = 90;
        keep.EnhanceLevel = 15;
        keep.SubStats = [new() { Name = "攻击力", Value = "32%", RollCount = 3 },
            new() { Name = "生命值", Value = "14%", RollCount = 1 }, new() { Name = "暴击率", Value = "8%", RollCount = 1 },
            new() { Name = "效果命中", Value = "8%" }];
        keep.Score = EquipmentScoreCalculator.Calculate(keep.SubStats);
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment),
            new("locked", AutomationGameScreen.EnhanceEquipment, LockButton: new Rectangle(172, 632, 64, 62)),
            new("clear", AutomationGameScreen.EnhanceEquipment, keep),
            new("relock", AutomationGameScreen.EnhanceEquipment, UnlockedButton: true),
        ]);
        using var runner = replay.Runner(Options);
        Assert.True((await runner.RunAsync(default)).StoppedForValuableEquipment);
        Assert.Equal(new[] { "locked:Unlock", "relock:Relock" }, replay.Actions);
        replay.AssertReleased();
    }

    private static EquipmentInfo Rejected()
    {
        var info = OcrConfidenceTests.ValidGear();
        info.SubStats = [new() { Name = "攻击力", Value = "4%" }, new() { Name = "生命值", Value = "4%" },
            new() { Name = "暴击率", Value = "3%" }, new() { Name = "效果命中", Value = "4%" }];
        info.Score = EquipmentScoreCalculator.Calculate(info.SubStats);
        return info;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_materials_or_stuck_animation_never_issues_another_enhancement(bool animation)
    {
        var views = new List<View> { new("entry", AutomationGameScreen.EnhanceEquipment),
            new("decision", AutomationGameScreen.EnhanceEquipment, OcrConfidenceTests.ValidGear()),
            new("popup", AutomationGameScreen.AutoRegisterPopup) };
        if (animation) views.Add(new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true));
        views.Add(new("stuck", AutomationGameScreen.Unknown));
        using var replay = new Replay(views);
        using var runner = replay.Runner(Options);
        await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(default));
        Assert.Equal(animation ? 3 : 2, replay.Actions.Count);
        Assert.DoesNotContain(replay.Actions, action => action.Contains("Confirm", StringComparison.Ordinal));
        replay.AssertReleased();
    }

    [Fact]
    public async Task Unchanged_enhancement_level_stops_without_disposing_the_equipment()
    {
        using var replay = new Replay([
            new("entry", AutomationGameScreen.EnhanceEquipment), new("before", AutomationGameScreen.EnhanceEquipment, OcrConfidenceTests.ValidGear()),
            new("popup", AutomationGameScreen.AutoRegisterPopup), new("materials", AutomationGameScreen.EnhanceEquipment, Materials: true),
            new("ready", AutomationGameScreen.EnhanceEquipment, OcrConfidenceTests.ValidGear()),
            new("unchanged", AutomationGameScreen.EnhanceEquipment, OcrConfidenceTests.ValidGear()),
        ]);
        using var runner = replay.Runner(Options);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(default));
        Assert.Contains("强化结果校验失败", error.Message);
        Assert.Equal(3, replay.Actions.Count);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Detection_failure_while_waiting_releases_the_current_frame()
    {
        using var replay = new Replay([new("entry", AutomationGameScreen.Backpack), new("failure", AutomationGameScreen.Unknown)])
            { FailDetectName = "failure" };
        using var runner = replay.Runner(Options);
        await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(default));
        Assert.Single(replay.Actions);
        replay.AssertReleased();
    }

    [Fact]
    public async Task Screenshot_from_another_device_cannot_drive_an_action()
    {
        using var replay = new Replay([new("entry", AutomationGameScreen.Backpack)]) { DeviceSerial = "foreign" };
        using var runner = replay.Runner(Options);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(default));
        Assert.Contains("设备不一致", error.Message);
        Assert.Empty(replay.Actions);
        replay.AssertReleased();
    }

    private sealed record View(string Name, AutomationGameScreen Screen, EquipmentInfo? Info = null,
        bool Materials = false, bool MissingButton = false, Rectangle? LockButton = null, bool UnlockedButton = false,
        TimeSpan? CaptureDuration = null, BackpackSelection? Selection = null);

    private sealed class Replay(IReadOnlyList<View> views) : IAutomationRuntime, IAutomationPerception, IDisposable
    {
        private static readonly byte[] Png = CreatePng();
        private readonly Dictionary<long, View> _views = new();
        private readonly List<ScreenshotFrame> _frames = [];
        private int _captures;
        private string _current = "";
        private AutomationTemplate? _lastButton;
        private string? _pendingTap;
        public List<string> Actions { get; } = [];
        public List<System.Drawing.Point> Taps { get; } = [];
        public List<string> ButtonEvidence { get; } = [];
        public List<TimeSpan> CaptureBudgets { get; } = [];
        public List<string> RecognitionFrames { get; } = [];
        public List<TimeSpan> Delays { get; } = [];
        public TimeSpan Elapsed { get; private set; }
        public CancellationTokenSource? CancelOnFind { get; init; }
        public int FailCaptureNumber { get; init; }
        public string? FailDetectName { get; init; }
        public string DeviceSerial { get; init; } = "replay";
        public AutoEnhancementRunner Runner(AutoEnhancementOptions options) => new("replay", options, this, this);

        public Task<ScreenshotFrame> CaptureAsync(TimeSpan timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CaptureBudgets.Add(timeout);
            _captures++;
            if (_captures == FailCaptureNumber) throw new IOException("回放：ADB 断连");
            var view = views[Math.Min(_captures - 1, views.Count - 1)];
            var frame = ScreenshotFrame.Create(DeviceSerial, Png);
            _views.Add(frame.FrameNumber, view);
            _frames.Add(frame);
            _current = view.Name;
            _lastButton = null;
            _pendingTap = null;
            Elapsed += view.CaptureDuration ?? TimeSpan.FromMilliseconds(10);
            return Task.FromResult(frame);
        }
        public Task TapAsync(int x, int y, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Taps.Add(new System.Drawing.Point(x, y));
            Actions.Add(_current + ":" + (_pendingTap ?? _lastButton?.ToString() ?? "SelectNext"));
            _pendingTap = null;
            return Task.CompletedTask;
        }
        public Task PressBackAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Actions.Add(_current + ":Back");
            return Task.CompletedTask;
        }
        public Task DelayAsync(TimeSpan delay, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Delays.Add(delay);
            Elapsed += delay;
            return Task.CompletedTask;
        }
        public AutomationGameScreen DetectScreen(ScreenshotFrame frame, out double confidence)
        {
            Assert.False(frame.Mat.IsDisposed);
            if (_views[frame.FrameNumber].Name == FailDetectName) throw new IOException("回放：页面检测失败");
            confidence = .99;
            return _views[frame.FrameNumber].Screen;
        }
        public AutomationTemplateMatch Find(ScreenshotFrame frame, AutomationTemplate template)
        {
            Assert.False(frame.Mat.IsDisposed);
            var view = _views[frame.FrameNumber];
            ButtonEvidence.Add(view.Name);
            _pendingTap = null;
            _lastButton = template;
            CancelOnFind?.Cancel();
            return new(template, new((int)template * 2, 4, 2, 2), view.MissingButton ? .1 : .99);
        }
        public bool HasRegisteredMaterials(ScreenshotFrame frame) => _views[frame.FrameNumber].Materials;
        public BackpackSelection? FindBackpackSelection(ScreenshotFrame frame)
        {
            Assert.False(frame.Mat.IsDisposed);
            return _views[frame.FrameNumber].Selection;
        }
        public Rectangle? FindEnhanceScreenLockedButton(ScreenshotFrame frame)
        {
            var button = _views[frame.FrameNumber].LockButton;
            if (button.HasValue)
                _pendingTap = "Unlock";
            return button;
        }
        public Rectangle? FindEnhanceScreenUnlockedButton(ScreenshotFrame frame)
        {
            if (!_views[frame.FrameNumber].UnlockedButton)
                return null;
            _pendingTap = "Relock";
            return new Rectangle(180, 640, 48, 48);
        }
        public Task<EquipmentInfo> RecognizeAsync(ScreenshotFrame frame, string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.False(frame.Mat.IsDisposed);
            RecognitionFrames.Add(_views[frame.FrameNumber].Name);
            return Task.FromResult(_views[frame.FrameNumber].Info!.Copy());
        }
        public void AssertReleased() => Assert.All(_frames, frame => Assert.True(frame.Mat.IsDisposed));
        public void Dispose() { foreach (var frame in _frames) frame.Dispose(); }
        private static byte[] CreatePng()
        {
            using var mat = new Mat(32, 64, MatType.CV_8UC3, Scalar.Black);
            Cv2.ImEncode(".png", mat, out var bytes);
            return bytes;
        }
    }
}
