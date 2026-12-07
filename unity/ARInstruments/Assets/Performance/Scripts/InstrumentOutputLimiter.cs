using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Scene-owned final mix controls; profile and voice gains remain unchanged.</summary>
[Serializable]
public sealed class InstrumentOutputSettings
{
    public const float DefaultMultiplier = .95f;
    [SerializeField, Min(0f), InspectorName("출력 배율"), Tooltip("최종 믹스에 한 번 곱합니다. 기본값은 0.95이며, 1은 감쇠 없음, 0은 음소거입니다.")]
    private float outputMultiplier = DefaultMultiplier;
    [SerializeField, InspectorName("리미터 사용")]
    private bool limiterEnabled = true;
    [SerializeField, Range(.01f, 1f), InspectorName("출력 상한"), Tooltip("리미터가 허용하는 최대 샘플 크기입니다. 1은 디지털 최대 크기입니다.")]
    private float ceiling = InstrumentPeakLimiter.Ceiling;
    [SerializeField, Min(1f), InspectorName("복원 시간 (ms)"), Tooltip("피크를 줄인 뒤 음량을 원래대로 복원하는 시간입니다. 길수록 천천히 복원합니다.")]
    private float releaseMs = InstrumentPeakLimiter.ReleaseSeconds * 1000f;

    internal InstrumentOutputParameters Capture() => new InstrumentOutputParameters(
        float.IsFinite(outputMultiplier) ? Mathf.Max(0f, outputMultiplier) : DefaultMultiplier,
        limiterEnabled,
        float.IsFinite(ceiling) ? Mathf.Clamp(ceiling, .01f, 1f) : InstrumentPeakLimiter.Ceiling,
        float.IsFinite(releaseMs) ? Mathf.Max(1f, releaseMs) / 1000f : InstrumentPeakLimiter.ReleaseSeconds);
}

// Immutable snapshots are published on the main thread and read once per audio buffer.
internal sealed class InstrumentOutputParameters
{
    public readonly float Multiplier;
    public readonly bool Enabled;
    public readonly float Ceiling;
    public readonly float ReleaseSeconds;

    public InstrumentOutputParameters(float multiplier, bool enabled, float ceiling, float releaseSeconds)
    {
        Multiplier = multiplier;
        Enabled = enabled;
        Ceiling = ceiling;
        ReleaseSeconds = releaseSeconds;
    }
}

[DisallowMultipleComponent]
[RequireComponent(typeof(AudioListener))]
public sealed class InstrumentOutputLimiter : MonoBehaviour
{
    private readonly InstrumentPeakLimiter limiter = new InstrumentPeakLimiter();
    private readonly List<KeyValuePair<object, InstrumentOutputParameters>> owners = new();
    private static readonly InstrumentOutputParameters Defaults = new InstrumentOutputSettings().Capture();
    private volatile InstrumentOutputParameters parameters = Defaults;
    private volatile int sampleRate;

    public float OutputMultiplier => parameters.Multiplier;
    public bool LimiterEnabled => parameters.Enabled;
    public float OutputCeiling => parameters.Ceiling;
    public float ReleaseMs => parameters.ReleaseSeconds * 1000f;

    // Zero means scene-owned. Negative means scheduled for destruction.
    internal int PreviewUsers { get; set; }

    internal void SetOutputSettings(object owner, InstrumentOutputParameters settings)
    {
        // Most recently enabled controller owns the final mix in additive scenes.
        for (int i = 0; i < owners.Count; i++)
        {
            if (!ReferenceEquals(owners[i].Key, owner)) continue;
            owners[i] = new KeyValuePair<object, InstrumentOutputParameters>(owner, settings);
            parameters = owners[owners.Count - 1].Value;
            return;
        }
        owners.Add(new KeyValuePair<object, InstrumentOutputParameters>(owner, settings));
        parameters = settings;
    }

    internal void RemoveOutputSettings(object owner)
    {
        for (int i = owners.Count - 1; i >= 0; i--)
            if (ReferenceEquals(owners[i].Key, owner)) owners.RemoveAt(i);
        parameters = owners.Count == 0 ? Defaults : owners[owners.Count - 1].Value;
    }

    private void Awake() => sampleRate = AudioSettings.outputSampleRate;
    private void OnEnable() => AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
    private void OnDisable() => AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
    private void OnAudioConfigurationChanged(bool deviceWasChanged) => sampleRate = AudioSettings.outputSampleRate;

    private void OnAudioFilterRead(float[] data, int channels)
    {
        var settings = parameters;
        if (settings.Multiplier != 1f)
            for (int i = 0; i < data.Length; i++) data[i] *= settings.Multiplier;
        if (settings.Enabled && InstrumentSoundProfile.OutputLimiterEnabled)
            limiter.Process(data, channels, sampleRate, settings.Ceiling, settings.ReleaseSeconds);
        else
            limiter.Reset();
    }
}
