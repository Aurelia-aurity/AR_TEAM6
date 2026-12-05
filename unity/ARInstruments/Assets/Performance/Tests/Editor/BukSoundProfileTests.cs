using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using System.Linq;
using System.Reflection;

public sealed class BukSoundProfileTests
{
    [Test]
    public void IncludedProfile_MapsThreeReadablePcmSamples()
    {
        var profile = AssetDatabase.LoadAssetAtPath<BukSoundProfile>("Assets/Performance/Audio/BukSoundProfile.asset");
        Assert.That(profile, Is.Not.Null);
        Assert.That(profile.NumberOfSamples, Is.EqualTo(3));
        Assert.That(profile.SecondarySampleOffset, Is.Zero);
        for (int sample = 0; sample < 3; sample++)
        {
            AudioClip clip = profile.GetSample(sample);
            Assert.That(clip.name, Is.EqualTo("Jwago_" + (sample + 1)));
            clip.LoadAudioData();
            var data = new float[clip.samples * clip.channels];
            Assert.That(clip.GetData(data, 0), Is.True);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RegionTuning_UsesSharedGainAndPitchForEachStrength(bool janggu)
    {
        InstrumentSoundProfile profile = janggu
            ? ScriptableObject.CreateInstance<JangguSoundProfile>()
            : ScriptableObject.CreateInstance<BukSoundProfile>();
        try
        {
            profile.SetOuterVolume(.4f);
            for (int sample = 0; sample < profile.NumberOfSamples; sample++)
            {
                profile.SetGain(sample, 1.8f);
                profile.SetPitch(sample, 1.1f);
                Assert.That(profile.GetRegionGain(sample, false), Is.EqualTo(1.8f).Within(.0001f));
                Assert.That(profile.GetRegionGain(sample, true), Is.EqualTo(.72f).Within(.0001f));
                Assert.That(profile.GetPlaybackPitch(sample), Is.EqualTo(1.1f).Within(.0001f));
            }
            profile.SetOuterPitchMultiplier(0, .9f);
            if (janggu) profile.SetOuterPitchMultiplier(3, 1.15f);
            for (int sample = 0; sample < profile.NumberOfSamples; sample++)
            {
                float expected = janggu && sample >= 3 ? 1.15f : .9f;
                Assert.That(profile.GetOuterPitchMultiplier(sample), Is.EqualTo(expected).Within(.0001f));
                Assert.That(profile.GetPlaybackPitch(sample, true), Is.EqualTo(1.1f * expected).Within(.0001f));
                Assert.That(profile.GetPlaybackPitch(sample, false), Is.EqualTo(1.1f).Within(.0001f));
            }
            profile.SetOuterPitchMultiplier(0, 99f);
            profile.SetOuterPitchMultiplier(0, float.NaN);
            Assert.That(profile.GetOuterPitchMultiplier(0), Is.EqualTo(1.2f));
            profile.SetPitch(0, 1.5f);
            Assert.That(profile.GetPlaybackPitch(0, true), Is.EqualTo(1.5f));
            profile.SetOuterPitchMultiplier(0, -1f);
            Assert.That(profile.GetOuterPitchMultiplier(0), Is.EqualTo(.8f));
            profile.SetOuterVolume(2f);
            Assert.That(profile.OuterVolume, Is.EqualTo(1f));
            profile.SetOuterVolume(float.NaN);
            Assert.That(profile.OuterVolume, Is.EqualTo(1f));
            profile.SetOuterVolume(-1f);
            Assert.That(profile.OuterVolume, Is.Zero);
        }
        finally { Object.DestroyImmediate(profile); }
    }

    [Test]
    public void Tuning_ClampsAndRejectsNonFiniteInput()
    {
        var profile = ScriptableObject.CreateInstance<BukSoundProfile>();
        try
        {
            profile.SetGain(0, 99f);
            profile.SetPitch(1, 0f);
            profile.SetGain(0, float.NaN);
            profile.SetPitch(1, float.PositiveInfinity);
            Assert.That(profile.GetGain(0), Is.EqualTo(5f));
            Assert.That(profile.GetPitch(1), Is.EqualTo(0.5f));
        }
        finally { Object.DestroyImmediate(profile); }
    }

    [TestCase(1f)]
    [TestCase(3.9f)]
    [TestCase(5f)]
    public void ActualEditorMix_AllBukPairsStayWithinOutputCeiling(float gain)
    {
        var profile = AssetDatabase.LoadAssetAtPath<BukSoundProfile>("Assets/Performance/Audio/BukSoundProfile.asset");
        var type = System.AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("InstrumentSoundProfileEditor"))
            .First(t => t != null);
        Editor editor = Editor.CreateEditor(profile, type);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                {
                    object[] arguments = { profile.GetSample(a), gain * InstrumentSoundProfile.PlaybackGain,
                        profile.GetSample(b), gain * InstrumentSoundProfile.PlaybackGain, 1f, 1f, null };
                    var clip = (AudioClip)type.GetMethod("ImportPreviewMix", flags).Invoke(editor, arguments);
                    Assert.That(clip, Is.Not.Null, arguments[6] as string);
                    var samples = new float[clip.samples * clip.channels];
                    Assert.That(clip.GetData(samples, 0), Is.True);
                    Assert.That(samples.Max(Mathf.Abs), Is.LessThanOrEqualTo(InstrumentPeakLimiter.Ceiling + 0.0001f));
                    type.GetMethod("StopPlayback", flags).Invoke(editor, null);
                }
        }
        finally { Object.DestroyImmediate(editor); }
    }

}
