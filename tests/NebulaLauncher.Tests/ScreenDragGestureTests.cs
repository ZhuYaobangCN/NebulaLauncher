using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.Tests;

public sealed class ScreenDragGestureTests
{
    [Fact]
    public void AClickAndSubthresholdMovementDoNotStartADrag()
    {
        var gesture = new ScreenDragGesture(1080, 550, 1000, 500, 4, 6);
        foreach (var (x, y) in new[] { (1080d, 550d), (1083d, 555d), (1077d, 545d), (1080d, 550d) })
        {
            Assert.False(gesture.TryMove(x, y, out var left, out var top));
            Assert.Equal((1000d, 500d), (left, top));
        }
    }

    [Theory]
    [InlineData(1084, 550, 1004, 500)]
    [InlineData(1076, 550, 996, 500)]
    [InlineData(1080, 556, 1000, 506)]
    [InlineData(1080, 544, 1000, 494)]
    public void EitherAxisCanStartTheDragAtItsThreshold(double x, double y, double expectedLeft, double expectedTop)
    {
        var gesture = new ScreenDragGesture(1080, 550, 1000, 500, 4, 6);
        Assert.True(gesture.TryMove(x, y, out var left, out var top));
        Assert.Equal((expectedLeft, expectedTop), (left, top));
    }

    [Fact]
    public void TheInitialGrabOffsetDoesNotJumpToThePointer()
    {
        var gesture = new ScreenDragGesture(-1120, -250, -1200, -300, 4, 4);
        Assert.True(gesture.TryMove(-1100, -220, out var left, out var top));
        Assert.Equal((-1180d, -270d), (left, top));
        Assert.Equal((80d, 50d), (-1100 - left, -220 - top));
    }

    [Fact]
    public void RepeatedScreenCoordinatesDoNotAccumulatePositionFeedback()
    {
        var gesture = new ScreenDragGesture(-1120, -250, -1200, -300, 4, 4);
        for (var repeat = 0; repeat < 100; repeat++)
        {
            Assert.True(gesture.TryMove(100, 50, out var left, out var top));
            Assert.Equal((20d, 0d), (left, top));
        }
    }

    [Fact]
    public void AnActiveDragCanReturnThroughTheThresholdToTheExactOrigin()
    {
        var gesture = new ScreenDragGesture(80, 50, 0, 0, 4, 4);
        Assert.True(gesture.TryMove(100, 100, out _, out _));
        Assert.True(gesture.TryMove(81, 51, out var left, out var top));
        Assert.Equal((1d, 1d), (left, top));
        Assert.True(gesture.TryMove(80, 50, out left, out top));
        Assert.Equal((0d, 0d), (left, top));
    }

    [Theory]
    [InlineData(double.NaN, 0, 0, 0, 4, 4)]
    [InlineData(0, double.PositiveInfinity, 0, 0, 4, 4)]
    [InlineData(0, 0, double.NegativeInfinity, 0, 4, 4)]
    [InlineData(0, 0, 0, double.NaN, 4, 4)]
    [InlineData(0, 0, 0, 0, double.NaN, 4)]
    [InlineData(0, 0, 0, 0, 4, double.PositiveInfinity)]
    [InlineData(0, 0, 0, 0, 0, 4)]
    [InlineData(0, 0, 0, 0, 4, -1)]
    public void InvalidOriginsAndThresholdsAreRejected(double pointerX, double pointerY, double left, double top, double thresholdX, double thresholdY) =>
        Assert.Throws<ArgumentException>(() => new ScreenDragGesture(pointerX, pointerY, left, top, thresholdX, thresholdY));

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void InvalidUpdatesDoNotPoisonTheDragOrigin(double x, double y)
    {
        var gesture = new ScreenDragGesture(10, 10, -50, -50, 4, 4);
        Assert.Throws<ArgumentException>(() => gesture.TryMove(x, y, out _, out _));
        Assert.True(gesture.TryMove(20, 20, out var left, out var top));
        Assert.Equal((-40d, -40d), (left, top));
    }
}
