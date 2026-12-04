using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using static InstrumentSoundProfile;

/// <summary>
/// Runtime audio synthesizer subscribing to GameEventBus.OnValidHit.
/// Maintains a pooled voice bank and shared InstrumentOutputLimiter on active listeners.
/// </summary>
[DisallowMultipleComponent]
public sealed class InstrumentAudioController : MonoBehaviour
{
    [SerializeField] private JangguSoundProfile jangguProfile;
    [SerializeField] private BukSoundProfile bukProfile;
    [SerializeField] private AudioSource primarySource;
    [SerializeField] private AudioSource secondarySource;

    [Header("Outer region volume (relative to Inner)")]
    [SerializeField, Range(0f, 1f)] private float jangguOuterVolume = 0.65f;
    [SerializeField, Range(0f, 1f)] private float bukOuterVolume = 0.65f;

    private InstrumentVoiceBank voices;
    private readonly List<InstrumentOutputLimiter> limiters = new List<InstrumentOutputLimiter>();
    private Coroutine pendingLimiterAcquisition;

    public bool IsAnyVoicePlaying => voices != null && voices.IsAnyVoicePlaying;

    public void SetBukProfile(BukSoundProfile profile) => bukProfile = profile;

    private void Awake()
    {
        if (primarySource == null)
        {
            primarySource = CreateTemplateSource("PrimaryAudioSource");
        }

        if (secondarySource == null)
        {
            secondarySource = CreateTemplateSource("SecondaryAudioSource");
        }

        voices = new InstrumentVoiceBank(transform, primarySource, secondarySource);
    }

    private void Update() => voices?.Tick();

    private void OnEnable()
    {
        if (!AcquireLimiters())
        {
            pendingLimiterAcquisition = StartCoroutine(AcquireLimitersAfterRemoval());
        }

        GameEventBus.OnValidHit += OnValidHit;
        GameEventBus.OnSessionRunningChanged += OnSessionRunningChanged;
        GameEventBus.OnInstrumentSelected += OnInstrumentSelected;
    }

    private void OnDisable()
    {
        GameEventBus.OnValidHit -= OnValidHit;
        GameEventBus.OnSessionRunningChanged -= OnSessionRunningChanged;
        GameEventBus.OnInstrumentSelected -= OnInstrumentSelected;

        Stop();
        if (pendingLimiterAcquisition != null)
        {
            StopCoroutine(pendingLimiterAcquisition);
            pendingLimiterAcquisition = null;
        }

        for (int i = 0; i < limiters.Count; i++)
        {
            InstrumentOutputLimiter limiter = limiters[i];
            if (limiter != null && --limiter.PreviewUsers == 0)
            {
                limiter.PreviewUsers = -1;
                Destroy(limiter);
            }
        }

        limiters.Clear();
    }

    public void Stop()
    {
        voices?.Stop();
    }

    private void OnSessionRunningChanged(bool isRunning)
    {
        if (!isRunning)
        {
            Stop();
        }
    }

    private void OnInstrumentSelected(InstrumentType _)
    {
        Stop();
    }

    private void OnValidHit(HitEvent hit)
    {
        if (!isActiveAndEnabled || !GameEventBus.IsActiveContext(hit.ContextVersion)
            || string.IsNullOrEmpty(hit.InstrumentId))
        {
            return;
        }

        int strength = InstrumentSoundBinding.GetStrengthIndex(hit.HitForce);
        switch (hit.InstrumentId)
        {
            case "janggu_head_a_inner":
                PlaySample(jangguProfile, primarySource, strength, 1.0f);
                break;
            case "janggu_head_a_outer":
                PlaySample(jangguProfile, primarySource, strength, 1.06f, jangguOuterVolume);
                break;
            case "janggu_head_b_inner":
                PlaySample(jangguProfile, secondarySource, StrengthCount + strength, 1.0f);
                break;
            case "janggu_head_b_outer":
                PlaySample(jangguProfile, secondarySource, StrengthCount + strength, 1.05f, jangguOuterVolume);
                break;
            case "buk_head_a_inner":
            case "buk_head_b_inner":
                PlaySample(bukProfile, secondarySource, strength, 1.0f);
                break;
            case "buk_head_a_outer":
            case "buk_head_b_outer":
                PlaySample(bukProfile, secondarySource, strength, 0.92f, bukOuterVolume);
                break;
        }
    }

    private void PlaySample(InstrumentSoundProfile profile, AudioSource template, int sample, float pitchMultiplier,
        float volumeMultiplier = 1f)
    {
        if (profile == null) return;
        AudioClip clip = profile.GetSample(sample);
        float gain = profile.GetGain(sample) * Mathf.Clamp01(volumeMultiplier);
        float pitch = Mathf.Clamp(profile.GetPitch(sample) * pitchMultiplier, MinPitch, MaxPitch);
        Play(template, clip, gain, pitch);
    }

    private void Play(AudioSource template, AudioClip clip, float gain, float pitch)
    {
        if (isActiveAndEnabled) voices.Play(template, clip, gain, pitch);
    }

    private AudioSource CreateTemplateSource(string sourceName)
    {
        var child = new GameObject(sourceName);
        child.transform.SetParent(transform, false);
        var source = child.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        return source;
    }

    private bool AcquireLimiters()
    {
        bool allAvailable = true;
        foreach (AudioListener listener in FindObjectsByType<AudioListener>())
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
                limiters.Add(limiter);
            }
            else if (limiter.PreviewUsers < 0)
            {
                allAvailable = false;
            }
            else if (limiter.PreviewUsers > 0 && !limiters.Contains(limiter))
            {
                limiter.PreviewUsers++;
                limiters.Add(limiter);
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
}
