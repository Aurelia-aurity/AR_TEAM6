using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public sealed class InstrumentInspectorTuningTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [UnityTest]
    public IEnumerator MixedWindowAndInspectorEdits_PreserveOnlyTouchedFields()
    {
        yield return new EnterPlayMode();
        var editorType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("InstrumentSoundProfileEditor")).First(type => type != null);
        foreach (bool janggu in new[] { false, true })
        {
            // No Outer edit, volume only, A pitch only, and (for Janggu) B pitch only.
            for (int changedOuter = -1; changedOuter < (janggu ? 3 : 2); changedOuter++)
            {
                InstrumentSoundProfile saved = janggu ? ScriptableObject.CreateInstance<JangguSoundProfile>()
                    : ScriptableObject.CreateInstance<BukSoundProfile>();
                var root = new GameObject("Inspector tuning regression");
                root.SetActive(false);
                var player = root.AddComponent<InstrumentSamplePlayer>();
                var playerSettings = new SerializedObject(player);
                playerSettings.FindProperty("profile").objectReferenceValue = saved;
                playerSettings.ApplyModifiedPropertiesWithoutUndo();
                root.SetActive(true);
                player.KeepSessionTuning = true;
                Editor windowEditor = Editor.CreateEditor(saved, editorType);
                Editor sceneEditor = Editor.CreateEditor(player.Profile, editorType);
                editorType.GetProperty("ScenePreview").SetValue(sceneEditor, player);
                string context = $"{(janggu ? "Janggu" : "Buk")}, changed Outer field {changedOuter}";
                try
                {
                    // The Tuning window edits the saved profile while the Inspector still has its session copy.
                    ApplyEdit(windowEditor, settings =>
                    {
                        settings.FindProperty("outerVolume").floatValue = .45f;
                        settings.FindProperty("outerPitchMultipliers").vector2Value = new Vector2(1.08f, janggu ? 1.15f : 1f);
                    });
                    ApplyEdit(sceneEditor, settings =>
                    {
                        var gains = settings.FindProperty(janggu ? "deokVolumes" : "volumes");
                        Vector3 values = gains.vector3Value;
                        values.x = .77f;
                        gains.vector3Value = values;
                        if (changedOuter == 0) settings.FindProperty("outerVolume").floatValue = .55f;
                        if (changedOuter >= 1)
                        {
                            var pitch = settings.FindProperty("outerPitchMultipliers");
                            Vector2 valuesPitch = pitch.vector2Value;
                            valuesPitch[changedOuter - 1] = changedOuter == 1 ? .92f : .87f;
                            pitch.vector2Value = valuesPitch;
                        }
                    });
                    Assert.That(player.SaveSessionTuning(), Is.True, context);
                    Assert.That(saved.OuterVolume, Is.EqualTo(changedOuter == 0 ? .55f : .45f).Within(.0001f), context);
                    Assert.That(saved.GetOuterPitchMultiplier(0), Is.EqualTo(changedOuter == 1 ? .92f : 1.08f).Within(.0001f), context);
                    if (janggu)
                        Assert.That(saved.GetOuterPitchMultiplier(3), Is.EqualTo(changedOuter == 2 ? .87f : 1.15f).Within(.0001f), context);
                    Assert.That(saved.GetGain(0), Is.EqualTo(.77f).Within(.0001f), context);
                }
                finally
                {
                    player.KeepSessionTuning = false;
                    Object.DestroyImmediate(sceneEditor);
                    Object.DestroyImmediate(windowEditor);
                    Object.Destroy(root);
                    Object.Destroy(saved);
                }
            }
        }
    }

    private static void ApplyEdit(Editor editor, Action<SerializedObject> change)
    {
        Type type = editor.GetType();
        type.GetMethod("BeginTuningEdit", PrivateInstance).Invoke(editor, null);
        change(editor.serializedObject);
        Assert.That(type.GetMethod("ApplyTuningChanges", PrivateInstance).Invoke(editor, null), Is.True);
    }

    [UnityTearDown]
    public IEnumerator ExitPlayModeAfterTest()
    {
        if (Application.isPlaying) yield return new ExitPlayMode();
    }
}
