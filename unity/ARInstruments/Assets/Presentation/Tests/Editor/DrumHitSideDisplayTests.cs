using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

public sealed class DrumHitSideDisplayTests
{
    [UnityTest]
    public IEnumerator CameraPrefabMapsFacesPairsAndStrength()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        yield return new EnterPlayMode();
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Presentation/Prefabs/CameraDisplay.prefab");
        var instance = Object.Instantiate(asset);
        var viewport = instance.GetComponent<CameraDisplayView>().ViewportRect;
        var frame = (RectTransform)viewport.parent;
        frame.anchorMin = frame.anchorMax = Vector2.one * 0.5f;
        // At this width FitInParent would otherwise leave no horizontal gutters.
        frame.sizeDelta = new Vector2(640f, 400f);
        var camera = new GameObject("Capture Camera").AddComponent<Camera>();
        var canvas = instance.GetComponent<Canvas>();
        var target = CameraDisplayViewTests.PrepareCapture(canvas, camera, 1280, 720);
        Canvas.ForceUpdateCanvases();
        var left = frame.Find("Head A/Syllable").GetComponent<Text>();
        var right = frame.Find("Head B/Syllable").GetComponent<Text>();

        Publish("janggu_head_b_outer");
        Assert.That(right.text, Is.Empty);
        Publish("janggu_head_a_inner");
        Assert.That(left.text, Is.EqualTo("덩"));
        Assert.That(right.text, Is.EqualTo("덩"));
        // Sample the same frame after the display has positioned and enabled its cards.
        instance.GetComponent<DrumHitSideDisplay>().SendMessage("LateUpdate");
        Assert.That(left.gameObject.activeInHierarchy && right.gameObject.activeInHierarchy, Is.True);
        Canvas.ForceUpdateCanvases();
        Texture2D combined = CameraDisplayViewTests.ReadCapture(camera, target);
        foreach (Text side in new[] { left, right })
        {
            var icon = (RectTransform)side.transform.parent.Find("Symbol");
            AssertPixel(combined, camera, icon, Vector2.zero, Color.black);
            AssertPixel(combined, camera, icon, Vector2.right * 47, Color.black);
            AssertPixel(combined, camera, icon, Vector2.right * 25, Color.white);
        }
        Object.Destroy(combined);

        Publish("janggu_head_a_outer");
        yield return new WaitForSecondsRealtime(0.1f);
        yield return null;
        Assert.That(left.text, Is.EqualTo("덕"));
        Publish("janggu_head_b_inner");
        yield return new WaitForSecondsRealtime(0.1f);
        yield return null;
        Assert.That(right.text, Is.EqualTo("쿵"));

        Publish("buk_head_a_inner", 0.17f);
        Publish("buk_head_b_outer", 0.18f);
        Assert.That(left.text, Is.EqualTo("두"));
        Assert.That(right.text, Is.EqualTo("둥"));
        yield return null;
        var leftPanel = (RectTransform)left.transform.parent;
        var rightPanel = (RectTransform)right.transform.parent;
        Assert.That(leftPanel.gameObject.activeSelf && rightPanel.gameObject.activeSelf);
        Assert.That(leftPanel.localPosition.x, Is.LessThan(viewport.localPosition.x + viewport.rect.xMin * viewport.localScale.x));
        Assert.That(rightPanel.localPosition.x, Is.GreaterThan(viewport.localPosition.x + viewport.rect.xMax * viewport.localScale.x));
        yield return new WaitForSecondsRealtime(0.5f);
        yield return null;
        Assert.That(leftPanel.gameObject.activeSelf || rightPanel.gameObject.activeSelf, Is.False);
        CameraDisplayViewTests.ReleaseCapture(canvas, camera, target);
        Object.Destroy(camera.gameObject);
        Object.Destroy(instance);
        yield return new ExitPlayMode();
    }

    private static void AssertPixel(Texture2D image, Camera camera, RectTransform icon, Vector2 local, Color expected)
    {
        Vector2 pixel = RectTransformUtility.WorldToScreenPoint(camera, icon.TransformPoint(local));
        Color actual = image.GetPixel(Mathf.RoundToInt(pixel.x), Mathf.RoundToInt(pixel.y));
        Assert.That(Mathf.Abs(actual.grayscale - expected.grayscale), Is.LessThan(0.15f),
            $"Symbol at {icon.parent.name}, local {local}, pixel {pixel}: {actual}");
    }

    private static void Publish(string region, float force = 1f)
    {
        GameEventBus.OnValidHit?.Invoke(new HitEvent {
            ContextVersion = GameEventBus.ContextVersion, InstrumentId = region, HitForce = force
        });
    }
}
