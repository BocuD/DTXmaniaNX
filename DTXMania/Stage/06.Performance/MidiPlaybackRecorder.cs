using System.Buffers.Binary;
using System.Diagnostics;
using DTXMania.Core;
using FDK;

namespace DTXMania;

internal sealed class MidiPlaybackRecorder
{
    private readonly HashSet<int> devices = [];
    private readonly MemoryStream track = new();
    private readonly HashSet<int> heldNotes = [];
    private long lastTimeMs;
    private bool hasNotes;

    public MidiPlaybackRecorder(CConfigIni config)
    {
        // Bindings belong to player slots, even when the guitar and bass charts are swapped.
        foreach (EPlayer player in Enum.GetValues<EPlayer>())
        {
            if (!config.IsPlayed(player)) continue;
            var bindings = config.KeyAssign[(int)player];
            for (int pad = 0; pad < (int)EPad.MAX; pad++)
            {
                if (player != EPlayer.Drums && (EPad)pad is EPad.Help or EPad.Decide or EPad.Cancel) continue;
                foreach (var binding in bindings[pad])
                {
                    if (binding.InputDevice == EInputDevice.MIDI入力) devices.Add(binding.ID);
                }
            }
        }

        // 500,000 microseconds per quarter note at 500 ticks per quarter: one tick per ms.
        track.Write([0, 0xFF, 0x51, 3, 0x07, 0xA1, 0x20]);
    }

    public void Record(ReadOnlySpan<MidiMessage> messages, long resetAtMs)
    {
        foreach (var message in messages)
        {
            if (!devices.Contains(message.DeviceId) || message.TimeMs < resetAtMs) continue;

            // WinMM packs status, data1 and data2 in the low three bytes, in wire order.
            byte status = (byte)message.Data;
            byte data1 = (byte)(message.Data >> 8);
            byte data2 = (byte)(message.Data >> 16);
            int kind = status & 0xF0;
            int key = (status & 0x0F) << 8 | data1;
            long timeMs = Math.Max(lastTimeMs, message.TimeMs - resetAtMs);
            WriteDelta(timeMs - lastTimeMs);
            lastTimeMs = timeMs;

            if (kind == 0x90 && data2 != 0)
            {
                hasNotes = true;
                // Some drum modules never send releases. End the previous hit before retriggering.
                if (!heldNotes.Add(key))
                {
                    WriteRelease(key);
                    track.WriteByte(0);
                }
            }
            else if (kind is 0x80 or 0x90)
            {
                heldNotes.Remove(key);
            }

            track.WriteByte(status);
            track.WriteByte(data1);
            if (kind is not (0xC0 or 0xD0)) track.WriteByte(data2);
        }
    }

    private void WriteRelease(int key)
    {
        track.WriteByte((byte)(0x80 | (key >> 8)));
        track.WriteByte((byte)key);
        track.WriteByte(0);
    }

    private void WriteDelta(long value)
    {
        // SMF variable-length quantities put the most significant seven bits first.
        Span<byte> bytes = stackalloc byte[4];
        int start = bytes.Length;
        bytes[--start] = (byte)(value & 0x7F);
        while ((value >>= 7) != 0) bytes[--start] = (byte)(value | 0x80);
        track.Write(bytes[start..]);
    }

    public void Save(string chartPath)
    {
        if (!hasNotes || string.IsNullOrEmpty(chartPath)) return;

        // Give a final hit with no release a nonzero duration.
        byte delta = 1;
        foreach (int key in heldNotes)
        {
            track.WriteByte(delta);
            delta = 0;
            WriteRelease(key);
        }
        track.Write([0, 0xFF, 0x2F, 0]);

        try
        {
            using var file = CreateTake(chartPath);
            file.Write("MThd"u8);
            file.Write([0, 0, 0, 6, 0, 0, 0, 1, 0x01, 0xF4]); // format 0, one track, 500 PPQN
            file.Write("MTrk"u8);
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, (int)track.Length);
            file.Write(length);
            track.WriteTo(file);
            file.Flush();
            Trace.TraceInformation($"MIDI playback saved to: {file.Name}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Failed to save MIDI playback for {chartPath}: {ex.Message}");
        }
    }

    private static FileStream CreateTake(string chartPath)
    {
        string path = chartPath + ".mid";
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        for (int i = 0; ; i++)
        {
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                string suffix = i == 0 ? "" : $"_{i}";
                path = $"{chartPath}.{timestamp}{suffix}.mid";
            }
        }
    }
}
