using System.Diagnostics;
using System.Numerics;
using DTXMania.Core.Video.Decoders;
using DTXMania.UI.Drawable;
using DTXMania.UI.DynamicElements;
using Hexa.NET.ImGui;
using NativeFileDialog.Extended;

namespace DTXMania.Core.Video;

public class VideoPlayerController : IDisposable
{
    private VideoDecoder decoder;
    private readonly Stopwatch clock = new();
    private double clockOffsetSeconds = 0;
    
    // Configurable state
    public bool IsPaused { get; set; }

    private float playbackSpeed = 1f;
    public float PlaybackSpeed
    {
        get => playbackSpeed;
        set
        {
            if (playbackSpeed != value)
            {
                // Anchor the clock target time at the exact moment of the speed change
                // so the timeline doesn't jump forwards or backwards artificially.
                clockOffsetSeconds += clock.Elapsed.TotalSeconds * playbackSpeed;
                clock.Restart();
                if (IsPaused) clock.Stop();
                
                playbackSpeed = value;
            }
        }
    }
    
    public bool LoopOnEof { get; set; } = true;
    public string? CurrentSourcePath { get; private set; }
    public bool UseSoftwareDecoder { get; set; } = false;
    
    // Core atomic state constraint
    public DisplayedFrame CurrentFrame { get; private set; } = DisplayedFrame.Empty;

    [DataField] public bool IsPlaying { get; set; }

    [DataField] public int Width => CurrentFrame.IsValid ? CurrentFrame.Texture?.Width ?? 0 : 0;
    [DataField] public int Height => CurrentFrame.IsValid ? CurrentFrame.Texture?.Height ?? 0 : 0;

    //wider than 3:2
    [DataField] public bool IsWide => Height > 0 && (float)Width / Height > 1.5f;

    // Transient UI tracking
    private bool inspectorSeekDragging;
    private float inspectorSeekSeconds;
    private string errorMessage = string.Empty;

    /// <summary>
    /// An opened decoder and its first frame, not uploaded yet. Dispose it if it ends up unused
    /// </summary>
    public sealed class PreparedVideo : IDisposable
    {
        internal VideoDecoder? Decoder;
        internal DecodedFrameData FirstFrame;
        public string Path { get; }

        internal PreparedVideo(VideoDecoder decoder, DecodedFrameData firstFrame, string path)
        {
            Decoder = decoder;
            FirstFrame = firstFrame;
            Path = path;
        }

        public void Dispose()
        {
            VideoDecoder? d = Decoder;
            Decoder = null;
            if (d == null) return;

            d.ReturnFrameBuffer(FirstFrame.RgbaData);
            DisposeInBackground(d);
        }
    }

    /// <summary>
    /// Opens a video at <paramref name="startSeconds"/>, or at 0 if the clip is too short. Slow but GL-free,
    /// so it can run off the main thread. Returns null on failure
    /// </summary>
    public static PreparedVideo? Prepare(string path, double startSeconds = 0, bool useSoftwareDecoder = false)
    {
        VideoDecoder newDecoder = useSoftwareDecoder ? new SoftwareVideoDecoder() : new AsyncVideoDecoder();

        try
        {
            if (!newDecoder.TryOpen(path))
            {
                newDecoder.Dispose();
                return null;
            }

            double start = Math.Max(0, startSeconds);
            if (start > 0 && newDecoder.DurationSeconds < start + 1.0)
            {
                start = 0;
            }

            newDecoder.SeekTo(start);
            if (!newDecoder.GetNextFrameBlocking(out DecodedFrameData first))
            {
                newDecoder.Dispose();
                return null;
            }

            return new PreparedVideo(newDecoder, first, path);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to prepare video {path}: {e}");
            newDecoder.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Swaps in a prepared video and takes ownership of it. Main thread only
    /// </summary>
    public void Adopt(PreparedVideo prepared)
    {
        VideoDecoder? newDecoder = prepared.Decoder;
        prepared.Decoder = null;
        if (newDecoder == null) return;

        ReleaseDecoder();

        decoder = newDecoder;
        CurrentSourcePath = prepared.Path;

        ApplyFrameDataAtomic(prepared.FirstFrame);

        clockOffsetSeconds = CurrentFrame.TimeSeconds;
        clock.Restart();
        if (IsPaused) clock.Stop();

        errorMessage = string.Empty;
    }

    /// <summary>
    /// Releases the current video, but keeps the textures for the next one
    /// </summary>
    public void Unload()
    {
        ReleaseDecoder();
    }

    public bool TryLoadVideo(string path)
    {
        PreparedVideo? prepared = Prepare(path, 0, UseSoftwareDecoder);
        if (prepared == null)
        {
            errorMessage = "Failed to load video format or allocate decoder contexts.";
            return false;
        }

        Adopt(prepared);
        return true;
    }

    public void Update()
    {
        if (decoder == null || !CurrentFrame.IsValid) return;

        if (!IsPaused)
        {
            if (!clock.IsRunning) clock.Start();
        }
        else
        {
            if (clock.IsRunning) clock.Stop();
            return; // If paused, we don't actively pump normal frames unless a seek explicitly tells us to
        }

        double realElapsed = clock.Elapsed.TotalSeconds;
        double currentTargetSeconds = clockOffsetSeconds + (realElapsed * PlaybackSpeed);

        if (CurrentFrame.TimeSeconds > currentTargetSeconds)
        {
            return; // Our currently displayed frame is already ahead of the current active playback target time, so wait.
        }

        const int maxFramesConsumedPerTick = 8;

        DecodedFrameData pendingFrame = default;
        bool hasPendingFrame = false;

        for (int i = 0; i < maxFramesConsumedPerTick; i++)
        {
            if (!decoder.TryGetDecodedFrame(out DecodedFrameData data))
            {
                if (!hasPendingFrame && decoder.IsEndOfStream)
                {
                    // Real end-of-stream confirmed by the decoder.
                    if (LoopOnEof)
                    {
                        ForceSeekAndRender(0);
                    }
                    else
                    {
                        IsPaused = true;
                    }
                    return;
                }

                break;
            }

            if (hasPendingFrame)
            {
                decoder.ReturnFrameBuffer(pendingFrame.RgbaData);
            }

            pendingFrame = data;
            hasPendingFrame = true;

            if (data.TimeSeconds >= currentTargetSeconds)
            {
                break;
            }
        }

        if (hasPendingFrame)
        {
            ApplyFrameDataAtomic(pendingFrame);
        }
    }

    private const double CatchupThresholdSeconds = 0.3;
    private const double HardResyncThresholdSeconds = 4.0;
    private const double AheadResyncThresholdSeconds = 0.5;
    private const double SeekCooldownSeconds = 1.0;
    //Seek slightly past the requested time so that after the worker's catch-up decode finishes,
    //the produced frame is not already stale again.
    private const double SeekLeadSeconds = 0.2;

    private readonly Stopwatch seekCooldownClock = Stopwatch.StartNew();
    private double lastAsyncSeekRealSeconds = double.NegativeInfinity;

    public void SyncToSeconds(double targetSeconds)
    {
        if (decoder == null || !CurrentFrame.IsValid) return;

        clockOffsetSeconds = targetSeconds;
        clock.Restart();
        if (IsPaused) clock.Stop();

        double drift = targetSeconds - CurrentFrame.TimeSeconds; // > 0: video is behind

        if (drift > HardResyncThresholdSeconds || drift < -AheadResyncThresholdSeconds)
        {
            double now = seekCooldownClock.Elapsed.TotalSeconds;
            if (now - lastAsyncSeekRealSeconds >= SeekCooldownSeconds)
            {
                lastAsyncSeekRealSeconds = now;
                decoder.SeekTo(targetSeconds + SeekLeadSeconds);
            }
        }

        if (drift > CatchupThresholdSeconds)
        {
            decoder.SetCatchupTarget(targetSeconds - 0.05);
        }
        else
        {
            decoder.SetCatchupTarget(double.NaN);
        }
    }

    public void SeekToSeconds(double seconds)
    {
        if (decoder == null) return;
        ForceSeekAndRender(seconds);
    }

    public void SeekToFrame(long frame)
    {
        if (decoder == null) return;
        if (frame < 0) return;
        if (CurrentFrame.TotalFrames > 0 && frame >= CurrentFrame.TotalFrames) return;

        double targetSeconds = frame / decoder.FrameRate;
        ForceSeekAndRender(targetSeconds);
    }

    public void SeekRelativeFrames(long frames)
    {
        if (decoder == null || !CurrentFrame.IsValid) return;
        if (decoder.FrameRate <= 0) return;

        long nextFrame = CurrentFrame.FrameNumber + frames;
        nextFrame = Math.Max(0, nextFrame);
        if (CurrentFrame.TotalFrames > 0)
        {
            nextFrame = Math.Min(CurrentFrame.TotalFrames - 1, nextFrame);
        }

        double targetSeconds = nextFrame / decoder.FrameRate;
        ForceSeekAndRender(targetSeconds);
    }

    private void ForceSeekAndRender(double targetSeconds)
    {
        if (decoder == null) return;
        
        targetSeconds = Math.Max(0, targetSeconds);
        
        decoder.SeekTo(targetSeconds);
        
        if (decoder.GetNextFrameBlocking(out DecodedFrameData data))
        {
            ApplyFrameDataAtomic(data);
        }

        // Align internal time state to the newly resolved display time exactly
        clockOffsetSeconds = CurrentFrame.TimeSeconds;
        clock.Restart();
        if (IsPaused) clock.Stop();
    }

    private const int TextureRingSize = 3;
    private readonly BaseTexture[] textureRing = new BaseTexture[TextureRingSize];
    private int textureRingIndex;

    private void ApplyFrameDataAtomic(DecodedFrameData data)
    {
        textureRingIndex = (textureRingIndex + 1) % TextureRingSize;
        BaseTexture target = textureRing[textureRingIndex];

        // Allocate (or reallocate on a resolution change) this ring slot as needed.
        if (target == null || !target.IsValid() || target.Width != decoder.Width || target.Height != decoder.Height)
        {
            if (target != null && target.IsValid()) target.Dispose();
            target = BaseTexture.CreateEmpty(decoder.Width, decoder.Height, "VideoPlayerFrame");
            textureRing[textureRingIndex] = target;
        }

        Framework.FrameProfiler.Begin(Framework.FrameSection.VideoUpload);
        target.UpdateRgba32Streaming(data.RgbaData, decoder.Width, decoder.Height);
        Framework.FrameProfiler.End(Framework.FrameSection.VideoUpload);

        // The pixels have been copied into the GL texture, so the CPU-side buffer is
        // free to be reused by the decoder for a future frame. Returning it here is
        // what keeps steady-state playback allocation-free (no per-frame LOH churn).
        decoder.ReturnFrameBuffer(data.RgbaData);

        CurrentFrame = new DisplayedFrame(
            texture: target,
            timeSeconds: data.TimeSeconds,
            frameNumber: data.FrameNumber,
            totalFrames: decoder.TotalFrames,
            totalDurationSeconds: decoder.DurationSeconds
        );
    }

    public void DrawInspector(string id)
    {
        ImGui.PushID(id);

        if (ImGui.CollapsingHeader("Video Player Controller", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (decoder != null)
            {
                ImGui.Text("Decoder: " + decoder.Name);
            }

            ImGui.Text($"Source path: {CurrentSourcePath ?? "(none)"}");

            if (!string.IsNullOrEmpty(errorMessage))
            {
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), errorMessage);
            }

            if (CurrentFrame.IsValid)
            {
                ImGui.Text($"Current: {CurrentFrame.TimeSeconds:0.000}s / {CurrentFrame.TotalDurationSeconds:0.000}s");
                ImGui.Text($"Frame: {CurrentFrame.FrameNumber} / {(CurrentFrame.TotalFrames > 0 ? CurrentFrame.TotalFrames.ToString() : "?")}");
            }
            else
            {
                ImGui.Text("Current: -- / --");
                ImGui.Text("Frame: -- / --");
            }

            bool loop = LoopOnEof;
            if (ImGui.Checkbox("Loop on EOF", ref loop)) LoopOnEof = loop;

            float speed = PlaybackSpeed;
            if (ImGui.SliderFloat("Speed", ref speed, 0.1f, 3.0f, "%.1fx")) PlaybackSpeed = speed;

            string pauseBtn = IsPaused ? "Resume" : "Pause";
            if (ImGui.Button(pauseBtn)) IsPaused = !IsPaused;
            
            ImGui.SameLine();
            
            // Frame stepping only enabled when paused for fine-grained control
            ImGui.BeginDisabled(!IsPaused);
            if (ImGui.Button("< Frame")) SeekRelativeFrames(-1);
            ImGui.SameLine();
            if (ImGui.Button("Frame >")) SeekRelativeFrames(1);
            ImGui.EndDisabled();

            if (CurrentFrame.IsValid)
            {
                float totalSeconds = (float)Math.Max(CurrentFrame.TotalDurationSeconds, 0.001);

                if (!inspectorSeekDragging)
                {
                    inspectorSeekSeconds = (float)CurrentFrame.TimeSeconds;
                }

                inspectorSeekSeconds = Math.Clamp(inspectorSeekSeconds, 0f, totalSeconds);
                ImGui.SliderFloat("##Progress", ref inspectorSeekSeconds, 0f, totalSeconds, "%.3f s");

                bool isDraggingSlider = ImGui.IsItemActive();
                if (isDraggingSlider)
                {
                    inspectorSeekDragging = true;
                    SeekToSeconds(inspectorSeekSeconds);
                }
                else if (inspectorSeekDragging)
                {
                    inspectorSeekDragging = false;
                    SeekToSeconds(inspectorSeekSeconds);
                }
            }
        }

        ImGui.PopID();
    }

    private void ReleaseDecoder()
    {
        VideoDecoder? old = decoder;
        decoder = null;

        CurrentFrame = DisplayedFrame.Empty;
        CurrentSourcePath = null;
        clock.Stop();
        clock.Reset();
        clockOffsetSeconds = 0;

        if (old != null)
        {
            DisposeInBackground(old);
        }
    }

    //disposing joins the decode thread, which would hitch the main thread
    private static void DisposeInBackground(VideoDecoder decoder)
    {
        Task.Run(() =>
        {
            try
            {
                decoder.Dispose();
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"Video decoder dispose failed: {e}");
            }
        });
    }

    public void Dispose()
    {
        ReleaseDecoder();

        // CurrentFrame.Texture is one of the ring entries, so dispose via the ring to
        // avoid a double free.
        for (int i = 0; i < textureRing.Length; i++)
        {
            if (textureRing[i] != null && textureRing[i].IsValid()) textureRing[i].Dispose();
            textureRing[i] = null;
        }
        textureRingIndex = 0;

        GC.SuppressFinalize(this);
    }
}
