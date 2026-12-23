using System.Numerics;
using DTXMania.Core;
using DTXMania.UI;
using DTXMania.UI.Drawable;
using FDK;

namespace DTXMania;

internal sealed class ConfigPlayfieldPreview : UIGroup
{
    public float? guitarX;

    private const int PassMs = 30000;

    private const int LeadInMs = 1500;

    private readonly ChipTimeline timeline = new();
    private readonly List<CActivity> activities = [];

    public string? chartPath;

    private CDTX? chart;
    private bool chartRead;
    private string? readPath;

    private EPlayer? shown;
    private EInstrumentPart part;
    private Playfield? playfield;
    private DrumsPlayfield? drums;
    private GuitarPlayfield? guitar;
    private GuitarPerformance? guitarPerformance;
    private CActPerfScrollSpeed scrollSpeed = null!;

    private long firstNoteMs;
    private long startMs;
    private long timeMs;
    private long lastTick;

    public ConfigPlayfieldPreview() : base("Playfield Preview")
    {
        dontSerialize = true;
        renderOrder = 60;
        parentAnchor = UICanvas.Center;
        position = UICanvas.FromCenter(0, 0);
        size = new Vector2(1280, 720);
        isVisible = false;
    }

    public bool ShowsPlayfield => playfield != null;

    //the shown lanes' outer lines in this preview's parent
    public float LanesLeft => playfield != null ? InParent(playfield.LanesLeftInParent) : 0;
    public float LanesRight => playfield != null ? InParent(playfield.LanesRightInParent) : 0;

    private float InParent(float x) => Vector3.Transform(new Vector3(x, 0, 0), LocalTransformMatrix).X;

    public void Show(EPlayer? player)
    {
        if (player == shown)
        {
            return;
        }

        Tear();
        shown = null;
        isVisible = false;

        if (player == null)
        {
            return;
        }

        Read();
        Build(player.Value);
        shown = player;
        isVisible = true;
        Restart();
    }

    public override void Draw(Matrix4x4 parentMatrix)
    {
        Update();
        base.Draw(parentMatrix);
    }

    private void Update()
    {
        if (shown == null || playfield == null)
        {
            return;
        }

        EPlayer player = shown.Value;

        //eg: guitar and bass swapped, or another difficulty picked, while the menu is open
        if (chartPath != readPath || part != CStagePerfCommonScreen.PartOf(player))
        {
            Tear();
            Read();
            Build(player);
            Restart();
            return;
        }

        if (LayoutChanged(player))
        {
            Rebuild(player);
            return;
        }

        long now = CDTXMania.Timer.nCurrentTime;
        timeMs += Math.Clamp(now - lastTick, 0, 100);
        lastTick = now;

        if (timeMs >= startMs + PassMs || timeline.TopChip < 0 || timeline.TopChip >= timeline.Chips.Count)
        {
            Restart();
        }

        scrollSpeed.OnUpdateAndDraw();
        STDGBVALUE<double> scroll = scrollSpeed.db現在の譜面スクロール速度;

        //by the player's slot, like the chip renderer reads them
        int slot = (int)player;

        if (guitar != null && guitarPerformance != null)
        {
            guitarPerformance.UpdateLanes(timeMs, 0);
            guitar.LightLanes(guitarPerformance.LitLanes);
        }

        for (int i = timeline.TopChip; i >= 0 && i < timeline.Chips.Count; i++)
        {
            CChip chip = timeline.Chips[i];
            chip.ComputeDistanceFromBar(timeMs, scroll);
            if (chip.nDistanceFromBar[slot] > ChipRenderer.DrawRange)
            {
                break;
            }

            if (i == timeline.TopChip && timeline.TryAdvance())
            {
                continue;
            }

            if (guitarPerformance != null)
            {
                UpdateGuitarChip(guitarPerformance, chip, slot);
                continue;
            }

            if (chip.bHit || chip.nDistanceFromBar[slot] > 0)
            {
                continue;
            }

            if (IsNote(chip))
            {
                HitDrum(chip);
            }
            else
            {
                chip.bHit = true;
            }
        }

        if (guitar != null && guitarPerformance != null)
        {
            ShowEvents(guitar, guitarPerformance);
        }
    }

    //sends a chip where the stage would for a guitar player
    private void UpdateGuitarChip(GuitarPerformance performance, CChip chip, int slot)
    {
        if (IsNote(chip))
        {
            performance.UpdateNote(chip, timeMs);
            return;
        }

        EChannel wailing = part == EInstrumentPart.GUITAR ? EChannel.Guitar_Wailing : EChannel.Bass_Wailing;
        if (chip.nChannelNumber == wailing)
        {
            performance.UpdateWailingMarker(chip);
            return;
        }

        if (chip.bHit || chip.nDistanceFromBar[slot] > 0)
        {
            return;
        }

        chip.bHit = true;
        if (performance.HeldNote != null && performance.HeldNote.chipLongNoteEndPosition == chip)
        {
            performance.EndHold();
        }
    }

    private static void ShowEvents(GuitarPlayfield playfield, GuitarPerformance performance)
    {
        GuitarAuto playerAuto = GuitarAuto.For(performance.Player, CDTXMania.ConfigIni.bAutoPlay);
        foreach (GuitarEvent e in performance.Events)
        {
            //everything plays by itself here, so the player's own settings pick the judgement shown
            GuitarEvent shownEvent = e;
            if (e.Kind == EGuitarEvent.Judged && e.Chip != null)
            {
                shownEvent.Auto = playerAuto.Plays(e.Chip);
            }

            playfield.Show(shownEvent);
        }

        performance.Events.Clear();
    }

    //the game's own auto play, with every lane on auto
    private GuitarPerformance PlayEverything(EPlayer player)
    {
        PerformanceData data = new(player);
        data.Reset(part, default, 0);
        return new GuitarPerformance(player, (EChartPart)part, data, timeline, GuitarAuto.Everything);
    }

    private bool IsNote(CChip chip) => part switch
    {
        EInstrumentPart.DRUMS => chip.bDrums可視チップ,
        EInstrumentPart.GUITAR => chip.bGuitar可視チップ,
        _ => chip.bBass可視チップ
    };

    private void HitDrum(CChip chip)
    {
        chip.bHit = true;

        if (drums == null)
        {
            return;
        }

        ELane lane = (ELane)DrumsPerformance.LaneOf(chip);
        drums.Hit(lane, DrumsPerformance.PadOf(chip), CInputManager.nDefaultVelocity / 127f);

        //the judgement says whether the game would play this hit by itself
        bool auto = DrumsPerformance.Plays(CDTXMania.ConfigIni.bAutoPlay, chip);
        drums.Judged((int)lane, auto ? EJudgement.Auto : EJudgement.Perfect, 0);
        drums.StartFire(lane, false, false);
    }

    private void Restart()
    {
        startMs = Math.Max(0, firstNoteMs - LeadInMs);
        timeMs = startMs;
        lastTick = CDTXMania.Timer.nCurrentTime;
        timeline.Seek(startMs);

        //a held note and an armed wail belong to the pass before
        if (guitarPerformance != null)
        {
            guitarPerformance = PlayEverything(guitarPerformance.Player);
        }
    }

    private void Build(EPlayer player)
    {
        part = CStagePerfCommonScreen.PartOf(player);

        scrollSpeed = Activated(new CActPerfScrollSpeed());
        CActPerfProgressBar progress = Activated(new CActPerfProgressBar(true));

        if (player == EPlayer.Drums)
        {
            CActPerfDrumsJudgementString judgements = Activated(new CActPerfDrumsJudgementString());
            CActPerfDrumsLaneFlushD flush = Activated(new CActPerfDrumsLaneFlushD());

            drums = AddChild(new DrumsPlayfield());
            drums.Preview();
            drums.SetParts(null, null, progress, judgements);
            drums.Setup(flush);
            playfield = drums;
        }
        else
        {
            CActPerfGuitarJudgementString judgements = Activated(new CActPerfGuitarJudgementString());
            CActPerfGuitarLaneFlushGB flush = Activated(new CActPerfGuitarLaneFlushGB());

            guitar = AddChild(new GuitarPlayfield(player));
            guitar.Preview();
            guitar.SetParts(null, null, progress, judgements);
            guitar.Setup(flush, Activated(new CActPerfGuitarWailingBonus()));
            playfield = guitar;
            guitarPerformance = PlayEverything(player);
        }

        playfield.dontSerialize = true;

        float x = 0;
        if (guitar != null)
        {
            x = guitarX ?? guitar.SlotX;
        }

        playfield.BindPlacement(x);
        playfield.SetChart(timeline);

        RememberLayout(player);

        firstNoteMs = 0;
        foreach (CChip chip in timeline.Chips)
        {
            if (IsNote(chip))
            {
                firstNoteMs = chip.nPlaybackTimeMs;
                break;
            }
        }
    }

    private EType laneType;
    private EType laneCount;
    private bool laneGaps;
    private ERDPosition ridePosition;
    private bool classicFire;
    private bool lefty;

    private bool LayoutChanged(EPlayer player)
    {
        CConfigIni config = CDTXMania.ConfigIni;
        return laneType != config.eLaneType.Drums
               || laneCount != config.eNumOfLanes.Drums
               || laneGaps != config.bDrumsLaneGaps
               || ridePosition != config.eRDPosition
               || classicFire != config.bClassicDrumsFire
               || lefty != config.bLeft[(int)player];
    }

    private void RememberLayout(EPlayer player)
    {
        CConfigIni config = CDTXMania.ConfigIni;
        laneType = config.eLaneType.Drums;
        laneCount = config.eNumOfLanes.Drums;
        laneGaps = config.bDrumsLaneGaps;
        ridePosition = config.eRDPosition;
        classicFire = config.bClassicDrumsFire;
        lefty = config.bLeft[(int)player];
    }

    private void Rebuild(EPlayer player)
    {
        long at = timeMs;
        Tear();
        Build(player);
        timeMs = at;
        lastTick = CDTXMania.Timer.nCurrentTime;
        timeline.Seek(at);
    }

    private T Activated<T>(T activity) where T : CActivity
    {
        activity.OnActivate();
        activities.Add(activity);
        return activity;
    }

    private void Tear()
    {
        foreach (CActivity activity in activities)
        {
            activity.OnDeactivate();
        }

        activities.Clear();
        ClearChildren();

        playfield = null;
        drums = null;
        guitar = null;
        guitarPerformance = null;
    }

    private void Read()
    {
        if (chartRead && readPath == chartPath)
        {
            return;
        }

        chartRead = true;
        readPath = chartPath;
        chart = null;

        if (string.IsNullOrEmpty(chartPath))
        {
            timeline.Load(null);
            return;
        }

        chart = new CDTX(chartPath, false, 1.0, 0);
        CDTXMania.DTX = chart;
        timeline.Load(chart.listChip);
    }
}
