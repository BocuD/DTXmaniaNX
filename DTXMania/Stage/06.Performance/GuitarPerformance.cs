using DTXMania.Core;
using FDK;

namespace DTXMania;

internal enum EGuitarEvent
{
    AutoNote,
    PickedNote,
    EmptyPick,
    HoldFire,
    HoldBonus,
    HoldRelease,
    Judged,
    Wail
}

internal struct GuitarEvent
{
    public EGuitarEvent Kind;

    public CChip? Chip;

    public long Time;

    public bool Miss;

    public bool ShiftPitch;

    public EJudgement Judgement;

    public bool Auto;

    //bit per lane, R G B Y P from bit 0
    public int FireLanes;
}

internal readonly struct GuitarAuto
{
    public const int AllLanes = 0b11111;

    public static readonly GuitarAuto Everything = new(true, true, AllLanes);

    public readonly bool Pick;
    public readonly bool Wail;

    //bit per lane, R G B Y P from bit 0
    public readonly int Lanes;

    public GuitarAuto(bool pick, bool wail, int lanes)
    {
        Pick = pick;
        Wail = wail;
        Lanes = lanes;
    }

    public static GuitarAuto For(EPlayer player, STAUTOPLAY auto)
    {
        if (player == EPlayer.Guitar1)
        {
            return new GuitarAuto(auto.GtPick, auto.GtW,
                GuitarPerformance.ToLaneMask(auto.GtR, auto.GtG, auto.GtB, auto.GtY, auto.GtP));
        }

        return new GuitarAuto(auto.BsPick, auto.BsW,
            GuitarPerformance.ToLaneMask(auto.BsR, auto.BsG, auto.BsB, auto.BsY, auto.BsP));
    }

    public bool Plays(CChip chip) =>
        Pick && (chip.frets & ~Lanes) == 0 && (!chip.bChipIsWailingNote || Wail) && (!chip.bChipIsOpenNote || Lanes == AllLanes);
}

internal class GuitarPerformance
{
    private const long WailingWindowMs = 1000;

    //1s past the line at 234px per second
    private const int WailingMarkerOutDistance = -234;

    public readonly EPlayer Player;
    public readonly EChartPart Chart;
    public readonly PerformanceData Data;

    public readonly List<GuitarEvent> Events = [];

    public CChip? EmptyPickSound;
    public CChip? HeldNote { get; private set; }
    public int LitLanes { get; private set; }

    private readonly ChipTimeline timeline;
    private readonly GuitarAuto auto;

    private readonly Queue<CChip> armedWailing = new();
    private readonly List<STInputEvent> padEvents = [];

    private int holdDurationMs;
    private int holdBonuses;

    public GuitarPerformance(EPlayer player, EChartPart chart, PerformanceData data, ChipTimeline timeline, GuitarAuto auto)
    {
        Player = player;
        Chart = chart;
        Data = data;
        this.timeline = timeline;
        this.auto = auto;
    }

    //todo: transitional, delete with the guitar and bass swap. A player's settings, pads and lanes are
    //stored per chart part, so it has to borrow one
    public EInstrumentPart Side => Player == EPlayer.Guitar1 ? EInstrumentPart.GUITAR : EInstrumentPart.BASS;

    private EInstrumentPart Part => (EInstrumentPart)Chart;

    private int InputAdjustMs => CDTXMania.ConfigIni.nInputAdjustTimeMs[(int)Side];

    internal static int ToLaneMask(bool r, bool g, bool b, bool y, bool p) => (r ? 1 : 0) | (g ? 2 : 0) | (b ? 4 : 0) | (y ? 8 : 0) | (p ? 16 : 0);

    private int GetPressedLanes() => ToLaneMask(CDTXMania.Pad.bPressing(Side, EPad.R), CDTXMania.Pad.bPressing(Side, EPad.G),
        CDTXMania.Pad.bPressing(Side, EPad.B), CDTXMania.Pad.bPressing(Side, EPad.Y), CDTXMania.Pad.bPressing(Side, EPad.P));

    //correctLane false is a miss without judging the timing
    private void ApplyHit(CChip chip, long time, bool correctLane)
    {
        chip.bHit = true;
        if (chip.bIsLongNote)
        {
            chip.bIsHittingLongNote = true;
            StartHold(chip);
        }

        bool isAuto = auto.Plays(chip);
        chip.bIsAutoPlayed = isAuto;
        EJudgement judgement = correctLane ? Data.JudgeChip(time, chip, isAuto ? 0 : InputAdjustMs) : EJudgement.Miss;
        Data.ApplyJudgement(judgement, isAuto, chip.nLag, countsCombo: true);
        if (judgement == EJudgement.Miss)
        {
            chip.bIsHittingLongNote = false;
            EndHold();
        }

        Events.Add(new GuitarEvent { Kind = EGuitarEvent.Judged, Chip = chip, Judgement = judgement, Auto = isAuto });
    }

    public void UpdateNote(CChip chip, long now)
    {
        if (!chip.bHit && chip.nDistanceFromBar[(int)Side] < 0 && Data.JudgeChip(now, chip, auto.Plays(chip) ? 0 : InputAdjustMs) == EJudgement.Miss)
        {
            ApplyHit(chip, now, true);
        }

        if (chip.bIsLongNote && chip.bVisible && chip.chipLongNoteEndPosition.nDistanceFromBar[(int)Side] <= 0)
        {
            return;
        }

        if (chip.bHit || !auto.Pick)
        {
            return;
        }

        long ghostLag = 0;
        List<int>? ghost = CDTXMania.listAutoGhostLag[(int)Part];
        if (CDTXMania.ConfigIni.eAutoGhost[(int)Player] != EAutoGhostData.PERFECT && ghost != null &&
            0 <= chip.n楽器パートでの出現順 && chip.n楽器パートでの出現順 < ghost.Count)
        {
            //low byte is the lag + 128, anything above it breaks the combo
            int recorded = ghost[chip.n楽器パートでの出現順];
            ghostLag = (recorded & 255) - 128 - InputAdjustMs;
            if (chip.nPlaybackTimeMs + ghostLag > now)
            {
                return;
            }
            if (recorded > 255)
            {
                Data.BreakCombo();
            }
        }
        else if (chip.nDistanceFromBar[(int)Side] >= 0)
        {
            return;
        }

        int chipLanes = chip.frets;
        int pressed = GetPressedLanes();
        bool openPlayed = chip.bChipIsOpenNote && (pressed & ~auto.Lanes) == 0;
        bool miss = chipLanes != auto.Lanes && ((chipLanes ^ pressed) & ~auto.Lanes) != 0 && !openPlayed;

        chip.bHit = true;
        long time = chip.nPlaybackTimeMs + ghostLag;
        Events.Add(new GuitarEvent
        {
            Kind = EGuitarEvent.AutoNote,
            Chip = chip,
            Time = time,
            ShiftPitch = miss && CDTXMania.ConfigIni.bSpecialist[(int)Side],
            FireLanes = openPlayed ? GuitarAuto.AllLanes : chipLanes & (auto.Lanes | pressed)
        });

        if (miss)
        {
            chip.nLag = 0;
        }
        ApplyHit(chip, time, !miss);

        if (!miss)
        {
            ArmWailing(time + InputAdjustMs);
        }
    }

    public void UpdateInput(long now)
    {
        int pressed = GetPressedLanes();
        UpdateLanes(now, pressed);

        CDTXMania.Pad.GetEvents(Side, EPad.Pick, padEvents);
        foreach (STInputEvent pick in padEvents)
        {
            if (pick.b押された)
            {
                Pick(pick.nTimeStamp - AudioMixer.Timer.nResetAtMs, pressed);
            }
        }

        CDTXMania.Pad.GetEvents(Side, EPad.Wail, padEvents);
        foreach (STInputEvent wail in padEvents)
        {
            if (wail.b押された)
            {
                Wail(wail.nTimeStamp - AudioMixer.Timer.nResetAtMs);
            }
        }
    }

    public void UpdateLanes(long now, int pressed)
    {
        CChip? shown = HeldNote ?? FindNextNote(now);
        int shownLanes = shown != null ? shown.frets : 0;
        LitLanes = pressed | (shownLanes & auto.Lanes);

        if (HeldNote != null)
        {
            UpdateHold(now, pressed, shownLanes);
        }
    }

    private void Pick(long time, int pressed)
    {
        int poorRangeMs = CDTXMania.HitRangesFor(Player, Chart).nPoorSizeMs;
        CChip? note = timeline.NearestNote(time + InputAdjustMs, Part, poorRangeMs, HitState.NotHit, preferPast: true);
        EJudgement judgement = Data.JudgeChip(time, note, InputAdjustMs);
        bool specialist = CDTXMania.ConfigIni.bSpecialist[(int)Side];
        bool light = CDTXMania.ConfigIni.bLight[(int)Side];

        if (note != null && judgement != EJudgement.Miss)
        {
            int noteLanes = note.frets;
            if ((noteLanes & ~auto.Lanes) == (pressed & ~auto.Lanes))
            {
                bool openPlayed = note.bChipIsOpenNote && (pressed & ~auto.Lanes) == 0;
                Events.Add(new GuitarEvent
                {
                    Kind = EGuitarEvent.PickedNote,
                    Chip = note,
                    Time = time,
                    ShiftPitch = judgement == EJudgement.Poor && specialist,
                    FireLanes = openPlayed ? GuitarAuto.AllLanes : noteLanes & (auto.Lanes | pressed)
                });
                ApplyHit(note, time, true);
                ArmWailing(time + InputAdjustMs);
                return;
            }
        }

        Events.Add(new GuitarEvent
        {
            Kind = EGuitarEvent.EmptyPick,
            Chip = EmptyPickSound ?? timeline.NearestNote(time + InputAdjustMs, Part, 0, HitState.DontCare, preferPast: false),
            Miss = !light,
            ShiftPitch = specialist
        });

        if (!light)
        {
            Data.Damage(EJudgement.Miss);
            Data.BreakCombo();
        }
    }

    private void StartHold(CChip note)
    {
        HeldNote = note;
        holdDurationMs = note.chipLongNoteEndPosition.nPlaybackTimeMs - note.nPlaybackTimeMs;
        holdBonuses = 0;
    }

    public void EndHold()
    {
        if (HeldNote != null)
        {
            HeldNote.bIsHittingLongNote = false;
        }

        HeldNote = null;
        holdDurationMs = 0;
        holdBonuses = 0;
    }

    private void UpdateHold(long now, int pressed, int noteLanes)
    {
        CChip note = HeldNote!;
        if ((noteLanes & ~auto.Lanes) != (pressed & ~auto.Lanes))
        {
            if (Data.JudgeChip(now, note.chipLongNoteEndPosition, InputAdjustMs) >= EJudgement.Miss)
            {
                EndHold();
                Events.Add(new GuitarEvent { Kind = EGuitarEvent.HoldRelease });
            }
            return;
        }

        if ((noteLanes & auto.Lanes) != noteLanes)
        {
            Data.Damage(EJudgement.Good);
        }

        int fireLanes = noteLanes & (auto.Lanes | pressed);
        if (fireLanes != 0)
        {
            Events.Add(new GuitarEvent { Kind = EGuitarEvent.HoldFire, Chip = note, FireLanes = fireLanes });
        }

        if (holdBonuses < 5 && now >= note.nPlaybackTimeMs + (holdBonuses + 1) * holdDurationMs / 6)
        {
            Data.AddLongNoteBonus();
            Events.Add(new GuitarEvent { Kind = EGuitarEvent.HoldBonus });
            holdBonuses++;
        }
    }

    private void ArmWailing(long time)
    {
        EChannel marker = Chart == EChartPart.Guitar ? EChannel.Guitar_Wailing : EChannel.Bass_Wailing;
        CChip? chip = timeline.Nearest(time, marker, 140, HitState.NotHit);
        if (chip != null)
        {
            armedWailing.Enqueue(chip);
        }
    }

    public void UpdateWailingMarker(CChip marker)
    {
        float distance = marker.nDistanceFromBar[(int)Side];
        if (marker.bHit || distance >= 0)
        {
            return;
        }

        if (distance < WailingMarkerOutDistance)
        {
            marker.bHit = true;
        }
        if (auto.Wail)
        {
            Wail(marker.nPlaybackTimeMs);
        }
    }

    private void Wail(long time)
    {
        while (armedWailing.Count > 0)
        {
            CChip marker = armedWailing.Peek();
            long since = time - marker.nPlaybackTimeMs;

            if (since < 0)
            {
                return;
            }

            armedWailing.Dequeue();

            if (since > WailingWindowMs)
            {
                continue;
            }

            marker.bHit = true;
            Events.Add(new GuitarEvent { Kind = EGuitarEvent.Wail, Chip = FindWailingSound(marker) });
            if (!auto.Wail)
            {
                AddWailingScore();
            }

            return;
        }
    }

    private CChip? FindNextNote(long now)
    {
        int adjust = auto.Pick ? 0 : InputAdjustMs;
        return timeline.NearestNote(now + adjust, Part, 800, HitState.NotHit, preferPast: true);
    }

    private CChip? FindWailingSound(CChip marker) =>
        Chart == EChartPart.Guitar ? timeline.Nearest(marker.nPlaybackTimeMs, EChannel.Guitar_WailingSound, 0, HitState.DontCare) : null;

    private void AddWailingScore()
    {
        if (CDTXMania.ConfigIni.nSkillMode == 0)
        {
            Data.AddScore(Math.Min(Data.Combo, 500) * 3000L);
            return;
        }

        Data.AddScore(Data.Combo > 500 ? 50000 : Data.Combo * 100);
    }
}
