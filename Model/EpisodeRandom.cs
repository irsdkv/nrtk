namespace Nrtk;

// Seeded System.Random uses a subtractive sequence with lags 55 and 34.
// Keep the next 55 values so saving needs neither private runtime fields nor
// re-running any draws from before the checkpoint. The model only draws doubles.
internal sealed class EpisodeRandom : Random
{
    private readonly int[] values;
    private int cursor;

    public EpisodeRandom(int seed)
    {
        var source = new Random(seed);
        values = Enumerable.Range(0, 55).Select(_ => source.Next()).ToArray();
    }

    public EpisodeRandom(int[] state)
    {
        if (state.Length != 55 || state.Any(v => v < 0 || v == int.MaxValue))
            throw new InvalidDataException("Повреждено состояние генератора случайных чисел.");
        values = state;
    }

    public int[] Capture() => [.. values[cursor..], .. values[..cursor]];

    public override double NextDouble()
    {
        int sample = values[cursor];
        int next = sample - values[(cursor + 21) % 55];
        values[cursor] = next < 0 ? next + int.MaxValue : next;
        cursor = (cursor + 1) % 55;
        return sample * (1d / int.MaxValue);
    }
}
