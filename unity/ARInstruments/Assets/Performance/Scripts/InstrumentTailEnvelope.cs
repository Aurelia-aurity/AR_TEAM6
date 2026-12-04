using System;
using System.Threading;

/// <summary>Per-voice tail fade. The render thread owns the playback clock and sample gain.</summary>
public sealed class InstrumentTailEnvelope
{
    public const double AttackSeconds = 0.08;
    public const double FadeToTailSeconds = 0.01;
    public const double FadeOutSeconds = 0.04;
    public const float TailGain = 0.2f;
    public const double StealFadeSeconds = 0.01;

    private sealed class Fade
    {
        public readonly double Start;
        public readonly bool Stealing;
        public Fade(double start, bool stealing) { Start = start; Stealing = stealing; }
    }

    private readonly double protectionSeconds;
    private double startedAt = double.NaN;
    private Fade fade;
    private float currentGain = 1f;
    private int silent;

    public InstrumentTailEnvelope(float pitch)
    {
        if (!float.IsFinite(pitch) || pitch <= 0f) throw new ArgumentOutOfRangeException(nameof(pitch));
        protectionSeconds = AttackSeconds / pitch;
    }

    public bool IsFading => Volatile.Read(ref fade) != null;
    public bool IsSilent => Volatile.Read(ref silent) != 0;
    public float CurrentGain => Volatile.Read(ref currentGain);

    // A hit during protection is ignored, not queued to shorten this voice later.
    public bool TryFade(double now, bool stealing = false)
    {
        if (IsFading) return false;
        double start = Volatile.Read(ref startedAt);
        if (!stealing && (double.IsNaN(start) || now - start < protectionSeconds)) return false;
        Volatile.Write(ref fade, new Fade(now, stealing));
        return true;
    }

    public void Process(float[] samples, int channels, int sampleRate, double bufferStart)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        if (channels <= 0 || samples.Length % channels != 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (samples.Length == 0) return;
        if (double.IsNaN(Volatile.Read(ref startedAt))) Volatile.Write(ref startedAt, bufferStart);

        Fade command = Volatile.Read(ref fade);
        if (command == null) return;
        double frameStep = 1.0 / sampleRate;
        float gain = 1f;
        for (int frame = 0; frame < samples.Length / channels; frame++)
        {
            double elapsed = bufferStart + frame * frameStep - command.Start;
            if (command.Stealing)
                gain = 1f - SmoothStep(elapsed / StealFadeSeconds);
            else if (elapsed < FadeToTailSeconds)
                gain = 1f - (1f - TailGain) * SmoothStep(elapsed / FadeToTailSeconds);
            else
                gain = TailGain * (1f - SmoothStep((elapsed - FadeToTailSeconds) / FadeOutSeconds));

            for (int channel = 0; channel < channels; channel++) samples[frame * channels + channel] *= gain;
        }
        Volatile.Write(ref currentGain, gain);
        if (gain <= 0f) Volatile.Write(ref silent, 1);
    }

    private static float SmoothStep(double value)
    {
        double t = Math.Max(0.0, Math.Min(1.0, value));
        return (float)(t * t * (3.0 - 2.0 * t));
    }
}
