using UnityEngine;

public sealed class JangguSoundProfile : InstrumentSoundProfile
{
    public const int SampleCount = 6;

    public JangguSoundProfile() : base(new Vector2(1.11f, 1.13f), .61f) { }

    [SerializeField] private AudioClip[] deong;
    [SerializeField] private AudioClip[] deok;
    [SerializeField] private AudioClip[] kung;

    // x, y, z는 강, 중, 약 순서다.
    [SerializeField] private Vector3 deokVolumes = new Vector3(1.03f, .75f, .9f);
    [SerializeField] private Vector3 kungVolumes = new Vector3(1.03f, 1.7f, 3.1f);
    [SerializeField] private Vector3 deokPitches = new Vector3(1.01f, .99f, 1f);
    [SerializeField] private Vector3 kungPitches = new Vector3(.9f, .9f, .9f);

    public static int GetStrengthIndex(float normalizedForce) => InstrumentSoundBinding.GetStrengthIndex(normalizedForce);

    protected override int GetOuterPitchIndex(int sample) => sample < StrengthCount ? 0 : 1;

    public override int NumberOfSamples => SampleCount;
    public override int SecondarySampleOffset => StrengthCount;
    public override AudioClip GetReference(int strength) => GetDeong(strength);

    public AudioClip GetDeong(int strength) => GetClip(deong, strength);
    public override AudioClip GetSample(int sample) => sample < StrengthCount
        ? GetClip(deok, sample)
        : GetClip(kung, sample - StrengthCount);

    public override float GetGain(int sample) => sample < StrengthCount
        ? deokVolumes[sample] : kungVolumes[sample - StrengthCount];

    public override float GetPitch(int sample) => sample < StrengthCount
        ? deokPitches[sample] : kungPitches[sample - StrengthCount];

    public override void SetGain(int sample, float gain)
    {
        SetSampleValue(ref deokVolumes, ref kungVolumes, sample, Mathf.Clamp(gain, 0f, MaxGain));
    }

    public override void SetPitch(int sample, float pitch)
    {
        SetSampleValue(ref deokPitches, ref kungPitches, sample,
            Mathf.Clamp(pitch, MinPitch, MaxPitch));
    }

    private static AudioClip GetClip(AudioClip[] clips, int index) =>
        clips != null && index < clips.Length ? clips[index] : null;

    private static void SetSampleValue(ref Vector3 deokValues, ref Vector3 kungValues, int sample, float value)
    {
        if (sample < StrengthCount)
        {
            deokValues[sample] = value;
        }
        else
        {
            kungValues[sample - StrengthCount] = value;
        }
    }
}
