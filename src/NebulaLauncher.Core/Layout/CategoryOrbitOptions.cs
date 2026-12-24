namespace NebulaLauncher.Core.Layout;

// Presentation defaults are independent of persisted user settings and the background asset.
public sealed record CategoryOrbitOptions
{
    public double UpperLeftDirectionDegrees { get; init; } = 215;
    public double SectorSpanDegrees { get; init; } = 56;
    public double MaximumSectorSpanDegrees { get; init; } = 84;

    public void Validate()
    {
        if (!double.IsFinite(UpperLeftDirectionDegrees) || !double.IsFinite(SectorSpanDegrees) ||
            !double.IsFinite(MaximumSectorSpanDegrees) || MaximumSectorSpanDegrees < SectorSpanDegrees ||
            MaximumSectorSpanDegrees >= 88 || SectorSpanDegrees <= 0 || UpperLeftDirectionDegrees - SectorSpanDegrees / 2 <= 180 ||
            UpperLeftDirectionDegrees + SectorSpanDegrees / 2 >= 270)
            throw new ArgumentOutOfRangeException(nameof(CategoryOrbitOptions), "Category sectors must stay in opposite upper-left and lower-right quadrants.");
    }
}
