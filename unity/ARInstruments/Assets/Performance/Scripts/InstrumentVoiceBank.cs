using UnityEngine;

/// <summary>One bounded pool shared by both drum heads. Retiring voices have two spare slots.</summary>
public sealed class InstrumentVoiceBank
{
    public const int VoiceLimit = 8;
    public const int FadeReserve = 2;
    public const int Capacity = VoiceLimit + FadeReserve;

    private sealed class Voice
    {
        public AudioSource Source;
        public InstrumentVoiceEnvelope Envelope;
        public AudioSource Template;
        public long Sequence;
    }

    private readonly Voice[] voices = new Voice[Capacity];
    private long sequence;

    public InstrumentVoiceBank(Transform parent, AudioSource primary, AudioSource secondary)
    {
        for (int i = 0; i < voices.Length; i++)
        {
            AudioSource template = i % 2 == 0 ? primary : secondary;
            if (template == null) template = primary != null ? primary : secondary;
            if (template == null) continue;
            AudioSource source = Object.Instantiate(template, parent);
            source.name = $"Instrument Voice {i + 1}";
            source.playOnAwake = false;
            source.clip = null;
            source.Stop();
            voices[i] = new Voice
            {
                Source = source,
                Envelope = source.gameObject.AddComponent<InstrumentVoiceEnvelope>(),
                Template = template
            };
        }
    }

    public bool IsAnyVoicePlaying
    {
        get
        {
            foreach (Voice voice in voices)
                if (voice != null && voice.Source != null && voice.Source.isPlaying && !voice.Envelope.IsSilent) return true;
            return false;
        }
    }

    public void Tick()
    {
        foreach (Voice voice in voices)
            if (voice != null && voice.Source != null && voice.Envelope.IsSilent) Stop(voice);
    }

    public bool CanPlay(int count)
    {
        Tick();
        int free = 0;
        foreach (Voice voice in voices)
            if (voice != null && voice.Source != null && !voice.Source.isPlaying) free++;
        return free >= count;
    }

    public bool Play(AudioSource template, AudioClip clip, float gain, float pitch)
    {
        if (template == null || clip == null || !float.IsFinite(gain) || gain <= 0f
            || !float.IsFinite(pitch) || pitch <= 0f) return false;
        Tick();
        Voice available = null;
        foreach (Voice voice in voices)
            if (voice != null && voice.Source != null && !voice.Source.isPlaying)
            {
                available = voice;
                if (voice.Template == template) break;
            }
        // At pathological event rates, keep the in-flight fades rather than cut a waveform or grow the pool.
        if (available == null) return false;

        double now = AudioSettings.dspTime;
        int active = 0;
        Voice oldest = null;
        foreach (Voice voice in voices)
        {
            if (voice == null || voice.Source == null || !voice.Source.isPlaying) continue;
            voice.Envelope.FadeTail(now);
            if (voice.Envelope.IsFading) continue;
            active++;
            if (oldest == null || voice.Sequence < oldest.Sequence) oldest = voice;
        }
        if (active >= VoiceLimit) oldest.Envelope.FadeTail(now, stealing: true);

        Configure(available, template);
        available.Sequence = ++sequence;
        available.Envelope.Begin(pitch);
        available.Source.volume = InstrumentSoundProfile.PlaybackGain;
        available.Source.pitch = pitch;
        available.Source.PlayOneShot(clip, gain);
        return true;
    }

    public void Stop()
    {
        foreach (Voice voice in voices)
            if (voice != null && voice.Source != null) Stop(voice);
    }

    private static void Stop(Voice voice)
    {
        voice.Source.Stop();
        voice.Envelope.Clear();
    }

    private static void Configure(Voice voice, AudioSource template)
    {
        if (voice.Template == template) return;
        AudioSource source = voice.Source;
        source.outputAudioMixerGroup = template.outputAudioMixerGroup;
        source.priority = template.priority;
        source.panStereo = template.panStereo;
        source.spatialBlend = template.spatialBlend;
        source.spatialize = template.spatialize;
        source.spatializePostEffects = template.spatializePostEffects;
        source.rolloffMode = template.rolloffMode;
        source.minDistance = template.minDistance;
        source.maxDistance = template.maxDistance;
        source.dopplerLevel = template.dopplerLevel;
        source.spread = template.spread;
        source.reverbZoneMix = template.reverbZoneMix;
        source.bypassEffects = template.bypassEffects;
        source.bypassListenerEffects = template.bypassListenerEffects;
        source.bypassReverbZones = template.bypassReverbZones;
        source.ignoreListenerPause = template.ignoreListenerPause;
        source.ignoreListenerVolume = template.ignoreListenerVolume;
        source.velocityUpdateMode = template.velocityUpdateMode;
        CopyCurve(source, template, AudioSourceCurveType.CustomRolloff);
        CopyCurve(source, template, AudioSourceCurveType.SpatialBlend);
        CopyCurve(source, template, AudioSourceCurveType.Spread);
        CopyCurve(source, template, AudioSourceCurveType.ReverbZoneMix);
        voice.Template = template;
    }

    private static void CopyCurve(AudioSource target, AudioSource template, AudioSourceCurveType type)
    {
        AnimationCurve curve = template.GetCustomCurve(type);
        if (curve != null) target.SetCustomCurve(type, curve);
    }
}
