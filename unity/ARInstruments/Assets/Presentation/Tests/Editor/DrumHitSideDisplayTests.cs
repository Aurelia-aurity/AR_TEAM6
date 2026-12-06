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
        frame.sizeDelta = new Vector2(1200f, 400f);
        Canvas.ForceUpdateCanvases();
        var left = frame.Find("Head A/Syllable").GetComponent<Text>();
        var right = frame.Find("Head B/Syllable").GetComponent<Text>();

        Publish("janggu_head_b_outer");
        Assert.That(right.text, Is.Empty);
        Publish("janggu_head_a_inner");
        Assert.That(left.text, Is.EqualTo("덩"));
        Assert.That(right.text, Is.EqualTo("덩"));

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
        Assert.That(leftPanel.localPosition.x, Is.LessThan(viewport.localPosition.x + viewport.rect.xMin));
        Assert.That(rightPanel.localPosition.x, Is.GreaterThan(viewport.localPosition.x + viewport.rect.xMax));
        yield return new WaitForSecondsRealtime(0.5f);
        yield return null;
        Assert.That(leftPanel.gameObject.activeSelf || rightPanel.gameObject.activeSelf, Is.False);
        Object.Destroy(instance);
        yield return new ExitPlayMode();
    }

    private static void Publish(string region, float force = 1f)
    {
        GameEventBus.OnValidHit?.Invoke(new HitEvent {
            ContextVersion = GameEventBus.ContextVersion, InstrumentId = region, HitForce = force
        });
    }
}
