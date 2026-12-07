#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public sealed class MainSceneIntegrationTests
{
    private const string MainScenePath = "Assets/Shared/Scenes/Main.unity";
    private Texture2D frameTexture;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (frameTexture != null)
        {
            UnityEngine.Object.Destroy(frameTexture);
            frameTexture = null;
        }

        GameEventBus.PublishSessionRunningChanged(false);
        GameEventBus.PublishInstrumentSelected(InstrumentType.Janggu);
        yield return null;
    }

    [UnityTest]
    public IEnumerator MainScene_EndToEndPipeline_StreamsFramesDetectsHitsPlaysAudioAndVibrates()
    {
        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
            MainScenePath, new LoadSceneParameters(LoadSceneMode.Single));
        yield return null;
        yield return null;

        GameObject janggu = GameObject.Find("Janggu");
        Assert.That(janggu, Is.Not.Null, "Main.unity must contain an active Janggu instance.");
        Transform headAInner = FindChildByName(janggu.transform, "Head_A_Inner");
        Assert.That(headAInner, Is.Not.Null, "Janggu must contain Head_A_Inner.");

        var hitDetector = UnityEngine.Object.FindAnyObjectByType<InstrumentHitDetector>();
        var audioController = UnityEngine.Object.FindAnyObjectByType<InstrumentAudioController>();
        Assert.That(hitDetector, Is.Not.Null);
        Assert.That(audioController, Is.Not.Null);
        Assert.That(hitDetector.gameObject.name, Is.EqualTo("DrumPerformance"));
        Assert.That(audioController.gameObject, Is.SameAs(hitDetector.gameObject));
        Assert.That(hitDetector.GetComponent<LiveDrumPerformance>().enabled, Is.False,
            "Main must retain only its 2D detector to avoid duplicate hit events.");
        Assert.That(hitDetector.ActivePadCount, Is.EqualTo(4));
        Assert.That(hitDetector.IsUsing2DImpulseTrigger, Is.True);

        frameTexture = new Texture2D(64, 36, TextureFormat.RGBA32, false);
        Guid sessionId = Guid.NewGuid();
        double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        GameEventBus.PublishCameraInputState(new CameraInputStateData
        {
            CameraId = "primary",
            SessionId = sessionId,
            DeviceName = "IntegrationTestCamera",
            State = CameraInputState.Waiting,
            ChangedAtMs = nowMs
        });
        GameEventBus.PublishCameraInputState(new CameraInputStateData
        {
            CameraId = "primary",
            SessionId = sessionId,
            DeviceName = "IntegrationTestCamera",
            State = CameraInputState.Streaming,
            ChangedAtMs = nowMs + 1.0
        });
        GameEventBus.PublishCameraFrame(new CameraFrameData
        {
            CameraId = "primary",
            SessionId = sessionId,
            Texture = frameTexture,
            ReceivedAtMs = nowMs + 2.0,
            FrameSequence = 1
        });
        yield return null;

        Vector3 restLocalPosition = headAInner.localPosition;
        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        try
        {
            PublishStrikeAcrossHeadAInner(headAInner, malletId: 1, baseTimestampMs: nowMs + 10.0);
        }
        finally
        {
            GameEventBus.OnValidHit -= hits.Add;
        }

        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].InstrumentId, Is.EqualTo("janggu_head_a_inner"));
        Assert.That(hits[0].MalletId, Is.EqualTo(1));
        Assert.That(audioController.IsAnyVoicePlaying, Is.True, "Valid hit must start audio playback.");
        Assert.That(UnityEngine.Object.FindAnyObjectByType<InstrumentOutputLimiter>(), Is.Not.Null,
            "Active AudioListener must have InstrumentOutputLimiter attached.");
        Assert.That(Vector3.Distance(headAInner.localPosition, restLocalPosition), Is.GreaterThan(0.0005f),
            "HitRegionVibration must displace the struck region.");
    }

    [UnityTest]
    public IEnumerator MainScene_SwitchingInstrumentToBuk_RebuildsPadsAndPlaysBukAudio()
    {
        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
            MainScenePath, new LoadSceneParameters(LoadSceneMode.Single));
        yield return null;
        yield return null;

        var hitDetector = UnityEngine.Object.FindAnyObjectByType<InstrumentHitDetector>();
        var audioController = UnityEngine.Object.FindAnyObjectByType<InstrumentAudioController>();
        Transform instrumentsRoot = GameObject.Find("Instruments").transform;
        GameObject janggu = instrumentsRoot.Find("Janggu").gameObject;
        GameObject buk = instrumentsRoot.Find("Buk").gameObject;

        GameEventBus.PublishInstrumentSelected(InstrumentType.Buk);
        yield return null;

        Assert.That(buk.activeInHierarchy, Is.True, "Buk must become active when selected.");
        Assert.That(janggu.activeInHierarchy, Is.False, "Janggu must become inactive when Buk is selected.");
        Assert.That(hitDetector.ActivePadCount, Is.EqualTo(4));
        Assert.That(hitDetector.IsUsing2DImpulseTrigger, Is.True);

        Transform bukHeadAInner = FindChildByName(buk.transform, "Head_A_Inner");
        Assert.That(bukHeadAInner, Is.Not.Null);

        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        try
        {
            PublishStrikeAcrossHeadAInner(bukHeadAInner, malletId: 0, baseTimestampMs: nowMs + 10.0);
        }
        finally
        {
            GameEventBus.OnValidHit -= hits.Add;
        }

        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].InstrumentId, Is.EqualTo("buk_head_a_inner"));
        Assert.That(hits[0].MalletId, Is.EqualTo(0));
        var profiles = new UnityEditor.SerializedObject(audioController);
        var bukProfile = (BukSoundProfile)profiles.FindProperty("bukProfile").objectReferenceValue;
        Assert.That(bukProfile, Is.Not.Null, "Main must bind a dedicated Buk profile.");
        Assert.That(bukProfile, Is.SameAs(UnityEditor.AssetDatabase.LoadAssetAtPath<BukSoundProfile>(
            "Assets/Performance/Audio/BukSoundProfile.asset")));
        int sample = InstrumentSoundBinding.GetStrengthIndex(hits[0].HitForce);
        Assert.That(bukProfile.GetSample(sample), Is.Not.Null, "The detected strength must have a Buk sample.");
        float expectedPitch = bukProfile.GetPlaybackPitch(sample);
        var voices = audioController.GetComponentsInChildren<AudioSource>().Where(source => source.isPlaying).ToArray();
        Assert.That(voices, Has.Length.EqualTo(1), "One Buk voice must play for a single Buk hit.");
        Assert.That(voices[0].pitch, Is.EqualTo(expectedPitch).Within(.001f));
    }

    [UnityTest]
    public IEnumerator MainScene_SimultaneousTwoMalletStrike_PlaysBothVoicesAndVibratesBothFaces()
    {
        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
            MainScenePath, new LoadSceneParameters(LoadSceneMode.Single));
        yield return null;
        yield return null;

        GameObject janggu = GameObject.Find("Janggu");
        Transform headA = FindChildByName(janggu.transform, "Head_A_Inner");
        Transform headB = FindChildByName(janggu.transform, "Head_B_Inner");
        Assert.That(headA, Is.Not.Null);
        Assert.That(headB, Is.Not.Null);

        Vector3 restA = headA.localPosition;
        Vector3 restB = headB.localPosition;
        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        try
        {
            PublishSimultaneousDualStrike(headA, headB, nowMs + 10.0);
        }
        finally
        {
            GameEventBus.OnValidHit -= hits.Add;
        }

        Assert.That(hits, Has.Count.EqualTo(2));
        Assert.That(hits.Exists(h => h.InstrumentId == "janggu_head_a_inner" && h.MalletId == 1), Is.True);
        Assert.That(hits.Exists(h => h.InstrumentId == "janggu_head_b_inner" && h.MalletId == 0), Is.True);

        int playingSources = 0;
        foreach (AudioSource src in UnityEngine.Object.FindObjectsByType<AudioSource>())
        {
            if (src.isPlaying)
            {
                playingSources++;
            }
        }

        Assert.That(playingSources, Is.GreaterThanOrEqualTo(2), "Simultaneous strikes must play independently.");
        Assert.That(Vector3.Distance(headA.localPosition, restA), Is.GreaterThan(0.0005f));
        Assert.That(Vector3.Distance(headB.localPosition, restB), Is.GreaterThan(0.0005f));
    }

    [UnityTest]
    public IEnumerator MainScene_MovingInstrumentPose_HitsNewLocationAndIgnoresOldLocation()
    {
        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
            MainScenePath, new LoadSceneParameters(LoadSceneMode.Single));
        yield return null;
        yield return null;

        GameObject janggu = GameObject.Find("Janggu");
        Transform headA = FindChildByName(janggu.transform, "Head_A_Inner");
        Bounds bounds = headA.GetComponent<MeshFilter>().sharedMesh.bounds;
        Vector3 oldSurfacePoint = headA.TransformPoint(new Vector3(bounds.max.x, bounds.center.y, bounds.center.z));
        Vector3 oldOutward = headA.TransformDirection(Vector3.right).normalized;

        janggu.transform.position += new Vector3(0.45f, 0f, 0f);
        yield return null;

        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        try
        {
            // Striking old position must miss completely.
            PublishWorldStrike(oldSurfacePoint, oldOutward, malletId: 0, baseTimestampMs: nowMs + 10.0);
            Assert.That(hits, Is.Empty, "Old world position must not register hits after moving instrument.");

            // Striking new position must register 1 hit (exceed 150ms tracking gap for a fresh stroke).
            PublishStrikeAcrossHeadAInner(headA, malletId: 0, baseTimestampMs: nowMs + 250.0);
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].InstrumentId, Is.EqualTo("janggu_head_a_inner"));
        }
        finally
        {
            GameEventBus.OnValidHit -= hits.Add;
        }
    }

    [UnityTest]
    public IEnumerator MainScene_3DFallbackLeatherRegionsRespectGeometryAndVibrateInwardForBothInstruments()
    {
        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
            MainScenePath, new LoadSceneParameters(LoadSceneMode.Single));
        yield return null;
        var detector = UnityEngine.Object.FindAnyObjectByType<InstrumentHitDetector>();
        detector.enabled = false;
        var configuration = new UnityEditor.SerializedObject(detector);
        configuration.FindProperty("use2DImpulseTrigger").boolValue = false;
        configuration.ApplyModifiedPropertiesWithoutUndo();
        detector.enabled = true;
        Assert.That(detector.IsUsing2DImpulseTrigger, Is.False);
        Transform instruments = GameObject.Find("Instruments").transform;
        var hits = new List<HitEvent>();
        GameEventBus.OnValidHit += hits.Add;
        try
        {
            foreach (InstrumentType instrument in new[] { InstrumentType.Janggu, InstrumentType.Buk })
            {
                GameEventBus.PublishInstrumentSelected(instrument);
                Transform model = instruments.Find(instrument.ToString());
                foreach (string side in new[] { "A", "B" })
                {
                    Transform inner = FindChildByName(model, $"Head_{side}_Inner");
                    Transform outer = FindChildByName(model, $"Head_{side}_Outer");
                    float innerRadius = inner.GetComponent<MeshFilter>().sharedMesh.bounds.extents.y * inner.lossyScale.y;
                    float outerRadius = outer.GetComponent<MeshFilter>().sharedMesh.bounds.extents.y * outer.lossyScale.y;
                    Vector3 tangent = inner.TransformDirection(Vector3.forward);
                    Vector3 up = inner.TransformDirection(Vector3.up);
                    string prefix = instrument.ToString().ToLowerInvariant() + $"_head_{side.ToLowerInvariant()}_";
                    CheckStroke(Vector3.zero, "inner");
                    CheckStroke(tangent * ((innerRadius + outerRadius) * .5f), "outer");
                    CheckStroke((tangent + up) * (innerRadius * .8f), "outer");
                    CheckStroke((tangent + up) * (outerRadius * .9f), null);
                    CheckStroke(Vector3.zero, null, true);

                    void CheckStroke(Vector3 offset, string region, bool withdrawal = false)
                    {
                        var vibration = model.GetComponentInChildren<HitRegionVibration>();
                        vibration.enabled = false;
                        vibration.enabled = true;
                        detector.RebuildPads(instrument);
                        Assert.That(detector.ActivePadCount, Is.EqualTo(4));
                        GetHeadSurface(inner, out Vector3 point, out Vector3 outward);
                        Transform target = region == "outer" ? outer : inner;
                        Vector3 beforePosition = target.position;
                        int before = hits.Count;
                        PublishSurfaceCrossing(point + offset, withdrawal ? -outward : outward, 0, 100);
                        Assert.That(hits.Count - before, Is.EqualTo(region == null ? 0 : 1), $"{prefix}/{offset}/{withdrawal}");
                        if (region != null)
                        {
                            Assert.That(hits[hits.Count - 1].InstrumentId, Is.EqualTo(prefix + region));
                            Assert.That(Vector3.Dot(target.position - beforePosition, outward), Is.LessThan(-.0001f),
                                "The leather must initially vibrate into the drum.");
                        }
                    }
                }
            }
        }
        finally { GameEventBus.OnValidHit -= hits.Add; }
        detector.enabled = false;
        Assert.That(detector.ActivePadCount, Is.Zero);
        yield return null;
        Assert.That(instruments.GetComponentsInChildren<Transform>(true).Any(t => t.name.EndsWith(" Strike Surface")), Is.False);
    }

    private static void PublishSimultaneousDualStrike(Transform headA, Transform headB, double baseTimestampMs)
    {
        GetHeadSurface(headA, out Vector3 surfaceA, out Vector3 outwardA);
        GetHeadSurface(headB, out Vector3 surfaceB, out Vector3 outwardB);

        long version = GameEventBus.ContextVersion;
        GameEventBus.OnMalletsTracked?.Invoke(
            new MalletState { MalletId = 0, Position = surfaceB + outwardB * 0.25f, Confidence = 1f, TimestampMs = baseTimestampMs, ContextVersion = version },
            new MalletState { MalletId = 1, Position = surfaceA + outwardA * 0.25f, Confidence = 1f, TimestampMs = baseTimestampMs, ContextVersion = version });
        GameEventBus.OnMalletsTracked?.Invoke(
            new MalletState { MalletId = 0, Position = surfaceB - outwardB * 0.08f, Confidence = 1f, TimestampMs = baseTimestampMs + 20.0, ContextVersion = version },
            new MalletState { MalletId = 1, Position = surfaceA - outwardA * 0.08f, Confidence = 1f, TimestampMs = baseTimestampMs + 20.0, ContextVersion = version });
        GameEventBus.OnMalletsTracked?.Invoke(
            new MalletState { MalletId = 0, Position = surfaceB + outwardB * 0.02f, Confidence = 1f, TimestampMs = baseTimestampMs + 40.0, ContextVersion = version },
            new MalletState { MalletId = 1, Position = surfaceA + outwardA * 0.02f, Confidence = 1f, TimestampMs = baseTimestampMs + 40.0, ContextVersion = version });
    }

    private static void PublishWorldStrike(Vector3 surfacePoint, Vector3 outward, int malletId, double baseTimestampMs)
    {
        var first = new MalletState
        {
            MalletId = malletId,
            Position = surfacePoint + outward * 0.25f,
            Confidence = 1f,
            TimestampMs = baseTimestampMs,
            ContextVersion = GameEventBus.ContextVersion
        };
        var second = new MalletState
        {
            MalletId = malletId,
            Position = surfacePoint - outward * 0.08f,
            Confidence = 1f,
            TimestampMs = baseTimestampMs + 20.0,
            ContextVersion = GameEventBus.ContextVersion
        };
        var third = new MalletState
        {
            MalletId = malletId,
            Position = surfacePoint + outward * 0.02f,
            Confidence = 1f,
            TimestampMs = baseTimestampMs + 40.0,
            ContextVersion = GameEventBus.ContextVersion
        };
        var missingFirst = new MalletState { MalletId = 1 - malletId, TimestampMs = baseTimestampMs, ContextVersion = GameEventBus.ContextVersion };
        var missingSecond = new MalletState { MalletId = 1 - malletId, TimestampMs = baseTimestampMs + 20.0, ContextVersion = GameEventBus.ContextVersion };
        var missingThird = new MalletState { MalletId = 1 - malletId, TimestampMs = baseTimestampMs + 40.0, ContextVersion = GameEventBus.ContextVersion };
        if (malletId == 0)
        {
            GameEventBus.OnMalletsTracked?.Invoke(first, missingFirst);
            GameEventBus.OnMalletsTracked?.Invoke(second, missingSecond);
            GameEventBus.OnMalletsTracked?.Invoke(third, missingThird);
        }
        else
        {
            GameEventBus.OnMalletsTracked?.Invoke(missingFirst, first);
            GameEventBus.OnMalletsTracked?.Invoke(missingSecond, second);
            GameEventBus.OnMalletsTracked?.Invoke(missingThird, third);
        }
    }

    private static void PublishStrikeAcrossHeadAInner(Transform headAInner, int malletId, double baseTimestampMs)
    {
        GetHeadSurface(headAInner, out Vector3 surfacePoint, out Vector3 outward);
        PublishWorldStrike(surfacePoint, outward, malletId, baseTimestampMs);
    }

    private static void PublishSurfaceCrossing(Vector3 surfacePoint, Vector3 outward, int malletId, double baseTimestampMs)
    {
        var first = new MalletState
        {
            MalletId = malletId,
            Position = surfacePoint + outward * 0.25f,
            Confidence = 1f,
            TimestampMs = baseTimestampMs,
            ContextVersion = GameEventBus.ContextVersion
        };
        var second = new MalletState
        {
            MalletId = malletId,
            Position = surfacePoint - outward * 0.08f,
            Confidence = 1f,
            TimestampMs = baseTimestampMs + 20.0,
            ContextVersion = GameEventBus.ContextVersion
        };
        var missingFirst = new MalletState { MalletId = 1 - malletId, TimestampMs = baseTimestampMs, ContextVersion = GameEventBus.ContextVersion };
        var missingSecond = new MalletState { MalletId = 1 - malletId, TimestampMs = baseTimestampMs + 20.0, ContextVersion = GameEventBus.ContextVersion };
        if (malletId == 0)
        {
            GameEventBus.OnMalletsTracked?.Invoke(first, missingFirst);
            GameEventBus.OnMalletsTracked?.Invoke(second, missingSecond);
        }
        else
        {
            GameEventBus.OnMalletsTracked?.Invoke(missingFirst, first);
            GameEventBus.OnMalletsTracked?.Invoke(missingSecond, second);
        }
    }

    private static void GetHeadSurface(Transform head, out Vector3 point, out Vector3 outward)
    {
        string oppositeName = head.name.StartsWith("Head_A_") ? "Head_B_Inner" : "Head_A_Inner";
        Transform ancestor = head.parent;
        Transform opposite = null;
        while (ancestor != null && opposite == null)
        {
            opposite = FindChildByName(ancestor, oppositeName);
            ancestor = ancestor.parent;
        }
        Assert.That(opposite, Is.Not.Null);
        Bounds bounds = head.GetComponent<MeshFilter>().sharedMesh.bounds;
        Vector3 centre = head.TransformPoint(bounds.center);
        Vector3 oppositeCentre = opposite.TransformPoint(opposite.GetComponent<MeshFilter>().sharedMesh.bounds.center);
        outward = (centre - oppositeCentre).normalized;
        Vector3 local = bounds.center;
        local.x = Vector3.Dot(head.TransformDirection(Vector3.right), outward) > 0 ? bounds.max.x : bounds.min.x;
        point = head.TransformPoint(local);
    }

    private static Transform FindChildByName(Transform root, string targetName)
    {
        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == targetName)
            {
                return child;
            }
        }

        return null;
    }
}
#endif
