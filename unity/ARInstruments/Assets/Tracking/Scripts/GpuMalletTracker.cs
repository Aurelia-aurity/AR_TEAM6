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
    [Tooltip("Flip vertical tracking polarity if a specific camera driver delivers inverted rows in compute shaders.")]
    public bool invertVerticalTracking = false;

    [Header("Left Mallet (HSV: 0.0 ~ 1.0)")]
    public Vector3 leftLowerHSV = new Vector3(0.8f, 0.4f, 0.4f);
    public Vector3 leftUpperHSV = new Vector3(0.95f, 1.0f, 1.0f);

    [Header("Right Mallet (HSV: 0.0 ~ 1.0)")]
    public Vector3 rightLowerHSV = new Vector3(0.25f, 0.4f, 0.4f);
    public Vector3 rightUpperHSV = new Vector3(0.4f, 1.0f, 1.0f);

    [Header("Tracking")]
    [Min(0)]
    public uint minPixelArea = 100;
    [Min(0f)]
    public float roiSearchRadiusPixels = 160.0f;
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

    private const int ResultCount = 12;
    private const int ThreadsPerGroup = 8;
    private const int ReadbackSlotCount = 3;
    private const int MalletCount = 2;

    private WebCamTexture webCam;
    private readonly ComputeBuffer[] resultBuffers = new ComputeBuffer[ReadbackSlotCount];
    private readonly bool[] readbackPending = new bool[ReadbackSlotCount];
    private readonly bool[] readbackRequestActive = new bool[ReadbackSlotCount];
    private readonly AsyncGPUReadbackRequest[] readbackRequests = new AsyncGPUReadbackRequest[ReadbackSlotCount];
    private readonly double[] dispatchTimestamps = new double[ReadbackSlotCount];
    private readonly uint[] clearData = new uint[ResultCount];
    private readonly long[] dispatchVersions = new long[ReadbackSlotCount];
    private readonly Guid[] dispatchSessions = new Guid[ReadbackSlotCount];
    private readonly bool[] hasTrackedSampleHistory = new bool[MalletCount];
    private readonly double[] lastTrackedSampleTimestampMs = new double[MalletCount];
    private readonly bool[] hasLastCentroid = new bool[MalletCount];
    private readonly Vector2[] lastCentroids = new Vector2[MalletCount];
    private long filterVersion;
    private long frameSequence;
    private int nextReadbackSlot;
    private int kernelIndex;
    private readonly KalmanFilter3D leftFilter = new KalmanFilter3D();
    private readonly KalmanFilter3D rightFilter = new KalmanFilter3D();
    private readonly CoordinateMapper coordinateMapper = new CoordinateMapper();
    private Action<AsyncGPUReadbackRequest> onReadbackSlot0;
    private Action<AsyncGPUReadbackRequest> onReadbackSlot1;
    private Action<AsyncGPUReadbackRequest> onReadbackSlot2;
    private bool cameraCalibrationReady;
    private int configuredRawWidth;
    private int configuredRawHeight;
    private int configuredWidth;
    private int configuredHeight;
    private int configuredRotation;
    private bool configuredVerticallyMirrored;
    private bool hasCalibrationFrameSpec;
    private int calibratedOrientedWidth;
    private int calibratedOrientedHeight;
    private int calibratedRotation;
    private bool calibratedVerticallyMirrored;
    private bool recalibrationRequired;
    private bool frontFacingCamera;
    private bool cameraStreamingPublished;
    private bool terminalStatePublished;
    private bool shuttingDown;
    private Guid sessionId;
    private double sessionStartMs;
    private double lastFrameReceivedMs;
    private bool defaultCalibrationCaptured;
    private Vector2 defaultPixelMin;
    private Vector2 defaultPixelMax;
    private double defaultAreaMin;
    private double defaultAreaMax;
    private Vector3 defaultLeftLowerHSV;
    private Vector3 defaultLeftUpperHSV;
    private Vector3 defaultRightLowerHSV;
    private Vector3 defaultRightUpperHSV;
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
        defaultLeftLowerHSV = leftLowerHSV;
        defaultLeftUpperHSV = leftUpperHSV;
        defaultRightLowerHSV = rightLowerHSV;
        defaultRightUpperHSV = rightUpperHSV;
        defaultCalibrationCaptured = true;
    }

    public bool IsRecalibrationRequired => recalibrationRequired;

    private void Awake()
    {
        EnsureDefaultCalibrationCaptured();
        EnsureReadbackDelegates();
    }

    private PlayContextSnapshot playContext;

    private void ClearPreviousPlayContext(long _)
    {
        playContext = null;
    }

    private void ApplyPlayContext(PlayContextSnapshot context)
    {
        if (context.Session != sessionId || context.Version != GameEventBus.ContextVersion) return;
        bool ready = cameraCalibrationReady && !recalibrationRequired
            && cameraStreamingPublished && webCam != null && webCam.isPlaying;
        playContext = ready ? context : null;
        GameEventBus.ReportTrackingContext(context.Version, ready);
    }

    private void OnEnable()
    {
        EnsureDefaultCalibrationCaptured();
        EnsureReadbackDelegates();
        GameEventBus.OnCalibrationCompleted += ApplyCalibration;
        GameEventBus.OnCalibrationReset += ResetCalibrationToDefaults;
        GameEventBus.OnMalletColorCalibrationUpdated += ApplyColorCalibration;
        GameEventBus.OnMalletColorCalibrationReset += ResetColorCalibrationToDefaults;
        shuttingDown = false;
        cameraCalibrationReady = false;
        configuredRawWidth = 0;
        configuredRawHeight = 0;
        configuredWidth = 0;
        configuredHeight = 0;
        configuredRotation = 0;
        configuredVerticallyMirrored = false;
        recalibrationRequired = false;
        cameraStreamingPublished = false;
        terminalStatePublished = false;
        frameSequence = 0;
        filterVersion = 0;
        leftFilter.Clear();
        rightFilter.Clear();
        ClearTrackedSampleHistory();

        if (string.IsNullOrEmpty(cameraId))
        {
            cameraId = "primary";
        }
        GameEventBus.OnContextVersionChanged += ClearPreviousPlayContext;
        GameEventBus.OnPlayContextProposed += ApplyPlayContext;
        sessionId = Guid.NewGuid();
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
            readbackRequestActive[i] = false;
            readbackRequests[i] = default;
            dispatchTimestamps[i] = 0.0;
            dispatchVersions[i] = 0;
            dispatchSessions[i] = Guid.Empty;
        }
        nextReadbackSlot = 0;

        kernelIndex = trackerShader.FindKernel("CSMain");
        leftFilter.SetNoiseParameters(processNoise, measurementNoise);
        rightFilter.SetNoiseParameters(processNoise, measurementNoise);
    }

    private void EnsureReadbackDelegates()
    {
        if (onReadbackSlot0 == null)
        {
            onReadbackSlot0 = OnReadbackSlot0;
            onReadbackSlot1 = OnReadbackSlot1;
            onReadbackSlot2 = OnReadbackSlot2;
        }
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
                if (string.Equals(devices[i].name, cameraDeviceName, StringComparison.Ordinal))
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

        int clockwiseRotation = CoordinateMapper.NormalizeRightAngle(webCam.videoRotationAngle);
        bool verticallyMirrored = webCam.videoVerticallyMirrored;
        bool swapsAxes = clockwiseRotation == 90 || clockwiseRotation == 270;
        int orientedWidth = swapsAxes ? webCam.height : webCam.width;
        int orientedHeight = swapsAxes ? webCam.width : webCam.height;

        if (!cameraCalibrationReady
            || configuredWidth != orientedWidth
            || configuredHeight != orientedHeight
            || configuredRotation != clockwiseRotation
            || configuredVerticallyMirrored != verticallyMirrored)
        {
            InitializeCameraCalibrationForFrame(
                webCam.width,
                webCam.height,
                frontFacingCamera,
                webCam.deviceName,
                sessionId,
                clockwiseRotation,
                verticallyMirrored,
                preOrientedPixels: true);
            Debug.Log(
                $"GpuMalletTracker frame geometry: raw={webCam.width}x{webCam.height}, oriented={orientedWidth}x{orientedHeight}, rot={clockwiseRotation}, vMirror={verticallyMirrored}, uvStartsAtTop={SystemInfo.graphicsUVStartsAtTop}, invertVertical={invertVerticalTracking}.",
                this);
        }

        if (!cameraStreamingPublished)
        {
            PublishCameraInputState(CameraInputState.Streaming, CameraInputError.None, null, nowMs);
            cameraStreamingPublished = true;
        }

        frameSequence++;
        GameEventBus.PublishCameraFrame(new CameraFrameData
        {
            CameraId = cameraId,
            SessionId = sessionId,
            FrameSequence = frameSequence,
            Texture = webCam,
            ClockwiseRotation = webCam.videoRotationAngle,
            VerticallyMirrored = verticallyMirrored,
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
        trackerShader.SetInt("ClockwiseRotation", clockwiseRotation);
        trackerShader.SetInt("VerticallyMirrored", verticallyMirrored ? 1 : 0);
        bool textureStartsAtTop = SystemInfo.graphicsUVStartsAtTop != invertVerticalTracking;
        trackerShader.SetInt("TextureStartsAtTop", textureStartsAtTop ? 1 : 0);
        trackerShader.SetInt("ConvertLinearToSrgb", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
        trackerShader.SetVector("LeftRoi", BuildRoiVector(0));
        trackerShader.SetVector("RightRoi", BuildRoiVector(1));
        trackerShader.SetBuffer(kernelIndex, "ResultBuffer", resultBuffer);

        int threadGroupsX = Mathf.CeilToInt(webCam.width / (float)ThreadsPerGroup);
        int threadGroupsY = Mathf.CeilToInt(webCam.height / (float)ThreadsPerGroup);
        trackerShader.Dispatch(kernelIndex, threadGroupsX, threadGroupsY, 1);

        double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        dispatchVersions[slot] = GameEventBus.ContextVersion;
        dispatchTimestamps[slot] = timestampMs;
        dispatchSessions[slot] = sessionId;
        readbackPending[slot] = true;
        readbackRequestActive[slot] = true;
        switch (slot)
        {
            case 0:
                readbackRequests[slot] = AsyncGPUReadback.Request(resultBuffer, onReadbackSlot0);
                break;
            case 1:
                readbackRequests[slot] = AsyncGPUReadback.Request(resultBuffer, onReadbackSlot1);
                break;
            default:
                readbackRequests[slot] = AsyncGPUReadback.Request(resultBuffer, onReadbackSlot2);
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
        readbackRequestActive[slot] = false;
        readbackRequests[slot] = default;
        if (shuttingDown || !isActiveAndEnabled || dispatchSessions[slot] != sessionId)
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
            ClearTrackedSampleHistory();
            filterVersion = version;
        }

        var resultData = request.GetData<uint>();
        if (!resultData.IsCreated || resultData.Length < ResultCount)
        {
            return;
        }

        double timestampMs = dispatchTimestamps[slot];
        bool roiActive = roiSearchRadiusPixels > 0.0f;
        SelectReadbackMetrics(
            resultData[0],
            resultData[1],
            resultData[2],
            resultData[6],
            resultData[7],
            resultData[8],
            minPixelArea,
            roiActive && hasLastCentroid[0],
            out uint leftSumX,
            out uint leftSumY,
            out uint leftCount);
        SelectReadbackMetrics(
            resultData[3],
            resultData[4],
            resultData[5],
            resultData[9],
            resultData[10],
            resultData[11],
            minPixelArea,
            roiActive && hasLastCentroid[1],
            out uint rightSumX,
            out uint rightSumY,
            out uint rightCount);

        MalletState leftState = ProcessSample(
            0,
            leftSumX,
            leftSumY,
            leftCount,
            timestampMs,
            leftFilter);
        MalletState rightState = ProcessSample(
            1,
            rightSumX,
            rightSumY,
            rightCount,
            timestampMs,
            rightFilter);
        leftState.ContextVersion = rightState.ContextVersion = version;
        GameEventBus.OnMalletsTracked?.Invoke(leftState, rightState);
    }

    internal static void SelectReadbackMetrics(
        uint fullSumX,
        uint fullSumY,
        uint fullCount,
        uint roiSumX,
        uint roiSumY,
        uint roiCount,
        uint minArea,
        bool roiEnabled,
        out uint sumX,
        out uint sumY,
        out uint count)
    {
        if (roiEnabled && roiCount > minArea)
        {
            sumX = roiSumX;
            sumY = roiSumY;
            count = roiCount;
            return;
        }

        sumX = fullSumX;
        sumY = fullSumY;
        count = fullCount;
    }

    private Vector4 BuildRoiVector(int malletId)
    {
        if (roiSearchRadiusPixels <= 0.0f || malletId < 0 || malletId >= MalletCount || !hasLastCentroid[malletId])
        {
            return Vector4.zero;
        }

        Vector2 center = lastCentroids[malletId];
        return new Vector4(center.x, center.y, roiSearchRadiusPixels, 1.0f);
    }

    internal MalletState ProcessSample(
        int malletId,
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs,
        KalmanFilter3D filter)
    {
        if (pixelCount <= minPixelArea || !double.IsFinite(timestampMs))
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        Vector2 centroid = new Vector2(
            sumX / (float)pixelCount,
            sumY / (float)pixelCount);
        if (!float.IsFinite(centroid.x) || !float.IsFinite(centroid.y))
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        GameEventBus.OnRawMalletSample?.Invoke(new RawMalletSample
        {
            MalletId = malletId,
            PixelPosition = centroid,
            PixelArea = pixelCount,
            TimestampMs = timestampMs
        });

        if (recalibrationRequired)
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        bool hasLiveContext = playContext != null && playContext.Version == GameEventBus.ContextVersion;
        Vector3 rawWorldPosition;
        bool mapped = hasLiveContext
            ? playContext.TryProjectTip(centroid, out rawWorldPosition)
            : coordinateMapper.TryMapToWorld(centroid, pixelCount, out rawWorldPosition);
        if (!mapped)
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        float confidence = hasLiveContext
            ? ComputeLiveContextConfidence(pixelCount, minPixelArea, coordinateMapper.AreaMax)
            : coordinateMapper.ComputeConfidence(pixelCount, minPixelArea);
        if (!float.IsFinite(confidence) || confidence <= 0.0f)
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        filter.SetNoiseParameters(processNoise, measurementNoise);
        filter.Update(
            rawWorldPosition,
            timestampMs,
            out Vector3 smoothPosition,
            out Vector3 smoothVelocity);

        if (!KalmanFilter3D.IsFinite(smoothPosition) || !KalmanFilter3D.IsFinite(smoothVelocity))
        {
            filter.Clear();
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        RecordTrackedSample(malletId, timestampMs, centroid);
        return new MalletState
        {
            MalletId = malletId,
            Position = smoothPosition,
            Velocity = smoothVelocity,
            Confidence = confidence,
            TimestampMs = timestampMs
        };
    }

    private static float ComputeLiveContextConfidence(uint pixelCount, uint minArea, double referenceAreaMax)
    {
        if (pixelCount <= minArea)
        {
            return 0.0f;
        }

        double referenceSpan = double.IsFinite(referenceAreaMax) && referenceAreaMax > minArea
            ? referenceAreaMax - minArea
            : 1000.0;
        float ratio = Mathf.Clamp01((float)((pixelCount - minArea) / referenceSpan));
        return Mathf.Clamp(0.2f + 0.8f * ratio, 0.2f, 1.0f);
    }

    internal MalletState ProcessLeftSampleForTesting(
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs)
    {
        EnsureMapperInitializedForTesting();
        return ProcessSample(0, sumX, sumY, pixelCount, timestampMs, leftFilter);
    }

    internal MalletState ProcessRightSampleForTesting(
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs)
    {
        EnsureMapperInitializedForTesting();
        return ProcessSample(1, sumX, sumY, pixelCount, timestampMs, rightFilter);
    }

    internal void SetPlayContextForTesting(PlayContextSnapshot context)
    {
        playContext = context;
    }

    internal void ConfigureMapperForTesting(
        float width,
        float height,
        bool frontFacing,
        int rotationDegrees = 0,
        bool verticalMirror = false,
        bool preOrientedPixels = false)
    {
        ConfigureCameraCalibration(
            Mathf.RoundToInt(Mathf.Max(1.0f, width)),
            Mathf.RoundToInt(Mathf.Max(1.0f, height)),
            frontFacing,
            rotationDegrees,
            verticalMirror,
            preOrientedPixels);
    }

    private void ConfigureCameraCalibration(
        int rawWidth,
        int rawHeight,
        bool frontFacing,
        int rotationDegrees,
        bool verticalMirror,
        bool preOrientedPixels)
    {
        int normalizedRotation = CoordinateMapper.NormalizeRightAngle(rotationDegrees);
        bool swapsAxes = normalizedRotation == 90 || normalizedRotation == 270;
        int orientedWidth = swapsAxes ? rawHeight : rawWidth;
        int orientedHeight = swapsAxes ? rawWidth : rawHeight;

        if (preOrientedPixels)
        {
            // MalletTracker.compute already applies VerticallyMirrored then ClockwiseRotation.
            coordinateMapper.SetupCamera(
                orientedWidth,
                orientedHeight,
                frontFacing,
                0,
                false);
        }
        else
        {
            coordinateMapper.SetupCamera(
                rawWidth,
                rawHeight,
                frontFacing,
                normalizedRotation,
                verticalMirror);
        }

        ResolveCalibrationBoundsForOrientedFrame(
            rawWidth,
            rawHeight,
            normalizedRotation,
            verticalMirror,
            out Vector2 effectivePixelMin,
            out Vector2 effectivePixelMax);
        coordinateMapper.UpdateCalibration(
            effectivePixelMin,
            effectivePixelMax,
            areaMin,
            areaMax,
            worldMin,
            worldMax);

        configuredRawWidth = rawWidth;
        configuredRawHeight = rawHeight;
        configuredWidth = orientedWidth;
        configuredHeight = orientedHeight;
        configuredRotation = normalizedRotation;
        configuredVerticallyMirrored = verticalMirror;
        cameraCalibrationReady = true;

        if (hasCustomCalibration)
        {
            if (!hasCalibrationFrameSpec)
            {
                calibratedOrientedWidth = orientedWidth;
                calibratedOrientedHeight = orientedHeight;
                calibratedRotation = normalizedRotation;
                calibratedVerticallyMirrored = verticalMirror;
                hasCalibrationFrameSpec = true;
                recalibrationRequired = false;
            }
            else if (calibratedOrientedWidth != orientedWidth
                || calibratedOrientedHeight != orientedHeight
                || calibratedRotation != normalizedRotation
                || calibratedVerticallyMirrored != verticalMirror)
            {
                recalibrationRequired = true;
                leftFilter.Clear();
                rightFilter.Clear();
            }
            else
            {
                recalibrationRequired = false;
            }
        }
    }

    private void ResolveCalibrationBoundsForOrientedFrame(
        int rawWidth,
        int rawHeight,
        int normalizedRotation,
        bool verticalMirror,
        out Vector2 resolvedMin,
        out Vector2 resolvedMax)
    {
        if (!hasCustomCalibration && (normalizedRotation != 0 || verticalMirror))
        {
            Vector2 c0 = CoordinateMapper.NormalizePixelPosition(
                new Vector2(pixelMin.x, pixelMin.y), rawWidth, rawHeight, normalizedRotation, verticalMirror);
            Vector2 c1 = CoordinateMapper.NormalizePixelPosition(
                new Vector2(pixelMax.x, pixelMin.y), rawWidth, rawHeight, normalizedRotation, verticalMirror);
            Vector2 c2 = CoordinateMapper.NormalizePixelPosition(
                new Vector2(pixelMin.x, pixelMax.y), rawWidth, rawHeight, normalizedRotation, verticalMirror);
            Vector2 c3 = CoordinateMapper.NormalizePixelPosition(
                new Vector2(pixelMax.x, pixelMax.y), rawWidth, rawHeight, normalizedRotation, verticalMirror);

            resolvedMin = Vector2.Min(Vector2.Min(c0, c1), Vector2.Min(c2, c3));
            resolvedMax = Vector2.Max(Vector2.Max(c0, c1), Vector2.Max(c2, c3));
            return;
        }

        resolvedMin = pixelMin;
        resolvedMax = pixelMax;
    }

    internal bool HasAnyPendingReadbackForTesting()
    {
        for (int i = 0; i < ReadbackSlotCount; i++)
        {
            if (readbackPending[i])
            {
                return true;
            }
        }
        return false;
    }

    internal void MarkReadbackPendingForTesting(int slot)
    {
        readbackPending[slot] = true;
    }

    internal void ReleaseResourcesForTesting()
    {
        shuttingDown = false;
        ReleaseResources();
    }

    private void EnsureMapperInitializedForTesting()
    {
        if (!cameraCalibrationReady)
        {
            ConfigureMapperForTesting(1280.0f, 720.0f, false);
        }
    }

    private static MalletState TrackingLostState(int malletId, double timestampMs)
    {
        return new MalletState
        {
            MalletId = malletId,
            Position = Vector3.zero,
            Velocity = Vector3.zero,
            Confidence = 0.0f,
            TimestampMs = timestampMs
        };
    }

    private void OnDisable()
    {
        GameEventBus.OnContextVersionChanged -= ClearPreviousPlayContext;
        GameEventBus.OnPlayContextProposed -= ApplyPlayContext;
        playContext = null;
        GameEventBus.OnCalibrationCompleted -= ApplyCalibration;
        GameEventBus.OnCalibrationReset -= ResetCalibrationToDefaults;
        GameEventBus.OnMalletColorCalibrationUpdated -= ApplyColorCalibration;
        GameEventBus.OnMalletColorCalibrationReset -= ResetColorCalibrationToDefaults;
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

        for (int i = 0; i < ReadbackSlotCount; i++)
        {
            if (readbackPending[i])
            {
                if (readbackRequestActive[i] && !readbackRequests[i].done)
                {
                    readbackRequests[i].WaitForCompletion();
                }
                readbackPending[i] = false;
            }
            readbackRequestActive[i] = false;
            readbackRequests[i] = default;
            dispatchTimestamps[i] = 0.0;
            dispatchVersions[i] = 0;
            dispatchSessions[i] = Guid.Empty;
        }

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

        leftFilter.Clear();
        rightFilter.Clear();
        ClearTrackedSampleHistory();
        filterVersion = 0;
        nextReadbackSlot = 0;
        sessionId = Guid.Empty;
        cameraCalibrationReady = false;
        configuredRawWidth = 0;
        configuredRawHeight = 0;
        configuredWidth = 0;
        configuredHeight = 0;
        configuredRotation = 0;
        configuredVerticallyMirrored = false;
        recalibrationRequired = false;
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
        recalibrationRequired = false;
        leftFilter.Clear();
        rightFilter.Clear();
        activeCalibrationDeviceName = ResolveCurrentDeviceName();
        activeCalibrationSessionId = ResolveCurrentSessionId();
        if (cameraCalibrationReady)
        {
            calibratedOrientedWidth = configuredWidth;
            calibratedOrientedHeight = configuredHeight;
            calibratedRotation = configuredRotation;
            calibratedVerticallyMirrored = configuredVerticallyMirrored;
            hasCalibrationFrameSpec = true;
            coordinateMapper.UpdateCalibration(
                pixelMin,
                pixelMax,
                areaMin,
                areaMax,
                worldMin,
                worldMax);
        }
        else
        {
            hasCalibrationFrameSpec = false;
        }

        PublishTrackingHistoryBreakForBothMallets();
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
        hasCalibrationFrameSpec = false;
        recalibrationRequired = false;
        leftFilter.Clear();
        rightFilter.Clear();
        if (cameraCalibrationReady)
        {
            ResolveCalibrationBoundsForOrientedFrame(
                configuredRawWidth,
                configuredRawHeight,
                configuredRotation,
                configuredVerticallyMirrored,
                out Vector2 effectivePixelMin,
                out Vector2 effectivePixelMax);
            coordinateMapper.UpdateCalibration(
                effectivePixelMin,
                effectivePixelMax,
                areaMin,
                areaMax,
                worldMin,
                worldMax);
        }

        PublishTrackingHistoryBreakForBothMallets();
    }

    public void ApplyColorCalibration(int malletId, Vector3 lowerHsv, Vector3 upperHsv)
    {
        EnsureDefaultCalibrationCaptured();
        if (!IsFiniteVector(lowerHsv) || !IsFiniteVector(upperHsv))
        {
            return;
        }

        Vector3 clampedLower = ClampHsv(lowerHsv);
        Vector3 clampedUpper = ClampHsv(upperHsv);
        if (malletId == 0)
        {
            leftLowerHSV = clampedLower;
            leftUpperHSV = clampedUpper;
            leftFilter.Clear();
            hasLastCentroid[0] = false;
            lastCentroids[0] = Vector2.zero;
        }
        else if (malletId == 1)
        {
            rightLowerHSV = clampedLower;
            rightUpperHSV = clampedUpper;
            rightFilter.Clear();
            hasLastCentroid[1] = false;
            lastCentroids[1] = Vector2.zero;
        }
        else
        {
            return;
        }

        if (hasTrackedSampleHistory[malletId])
        {
            double timestampMs = lastTrackedSampleTimestampMs[malletId];
            hasTrackedSampleHistory[malletId] = false;
            if (double.IsFinite(timestampMs))
            {
                GameEventBus.PublishTrackingLost(malletId, timestampMs);
            }
        }
    }

    public void ResetColorCalibrationToDefaults()
    {
        EnsureDefaultCalibrationCaptured();
        leftLowerHSV = defaultLeftLowerHSV;
        leftUpperHSV = defaultLeftUpperHSV;
        rightLowerHSV = defaultRightLowerHSV;
        rightUpperHSV = defaultRightUpperHSV;
        leftFilter.Clear();
        rightFilter.Clear();
        for (int i = 0; i < MalletCount; i++)
        {
            hasLastCentroid[i] = false;
            lastCentroids[i] = Vector2.zero;
        }

        PublishTrackingHistoryBreakForBothMallets();
    }

    private static bool IsFiniteVector(Vector3 value) =>
        float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

    private static Vector3 ClampHsv(Vector3 hsv) =>
        new Vector3(Mathf.Clamp01(hsv.x), Mathf.Clamp01(hsv.y), Mathf.Clamp01(hsv.z));

    private void ClearTrackedSampleHistory()
    {
        for (int i = 0; i < MalletCount; i++)
        {
            hasTrackedSampleHistory[i] = false;
            lastTrackedSampleTimestampMs[i] = 0.0;
            hasLastCentroid[i] = false;
            lastCentroids[i] = Vector2.zero;
        }
    }

    private void RecordTrackedSample(int malletId, double timestampMs, Vector2 centroid)
    {
        if (malletId >= 0 && malletId < MalletCount && double.IsFinite(timestampMs))
        {
            hasTrackedSampleHistory[malletId] = true;
            lastTrackedSampleTimestampMs[malletId] = timestampMs;
            hasLastCentroid[malletId] = true;
            lastCentroids[malletId] = centroid;
        }
    }

    private void PublishTrackingLostForMallet(int malletId, double timestampMs)
    {
        if (malletId >= 0 && malletId < MalletCount)
        {
            hasTrackedSampleHistory[malletId] = false;
            hasLastCentroid[malletId] = false;
            lastCentroids[malletId] = Vector2.zero;
        }

        GameEventBus.PublishTrackingLost(malletId, timestampMs);
    }

    private void PublishTrackingHistoryBreakForBothMallets()
    {
        for (int malletId = 0; malletId < MalletCount; malletId++)
        {
            if (!hasTrackedSampleHistory[malletId])
            {
                continue;
            }

            double timestampMs = lastTrackedSampleTimestampMs[malletId];
            hasTrackedSampleHistory[malletId] = false;
            if (double.IsFinite(timestampMs))
            {
                GameEventBus.PublishTrackingLost(malletId, timestampMs);
            }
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
        Guid cameraSessionId,
        int rotationDegrees = 0,
        bool verticalMirror = false,
        bool preOrientedPixels = false)
    {
        EnsureDefaultCalibrationCaptured();
        PrepareCalibrationForDevice(deviceName, cameraSessionId);
        ConfigureCameraCalibration(
            width,
            height,
            frontFacing,
            rotationDegrees,
            verticalMirror,
            preOrientedPixels);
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
