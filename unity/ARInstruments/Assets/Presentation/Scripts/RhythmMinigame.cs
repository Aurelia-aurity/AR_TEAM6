using System;
using System.Collections.Generic;

/// <summary>The stroke written in one cell of the minigame score.</summary>
public enum MinigameStroke : byte
{
    Rest,
    /// <summary>덩 (⦶): both janggu heads together.</summary>
    Deong,
    /// <summary>쿵 (○): janggu head B.</summary>
    Kung,
    /// <summary>덕 (|): janggu head A.</summary>
    Deok,
    /// <summary>○ on the buk: either head.</summary>
    Buk
}

public enum MinigameHead : byte { JangguA, JangguB, Buk }

public enum MinigameCellResult : byte { None, Success, Failure }

public static class RhythmMinigameScores
{
    private const MinigameStroke R = MinigameStroke.Rest;

    public static readonly IReadOnlyList<MinigameStroke> Janggu = Array.AsReadOnly(new[]
    {
        MinigameStroke.Deong, R, R, MinigameStroke.Kung, R, R,
        MinigameStroke.Kung, R, MinigameStroke.Deok, MinigameStroke.Kung, R, R
    });

    public static readonly IReadOnlyList<MinigameStroke> Buk = Array.AsReadOnly(new[]
    {
        MinigameStroke.Buk, R, R, MinigameStroke.Buk, R, R,
        R, MinigameStroke.Buk, R, MinigameStroke.Buk, R, R
    });

    public static IReadOnlyList<MinigameStroke> For(ScreenInstrument instrument) =>
        instrument == ScreenInstrument.Buk ? Buk : Janggu;

    /// <summary>Maps a hit region to the head that struck it; centre and rim count alike.</summary>
    public static bool TryMapHead(string instrumentId, out MinigameHead head)
    {
        switch (instrumentId)
        {
            case "janggu_head_a_inner": case "janggu_head_a_outer":
                head = MinigameHead.JangguA;
                return true;
            case "janggu_head_b_inner": case "janggu_head_b_outer":
                head = MinigameHead.JangguB;
                return true;
            case "buk_head_a_inner": case "buk_head_a_outer":
            case "buk_head_b_inner": case "buk_head_b_outer":
                head = MinigameHead.Buk;
                return true;
            default:
                head = default;
                return false;
        }
    }
}

/// <summary>
/// Judges one pass over a score. Each cell lasts <c>cellDuration</c>; the first stroke
/// that starts inside a written cell decides it, and a written cell that closes without
/// a stroke fails. Strokes on rests are ignored. Janggu hits on both heads within
/// <c>pairWindow</c> form 덩, so a single stroke is judged once that window has passed.
/// </summary>
public sealed class RhythmMinigameJudge
{
    private readonly MinigameStroke[] score;
    private readonly MinigameCellResult[] results;
    private bool hasPending;
    private MinigameHead pendingHead;
    private float pendingTime;
    private int pendingCell;
    private int closedCells;

    public RhythmMinigameJudge(IReadOnlyList<MinigameStroke> score, float startTime,
        float cellDuration = 0.5f, float pairWindow = 0.1f)
    {
        if (score == null || score.Count == 0) throw new ArgumentException("A score needs cells.", nameof(score));
        if (!(cellDuration > 0f)) throw new ArgumentOutOfRangeException(nameof(cellDuration));
        if (pairWindow < 0f) throw new ArgumentOutOfRangeException(nameof(pairWindow));
        this.score = new MinigameStroke[score.Count];
        for (int i = 0; i < score.Count; i++)
        {
            this.score[i] = score[i];
            if (score[i] != MinigameStroke.Rest) TargetCount++;
        }
        results = new MinigameCellResult[score.Count];
        StartTime = startTime;
        CellDuration = cellDuration;
        PairWindow = pairWindow;
    }

    public event Action<int, MinigameCellResult> CellJudged;

    public float StartTime { get; }
    public float CellDuration { get; }
    public float PairWindow { get; }
    public int CellCount => score.Length;
    public int TargetCount { get; }
    public int SuccessCount { get; private set; }
    public int FailureCount { get; private set; }
    public bool IsFinished => closedCells >= score.Length;

    public MinigameStroke StrokeAt(int cell) => score[cell];
    public MinigameCellResult ResultAt(int cell) => results[cell];

    /// <summary>The cell under the cursor: -1 before the first cell, CellCount after the last.</summary>
    public int CellAt(float time)
    {
        if (time < StartTime) return -1;
        double index = Math.Floor((time - StartTime) / (double)CellDuration);
        return index >= score.Length ? score.Length : (int)index;
    }

    public void Hit(MinigameHead head, float time)
    {
        Advance(time);
        int cell = CellAt(time);
        if (head == MinigameHead.Buk)
        {
            Judge(cell, MinigameStroke.Buk);
            return;
        }
        if (hasPending && pendingHead != head)
        {
            // Advance already settled pending strokes older than the pair window.
            hasPending = false;
            Judge(pendingCell, MinigameStroke.Deong);
            Advance(time);
            return;
        }
        if (hasPending) FlushPending();
        hasPending = true;
        pendingHead = head;
        pendingTime = time;
        pendingCell = cell;
    }

    /// <summary>Settles single strokes past the pair window and fails written cells that closed unplayed.</summary>
    public void Advance(float time)
    {
        if (hasPending && time - pendingTime > PairWindow) FlushPending();
        int closing = Math.Max(0, CellAt(time));
        while (closedCells < closing)
        {
            if (hasPending && pendingCell == closedCells) break;
            int cell = closedCells++;
            if (score[cell] != MinigameStroke.Rest && results[cell] == MinigameCellResult.None)
                SetResult(cell, MinigameCellResult.Failure);
        }
    }

    private void FlushPending()
    {
        hasPending = false;
        Judge(pendingCell, pendingHead == MinigameHead.JangguA ? MinigameStroke.Deok : MinigameStroke.Kung);
    }

    private void Judge(int cell, MinigameStroke stroke)
    {
        if (cell < 0 || cell >= score.Length || score[cell] == MinigameStroke.Rest
            || results[cell] != MinigameCellResult.None)
            return;
        SetResult(cell, stroke == score[cell] ? MinigameCellResult.Success : MinigameCellResult.Failure);
    }

    private void SetResult(int cell, MinigameCellResult result)
    {
        results[cell] = result;
        if (result == MinigameCellResult.Success) SuccessCount++;
        else FailureCount++;
        CellJudged?.Invoke(cell, result);
    }
}

/// <summary>
/// Synthesises the metronome as one mono track so a single scheduled play keeps every
/// click sample-accurate. Clicks fall every <c>beatCells</c> cells, starting with
/// <c>leadInBeats</c> count-in clicks. The first count-in click and the click on the first
/// cell of each pass over the score are accented.
/// </summary>
public static class RhythmMinigameMetronome
{
    public const float ClickSeconds = 0.06f;
    public const float AccentFrequency = 1600f;
    public const float BeatFrequency = 1000f;
    public const float BeatLevel = 0.75f;

    public static int ClickCount(int cellCount, int beatCells, int leadInBeats) =>
        leadInBeats + (cellCount + beatCells - 1) / beatCells;

    public static float BeatSeconds(int beatCells, float cellDuration) => beatCells * cellDuration;

    public static float[] Build(int sampleRate, int cellCount, int beatCells, int leadInBeats,
        float cellDuration, float volume)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (cellCount <= 0) throw new ArgumentOutOfRangeException(nameof(cellCount));
        if (beatCells <= 0) throw new ArgumentOutOfRangeException(nameof(beatCells));
        if (leadInBeats < 0) throw new ArgumentOutOfRangeException(nameof(leadInBeats));
        if (!(cellDuration > 0f)) throw new ArgumentOutOfRangeException(nameof(cellDuration));

        int clicks = ClickCount(cellCount, beatCells, leadInBeats);
        int beatsPerBar = clicks - leadInBeats;
        double beat = BeatSeconds(beatCells, cellDuration);
        int clickLength = (int)Math.Ceiling(ClickSeconds * sampleRate);
        var samples = new float[(int)Math.Round((clicks - 1) * beat * sampleRate) + clickLength];
        for (int click = 0; click < clicks; click++)
        {
            bool accent = click == 0 || (click >= leadInBeats && (click - leadInBeats) % beatsPerBar == 0);
            double frequency = accent ? AccentFrequency : BeatFrequency;
            float level = volume * (accent ? 1f : BeatLevel);
            int offset = (int)Math.Round(click * beat * sampleRate);
            for (int i = 0; i < clickLength && offset + i < samples.Length; i++)
            {
                double t = i / (double)sampleRate;
                // 1 ms attack avoids a pop; the 12 ms decay keeps the click short and dry.
                double envelope = Math.Min(1.0, t / 0.001) * Math.Exp(-t / 0.012);
                samples[offset + i] = (float)(Math.Sin(2.0 * Math.PI * frequency * t) * envelope * level);
            }
        }
        return samples;
    }
}

/// <summary>
/// A continuous, never-decreasing clock on the scale of <c>AudioSettings.dspTime</c>.
/// The DSP clock only advances once per audio buffer, so readings between buffers are
/// extrapolated with the realtime clock. If the DSP clock restarts, for example after an
/// audio device change, the clock carries on and <see cref="Shift"/> records the offset.
/// </summary>
public sealed class RhythmMinigameClock
{
    private bool started;
    private double dspSeen;
    private double realSeen;
    private double last;

    /// <summary>Clock time minus Shift is the matching <c>AudioSettings.dspTime</c>.</summary>
    public double Shift { get; private set; }

    public double Sample(double dsp, double real)
    {
        if (!started)
        {
            started = true;
            dspSeen = dsp;
            realSeen = real;
            last = dsp;
        }
        else if (dsp + Shift < dspSeen)
        {
            Shift = dspSeen + (real - realSeen) - dsp;
            dspSeen = dsp + Shift;
            realSeen = real;
        }
        else if (dsp + Shift != dspSeen)
        {
            dspSeen = dsp + Shift;
            realSeen = real;
        }
        last = Math.Max(last, dspSeen + (real - realSeen));
        return last;
    }
}
