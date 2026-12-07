using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public sealed class JangguPreviewLimiterTests
{
    private GameObject listenerObject;
    private Scene previewScene;

#if UNITY_EDITOR
    [UnityTest]
    public IEnumerator SceneOutputSettings_UpdateFinalMixAndRestoreSharedLimiter()
    {
        listenerObject = new GameObject("Scene output listener", typeof(AudioListener), typeof(InstrumentOutputLimiter));
        var limiter = listenerObject.GetComponent<InstrumentOutputLimiter>();
        float initialMultiplier = limiter.OutputMultiplier;
        bool initialEnabled = limiter.LimiterEnabled;
        var firstObject = new GameObject("First drum performance");
        var secondObject = new GameObject("Second drum performance");
        try
        {
            var first = firstObject.AddComponent<InstrumentAudioController>();
            SetOutput(first, .5f, false, .7f, 120f);
            yield return null;
            Assert.That(limiter.OutputMultiplier, Is.EqualTo(.5f));
            Assert.That(limiter.LimiterEnabled, Is.False);
            Assert.That(limiter.OutputCeiling, Is.EqualTo(.7f));
            Assert.That(limiter.ReleaseMs, Is.EqualTo(120f).Within(.001f));

            // Invoke Unity's DSP callback deterministically to inspect the final sample data.
            var process = typeof(InstrumentOutputLimiter).GetMethod("OnAudioFilterRead",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var samples = new[] { .8f, -.8f };
            process.Invoke(limiter, new object[] { samples, 2 });
            Assert.That(samples, Is.EqualTo(new[] { .4f, -.4f }).Within(.0001f));

            var second = secondObject.AddComponent<InstrumentAudioController>();
            SetOutput(second, 2f, true, .6f, 50f);
            yield return null;
            samples = new[] { .8f, -.8f };
            process.Invoke(limiter, new object[] { samples, 2 });
            Assert.That(samples[0], Is.EqualTo(.6f).Within(.0001f));
            Assert.That(samples[1], Is.EqualTo(-.6f).Within(.0001f));

            second.enabled = false;
            Assert.That(limiter.OutputMultiplier, Is.EqualTo(.5f));
            first.enabled = false;
            Assert.That(limiter.OutputMultiplier, Is.EqualTo(initialMultiplier));
            Assert.That(limiter.LimiterEnabled, Is.EqualTo(initialEnabled));
            Assert.That(listenerObject.GetComponent<InstrumentOutputLimiter>(), Is.SameAs(limiter));
        }
        finally
        {
            Object.Destroy(firstObject);
            Object.Destroy(secondObject);
        }
        yield return null;
    }

    private static void SetOutput(InstrumentAudioController controller, float multiplier, bool enabled,
        float ceiling, float releaseMs)
    {
        var serialized = new UnityEditor.SerializedObject(controller);
        var settings = serialized.FindProperty("outputSettings");
        settings.FindPropertyRelative("outputMultiplier").floatValue = multiplier;
        settings.FindPropertyRelative("limiterEnabled").boolValue = enabled;
        settings.FindPropertyRelative("ceiling").floatValue = ceiling;
        settings.FindPropertyRelative("releaseMs").floatValue = releaseMs;
        serialized.ApplyModifiedProperties();
    }

    [UnityTest]
    public IEnumerator DisabledPreview_PairButtonStaysSilentUntilReenabled()
    {
        const string scenePath = "Assets/Performance/Scenes/JangguAudioPreview.unity";
        yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
            scenePath, new LoadSceneParameters(LoadSceneMode.Additive));
        previewScene = SceneManager.GetSceneByPath(scenePath);
        yield return null;

        JangguAudioPreview preview = null;
        UnityEngine.UI.Button pairButton = null;
        foreach (var root in previewScene.GetRootGameObjects())
        {
            if (preview == null)
            {
                preview = root.GetComponentInChildren<JangguAudioPreview>();
            }

            foreach (var button in root.GetComponentsInChildren<UnityEngine.UI.Button>())
            {
                for (int index = 0; index < button.onClick.GetPersistentEventCount(); index++)
                {
                    if (button.onClick.GetPersistentMethodName(index) == nameof(JangguAudioPreview.PlayPair))
                    {
                        pairButton = button;
                        break;
                    }
                }
            }
        }

        Assert.That(preview, Is.Not.Null);
        Assert.That(pairButton, Is.Not.Null);
        var sources = preview.GetComponentsInChildren<AudioSource>();
        Assert.That(sources.Length, Is.GreaterThan(0));
        pairButton.onClick.Invoke();
        Assert.That(System.Array.Exists(sources, source => source.isPlaying), Is.True,
            "The scene button must play audio before disabling the preview.");

        preview.enabled = false;
        yield return null;
        Assert.That(preview.gameObject.activeInHierarchy, Is.True);
        Assert.That(Object.FindObjectsByType<InstrumentOutputLimiter>(), Is.Empty);
        pairButton.onClick.Invoke();
        preview.PlaySample(0);
        preview.PlayDeong(0);
        Assert.That(System.Array.Exists(preview.GetComponentsInChildren<AudioSource>(), source => source.isPlaying),
            Is.False, "Disabled previews must reject pair, sample, and Deong playback.");
        yield return null;
        Assert.That(System.Array.Exists(preview.GetComponentsInChildren<AudioSource>(), source => source.isPlaying),
            Is.False);

        preview.enabled = true;
        yield return null;
        Assert.That(Object.FindObjectsByType<InstrumentOutputLimiter>(), Is.Not.Empty);
        pairButton.onClick.Invoke();
        Assert.That(System.Array.Exists(preview.GetComponentsInChildren<AudioSource>(), source => source.isPlaying),
            Is.True, "Reenabling the preview must restore pair playback.");
    }
#endif

    [UnityTest]
    public IEnumerator UnloadingPreview_RemovesItsLimiterFromPersistentListener()
    {
        listenerObject = new GameObject("Main listener", typeof(AudioListener));
        previewScene = SceneManager.CreateScene("Additive preview");
        var first = CreatePreview();
        CreatePreview();
        var limiter = listenerObject.GetComponent<InstrumentOutputLimiter>();
        Assert.That(limiter != null, Is.True);

        first.enabled = false;
        yield return null;
        Assert.That(listenerObject.GetComponent<InstrumentOutputLimiter>(), Is.SameAs(limiter));

        yield return SceneManager.UnloadSceneAsync(previewScene);
        yield return null;
        Assert.That(listenerObject != null, Is.True);
        Assert.That(listenerObject.GetComponent<InstrumentOutputLimiter>() == null, Is.True);
    }

    [UnityTest]
    public IEnumerator ClosingPreview_PreservesAnExistingLimiter()
    {
        listenerObject = new GameObject("Main listener", typeof(AudioListener), typeof(InstrumentOutputLimiter));
        var existing = listenerObject.GetComponent<InstrumentOutputLimiter>();
        previewScene = SceneManager.CreateScene("Additive preview");
        CreatePreview();

        yield return SceneManager.UnloadSceneAsync(previewScene);
        yield return null;
        Assert.That(listenerObject.GetComponent<InstrumentOutputLimiter>(), Is.SameAs(existing));
    }

    private JangguAudioPreview CreatePreview()
    {
        var preview = new GameObject("Janggu preview");
        SceneManager.MoveGameObjectToScene(preview, previewScene);
        return preview.AddComponent<JangguAudioPreview>();
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (previewScene.IsValid() && previewScene.isLoaded)
        {
            yield return SceneManager.UnloadSceneAsync(previewScene);
        }

        Object.Destroy(listenerObject);
        yield return null;
    }
}
