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
/// Judges a score that repeats until the game stops. Time is counted in steps: step 0 is
/// the first cell, each step lasts <c>cellDuration</c>, and step n falls on cell
/// <c>n % CellCount</c> of pass <c>n / CellCount</c>. The first stroke that starts inside a
/// written step decides it, and a written step that closes without a stroke fails.
/// Strokes on rests are ignored. Janggu hits on both heads within <c>pairWindow</c> form 덩,
/// so a single stroke is judged once that window has passed.
/// </summary>
public sealed class RhythmMinigameJudge
{
    private readonly MinigameStroke[] score;
    private readonly MinigameCellResult[] results;
    // The step each cell's result belongs to; a later pass replaces it.
    private readonly int[] resultSteps;
    private bool hasPending;
    private MinigameHead pendingHead;
    private float pendingTime;
    private int pendingStep;
    private int closedSteps;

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
        resultSteps = new int[score.Count];
        for (int i = 0; i < resultSteps.Length; i++) resultSteps[i] = -1;
        StartTime = startTime;
        CellDuration = cellDuration;
        PairWindow = pairWindow;
    }

    /// <summary>Raised with the step that was judged and its result.</summary>
    public event Action<int, MinigameCellResult> CellJudged;

    public float StartTime { get; }
    public float CellDuration { get; }
    public float PairWindow { get; }
    public int CellCount => score.Length;
    /// <summary>Written cells in one pass over the score.</summary>
    public int TargetCount { get; }
    /// <summary>Successes over every pass so far.</summary>
    public int SuccessCount { get; private set; }
    /// <summary>Failures over every pass so far.</summary>
    public int FailureCount { get; private set; }

    public MinigameStroke StrokeAt(int cell) => score[cell];
    public int CellOf(int step) => step % score.Length;
    public int PassOf(int step) => step / score.Length;

    /// <summary>The result of a step, or None once a later pass has reached its cell.</summary>
    public MinigameCellResult ResultAt(int step)
    {
        if (step < 0) return MinigameCellResult.None;
        int cell = CellOf(step);
        return resultSteps[cell] == step ? results[cell] : MinigameCellResult.None;
    }

    /// <summary>The step under the cursor: -1 before the first cell, then it keeps counting as the score repeats.</summary>
    public int StepAt(float time)
    {
        if (time < StartTime) return -1;
        return (int)Math.Floor((time - StartTime) / (double)CellDuration);
    }

    public void Hit(MinigameHead head, float time)
    {
        Advance(time);
        int step = StepAt(time);
        if (head == MinigameHead.Buk)
        {
            Judge(step, MinigameStroke.Buk);
            return;
        }
        if (hasPending && pendingHead != head)
        {
            // Advance already settled pending strokes older than the pair window.
            hasPending = false;
            Judge(pendingStep, MinigameStroke.Deong);
            Advance(time);
            return;
        }
        if (hasPending) FlushPending();
        hasPending = true;
        pendingHead = head;
        pendingTime = time;
        pendingStep = step;
    }

    /// <summary>Settles single strokes past the pair window and fails written steps that closed unplayed.</summary>
    public void Advance(float time)
    {
        if (hasPending && time - pendingTime > PairWindow) FlushPending();
        int closing = Math.Max(0, StepAt(time));
        while (closedSteps < closing)
        {
            if (hasPending && pendingStep == closedSteps) break;
            int step = closedSteps++;
            int cell = CellOf(step);
            if (score[cell] != MinigameStroke.Rest && resultSteps[cell] != step)
                SetResult(step, MinigameCellResult.Failure);
        }
    }

    private void FlushPending()
    {
        hasPending = false;
        Judge(pendingStep, pendingHead == MinigameHead.JangguA ? MinigameStroke.Deok : MinigameStroke.Kung);
    }

    private void Judge(int step, MinigameStroke stroke)
    {
        if (step < 0) return;
        int cell = CellOf(step);
        if (score[cell] == MinigameStroke.Rest || resultSteps[cell] == step) return;
        SetResult(step, stroke == score[cell] ? MinigameCellResult.Success : MinigameCellResult.Failure);
    }

    private void SetResult(int step, MinigameCellResult result)
    {
        int cell = CellOf(step);
        results[cell] = result;
        resultSteps[cell] = step;
        if (result == MinigameCellResult.Success) SuccessCount++;
        else FailureCount++;
        CellJudged?.Invoke(step, result);
    }
}

/// <summary>
/// Synthesises the metronome as two mono tracks whose scheduled plays keep every click
/// sample-accurate: a count-in of <c>leadInBeats</c> clicks, then one pass over the score
/// that loops until the game stops. Clicks fall every <c>beatCells</c> cells, and the
/// first click of each track, which falls on the first cell of every pass, is accented.
/// </summary>
public static class RhythmMinigameMetronome
{
    public const float ClickSeconds = 0.06f;
    public const float AccentFrequency = 1600f;
    public const float BeatFrequency = 1000f;
    public const float BeatLevel = 0.75f;

    public static int BeatsPerPass(int cellCount, int beatCells) => (cellCount + beatCells - 1) / beatCells;

    public static float BeatSeconds(int beatCells, float cellDuration) => beatCells * cellDuration;

    /// <summary>The count-in, exactly <c>leadInBeats</c> beats long so the loop starts as it ends.</summary>
    public static float[] BuildCountIn(int sampleRate, int beatCells, int leadInBeats, float cellDuration, float volume)
    {
        Validate(sampleRate, beatCells, cellDuration);
        if (leadInBeats <= 0) throw new ArgumentOutOfRangeException(nameof(leadInBeats));
        double beat = BeatSeconds(beatCells, cellDuration);
        return Clicks(sampleRate, (int)Math.Round(leadInBeats * beat * sampleRate), leadInBeats, beat, volume);
    }

    /// <summary>One pass over the score, exactly <c>cellCount</c> cells long so it loops seamlessly.</summary>
    public static float[] BuildPass(int sampleRate, int cellCount, int beatCells, float cellDuration, float volume)
    {
        Validate(sampleRate, beatCells, cellDuration);
        if (cellCount <= 0) throw new ArgumentOutOfRangeException(nameof(cellCount));
        double beat = BeatSeconds(beatCells, cellDuration);
        int length = (int)Math.Round(cellCount * (double)cellDuration * sampleRate);
        return Clicks(sampleRate, length, BeatsPerPass(cellCount, beatCells), beat, volume);
    }

    private static void Validate(int sampleRate, int beatCells, float cellDuration)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (beatCells <= 0) throw new ArgumentOutOfRangeException(nameof(beatCells));
        if (!(cellDuration > 0f)) throw new ArgumentOutOfRangeException(nameof(cellDuration));
    }

    private static float[] Clicks(int sampleRate, int length, int clicks, double beat, float volume)
    {
        var samples = new float[Math.Max(1, length)];
        int clickLength = (int)Math.Ceiling(ClickSeconds * sampleRate);
        for (int click = 0; click < clicks; click++)
        {
            bool accent = click == 0;
            double frequency = accent ? AccentFrequency : BeatFrequency;
            float level = volume * (accent ? 1f : BeatLevel);
            int offset = (int)Math.Round(click * beat * sampleRate);
            for (int i = 0; i < clickLength; i++)
            {
                double t = i / (double)sampleRate;
                // 1 ms attack avoids a pop; the 12 ms decay keeps the click short and dry.
                double envelope = Math.Min(1.0, t / 0.001) * Math.Exp(-t / 0.012);
                // A tail past the end wraps to the start, so a looping pass keeps it whole.
                samples[(offset + i) % samples.Length] += (float)(Math.Sin(2.0 * Math.PI * frequency * t) * envelope * level);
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
