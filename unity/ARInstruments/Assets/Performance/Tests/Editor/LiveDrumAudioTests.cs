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
    public IEnumerator LiveAudioUsesBukSamplesForBothRegions()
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
            foreach (string region in new[] { "buk_head_a_outer", "buk_head_b_outer" })
                for (int i = 0; i < forces.Length; i++)
                    AssertSingleVoiceForHit(audio, version, region, forces[i], pitches[i] * .92f);
            AssertSingleVoiceForHit(audio, version, "janggu_head_a_outer", .24f,
                janggu.GetPitch(1) * 1.06f);
            AssertSingleVoiceForHit(audio, version, "janggu_head_b_outer", .5f,
                janggu.GetPitch(janggu.SecondarySampleOffset) * 1.05f);

            serializedAudio.Update();
            Assert.That(serializedAudio.FindProperty("bukOuterVolume").floatValue, Is.EqualTo(.65f).Within(.001f));
            Assert.That(serializedAudio.FindProperty("jangguOuterVolume").floatValue, Is.EqualTo(.65f).Within(.001f));
            serializedAudio.FindProperty("bukOuterVolume").floatValue = 0f;
            serializedAudio.FindProperty("jangguOuterVolume").floatValue = 0f;
            serializedAudio.ApplyModifiedPropertiesWithoutUndo();
            foreach (string instrument in new[] { "buk", "janggu" })
                foreach (string face in new[] { "a", "b" })
                    AssertSilentHit(audio, version, $"{instrument}_head_{face}_outer");
            AssertSingleVoiceForHit(audio, version, "buk_head_a_inner", .24f, pitches[1]);
            // Restore Outer gain so missing-profile checks also exercise audible Outer hits.
            serializedAudio.FindProperty("bukOuterVolume").floatValue = .65f;
            serializedAudio.ApplyModifiedPropertiesWithoutUndo();
            audio.SetBukProfile(null);
            foreach (string region in new[] { "buk_head_a_inner", "buk_head_b_inner", "buk_head_a_outer", "buk_head_b_outer" })
                AssertSilentHit(audio, version, region);
        }
        finally
        {
            audio.Stop();
            audio.SetBukProfile(buk);
            Object.Destroy(tunedBuk);
        }

        yield return new ExitPlayMode();
    }

    private static void AssertSilentHit(InstrumentAudioController audio, long version, string region)
    {
        audio.Stop();
        GameEventBus.OnValidHit?.Invoke(new HitEvent { ContextVersion = version, InstrumentId = region, HitForce = .24f });
        Assert.That(audio.IsAnyVoicePlaying, Is.False, region);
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
