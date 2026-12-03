using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

public sealed class JangguPlacementTests
{
    private const string ScenePath = "Assets/Presentation/Scenes/JangguPlacementPreview.unity";
    private const string LiveScenePath = "Assets/Presentation/Scenes/JangguPlacementLive.unity";
    private const string PrefabPath = "Assets/Presentation/Prefabs/Janggu.prefab";

    [UnityTest]
    public IEnumerator CalibratedFrameDrawsThreeAxesAndStopClearsThem()
    {
        if (!File.Exists("Library/MarkerPython/Scripts/python.exe"))
            Assert.Ignore("Requires the Windows Editor marker worker environment.");
        EditorSceneManager.OpenScene(LiveScenePath);
        GameObject.Find("PrimaryCameraInput").SetActive(false);
        yield return new EnterPlayMode();
        var state = new CameraInputStateData { CameraId = "primary", DeviceName = "USB Test Camera",
            SessionId = System.Guid.NewGuid(), State = CameraInputState.Streaming, ChangedAtMs = 1 };
        GameEventBus.PublishCameraInputState(state);
        var texture = CreateMarkerFrame();
        var axes = Object.FindFirstObjectByType<LiveMarkerAxes>(FindObjectsInactive.Include);
        Assert.That(axes, Is.Not.Null);
        double deadline = Time.realtimeSinceStartupAsDouble + 12;
        Mesh mesh = null;
        long seq = 0;
        while (Time.realtimeSinceStartupAsDouble < deadline)
        {
            GameEventBus.PublishCameraFrame(new CameraFrameData { CameraId = state.CameraId,
                SessionId = state.SessionId, FrameSequence = ++seq, ReceivedAtMs = 1 + seq, Texture = texture });
            yield return null;
            Canvas.ForceUpdateCanvases();
            mesh = axes.canvasRenderer.GetMesh();
            if (mesh != null && mesh.vertexCount == 12) break;
        }
        Assert.That(mesh, Is.Not.Null);
        Assert.That(mesh.vertexCount, Is.EqualTo(12));
        var instrument = Object.FindFirstObjectByType<MarkerInstrumentImage>();
        Assert.That(instrument.isActiveAndEnabled, Is.True);
        AssertVisibleModelOnTransparentBackground((RenderTexture)instrument.mainTexture);
        var model = GameObject.Find("Janggu(Clone)");
        AssertModelAligned(model);
        var confirm = GameObject.Find("ConfirmPlacement").GetComponent<Button>();
        // GPU readback above may outlast the observation. Wait for a fresh preview.
        deadline = Time.realtimeSinceStartupAsDouble + 12;
        while (!axes.CanConfirm && Time.realtimeSinceStartupAsDouble < deadline)
        {
            GameEventBus.PublishCameraFrame(new CameraFrameData { CameraId = state.CameraId,
                SessionId = state.SessionId, FrameSequence = ++seq, ReceivedAtMs = 1 + seq, Texture = texture });
            yield return null;
        }
        Assert.That(axes.CanConfirm, Is.True);
        confirm.onClick.Invoke();
        Assert.That(axes.PlacementConfirmed, Is.True);
        var position = model.transform.position;
        var rotation = model.transform.rotation;
        texture.SetPixels32(Enumerable.Repeat((Color32)Color.white, texture.width * texture.height).ToArray());
        texture.Apply();
        GameEventBus.PublishCameraFrame(new CameraFrameData { CameraId = state.CameraId,
            SessionId = state.SessionId, FrameSequence = ++seq, ReceivedAtMs = 1 + seq, Texture = texture });
        yield return new WaitForSecondsRealtime(.6f);
        Assert.That(instrument.isActiveAndEnabled && model.activeSelf, Is.True);
        Assert.That(model.transform.position, Is.EqualTo(position));
        Assert.That(model.transform.rotation, Is.EqualTo(rotation));
        var controls = Object.FindFirstObjectByType<ScreenControlBar>().State;
        long runningVersion = VerifyLiveRun(controls, model, state.SessionId);
        LogAssert.Expect(LogType.Warning, "Marker axes require an upright input (0° rotation). Received 90°.");
        GameEventBus.PublishCameraFrame(new CameraFrameData
        {
            CameraId = state.CameraId, SessionId = state.SessionId, FrameSequence = ++seq,
            ReceivedAtMs = 1 + seq, Texture = texture, ClockwiseRotation = 90
        });
        Assert.That(Object.FindFirstObjectByType<CameraDisplayView>().Status, Is.EqualTo(CameraDisplayStatus.Streaming));
        Assert.That(axes.PlacementConfirmed || controls.IsRunning || GameEventBus.IsActiveContext(runningVersion), Is.False);
        state.State = CameraInputState.Stopped;
        state.ChangedAtMs = 2 + seq;
        GameEventBus.PublishCameraInputState(state);
        Assert.That(axes.isActiveAndEnabled, Is.False);
        Assert.That(controls.IsRunning, Is.False);
        Assert.That(GameEventBus.IsActiveContext(runningVersion), Is.False);
        Assert.That(axes.PlacementConfirmed, Is.False);
        Assert.That(model.activeSelf, Is.False);
        Assert.That(instrument.isActiveAndEnabled, Is.False);
        Object.Destroy(texture);
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator ConfiguredMarkerProfileUsesItsFrameSizeAndStopsWorkerOnDisable()
    {
        if (!File.Exists("Library/MarkerPython/Scripts/python.exe"))
            Assert.Ignore("Requires the Windows Editor marker worker environment.");

        const string deviceName = "USB Marker Camera";
        const string profileFile = "Library/MarkerPython/Test Marker 보정.json";
        const int width = 640, height = 480;
        File.WriteAllText(profileFile, @"{
            ""camera"": { ""frame_width_px"": 640, ""frame_height_px"": 480 },
            ""source"": ""USB 카메라 보정"",
            ""camera_matrix"": [[600, 0, 320], [0, 600, 240], [0, 0, 1]],
            ""distortion_coefficients"": [0, 0, 0, 0, 0],
            ""marker_side_m"": 0.096
        }");
        try
        {
            EditorSceneManager.OpenScene(LiveScenePath);
            GameObject.Find("PrimaryCameraInput").SetActive(false);
            var presenter = new SerializedObject(Object.FindFirstObjectByType<CameraFramePresenter>());
            presenter.FindProperty("markerCameraDeviceName").stringValue = deviceName;
            presenter.FindProperty("markerCalibrationProfilePath").stringValue = Path.GetFullPath(profileFile);
            presenter.ApplyModifiedPropertiesWithoutUndo();
            yield return new EnterPlayMode();

            var axes = Object.FindFirstObjectByType<LiveMarkerAxes>(FindObjectsInactive.Include);
            var overlay = Object.FindFirstObjectByType<MarkerInstrumentImage>(FindObjectsInactive.Include);
            var state = new CameraInputStateData
            {
                CameraId = "primary", DeviceName = deviceName, SessionId = System.Guid.NewGuid(),
                State = CameraInputState.Streaming, ChangedAtMs = 1
            };
            GameEventBus.PublishCameraInputState(state);
            var texture = CreateMarkerFrame(width, height);
            var frame = new CameraFrameData { CameraId = state.CameraId, SessionId = state.SessionId, Texture = texture };
            void PublishFrame()
            {
                frame.ReceivedAtMs = 2 + ++frame.FrameSequence;
                GameEventBus.PublishCameraFrame(frame);
            }

            var workerField = typeof(LiveMarkerAxes).GetField("worker", BindingFlags.Instance | BindingFlags.NonPublic);
            LogAssert.Expect(LogType.Warning, "Marker axes require camera 'USB Marker Camera'. Received 'Other Camera'.");
            axes.Submit(frame, "Other Camera");
            Assert.That(workerField.GetValue(axes), Is.Null);

            var wrongSize = Texture2D.whiteTexture;
            frame.Texture = wrongSize;
            LogAssert.Expect(LogType.Warning, $"Marker axes require 640x480 for the configured profile. "
                + $"Received {wrongSize.width}x{wrongSize.height}.");
            axes.Submit(frame, deviceName);
            Assert.That(workerField.GetValue(axes), Is.Null);

            frame.Texture = texture;
            double deadline = Time.realtimeSinceStartupAsDouble + 12;
            while (!axes.CanConfirm && Time.realtimeSinceStartupAsDouble < deadline)
            {
                PublishFrame();
                yield return null;
            }
            Assert.That(axes.CanConfirm, Is.True);
            Assert.That(overlay.mainTexture.width, Is.EqualTo(width));
            Assert.That(overlay.mainTexture.height, Is.EqualTo(height));

            var worker = (System.Diagnostics.Process)workerField.GetValue(axes);
            string interpreter = worker.StartInfo.FileName;
            using var observed = System.Diagnostics.Process.GetProcessById(worker.Id);
            Assert.That(Path.GetFullPath(observed.MainModule.FileName), Is.Not.EqualTo(
                Path.GetFullPath("Library/MarkerPython/Scripts/python.exe")).IgnoreCase,
                "Unity must own the interpreter process that reads the frames.");
            yield return new WaitForSecondsRealtime(.12f);
            PublishFrame();
            axes.enabled = false;
            Assert.That(workerField.GetValue(axes), Is.Null);
            deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (!observed.HasExited && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.That(observed.HasExited, Is.True);
            Assert.That(axes.CanConfirm, Is.False);

            // This process keeps both pipes open without ever replying to a frame.
            var stalled = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                interpreter, "-c \"import time; time.sleep(30)\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true
            });
            using var stalledObserver = System.Diagnostics.Process.GetProcessById(stalled.Id);
            workerField.SetValue(axes, stalled);
            LogAssert.Expect(LogType.Warning, "Marker axes unavailable: The marker worker stopped responding.");
            axes.enabled = true;
            deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!stalledObserver.HasExited && Time.realtimeSinceStartupAsDouble < deadline)
            {
                PublishFrame();
                yield return null;
            }
            Assert.That(stalledObserver.HasExited, Is.True, "A stalled interpreter must be terminated.");
            axes.enabled = false;
            axes.enabled = true;
            deadline = Time.realtimeSinceStartupAsDouble + 12;
            while (!axes.CanConfirm && Time.realtimeSinceStartupAsDouble < deadline)
            {
                PublishFrame();
                yield return null;
            }
            Assert.That(axes.CanConfirm, Is.True, "A new worker must resume detection after shutdown.");
            axes.enabled = false;

            // The worker reads the profile again on restart and rejects invalid content.
            File.WriteAllText(profileFile, "{}");
            LogAssert.Expect(LogType.Warning, new Regex("^Marker axes unavailable: "));
            axes.enabled = true;
            deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (workerField.GetValue(axes) == null && Time.realtimeSinceStartupAsDouble < deadline)
            {
                PublishFrame();
                if (workerField.GetValue(axes) == null) yield return null;
            }
            Assert.That(workerField.GetValue(axes), Is.Not.Null);
            while (workerField.GetValue(axes) != null && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.That(workerField.GetValue(axes), Is.Null);
            Object.Destroy(texture);
        }
        finally
        {
            File.Delete(profileFile);
        }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator LiveInstrumentSelectionReplacesModelAndRequiresRestart()
    {
        if (!File.Exists("Library/MarkerPython/Scripts/python.exe"))
            Assert.Ignore("Requires the Windows Editor marker worker environment.");
        EditorSceneManager.OpenScene(LiveScenePath);
        GameObject.Find("PrimaryCameraInput").SetActive(false);
        yield return new EnterPlayMode();

        var controls = Object.FindFirstObjectByType<ScreenControlBar>().State;
        var axes = Object.FindFirstObjectByType<LiveMarkerAxes>(FindObjectsInactive.Include);
        var overlay = Object.FindFirstObjectByType<MarkerInstrumentImage>(FindObjectsInactive.Include);
        Assert.That(overlay, Is.Not.Null);
        var receivedHits = new List<HitEvent>();
        var proposedContexts = new List<PlayContextSnapshot>();
        GameEventBus.OnValidHit += receivedHits.Add;
        GameEventBus.OnPlayContextProposed += proposedContexts.Add;
        GameEventBus.OnPlayContextProposed += context => GameEventBus.ReportTrackingContext(context.Version, true);
        var state = new CameraInputStateData { CameraId = "primary", DeviceName = "DroidCam Video",
            SessionId = System.Guid.NewGuid(), State = CameraInputState.Streaming, ChangedAtMs = 1 };
        GameEventBus.PublishCameraInputState(state);
        var texture = CreateMarkerFrame();
        long sequence = 0;
        long stoppedVersion = 0;
        GameObject previous = null;
        RenderTexture projectionTexture = null;
        foreach (var (selection, cloneName, regionPrefix) in new[] { (ScreenInstrument.Janggu, "Janggu(Clone)", "janggu"),
            (ScreenInstrument.Buk, "Buk(Clone)", "buk"), (ScreenInstrument.Janggu, "Janggu(Clone)", "janggu") })
        {
            if (controls.IsRunning)
            {
                stoppedVersion = GameEventBus.ContextVersion;
                SwitchFromPlaying(controls, selection, axes, previous, stoppedVersion);
            }
            else controls.SelectInstrument(selection);
            if (previous != null)
            {
                Assert.That(previous.activeSelf, Is.False);
                Assert.That(overlay.enabled, Is.False);
                Assert.That(axes.PlacementConfirmed, Is.False);
                Assert.That(controls.IsRunning, Is.False);
                Assert.That(GameEventBus.IsActiveContext(stoppedVersion), Is.False);
            }

            double deadline = Time.realtimeSinceStartupAsDouble + 12;
            while (!axes.PlacementConfirmed && Time.realtimeSinceStartupAsDouble < deadline)
            {
                if (axes.CanConfirm)
                {
                    long versionBeforeConfirming = GameEventBus.ContextVersion;
                    controls.ToggleRun();
                    Assert.That(controls.IsRunning, Is.False);
                    Assert.That(GameEventBus.ContextVersion, Is.EqualTo(versionBeforeConfirming));
                    axes.TogglePlacement();
                    if (axes.PlacementConfirmed) break;
                }
                GameEventBus.PublishCameraFrame(new CameraFrameData { CameraId = state.CameraId,
                    SessionId = state.SessionId, FrameSequence = ++sequence, ReceivedAtMs = 1 + sequence, Texture = texture });
                yield return null;
            }

            Assert.That(axes.PlacementConfirmed, Is.True, cloneName);
            var model = GameObject.Find(cloneName);
            Assert.That(model, Is.Not.Null);
            Assert.That(previous == null, Is.True, "The previous model must be destroyed.");
            Assert.That(model.transform.parent.childCount, Is.EqualTo(1));
            AssertModelAligned(model);

            Assert.That(controls.IsRunning, Is.False);
            if (projectionTexture == null) projectionTexture = (RenderTexture)overlay.mainTexture;
            Assert.That(overlay.mainTexture, Is.SameAs(projectionTexture));
            AssertVisibleModelOnTransparentBackground(projectionTexture);

            if (selection == ScreenInstrument.Buk)
            {
                var head = model.GetComponentsInChildren<MeshFilter>().Single(mesh => mesh.name == "Head_B_Inner");
                Mesh mesh = head.sharedMesh;
                head.sharedMesh = null;
                controls.ToggleRun();
                Assert.That(controls.Message, Does.Contain("가죽 타격면"));
                AssertFailedRunReleasedContext(controls, proposedContexts.Last().Version);
                Assert.That(axes.PlacementConfirmed, Is.True);
                Assert.That(model.transform.Find("Head_A_Inner Strike Surface"), Is.Null);
                head.sharedMesh = mesh;
            }

            controls.ToggleRun();
            Assert.That(controls.IsRunning, Is.True);
            var context = proposedContexts.Last();
            Assert.That(context.Instrument, Is.EqualTo((InstrumentType)selection));
            Assert.That(context.Model, Is.SameAs(model.transform));
            Assert.That(context.Session, Is.EqualTo(state.SessionId));
            var heads = model.GetComponentsInChildren<MeshRenderer>();
            Vector3 a = heads.Single(mesh => mesh.name == "Head_A_Inner").bounds.center;
            Vector3 b = heads.Single(mesh => mesh.name == "Head_B_Inner").bounds.center;
            Assert.That(context.StrikePlane.GetDistanceToPoint((a + b) * .5f), Is.EqualTo(0).Within(.001f));

            controls.SelectInstrument(selection);
            Assert.That(controls.IsRunning && axes.PlacementConfirmed, Is.True);
            Assert.That(GameEventBus.IsActiveContext(context.Version), Is.True);
            receivedHits.Clear();
            for (byte side = 0; side < 2; side++)
            {
                string head = side == 0 ? "A" : "B";
                var surface = model.transform.Find($"Head_{head}_Inner Strike Surface");
                Assert.That(surface, Is.Not.Null);
                if (stoppedVersion > 0)
                {
                    SendMalletCrossing(surface, stoppedVersion, side);
                    Assert.That(receivedHits.Count, Is.EqualTo(side));
                }
                SendMalletCrossing(surface, context.Version, side);
                Assert.That(receivedHits.Count, Is.EqualTo(side + 1));
                Assert.That(receivedHits.Last().InstrumentId,
                    Is.EqualTo($"{regionPrefix}_head_{(side == 0 ? "a" : "b")}_inner"));
            }
            previous = model;
        }

        controls.ToggleRun();
        Assert.That(axes.PlacementConfirmed, Is.True);
        previous.SetActive(false);
        controls.ToggleRun();
        Assert.That(controls.Message, Does.Contain("악기 모델"));
        Assert.That(controls.IsRunning || controls.IsPending || axes.PlacementConfirmed, Is.False);

        Object.Destroy(texture);
        yield return new ExitPlayMode();
    }

    private static void SwitchFromPlaying(ScreenControlState controls, ScreenInstrument selection,
        LiveMarkerAxes axes, GameObject model, long stoppedVersion)
    {
        bool invalidated = false;
        int stopNotifications = 0;
        void OnContextChanged(long version)
        {
            Assert.That(version, Is.GreaterThan(stoppedVersion));
            Assert.That(GameEventBus.IsActiveContext(stoppedVersion), Is.False);
            invalidated = true;
        }
        void OnRunningChanged(bool running)
        {
            Assert.That(running, Is.False);
            Assert.That(invalidated, Is.True);
            Assert.That(axes.PlacementConfirmed && model.activeSelf, Is.True);
            stopNotifications++;
        }

        GameEventBus.OnContextVersionChanged += OnContextChanged;
        GameEventBus.OnSessionRunningChanged += OnRunningChanged;
        try { controls.SelectInstrument(selection); }
        finally
        {
            GameEventBus.OnContextVersionChanged -= OnContextChanged;
            GameEventBus.OnSessionRunningChanged -= OnRunningChanged;
        }
        Assert.That(stopNotifications, Is.EqualTo(1));
    }

    private static Texture2D CreateMarkerFrame(int width = 1280, int height = 720)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var pixels = Enumerable.Repeat((Color32)Color.white, width * height).ToArray();
        int left = width / 2 - 40, top = height / 2 - 60;
        string[] cells = { "000000", "010110", "001010", "000110", "000100", "000000" };
        for (int y = 0; y < 72; y++)
            for (int x = 0; x < 72; x++)
                if (cells[y / 12][x / 12] == '0') pixels[(height - 1 - top - y) * width + left + x] = Color.black;
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    private static void AssertModelAligned(GameObject model)
    {
        var meshes = model.GetComponentsInChildren<MeshRenderer>();
        Vector3 a = meshes.Single(r => r.name == "Head_A_Inner").bounds.center;
        Vector3 b = meshes.Single(r => r.name == "Head_B_Inner").bounds.center;
        Assert.That(Vector3.Dot((a - b).normalized, Vector3.up), Is.GreaterThan(.9f));
        Assert.That(meshes.Max(r => r.bounds.max.z), Is.EqualTo(.096f * 917f / 72).Within(.06f));
    }

    private static long VerifyLiveRun(ScreenControlState controls, GameObject model, System.Guid sessionId)
    {
        var attempts = new List<PlayContextSnapshot>();
        GameEventBus.OnPlayContextProposed += attempts.Add;
        try { controls.ToggleRun(); }
        finally { GameEventBus.OnPlayContextProposed -= attempts.Add; }
        Assert.That(controls.Message, Does.Contain("채 추적 카메라"));
        AssertFailedRunReleasedContext(controls, attempts.Single().Version);
        GameEventBus.OnPlayContextProposed += context =>
        {
            Assert.That(context.Model, Is.EqualTo(model.transform));
            Assert.That(context.Session, Is.EqualTo(sessionId));
            Assert.That(context.TryProjectTip(new Vector2(635, 335), out var tip), Is.True);
            Assert.That(context.StrikePlane.GetDistanceToPoint(tip), Is.EqualTo(0).Within(.001));
            GameEventBus.ReportTrackingContext(context.Version, true);
        };
        controls.ToggleRun();
        Assert.That(controls.IsRunning, Is.True);
        Assert.That(GameEventBus.IsActiveContext(GameEventBus.ContextVersion), Is.True);
        Assert.That(model.transform.Find("Head_A_Inner Strike Surface"), Is.Not.Null);
        Assert.That(model.transform.Find("Head_B_Inner Strike Surface"), Is.Not.Null);
        long runningVersion = GameEventBus.ContextVersion;
        string struck = null;
        GameEventBus.OnValidHit += hit => struck = hit.InstrumentId;
        for (byte side = 0; side < 2; side++)
        {
            string head = side == 0 ? "A" : "B";
            var surface = model.transform.Find($"Head_{head}_Inner Strike Surface");
            SendMalletCrossing(surface, runningVersion, side);
            Assert.That(struck, Is.EqualTo(side == 0 ? "janggu_head_a_inner" : "janggu_head_b_inner"));
        }
        return runningVersion;
    }

    private static void AssertFailedRunReleasedContext(ScreenControlState controls, long attemptedVersion)
    {
        Assert.That(controls.IsRunning || controls.IsPending || GameEventBus.IsContextActive, Is.False);
        Assert.That(GameEventBus.ContextVersion, Is.GreaterThan(attemptedVersion));
    }

    private static void SendMalletCrossing(Transform surface, long version, byte side)
    {
        var sample = new MalletState { ContextVersion = version, MalletId = side,
            Confidence = 1, TimestampMs = 100, Position = surface.position + surface.forward * .04f };
        GameEventBus.OnMalletsTracked.Invoke(sample, default);
        sample.TimestampMs += 20;
        sample.Position -= surface.forward * .08f;
        GameEventBus.OnMalletsTracked.Invoke(sample, default);
        sample.TimestampMs += 20;
        sample.Position += surface.forward * .08f;
        GameEventBus.OnMalletsTracked.Invoke(sample, default);
    }

    [UnityTest]
    public IEnumerator LiveSceneWaitsForPrimaryInputWithoutPreviewSources()
    {
        EditorSceneManager.OpenScene(LiveScenePath);
        Assert.That(Object.FindFirstObjectByType<CameraDisplayPreviewSource>(), Is.Null);
        Assert.That(Object.FindFirstObjectByType<MalletCursorPreviewSource>(), Is.Null);
        var input = GameObject.Find("PrimaryCameraInput");
        Assert.That(input, Is.Not.Null);
        // Supply the camera events in this test without opening a hardware device.
        input.SetActive(false);
        yield return new EnterPlayMode();
        yield return null;

        var display = Object.FindFirstObjectByType<CameraDisplayView>();
        var controls = display.GetComponent<ScreenControlBar>();
        var controlsCanvas = controls.transform.Find("ScreenControls").GetComponent<Canvas>();
        Assert.That(controlsCanvas.isRootCanvas, Is.False);
        Assert.That(controlsCanvas.GetComponent<CanvasScaler>(), Is.Null,
            "The nested controls canvas must inherit scaling from the camera display.");

        Canvas.ForceUpdateCanvases();
        var bottomBar = (RectTransform)controlsCanvas.transform.Find("SafeArea/BottomBar");
        // The UI can request a stop even when the live session is already idle.
        long idleVersion = GameEventBus.ContextVersion;
        controls.State.ReportRunning(true);
        var runButton = bottomBar.Find("RunStop").GetComponent<Button>();
        runButton.onClick.Invoke();
        Assert.That(controls.State.IsPending, Is.False);
        Assert.That(controls.State.IsRunning, Is.False);
        Assert.That(controls.State.Message, Is.Empty);
        Assert.That(runButton.interactable, Is.True);
        Assert.That(GameEventBus.ContextVersion, Is.EqualTo(idleVersion));
        var barCorners = new Vector3[4];
        bottomBar.GetWorldCorners(barCorners);
        Assert.That(barCorners[0].x, Is.EqualTo(Screen.safeArea.xMin).Within(1));
        Assert.That(barCorners[0].y, Is.EqualTo(Screen.safeArea.yMin).Within(1));
        Assert.That(barCorners[2].x, Is.EqualTo(Screen.safeArea.xMax).Within(1));

        Assert.That(display.IsAdminMode, Is.False);
        CameraDisplayPreviewPlayTests.AssertNoBottomUiOverlap(display, controls, expectAdminDiagnosticsVisible: false);
        controls.State.SetMode(ScreenMode.Administrator);
        Assert.That(display.IsAdminMode, Is.True);
        CameraDisplayPreviewPlayTests.AssertNoBottomUiOverlap(display, controls, expectAdminDiagnosticsVisible: true);
        controls.State.SetMode(ScreenMode.User);

        Assert.That(display.GetComponent<CameraFramePresenter>().isActiveAndEnabled, Is.True);
        Assert.That(display.Status, Is.EqualTo(CameraDisplayStatus.Waiting));
        var viewport = display.transform.Find("PreviewFrame/VideoViewport");
        Assert.That(viewport.Find("WaitingPlaceholder").gameObject.activeInHierarchy, Is.True);
        var state = new CameraInputStateData
        {
            CameraId = "primary", SessionId = System.Guid.NewGuid(),
            State = CameraInputState.Streaming, ChangedAtMs = 1
        };
        GameEventBus.PublishCameraInputState(state);
        GameEventBus.PublishCameraFrame(new CameraFrameData
        {
            CameraId = state.CameraId, SessionId = state.SessionId,
            Texture = Texture2D.whiteTexture, ReceivedAtMs = 2
        });
        yield return null;
        var image = viewport.Find("MirrorRoot/CameraImage").GetComponent<RawImage>();
        Assert.That(image.texture, Is.SameAs(Texture2D.whiteTexture));
        Assert.That(image.isActiveAndEnabled, Is.True);
        Assert.That(viewport.Find("MirrorRoot/InstrumentImage"), Is.Null);
        Assert.That(Object.FindFirstObjectByType<InstrumentPlacementControls>(), Is.Null);
        Assert.That(GameObject.Find("Janggu"), Is.Null);
        yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(ScenePath);
    }

    [Test]
    public void SceneReusesJangguPrefabAndKeepsWorldPoseOutsideMirror()
    {
        EditorSceneManager.OpenScene(ScenePath);
        var controls = Object.FindFirstObjectByType<InstrumentPlacementControls>();
        var renderer = Object.FindFirstObjectByType<InstrumentPreviewRenderer>(FindObjectsInactive.Include);
        var display = Object.FindFirstObjectByType<CameraDisplayView>();
        Assert.That(controls, Is.Not.Null);
        Assert.That(renderer, Is.Not.Null);
        Assert.That(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(controls.Instrument.gameObject),
            Is.EqualTo(PrefabPath));
        Transform mirror = display.transform.Find("PreviewFrame/VideoViewport/MirrorRoot");
        Assert.That(mirror.Find("InstrumentImage"), Is.Not.Null);
        Assert.That(controls.Instrument.IsChildOf(mirror), Is.False);
        Assert.That(renderer.InstrumentCamera, Is.SameAs(display.GetComponent<MalletCursorPresenter>().ProjectionCamera));
        var names = controls.Instrument.GetComponentsInChildren<Transform>().Select(t => t.name).ToArray();
        foreach (string region in new[] { "Head_A_Inner", "Head_A_Outer", "Head_B_Inner", "Head_B_Outer" })
            Assert.That(names, Does.Contain(region));
        var original = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        Assert.That(original.transform.position, Is.EqualTo(Vector3.zero));
        Assert.That(original.transform.localScale, Is.EqualTo(Vector3.one));
        Assert.That(controls.Instrument.GetComponentsInChildren<Collider>(), Is.Empty);
    }

    [UnityTest]
    public IEnumerator PoseControlsRenderModelAndMirrorOnlyDisplay()
    {
        EditorSceneManager.OpenScene(ScenePath);
        yield return new EnterPlayMode();
        yield return null;
        yield return null;
        var controls = Object.FindFirstObjectByType<InstrumentPlacementControls>();
        var renderer = Object.FindFirstObjectByType<InstrumentPreviewRenderer>();
        var display = Object.FindFirstObjectByType<CameraDisplayView>();
        Assert.That(renderer.OutputTexture, Is.Not.Null);
        AssertVisibleModelOnTransparentBackground(renderer.OutputTexture);
        Vector3 initialPosition = controls.Instrument.position;
        Quaternion initialRotation = controls.Instrument.rotation;
        Vector3 initialScale = controls.Instrument.localScale;
        Slider positionX = controls.transform.Find("PositionX/Slider").GetComponent<Slider>();
        Slider rotationY = controls.transform.Find("RotationY/Slider").GetComponent<Slider>();
        Slider scale = controls.transform.Find("Scale/Slider").GetComponent<Slider>();
        positionX.value = 0.15f;
        rotationY.value = 35;
        scale.value = 1.25f;
        Assert.That(controls.Instrument.position.x, Is.EqualTo(0.15f).Within(0.001));
        Assert.That(Quaternion.Angle(controls.Instrument.rotation, Quaternion.Euler(8, 35, 0)), Is.LessThan(0.01));
        Assert.That(controls.Instrument.localScale, Is.EqualTo(initialScale * 1.25f));
        controls.transform.Find("ResetPose").GetComponent<Button>().onClick.Invoke();
        Assert.That(controls.Instrument.position, Is.EqualTo(initialPosition));
        Assert.That(Quaternion.Angle(controls.Instrument.rotation, initialRotation), Is.LessThan(0.01));
        Assert.That(controls.Instrument.localScale, Is.EqualTo(initialScale));
        yield return null;

        Canvas canvas = display.GetComponent<Canvas>();
        Camera camera = Camera.main;
        RenderTexture captureTarget = CameraDisplayViewTests.PrepareCapture(canvas, camera, 1280, 720);
        Texture2D normal = null;
        Texture2D mirrored = null;
        try
        {
            display.SetMirrorMode(false);
            Canvas.ForceUpdateCanvases();
            normal = CameraDisplayViewTests.ReadCapture(camera, captureTarget);
            display.SetMirrorMode(true);
            Canvas.ForceUpdateCanvases();
            mirrored = CameraDisplayViewTests.ReadCapture(camera, captureTarget);
            Assert.That(controls.Instrument.position, Is.EqualTo(initialPosition));
            Assert.That(Quaternion.Angle(controls.Instrument.rotation, initialRotation), Is.LessThan(0.01));
            Assert.That(controls.Instrument.localScale, Is.EqualTo(initialScale));
            RectTransform viewport = (RectTransform)display.transform.Find("PreviewFrame/VideoViewport");
            var corners = new Vector3[4];
            viewport.GetWorldCorners(corners);
            Vector2 low = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 high = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            float error = 0;
            for (int y = 1; y <= 7; y++)
                for (int x = 1; x <= 9; x++)
                {
                    int firstX = Mathf.RoundToInt(Mathf.Lerp(low.x, high.x, x / 10f));
                    int secondX = Mathf.RoundToInt(Mathf.Lerp(low.x, high.x, 1 - x / 10f));
                    int sampleY = Mathf.RoundToInt(Mathf.Lerp(low.y, high.y, y / 8f));
                    Color a = normal.GetPixel(firstX, sampleY);
                    Color b = mirrored.GetPixel(secondX, sampleY);
                    error += Vector3.Distance(new Vector3(a.r, a.g, a.b), new Vector3(b.r, b.g, b.b));
                }
            Assert.That(error / 63, Is.LessThan(0.08f), "Video and instrument should mirror together.");
            Directory.CreateDirectory("Logs");
            File.WriteAllBytes("Logs/janggu-placement-normal.png", normal.EncodeToPNG());
            File.WriteAllBytes("Logs/janggu-placement-mirrored.png", mirrored.EncodeToPNG());
        }
        finally
        {
            if (normal != null) Object.Destroy(normal);
            if (mirrored != null) Object.Destroy(mirrored);
            CameraDisplayViewTests.ReleaseCapture(canvas, camera, captureTarget);
        }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator InputLossPortraitAndDisableManagePreviewLifetime()
    {
        EditorSceneManager.OpenScene(ScenePath);
        yield return new EnterPlayMode();
        yield return null;
        yield return null;
        var renderer = Object.FindFirstObjectByType<InstrumentPreviewRenderer>();
        var display = Object.FindFirstObjectByType<CameraDisplayView>();
        var source = Object.FindFirstObjectByType<CameraDisplayPreviewSource>();
        RawImage image = renderer.GetComponent<RawImage>();
        var settings = new SerializedObject(source);
        settings.FindProperty("inputMode").enumValueIndex = 2;
        settings.ApplyModifiedProperties();
        yield return null;
        yield return null;
        Assert.That(display.Status, Is.EqualTo(CameraDisplayStatus.Error));
        Assert.That(image.enabled, Is.False);
        renderer.enabled = false;
        Assert.That(renderer.OutputTexture, Is.Null);
        Assert.That(image.texture, Is.Null);
        Assert.That(renderer.InstrumentCamera.targetTexture, Is.Null);
        settings.Update();
        settings.FindProperty("inputMode").enumValueIndex = 0;
        settings.FindProperty("frameSize").vector2IntValue = new Vector2Int(360, 640);
        settings.ApplyModifiedProperties();
        renderer.enabled = true;
        yield return null;
        yield return null;
        Assert.That(image.enabled, Is.True);
        Assert.That(renderer.OutputTexture.width / (float)renderer.OutputTexture.height,
            Is.EqualTo(360f / 640).Within(0.003));
        AssertVisibleModelOnTransparentBackground(renderer.OutputTexture);
        yield return new ExitPlayMode();
    }

    private static void AssertVisibleModelOnTransparentBackground(RenderTexture target)
    {
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target;
        var pixels = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
        try
        {
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            pixels.Apply();
            int opaque = 0;
            foreach (Color32 pixel in pixels.GetPixels32()) if (pixel.a > 128) opaque++;
            Assert.That(opaque, Is.GreaterThan(100), "The imported model must actually render.");
            Assert.That(opaque, Is.LessThan(target.width * target.height / 2), "The model background must be transparent.");
            Assert.That(pixels.GetPixel(0, 0).a, Is.LessThan(0.05));
        }
        finally
        {
            RenderTexture.active = previous;
            Object.Destroy(pixels);
        }
    }
}
