using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public sealed class LiveDrumRegionTests
{
    [UnityTest]
    public IEnumerator LiveContextDetectsBothFacesAndSeparatesCentresFromOuterLeather()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        yield return new EnterPlayMode();
        foreach (string instrument in new[] { "Janggu", "Buk" })
            foreach (float scale in new[] { 1f, 1.6f }) VerifyLiveContext(instrument, scale);
        yield return new ExitPlayMode();
    }

    private static void VerifyLiveContext(string instrument, float scale)
    {
        var root = new GameObject("Test Camera");
        var host = new GameObject("Live Performance");
        GameObject model = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
            $"Assets/Presentation/Prefabs/{instrument}.prefab"), root.transform);
        model.transform.SetPositionAndRotation(new Vector3(.3f, .2f, 1.4f), Quaternion.Euler(15f, 37f, 9f));
        model.transform.localScale = Vector3.one * scale;
        var performance = host.AddComponent<LiveDrumPerformance>();
        // 소프트 타격 검증용 기준을 명시하여 실제 Live 튜닝 기본값과 분리한다.
        var settings = new SerializedObject(performance);
        settings.FindProperty("hitSettings").FindPropertyRelative("minVelocityToTrigger").floatValue = 1f;
        settings.ApplyModifiedPropertiesWithoutUndo();
        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        try
        {
            MeshFilter[] meshes = model.GetComponentsInChildren<MeshFilter>();
            foreach (string side in new[] { "A", "B" })
            {
                MeshFilter inner = Array.Find(meshes, m => m.name == $"Head_{side}_Inner");
                MeshFilter outer = Array.Find(meshes, m => m.name == $"Head_{side}_Outer");
                MeshFilter opposite = Array.Find(meshes, m => m.name == $"Head_{(side == "A" ? "B" : "A")}_Inner");
                Vector3 centre = inner.transform.TransformPoint(inner.sharedMesh.bounds.center);
                Vector3 outward = (centre - opposite.transform.TransformPoint(opposite.sharedMesh.bounds.center)).normalized;
                Vector3 tangent = inner.transform.TransformDirection(Vector3.forward);
                Vector3 up = inner.transform.TransformDirection(Vector3.up);
                float innerRadius = inner.sharedMesh.bounds.extents.y * inner.transform.lossyScale.y;
                float outerRadius = outer.sharedMesh.bounds.extents.y * outer.transform.lossyScale.y;
                string prefix = instrument.ToLowerInvariant() + $"_head_{side.ToLowerInvariant()}_";

                CheckStroke(Vector3.zero, "inner");
                CheckStroke(tangent * ((innerRadius + outerRadius) * .5f), "outer");
                // Outside the inner disk but inside its old bounding rectangle.
                CheckStroke((tangent + up) * (innerRadius * .8f), "outer");
                // Inside the old outer rectangle, outside the visible leather circle.
                CheckStroke((tangent + up) * (outerRadius * .9f), null);
                CheckStroke(Vector3.zero, null, withdrawal: true);
                // A gentle 1.2 m/s stroke sounds; a 0.8 m/s drift through the leather does not.
                CheckStroke(Vector3.zero, "inner", speed: 1.2f);
                CheckStroke(Vector3.zero, null, speed: .8f);

                void CheckStroke(Vector3 offset, string expected, bool withdrawal = false, float speed = 4f)
                {
                    long version = GameEventBus.ContextVersion + 1;
                    GameEventBus.BeginContext(version);
                    GameEventBus.ProposePerformanceContext(new PlayContextSnapshot(version, Guid.NewGuid(),
                        (InstrumentType)Enum.Parse(typeof(InstrumentType), instrument), model.transform,
                        centre, new Vector4(800, 800, 640, 360), new float[5]));
                    GameEventBus.ActivateContext(version);
                    Assert.That(model.transform.Find($"Head_{side}_Outer Strike Surface"), Is.Not.Null);
                    Bounds bounds = inner.sharedMesh.bounds;
                    float sign = Vector3.Dot(inner.transform.TransformDirection(Vector3.right), outward) > 0 ? 1f : -1f;
                    Vector3 local = bounds.center;
                    local.x = sign > 0 ? bounds.max.x : bounds.min.x;
                    Vector3 point = inner.transform.TransformPoint(local) + offset;
                    int before = hits.Count;
                    // Two samples 20 ms apart, each half the stroke from the leather.
                    float halfStroke = speed * .01f * (withdrawal ? -1f : 1f);
                    Publish(point + outward * halfStroke, 100);
                    Publish(point - outward * halfStroke, 120);
                    Assert.That(hits.Count - before, Is.EqualTo(expected == null ? 0 : 1), $"{instrument}/{side}/{offset}/{withdrawal}");
                    if (expected != null) Assert.That(hits[hits.Count - 1].InstrumentId, Is.EqualTo(prefix + expected));

                    void Publish(Vector3 position, double time)
                    {
                        GameEventBus.OnMalletsTracked?.Invoke(
                            new MalletState { ContextVersion = version, MalletId = 0, Position = position, Confidence = 1, TimestampMs = time },
                            new MalletState { ContextVersion = version, MalletId = 1, Confidence = 0, TimestampMs = time });
                    }
                }
            }
        }
        finally
        {
            GameEventBus.OnValidHit -= hits.Add;
            Object.DestroyImmediate(host);
            Object.DestroyImmediate(root);
            typeof(GameEventBus).GetMethod("ResetCameraInput",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
        }
    }

    [Test]
    public void MissingOuterMeshRejectsContextWithoutLeavingPartialSurfaces()
    {
        var model = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/Presentation/Prefabs/Buk.prefab"));
        try
        {
            Array.Find(model.GetComponentsInChildren<MeshFilter>(), m => m.name == "Head_B_Outer").gameObject.SetActive(false);
            Assert.That(DrumStrikeSurfaces.TryCreateWithOuterRegions(model.transform,
                new DrumHeadDefinition("Head_A_Inner", "a_inner"),
                new DrumHeadDefinition("Head_B_Inner", "b_inner"),
                new DrumHeadDefinition("Head_A_Outer", "a_outer"),
                new DrumHeadDefinition("Head_B_Outer", "b_outer"), out var surfaces), Is.False);
            Assert.That(surfaces, Is.Null);
            Assert.That(Array.Exists(model.GetComponentsInChildren<Transform>(),
                t => t.name.EndsWith(" Strike Surface")), Is.False);
        }
        finally { Object.DestroyImmediate(model); }
    }
}
