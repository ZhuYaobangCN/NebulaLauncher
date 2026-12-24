using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.Tests;

public sealed class ProportionalResizeGestureTests
{
    [Fact]
    public void HorizontalPointerMovementGrowsMonotonicallyWithoutMovingGripFeedback()
    {
        var gesture = Create(); var previous = 1d;
        for (var x = 1010d; x <= 1300; x += 10)
        {
            var scale = gesture.ScaleAt(x, 500);
            Assert.True(scale > previous);
            // Layout/Thumb deltas may repeat or reverse after the grip moves; the
            // same physical pointer position must always produce the same size.
            for (var repeat = 0; repeat < 4; repeat++) Assert.Equal(scale, gesture.ScaleAt(x, 500));
            previous = scale;
        }
    }

    [Fact]
    public void DiagonalMovementRespectsTheOriginalAspectRatio()
    {
        Assert.Equal(1.5, Create().ScaleAt(1180, 595), 12);
        Assert.Equal(0.75, Create().ScaleAt(910, 452.5), 12);
    }

    [Fact]
    public void PointerReturningToOriginRestoresTheStartingScaleAfterAClamp()
    {
        var gesture = Create();
        Assert.Equal(2, gesture.ScaleAt(10000, 10000));
        Assert.Equal(.65, gesture.ScaleAt(-10000, -10000));
        Assert.Equal(1, gesture.ScaleAt(1000, 500));
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void FixedDpiConvertsPhysicalMovementToTheSameLogicalScale(double dpi)
    {
        var gesture = new ProportionalResizeGesture(360, 190, 1, -1200, -300, dpi, dpi, .65, 2);
        Assert.Equal(1.5, gesture.ScaleAt(-1200 + 180 * dpi, -300 + 95 * dpi), 12);
    }

    [Fact]
    public void SystemStatusHeightAndNonUniformDeviceTransformsUseTheirOwnDiagonal()
    {
        var gesture = new ProportionalResizeGesture(360, 270, 1.25, 1000, 500, 1.5, 2, .65, 2);
        Assert.Equal(1.5, gesture.ScaleAt(1135, 635), 12);
    }

    [Fact]
    public void AStationaryPointerCannotAccumulateAnotherResize()
    {
        var gesture = Create();
        for (var iteration = 0; iteration < 500; iteration++) Assert.Equal(1, gesture.ScaleAt(1000, 500));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(double.NaN, 1)]
    [InlineData(1, double.PositiveInfinity)]
    public void InvalidDpiIsRejectedInsteadOfProducingAMinimumSizedWindow(double x, double y) =>
        Assert.Throws<ArgumentException>(() => new ProportionalResizeGesture(360, 190, 1, 1000, 500, x, y, .65, 2));

    private static ProportionalResizeGesture Create() => new(360, 190, 1, 1000, 500, 1, 1, .65, 2);
}
