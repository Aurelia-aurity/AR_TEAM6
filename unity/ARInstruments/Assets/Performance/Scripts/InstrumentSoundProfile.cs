using UnityEngine;

/// <summary>Sample selection and tuning shared by instrument comparison and hit playback.</summary>
public abstract class InstrumentSoundProfile : ScriptableObject
{
    public const int StrengthCount = 3;
    public const float PlaybackGain = 0.95f;
    // Temporary listening comparison with output peak protection enabled.
    public static readonly bool OutputLimiterEnabled = true;
    public const float MaxGain = 5f;
    public const float MinPitch = 0.5f;
    public const float MaxPitch = 1.5f;
    [SerializeField, Range(0f, 1f)] private float outerVolume = 0.65f;
    public float OuterVolume => Mathf.Clamp01(outerVolume);
    public void SetOuterVolume(float value)
    {
        if (float.IsFinite(value)) outerVolume = Mathf.Clamp01(value);
    }
    public float GetRegionGain(int sample, bool outer) => GetGain(sample) * (outer ? OuterVolume : 1f);
    public float GetPlaybackPitch(int sample) => Mathf.Clamp(GetPitch(sample), MinPitch, MaxPitch);

    public abstract int NumberOfSamples { get; }
    public abstract int SecondarySampleOffset { get; }
    public virtual AudioClip GetReference(int strength) => null;
    public abstract AudioClip GetSample(int sample);
    public abstract float GetGain(int sample);
    public abstract float GetPitch(int sample);
    public abstract void SetGain(int sample, float gain);
    public abstract void SetPitch(int sample, float pitch);
}
