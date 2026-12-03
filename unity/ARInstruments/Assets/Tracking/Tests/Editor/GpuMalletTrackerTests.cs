using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class GpuMalletTrackerTests
{
    private GameObject trackerObject;
    private GpuMalletTracker tracker;

    [SetUp]
    public void SetUp()
    {
        ResetEventBus();
        trackerObject = new GameObject("TrackerTestObject");
        trackerObject.SetActive(false);
        tracker = trackerObject.AddComponent<GpuMalletTracker>();
        tracker.minPixelArea = 100;
        tracker.pixelMin = new Vector2(0f, 0f);
        tracker.pixelMax = new Vector2(1280f, 720f);
        tracker.areaMin = 200.0;
        tracker.areaMax = 2000.0;
        tracker.worldMin = new Vector3(-5f, -3f, 0f);
        tracker.worldMax = new Vector3(5f, 3f, 2f);
        tracker.ConfigureMapperForTesting(1280f, 720f, frontFacing: true);
    }

    [TearDown]
    public void TearDown()
    {
        if (trackerObject != null)
        {
            UnityEngine.Object.DestroyImmediate(trackerObject);
        }
        ResetEventBus();
    }

    private static void ResetEventBus()
    {
        typeof(GameEventBus).GetMethod("ResetCameraInput",
            BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    [Test]
    public void InvalidOrOutOfRangeDepthPublishesTrackingLostInsteadOfClamping()
    {
        int lostAtCount = 0;
        int lostLegacyCount = 0;
        int lastLostId = -1;
        double lastLostTimestamp = -1.0;

        GameEventBus.OnTrackingLostAt += (id, ts) =>
        {
            lostAtCount++;
            lastLostId = id;
            lastLostTimestamp = ts;
        };
        GameEventBus.OnTrackingLost += _ => lostLegacyCount++;

        // Above minPixelArea (100), but below calibrated areaMin (200): must be rejected as tracking lost.
        MalletState tooSmall = tracker.ProcessLeftSampleForTesting(640u * 150u, 360u * 150u, 150u, 100.0);
        Assert.That(tooSmall.Confidence, Is.EqualTo(0.0f));
        Assert.That(tooSmall.Position, Is.EqualTo(Vector3.zero));
        Assert.That(tooSmall.Velocity, Is.EqualTo(Vector3.zero));
        Assert.That(lostAtCount, Is.EqualTo(1));
        Assert.That(lostLegacyCount, Is.EqualTo(1));
        Assert.That(lastLostId, Is.EqualTo(0));
        Assert.That(lastLostTimestamp, Is.EqualTo(100.0));

        // Above calibrated areaMax (2000): must also be rejected rather than clamped to worldMax.z.
        MalletState tooLarge = tracker.ProcessLeftSampleForTesting(640u * 2500u, 360u * 2500u, 2500u, 120.0);
        Assert.That(tooLarge.Confidence, Is.EqualTo(0.0f));
        Assert.That(tooLarge.Position, Is.EqualTo(Vector3.zero));
        Assert.That(lostAtCount, Is.EqualTo(2));
        Assert.That(lastLostTimestamp, Is.EqualTo(120.0));
    }

    [Test]
    public void ValidDepthSamplesProduceContinuousConfidenceAndNonZeroZVelocity()
    {
        int lostCount = 0;
        int rawSampleCount = 0;
        GameEventBus.OnTrackingLostAt += (_, __) => lostCount++;
        GameEventBus.OnRawMalletSample += _ => rawSampleCount++;

        uint area1 = 500u;
        MalletState s1 = tracker.ProcessLeftSampleForTesting(640u * area1, 360u * area1, area1, 100.0);
        Assert.That(s1.Confidence, Is.GreaterThan(0.0f).And.LessThan(1.0f));
        Assert.That(lostCount, Is.EqualTo(0));
        Assert.That(rawSampleCount, Is.EqualTo(1));

        uint area2 = 1400u;
        MalletState s2 = tracker.ProcessLeftSampleForTesting(640u * area2, 360u * area2, area2, 150.0);
        Assert.That(s2.Confidence, Is.GreaterThan(s1.Confidence).And.LessThanOrEqualTo(1.0f));
        Assert.That(s2.Velocity.z, Is.GreaterThan(0.0f));
        Assert.That(s2.Position.z, Is.GreaterThan(s1.Position.z));

        uint areaMaxSample = 2000u;
        MalletState s3 = tracker.ProcessLeftSampleForTesting(640u * areaMaxSample, 360u * areaMaxSample, areaMaxSample, 200.0);
        Assert.That(s3.Confidence, Is.EqualTo(1.0f).Within(0.0001f));
        Assert.That(lostCount, Is.EqualTo(0));
    }

    [Test]
    public void ReleaseResourcesClearsPendingReadbackFlagsCleanly()
    {
        tracker.MarkReadbackPendingForTesting(0);
        tracker.MarkReadbackPendingForTesting(2);
        Assert.That(tracker.HasAnyPendingReadbackForTesting(), Is.True);

        tracker.ReleaseResourcesForTesting();
        Assert.That(tracker.HasAnyPendingReadbackForTesting(), Is.False);
    }

    [Test]
    public void MissingShaderPublishesStartFailedAndDisablesTracker()
    {
        tracker.cameraId = "primary";
        tracker.trackerShader = null;
        UnityEngine.TestTools.LogAssert.Expect(LogType.Error, "GpuMalletTracker requires a compute shader.");

        // MonoBehaviour.OnEnable is not automatically invoked in EditMode on SetActive(true).
        trackerObject.SetActive(true);
        typeof(GpuMalletTracker).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(tracker, null);

        Assert.That(tracker.enabled, Is.False);
        Assert.That(GameEventBus.TryGetCameraInputState("primary", out CameraInputStateData state), Is.True);
        Assert.That(state.State, Is.EqualTo(CameraInputState.Error));
        Assert.That(state.Error, Is.EqualTo(CameraInputError.StartFailed));
    }

    [Test]
    public void StopInFrontOfStrikePlaneDoesNotOvershootToNegativeZ()
    {
        // With areaMin=200, areaMax=2000 and worldZ in [0, 2], z=0.40 => area 560, z=0.06 => area 254.
        uint area040 = 560u;
        uint area006 = 254u;

        MalletState s0 = tracker.ProcessLeftSampleForTesting(640u * area040, 360u * area040, area040, 0.0);
        MalletState s1 = tracker.ProcessLeftSampleForTesting(640u * area006, 360u * area006, area006, 33.0);
        MalletState s2 = tracker.ProcessLeftSampleForTesting(640u * area006, 360u * area006, area006, 66.0);

        Assert.That(s0.Position.z, Is.EqualTo(0.40f).Within(0.001f));
        Assert.That(s1.Position.z, Is.GreaterThanOrEqualTo(0.06f));
        Assert.That(s2.Position.z, Is.GreaterThanOrEqualTo(0.06f),
            "Predicted momentum must not push a mallet stopped at +0.06m across Z=0.");
    }

    [TestCase(90, true, 360u, 640u)]
    [TestCase(90, false, 640u, 360u)]
    [TestCase(270, true, 360u, 640u)]
    [TestCase(270, false, 640u, 360u)]
    public void DefaultCalibrationAfter90Or270RotationMapsCenterToWorldOrigin(
        int rotationDegrees,
        bool preOrientedPixels,
        uint centerX,
        uint centerY)
    {
        tracker.pixelMin = new Vector2(200.0f, 200.0f);
        tracker.pixelMax = new Vector2(1080.0f, 520.0f);
        tracker.ConfigureMapperForTesting(
            1280.0f,
            720.0f,
            frontFacing: false,
            rotationDegrees: rotationDegrees,
            verticalMirror: false,
            preOrientedPixels: preOrientedPixels);

        uint area = 1100u;
        MalletState state = tracker.ProcessLeftSampleForTesting(centerX * area, centerY * area, area, 100.0);

        Assert.That(state.Confidence, Is.GreaterThan(0.0f));
        Assert.That(state.Position.x, Is.EqualTo(0.0f).Within(0.01f));
        Assert.That(state.Position.y, Is.EqualTo(0.0f).Within(0.01f));
    }

    [Test]
    public void OrientationChangeAfterCalibrationWithholdsTrackingUntilRecalibrated()
    {
        int rawSampleCount = 0;
        int lostCount = 0;
        GameEventBus.OnRawMalletSample += _ => rawSampleCount++;
        GameEventBus.OnTrackingLostAt += (_, __) => lostCount++;

        tracker.ConfigureMapperForTesting(1280.0f, 720.0f, frontFacing: false, rotationDegrees: 0);
        tracker.ApplyCalibration(new Vector2(200.0f, 200.0f), new Vector2(1080.0f, 520.0f), 200.0, 2000.0);
        Assert.That(tracker.IsRecalibrationRequired, Is.False);

        uint area = 1100u;
        MalletState beforeRotate = tracker.ProcessLeftSampleForTesting(640u * area, 360u * area, area, 100.0);
        Assert.That(beforeRotate.Confidence, Is.GreaterThan(0.0f));
        Assert.That(lostCount, Is.EqualTo(0));

        // Rotating after calibration invalidates prior bounds and withholds tracking/hits until recalibrated.
        tracker.ConfigureMapperForTesting(1280.0f, 720.0f, frontFacing: false, rotationDegrees: 90, preOrientedPixels: true);
        Assert.That(tracker.IsRecalibrationRequired, Is.True);

        MalletState whileInvalid = tracker.ProcessLeftSampleForTesting(360u * area, 640u * area, area, 133.0);
        Assert.That(whileInvalid.Confidence, Is.EqualTo(0.0f));
        Assert.That(lostCount, Is.EqualTo(1));
        Assert.That(rawSampleCount, Is.EqualTo(2), "Raw samples must continue firing so recalibration can complete.");

        // Completing calibration for the new 720x1280 oriented space resumes valid tracking.
        tracker.ApplyCalibration(new Vector2(100.0f, 200.0f), new Vector2(620.0f, 1080.0f), 200.0, 2000.0);
        Assert.That(tracker.IsRecalibrationRequired, Is.False);

        MalletState afterRecalib = tracker.ProcessLeftSampleForTesting(360u * area, 640u * area, area, 166.0);
        Assert.That(afterRecalib.Confidence, Is.GreaterThan(0.0f));
        Assert.That(afterRecalib.Position.x, Is.EqualTo(0.0f).Within(0.01f));
        Assert.That(afterRecalib.Position.y, Is.EqualTo(0.0f).Within(0.01f));
    }

    [Test]
    public void Tilted45DegreePlaneObservationsStayingInFrontKeepEmittedPositionsInFront()
    {
        Vector3 planePoint = new Vector3(0.0f, 0.0f, 0.5f);
        Vector3 planeNormal = new Vector3(1.0f, 0.0f, 1.0f).normalized;

        // m0=(0.20, 0, 0.80), m1=(-0.25, 0, 0.80), m2=(0.35, 0, 0.20) in worldMin=(-5,-3,0), worldMax=(5,3,2).
        MalletState s0 = tracker.ProcessLeftSampleForTesting(612352u, 360u * 920u, 920u, 0.0);
        MalletState s1 = tracker.ProcessLeftSampleForTesting(608u * 920u, 360u * 920u, 920u, 33.0);
        MalletState s2 = tracker.ProcessLeftSampleForTesting(260224u, 360u * 380u, 380u, 66.0);

        Assert.That(Vector3.Dot(s0.Position - planePoint, planeNormal), Is.GreaterThanOrEqualTo(0.035f));
        Assert.That(Vector3.Dot(s1.Position - planePoint, planeNormal), Is.GreaterThanOrEqualTo(0.035f));
        Assert.That(Vector3.Dot(s2.Position - planePoint, planeNormal), Is.GreaterThanOrEqualTo(0.035f),
            "Emitted MalletState.Position must remain in front of a 45-degree tilted plane.");
    }

    [TestCase(90, true, 360u, 860u, 0.0f, -1.50f)]
    [TestCase(90, true, 280u, 640u, -2.50f, 0.0f)]
    [TestCase(270, true, 360u, 860u, 0.0f, -1.50f)]
    public void DefaultCalibrationAfter90Or270RotationMapsOffCenterMarkersAccurately(
        int rotationDegrees,
        bool preOrientedPixels,
        uint pixelX,
        uint pixelY,
        float expectedWorldX,
        float expectedWorldY)
    {
        tracker.pixelMin = new Vector2(200.0f, 200.0f);
        tracker.pixelMax = new Vector2(1080.0f, 520.0f);
        tracker.ConfigureMapperForTesting(
            1280.0f,
            720.0f,
            frontFacing: false,
            rotationDegrees: rotationDegrees,
            verticalMirror: false,
            preOrientedPixels: preOrientedPixels);

        uint area = 1100u;
        MalletState state = tracker.ProcessLeftSampleForTesting(pixelX * area, pixelY * area, area, 100.0);

        Assert.That(state.Confidence, Is.GreaterThan(0.0f));
        Assert.That(state.Position.x, Is.EqualTo(expectedWorldX).Within(0.01f));
        Assert.That(state.Position.y, Is.EqualTo(expectedWorldY).Within(0.01f));
    }

    [Test]
    public void ApplyCalibrationPublishesTrackingLostForTrackedMalletsUsingLastSampleTimestamp()
    {
        tracker.areaMin = 100.0;
        tracker.areaMax = 3000.0;
        tracker.ConfigureMapperForTesting(1280.0f, 720.0f, frontFacing: false);

        var lostEvents = new List<(int malletId, double timestampMs)>();
        GameEventBus.OnTrackingLostAt += (id, ts) => lostEvents.Add((id, ts));

        uint area = 1000u;
        MalletState leftBefore = tracker.ProcessLeftSampleForTesting(640u * area, 360u * area, area, 0.0);
        MalletState rightBefore = tracker.ProcessRightSampleForTesting(640u * area, 360u * area, area, 0.0);
        Assert.That(leftBefore.Position.z, Is.EqualTo(0.6207f).Within(0.002f));
        Assert.That(rightBefore.Position.z, Is.EqualTo(0.6207f).Within(0.002f));
        Assert.That(lostEvents, Is.Empty);

        tracker.ApplyCalibration(new Vector2(0.0f, 0.0f), new Vector2(1280.0f, 720.0f), 700.0, 2700.0);
        Assert.That(lostEvents, Has.Count.EqualTo(2));
        Assert.That(lostEvents, Does.Contain((0, 0.0)));
        Assert.That(lostEvents, Does.Contain((1, 0.0)));

        // Repeated ApplyCalibration with no new samples must not emit duplicate tracking-lost events.
        tracker.ApplyCalibration(new Vector2(0.0f, 0.0f), new Vector2(1280.0f, 720.0f), 700.0, 2700.0);
        Assert.That(lostEvents, Has.Count.EqualTo(2));

        MalletState leftAfter = tracker.ProcessLeftSampleForTesting(640u * area, 360u * area, area, 33.0);
        MalletState rightAfter = tracker.ProcessRightSampleForTesting(640u * area, 360u * area, area, 33.0);
        Assert.That(leftAfter.Position.z, Is.EqualTo(0.300f).Within(0.002f));
        Assert.That(rightAfter.Position.z, Is.EqualTo(0.300f).Within(0.002f));
        Assert.That(leftAfter.Velocity, Is.EqualTo(Vector3.zero));
        Assert.That(rightAfter.Velocity, Is.EqualTo(Vector3.zero));
        Assert.That(lostEvents, Has.Count.EqualTo(2));
    }

    [Test]
    public void ResetCalibrationToDefaultsPublishesTrackingLostForTrackedMalletsUsingLastSampleTimestamp()
    {
        tracker.areaMin = 700.0;
        tracker.areaMax = 2700.0;
        tracker.ConfigureMapperForTesting(1280.0f, 720.0f, frontFacing: false);
        tracker.EnsureDefaultCalibrationCaptured();

        var lostEvents = new List<(int malletId, double timestampMs)>();
        GameEventBus.OnTrackingLostAt += (id, ts) => lostEvents.Add((id, ts));

        tracker.ApplyCalibration(new Vector2(0.0f, 0.0f), new Vector2(1280.0f, 720.0f), 100.0, 3000.0);
        Assert.That(lostEvents, Is.Empty);

        uint area = 1000u;
        MalletState leftBefore = tracker.ProcessLeftSampleForTesting(640u * area, 360u * area, area, 10.0);
        MalletState rightBefore = tracker.ProcessRightSampleForTesting(640u * area, 360u * area, area, 10.0);
        Assert.That(leftBefore.Position.z, Is.EqualTo(0.6207f).Within(0.002f));
        Assert.That(rightBefore.Position.z, Is.EqualTo(0.6207f).Within(0.002f));

        tracker.ResetCalibrationToDefaults();
        Assert.That(lostEvents, Has.Count.EqualTo(2));
        Assert.That(lostEvents, Does.Contain((0, 10.0)));
        Assert.That(lostEvents, Does.Contain((1, 10.0)));

        MalletState leftAfter = tracker.ProcessLeftSampleForTesting(640u * area, 360u * area, area, 43.0);
        MalletState rightAfter = tracker.ProcessRightSampleForTesting(640u * area, 360u * area, area, 43.0);
        Assert.That(leftAfter.Position.z, Is.EqualTo(0.300f).Within(0.002f));
        Assert.That(rightAfter.Position.z, Is.EqualTo(0.300f).Within(0.002f));
        Assert.That(leftAfter.Velocity, Is.EqualTo(Vector3.zero));
        Assert.That(rightAfter.Velocity, Is.EqualTo(Vector3.zero));
    }

    [Test]
    public void LivePlayContextAcceptsLargePixelAreaAboveAreaMaxWithoutDroppingTracking()
    {
        tracker.minPixelArea = 100;
        tracker.areaMin = 200.0;
        tracker.areaMax = 2000.0;
        tracker.ConfigureMapperForTesting(1280.0f, 720.0f, frontFacing: false);

        var cameraRoot = new GameObject("LiveContextCamera");
        try
        {
            var model = new GameObject("Instrument").transform;
            model.SetParent(cameraRoot.transform, false);
            model.localRotation = Quaternion.Euler(90.0f, 0.0f, 0.0f);

            var context = new PlayContextSnapshot(
                GameEventBus.ContextVersion,
                Guid.NewGuid(),
                InstrumentType.Janggu,
                model,
                new Vector3(0.0f, 0.0f, 2.0f),
                new Vector4(800.0f, 600.0f, 640.0f, 360.0f),
                new float[5]);
            tracker.SetPlayContextForTesting(context);

            int lostCount = 0;
            GameEventBus.OnTrackingLostAt += (_, __) => lostCount++;

            uint largeArea = 5000u;
            MalletState largeSample = tracker.ProcessLeftSampleForTesting(640u * largeArea, 360u * largeArea, largeArea, 100.0);
            Assert.That(lostCount, Is.EqualTo(0));
            Assert.That(largeSample.Confidence, Is.EqualTo(1.0f).Within(0.0001f));
            Assert.That(largeSample.Position.x, Is.EqualTo(0.0f).Within(0.001f));
            Assert.That(largeSample.Position.y, Is.EqualTo(0.0f).Within(0.001f));
            Assert.That(largeSample.Position.z, Is.EqualTo(2.0f).Within(0.001f));

            uint smallValidArea = 150u;
            MalletState smallSample = tracker.ProcessLeftSampleForTesting(640u * smallValidArea, 360u * smallValidArea, smallValidArea, 133.0);
            Assert.That(lostCount, Is.EqualTo(0));
            Assert.That(smallSample.Confidence, Is.GreaterThan(0.2f).And.LessThan(1.0f));
            Assert.That(smallSample.Position.z, Is.EqualTo(2.0f).Within(0.001f));

            uint noiseArea = 100u;
            MalletState noiseSample = tracker.ProcessLeftSampleForTesting(640u * noiseArea, 360u * noiseArea, noiseArea, 166.0);
            Assert.That(noiseSample.Confidence, Is.EqualTo(0.0f));
            Assert.That(lostCount, Is.EqualTo(1));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(cameraRoot);
        }
    }

    [Test]
    public void SelectReadbackMetricsPrefersRoiWhenValidAndFallsBackToFullFrame()
    {
        GpuMalletTracker.SelectReadbackMetrics(
            fullSumX: 10000u, fullSumY: 8000u, fullCount: 400u,
            roiSumX: 3000u, roiSumY: 2000u, roiCount: 250u,
            minArea: 100u, roiEnabled: true,
            out uint sx, out uint sy, out uint cnt);
        Assert.That(sx, Is.EqualTo(3000u));
        Assert.That(sy, Is.EqualTo(2000u));
        Assert.That(cnt, Is.EqualTo(250u));

        // When ROI pixel count drops below minArea, immediately fall back to full-frame totals.
        GpuMalletTracker.SelectReadbackMetrics(
            fullSumX: 10000u, fullSumY: 8000u, fullCount: 400u,
            roiSumX: 300u, roiSumY: 200u, roiCount: 50u,
            minArea: 100u, roiEnabled: true,
            out sx, out sy, out cnt);
        Assert.That(sx, Is.EqualTo(10000u));
        Assert.That(sy, Is.EqualTo(8000u));
        Assert.That(cnt, Is.EqualTo(400u));
    }

    [Test]
    public void ColorCalibrationEventsUpdateAndResetMalletHsvThresholds()
    {
        tracker.EnsureDefaultCalibrationCaptured();
        Vector3 initialLeftLower = tracker.leftLowerHSV;
        Vector3 initialRightUpper = tracker.rightUpperHSV;

        tracker.ApplyColorCalibration(1, new Vector3(0.18f, 0.25f, 0.25f), new Vector3(0.42f, 1.0f, 1.0f));
        Assert.That(tracker.rightLowerHSV, Is.EqualTo(new Vector3(0.18f, 0.25f, 0.25f)));
        Assert.That(tracker.rightUpperHSV, Is.EqualTo(new Vector3(0.42f, 1.0f, 1.0f)));
        Assert.That(tracker.leftLowerHSV, Is.EqualTo(initialLeftLower));

        // Invalid non-finite thresholds must be ignored without corrupting active values.
        tracker.ApplyColorCalibration(1, new Vector3(float.NaN, 0.2f, 0.2f), Vector3.one);
        Assert.That(tracker.rightLowerHSV, Is.EqualTo(new Vector3(0.18f, 0.25f, 0.25f)));

        tracker.ResetColorCalibrationToDefaults();
        Assert.That(tracker.leftLowerHSV, Is.EqualTo(initialLeftLower));
        Assert.That(tracker.rightUpperHSV, Is.EqualTo(initialRightUpper));
    }

    [Test]
    public void MalletTrackerComputeShaderOutputsTopDownCoordinatesAndSupportsRoiGating()
    {
        if (!SystemInfo.supportsComputeShaders)
        {
            Assert.Ignore("Compute shaders are not supported on this test runner.");
        }

        var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
            "Assets/Tracking/Shaders/MalletTracker.compute");
        Assert.That(shader, Is.Not.Null);

        const int width = 64;
        const int height = 64;
        var topDownTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var bottomUpTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var buffer = new ComputeBuffer(12, sizeof(uint));
        try
        {
            // 1. Top-down WebCamTexture memory layout on D3D11 (id.y == 0 at top).
            var topDownPixels = new Color32[width * height];
            for (int yTop = 4; yTop < 20; yTop++)
            {
                for (int x = 10; x < 26; x++)
                {
                    topDownPixels[yTop * width + x] = new Color32(40, 235, 40, 255);
                }
            }

            for (int yTop = 48; yTop < 56; yTop++)
            {
                for (int x = 48; x < 56; x++)
                {
                    topDownPixels[yTop * width + x] = new Color32(40, 235, 40, 255);
                }
            }

            topDownTex.SetPixels32(topDownPixels);
            topDownTex.Apply(false, false);

            int kernel = shader.FindKernel("CSMain");
            buffer.SetData(new uint[12]);
            shader.SetTexture(kernel, "InputTexture", topDownTex);
            shader.SetVector("LeftLowerHSV", new Vector3(0.8f, 0.4f, 0.4f));
            shader.SetVector("LeftUpperHSV", new Vector3(0.95f, 1.0f, 1.0f));
            shader.SetVector("RightLowerHSV", new Vector3(0.25f, 0.4f, 0.4f));
            shader.SetVector("RightUpperHSV", new Vector3(0.4f, 1.0f, 1.0f));
            shader.SetInt("ClockwiseRotation", 0);
            shader.SetInt("VerticallyMirrored", 0);
            shader.SetInt("TextureStartsAtTop", 1);
            shader.SetInt("ConvertLinearToSrgb", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
            shader.SetVector("LeftRoi", Vector4.zero);
            shader.SetVector("RightRoi", new Vector4(17.5f, 11.5f, 14.0f, 1.0f));
            shader.SetBuffer(kernel, "ResultBuffer", buffer);

            shader.Dispatch(kernel, width / 8, height / 8, 1);
            var results = new uint[12];
            buffer.GetData(results);

            Assert.That(results[5], Is.EqualTo(320u));
            Assert.That(results[11], Is.EqualTo(256u));
            Assert.That(results[9] / (float)results[11], Is.EqualTo(17.5f).Within(0.1f));
            Assert.That(results[10] / (float)results[11], Is.EqualTo(11.5f).Within(0.1f),
                "Top half target must remain in top-down Y < 32 without D3D11 vertical inversion.");

            // 2. VerticallyMirrored=1 on top-down layout flips Y=11.5 to Y=51.5.
            buffer.SetData(new uint[12]);
            shader.SetInt("VerticallyMirrored", 1);
            shader.SetVector("RightRoi", new Vector4(17.5f, 51.5f, 14.0f, 1.0f));
            shader.Dispatch(kernel, width / 8, height / 8, 1);
            buffer.GetData(results);
            Assert.That(results[11], Is.EqualTo(256u));
            Assert.That(results[10] / (float)results[11], Is.EqualTo(51.5f).Within(0.1f));

            // 3. ClockwiseRotation=90 maps (17.5, 11.5) -> (63 - 11.5, 17.5) = (51.5, 17.5).
            buffer.SetData(new uint[12]);
            shader.SetInt("VerticallyMirrored", 0);
            shader.SetInt("ClockwiseRotation", 90);
            shader.SetVector("RightRoi", new Vector4(51.5f, 17.5f, 14.0f, 1.0f));
            shader.Dispatch(kernel, width / 8, height / 8, 1);
            buffer.GetData(results);
            Assert.That(results[11], Is.EqualTo(256u));
            Assert.That(results[9] / (float)results[11], Is.EqualTo(51.5f).Within(0.1f));
            Assert.That(results[10] / (float)results[11], Is.EqualTo(17.5f).Within(0.1f));

            // 4. Bottom-up Texture2D / OpenGL layout (TextureStartsAtTop=0).
            var bottomUpPixels = new Color32[width * height];
            for (int yTop = 4; yTop < 20; yTop++)
            {
                int texY = height - 1 - yTop;
                for (int x = 10; x < 26; x++)
                {
                    bottomUpPixels[texY * width + x] = new Color32(40, 235, 40, 255);
                }
            }

            for (int yTop = 48; yTop < 56; yTop++)
            {
                int texY = height - 1 - yTop;
                for (int x = 48; x < 56; x++)
                {
                    bottomUpPixels[texY * width + x] = new Color32(40, 235, 40, 255);
                }
            }

            bottomUpTex.SetPixels32(bottomUpPixels);
            bottomUpTex.Apply(false, false);

            buffer.SetData(new uint[12]);
            shader.SetTexture(kernel, "InputTexture", bottomUpTex);
            shader.SetInt("ClockwiseRotation", 0);
            shader.SetInt("VerticallyMirrored", 0);
            shader.SetInt("TextureStartsAtTop", 0);
            shader.SetVector("RightRoi", new Vector4(17.5f, 11.5f, 14.0f, 1.0f));
            shader.Dispatch(kernel, width / 8, height / 8, 1);
            buffer.GetData(results);
            Assert.That(results[5], Is.EqualTo(320u));
            Assert.That(results[11], Is.EqualTo(256u));
            Assert.That(results[9] / (float)results[11], Is.EqualTo(17.5f).Within(0.1f));
            Assert.That(results[10] / (float)results[11], Is.EqualTo(11.5f).Within(0.1f));
        }
        finally
        {
            buffer.Release();
            UnityEngine.Object.DestroyImmediate(topDownTex);
            UnityEngine.Object.DestroyImmediate(bottomUpTex);
        }
    }

    [Test]
    public void OneEuroFilter3DSmoothsStationaryJitterAndRespondsFastToHighSpeedStrike()
    {
        var adaptive = new OneEuroFilter3D();
        adaptive.SetParameters(minCutoffHz: 1.5f, speedSlopeBeta: 1.5f, derivativeCutoffHz: 1.0f);
        var fixedLowPass = new OneEuroFilter3D();
        fixedLowPass.SetParameters(minCutoffHz: 1.5f, speedSlopeBeta: 0.0f, derivativeCutoffHz: 1.0f);

        // Stationary jitter: +/- 0.02m oscillation at 60Hz should be strongly attenuated.
        float maxStationaryDeviation = 0f;
        for (int i = 0; i < 30; i++)
        {
            float jitter = (i % 2 == 0) ? 0.02f : -0.02f;
            Vector3 sample = new Vector3(jitter, 0f, 1.0f);
            double ts = i * 16.6667;
            adaptive.Update(sample, ts, out Vector3 pos, out _);
            fixedLowPass.Update(sample, ts, out _, out _);
            if (i >= 10)
            {
                maxStationaryDeviation = Mathf.Max(maxStationaryDeviation, Mathf.Abs(pos.x));
            }
        }

        Assert.That(maxStationaryDeviation, Is.LessThan(0.010f),
            "OneEuroFilter3D must attenuate high-frequency stationary jitter.");

        // Fast downward strike: 0.6m drop over 4 frames (67ms) -> adaptive cutoff must track with far less lag than fixed low-pass.
        double tBase = 30 * 16.6667;
        Vector3 strikePos = Vector3.zero;
        Vector3 strikeVel = Vector3.zero;
        Vector3 fixedStrikePos = Vector3.zero;
        for (int step = 1; step <= 4; step++)
        {
            Vector3 target = new Vector3(0f, -0.15f * step, 1.0f);
            double ts = tBase + step * 16.6667;
            adaptive.Update(target, ts, out strikePos, out strikeVel);
            fixedLowPass.Update(target, ts, out fixedStrikePos, out _);
        }

        Assert.That(strikePos.y, Is.LessThan(-0.40f),
            "OneEuroFilter3D must raise cutoff during fast strikes to avoid heavy lag.");
        Assert.That(Mathf.Abs(strikePos.y), Is.GreaterThan(Mathf.Abs(fixedStrikePos.y) + 0.15f),
            "Adaptive OneEuroFilter3D must track fast strikes with substantially less lag than a fixed low-pass filter.");
        Assert.That(strikeVel.y, Is.LessThan(-5.0f));
    }

    [Test]
    public void RightMalletColorCalibrationResetsRoiAndFilterForFullFrameReacquisition()
    {
        tracker.EnsureDefaultCalibrationCaptured();
        var lostEvents = new List<(int id, double ts)>();
        GameEventBus.OnTrackingLostAt += (id, ts) => lostEvents.Add((id, ts));

        uint area = 800u;
        MalletState left1 = tracker.ProcessLeftSampleForTesting(300u * area, 200u * area, area, 100.0);
        MalletState right1 = tracker.ProcessRightSampleForTesting(900u * area, 400u * area, area, 100.0);
        Assert.That(left1.Confidence, Is.GreaterThan(0f));
        Assert.That(right1.Confidence, Is.GreaterThan(0f));
        Assert.That(tracker.HasActiveRoiForTesting(0), Is.True);
        Assert.That(tracker.HasActiveRoiForTesting(1), Is.True);

        // Calibrating R (malletId == 1) must clear R's ROI and filter while leaving L untouched.
        tracker.ApplyColorCalibration(1, new Vector3(0.20f, 0.35f, 0.30f), new Vector3(0.40f, 1.0f, 1.0f));
        Assert.That(tracker.HasActiveRoiForTesting(1), Is.False, "R ROI must be cleared immediately after color pick.");
        Assert.That(tracker.HasActiveRoiForTesting(0), Is.True, "L ROI must remain intact when only R is calibrated.");
        Assert.That(tracker.BuildRoiVector(1, 116.0, 1280, 720).w, Is.EqualTo(0f),
            "Cleared R ROI must force Full-Frame search on the next dispatch.");
        Assert.That(lostEvents, Does.Contain((1, 100.0)));

        // First sample after R reset must start cleanly with zero velocity (no stale filter momentum).
        MalletState rightReacquired = tracker.ProcessRightSampleForTesting(500u * area, 300u * area, area, 133.0);
        Assert.That(rightReacquired.Confidence, Is.GreaterThan(0f));
        Assert.That(rightReacquired.Velocity, Is.EqualTo(Vector3.zero));
        Assert.That(tracker.HasActiveRoiForTesting(1), Is.True);
    }

    [Test]
    public void RoiDeadlockEscapeDetectsBackgroundFloodAndPeakClusterExcludesLeftMallet()
    {
        // ROI radius = 160px => area ~= 80,425px; 35% flood threshold ~= 28,149px.
        Assert.That(GpuMalletTracker.IsRoiFlooded(5000u, 160f, 0.35f), Is.False);
        Assert.That(GpuMalletTracker.IsRoiFlooded(30000u, 160f, 0.35f), Is.True,
            "ROI matching >35% of its area must trigger anti-deadlock escape to Full-Frame.");

        // Build a synthetic 16x9 full-frame grid buffer with:
        // - Left mallet cluster near cell (2, 2) => pixel ~(200, 200)
        // - Right mallet cluster near cell (12, 6) => pixel ~(1000, 520)
        // - Scattered background noise across other cells
        var grid = new Unity.Collections.NativeArray<uint>(GpuMalletTracker.ClusterBufferCount, Unity.Collections.Allocator.Temp);
        try
        {
            int rightOffset = GpuMalletTracker.OffsetRightFullGrid;
            // Strong false-positive right pixels sitting right on top of Left mallet at (200, 200) -> cell (2, 2)
            int leftCellIdx = rightOffset + (2 * GpuMalletTracker.FullGridCols + 2) * 4;
            grid[leftCellIdx + 0] = 200u * 600u;
            grid[leftCellIdx + 1] = 200u * 600u;
            grid[leftCellIdx + 2] = 600u;
            grid[leftCellIdx + 3] = 300u;

            // True Right mallet cluster at (1000, 520) -> cell (12, 6)
            int rightCellIdx = rightOffset + (6 * GpuMalletTracker.FullGridCols + 12) * 4;
            grid[rightCellIdx + 0] = 1000u * 400u;
            grid[rightCellIdx + 1] = 520u * 400u;
            grid[rightCellIdx + 2] = 400u;
            grid[rightCellIdx + 3] = 200u;

            // Sparse background noise at (640, 40) -> cell (8, 0)
            int noiseIdx = rightOffset + (0 * GpuMalletTracker.FullGridCols + 8) * 4;
            grid[noiseIdx + 0] = 640u * 40u;
            grid[noiseIdx + 1] = 40u * 40u;
            grid[noiseIdx + 2] = 40u;
            grid[noiseIdx + 3] = 40u;

            bool found = GpuMalletTracker.TryExtractPeakCluster(
                grid,
                rightOffset,
                GpuMalletTracker.FullGridCols,
                GpuMalletTracker.FullGridRows,
                0f,
                0f,
                1280f,
                720f,
                hasExclusion: true,
                exclusionCenter: new Vector2(200f, 200f),
                exclusionRadius: 60f,
                out Vector2 rightCentroid,
                out uint rightCount);

            Assert.That(found, Is.True);
            Assert.That(rightCount, Is.EqualTo(200u));
            Assert.That(rightCentroid.x, Is.EqualTo(1000f).Within(1.0f));
            Assert.That(rightCentroid.y, Is.EqualTo(520f).Within(1.0f));
        }
        finally
        {
            grid.Dispose();
        }
    }

    [Test]
    public void DynamicRoiPredictsForwardAndExpandsWithVelocity()
    {
        tracker.roiSearchRadiusPixels = 160f;
        tracker.roiMaxSearchRadiusPixels = 320f;
        tracker.roiVelocityExpansionFactor = 0.1f;

        uint area = 800u;
        tracker.ProcessRightSampleForTesting(500u * area, 300u * area, area, 100.0);
        tracker.ForceRoiStateForTesting(1, new Vector2(500f, 300f), new Vector2(1000f, 0f));

        Vector4 roi = tracker.BuildRoiVector(1, 130.0, 1280, 720);
        Assert.That(roi.w, Is.EqualTo(1.0f));
        Assert.That(roi.x, Is.GreaterThan(520f), "ROI center must predict forward along pixel velocity.");
        Assert.That(roi.z, Is.EqualTo(260f).Within(1.0f), "ROI radius must expand with speed.");
    }

    [Test]
    public void ResolveTextureStartsAtTopDefaultsToFalseSoBottomUpWebCamMapsUpwardMotionUp()
    {
        Assert.That(GpuMalletTracker.ResolveTextureStartsAtTop(false), Is.False,
            "Unity WebCamTexture stores row 0 at bottom even on DX11; TextureStartsAtTop must default to false.");
        Assert.That(GpuMalletTracker.ResolveTextureStartsAtTop(true), Is.True,
            "Inspector override must flip vertical polarity when enabled.");

        // Bottom-up rawY increases when the mallet moves UP: rawY=100 (low) -> rawY=600 (high) in 720p.
        // With TextureStartsAtTop=false, topY = 719 - rawY: 619 (low) -> 119 (high), so world Y must increase.
        uint area = 600u;
        uint lowTopY = 719u - 100u;
        uint highTopY = 719u - 600u;
        MalletState lowState = tracker.ProcessLeftSampleForTesting(640u * area, lowTopY * area, area, 100.0);
        MalletState highState = tracker.ProcessLeftSampleForTesting(640u * area, highTopY * area, area, 133.0);

        Assert.That(highState.Position.y, Is.GreaterThan(lowState.Position.y),
            "Moving the mallet upward in WebCamTexture must increase world Y.");
    }

    [Test]
    public void ComputeShaderCopyPrevFrameMatchesInputOrientationWithZeroFakeMotion()
    {
        if (!SystemInfo.supportsComputeShaders)
        {
            Assert.Ignore("Compute shaders are not supported on this test runner.");
        }

        var shader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
            "Assets/Tracking/Shaders/MalletTracker.compute");
        Assert.That(shader, Is.Not.Null);
        Assert.That(shader.HasKernel("CSTrackCluster"), Is.True);
        Assert.That(shader.HasKernel("CSCopyPrevFrame"), Is.True);

        const int width = 64;
        const int height = 64;
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var prevRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
        {
            useMipMap = false,
            autoGenerateMips = false,
            enableRandomWrite = true,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        prevRt.Create();
        var clusterBuffer = new ComputeBuffer(GpuMalletTracker.ClusterBufferCount, sizeof(uint));
        try
        {
            // Place a green target in the TOP half of a bottom-up Unity texture (texY = 44..59 -> topY = 4..19).
            var pixels = new Color32[width * height];
            for (int texY = 44; texY < 60; texY++)
            {
                for (int x = 10; x < 26; x++)
                {
                    pixels[texY * width + x] = new Color32(40, 235, 40, 255);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, false);

            int copyKernel = shader.FindKernel("CSCopyPrevFrame");
            shader.SetTexture(copyKernel, "InputTexture", tex);
            shader.SetTexture(copyKernel, "PrevTextureOut", prevRt);
            shader.Dispatch(copyKernel, width / 8, height / 8, 1);

            int clusterKernel = shader.FindKernel("CSTrackCluster");
            clusterBuffer.SetData(new uint[GpuMalletTracker.ClusterBufferCount]);
            shader.SetTexture(clusterKernel, "InputTexture", tex);
            shader.SetTexture(clusterKernel, "PrevTexture", prevRt);
            shader.SetInt("HasPrevFrame", 1);
            shader.SetVector("LeftLowerHSV", new Vector3(0.8f, 0.4f, 0.4f));
            shader.SetVector("LeftUpperHSV", new Vector3(0.95f, 1.0f, 1.0f));
            shader.SetVector("RightLowerHSV", new Vector3(0.25f, 0.4f, 0.4f));
            shader.SetVector("RightUpperHSV", new Vector3(0.4f, 1.0f, 1.0f));
            shader.SetInt("ClockwiseRotation", 0);
            shader.SetInt("VerticallyMirrored", 0);
            shader.SetInt("TextureStartsAtTop", GpuMalletTracker.ResolveTextureStartsAtTop(false) ? 1 : 0);
            shader.SetInt("ConvertLinearToSrgb", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
            shader.SetVector("LeftRoi", Vector4.zero);
            shader.SetVector("RightRoi", Vector4.zero);
            shader.SetVector("LeftExclusion", Vector4.zero);
            shader.SetBuffer(clusterKernel, "ClusterBuffer", clusterBuffer);
            shader.Dispatch(clusterKernel, width / 8, height / 8, 1);

            var data = new uint[GpuMalletTracker.ClusterBufferCount];
            clusterBuffer.GetData(data);

            Assert.That(data[5], Is.EqualTo(256u), "Right full raw pixel count must match 16x16 block.");
            Assert.That(data[13], Is.EqualTo(0u),
                "Identical frame copied via CSCopyPrevFrame must produce 0 moving pixels (no DX11 Blit Y-flip).");
            float centroidY = data[4] / (float)data[5];
            Assert.That(centroidY, Is.EqualTo(11.5f).Within(0.1f),
                "Top-half target in bottom-up texture must map to top-down Y = 11.5.");
        }
        finally
        {
            clusterBuffer.Release();
            prevRt.Release();
            UnityEngine.Object.DestroyImmediate(prevRt);
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
