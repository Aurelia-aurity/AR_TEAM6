using UnityEngine;

/// <summary>Sample selection and tuning shared by instrument comparison and hit playback.</summary>
public abstract class InstrumentSoundProfile : ScriptableObject
{
    public const int StrengthCount = 3;
    // Temporary listening comparison with output peak protection enabled.
    public static readonly bool OutputLimiterEnabled = true;
    public const float MaxGain = 5f;
    public const float MinPitch = 0.5f;
    public const float MaxPitch = 1.5f;
    public const float MinOuterPitchMultiplier = 0.8f;
    public const float MaxOuterPitchMultiplier = 1.2f;
    [SerializeField] private Vector2 outerPitchMultipliers = Vector2.one;
    [SerializeField, Range(0f, 1f)] private float outerVolume = 0.65f;
    protected InstrumentSoundProfile() { }

    // Only initializes new profiles; Unity restores saved asset values after construction.
    protected InstrumentSoundProfile(Vector2 defaultOuterPitches, float defaultOuterVolume)
    {
        outerPitchMultipliers = defaultOuterPitches;
        outerVolume = defaultOuterVolume;
    }

    public float OuterVolume => Mathf.Clamp01(outerVolume);
    public void SetOuterVolume(float value)
    {
        if (float.IsFinite(value)) outerVolume = Mathf.Clamp01(value);
    }
    public float GetRegionGain(int sample, bool outer) => GetGain(sample) * (outer ? OuterVolume : 1f);
    protected virtual int GetOuterPitchIndex(int sample) => 0;
    public float GetOuterPitchMultiplier(int sample) => Mathf.Clamp(
        outerPitchMultipliers[GetOuterPitchIndex(sample)], MinOuterPitchMultiplier, MaxOuterPitchMultiplier);
    public void SetOuterPitchMultiplier(int sample, float value)
    {
        if (float.IsFinite(value)) outerPitchMultipliers[GetOuterPitchIndex(sample)] =
            Mathf.Clamp(value, MinOuterPitchMultiplier, MaxOuterPitchMultiplier);
    }
    public float GetPlaybackPitch(int sample, bool outer = false) => Mathf.Clamp(
        GetPitch(sample) * (outer ? GetOuterPitchMultiplier(sample) : 1f), MinPitch, MaxPitch);

    public abstract int NumberOfSamples { get; }
    public abstract int SecondarySampleOffset { get; }
    public virtual AudioClip GetReference(int strength) => null;
    public abstract AudioClip GetSample(int sample);
    public abstract float GetGain(int sample);
    public abstract float GetPitch(int sample);
    public abstract void SetGain(int sample, float gain);
    public abstract void SetPitch(int sample, float pitch);
}
