using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class TrackingAccuracyImprovementsTests
{
    [TearDown]
    public void TearDown()
    {
        typeof(GameEventBus).GetMethod("ResetCameraInput",
            BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    [Test]
    public void MarkerPoseStabilizerFiltersSingleFrameOutlierAndConverges()
    {
        var stabilizer = new LiveMarkerAxes.MarkerPoseStabilizer();
        for (int i = 0; i < 4; i++)
        {
            LiveMarkerAxes.Observation obs = CreateObservation(new Vector3(0.10f, -0.05f, 0.80f), i * 0.1, 0.4f);
            LiveMarkerAxes.Observation stabilized = stabilizer.PushAndStabilize(obs, i * 0.1);
            Assert.That(stabilized.Origin.z, Is.EqualTo(0.80f).Within(0.001f));
        }

        // Single-frame 8 cm outlier spike must be rejected by the sliding median.
        LiveMarkerAxes.Observation outlier = CreateObservation(new Vector3(0.18f, -0.05f, 0.88f), 0.4, 1.2f);
        LiveMarkerAxes.Observation afterOutlier = stabilizer.PushAndStabilize(outlier, 0.4);
        Assert.That(afterOutlier.Origin.x, Is.EqualTo(0.10f).Within(0.001f));
        Assert.That(afterOutlier.Origin.z, Is.EqualTo(0.80f).Within(0.001f));
        Assert.That(stabilizer.Count, Is.EqualTo(5));
        Assert.That(stabilizer.LatestReprojectionErrorPx, Is.EqualTo(1.2f).Within(0.001f));
    }

    [Test]
    public void MarkerPoseStabilizerResetsWindowOnLargeIntentionalMove()
    {
        var stabilizer = new LiveMarkerAxes.MarkerPoseStabilizer();
        for (int i = 0; i < 5; i++)
        {
            stabilizer.PushAndStabilize(CreateObservation(new Vector3(0.0f, 0.0f, 0.80f), i * 0.1, 0.5f), i * 0.1);
        }
        Assert.That(stabilizer.Count, Is.EqualTo(5));

        // Moving > 15 cm resets the sliding window so the instrument snaps to the new position immediately.
        LiveMarkerAxes.Observation moved = CreateObservation(new Vector3(0.30f, 0.0f, 0.80f), 0.5, 0.5f);
        LiveMarkerAxes.Observation result = stabilizer.PushAndStabilize(moved, 0.5);
        Assert.That(stabilizer.Count, Is.EqualTo(1));
        Assert.That(result.Origin.x, Is.EqualTo(0.30f).Within(0.001f));
    }

    [Test]
    public void ColorPickerComputesHsvThresholdsForNeonYellowGreenAndRedWrapAround()
    {
        // Neon yellow-green pixels similar to the user's mallet wrap (low-mid saturation).
        var yellowGreen = new[]
        {
            new Color32(190, 235, 115, 255),
            new Color32(180, 230, 100, 255),
            new Color32(205, 240, 130, 255),
            new Color32(175, 225, 95, 255),
        };
        Assert.That(MalletColorPickerController.TryComputeHsvThresholdFromColors(
            yellowGreen, out Vector3 lowerGreen, out Vector3 upperGreen), Is.True);
        Assert.That(lowerGreen.x, Is.LessThan(0.23f));
        Assert.That(upperGreen.x, Is.GreaterThan(0.28f));
        Assert.That(lowerGreen.y, Is.LessThan(0.40f));

        // Red hues straddling 0/1 wrap-around (H ~ 0.97 and H ~ 0.03) must produce lowerH > upperH.
        var wrapRed = new[]
        {
            new Color32(230, 30, 50, 255),
            new Color32(230, 45, 30, 255),
            new Color32(220, 25, 45, 255),
            new Color32(225, 40, 25, 255),
        };
        Assert.That(MalletColorPickerController.TryComputeHsvThresholdFromColors(
            wrapRed, out Vector3 lowerRed, out Vector3 upperRed), Is.True);
        Assert.That(lowerRed.x, Is.GreaterThan(upperRed.x),
            "Hue range wrapping across 0/1 must yield lower.x > upper.x for MalletTracker.compute.");
    }

    [Test]
    public void ColorPickerPublishesCalibrationAndResetThroughEventBus()
    {
        int updatedMallet = -1;
        Vector3 updatedLower = default;
        Vector3 updatedUpper = default;
        int resetCount = 0;

        GameEventBus.OnMalletColorCalibrationUpdated += (id, l, u) =>
        {
            updatedMallet = id;
            updatedLower = l;
            updatedUpper = u;
        };
        GameEventBus.OnMalletColorCalibrationReset += () => resetCount++;

        GameEventBus.PublishMalletColorCalibration(1, new Vector3(0.18f, 0.25f, 0.25f), new Vector3(0.42f, 1.0f, 1.0f));
        Assert.That(updatedMallet, Is.EqualTo(1));
        Assert.That(updatedLower, Is.EqualTo(new Vector3(0.18f, 0.25f, 0.25f)));
        Assert.That(updatedUpper, Is.EqualTo(new Vector3(0.42f, 1.0f, 1.0f)));

        var host = new GameObject("ColorPickerTestHost");
        try
        {
            var picker = host.AddComponent<MalletColorPickerController>();
            picker.PersistCalibration = false;
            picker.ResetColorsToDefault();
            Assert.That(resetCount, Is.EqualTo(1));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    [TestCase(0.2f, 0.8f, false, 0, false, 0.2f, 0.8f)]
    [TestCase(0.2f, 0.8f, true, 0, false, 0.8f, 0.8f)]
    [TestCase(0.2f, 0.8f, false, 0, true, 0.2f, 0.2f)]
    [TestCase(1.0f, 1.0f, false, 90, false, 0.0f, 1.0f)]
    [TestCase(0.0f, 0.0f, false, 270, false, 0.0f, 1.0f)]
    [TestCase(0.25f, 0.75f, false, 180, false, 0.75f, 0.25f)]
    [TestCase(0.25f, 0.75f, true, 90, true, 0.25f, 0.25f)]
    public void ColorPickerInverseMapsViewportToTextureUvAcrossRotationsAndMirrors(
        float viewportU,
        float viewportV,
        bool horizontalMirrored,
        int clockwiseRotation,
        bool verticallyMirrored,
        float expectedTexU,
        float expectedTexV)
    {
        bool ok = MalletColorPickerController.TryMapViewportToTextureUv(
            viewportU,
            viewportV,
            horizontalMirrored,
            clockwiseRotation,
            verticallyMirrored,
            out float texU,
            out float texV);

        Assert.That(ok, Is.True);
        Assert.That(texU, Is.EqualTo(expectedTexU).Within(0.001f));
        Assert.That(texV, Is.EqualTo(expectedTexV).Within(0.001f));
    }

    [Test]
    public void ColorPickerOutlierFilterRemovesLowSaturationBackgroundAroundThinTip()
    {
        // 3x3 core is vivid green mallet tip; outer ring has many gray/beige background pixels.
        var core = new Color32[9];
        for (int i = 0; i < core.Length; i++)
        {
            core[i] = new Color32(45, 220, 60, 255);
        }

        var patch = new Color32[49];
        for (int i = 0; i < 12; i++)
        {
            patch[i] = new Color32(45, 220, 60, 255);
        }
        for (int i = 12; i < patch.Length; i++)
        {
            patch[i] = new Color32(215, 205, 195, 255); // low-saturation warm desk/wall background
        }

        Color32[] filtered = MalletColorPickerController.FilterOutlierColors(patch, core);
        Assert.That(filtered.Length, Is.EqualTo(12));
        Assert.That(MalletColorPickerController.TryComputeHsvThresholdFromColors(
            filtered, out Vector3 lower, out Vector3 upper), Is.True);
        Assert.That(lower.y, Is.GreaterThan(0.50f),
            "Filtered mallet tip must not have its saturation floor dragged down by gray background.");
        Assert.That(lower.x, Is.GreaterThan(0.25f));
        Assert.That(upper.x, Is.LessThan(0.45f));
    }

    [Test]
    public void CameraDeviceSelectorPrioritizesDroidCamAndFallsBackWhenSavedDeviceOffline()
    {
        Assert.That(CameraDeviceSelector.ScoreDeviceName("DroidCam Video"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("DroidCam Source 2")));
        Assert.That(CameraDeviceSelector.ScoreDeviceName("DroidCam Source 2"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("DroidCam")));
        Assert.That(CameraDeviceSelector.ScoreDeviceName("DroidCam"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("Iriun Webcam")));
        Assert.That(CameraDeviceSelector.ScoreDeviceName("Iriun Webcam"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("EpocCam Camera")));
        Assert.That(CameraDeviceSelector.ScoreDeviceName("EpocCam Camera"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("Camo Studio")));
        Assert.That(CameraDeviceSelector.ScoreDeviceName("Camo Studio"),
            Is.GreaterThan(CameraDeviceSelector.ScoreDeviceName("Integrated Webcam")));
    }

    [Test]
    public void NestedOverlayCanvasesStretchFullScreenWithSafeAreaAndNonOverlappingPills()
    {
        var root = new GameObject("RootCanvas", typeof(RectTransform), typeof(Canvas));
        try
        {
            var admin = root.AddComponent<MainAdminPanel>();
            var hud = root.AddComponent<TrackingStatusHud>();
            admin.SetVisible(true);
            typeof(TrackingStatusHud).GetMethod("EnsureUiBuilt", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(hud, null);

            var adminCanvasRect = root.transform.Find("AdminPanelCanvas") as RectTransform;
            var adminSafeArea = root.transform.Find("AdminPanelCanvas/SafeArea") as RectTransform;
            var adminPanelRect = root.transform.Find("AdminPanelCanvas/SafeArea/AdminPanel") as RectTransform;
            Assert.That(adminCanvasRect, Is.Not.Null);
            Assert.That(adminSafeArea, Is.Not.Null);
            Assert.That(adminPanelRect, Is.Not.Null);
            Assert.That(adminCanvasRect.anchorMin, Is.EqualTo(Vector2.zero));
            Assert.That(adminCanvasRect.anchorMax, Is.EqualTo(Vector2.one));
            Assert.That(adminCanvasRect.offsetMin, Is.EqualTo(Vector2.zero));
            Assert.That(adminCanvasRect.offsetMax, Is.EqualTo(Vector2.zero));

            var hudCanvasRect = root.transform.Find("TrackingStatusCanvas") as RectTransform;
            var leftPill = root.transform.Find("TrackingStatusCanvas/SafeArea/LeftMalletPill") as RectTransform;
            var rightPill = root.transform.Find("TrackingStatusCanvas/SafeArea/RightMalletPill") as RectTransform;
            Assert.That(hudCanvasRect, Is.Not.Null);
            Assert.That(leftPill, Is.Not.Null);
            Assert.That(rightPill, Is.Not.Null);
            Assert.That(hudCanvasRect.anchorMin, Is.EqualTo(Vector2.zero));
            Assert.That(hudCanvasRect.anchorMax, Is.EqualTo(Vector2.one));
            Assert.That(leftPill.anchoredPosition.y, Is.LessThanOrEqualTo(-90f),
                "Status pills must sit below AdminColorBar so they never overlap in Admin mode.");
            Assert.That(rightPill.anchoredPosition.y, Is.LessThanOrEqualTo(-90f));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static LiveMarkerAxes.Observation CreateObservation(Vector3 origin, double _, float reprojError)
    {
        var obs = new LiveMarkerAxes.Observation
        {
            FrameSize = new Vector2Int(1280, 720),
            Origin = origin,
            HeadDirection = Vector3.right,
            TableNormal = Vector3.up,
            Intrinsics = new Vector4(917f, 920f, 635f, 336f),
            ReprojectionErrorPx = reprojError
        };
        for (int i = 0; i < obs.Points.Length; i++)
        {
            obs.Points[i] = new Vector2(0.5f + 0.05f * i, 0.5f);
        }
        return obs;
    }
}
