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
    [SerializeField, HideInInspector] private AudioSource primarySource;
    [SerializeField, HideInInspector] private AudioSource secondarySource;

    [SerializeField, InspectorName("공통 출력 · 리미터")]
    private InstrumentOutputSettings outputSettings = new InstrumentOutputSettings();
    private volatile bool outputSettingsDirty;

    private void OnValidate() => outputSettingsDirty = true;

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

    private void Update()
    {
        voices?.Tick();
        if (!outputSettingsDirty) return;
        outputSettingsDirty = false;
        var settings = outputSettings.Capture();
        foreach (var limiter in limiters)
            if (limiter != null) limiter.SetOutputSettings(this, settings);
    }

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
            if (limiter == null) continue;
            limiter.RemoveOutputSettings(this);
            if (limiter.PreviewUsers > 0 && --limiter.PreviewUsers == 0)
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
        bool played;
        switch (hit.InstrumentId)
        {
            case "janggu_head_a_inner":
                played = PlaySample(jangguProfile, primarySource, strength);
                break;
            case "janggu_head_a_outer":
                played = PlaySample(jangguProfile, primarySource, strength, true);
                break;
            case "janggu_head_b_inner":
                played = PlaySample(jangguProfile, secondarySource, StrengthCount + strength);
                break;
            case "janggu_head_b_outer":
                played = PlaySample(jangguProfile, secondarySource, StrengthCount + strength, true);
                break;
            case "buk_head_a_inner":
            case "buk_head_b_inner":
                played = PlaySample(bukProfile, secondarySource, strength);
                break;
            case "buk_head_a_outer":
            case "buk_head_b_outer":
                played = PlaySample(bukProfile, secondarySource, strength, true);
                break;
            default:
                return;
        }

        if (played) GameEventBus.PublishHitSoundPlayed(hit.InstrumentId, strength);
    }

    private bool PlaySample(InstrumentSoundProfile profile, AudioSource template, int sample, bool outer = false)
    {
        if (profile == null) return false;
        AudioClip clip = profile.GetSample(sample);
        float gain = profile.GetRegionGain(sample, outer);
        float pitch = profile.GetPlaybackPitch(sample, outer);
        return voices.Play(template, clip, gain, pitch);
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
        var settings = outputSettings.Capture();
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
            }
            if (limiter.PreviewUsers < 0) continue;
            if (!limiters.Contains(limiter)) limiters.Add(limiter);
            limiter.SetOutputSettings(this, settings);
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
