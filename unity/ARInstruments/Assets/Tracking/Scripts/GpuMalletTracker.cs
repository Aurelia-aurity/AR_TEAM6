using System;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Native WebCamTexture and compute-shader tracker for both mallets.
/// Publishes calibrated world-space states through the shared event bus.
/// </summary>
public sealed class GpuMalletTracker : MonoBehaviour
{
    public ComputeShader trackerShader;

    [Header("Camera input")]
    [Tooltip("Logical camera ID used by the presentation event consumer.")]
    public string cameraId = "primary";
    [Tooltip("Exact device name from Log Available Camera Devices. Empty keeps automatic selection. Applied on startup.")]
    public string cameraDeviceName = "";

    [Header("Left Mallet (HSV: 0.0 ~ 1.0)")]
    public Vector3 leftLowerHSV = new Vector3(0.8f, 0.4f, 0.4f);
    public Vector3 leftUpperHSV = new Vector3(0.95f, 1.0f, 1.0f);

    [Header("Right Mallet (HSV: 0.0 ~ 1.0)")]
    public Vector3 rightLowerHSV = new Vector3(0.25f, 0.4f, 0.4f);
    public Vector3 rightUpperHSV = new Vector3(0.4f, 1.0f, 1.0f);

    [Header("Tracking")]
    [Min(0)]
    public uint minPixelArea = 100;
    [Range(0.0f, 1.0f)]
    public float processNoise = 0.05f;
    [Min(0.0001f)]
    public float measurementNoise = 0.5f;

    [Header("World calibration")]
    public Vector2 pixelMin = new Vector2(200.0f, 200.0f);
    public Vector2 pixelMax = new Vector2(1080.0f, 520.0f);
    public double areaMin = 100.0;
    public double areaMax = 3000.0;
    public Vector3 worldMin = new Vector3(-5.0f, -3.0f, 0.0f);
    public Vector3 worldMax = new Vector3(5.0f, 3.0f, 2.0f);

    [Header("Watchdog")]
    [SerializeField] private float startTimeoutSeconds = 5.0f;
    [SerializeField] private float frameTimeoutSeconds = 2.0f;

    private const int ResultCount = 6;
    private const int ThreadsPerGroup = 8;
    private const int ReadbackSlotCount = 3;

    private WebCamTexture webCam;
    private readonly ComputeBuffer[] resultBuffers = new ComputeBuffer[ReadbackSlotCount];
    private readonly bool[] readbackPending = new bool[ReadbackSlotCount];
    private readonly double[] dispatchTimestamps = new double[ReadbackSlotCount];
    private readonly uint[] clearData = new uint[ResultCount];
    private readonly long[] dispatchVersions = new long[ReadbackSlotCount];
    private long filterVersion;
    private int nextReadbackSlot;
    private int kernelIndex;
    private readonly KalmanFilter2D leftFilter = new KalmanFilter2D();
    private readonly KalmanFilter2D rightFilter = new KalmanFilter2D();
    private readonly CoordinateMapper coordinateMapper = new CoordinateMapper();
    private Action<AsyncGPUReadbackRequest> onReadbackSlot0;
    private Action<AsyncGPUReadbackRequest> onReadbackSlot1;
    private Action<AsyncGPUReadbackRequest> onReadbackSlot2;
    private bool cameraCalibrationReady;
    private bool frontFacingCamera;
    private bool cameraStreamingPublished;
    private bool terminalStatePublished;
    private bool shuttingDown;
    private Guid sessionId;
    private long frameSequence;
    private double sessionStartMs;
    private double lastFrameReceivedMs;
    private bool defaultCalibrationCaptured;
    private Vector2 defaultPixelMin;
    private Vector2 defaultPixelMax;
    private double defaultAreaMin;
    private double defaultAreaMax;
    private bool hasCustomCalibration;
    private string activeCalibrationDeviceName = string.Empty;
    private Guid activeCalibrationSessionId;

    public Vector2 DefaultPixelMin
    {
        get
        {
            EnsureDefaultCalibrationCaptured();
            return defaultPixelMin;
        }
    }

    public Vector2 DefaultPixelMax
    {
        get
        {
            EnsureDefaultCalibrationCaptured();
            return defaultPixelMax;
        }
    }

    public double DefaultAreaMin
    {
        get
        {
            EnsureDefaultCalibrationCaptured();
            return defaultAreaMin;
        }
    }

    public double DefaultAreaMax
    {
        get
        {
            EnsureDefaultCalibrationCaptured();
            return defaultAreaMax;
        }
    }

    public Vector2 ActiveCalibrationPixelMin => coordinateMapper.PixelMin;
    public Vector2 ActiveCalibrationPixelMax => coordinateMapper.PixelMax;
    public double ActiveCalibrationAreaMin => coordinateMapper.AreaMin;
    public double ActiveCalibrationAreaMax => coordinateMapper.AreaMax;
    public bool IsCameraCalibrationReady => cameraCalibrationReady;

    public Vector3 MapPixelToWorld(Vector2 pixelPosition, double pixelArea) =>
        coordinateMapper.MapToWorld(pixelPosition, pixelArea);

    public void EnsureDefaultCalibrationCaptured()
    {
        if (defaultCalibrationCaptured)
        {
            return;
        }

        defaultPixelMin = pixelMin;
        defaultPixelMax = pixelMax;
        defaultAreaMin = areaMin;
        defaultAreaMax = areaMax;
        defaultCalibrationCaptured = true;
    }

    private void Awake()
    {
        EnsureDefaultCalibrationCaptured();
        onReadbackSlot0 = OnReadbackSlot0;
        onReadbackSlot1 = OnReadbackSlot1;
        onReadbackSlot2 = OnReadbackSlot2;
    }

    private PlayContextSnapshot playContext;
    private readonly Vector3[] lastTip = new Vector3[2];
    private readonly double[] tipTime = new double[2];

    private void ClearPreviousPlayContext(long _)
    {
        playContext = null;
        Array.Clear(tipTime, 0, tipTime.Length);
    }

    private void ApplyPlayContext(PlayContextSnapshot context)
    {
        if (context.Session != sessionId || context.Version != GameEventBus.ContextVersion) return;
        bool ready = cameraCalibrationReady && cameraStreamingPublished && webCam != null && webCam.isPlaying;
        playContext = ready ? context : null;
        Array.Clear(tipTime, 0, tipTime.Length);
        GameEventBus.ReportTrackingContext(context.Version, ready);
    }

    private void OnEnable()
    {
        EnsureDefaultCalibrationCaptured();
        GameEventBus.OnCalibrationCompleted += ApplyCalibration;
        GameEventBus.OnCalibrationReset += ResetCalibrationToDefaults;
        shuttingDown = false;
        cameraCalibrationReady = false;
        cameraStreamingPublished = false;
        terminalStatePublished = false;

        if (string.IsNullOrEmpty(cameraId))
        {
            cameraId = "primary";
        }
        GameEventBus.OnContextVersionChanged += ClearPreviousPlayContext;
        GameEventBus.OnPlayContextProposed += ApplyPlayContext;
        sessionId = Guid.NewGuid();
        frameSequence = 0;
        PublishCameraInputState(CameraInputState.Waiting, CameraInputError.None);

        if (trackerShader == null)
        {
            Debug.LogError("GpuMalletTracker requires a compute shader.", this);
            PublishCameraInputState(CameraInputState.Error, CameraInputError.StartFailed,
                "GpuMalletTracker requires a compute shader.");
            terminalStatePublished = true;
            enabled = false;
            return;
        }

        if (!SystemInfo.supportsComputeShaders)
        {
            Debug.LogError("This platform does not support compute shaders.", this);
            PublishCameraInputState(CameraInputState.Error, CameraInputError.StartFailed,
                "This platform does not support compute shaders.");
            terminalStatePublished = true;
            enabled = false;
            return;
        }

        if (!SystemInfo.supportsAsyncGPUReadback)
        {
            Debug.LogError("This platform does not support async GPU readback.", this);
            PublishCameraInputState(CameraInputState.Error, CameraInputError.StartFailed,
                "This platform does not support async GPU readback.");
            terminalStatePublished = true;
            enabled = false;
            return;
        }

        WebCamDevice[] devices = WebCamTexture.devices;
        if (devices == null || devices.Length == 0)
        {
            Debug.LogError("No camera device is available for GpuMalletTracker.", this);
            PublishCameraInputState(CameraInputState.Error, CameraInputError.DeviceNotFound,
                "No camera device is available.");
            terminalStatePublished = true;
            enabled = false;
            return;
        }

        LogCameraDevices(devices);
        if (!TrySelectCamera(devices, out WebCamDevice selectedDevice))
        {
            PublishCameraInputState(CameraInputState.Error, CameraInputError.DeviceNotFound,
                "The selected camera was not found.");
            terminalStatePublished = true;
            enabled = false;
            return;
        }

        Debug.Log($"GpuMalletTracker selected camera: '{selectedDevice.name}'.", this);
        PrepareCalibrationForDevice(selectedDevice.name, sessionId);
        frontFacingCamera = selectedDevice.isFrontFacing;
        webCam = new WebCamTexture(selectedDevice.name, 1280, 720, 60);
        webCam.Play();
        sessionStartMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        lastFrameReceivedMs = sessionStartMs;

        for (int i = 0; i < ReadbackSlotCount; i++)
        {
            resultBuffers[i] = new ComputeBuffer(ResultCount, sizeof(uint));
            readbackPending[i] = false;
            dispatchTimestamps[i] = 0.0;
        }
        nextReadbackSlot = 0;

        kernelIndex = trackerShader.FindKernel("CSMain");
        leftFilter.SetNoiseParameters(processNoise, measurementNoise);
        rightFilter.SetNoiseParameters(processNoise, measurementNoise);
    }

    [ContextMenu("Log Available Camera Devices")]
    public void LogAvailableCameraDevices()
    {
        LogCameraDevices(WebCamTexture.devices);
    }

    private void LogCameraDevices(WebCamDevice[] devices)
    {
        if (devices == null || devices.Length == 0)
        {
            Debug.LogWarning("No camera devices detected. Connect the phone as a PC camera and check camera permissions.", this);
            return;
        }

        for (int i = 0; i < devices.Length; i++)
        {
            Debug.Log($"Camera [{i}]: '{devices[i].name}' (front facing: {devices[i].isFrontFacing}).", this);
        }
    }

    private bool TrySelectCamera(WebCamDevice[] devices, out WebCamDevice selectedDevice)
    {
        selectedDevice = devices[0];
        if (!string.IsNullOrEmpty(cameraDeviceName))
        {
            for (int i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i].name, cameraDeviceName, System.StringComparison.Ordinal))
                {
                    selectedDevice = devices[i];
                    return true;
                }
            }

            Debug.LogError($"Requested camera '{cameraDeviceName}' was not found. No other camera will be opened. Use Log Available Camera Devices to check the exact name.", this);
            return false;
        }

        // Preserve the existing automatic selection for scenes without an explicit device.
        for (int i = 0; i < devices.Length; i++)
        {
            if (devices[i].isFrontFacing)
            {
                selectedDevice = devices[i];
                break;
            }
        }

        Debug.LogWarning("Camera Device Name is empty; selecting a camera automatically. Set the exact phone camera name for live input.", this);
        return true;
    }

    private void Update()
    {
        double nowMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        bool hasValidFrame = webCam != null
            && webCam.isPlaying
            && webCam.didUpdateThisFrame
            && webCam.width > 16;

        if (hasValidFrame)
        {
            lastFrameReceivedMs = nowMs;
        }
        else if (!cameraStreamingPublished)
        {
            if ((nowMs - sessionStartMs) > startTimeoutSeconds * 1000.0)
            {
                PublishCameraInputState(CameraInputState.Error, CameraInputError.StartFailed,
                    "Camera start timed out.", nowMs);
                terminalStatePublished = true;
                enabled = false;
            }
            return;
        }
        else
        {
            if (webCam == null || !webCam.isPlaying || (nowMs - lastFrameReceivedMs) > frameTimeoutSeconds * 1000.0)
            {
                PublishCameraInputState(CameraInputState.Error, CameraInputError.FrameTimeout,
                    "Camera frame stream interrupted.", nowMs);
                terminalStatePublished = true;
                enabled = false;
            }
            return;
        }

        if (!cameraCalibrationReady)
        {
            InitializeCameraCalibrationForFrame(
                webCam.width,
                webCam.height,
                frontFacingCamera,
                webCam.deviceName,
                sessionId);
        }

        if (!cameraStreamingPublished)
        {
            PublishCameraInputState(CameraInputState.Streaming, CameraInputError.None, null, nowMs);
            cameraStreamingPublished = true;
        }
        GameEventBus.PublishCameraFrame(new CameraFrameData
        {
            CameraId = cameraId,
            SessionId = sessionId,
            FrameSequence = ++frameSequence,
            Texture = webCam,
            ClockwiseRotation = webCam.videoRotationAngle,
            VerticallyMirrored = webCam.videoVerticallyMirrored,
            ReceivedAtMs = nowMs
        });
        if (!GameEventBus.IsContextActive)
            return;

        int slot = FindAvailableReadbackSlot();
        if (slot < 0)
        {
            return;
        }

        ComputeBuffer resultBuffer = resultBuffers[slot];
        resultBuffer.SetData(clearData);
        trackerShader.SetTexture(kernelIndex, "InputTexture", webCam);
        trackerShader.SetVector("LeftLowerHSV", leftLowerHSV);
        trackerShader.SetVector("LeftUpperHSV", leftUpperHSV);
        trackerShader.SetVector("RightLowerHSV", rightLowerHSV);
        trackerShader.SetVector("RightUpperHSV", rightUpperHSV);
        trackerShader.SetBuffer(kernelIndex, "ResultBuffer", resultBuffer);

        int threadGroupsX = Mathf.CeilToInt(webCam.width / (float)ThreadsPerGroup);
        int threadGroupsY = Mathf.CeilToInt(webCam.height / (float)ThreadsPerGroup);
        trackerShader.Dispatch(kernelIndex, threadGroupsX, threadGroupsY, 1);

        double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        dispatchVersions[slot] = GameEventBus.ContextVersion;
        dispatchTimestamps[slot] = timestampMs;
        readbackPending[slot] = true;
        switch (slot)
        {
            case 0:
                AsyncGPUReadback.Request(resultBuffer, onReadbackSlot0);
                break;
            case 1:
                AsyncGPUReadback.Request(resultBuffer, onReadbackSlot1);
                break;
            default:
                AsyncGPUReadback.Request(resultBuffer, onReadbackSlot2);
                break;
        }
    }

    private int FindAvailableReadbackSlot()
    {
        for (int i = 0; i < ReadbackSlotCount; i++)
        {
            int slot = (nextReadbackSlot + i) % ReadbackSlotCount;
            if (!readbackPending[slot])
            {
                nextReadbackSlot = (slot + 1) % ReadbackSlotCount;
                return slot;
            }
        }

        return -1;
    }

    private void OnReadbackSlot0(AsyncGPUReadbackRequest request)
    {
        ProcessReadback(0, request);
    }

    private void OnReadbackSlot1(AsyncGPUReadbackRequest request)
    {
        ProcessReadback(1, request);
    }

    private void OnReadbackSlot2(AsyncGPUReadbackRequest request)
    {
        ProcessReadback(2, request);
    }

    private void ProcessReadback(int slot, AsyncGPUReadbackRequest request)
    {
        readbackPending[slot] = false;
        if (shuttingDown)
        {
            return;
        }

        if (request.hasError)
        {
            Debug.LogError("GpuMalletTracker async readback failed.", this);
            return;
        }

        long version = dispatchVersions[slot];
        if (!GameEventBus.IsActiveContext(version))
            return;
        if (filterVersion != version)
        {
            leftFilter.Clear();
            rightFilter.Clear();
            filterVersion = version;
        }

        var resultData = request.GetData<uint>();
        double timestampMs = dispatchTimestamps[slot];
        MalletState leftState = ProcessSample(
            0,
            resultData[0],
            resultData[1],
            resultData[2],
            timestampMs,
            leftFilter);
        MalletState rightState = ProcessSample(
            1,
            resultData[3],
            resultData[4],
            resultData[5],
            timestampMs,
            rightFilter);
        leftState.ContextVersion = rightState.ContextVersion = version;
        GameEventBus.OnMalletsTracked?.Invoke(leftState, rightState);
    }

    private MalletState ProcessSample(
        int malletId,
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs,
        KalmanFilter2D filter)
    {
        if (pixelCount <= minPixelArea)
        {
            filter.Clear();
            tipTime[malletId] = 0;
            GameEventBus.PublishTrackingLost(malletId, timestampMs);
            return new MalletState
            {
                MalletId = malletId,
                Position = Vector3.zero,
                Velocity = Vector3.zero,
                Confidence = 0.0f,
                TimestampMs = timestampMs
            };
        }

        Vector2 centroid = new Vector2(
            sumX / (float)pixelCount,
            sumY / (float)pixelCount);
        GameEventBus.OnRawMalletSample?.Invoke(new RawMalletSample
        {
            MalletId = malletId,
            PixelPosition = centroid,
            PixelArea = pixelCount,
            TimestampMs = timestampMs
        });
        return CreateState(
            malletId,
            sumX,
            sumY,
            pixelCount,
            timestampMs,
            filter);
    }

    private MalletState CreateState(
        int malletId,
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs,
        KalmanFilter2D filter)
    {
        if (pixelCount <= minPixelArea)
        {
            filter.Clear();
            return new MalletState
            {
                MalletId = malletId,
                Position = Vector3.zero,
                Velocity = Vector3.zero,
                Confidence = 0.0f,
                TimestampMs = timestampMs
            };
        }

        Vector2 centroid = new Vector2(
            sumX / (float)pixelCount,
            sumY / (float)pixelCount);
        Vector2 normalizedPosition = ToNormalizedScreenPosition(centroid);
        filter.Update(
            normalizedPosition,
            timestampMs,
            out Vector2 smoothPosition,
            out Vector2 smoothVelocity);

        Vector3 worldPosition = coordinateMapper.MapToWorld(centroid, pixelCount);
        Vector3 worldVelocity = coordinateMapper.MapVelocity(
            new Vector3(smoothVelocity.x, smoothVelocity.y, 0.0f));
        if (playContext != null && playContext.Version == GameEventBus.ContextVersion)
        {
            if (!playContext.TryProjectTip(centroid, SystemInfo.graphicsUVStartsAtTop, out worldPosition))
            {
                tipTime[malletId] = 0;
                GameEventBus.PublishTrackingLost(malletId, timestampMs);
                return new MalletState { MalletId = malletId, TimestampMs = timestampMs };
            }
            double dt = timestampMs - tipTime[malletId];
            worldVelocity = tipTime[malletId] > 0 && dt > 0 && dt <= 100
                ? (worldPosition - lastTip[malletId]) * (float)(1000 / dt) : Vector3.zero;
            if (dt > 0)
            {
                lastTip[malletId] = worldPosition;
                tipTime[malletId] = timestampMs;
            }
        }
        return new MalletState
        {
            MalletId = malletId,
            Position = worldPosition,
            Velocity = worldVelocity,
            Confidence = 1.0f,
            TimestampMs = timestampMs
        };
    }

    private Vector2 ToNormalizedScreenPosition(Vector2 pixelPosition)
    {
        float width = Mathf.Max(1.0f, webCam.width);
        float height = Mathf.Max(1.0f, webCam.height);
        float normalizedX = pixelPosition.x / width;
        float normalizedY = pixelPosition.y / height;

        switch (webCam.videoRotationAngle)
        {
            case 90:
                return new Vector2(1.0f - normalizedY, normalizedX);
            case 180:
                return new Vector2(1.0f - normalizedX, 1.0f - normalizedY);
            case 270:
                return new Vector2(normalizedY, 1.0f - normalizedX);
            default:
                return new Vector2(normalizedX, 1.0f - normalizedY);
        }
    }

    private void OnDisable()
    {
        GameEventBus.OnContextVersionChanged -= ClearPreviousPlayContext;
        GameEventBus.OnPlayContextProposed -= ApplyPlayContext;
        playContext = null;
        GameEventBus.OnCalibrationCompleted -= ApplyCalibration;
        GameEventBus.OnCalibrationReset -= ResetCalibrationToDefaults;
        ReleaseResources();
    }

    private void OnDestroy()
    {
        ReleaseResources();
    }

    private void ReleaseResources()
    {
        if (shuttingDown)
        {
            return;
        }

        shuttingDown = true;
        if (sessionId != Guid.Empty && webCam != null && !terminalStatePublished)
        {
            PublishCameraInputState(CameraInputState.Stopped, CameraInputError.None);
        }

        AsyncGPUReadback.WaitAllRequests();
        if (webCam != null)
        {
            webCam.Stop();
            webCam = null;
        }

        for (int i = 0; i < resultBuffers.Length; i++)
        {
            if (resultBuffers[i] != null)
            {
                resultBuffers[i].Release();
                resultBuffers[i] = null;
            }
        }

        cameraCalibrationReady = false;
        cameraStreamingPublished = false;
    }

    private void PublishCameraInputState(
        CameraInputState state,
        CameraInputError error,
        string description = null)
    {
        PublishCameraInputState(state, error, description, Time.realtimeSinceStartupAsDouble * 1000.0);
    }

    private void PublishCameraInputState(
        CameraInputState state,
        CameraInputError error,
        string description,
        double changedAtMs)
    {
        GameEventBus.PublishCameraInputState(new CameraInputStateData
        {
            CameraId = cameraId,
            SessionId = sessionId,
            DeviceName = webCam == null ? cameraDeviceName : webCam.deviceName,
            State = state,
            ChangedAtMs = changedAtMs,
            Error = error,
            Description = description
        });
    }

    public void ApplyCalibration(
        Vector2 calibratedPixelMin,
        Vector2 calibratedPixelMax,
        double calibratedAreaMin,
        double calibratedAreaMax)
    {
        EnsureDefaultCalibrationCaptured();
        pixelMin = calibratedPixelMin;
        pixelMax = calibratedPixelMax;
        areaMin = calibratedAreaMin;
        areaMax = calibratedAreaMax;
        hasCustomCalibration = true;
        activeCalibrationDeviceName = ResolveCurrentDeviceName();
        activeCalibrationSessionId = ResolveCurrentSessionId();
        if (cameraCalibrationReady)
        {
            coordinateMapper.UpdateCalibration(
                pixelMin,
                pixelMax,
                areaMin,
                areaMax,
                worldMin,
                worldMax);
        }
    }

    public void ResetCalibrationToDefaults()
    {
        EnsureDefaultCalibrationCaptured();
        pixelMin = defaultPixelMin;
        pixelMax = defaultPixelMax;
        areaMin = defaultAreaMin;
        areaMax = defaultAreaMax;
        hasCustomCalibration = false;
        activeCalibrationDeviceName = string.Empty;
        activeCalibrationSessionId = Guid.Empty;
        if (cameraCalibrationReady)
        {
            coordinateMapper.UpdateCalibration(
                pixelMin,
                pixelMax,
                areaMin,
                areaMax,
                worldMin,
                worldMax);
        }
    }

    public void PrepareCalibrationForDevice(string deviceName, Guid cameraSessionId)
    {
        EnsureDefaultCalibrationCaptured();
        if (!hasCustomCalibration)
        {
            return;
        }

        string incomingDevice = deviceName ?? string.Empty;
        bool deviceChanged = false;
        if (!string.IsNullOrEmpty(incomingDevice) && !string.IsNullOrEmpty(activeCalibrationDeviceName))
        {
            deviceChanged = !string.Equals(activeCalibrationDeviceName, incomingDevice, StringComparison.Ordinal);
        }
        else if (cameraSessionId != Guid.Empty && activeCalibrationSessionId != Guid.Empty)
        {
            deviceChanged = cameraSessionId != activeCalibrationSessionId;
        }

        if (deviceChanged)
        {
            ResetCalibrationToDefaults();
        }
    }

    public void InvalidateFrameCalibration()
    {
        cameraCalibrationReady = false;
    }

    public void InitializeCameraCalibrationForFrame(
        int width,
        int height,
        bool frontFacing,
        string deviceName,
        Guid cameraSessionId)
    {
        EnsureDefaultCalibrationCaptured();
        PrepareCalibrationForDevice(deviceName, cameraSessionId);
        coordinateMapper.SetupCamera(width, height, frontFacing);
        coordinateMapper.UpdateCalibration(
            pixelMin,
            pixelMax,
            areaMin,
            areaMax,
            worldMin,
            worldMax);
        cameraCalibrationReady = true;
    }

    private string ResolveCurrentDeviceName()
    {
        if (webCam != null && !string.IsNullOrEmpty(webCam.deviceName))
        {
            return webCam.deviceName;
        }

        string logicalId = string.IsNullOrEmpty(cameraId) ? "primary" : cameraId;
        if (GameEventBus.TryGetCameraInputState(logicalId, out CameraInputStateData cached)
            && !string.IsNullOrEmpty(cached.DeviceName))
        {
            return cached.DeviceName;
        }

        if (!string.IsNullOrEmpty(cameraDeviceName))
        {
            return cameraDeviceName;
        }

        return GameEventBus.SelectedCameraDeviceName ?? string.Empty;
    }

    private Guid ResolveCurrentSessionId()
    {
        if (sessionId != Guid.Empty)
        {
            return sessionId;
        }

        string logicalId = string.IsNullOrEmpty(cameraId) ? "primary" : cameraId;
        if (GameEventBus.TryGetCameraInputState(logicalId, out CameraInputStateData cached)
            && cached.SessionId != Guid.Empty)
        {
            return cached.SessionId;
        }

        return Guid.Empty;
    }
}
