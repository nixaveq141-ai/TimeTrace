namespace TimeTrace.Core;

public sealed class FrameFingerprint
{
    public const int Edge = 16;
    private readonly ushort[] colors;

    private FrameFingerprint(ushort[] colors) => this.colors = colors;

    public static FrameFingerprint FromBgra(ReadOnlySpan<byte> thumbnail)
    {
        if (thumbnail.Length != Edge * Edge * 4)
        {
            throw new ArgumentException("Unexpected fingerprint thumbnail size.", nameof(thumbnail));
        }

        var tiles = new ushort[Edge * Edge];
        for (var index = 0; index < tiles.Length; index++)
        {
            var pixel = thumbnail[(index * 4)..];
            tiles[index] = (ushort)((pixel[0] >> 4) | (pixel[1] & 0xf0) | ((pixel[2] & 0xf0) << 4));
        }

        return new FrameFingerprint(tiles);
    }

    public bool IsSimilarTo(FrameFingerprint other)
    {
        var changed = 0;
        for (var index = 0; index < colors.Length; index++)
        {
            if (colors[index] != other.colors[index] && ++changed > 4)
            {
                return false;
            }
        }

        return true;
    }
}

public readonly record struct ForegroundContext(nint Window, string? Application, long Revision);

public sealed class FrameDeduplicator
{
    private const long RecheckMilliseconds = 10 * 60 * 1000;
    private readonly Dictionary<string, Observation> lastRecognized = new(StringComparer.OrdinalIgnoreCase);

    public bool IsDuplicate(string display, FrameFingerprint fingerprint, ForegroundContext context, long observedAt) =>
        lastRecognized.TryGetValue(display, out var last) && last.Context == context &&
        observedAt >= last.ObservedAt && observedAt - last.ObservedAt < RecheckMilliseconds &&
        fingerprint.IsSimilarTo(last.Fingerprint);

    public void MarkRecognized(string display, FrameFingerprint fingerprint, ForegroundContext context, long observedAt) =>
        lastRecognized[display] = new Observation(fingerprint, context, observedAt);

    public void Forget(string display) => lastRecognized.Remove(display);
    public void Clear() => lastRecognized.Clear();

    private sealed record Observation(FrameFingerprint Fingerprint, ForegroundContext Context, long ObservedAt);
}
