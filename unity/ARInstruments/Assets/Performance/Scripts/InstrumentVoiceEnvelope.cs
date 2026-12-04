using System;
using System.Threading;
using UnityEngine;

/// <summary>Applies only this AudioSource's tail fade before voices reach the listener limiter.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(AudioSource))]
public sealed class InstrumentVoiceEnvelope : MonoBehaviour
{
    private InstrumentTailEnvelope envelope;
    private int sampleRate;

    public bool IsFading => Volatile.Read(ref envelope)?.IsFading ?? false;
    public bool IsSilent => Volatile.Read(ref envelope)?.IsSilent ?? false;

    private void Awake() => RefreshSampleRate();
    private void OnEnable() => AudioSettings.OnAudioConfigurationChanged += OnConfigurationChanged;
    private void OnDisable() => AudioSettings.OnAudioConfigurationChanged -= OnConfigurationChanged;
    private void OnConfigurationChanged(bool _) => RefreshSampleRate();
    private void RefreshSampleRate() => Volatile.Write(ref sampleRate, AudioSettings.outputSampleRate);

    public void Begin(float pitch) => Volatile.Write(ref envelope, new InstrumentTailEnvelope(pitch));
    public void Clear() => Volatile.Write(ref envelope, null);
    public bool FadeTail(double now, bool stealing = false) => Volatile.Read(ref envelope)?.TryFade(now, stealing) ?? false;

    private void OnAudioFilterRead(float[] data, int channels)
    {
        InstrumentTailEnvelope current = Volatile.Read(ref envelope);
        int rate = Volatile.Read(ref sampleRate);
        if (current == null || rate <= 0)
        {
            Array.Clear(data, 0, data.Length);
            return;
        }
        current.Process(data, channels, rate, AudioSettings.dspTime);
    }
}
