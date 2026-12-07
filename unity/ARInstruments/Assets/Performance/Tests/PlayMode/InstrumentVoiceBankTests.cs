using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class InstrumentVoiceBankTests
{
    private GameObject root;
    private GameObject listener;
    private AudioClip clip;
    private AudioSource primary;
    private AudioSource secondary;
    private InstrumentVoiceBank bank;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("Voice bank test");
        primary = NewTemplate("Primary");
        secondary = NewTemplate("Secondary");
        primary.panStereo = -0.25f;
        secondary.panStereo = 0.25f;
        listener = new GameObject("Voice bank listener", typeof(AudioListener));
        clip = AudioClip.Create("Test hit", 48000, 1, 48000, false);
        var samples = new float[48000];
        for (int i = 0; i < samples.Length; i++) samples[i] = Mathf.Sin(i * 0.04f) * 0.1f;
        clip.SetData(samples, 0);
        bank = new InstrumentVoiceBank(root.transform, primary, secondary);
    }

    [UnityTest]
    public IEnumerator TwoImmediateHeads_RetainBothAttacksAndNaturalTails()
    {
        Assert.That(bank.CanPlay(2), Is.True);
        Assert.That(bank.Play(primary, clip, 1f, 1f), Is.True);
        Assert.That(Playing().Single().volume, Is.EqualTo(1f),
            "The voice must not apply another output multiplier before the listener.");
        Assert.That(bank.Play(secondary, clip, 1f, 1f), Is.True);
        yield return new WaitForSecondsRealtime(0.15f);
        bank.Tick();
        var playing = Playing();
        Assert.That(playing, Has.Length.EqualTo(2));
        Assert.That(playing.All(source => !source.GetComponent<InstrumentVoiceEnvelope>().IsFading), Is.True);
        Assert.That(playing.Select(source => source.panStereo), Is.EquivalentTo(new[] { -0.25f, 0.25f }));
    }

    [UnityTest]
    public IEnumerator LaterSingle_RetiresBothOlderHeadsWithoutFadingItself()
    {
        bank.Play(primary, clip, 1f, 1f);
        bank.Play(secondary, clip, 1f, 1f);
        yield return new WaitForSecondsRealtime(0.2f);
        var older = Playing();
        bank.Play(secondary, clip, 1f, 1f);
        Assert.That(older.All(source => source.GetComponent<InstrumentVoiceEnvelope>().IsFading), Is.True);
        var fresh = Playing().Except(older).Single();
        Assert.That(fresh.GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        yield return new WaitForSecondsRealtime(0.1f);
        bank.Tick();
        Assert.That(Playing(), Is.EqualTo(new[] { fresh }));
        Assert.That(fresh.GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
    }

    [UnityTest]
    public IEnumerator RepeatedPairsAt94ms_KeepTheFinalSingleOutOfTheTailFade()
    {
        for (int hit = 0; hit < 8; hit++)
        {
            Assert.That(bank.Play(primary, clip, 1f, 1f), Is.True);
            Assert.That(bank.Play(secondary, clip, 1f, 0.9f), Is.True);
            double next = AudioSettings.dspTime + 0.094;
            while (AudioSettings.dspTime < next) { bank.Tick(); yield return null; }
        }
        var older = Playing();
        Assert.That(bank.Play(secondary, clip, 1f, 0.9f), Is.True);
        var fresh = Playing().Except(older).Single();
        Assert.That(fresh.GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        Assert.That(older.Any(source => source.GetComponent<InstrumentVoiceEnvelope>().IsFading), Is.True);
        Assert.That(root.GetComponentsInChildren<InstrumentVoiceEnvelope>(), Has.Length.EqualTo(InstrumentVoiceBank.Capacity));
        yield return new WaitForSecondsRealtime(0.1f);
        bank.Tick();
        Assert.That(fresh.isPlaying, Is.True);
        Assert.That(fresh.GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        Assert.That(Playing().Length, Is.LessThanOrEqualTo(3), "Only a recent protected pair may remain with the final single.");
    }

    [UnityTest]
    public IEnumerator BurstIsBounded_StopAndReuseStartWithACleanEnvelope()
    {
        for (int i = 0; i < 100; i++)
            Assert.That(bank.Play(i % 2 == 0 ? primary : secondary, clip, 1f, 1f), Is.True,
                "Even a saturated bank must accept the newest hit.");
        Assert.That(root.GetComponentsInChildren<InstrumentVoiceEnvelope>(), Has.Length.EqualTo(InstrumentVoiceBank.Capacity));
        Assert.That(Playing().Length, Is.LessThanOrEqualTo(InstrumentVoiceBank.Capacity));
        Assert.That(Playing().Count(source => !source.GetComponent<InstrumentVoiceEnvelope>().IsFading),
            Is.LessThanOrEqualTo(InstrumentVoiceBank.VoiceLimit));
        bank.Stop();
        Assert.That(Playing(), Is.Empty);
        Assert.That(bank.Play(secondary, clip, 1f, 0.9f), Is.True);
        var fresh = Playing().Single();
        Assert.That(fresh.pitch, Is.EqualTo(0.9f));
        Assert.That(fresh.panStereo, Is.EqualTo(0.25f));
        Assert.That(fresh.GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        yield return null;
    }

    [UnityTest]
    public IEnumerator FullBank_RecyclesOldestVoicesForBothNewHeads()
    {
        var oldestFirst = new System.Collections.Generic.List<AudioSource>();
        for (int i = 0; i < InstrumentVoiceBank.Capacity; i++)
        {
            var previous = Playing();
            Assert.That(bank.Play(primary, clip, 1f, 0.5f + i * 0.05f), Is.True);
            oldestFirst.Add(Playing().Except(previous).Single());
        }

        Assert.That(Playing(), Has.Length.EqualTo(InstrumentVoiceBank.Capacity));
        Assert.That(bank.CanPlay(2), Is.True, "A pair can reuse two occupied slots instead of being rejected.");
        Assert.That(bank.CanPlay(InstrumentVoiceBank.Capacity + 1), Is.False);
        Assert.That(bank.Play(primary, clip, 1f, 1.3f), Is.True);
        Assert.That(oldestFirst[0].pitch, Is.EqualTo(1.3f), "The first replacement must reuse the oldest slot.");
        Assert.That(oldestFirst[0].GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        Assert.That(bank.Play(secondary, clip, 1f, 1.4f), Is.True);
        Assert.That(oldestFirst[1].pitch, Is.EqualTo(1.4f), "The second head must evict the next oldest, not the new first head.");
        Assert.That(oldestFirst[0].pitch, Is.EqualTo(1.3f));
        Assert.That(oldestFirst[0].GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        Assert.That(oldestFirst[1].GetComponent<InstrumentVoiceEnvelope>().IsFading, Is.False);
        Assert.That(oldestFirst[1].panStereo, Is.EqualTo(0.25f));
        Assert.That(Playing(), Has.Length.EqualTo(InstrumentVoiceBank.Capacity));
        Assert.That(root.GetComponentsInChildren<InstrumentVoiceEnvelope>(), Has.Length.EqualTo(InstrumentVoiceBank.Capacity));
        yield return null;
    }

    private AudioSource NewTemplate(string name)
    {
        var obj = new GameObject(name);
        obj.transform.SetParent(root.transform);
        var source = obj.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        return source;
    }

    private AudioSource[] Playing() => root.GetComponentsInChildren<AudioSource>().Where(source => source.isPlaying).ToArray();

    [TearDown]
    public void TearDown()
    {
        bank.Stop();
        Object.DestroyImmediate(root);
        Object.DestroyImmediate(listener);
        Object.DestroyImmediate(clip);
    }
}
