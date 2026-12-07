using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public sealed class HitDetectionCoreTests
{
    private readonly List<HitEvent> hits = new List<HitEvent>();
    private HitDetectionCore core;
    private GameObject surface;

    [SetUp]
    public void SetUp()
    {
        hits.Clear();
        core = new HitDetectionCore
        {
            // These tests exercise the strict policy independently of the live defaults.
            RearmDistance = .3f,
            MinVelocityToTrigger = 1.5f,
            MaxVelocityToMap = 15f,
            MaxTrackingGapMs = 100,
            MinHitIntervalMs = 0,
            MaxRecoverySpeed = 10f,
            PeakVelocityWindowMs = 0,
            TrackingRecoveryWindowMs = 0,
            MaxRecoveryDistance = .5f,
            UseSwingSpeedMagnitude = false
        };
        surface = new GameObject("Strike Surface");
        core.RegisterPad(new InstrumentPad
        {
            PadId = "test_pad",
            HitSurface = surface.transform,
            HitBox2D = new Rect(-0.1f, -0.1f, 0.2f, 0.2f)
        });
        GameEventBus.OnValidHit += hits.Add;
    }

    [TearDown]
    public void TearDown()
    {
        GameEventBus.OnValidHit -= hits.Add;
        core.Dispose();
        Object.DestroyImmediate(surface);
    }

    [Test]
    public void SceneSettings_RoundTripKeepsOverridesIndependent()
    {
        var settings = new HitDetectionSettings();
        JsonUtility.FromJsonOverwrite("{\"rearmDistance\":0.12,\"limitTrackingRecoveryWindow\":true,\"trackingRecoveryWindowMs\":250}", settings);
        var restored = JsonUtility.FromJson<HitDetectionSettings>(JsonUtility.ToJson(settings));
        using (var configured = new HitDetectionCore())
        using (var defaults = new HitDetectionCore())
        {
            float initialRearmDistance = defaults.RearmDistance;
            restored.ApplyTo(configured);
            new HitDetectionSettings().ApplyTo(defaults);
            Assert.That(configured.RearmDistance, Is.EqualTo(.12f));
            Assert.That(configured.TrackingRecoveryWindowMs, Is.EqualTo(250));
            Assert.That(defaults.RearmDistance, Is.EqualTo(initialRearmDistance));
        }
    }

    [TestCase(true, 0)]
    [TestCase(false, 1)]
    public void RecoverySpeedLimit_CanBeDisabledAndRestored(bool limited, int expectedHits)
    {
        var settings = new HitDetectionSettings();
        JsonUtility.FromJsonOverwrite("{\"maxRecoverySpeed\":2,\"limitRecoverySpeed\":" + limited.ToString().ToLowerInvariant() + "}", settings);
        var restored = JsonUtility.FromJson<HitDetectionSettings>(JsonUtility.ToJson(settings));
        restored.ApplyTo(core);
        Sample(.2f, 0);
        Sample(0, 5, confidence: 0);
        Sample(-.05f, 50);
        Assert.That(hits, Has.Count.EqualTo(expectedHits));

        JsonUtility.FromJsonOverwrite("{\"limitRecoverySpeed\":true}", restored);
        restored.ApplyTo(core);
        Assert.That(core.MaxRecoverySpeed, Is.EqualTo(2f), "Disabling the limit must preserve the configured speed.");
    }

    [Test]
    public void SceneSettings_MissingSpeedToggleKeepsExistingLimit()
    {
        var settings = JsonUtility.FromJson<HitDetectionSettings>("{\"maxRecoverySpeed\":3}");
        settings.ApplyTo(core);
        Assert.That(core.MaxRecoverySpeed, Is.EqualTo(3f));
    }

    [TestCase(3.99f, 2)]
    [TestCase(4f, 1)]
    [TestCase(5.99f, 1)]
    [TestCase(6f, 0)]
    [TestCase(8f, 0)]
    public void SoundSpeedThresholds_SelectExpectedSample(float speed, int expectedSample)
    {
        core.MediumSoundSpeed = 4f;
        core.StrongSoundSpeed = 6f;
        Sample(.2f, 0);
        Sample(-.05f, .25 / speed * 1000);
        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(InstrumentSoundBinding.GetStrengthIndex(hits[0].HitForce), Is.EqualTo(expectedSample));
    }

    [TestCase(1f, 1)]
    [TestCase(3f, 1)]
    [TestCase(5f, 0)]
    public void MinimumTriggerSpeed_OnlyChangesHitAcceptance(float minimumSpeed, int expectedHits)
    {
        core.MediumSoundSpeed = 4f;
        core.StrongSoundSpeed = 6f;
        core.MinVelocityToTrigger = minimumSpeed;
        Sample(.2f, 0);
        Sample(-.05f, 62.5);
        Assert.That(hits, Has.Count.EqualTo(expectedHits));
        if (expectedHits != 0)
            Assert.That(InstrumentSoundBinding.GetStrengthIndex(hits[0].HitForce), Is.EqualTo(1));
    }

    [Test]
    public void LegacySceneSettings_ConvertSoundBoundariesAndKeepThemIndependentAfterSave()
    {
        var settings = JsonUtility.FromJson<HitDetectionSettings>(
            "{\"minVelocityToTrigger\":2,\"maxVelocityToMap\":12}");
        settings.ApplyTo(core);
        Assert.That(core.MediumSoundSpeed, Is.EqualTo(3.8f).Within(.0001f));
        Assert.That(core.StrongSoundSpeed, Is.EqualTo(5f).Within(.0001f));

        var restored = JsonUtility.FromJson<HitDetectionSettings>(JsonUtility.ToJson(settings));
        JsonUtility.FromJsonOverwrite("{\"minVelocityToTrigger\":1}", restored);
        restored.ApplyTo(core);
        Assert.That(core.MinVelocityToTrigger, Is.EqualTo(1f));
        Assert.That(core.MediumSoundSpeed, Is.EqualTo(3.8f).Within(.0001f));
        Assert.That(core.StrongSoundSpeed, Is.EqualTo(5f).Within(.0001f));
    }

    [Test]
    public void CrossingRotatedSurface_ReportsWorldContactAndNormalizedStrength()
    {
        surface.transform.SetPositionAndRotation(new Vector3(2f, 1f, 3f), Quaternion.Euler(0f, 90f, 0f));
        Sample(0.15f, 0);
        Sample(-0.15f, 50);

        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].InstrumentId, Is.EqualTo("test_pad"));
        Assert.That(hits[0].MalletId, Is.EqualTo(0));
        Assert.That(Vector3.Distance(hits[0].HitPosition, surface.transform.position), Is.LessThan(0.0001f));
        Assert.That(hits[0].HitForce, Is.EqualTo(1f / 3f).Within(0.0001f));
    }

    [TestCase(-0.15f, 0.15f, 0f, 33)]
    [TestCase(0.15f, 0.05f, 0f, 33)]
    [TestCase(0.15f, -0.15f, 0.2f, 33)]
    [TestCase(0.03f, -0.03f, 0f, 100)]
    public void InvalidCrossing_DoesNotHit(float previousZ, float currentZ, float x, double elapsedMs)
    {
        Sample(previousZ, 0, x: x);
        Sample(currentZ, elapsedMs, x: x);

        Assert.That(hits, Is.Empty);
    }

    [Test]
    public void LockPreventsAnotherHitUntilMalletRetreats_AndDoesNotBlockOtherMallet()
    {
        Sample(0.4f, 0);
        Sample(-0.05f, 33);
        Sample(0.1f, 66);
        Sample(-0.05f, 99);
        Assert.That(hits, Has.Count.EqualTo(1));

        Sample(0.4f, 0, malletId: 1);
        Sample(-0.05f, 33, malletId: 1);
        Assert.That(hits, Has.Count.EqualTo(2));
        Assert.That(hits[1].MalletId, Is.EqualTo(1));

        Sample(0.4f, 132);
        Sample(-0.05f, 165);
        Assert.That(hits, Has.Count.EqualTo(3));
        Assert.That(hits[2].MalletId, Is.EqualTo(0));
    }

    [Test]
    public void LongGap_SkipsCrossingAndAllowsLaterValidHit()
    {
        Sample(0.4f, 0);
        Sample(-0.05f, 101);
        Assert.That(hits, Is.Empty);

        Sample(0.4f, 134);
        Sample(-0.05f, 167);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void TrackingLoss_DoesNotJoinSamplesAcrossTheGap()
    {
        Sample(0.4f, 0);
        Sample(0f, 33, confidence: 0f);
        Sample(-0.05f, 66);
        Assert.That(hits, Is.Empty);

        Sample(0.4f, 99);
        Sample(-0.05f, 132);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void TrackingLossWithNaNPosition_BreaksHistoryAndPreventsFalseHitAcrossGap()
    {
        Sample(0.4f, 0);
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = new Vector3(float.NaN, float.NaN, float.NaN),
            Velocity = new Vector3(float.NaN, float.NaN, float.NaN),
            Confidence = 0f,
            TimestampMs = 33
        });
        Sample(-0.05f, 66);
        Assert.That(hits, Is.Empty, "Confidence=0 with NaN position must sever movement history.");

        // Stale older Confidence=0 with NaN position must not erase newer valid sample.
        Sample(0.4f, 100);
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = new Vector3(float.NaN, 0f, 0f),
            Confidence = 0f,
            TimestampMs = 90
        });
        Sample(-0.05f, 133);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(0, true)]
    [TestCase(1, true)]
    public void ShortLoss_RecoversOneCrossingForEitherMallet(int malletId, bool lostEvent)
    {
        core.TrackingRecoveryWindowMs = 200;
        core.Subscribe();
        Sample(0.2f, 0, malletId: malletId);
        if (lostEvent)
            GameEventBus.PublishTrackingLost(malletId, 40);
        else
            Sample(float.NaN, 40, malletId: malletId, confidence: 0);
        Sample(-0.05f, 100, malletId: malletId);
        Sample(-0.06f, 120, malletId: malletId);
        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].MalletId, Is.EqualTo(malletId));
        Assert.That(hits[0].HitPosition.z, Is.EqualTo(0).Within(0.0001f));
    }

    [Test]
    public void ShortMissingFrames_RecoversWithoutExplicitLostEvent()
    {
        core.TrackingRecoveryWindowMs = 200;
        Sample(0.2f, 0);
        Sample(-0.05f, 150);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [TestCase(200, 1)]
    [TestCase(201, 0)]
    public void RecoveryWindow_IsMeasuredFromLastValidSample(double resumedAt, int expectedHits)
    {
        core.TrackingRecoveryWindowMs = 200;
        Sample(0.4f, 0);
        Sample(0, 50, confidence: 0);
        Sample(0, 150, confidence: 0);
        Sample(0, 190, confidence: 0);
        Sample(-0.05f, resumedAt);
        Assert.That(hits, Has.Count.EqualTo(expectedHits));
    }

    [TestCase(0.6f, -0.1f, 100, 0f)]
    [TestCase(0.2f, -0.05f, 10, 0f)]
    [TestCase(0.02f, -0.02f, 100, 0f)]
    [TestCase(-0.2f, 0.05f, 100, 0f)]
    [TestCase(0.2f, -0.05f, 100, 0.2f)]
    [TestCase(0.2f, 0.02f, 100, 0f)]
    public void Recovery_RejectsInvalidMovement(float startZ, float endZ, double resumedAt, float x)
    {
        core.TrackingRecoveryWindowMs = 200;
        Sample(startZ, 0, x: x);
        Sample(0, 5, confidence: 0);
        Sample(endZ, resumedAt, x: x);
        Assert.That(hits, Is.Empty);
        Sample(0.4f, resumedAt + 50);
        Sample(-0.05f, resumedAt + 100);
        Assert.That(hits, Has.Count.EqualTo(1), "Rejected recovery must allow subsequent valid strikes.");
    }

    [Test]
    public void Recovery_LostEventDoesNotUnlockAlreadyHitMallet()
    {
        core.TrackingRecoveryWindowMs = 200;
        core.Subscribe();
        Sample(0.2f, 0);
        Sample(-0.05f, 50);
        GameEventBus.PublishTrackingLost(0, 60);
        Sample(0.1f, 80);
        Sample(-0.05f, 100);
        Assert.That(hits, Has.Count.EqualTo(1));
        Sample(0.4f, 120);
        Sample(-0.05f, 150);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void Recovery_ResetDoesNotBridgePreviousRun()
    {
        core.TrackingRecoveryWindowMs = 200;
        Sample(0.2f, 0);
        Sample(0, 40, confidence: 0);
        core.ResetTrackingState();
        Sample(-0.05f, 100);
        Assert.That(hits, Is.Empty);
    }

    [Test]
    public void Recovery_StaleLossDoesNotEraseRecoveredSample()
    {
        core.TrackingRecoveryWindowMs = 200;
        core.Subscribe();
        Sample(0.2f, 0);
        Sample(0, 40, confidence: 0);
        Sample(0.1f, 60);
        GameEventBus.PublishTrackingLost(0, 40);
        Sample(-0.05f, 100);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void NoCooldown_AllowsDistinctStrikesLessThan50MillisecondsApart()
    {
        core.RearmDistance = .03f;
        Sample(.04f, 0);
        Sample(-.01f, 10);
        Sample(.04f, 20);
        Sample(-.01f, 30);
        Assert.That(core.MinHitIntervalMs, Is.Zero);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void UnlimitedRecovery_AllowsCrossingBeyondOldTimeAndDistanceLimits()
    {
        core.TrackingRecoveryWindowMs = double.PositiveInfinity;
        core.MaxRecoveryDistance = float.PositiveInfinity;
        Sample(.6f, 0);
        Sample(0, 100, confidence: 0);
        Sample(-.1f, 300);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void SwingMagnitude_AllowsObliqueCrossingButNotOutwardCrossing()
    {
        core.UseSwingSpeedMagnitude = true;
        Sample(.01f, 0, x: -.05f);
        Sample(-.01f, 50, x: .05f);
        Assert.That(hits, Has.Count.EqualTo(1));
        core.ResetTrackingState();
        Sample(-.01f, 100, x: -.05f);
        Sample(.01f, 150, x: .05f);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void FiveMillimeterLift_RearmsForRepeatedShortStrokes()
    {
        core.RearmDistance = .005f;
        Sample(.04f, 0);
        Sample(-.01f, 10);
        Sample(.006f, 20);
        Sample(-.01f, 30);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void SideSwitch_OneMalletHitsOppositeHeadWithoutRetreatingFromStruckHead()
    {
        // Head A faces +Z at the origin, head B faces -Z at z = -0.5 (a two-headed drum).
        var headB = new GameObject("Head B Strike Surface");
        try
        {
            headB.transform.SetPositionAndRotation(new Vector3(0f, 0f, -0.5f), Quaternion.Euler(0f, 180f, 0f));
            core.RegisterPad(new InstrumentPad
            {
                PadId = "head_b",
                HitSurface = headB.transform,
                HitBox2D = new Rect(-0.1f, -0.1f, 0.2f, 0.2f)
            });
            core.RearmDistance = .005f;
            core.UseSwingSpeedMagnitude = true;

            SampleWorld(new Vector3(0f, 0f, 0.1f), 0);
            SampleWorld(new Vector3(0f, 0f, -0.05f), 20);
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].InstrumentId, Is.EqualTo("test_pad"));

            // The tip passes through head A and carries on to head B's side, never retreating in front of A.
            SampleWorld(new Vector3(0f, 0f, -0.3f), 50);
            SampleWorld(new Vector3(0f, 0f, -0.6f), 80);
            Assert.That(hits, Has.Count.EqualTo(1));

            SampleWorld(new Vector3(0f, 0f, -0.45f), 100);
            Assert.That(hits, Has.Count.EqualTo(2), "Head A's lock must not block a strike on head B.");
            Assert.That(hits[1].InstrumentId, Is.EqualTo("head_b"));

            // B면을 친 뒤에도 B면 앞쪽으로 물러나지 않고 A면으로 돌아가 칠 수 있어야 한다.
            SampleWorld(new Vector3(0f, 0f, -0.2f), 130);
            SampleWorld(new Vector3(0f, 0f, 0.1f), 160);
            Assert.That(hits, Has.Count.EqualTo(2));
            SampleWorld(new Vector3(0f, 0f, -0.05f), 180);
            Assert.That(hits, Has.Count.EqualTo(3), "Head B's lock must not block returning to head A.");
            Assert.That(hits[2].InstrumentId, Is.EqualTo("test_pad"));
        }
        finally
        {
            Object.DestroyImmediate(headB);
        }
    }

    [Test]
    public void StruckHeadLock_StillCoversItsRimRegion()
    {
        core.ClearPads();
        core.RegisterPad(new InstrumentPad
        {
            PadId = "inner",
            HitSurface = surface.transform,
            Shape = PadShape.Circle,
            OuterRadius = 0.1f
        });
        core.RegisterPad(new InstrumentPad
        {
            PadId = "outer",
            HitSurface = surface.transform,
            Shape = PadShape.Annulus,
            InnerRadius = 0.1f,
            OuterRadius = 0.2f
        });
        core.RearmDistance = .03f;

        Sample(.1f, 0);
        Sample(-.01f, 20);
        Assert.That(hits, Has.Count.EqualTo(1));

        // A short jitter onto the rim of the same head, without rearming, must not sound again.
        Sample(.02f, 30, x: .15f);
        Sample(-.01f, 40, x: .15f);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void LiftingTipOutOfStruckHeadOutline_Rearms()
    {
        Sample(.1f, 0);
        Sample(-.05f, 20);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Still inside the head's outline (0.1 + 0.01 margin) and not retreated by RearmDistance: locked.
        SampleLocal(0f, .105f, -.02f, 40);
        Sample(.05f, 60);
        Sample(-.05f, 80);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Lifting the tip above the head rearms without first retreating 0.3 in front of it.
        SampleLocal(0f, .2f, -.02f, 100);
        Sample(.05f, 120);
        Sample(-.05f, 140);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void MalletStoppingInFrontOfSurface_DoesNotTriggerHit()
    {
        Sample(0.40f, 0);
        Sample(0.1697f, 33);
        Sample(0.06f, 66);
        Assert.That(hits, Is.Empty);
    }

    [Test]
    public void Tilted45DegreeSurface_GpuMalletTrackerFilterOutputStayingInFront_ProducesZeroHits()
    {
        var trackerType = System.Type.GetType("GpuMalletTracker, ARInstruments.Tracking");
        Assert.That(trackerType, Is.Not.Null);

        GameObject trackerGo = new GameObject("TiltedPlaneTrackerTest");
        trackerGo.SetActive(false);
        try
        {
            Component tracker = trackerGo.AddComponent(trackerType);
            trackerType.GetField("minPixelArea").SetValue(tracker, 100u);
            trackerType.GetField("processNoise").SetValue(tracker, 0.05f);
            trackerType.GetField("measurementNoise").SetValue(tracker, 0.5f);
            trackerType.GetField("pixelMin").SetValue(tracker, new Vector2(0f, 0f));
            trackerType.GetField("pixelMax").SetValue(tracker, new Vector2(1280f, 720f));
            trackerType.GetField("areaMin").SetValue(tracker, 200.0);
            trackerType.GetField("areaMax").SetValue(tracker, 2000.0);
            trackerType.GetField("worldMin").SetValue(tracker, new Vector3(-5f, -3f, 0f));
            trackerType.GetField("worldMax").SetValue(tracker, new Vector3(5f, 3f, 2f));

            var configureMethod = trackerType.GetMethod(
                "ConfigureMapperForTesting",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(configureMethod, Is.Not.Null);
            configureMethod.Invoke(tracker, new object[] { 1280f, 720f, false, 0, false, false });

            var processMethod = trackerType.GetMethod(
                "ProcessLeftSampleForTesting",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(processMethod, Is.Not.Null);

            core.ClearPads();
            surface.transform.SetPositionAndRotation(new Vector3(0f, 0f, 0.5f), Quaternion.Euler(0f, 45f, 0f));
            core.RegisterPad(new InstrumentPad
            {
                PadId = "tilted_pad",
                HitSurface = surface.transform,
                HitBox2D = new Rect(-1f, -1f, 2f, 2f)
            });

            // All 3 observations remain >= +3.5355cm in front of the 45-degree plane.
            MalletState s0 = (MalletState)processMethod.Invoke(tracker, new object[] { 612352u, 360u * 920u, 920u, 0.0 });
            MalletState s1 = (MalletState)processMethod.Invoke(tracker, new object[] { 608u * 920u, 360u * 920u, 920u, 33.0 });
            MalletState s2 = (MalletState)processMethod.Invoke(tracker, new object[] { 260224u, 360u * 380u, 380u, 66.0 });

            Assert.That(surface.transform.InverseTransformPoint(s0.Position).z, Is.GreaterThanOrEqualTo(0.035f));
            Assert.That(surface.transform.InverseTransformPoint(s1.Position).z, Is.GreaterThanOrEqualTo(0.035f));
            Assert.That(surface.transform.InverseTransformPoint(s2.Position).z, Is.GreaterThanOrEqualTo(0.035f));

            core.ProcessMalletState(s0);
            core.ProcessMalletState(s1);
            core.ProcessMalletState(s2);
            Assert.That(hits, Is.Empty, "Observations staying in front of a 45-deg plane must produce 0 hits.");

            // An actual crossing behind the 45-degree plane still triggers 1 hit.
            MalletState s3 = (MalletState)processMethod.Invoke(tracker, new object[] { 263840u, 360u * 425u, 425u, 99.0 });
            core.ProcessMalletState(s3);
            Assert.That(hits, Has.Count.EqualTo(1));
        }
        finally
        {
            Object.DestroyImmediate(trackerGo);
        }
    }

    [Test]
    public void CrossingRequiresTwoActiveSamplesAndPreservesTheirVersion()
    {
        try
        {
            Sample(0.4f, 0);
            GameEventBus.BeginContext(1);
            Sample(-0.05f, 20, version: 1);
            GameEventBus.ActivateContext(1);
            Sample(-0.05f, 33, version: 1);
            Sample(0.4f, 44, version: 1);
            Sample(-0.05f, 55);
            Assert.That(hits, Is.Empty);
            Sample(-0.05f, 66, version: 1);
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].ContextVersion, Is.EqualTo(1));
        }
        finally
        {
            typeof(GameEventBus).GetMethod("ResetCameraInput",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
        }
    }

    [TestCase(-1)]
    [TestCase(2)]
    [TestCase(99)]
    public void InvalidMalletId_IsIgnoredAndDoesNotTouchRightMallet(int invalidMalletId)
    {
        Sample(0.4f, 0, malletId: 1);
        Sample(-0.05f, 33, malletId: invalidMalletId);
        Assert.That(hits, Is.Empty);

        Sample(0.4f, 10, malletId: invalidMalletId);
        Sample(-0.05f, 40, malletId: invalidMalletId);
        Assert.That(hits, Is.Empty);

        // Right mallet history from t=0 must remain intact for a valid t=33 sample.
        Sample(-0.05f, 33, malletId: 1);
        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].MalletId, Is.EqualTo(1));
    }

    [Test]
    public void ProcessMalletStates_IgnoresInvalidMalletIdWithoutBlockingValidMallet()
    {
        core.ProcessMalletStates(
            new MalletState { MalletId = 0, Position = LocalToWorld(0f, 0.4f), Confidence = 1f, TimestampMs = 0 },
            new MalletState { MalletId = 42, Position = LocalToWorld(0f, 0.4f), Confidence = 1f, TimestampMs = 0 });
        core.ProcessMalletStates(
            new MalletState { MalletId = 0, Position = LocalToWorld(0f, -0.05f), Confidence = 1f, TimestampMs = 33 },
            new MalletState { MalletId = 42, Position = LocalToWorld(0f, -0.05f), Confidence = 1f, TimestampMs = 33 });

        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].MalletId, Is.EqualTo(0));
    }

    [Test]
    public void NonFiniteInputs_AreRejectedWithoutCorruptingHistoryOrTimestamp()
    {
        Sample(0.4f, 10, malletId: 0);

        // NaN/Infinity positions, timestamps, velocities, and confidences must all be ignored cleanly.
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = new Vector3(float.NaN, 0f, -0.05f),
            Confidence = 1f,
            TimestampMs = 20
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, -0.05f),
            Velocity = new Vector3(float.PositiveInfinity, 0f, 0f),
            Confidence = 1f,
            TimestampMs = 25
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, -0.05f),
            Confidence = float.NaN,
            TimestampMs = 30
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, -0.05f),
            Confidence = 1f,
            TimestampMs = double.PositiveInfinity
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, -0.05f),
            Confidence = 1f,
            TimestampMs = double.NaN
        });
        // Extremely tiny dt that underflows float seconds to 0 must not produce Inf/NaN hit or overwrite history.
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, -0.05f),
            Confidence = 1f,
            TimestampMs = 10.0 + 1e-40
        });

        Assert.That(hits, Is.Empty);

        // Valid sample after rejected samples still joins with t=10 sample and hits once.
        Sample(-0.05f, 43, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void NonFiniteInputs_DoNotCorruptActiveStrikeLock()
    {
        Sample(0.4f, 0, malletId: 0);
        Sample(-0.05f, 33, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Corrupt samples while locked must not unlock or break timestamp ordering.
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = new Vector3(0f, 0f, float.PositiveInfinity),
            Confidence = 1f,
            TimestampMs = 66
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = 0,
            Position = LocalToWorld(0f, 0.5f),
            Velocity = new Vector3(float.NaN, 0f, 0f),
            Confidence = 1f,
            TimestampMs = 70
        });

        // Still locked: moving across surface without retreating beyond RearmDistance must not hit.
        Sample(0.1f, 80, malletId: 0);
        Sample(-0.05f, 100, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Retreating beyond RearmDistance unlocks and allows the next strike.
        Sample(0.4f, 130, malletId: 0);
        Sample(-0.05f, 160, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CircularAndAnnularPads_HaveNonOverlappingInnerOuterBoundaries(bool registerOuterFirst)
    {
        core.ClearPads();
        var inner = new InstrumentPad
        {
            PadId = "inner",
            HitSurface = surface.transform,
            Shape = PadShape.Circle,
            OuterRadius = 0.1f
        };
        var outer = new InstrumentPad
        {
            PadId = "outer",
            HitSurface = surface.transform,
            Shape = PadShape.Annulus,
            InnerRadius = 0.1f,
            OuterRadius = 0.2f
        };

        if (registerOuterFirst)
        {
            core.RegisterPad(outer);
            core.RegisterPad(inner);
        }
        else
        {
            core.RegisterPad(inner);
            core.RegisterPad(outer);
        }

        // Inside inner circle (r = 0.05) -> inner only
        StrikeAtXY(0.05f, 0f, 0);
        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].InstrumentId, Is.EqualTo("inner"));

        // Exact shared boundary (r = 0.10) -> inner only (non-overlapping regardless of registration order)
        StrikeAtXY(0.1f, 0f, 200);
        Assert.That(hits, Has.Count.EqualTo(2));
        Assert.That(hits[1].InstrumentId, Is.EqualTo("inner"));

        // Inside outer annulus (r = 0.105) -> outer only
        StrikeAtXY(0.105f, 0f, 400);
        Assert.That(hits, Has.Count.EqualTo(3));
        Assert.That(hits[2].InstrumentId, Is.EqualTo("outer"));

        // Diagonal inside outer annulus (sqrt(0.12^2 + 0.12^2) ~= 0.1697 <= 0.2, outside square would fail if AABB was wrong)
        StrikeAtXY(0.12f, 0.12f, 600);
        Assert.That(hits, Has.Count.EqualTo(4));
        Assert.That(hits[3].InstrumentId, Is.EqualTo("outer"));

        // Corner of bounding square (0.18, 0.18 => r ~= 0.254 > 0.2) -> misses annulus
        StrikeAtXY(0.18f, 0.18f, 800);
        Assert.That(hits, Has.Count.EqualTo(4));
    }

    [Test]
    public void DynamicTransformScaleChanges_UpdateEffectiveHitAreaWithoutReRegistering()
    {
        core.ClearPads();
        core.RegisterPad(new InstrumentPad
        {
            PadId = "scaled_circle",
            HitSurface = surface.transform,
            Shape = PadShape.Circle,
            OuterRadius = 0.1f
        });

        // At scale 1, x=0.15 is outside OuterRadius=0.1.
        SampleWorld(new Vector3(0.15f, 0f, 0.4f), 0);
        SampleWorld(new Vector3(0.15f, 0f, -0.05f), 33);
        Assert.That(hits, Is.Empty);

        // Scaling surface to 2x expands effective world radius to 0.2, so x=0.15 now hits.
        surface.transform.localScale = new Vector3(2f, 2f, 1f);
        SampleWorld(new Vector3(0.15f, 0f, 0.4f), 100);
        SampleWorld(new Vector3(0.15f, 0f, -0.05f), 133);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Scaling surface to 0.5x shrinks effective world radius to 0.05, so x=0.08 misses.
        surface.transform.localScale = new Vector3(0.5f, 0.5f, 1f);
        SampleWorld(new Vector3(0.08f, 0f, 0.4f), 200);
        SampleWorld(new Vector3(0.08f, 0f, -0.05f), 233);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Degenerate zero scale safely suppresses hits instead of collapsing coordinates to (0,0).
        surface.transform.localScale = new Vector3(0f, 1f, 1f);
        SampleWorld(new Vector3(0.5f, 0f, 0.4f), 300);
        SampleWorld(new Vector3(0.5f, 0f, -0.05f), 333);
        Assert.That(hits, Has.Count.EqualTo(1));
    }

    [Test]
    public void TrackingLostAtEvent_ClearsOnlyTargetMalletHistoryAndLock()
    {
        core.Subscribe();

        // Mallet 0 hits and becomes locked; Mallet 1 has a pending pre-strike sample at z=0.4.
        Sample(0.4f, 0, malletId: 0);
        Sample(-0.05f, 33, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(1));
        Sample(0.4f, 33, malletId: 1);

        // Out-of-order tracking lost timestamp (< latestTimestampMs 33) must be ignored.
        GameEventBus.PublishTrackingLost(0, 10);

        // Mallet 0 is still locked, so crossing without full retreat does not fire.
        Sample(0.1f, 50, malletId: 0);
        Sample(-0.05f, 66, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Ordered tracking lost for mallet 0 at t=70 unlocks mallet 0 and clears its history, leaving mallet 1 intact.
        GameEventBus.PublishTrackingLost(0, 70);

        // Mallet 1 was unaffected and completes its strike cleanly.
        Sample(-0.05f, 75, malletId: 1);
        Assert.That(hits, Has.Count.EqualTo(2));
        Assert.That(hits[1].MalletId, Is.EqualTo(1));

        // First sample for mallet 0 after recovery does not falsely bridge across tracking loss,
        // and because lock was cleared, the next full strike succeeds without retreating first.
        Sample(-0.05f, 80, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(2));

        Sample(0.4f, 110, malletId: 0);
        Sample(-0.05f, 140, malletId: 0);
        Assert.That(hits, Has.Count.EqualTo(3));
        Assert.That(hits[2].MalletId, Is.EqualTo(0));
    }

    [Test]
    public void ResetTrackingStateAndContextDeactivation_ClearHistoryAndLocks()
    {
        try
        {
            // Lock mallet 0 and stage mallet 1 pre-strike sample.
            Sample(0.4f, 0, malletId: 0);
            Sample(-0.05f, 33, malletId: 0);
            Sample(0.4f, 33, malletId: 1);
            Assert.That(hits, Has.Count.EqualTo(1));

            // Session stop / state reset clears both mallets while keeping registered pads.
            core.ResetTrackingState();

            // First sample on mallet 1 must not join with pre-reset sample.
            Sample(-0.05f, 50, malletId: 1);
            Assert.That(hits, Has.Count.EqualTo(1));

            // Mallet 0 lock was cleared, so a new strike succeeds immediately.
            Sample(0.4f, 80, malletId: 0);
            Sample(-0.05f, 110, malletId: 0);
            Assert.That(hits, Has.Count.EqualTo(2));

            // Context deactivation (BeginContext without ActivateContext) blocks processing.
            GameEventBus.BeginContext(2);
            Sample(0.4f, 140, malletId: 1, version: 2);
            Sample(-0.05f, 170, malletId: 1, version: 2);
            Assert.That(hits, Has.Count.EqualTo(2));
        }
        finally
        {
            typeof(GameEventBus).GetMethod("ResetCameraInput",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
        }
    }

    [Test]
    public void CalibrationChangeOnStationaryMallets_ProducesZeroFalseHitsAndAllowsLaterRealStrike()
    {
        var trackerType = System.Type.GetType("GpuMalletTracker, ARInstruments.Tracking");
        Assert.That(trackerType, Is.Not.Null);

        GameObject trackerGo = new GameObject("CalibrationChangeTrackerTest");
        trackerGo.SetActive(false);
        try
        {
            Component tracker = trackerGo.AddComponent(trackerType);
            trackerType.GetField("minPixelArea").SetValue(tracker, 100u);
            trackerType.GetField("processNoise").SetValue(tracker, 0.05f);
            trackerType.GetField("measurementNoise").SetValue(tracker, 0.5f);
            trackerType.GetField("pixelMin").SetValue(tracker, new Vector2(0f, 0f));
            trackerType.GetField("pixelMax").SetValue(tracker, new Vector2(1280f, 720f));
            trackerType.GetField("areaMin").SetValue(tracker, 100.0);
            trackerType.GetField("areaMax").SetValue(tracker, 3000.0);
            trackerType.GetField("worldMin").SetValue(tracker, new Vector3(-5f, -3f, 0f));
            trackerType.GetField("worldMax").SetValue(tracker, new Vector3(5f, 3f, 2f));

            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var configureMethod = trackerType.GetMethod("ConfigureMapperForTesting", flags);
            var processLeftMethod = trackerType.GetMethod("ProcessLeftSampleForTesting", flags);
            var processRightMethod = trackerType.GetMethod("ProcessRightSampleForTesting", flags);
            var applyCalibrationMethod = trackerType.GetMethod("ApplyCalibration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
            Assert.That(configureMethod, Is.Not.Null);
            Assert.That(processLeftMethod, Is.Not.Null);
            Assert.That(processRightMethod, Is.Not.Null);
            Assert.That(applyCalibrationMethod, Is.Not.Null);

            configureMethod.Invoke(tracker, new object[] { 1280f, 720f, false, 0, false, false });

            core.ClearPads();
            core.Subscribe();
            surface.transform.SetPositionAndRotation(new Vector3(0f, 0f, 0.5f), Quaternion.identity);
            core.RegisterPad(new InstrumentPad
            {
                PadId = "z05_pad",
                HitSurface = surface.transform,
                HitBox2D = new Rect(-1f, -1f, 2f, 2f)
            });

            uint stationaryArea = 1000u;
            MalletState left0 = (MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 0.0 });
            MalletState right0 = (MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 0.0 });
            Assert.That(left0.Position.z, Is.EqualTo(0.6207f).Within(0.002f));
            Assert.That(right0.Position.z, Is.EqualTo(0.6207f).Within(0.002f));
            core.ProcessMalletStates(left0, right0);

            applyCalibrationMethod.Invoke(tracker, new object[] { new Vector2(0f, 0f), new Vector2(1280f, 720f), 700.0, 2700.0 });

            MalletState left1 = (MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 33.0 });
            MalletState right1 = (MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 33.0 });
            Assert.That(left1.Position.z, Is.EqualTo(0.300f).Within(0.002f));
            Assert.That(right1.Position.z, Is.EqualTo(0.300f).Within(0.002f));
            core.ProcessMalletStates(left1, right1);

            Assert.That(hits, Is.Empty, "Changing depth calibration for stationary mallets must produce 0 false hits.");

            // Real crossing under the new calibration must still trigger 1 valid hit.
            uint frontArea = 1700u;
            uint backArea = 750u;
            core.ProcessMalletState((MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * frontArea, 360u * frontArea, frontArea, 66.0 }));
            core.ProcessMalletState((MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * frontArea, 360u * frontArea, frontArea, 99.0 }));
            core.ProcessMalletState((MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * backArea, 360u * backArea, backArea, 132.0 }));
            core.ProcessMalletState((MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * backArea, 360u * backArea, backArea, 165.0 }));

            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].MalletId, Is.EqualTo(0));
        }
        finally
        {
            Object.DestroyImmediate(trackerGo);
        }
    }

    [Test]
    public void CalibrationResetToDefaultsOnStationaryMallets_ProducesZeroFalseHitsAndAllowsLaterRealStrike()
    {
        var trackerType = System.Type.GetType("GpuMalletTracker, ARInstruments.Tracking");
        Assert.That(trackerType, Is.Not.Null);

        GameObject trackerGo = new GameObject("CalibrationResetTrackerTest");
        trackerGo.SetActive(false);
        try
        {
            Component tracker = trackerGo.AddComponent(trackerType);
            trackerType.GetField("minPixelArea").SetValue(tracker, 100u);
            trackerType.GetField("processNoise").SetValue(tracker, 0.05f);
            trackerType.GetField("measurementNoise").SetValue(tracker, 0.5f);
            trackerType.GetField("pixelMin").SetValue(tracker, new Vector2(0f, 0f));
            trackerType.GetField("pixelMax").SetValue(tracker, new Vector2(1280f, 720f));
            trackerType.GetField("areaMin").SetValue(tracker, 700.0);
            trackerType.GetField("areaMax").SetValue(tracker, 2700.0);
            trackerType.GetField("worldMin").SetValue(tracker, new Vector3(-5f, -3f, 0f));
            trackerType.GetField("worldMax").SetValue(tracker, new Vector3(5f, 3f, 2f));

            var nonPublicFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var publicFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public;
            var configureMethod = trackerType.GetMethod("ConfigureMapperForTesting", nonPublicFlags);
            var processLeftMethod = trackerType.GetMethod("ProcessLeftSampleForTesting", nonPublicFlags);
            var processRightMethod = trackerType.GetMethod("ProcessRightSampleForTesting", nonPublicFlags);
            var ensureDefaultsMethod = trackerType.GetMethod("EnsureDefaultCalibrationCaptured", publicFlags);
            var applyCalibrationMethod = trackerType.GetMethod("ApplyCalibration", publicFlags);
            var resetCalibrationMethod = trackerType.GetMethod("ResetCalibrationToDefaults", publicFlags);

            configureMethod.Invoke(tracker, new object[] { 1280f, 720f, false, 0, false, false });
            ensureDefaultsMethod.Invoke(tracker, null);
            applyCalibrationMethod.Invoke(tracker, new object[] { new Vector2(0f, 0f), new Vector2(1280f, 720f), 100.0, 3000.0 });

            core.ClearPads();
            core.Subscribe();
            surface.transform.SetPositionAndRotation(new Vector3(0f, 0f, 0.5f), Quaternion.identity);
            core.RegisterPad(new InstrumentPad
            {
                PadId = "z05_pad",
                HitSurface = surface.transform,
                HitBox2D = new Rect(-1f, -1f, 2f, 2f)
            });

            uint stationaryArea = 1000u;
            MalletState left0 = (MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 0.0 });
            MalletState right0 = (MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 0.0 });
            core.ProcessMalletStates(left0, right0);

            resetCalibrationMethod.Invoke(tracker, null);

            MalletState left1 = (MalletState)processLeftMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 33.0 });
            MalletState right1 = (MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * stationaryArea, 360u * stationaryArea, stationaryArea, 33.0 });
            core.ProcessMalletStates(left1, right1);

            Assert.That(hits, Is.Empty, "Resetting calibration to defaults for stationary mallets must produce 0 false hits.");

            // Real crossing under default calibration must still trigger 1 valid hit.
            uint frontArea = 1700u;
            uint backArea = 750u;
            core.ProcessMalletState((MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * frontArea, 360u * frontArea, frontArea, 66.0 }));
            core.ProcessMalletState((MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * frontArea, 360u * frontArea, frontArea, 99.0 }));
            core.ProcessMalletState((MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * backArea, 360u * backArea, backArea, 132.0 }));
            core.ProcessMalletState((MalletState)processRightMethod.Invoke(tracker, new object[] { 640u * backArea, 360u * backArea, backArea, 165.0 }));

            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].MalletId, Is.EqualTo(1));
        }
        finally
        {
            Object.DestroyImmediate(trackerGo);
        }
    }

    private void StrikeAtXY(float x, float y, double startMs, int malletId = 0)
    {
        core.ProcessMalletState(new MalletState
        {
            MalletId = malletId,
            Position = surface.transform.TransformPoint(new Vector3(x, y, 0.4f)),
            Confidence = 1f,
            TimestampMs = startMs
        });
        core.ProcessMalletState(new MalletState
        {
            MalletId = malletId,
            Position = surface.transform.TransformPoint(new Vector3(x, y, -0.05f)),
            Confidence = 1f,
            TimestampMs = startMs + 33.0
        });
    }

    [Test]
    public void MinHitIntervalMs_DebouncesRapidSecondStrikeOnSameMallet()
    {
        core.MinHitIntervalMs = 50.0;
        core.RearmDistance = 0.05f;

        // First valid strike at t=20ms
        Sample(0.10f, 0.0);
        Sample(-0.05f, 20.0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Rapid retreat + second strike at t=50ms (only 30ms after first hit -> must be debounced)
        Sample(0.10f, 35.0);
        Sample(-0.05f, 50.0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Retreat + strike at t=90ms (70ms after first hit -> must trigger)
        Sample(0.10f, 70.0);
        Sample(-0.05f, 90.0);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void PeakVelocityWindowMs_RetainsPeakDownswingForceAcrossJitteryCrossingFrame()
    {
        core.PeakVelocityWindowMs = 45.0;
        core.MinVelocityToTrigger = 1.5f;
        core.MaxVelocityToMap = 15.0f;

        // Fast downswing: 0.40 -> 0.10 in 20ms (15 m/s), followed by jittery slow crossing 0.02 -> -0.01 in 20ms (1.5 m/s)
        Sample(0.40f, 0.0);
        Sample(0.10f, 20.0);
        Sample(0.02f, 35.0);
        Sample(-0.01f, 55.0);

        Assert.That(hits, Has.Count.EqualTo(1),
            "Peak downswing velocity within the 45ms window must prevent missed trigger on jittery crossing frame.");
        Assert.That(hits[0].HitForce, Is.GreaterThan(0.5f));
    }

    private void SampleWorld(Vector3 worldPosition, double timestampMs, int malletId = 0)
    {
        core.ProcessMalletState(new MalletState
        {
            MalletId = malletId,
            Position = worldPosition,
            Confidence = 1f,
            TimestampMs = timestampMs
        });
    }

    private Vector3 LocalToWorld(float x, float z) => surface.transform.TransformPoint(new Vector3(x, 0f, z));

    private void SampleLocal(float x, float y, float z, double timestampMs) =>
        SampleWorld(surface.transform.TransformPoint(new Vector3(x, y, z)), timestampMs);

    private void Sample(float z, double timestampMs, float x = 0f, int malletId = 0, float confidence = 1f, long version = 0)
    {
        core.ProcessMalletState(new MalletState
        {
            ContextVersion = version,
            MalletId = malletId,
            Position = surface.transform.TransformPoint(new Vector3(x, 0f, z)),
            Confidence = confidence,
            TimestampMs = timestampMs
        });
    }
}
