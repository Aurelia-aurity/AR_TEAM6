using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class LiveDrumAudioTests
{
    private const string LiveScenePath = "Assets/Presentation/Scenes/JangguPlacementLive.unity";

    [UnityTest]
    public IEnumerator LiveAudioPlaysOneDedicatedBukSampleForEachInnerHit()
    {
        EditorSceneManager.OpenScene(LiveScenePath);
        GameObject.Find("PrimaryCameraInput").SetActive(false);
        yield return new EnterPlayMode();

        var audio = Object.FindObjectsByType<InstrumentAudioController>(FindObjectsInactive.Include).Single();
        var serializedAudio = new SerializedObject(audio);
        var buk = AssetDatabase.LoadAssetAtPath<BukSoundProfile>("Assets/Performance/Audio/BukSoundProfile.asset");
        Assert.That(buk, Is.Not.Null);
        Assert.That(serializedAudio.FindProperty("bukProfile").objectReferenceValue, Is.SameAs(buk));
        var janggu = (JangguSoundProfile)serializedAudio.FindProperty("jangguProfile").objectReferenceValue;
        Assert.That(janggu, Is.Not.Null);

        // Distinct pitches make the sample index observable on the pooled voice.
        var tunedBuk = Object.Instantiate(buk);
        float[] pitches = { 1.2f, .9f, .7f };
        float[] forces = { .85f, .24f, .15f };
        for (int i = 0; i < pitches.Length; i++) tunedBuk.SetPitch(i, pitches[i]);
        audio.SetBukProfile(tunedBuk);
        long version = GameEventBus.ContextVersion + 1;
        GameEventBus.BeginContext(version);
        GameEventBus.ActivateContext(version);
        try
        {
            foreach (string region in new[] { "buk_head_a_inner", "buk_head_b_inner" })
                for (int i = 0; i < forces.Length; i++)
                    AssertSingleVoiceForHit(audio, version, region, forces[i], pitches[i]);
            AssertSingleVoiceForHit(audio, version, "janggu_head_b_inner", .24f,
                janggu.GetPitch(janggu.SecondarySampleOffset + 1));
            // Live play now emits outer-region events through these existing sound mappings.
            foreach (string region in new[] { "buk_head_a_outer", "buk_head_b_outer" })
                AssertSingleVoiceForHit(audio, version, region, .5f,
                    janggu.GetPitch(janggu.SecondarySampleOffset + 1) * .92f);
            AssertSingleVoiceForHit(audio, version, "janggu_head_a_outer", .24f,
                janggu.GetPitch(1) * 1.06f);
            AssertSingleVoiceForHit(audio, version, "janggu_head_b_outer", .5f,
                janggu.GetPitch(janggu.SecondarySampleOffset + 1) * 1.05f);
        }
        finally
        {
            audio.Stop();
            audio.SetBukProfile(buk);
            Object.Destroy(tunedBuk);
        }

        yield return new ExitPlayMode();
    }

    private static void AssertSingleVoiceForHit(InstrumentAudioController audio, long version, string region,
        float force, float expectedPitch)
    {
        audio.Stop();
        GameEventBus.OnValidHit?.Invoke(new HitEvent { ContextVersion = version, InstrumentId = region, HitForce = force });
        var voices = audio.GetComponentsInChildren<AudioSource>().Where(source => source.isPlaying).ToArray();
        Assert.That(voices, Has.Length.EqualTo(1), region);
        Assert.That(voices[0].pitch, Is.EqualTo(expectedPitch).Within(.001f), region);
    }
}
