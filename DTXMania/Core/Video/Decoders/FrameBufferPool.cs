namespace DTXMania.Core.Video.Decoders;

/// <summary>
/// Frame pixel buffers shared by every decoder, so switching videos doesn't churn the Large Object Heap
/// </summary>
internal sealed class FrameBufferPool
{
    public static FrameBufferPool Shared { get; } = new();

    // swscale (and other native pixel writers) can write a handful of bytes past the final
    // scanline when the row stride isn't SIMD-aligned: the vectorized store for the last row
    // rounds up beyond width*height*4 and clobbers whatever follows it on the managed heap. That
    // corruption typically isn't noticed until an unrelated allocation trips over the damaged heap
    // metadata and throws System.ExecutionEngineException
    // Intermediate rows self-heal (their overshoot is overwritten by the next row), so only the
    // last row can escape; over-allocate every buffer by this margin so that overshoot lands in
    // slack we own. 512 bytes comfortably covers a full SIMD block (<=32px * 4 bytes) of overshoot
    // with plenty of room to spare. Consumers only ever read the logical width*height*4 bytes.
    private const int NativeWritePadding = 512;

    private const int MaxRetainedPerSize = 8;

    private const int MaxSizes = 3;

    private const long MaxRetainedBytes = 128L * 1024 * 1024;

    //however large the frames, so playback never allocates per frame
    private const int MinRetainedPerSize = 2;

    private readonly object sync = new();
    private long retainedBytes;
    //most recently used first
    private readonly List<(int Size, Stack<byte[]> Free)> buckets = new();

    /// <summary>
    /// Gets a buffer with at least <paramref name="size"/> usable bytes (plus internal padding),
    /// reusing a pooled one when possible. The extra padding is never part of the logical frame;
    /// it only absorbs out-of-bounds writes from native pixel converters (see the note above).
    /// </summary>
    public byte[] Rent(int size)
    {
        lock (sync)
        {
            Stack<byte[]> free = Touch(size);
            if (free.Count > 0)
            {
                byte[] buffer = free.Pop();
                retainedBytes -= buffer.Length;
                return buffer;
            }
        }

        return new byte[size + NativeWritePadding];
    }

    /// <summary>Returns a buffer for reuse once its contents have been consumed (e.g. uploaded to the GPU).</summary>
    public void Return(byte[]? buffer)
    {
        if (buffer == null) return;

        int size = buffer.Length - NativeWritePadding;
        if (size <= 0) return;

        lock (sync)
        {
            for (int i = 0; i < buckets.Count; i++)
            {
                if (buckets[i].Size == size)
                {
                    long limit = Math.Clamp(MaxRetainedBytes / buffer.Length, MinRetainedPerSize, MaxRetainedPerSize);
                    if (buckets[i].Free.Count < limit)
                    {
                        buckets[i].Free.Push(buffer);
                        retainedBytes += buffer.Length;
                        TrimOlderSizes();
                    }

                    return;
                }
            }
        }
    }

    //least recently used first. The current size is already bounded by its own limit
    private void TrimOlderSizes()
    {
        for (int i = buckets.Count - 1; i > 0 && retainedBytes > MaxRetainedBytes; i--)
        {
            Stack<byte[]> free = buckets[i].Free;
            while (free.Count > 0 && retainedBytes > MaxRetainedBytes)
            {
                retainedBytes -= free.Pop().Length;
            }
        }
    }

    //finds or creates the bucket for a size and moves it to the front
    private Stack<byte[]> Touch(int size)
    {
        for (int i = 0; i < buckets.Count; i++)
        {
            if (buckets[i].Size == size)
            {
                var bucket = buckets[i];
                if (i != 0)
                {
                    buckets.RemoveAt(i);
                    buckets.Insert(0, bucket);
                }

                return bucket.Free;
            }
        }

        var created = (size, new Stack<byte[]>());
        buckets.Insert(0, created);
        if (buckets.Count > MaxSizes)
        {
            foreach (byte[] dropped in buckets[^1].Free)
            {
                retainedBytes -= dropped.Length;
            }

            buckets.RemoveAt(buckets.Count - 1);
        }

        return created.Item2;
    }
}
