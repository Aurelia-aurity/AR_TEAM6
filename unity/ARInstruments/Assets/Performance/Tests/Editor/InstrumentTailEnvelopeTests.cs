using System;
using NUnit.Framework;

public sealed class InstrumentTailEnvelopeTests
{
    private const int Rate = 48000;

    [Test]
    public void SingleHit_WithoutLaterHitsRetainsItsWholeTail()
    {
        var envelope = new InstrumentTailEnvelope(1f);
        float[] samples = Constant(1.0);
        envelope.Process(samples, 1, Rate, 0.0);
        Assert.That(samples, Is.All.EqualTo(1f));
        Assert.That(envelope.IsFading, Is.False);
    }

    [TestCase(0.0)]
    [TestCase(0.015)]
    [TestCase(0.04)]
    public void NearbyHit_DoesNotFadeOrQueueAFadeForTheProtectedAttack(double offset)
    {
        var envelope = Started();
        Assert.That(envelope.TryFade(offset), Is.False);
        float[] later = Constant(0.2);
        envelope.Process(later, 1, Rate, 0.1);
        Assert.That(later, Is.All.EqualTo(1f));
        Assert.That(envelope.IsFading, Is.False);
    }

    [Test]
    public void NextHitAt94ms_FadesOnlyTheOldVoiceAndNeverRestoresItsTail()
    {
        var old = Started();
        Assert.That(old.TryFade(0.094), Is.True);
        var fresh = new InstrumentTailEnvelope(1f);
        float[] oldSamples = Constant(0.08);
        float[] newSamples = Constant(0.08);
        old.Process(oldSamples, 1, Rate, 0.094);
        fresh.Process(newSamples, 1, Rate, 0.094);
        Assert.That(newSamples, Is.All.EqualTo(1f));
        Assert.That(oldSamples[0], Is.EqualTo(1f));
        Assert.That(oldSamples[480], Is.EqualTo(0.2f).Within(0.00001f));
        Assert.That(oldSamples[2401], Is.Zero);
        for (int i = 1; i < oldSamples.Length; i++)
            Assert.That(oldSamples[i], Is.LessThanOrEqualTo(oldSamples[i - 1]));
        Assert.That(old.TryFade(0.2), Is.False);
        float[] after = Constant(0.01);
        old.Process(after, 1, Rate, 0.2);
        Assert.That(after, Is.All.Zero);
        Assert.That(old.IsSilent, Is.True);
    }

    [Test]
    public void LowerPitch_ExtendsAttackProtectionInPlaybackTime()
    {
        var envelope = Started(0.5f);
        Assert.That(envelope.TryFade(0.094), Is.False);
        Assert.That(envelope.TryFade(0.17), Is.True);
    }

    [Test]
    public void SampleRateAndStereoChannels_DoNotChangeFadeTimeOrBalance()
    {
        foreach (int rate in new[] { 44100, 48000 })
        {
            var envelope = Started();
            envelope.TryFade(0.094);
            var samples = new float[rate / 10 * 2];
            for (int i = 0; i < samples.Length; i += 2) { samples[i] = 1f; samples[i + 1] = -0.5f; }
            envelope.Process(samples, 2, rate, 0.094);
            for (int i = 0; i < samples.Length; i += 2)
                Assert.That(samples[i + 1], Is.EqualTo(-0.5f * samples[i]).Within(0.000001f));
            Assert.That(envelope.IsSilent, Is.True);
        }
    }

    [Test]
    public void BufferBoundaries_DoNotRestartTheFade()
    {
        var whole = Started();
        var split = Started();
        whole.TryFade(0.094);
        split.TryFade(0.094);
        float[] expected = Constant(0.08);
        whole.Process(expected, 1, Rate, 0.094);
        int offset = 0;
        foreach (int size in new[] { 512, 1024, 2304 })
        {
            var block = new float[size];
            Array.Fill(block, 1f);
            split.Process(block, 1, Rate, 0.094 + (double)offset / Rate);
            for (int i = 0; i < block.Length; i++)
                Assert.That(block[i], Is.EqualTo(expected[offset + i]).Within(0.000001f));
            offset += size;
        }
        Assert.That(offset, Is.EqualTo(expected.Length));
    }

    [Test]
    public void CapacitySteal_UsesAShortFadeInsteadOfAnImmediateCut()
    {
        var envelope = Started();
        Assert.That(envelope.TryFade(0.015, stealing: true), Is.True);
        float[] samples = Constant(0.02);
        envelope.Process(samples, 1, Rate, 0.015);
        Assert.That(samples[0], Is.EqualTo(1f));
        Assert.That(samples[240], Is.EqualTo(0.5f).Within(0.00001f));
        Assert.That(samples[481], Is.Zero);
    }

    private static InstrumentTailEnvelope Started(float pitch = 1f)
    {
        var envelope = new InstrumentTailEnvelope(pitch);
        envelope.Process(new[] { 1f }, 1, Rate, 0.0);
        return envelope;
    }

    private static float[] Constant(double seconds)
    {
        var samples = new float[(int)Math.Round(Rate * seconds)];
        Array.Fill(samples, 1f);
        return samples;
    }
}
