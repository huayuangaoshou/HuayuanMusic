namespace HuayuanPreview.R2;

internal sealed class SpectrumBands(int count)
{
    private readonly (int Start, int End)[] ranges = new (int, int)[count];
    private readonly double[] targets = new double[count];
    private readonly double[] levels = new double[count];
    private readonly double[] echo = new double[count];
    internal ReadOnlySpan<double> Echo => echo;
    private int sampleRate;

    internal ReadOnlySpan<double> Levels => levels;

    internal void Clear() { Array.Clear(levels); Array.Clear(echo); }

    internal void Update(ReadOnlySpan<float> magnitudes, int frequency)
    {
        if (sampleRate != frequency)
        {
            sampleRate = frequency;
            var width = (double)frequency / DesignTokens.SpectrumFftSize;
            var ratio = DesignTokens.SpectrumFreqMax / DesignTokens.SpectrumFreqMin;
            var magnitudesLength = magnitudes.Length;
            int Boundary(int index) => Math.Clamp(
                (int)Math.Ceiling(DesignTokens.SpectrumFreqMin * Math.Pow(ratio, (double)index / count) / width),
                1, magnitudesLength - 1);
            for (int i = 0; i < count; i++)
            {
                var start = Boundary(i);
                var end = i == count - 1 ? magnitudesLength : Math.Max(start + 1, Boundary(i + 1));
                ranges[i] = (start, end);
            }
        }

        for (int i = 0; i < count; i++)
        {
            var (start, end) = ranges[i];
            var power = 0d;
            for (int j = start; j < end; j++)
                power += (double)magnitudes[j] * magnitudes[j];
            var db = power > 0 ? 20 * Math.Log10(Math.Sqrt(power / (end - start))) : double.NegativeInfinity;
            targets[i] = Math.Clamp((db - DesignTokens.SpectrumFloorDb) /
                (DesignTokens.SpectrumCeilingDb - DesignTokens.SpectrumFloorDb), 0, 1);
        }

        for (int i = 0; i < count; i++)
        {
            var target = targets[Math.Max(0, i - 1)] * DesignTokens.SpectrumNeighbourWeight +
                targets[i] * DesignTokens.SpectrumCenterWeight +
                targets[Math.Min(count - 1, i + 1)] * DesignTokens.SpectrumNeighbourWeight;
            var blend = target > levels[i] ? DesignTokens.SpectrumAttack : DesignTokens.SpectrumRelease;
            levels[i] += (target - levels[i]) * blend;
            echo[i] += (levels[i] - echo[i]) * .14;
        }
    }
}
