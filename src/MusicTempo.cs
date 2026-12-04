using System;

internal readonly record struct MusicTempoFrame(float Bpm, float Confidence);

// Tempo follows consistent inter-onset intervals from the existing playback analysis.
internal sealed class MusicTempo
{
    const int Capacity = 8;
    readonly int[] intervals = new int[Capacity];
    int count, next;
    long last = long.MinValue;
    MusicTempoFrame estimate;

    public void Observe(long time)
    {
        long interval = last == long.MinValue ? 0 : time - last;
        if (last != long.MinValue && interval < 260) return;
        last = time;
        if (interval is < 260 or > 1200)
        {
            count = next = 0;
            estimate = default;
            return;
        }

        intervals[next] = (int)interval;
        next = (next + 1) % Capacity;
        count = Math.Min(count + 1, Capacity);
        if (count < 4) return;
        Span<int> sorted = stackalloc int[Capacity];
        intervals.AsSpan(0, count).CopyTo(sorted);
        sorted[..count].Sort();
        float median = (sorted[(count - 1) / 2] + sorted[count / 2]) * .5f;
        int agreeing = 0;
        float sum = 0;
        for (int i = 0; i < count; i++)
        {
            float intervalLength = sorted[i];
            if (Math.Abs(intervalLength - median) > Math.Max(40, median * .105f)) continue;
            agreeing++;
            sum += intervalLength;
        }
        float confidence = agreeing / (float)count * Math.Min(1, count / 6f);
        float bpm = agreeing >= 4 ? 60000 * agreeing / sum : 0;
        estimate = confidence >= .60f && bpm is >= 55 and <= 200 ? new(bpm, confidence) : default;
    }

    public MusicTempoFrame Read(long now) => last != long.MinValue && now - last is >= 0 and <= 2200
        ? estimate : default;

    public void Reset()
    {
        count = next = 0;
        last = long.MinValue;
        estimate = default;
    }
}
