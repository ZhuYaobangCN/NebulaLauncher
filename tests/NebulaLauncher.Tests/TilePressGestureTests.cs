using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class TilePressGestureTests
{
    private static readonly LayoutPoint Start = new(120, 80);
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(550);

    [Fact]
    public void BriefPressProducesOneClickWithoutRequestingDrag()
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Pending, Advance(gesture, 100));
        Assert.True(gesture.IsPending);
        Assert.True(Release(gesture, 200));
        Assert.False(gesture.IsPending);
        Assert.False(Release(gesture, 201));
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 600));
    }

    [Theory]
    [InlineData(549, TilePressDecision.Pending)]
    [InlineData(550, TilePressDecision.Hold)]
    [InlineData(900, TilePressDecision.Hold)]
    public void HoldStartsAtDeadlineEvenWhenTimerSampleArrivesLate(int milliseconds, TilePressDecision expected)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(expected, Advance(gesture, milliseconds));
        Assert.Equal(expected == TilePressDecision.Pending, gesture.IsPending);
    }

    [Fact]
    public void CompletedHoldCannotRequestAnotherDragOrReleaseClick()
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Hold, Advance(gesture, 550));
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 1000));
        Assert.False(Release(gesture, 1001));
        gesture.Cancel();
        Assert.False(Release(gesture, 1002));
    }

    [Theory]
    [InlineData(549, true)]
    [InlineData(550, false)]
    [InlineData(900, false)]
    public void ReleasingAfterDeadlineCannotLaunchWhenTimerHasNotRun(int milliseconds, bool click)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(click, Release(gesture, milliseconds));
        Assert.False(gesture.IsPending);
    }

    [Fact]
    public void SmallJitterKeepsOriginalGrabPointAndAllowsHold()
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Pending, Advance(gesture, 100, new(123.9, 77.1)));
        Assert.Equal(TilePressDecision.Pending, Advance(gesture, 300, new(117, 83)));
        Assert.Equal(Start, gesture.Start);
        Assert.Equal(TilePressDecision.Hold, Advance(gesture, 550, new(121, 79)));
        Assert.Equal(Start, gesture.Start);
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(-4, 0)]
    [InlineData(0, 4)]
    [InlineData(0, -4)]
    [InlineData(8, 8)]
    public void MovingToDragThresholdCancelsHoldAndClick(double dx, double dy)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 100, new(Start.X + dx, Start.Y + dy)));
        Assert.False(gesture.IsPending);
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 600));
        Assert.False(Release(gesture, 150));
    }

    [Fact]
    public void MovementAtReleaseIsCheckedEvenWithoutAnIntermediateSample()
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.False(Release(gesture, 100, new(Start.X, Start.Y + 4)));
        Assert.False(gesture.IsPending);
    }

    [Fact]
    public void SeparateHorizontalAndVerticalThresholdsFollowSystemDragDimensions()
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Pending, gesture.Advance(TimeSpan.FromMilliseconds(200), new(124, 82.9),
            true, true, 5, 3));
        Assert.Equal(TilePressDecision.Cancelled, gesture.Advance(TimeSpan.FromMilliseconds(250), new(124, 83),
            true, true, 5, 3));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LostButtonOrSceneContextCancelsPendingHold(bool leftPressed, bool contextValid)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Cancelled, gesture.Advance(Delay, Start, leftPressed, contextValid, 4, 4));
        Assert.False(gesture.IsPending);
        Assert.False(Release(gesture, 100));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ReleaseOutsideTileOrAfterSceneChangeCannotClick(bool contextValid, bool insideTile)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.False(gesture.Release(TimeSpan.FromMilliseconds(100), Start, contextValid, insideTile, 4, 4));
        Assert.False(gesture.IsPending);
    }

    [Fact]
    public void ExplicitCancellationIsPermanentForThisPress()
    {
        var gesture = new TilePressGesture(Start, Delay);
        gesture.Cancel();
        gesture.Cancel();
        Assert.False(gesture.IsPending);
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 550));
        Assert.False(Release(gesture, 100));
    }

    [Fact]
    public void NegativeOrRegressingElapsedTimeCancelsWithoutClick()
    {
        var negative = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Cancelled, Advance(negative, -1));
        Assert.False(Release(negative, 100));

        var backward = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Pending, Advance(backward, 300));
        Assert.Equal(TilePressDecision.Cancelled, Advance(backward, 299));

        var release = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Pending, Advance(release, 300));
        Assert.False(Release(release, 299));
    }

    [Theory]
    [InlineData(double.NaN, 80)]
    [InlineData(120, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 80)]
    public void InvalidPointerSamplesCancelPendingGesture(double x, double y)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Cancelled, Advance(gesture, 550, new(x, y)));
        Assert.False(gesture.IsPending);
        Assert.False(Release(gesture, 100));

        var released = new TilePressGesture(Start, Delay);
        Assert.False(Release(released, 100, new(x, y)));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(-1, 4)]
    [InlineData(4, 0)]
    [InlineData(4, -1)]
    [InlineData(double.NaN, 4)]
    [InlineData(4, double.PositiveInfinity)]
    public void InvalidThresholdsCancelRatherThanAcceptingAnUnsafeHold(double horizontal, double vertical)
    {
        var gesture = new TilePressGesture(Start, Delay);
        Assert.Equal(TilePressDecision.Cancelled, gesture.Advance(Delay, Start, true, true, horizontal, vertical));
        Assert.False(gesture.IsPending);

        var released = new TilePressGesture(Start, Delay);
        Assert.False(released.Release(TimeSpan.FromMilliseconds(100), Start, true, true, horizontal, vertical));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ConstructionRejectsNonpositiveHoldDelay(int milliseconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TilePressGesture(Start, TimeSpan.FromMilliseconds(milliseconds)));

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void ConstructionRejectsInvalidStartingCoordinates(double x, double y) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TilePressGesture(new(x, y), Delay));

    private static TilePressDecision Advance(TilePressGesture gesture, int milliseconds, LayoutPoint? point = null) =>
        gesture.Advance(TimeSpan.FromMilliseconds(milliseconds), point ?? Start, true, true, 4, 4);

    private static bool Release(TilePressGesture gesture, int milliseconds, LayoutPoint? point = null) =>
        gesture.Release(TimeSpan.FromMilliseconds(milliseconds), point ?? Start, true, true, 4, 4);
}
