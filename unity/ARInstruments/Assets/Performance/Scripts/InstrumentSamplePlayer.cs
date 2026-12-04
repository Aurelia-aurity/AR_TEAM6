using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using static InstrumentSoundProfile;

public class InstrumentSamplePlayer : MonoBehaviour
{
    [SerializeField] private InstrumentSoundProfile profile;
    [SerializeField] private AudioSource primarySource;
    [SerializeField] private AudioSource secondarySource;

    private InstrumentSoundProfile sessionProfile;
    private int editedGains;
    private int editedPitches;
    private bool editedOuterVolume;
    private int editedOuterPitches;

    public bool KeepSessionTuning { get; set; }
    public InstrumentSoundProfile SavedProfile => profile;
    public InstrumentSoundProfile Profile => sessionProfile != null ? sessionProfile : profile;

    private InstrumentVoiceBank voices;

    private readonly List<InstrumentOutputLimiter> previewLimiters = new();
    private Coroutine pendingLimiterAcquisition;

    protected virtual void Awake()
    {
        if (profile != null)
        {
            sessionProfile = Instantiate(profile);
        }

        voices = new InstrumentVoiceBank(transform, primarySource, secondarySource);
    }

    private void Update() => voices?.Tick();

    protected virtual void OnEnable()
    {
        if (!AcquireLimiters())
        {
            pendingLimiterAcquisition = StartCoroutine(AcquireLimitersAfterRemoval());
        }
    }

    private bool AcquireLimiters()
    {
        bool allAvailable = true;
        foreach (var listener in FindObjectsByType<AudioListener>())
        {
            if (!listener.isActiveAndEnabled)
            {
                continue;
            }

            var limiter = listener.GetComponent<InstrumentOutputLimiter>();
            if (limiter == null)
            {
                limiter = listener.gameObject.AddComponent<InstrumentOutputLimiter>();
                limiter.PreviewUsers = 1;
                previewLimiters.Add(limiter);
            }
            else if (limiter.PreviewUsers < 0)
            {
                // Wait for Unity to remove the old component before adding a replacement.
                allAvailable = false;
            }
            else if (limiter.PreviewUsers > 0 && !previewLimiters.Contains(limiter))
            {
                limiter.PreviewUsers++;
                previewLimiters.Add(limiter);
            }
        }

        return allAvailable;
    }

    private IEnumerator AcquireLimitersAfterRemoval()
    {
        do
        {
            yield return null;
        }
        while (!AcquireLimiters());

        pendingLimiterAcquisition = null;
    }

    protected virtual void OnDisable()
    {
        Stop();
        if (pendingLimiterAcquisition != null)
        {
            StopCoroutine(pendingLimiterAcquisition);
            pendingLimiterAcquisition = null;
        }

        foreach (var limiter in previewLimiters)
        {
            if (limiter != null && --limiter.PreviewUsers == 0)
            {
                limiter.PreviewUsers = -1;
                Destroy(limiter);
            }
        }

        previewLimiters.Clear();
    }

    protected virtual void OnDestroy()
    {
        if (sessionProfile != null)
        {
            Destroy(sessionProfile);
        }
    }

    public float GetGain(int sample) => Profile != null ? Profile.GetGain(sample) : 1f;
    public float GetPitch(int sample) => Profile != null ? Profile.GetPitch(sample) : 1f;
    public void SetGain(int sample, float gain)
    {
        if (sessionProfile != null)
        {
            sessionProfile.SetGain(sample, gain);
            editedGains |= 1 << sample;
        }
    }

    public void SetPitch(int sample, float pitch)
    {
        if (sessionProfile != null)
        {
            sessionProfile.SetPitch(sample, pitch);
            editedPitches |= 1 << sample;
        }
    }

    public void SetOuterVolume(float value)
    {
        if (sessionProfile == null) return;
        sessionProfile.SetOuterVolume(value);
        editedOuterVolume = true;
    }

    public void SetOuterPitchMultiplier(int sample, float value)
    {
        if (sessionProfile == null) return;
        sessionProfile.SetOuterPitchMultiplier(sample, value);
        editedOuterPitches |= 1 << sample;
    }

    public bool SaveSessionTuning()
    {
        if (!KeepSessionTuning || sessionProfile == null || profile == null ||
            ((editedGains | editedPitches | editedOuterPitches) == 0 && !editedOuterVolume))
        {
            return false;
        }

        if (editedOuterVolume) profile.SetOuterVolume(sessionProfile.OuterVolume);

        for (int sample = 0; sample < Profile.NumberOfSamples; sample++)
        {
            int mask = 1 << sample;
            if ((editedOuterPitches & mask) != 0)
                profile.SetOuterPitchMultiplier(sample, sessionProfile.GetOuterPitchMultiplier(sample));
            if ((editedGains & mask) != 0)
            {
                profile.SetGain(sample, sessionProfile.GetGain(sample));
            }

            if ((editedPitches & mask) != 0)
            {
                profile.SetPitch(sample, sessionProfile.GetPitch(sample));
            }
        }

        return true;
    }

    public void PlayReference(int strength)
    {
        Play(primarySource, Profile?.GetReference(strength), 1f, 1f);
    }

    public void PlaySample(int sample)
    {
        AudioClip clip = Profile?.GetSample(sample);
        Play(primarySource, clip, GetGain(sample), GetPitch(sample));
    }

    public void PlayInnerSample(int sample) => PlayRegionSample(sample, false);
    public void PlayOuterSample(int sample) => PlayRegionSample(sample, true);

    public void PlayRegionSample(int sample, bool outer)
    {
        if (Profile == null) return;
        Stop();
        Play(sample >= StrengthCount ? secondarySource : primarySource, Profile.GetSample(sample),
            Profile.GetRegionGain(sample, outer), Profile.GetPlaybackPitch(sample, outer));
    }

    public void PlayPair(int selection)
    {
        if (!isActiveAndEnabled || pendingLimiterAcquisition != null || Profile == null || !voices.CanPlay(2)) return;
        int primaryStrength = selection / StrengthCount;
        int secondaryStrength = selection % StrengthCount;
        int secondarySample = Profile.SecondarySampleOffset + secondaryStrength;
        Play(primarySource, Profile?.GetSample(primaryStrength), GetGain(primaryStrength), GetPitch(primaryStrength));
        Play(secondarySource, Profile?.GetSample(secondarySample), GetGain(secondarySample), GetPitch(secondarySample));
    }

    public bool SaveTuning()
    {
        bool previous = KeepSessionTuning;
        KeepSessionTuning = true;
        try
        {
            bool saved = SaveSessionTuning();
#if UNITY_EDITOR
            if (saved)
            {
                UnityEditor.EditorUtility.SetDirty(SavedProfile);
                UnityEditor.AssetDatabase.SaveAssetIfDirty(SavedProfile);
            }
#endif
            return saved;
        }
        finally { KeepSessionTuning = previous; }
    }

    public void Stop() => voices?.Stop();

    private void Play(AudioSource template, AudioClip clip, float gain, float pitch)
    {
        if (isActiveAndEnabled && pendingLimiterAcquisition == null) voices.Play(template, clip, gain, pitch);
    }
}
