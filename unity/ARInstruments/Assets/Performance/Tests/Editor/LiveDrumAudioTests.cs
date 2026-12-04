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
        var tunedJanggu = Object.Instantiate(janggu);
        // Exercise a controlled baseline independently of the saved listening preferences.
        tunedBuk.SetOuterVolume(.65f);
        tunedBuk.SetOuterPitchMultiplier(0, 1f);
        tunedJanggu.SetOuterVolume(.65f);
        tunedJanggu.SetOuterPitchMultiplier(0, 1f);
        tunedJanggu.SetOuterPitchMultiplier(3, 1f);
        serializedAudio.FindProperty("jangguProfile").objectReferenceValue = tunedJanggu;
        serializedAudio.ApplyModifiedPropertiesWithoutUndo();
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
                    AssertSingleVoiceForHit(audio, version, region, forces[i], pitches[i]);
            AssertSingleVoiceForHit(audio, version, "janggu_head_a_outer", .24f,
                janggu.GetPitch(1));
            AssertSingleVoiceForHit(audio, version, "janggu_head_b_outer", .5f,
                janggu.GetPitch(janggu.SecondarySampleOffset));

            tunedBuk.SetOuterPitchMultiplier(0, .9f);
            tunedJanggu.SetOuterPitchMultiplier(0, 1.1f);
            tunedJanggu.SetOuterPitchMultiplier(3, .85f);
            AssertSingleVoiceForHit(audio, version, "buk_head_a_outer", .24f, pitches[1] * .9f);
            AssertSingleVoiceForHit(audio, version, "buk_head_b_outer", .24f, pitches[1] * .9f);
            AssertSingleVoiceForHit(audio, version, "buk_head_a_inner", .24f, pitches[1]);
            AssertSingleVoiceForHit(audio, version, "janggu_head_a_outer", .24f, janggu.GetPitch(1) * 1.1f);
            AssertSingleVoiceForHit(audio, version, "janggu_head_b_outer", .24f, janggu.GetPitch(4) * .85f);

            // The tuning inspector's runtime preview must use the same pitch and replace its previous voice.
            var previewRoot = new GameObject("Region tuning preview test");
            previewRoot.SetActive(false);
            var sourceObject = new GameObject("Preview source");
            sourceObject.transform.SetParent(previewRoot.transform);
            var source = sourceObject.AddComponent<AudioSource>();
            var player = previewRoot.AddComponent<InstrumentSamplePlayer>();
            var playerSettings = new SerializedObject(player);
            playerSettings.FindProperty("profile").objectReferenceValue = tunedBuk;
            playerSettings.FindProperty("primarySource").objectReferenceValue = source;
            playerSettings.FindProperty("secondarySource").objectReferenceValue = source;
            playerSettings.ApplyModifiedPropertiesWithoutUndo();
            previewRoot.SetActive(true);
            try
            {
                player.PlayRegionSample(1, false);
                player.PlayRegionSample(1, true);
                var playing = player.GetComponentsInChildren<AudioSource>().Where(v => v.isPlaying).ToArray();
                Assert.That(playing, Has.Length.EqualTo(1));
                Assert.That(playing[0].pitch, Is.EqualTo(pitches[1] * .9f).Within(.001f));
                player.SetOuterVolume(0f);
                player.PlayRegionSample(1, true);
                Assert.That(player.GetComponentsInChildren<AudioSource>().Any(v => v.isPlaying), Is.False);
                player.SetOuterVolume(.4f);
                player.SetOuterPitchMultiplier(0, 1.1f);
                Assert.That(player.SaveSessionTuning(), Is.False);
                Assert.That(tunedBuk.OuterVolume, Is.EqualTo(.65f).Within(.001f));
                player.KeepSessionTuning = true;
                Assert.That(player.SaveSessionTuning(), Is.True);
                Assert.That(tunedBuk.OuterVolume, Is.EqualTo(.4f).Within(.001f));
                Assert.That(tunedBuk.GetOuterPitchMultiplier(1), Is.EqualTo(1.1f).Within(.001f));
            }
            finally
            {
                player.Stop();
                Object.Destroy(previewRoot);
                tunedBuk.SetOuterVolume(.65f);
            }

            Assert.That(tunedBuk.OuterVolume, Is.EqualTo(.65f).Within(.001f));
            Assert.That(tunedJanggu.OuterVolume, Is.EqualTo(.65f).Within(.001f));
            tunedBuk.SetOuterVolume(0f);
            tunedJanggu.SetOuterVolume(0f);
            foreach (string instrument in new[] { "buk", "janggu" })
                foreach (string face in new[] { "a", "b" })
                    AssertSilentHit(audio, version, $"{instrument}_head_{face}_outer");
            AssertSingleVoiceForHit(audio, version, "buk_head_a_inner", .24f, pitches[1]);
            // Restore Outer gain so missing-profile checks also exercise audible Outer hits.
            tunedBuk.SetOuterVolume(.65f);
            audio.SetBukProfile(null);
            foreach (string region in new[] { "buk_head_a_inner", "buk_head_b_inner", "buk_head_a_outer", "buk_head_b_outer" })
                AssertSilentHit(audio, version, region);
        }
        finally
        {
            audio.Stop();
            audio.SetBukProfile(buk);
            serializedAudio.Update();
            serializedAudio.FindProperty("jangguProfile").objectReferenceValue = janggu;
            serializedAudio.ApplyModifiedPropertiesWithoutUndo();
            Object.Destroy(tunedBuk);
            Object.Destroy(tunedJanggu);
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
