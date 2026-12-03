using System;
using UnityEngine;
using UnityEngine.Rendering;

public enum TrackingFilterMode
{
    OneEuro = 0,
    Kalman = 1
}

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
    [Tooltip("Optional vertical flip override for non-standard camera drivers. Leave false (default) for Windows DX11 + DroidCam.")]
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
    [Min(0f)]
    public float roiMaxSearchRadiusPixels = 320.0f;
    [Min(0f)]
    public float roiVelocityExpansionFactor = 0.12f;
    [Range(0.1f, 0.9f)]
    public float roiBackgroundFloodRatio = 0.35f;
    [Min(0f)]
    public float leftRightExclusionRadiusPixels = 48.0f;
    public TrackingFilterMode filterMode = TrackingFilterMode.OneEuro;
    [Min(0.01f)]
    public float oneEuroMinCutoff = 1.8f;
    [Min(0.0f)]
    public float oneEuroBeta = 1.2f;
    [Min(0.01f)]
    public float oneEuroDCutoff = 1.0f;
    [Range(0.0f, 1.0f)]
    public float processNoise = 0.05f;
    [Min(0.0001f)]
    public float measurementNoise = 0.5f;

    [Header("World calibration")]
    public Vector2 pixelMin = new Vector2(200.0f, 200.0f);
    public Vector2 pixelMax = new Vector2(1080.0f, 520.0f);
    public double areaMin = 50.0;
    public double areaMax = 12000.0;
    public Vector3 worldMin = new Vector3(-5.0f, -3.0f, 0.0f);
    public Vector3 worldMax = new Vector3(5.0f, 3.0f, 2.0f);

    [Header("Watchdog")]
    [SerializeField] private float startTimeoutSeconds = 5.0f;
    [SerializeField] private float frameTimeoutSeconds = 2.0f;

    internal const int FullGridCols = 16;
    internal const int FullGridRows = 9;
    internal const int RoiGridDim = 8;
    internal const int OffsetLeftFullGrid = 16;
    internal const int OffsetRightFullGrid = 592;
    internal const int OffsetLeftRoiGrid = 1168;
    internal const int OffsetRightRoiGrid = 1424;
    internal const int ClusterBufferCount = 1680;

    private const int LegacyResultCount = 12;
    private const int ThreadsPerGroup = 8;
    private const int ReadbackSlotCount = 3;
    private const int MalletCount = 2;
    private const int MaxConsecutiveBadRoiFrames = 2;
    private const float MaxRoiPredictionSeconds = 0.05f;

    private WebCamTexture webCam;
    private RenderTexture prevFrameRt;
    private bool hasPrevFrame;
    private bool useClusterKernel;
    private bool hasCopyPrevKernel;
    private int copyPrevKernelIndex = -1;
    private int activeBufferCount = LegacyResultCount;
    private readonly ComputeBuffer[] resultBuffers = new ComputeBuffer[ReadbackSlotCount];
    private readonly bool[] readbackPending = new bool[ReadbackSlotCount];
    private readonly bool[] readbackRequestActive = new bool[ReadbackSlotCount];
    private readonly AsyncGPUReadbackRequest[] readbackRequests = new AsyncGPUReadbackRequest[ReadbackSlotCount];
    private readonly double[] dispatchTimestamps = new double[ReadbackSlotCount];
    private readonly uint[] clearData = new uint[ClusterBufferCount];
    private readonly long[] dispatchVersions = new long[ReadbackSlotCount];
    private readonly Guid[] dispatchSessions = new Guid[ReadbackSlotCount];
    private readonly long[] dispatchLeftCalibGen = new long[ReadbackSlotCount];
    private readonly long[] dispatchRightCalibGen = new long[ReadbackSlotCount];
    private readonly Vector4[] dispatchLeftRoi = new Vector4[ReadbackSlotCount];
    private readonly Vector4[] dispatchRightRoi = new Vector4[ReadbackSlotCount];
    private readonly int[] dispatchOrientedWidth = new int[ReadbackSlotCount];
    private readonly int[] dispatchOrientedHeight = new int[ReadbackSlotCount];
    private readonly long[] malletCalibrationGenerations = new long[MalletCount];
    private readonly bool[] hasTrackedSampleHistory = new bool[MalletCount];
    private readonly double[] lastTrackedSampleTimestampMs = new double[MalletCount];
    private readonly bool[] hasLastCentroid = new bool[MalletCount];
    private readonly Vector2[] lastCentroids = new Vector2[MalletCount];
    private readonly Vector2[] lastPixelVelocities = new Vector2[MalletCount];
    private readonly int[] consecutiveBadRoiFrames = new int[MalletCount];
    private readonly int[] consecutiveLostFrames = new int[MalletCount];
    private long filterVersion;
    private long frameSequence;
    private int nextReadbackSlot;
    private int kernelIndex;
    private readonly KalmanFilter3D leftFilter = new KalmanFilter3D();
    private readonly KalmanFilter3D rightFilter = new KalmanFilter3D();
    private readonly OneEuroFilter3D leftOneEuroFilter = new OneEuroFilter3D();
    private readonly OneEuroFilter3D rightOneEuroFilter = new OneEuroFilter3D();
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
        GameEventBus.OnCameraDeviceSelected += OnCameraDeviceSelected;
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
        ClearAllFilters();
        ClearTrackedSampleHistory();
        hasPrevFrame = false;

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

        useClusterKernel = trackerShader.HasKernel("CSTrackCluster");
        kernelIndex = useClusterKernel
            ? trackerShader.FindKernel("CSTrackCluster")
            : trackerShader.FindKernel("CSMain");
        hasCopyPrevKernel = trackerShader.HasKernel("CSCopyPrevFrame");
        copyPrevKernelIndex = hasCopyPrevKernel ? trackerShader.FindKernel("CSCopyPrevFrame") : -1;
        activeBufferCount = useClusterKernel ? ClusterBufferCount : LegacyResultCount;

        for (int i = 0; i < ReadbackSlotCount; i++)
        {
            resultBuffers[i] = new ComputeBuffer(activeBufferCount, sizeof(uint));
            readbackPending[i] = false;
            readbackRequestActive[i] = false;
            readbackRequests[i] = default;
            dispatchTimestamps[i] = 0.0;
            dispatchVersions[i] = 0;
            dispatchSessions[i] = Guid.Empty;
            dispatchLeftCalibGen[i] = 0;
            dispatchRightCalibGen[i] = 0;
            dispatchLeftRoi[i] = Vector4.zero;
            dispatchRightRoi[i] = Vector4.zero;
            dispatchOrientedWidth[i] = 0;
            dispatchOrientedHeight[i] = 0;
        }
        nextReadbackSlot = 0;

        leftFilter.SetNoiseParameters(processNoise, measurementNoise);
        rightFilter.SetNoiseParameters(processNoise, measurementNoise);
        leftOneEuroFilter.SetParameters(oneEuroMinCutoff, oneEuroBeta, oneEuroDCutoff);
        rightOneEuroFilter.SetParameters(oneEuroMinCutoff, oneEuroBeta, oneEuroDCutoff);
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
        selectedDevice = default;
        if (devices == null || devices.Length == 0)
        {
            return false;
        }

        if (!CameraDeviceSelector.TryResolvePreferredDevice(
            devices,
            cameraDeviceName,
            out string resolvedName,
            out bool fellBackToAuto))
        {
            return false;
        }

        for (int i = 0; i < devices.Length; i++)
        {
            if (string.Equals(devices[i].name, resolvedName, StringComparison.Ordinal))
            {
                selectedDevice = devices[i];
                if (fellBackToAuto)
                {
                    Debug.LogWarning(
                        $"Requested camera '{cameraDeviceName}' is offline; falling back to '{selectedDevice.name}'.",
                        this);
                }
                else if (string.IsNullOrEmpty(cameraDeviceName))
                {
                    Debug.Log(
                        $"Camera Device Name is automatic; selected '{selectedDevice.name}' by priority.",
                        this);
                }

                return true;
            }
        }

        return false;
    }

    private void OnCameraDeviceSelected(string deviceName)
    {
        SwitchCameraDevice(deviceName);
    }

    /// <summary>
    /// Hot-swaps the active WebCamTexture when the resolved target device changes at runtime.
    /// </summary>
    public void SwitchCameraDevice(string requestedDeviceName)
    {
        string nextRequested = requestedDeviceName ?? string.Empty;
        cameraDeviceName = nextRequested;

        if (shuttingDown || !isActiveAndEnabled || webCam == null)
        {
            return;
        }

        WebCamDevice[] devices = WebCamTexture.devices;
        if (!TrySelectCamera(devices, out WebCamDevice selectedDevice))
        {
            return;
        }

        if (string.Equals(webCam.deviceName, selectedDevice.name, StringComparison.Ordinal))
        {
            return;
        }

        Debug.Log($"GpuMalletTracker hot-switching camera: '{webCam.deviceName}' -> '{selectedDevice.name}'.", this);

        if (sessionId != Guid.Empty && !terminalStatePublished)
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
            dispatchSessions[i] = Guid.Empty;
        }

        webCam.Stop();
        webCam = null;

        hasPrevFrame = false;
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
        ClearAllFilters();
        ClearTrackedSampleHistory();

        sessionId = Guid.NewGuid();
        PrepareCalibrationForDevice(selectedDevice.name, sessionId);
        frontFacingCamera = selectedDevice.isFrontFacing;
        webCam = new WebCamTexture(selectedDevice.name, 1280, 720, 60);
        webCam.Play();
        sessionStartMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        lastFrameReceivedMs = sessionStartMs;
        PublishCameraInputState(CameraInputState.Waiting, CameraInputError.None, null, sessionStartMs);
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
            bool textureStartsAtTopLog = ResolveTextureStartsAtTop(invertVerticalTracking);
            Debug.Log(
                $"GpuMalletTracker frame geometry: raw={webCam.width}x{webCam.height}, oriented={orientedWidth}x{orientedHeight}, rot={clockwiseRotation}, vMirror={verticallyMirrored}, uvStartsAtTop={SystemInfo.graphicsUVStartsAtTop}, textureStartsAtTop={textureStartsAtTopLog}, invertVertical={invertVerticalTracking}.",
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
        resultBuffer.SetData(clearData, 0, 0, activeBufferCount);
        trackerShader.SetTexture(kernelIndex, "InputTexture", webCam);
        trackerShader.SetVector("LeftLowerHSV", leftLowerHSV);
        trackerShader.SetVector("LeftUpperHSV", leftUpperHSV);
        trackerShader.SetVector("RightLowerHSV", rightLowerHSV);
        trackerShader.SetVector("RightUpperHSV", rightUpperHSV);
        trackerShader.SetInt("ClockwiseRotation", clockwiseRotation);
        trackerShader.SetInt("VerticallyMirrored", verticallyMirrored ? 1 : 0);
        bool textureStartsAtTop = ResolveTextureStartsAtTop(invertVerticalTracking);
        trackerShader.SetInt("TextureStartsAtTop", textureStartsAtTop ? 1 : 0);
        trackerShader.SetInt("ConvertLinearToSrgb", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
        Vector4 leftRoiVec = BuildRoiVector(0, nowMs, orientedWidth, orientedHeight);
        Vector4 rightRoiVec = BuildRoiVector(1, nowMs, orientedWidth, orientedHeight);
        trackerShader.SetVector("LeftRoi", leftRoiVec);
        trackerShader.SetVector("RightRoi", rightRoiVec);
        if (useClusterKernel)
        {
            EnsurePrevFrameTexture(webCam.width, webCam.height);
            trackerShader.SetTexture(kernelIndex, "PrevTexture", prevFrameRt != null ? (Texture)prevFrameRt : webCam);
            trackerShader.SetInt("HasPrevFrame", hasPrevFrame && prevFrameRt != null ? 1 : 0);
            Vector4 leftExclusion = BuildLeftExclusionVector();
            trackerShader.SetVector("LeftExclusion", leftExclusion);
            trackerShader.SetBuffer(kernelIndex, "ClusterBuffer", resultBuffer);
        }
        else
        {
            trackerShader.SetBuffer(kernelIndex, "ResultBuffer", resultBuffer);
        }

        int threadGroupsX = Mathf.CeilToInt(webCam.width / (float)ThreadsPerGroup);
        int threadGroupsY = Mathf.CeilToInt(webCam.height / (float)ThreadsPerGroup);
        trackerShader.Dispatch(kernelIndex, threadGroupsX, threadGroupsY, 1);

        if (useClusterKernel && prevFrameRt != null)
        {
            if (hasCopyPrevKernel && prevFrameRt.enableRandomWrite)
            {
                trackerShader.SetTexture(copyPrevKernelIndex, "InputTexture", webCam);
                trackerShader.SetTexture(copyPrevKernelIndex, "PrevTextureOut", prevFrameRt);
                trackerShader.Dispatch(copyPrevKernelIndex, threadGroupsX, threadGroupsY, 1);
            }
            else
            {
                Graphics.Blit(webCam, prevFrameRt);
            }
            hasPrevFrame = true;
        }

        double timestampMs = Time.realtimeSinceStartupAsDouble * 1000.0;
        dispatchVersions[slot] = GameEventBus.ContextVersion;
        dispatchTimestamps[slot] = timestampMs;
        dispatchSessions[slot] = sessionId;
        dispatchLeftCalibGen[slot] = malletCalibrationGenerations[0];
        dispatchRightCalibGen[slot] = malletCalibrationGenerations[1];
        dispatchLeftRoi[slot] = leftRoiVec;
        dispatchRightRoi[slot] = rightRoiVec;
        dispatchOrientedWidth[slot] = orientedWidth;
        dispatchOrientedHeight[slot] = orientedHeight;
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
            ClearAllFilters();
            ClearTrackedSampleHistory();
            filterVersion = version;
        }

        var resultData = request.GetData<uint>();
        if (!resultData.IsCreated || resultData.Length < activeBufferCount)
        {
            return;
        }

        double timestampMs = dispatchTimestamps[slot];
        bool leftGenMatch = dispatchLeftCalibGen[slot] == malletCalibrationGenerations[0];
        bool rightGenMatch = dispatchRightCalibGen[slot] == malletCalibrationGenerations[1];

        MalletState leftState;
        bool leftValidForExclusion = false;
        Vector2 confirmedLeftCentroid = Vector2.zero;

        if (!leftGenMatch)
        {
            leftState = TrackingLostState(0, timestampMs);
        }
        else if (useClusterKernel && resultData.Length >= ClusterBufferCount)
        {
            ExtractMalletObservationFromClusterBuffer(
                resultData,
                0,
                dispatchLeftRoi[slot],
                dispatchOrientedWidth[slot],
                dispatchOrientedHeight[slot],
                hasExclusion: false,
                exclusionCenter: Vector2.zero,
                exclusionRadius: 0.0f,
                out Vector2 leftCentroid,
                out uint leftCount,
                out MalletTrackingMode leftMode);
            leftState = ProcessCentroidSample(
                0,
                leftCentroid,
                leftCount,
                timestampMs,
                leftMode);
            if (leftState.Confidence > 0.0f)
            {
                leftValidForExclusion = true;
                confirmedLeftCentroid = leftCentroid;
            }
        }
        else
        {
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
            MalletTrackingMode leftMode = (roiActive && hasLastCentroid[0] && resultData[8] > minPixelArea)
                ? MalletTrackingMode.Roi
                : (leftCount > minPixelArea ? MalletTrackingMode.Full : MalletTrackingMode.Lost);
            leftState = ProcessSample(
                0,
                leftSumX,
                leftSumY,
                leftCount,
                timestampMs,
                leftFilter,
                leftMode);
            if (leftState.Confidence > 0.0f && leftCount > 0u)
            {
                leftValidForExclusion = true;
                confirmedLeftCentroid = new Vector2(leftSumX / (float)leftCount, leftSumY / (float)leftCount);
            }
        }

        MalletState rightState;
        if (!rightGenMatch)
        {
            rightState = TrackingLostState(1, timestampMs);
        }
        else if (useClusterKernel && resultData.Length >= ClusterBufferCount)
        {
            ExtractMalletObservationFromClusterBuffer(
                resultData,
                1,
                dispatchRightRoi[slot],
                dispatchOrientedWidth[slot],
                dispatchOrientedHeight[slot],
                hasExclusion: leftValidForExclusion && leftRightExclusionRadiusPixels > 0.0f,
                exclusionCenter: confirmedLeftCentroid,
                exclusionRadius: leftRightExclusionRadiusPixels,
                out Vector2 rightCentroid,
                out uint rightCount,
                out MalletTrackingMode rightMode);
            rightState = ProcessCentroidSample(
                1,
                rightCentroid,
                rightCount,
                timestampMs,
                rightMode);
        }
        else
        {
            bool roiActive = roiSearchRadiusPixels > 0.0f;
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
            MalletTrackingMode rightMode = (roiActive && hasLastCentroid[1] && resultData[11] > minPixelArea)
                ? MalletTrackingMode.Roi
                : (rightCount > minPixelArea ? MalletTrackingMode.Full : MalletTrackingMode.Lost);
            rightState = ProcessSample(
                1,
                rightSumX,
                rightSumY,
                rightCount,
                timestampMs,
                rightFilter,
                rightMode);
        }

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

    internal static bool IsRoiFlooded(uint roiTotalRawCount, float roiRadiusPixels, float floodRatio)
    {
        if (roiRadiusPixels <= 0.0f || floodRatio <= 0.0f)
        {
            return false;
        }

        float roiArea = Mathf.PI * roiRadiusPixels * roiRadiusPixels;
        return roiTotalRawCount > roiArea * floodRatio;
    }

    private void ExtractMalletObservationFromClusterBuffer(
        Unity.Collections.NativeArray<uint> buffer,
        int malletId,
        Vector4 roiVec,
        int orientedWidth,
        int orientedHeight,
        bool hasExclusion,
        Vector2 exclusionCenter,
        float exclusionRadius,
        out Vector2 centroid,
        out uint pixelCount,
        out MalletTrackingMode mode)
    {
        centroid = Vector2.zero;
        pixelCount = 0u;
        mode = MalletTrackingMode.Lost;

        bool roiWasActive = roiVec.w > 0.5f && roiVec.z > 0.0f && hasLastCentroid[malletId];
        uint roiRawTotal = malletId == 0 ? buffer[8] : buffer[11];

        if (roiWasActive)
        {
            bool flooded = IsRoiFlooded(roiRawTotal, roiVec.z, roiBackgroundFloodRatio);
            if (!flooded && roiRawTotal > minPixelArea)
            {
                int roiGridOffset = malletId == 0 ? OffsetLeftRoiGrid : OffsetRightRoiGrid;
                float roiOriginX = roiVec.x - roiVec.z;
                float roiOriginY = roiVec.y - roiVec.z;
                float roiSpan = 2.0f * roiVec.z;
                bool foundRoiCluster = TryExtractPeakCluster(
                    buffer,
                    roiGridOffset,
                    RoiGridDim,
                    RoiGridDim,
                    roiOriginX,
                    roiOriginY,
                    roiSpan,
                    roiSpan,
                    hasExclusion,
                    exclusionCenter,
                    exclusionRadius,
                    out Vector2 roiCentroid,
                    out uint roiClusterCount);

                bool sparseCluster = roiRawTotal > 0u && (roiClusterCount * 5u < roiRawTotal);
                bool hasLiveContext = playContext != null && playContext.Version == GameEventBus.ContextVersion;
                bool areaOversized = !hasLiveContext && double.IsFinite(coordinateMapper.AreaMax) && roiClusterCount > coordinateMapper.AreaMax;

                if (foundRoiCluster && roiClusterCount > minPixelArea && !sparseCluster && !areaOversized)
                {
                    consecutiveBadRoiFrames[malletId] = 0;
                    centroid = roiCentroid;
                    pixelCount = roiClusterCount;
                    mode = MalletTrackingMode.Roi;
                    return;
                }

                consecutiveBadRoiFrames[malletId]++;
                if (consecutiveBadRoiFrames[malletId] >= MaxConsecutiveBadRoiFrames || areaOversized)
                {
                    ResetMalletRoiState(malletId);
                }
            }
            else if (flooded)
            {
                // Immediate ROI deadlock escape when background floods >35% of ROI area.
                ResetMalletRoiState(malletId);
            }
        }

        // Full-Frame peak-cell density clustering fallback
        int fullGridOffset = malletId == 0 ? OffsetLeftFullGrid : OffsetRightFullGrid;
        float frameW = Mathf.Max(1.0f, orientedWidth > 0 ? orientedWidth : configuredWidth);
        float frameH = Mathf.Max(1.0f, orientedHeight > 0 ? orientedHeight : configuredHeight);
        if (TryExtractPeakCluster(
            buffer,
            fullGridOffset,
            FullGridCols,
            FullGridRows,
            0.0f,
            0.0f,
            frameW,
            frameH,
            hasExclusion,
            exclusionCenter,
            exclusionRadius,
            out Vector2 fullCentroid,
            out uint fullClusterCount))
        {
            if (fullClusterCount > minPixelArea)
            {
                centroid = fullCentroid;
                pixelCount = fullClusterCount;
                mode = MalletTrackingMode.Full;
                return;
            }
        }

        pixelCount = malletId == 0 ? buffer[2] : buffer[5];
        mode = MalletTrackingMode.Lost;
    }

    internal static bool TryExtractPeakCluster(
        Unity.Collections.NativeArray<uint> buffer,
        int gridOffset,
        int cols,
        int rows,
        float originX,
        float originY,
        float spanX,
        float spanY,
        bool hasExclusion,
        Vector2 exclusionCenter,
        float exclusionRadius,
        out Vector2 centroid,
        out uint clusterRawCount)
    {
        centroid = Vector2.zero;
        clusterRawCount = 0u;
        float cellW = spanX / Mathf.Max(1, cols);
        float cellH = spanY / Mathf.Max(1, rows);
        float exclSq = exclusionRadius * exclusionRadius;

        int peakX = -1;
        int peakY = -1;
        uint bestWeight = 0u;

        for (int y = 0; y < rows; y++)
        {
            int rowBase = y * cols;
            for (int x = 0; x < cols; x++)
            {
                int idx = gridOffset + (rowBase + x) * 4;
                uint w = buffer[idx + 2];
                if (w <= bestWeight)
                {
                    continue;
                }

                if (hasExclusion)
                {
                    float cx = originX + (x + 0.5f) * cellW;
                    float cy = originY + (y + 0.5f) * cellH;
                    float dx = cx - exclusionCenter.x;
                    float dy = cy - exclusionCenter.y;
                    if (dx * dx + dy * dy <= exclSq)
                    {
                        continue;
                    }
                }

                bestWeight = w;
                peakX = x;
                peakY = y;
            }
        }

        if (peakX < 0 || bestWeight == 0u)
        {
            return false;
        }

        ulong totalWeightedX = 0ul;
        ulong totalWeightedY = 0ul;
        ulong totalWeight = 0ul;
        uint totalRaw = 0u;

        int minY = peakY > 0 ? peakY - 1 : 0;
        int maxY = peakY + 1 < rows ? peakY + 1 : rows - 1;
        int minX = peakX > 0 ? peakX - 1 : 0;
        int maxX = peakX + 1 < cols ? peakX + 1 : cols - 1;

        for (int y = minY; y <= maxY; y++)
        {
            int rowBase = y * cols;
            for (int x = minX; x <= maxX; x++)
            {
                if (hasExclusion)
                {
                    float cx = originX + (x + 0.5f) * cellW;
                    float cy = originY + (y + 0.5f) * cellH;
                    float dx = cx - exclusionCenter.x;
                    float dy = cy - exclusionCenter.y;
                    if (dx * dx + dy * dy <= exclSq)
                    {
                        continue;
                    }
                }

                int idx = gridOffset + (rowBase + x) * 4;
                uint w = buffer[idx + 2];
                if (w == 0u)
                {
                    continue;
                }

                totalWeightedX += buffer[idx + 0];
                totalWeightedY += buffer[idx + 1];
                totalWeight += w;
                totalRaw += buffer[idx + 3];
            }
        }

        if (totalWeight == 0ul || totalRaw == 0u)
        {
            return false;
        }

        centroid = new Vector2(
            (float)(totalWeightedX / (double)totalWeight),
            (float)(totalWeightedY / (double)totalWeight));
        clusterRawCount = totalRaw;
        return float.IsFinite(centroid.x) && float.IsFinite(centroid.y);
    }

    internal Vector4 BuildRoiVector(int malletId, double nowMs, int frameWidth, int frameHeight)
    {
        if (roiSearchRadiusPixels <= 0.0f || malletId < 0 || malletId >= MalletCount || !hasLastCentroid[malletId])
        {
            return Vector4.zero;
        }

        Vector2 center = lastCentroids[malletId];
        Vector2 vel = lastPixelVelocities[malletId];
        float dtPredict = 0.0f;
        if (hasTrackedSampleHistory[malletId] && double.IsFinite(nowMs) && double.IsFinite(lastTrackedSampleTimestampMs[malletId]))
        {
            double elapsedSec = (nowMs - lastTrackedSampleTimestampMs[malletId]) / 1000.0;
            if (elapsedSec > 0.0)
            {
                dtPredict = Mathf.Min((float)elapsedSec, MaxRoiPredictionSeconds);
            }
        }

        Vector2 predicted = center + vel * dtPredict;
        if (frameWidth > 0 && frameHeight > 0)
        {
            predicted.x = Mathf.Clamp(predicted.x, 0.0f, frameWidth - 1.0f);
            predicted.y = Mathf.Clamp(predicted.y, 0.0f, frameHeight - 1.0f);
        }

        float speed = vel.magnitude;
        float maxRadius = Mathf.Max(roiSearchRadiusPixels, roiMaxSearchRadiusPixels);
        float dynamicRadius = Mathf.Clamp(
            roiSearchRadiusPixels + speed * Mathf.Max(0.0f, roiVelocityExpansionFactor),
            roiSearchRadiusPixels,
            maxRadius);
        return new Vector4(predicted.x, predicted.y, dynamicRadius, 1.0f);
    }

    private Vector4 BuildLeftExclusionVector()
    {
        if (leftRightExclusionRadiusPixels <= 0.0f || !hasLastCentroid[0])
        {
            return Vector4.zero;
        }

        Vector2 leftPos = lastCentroids[0];
        return new Vector4(leftPos.x, leftPos.y, leftRightExclusionRadiusPixels, 1.0f);
    }

    /// <summary>
    /// Unity WebCamTexture exposes row 0 at the bottom of the texture (matching RawImage UV v=0 at bottom)
    /// when videoVerticallyMirrored is false, including on Windows DX11.
    /// CoordinateMapper expects top-down coordinates (y=0 at top), so TextureStartsAtTop defaults to false.
    /// </summary>
    internal static bool ResolveTextureStartsAtTop(bool invertVerticalOverride)
    {
        return invertVerticalOverride;
    }

    private void EnsurePrevFrameTexture(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (prevFrameRt != null && (prevFrameRt.width != width || prevFrameRt.height != height))
        {
            prevFrameRt.Release();
            Destroy(prevFrameRt);
            prevFrameRt = null;
            hasPrevFrame = false;
        }

        if (prevFrameRt == null)
        {
            prevFrameRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            prevFrameRt.Create();
            hasPrevFrame = false;
        }
    }

    internal MalletState ProcessSample(
        int malletId,
        uint sumX,
        uint sumY,
        uint pixelCount,
        double timestampMs,
        KalmanFilter3D filter,
        MalletTrackingMode trackingMode = MalletTrackingMode.Full)
    {
        if (pixelCount <= minPixelArea || !double.IsFinite(timestampMs))
        {
            ClearFilterForMallet(malletId);
            PublishDiagnostic(malletId, pixelCount, MalletTrackingMode.Lost, timestampMs);
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        Vector2 centroid = new Vector2(
            sumX / (float)pixelCount,
            sumY / (float)pixelCount);
        return ProcessCentroidSample(malletId, centroid, pixelCount, timestampMs, trackingMode);
    }

    internal MalletState ProcessCentroidSample(
        int malletId,
        Vector2 centroid,
        uint pixelCount,
        double timestampMs,
        MalletTrackingMode trackingMode)
    {
        if (pixelCount <= minPixelArea || !double.IsFinite(timestampMs)
            || !float.IsFinite(centroid.x) || !float.IsFinite(centroid.y))
        {
            ClearFilterForMallet(malletId);
            PublishDiagnostic(malletId, pixelCount, MalletTrackingMode.Lost, timestampMs);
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
            ClearFilterForMallet(malletId);
            PublishDiagnostic(malletId, pixelCount, MalletTrackingMode.Lost, timestampMs);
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
            bool isOversize = !hasLiveContext
                && double.IsFinite(coordinateMapper.AreaMax)
                && pixelCount > coordinateMapper.AreaMax;
            ClearFilterForMallet(malletId);
            PublishDiagnostic(
                malletId,
                pixelCount,
                isOversize ? MalletTrackingMode.Oversize : MalletTrackingMode.Lost,
                timestampMs);
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        float confidence = hasLiveContext
            ? ComputeLiveContextConfidence(pixelCount, minPixelArea, coordinateMapper.AreaMax)
            : coordinateMapper.ComputeConfidence(pixelCount, minPixelArea);
        if (!float.IsFinite(confidence) || confidence <= 0.0f)
        {
            ClearFilterForMallet(malletId);
            PublishDiagnostic(malletId, pixelCount, MalletTrackingMode.Lost, timestampMs);
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        Vector3 smoothPosition;
        Vector3 smoothVelocity;
        if (filterMode == TrackingFilterMode.OneEuro)
        {
            OneEuroFilter3D oneEuro = malletId == 0 ? leftOneEuroFilter : rightOneEuroFilter;
            oneEuro.SetParameters(oneEuroMinCutoff, oneEuroBeta, oneEuroDCutoff);
            oneEuro.Update(rawWorldPosition, timestampMs, out smoothPosition, out smoothVelocity);
        }
        else
        {
            KalmanFilter3D kalman = malletId == 0 ? leftFilter : rightFilter;
            kalman.SetNoiseParameters(processNoise, measurementNoise);
            kalman.Update(rawWorldPosition, timestampMs, out smoothPosition, out smoothVelocity);
        }

        if (!KalmanFilter3D.IsFinite(smoothPosition) || !KalmanFilter3D.IsFinite(smoothVelocity))
        {
            ClearFilterForMallet(malletId);
            PublishDiagnostic(malletId, pixelCount, MalletTrackingMode.Lost, timestampMs);
            PublishTrackingLostForMallet(malletId, timestampMs);
            return TrackingLostState(malletId, timestampMs);
        }

        RecordTrackedSample(malletId, timestampMs, centroid);
        PublishDiagnostic(malletId, pixelCount, trackingMode, timestampMs);
        return new MalletState
        {
            MalletId = malletId,
            Position = smoothPosition,
            Velocity = smoothVelocity,
            Confidence = confidence,
            TimestampMs = timestampMs
        };
    }

    private static void PublishDiagnostic(int malletId, uint pixelCount, MalletTrackingMode mode, double timestampMs)
    {
        if (!double.IsFinite(timestampMs))
        {
            return;
        }

        GameEventBus.PublishMalletTrackingDiagnostic(new MalletTrackingDiagnostic
        {
            MalletId = malletId,
            PixelCount = pixelCount,
            Mode = mode,
            TimestampMs = timestampMs
        });
    }

    private void ClearFilterForMallet(int malletId)
    {
        if (malletId == 0)
        {
            leftFilter.Clear();
            leftOneEuroFilter.Clear();
        }
        else if (malletId == 1)
        {
            rightFilter.Clear();
            rightOneEuroFilter.Clear();
        }
    }

    private void ClearAllFilters()
    {
        leftFilter.Clear();
        rightFilter.Clear();
        leftOneEuroFilter.Clear();
        rightOneEuroFilter.Clear();
    }

    private void ResetMalletRoiState(int malletId)
    {
        if (malletId < 0 || malletId >= MalletCount)
        {
            return;
        }

        hasLastCentroid[malletId] = false;
        lastCentroids[malletId] = Vector2.zero;
        lastPixelVelocities[malletId] = Vector2.zero;
        consecutiveBadRoiFrames[malletId] = 0;
    }

    internal bool HasActiveRoiForTesting(int malletId) =>
        malletId >= 0 && malletId < MalletCount && hasLastCentroid[malletId];

    internal void ForceRoiStateForTesting(int malletId, Vector2 centroid, Vector2 pixelVelocity)
    {
        if (malletId >= 0 && malletId < MalletCount)
        {
            hasLastCentroid[malletId] = true;
            lastCentroids[malletId] = centroid;
            lastPixelVelocities[malletId] = pixelVelocity;
            consecutiveBadRoiFrames[malletId] = 0;
        }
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
                ClearAllFilters();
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
        GameEventBus.OnCameraDeviceSelected -= OnCameraDeviceSelected;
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

        if (prevFrameRt != null)
        {
            prevFrameRt.Release();
            if (Application.isPlaying)
            {
                Destroy(prevFrameRt);
            }
            else
            {
                DestroyImmediate(prevFrameRt);
            }
            prevFrameRt = null;
        }
        hasPrevFrame = false;

        for (int i = 0; i < resultBuffers.Length; i++)
        {
            if (resultBuffers[i] != null)
            {
                resultBuffers[i].Release();
                resultBuffers[i] = null;
            }
        }

        ClearAllFilters();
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
        ClearAllFilters();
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
        ClearAllFilters();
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
        }
        else if (malletId == 1)
        {
            rightLowerHSV = clampedLower;
            rightUpperHSV = clampedUpper;
        }
        else
        {
            return;
        }

        // Invalidate any in-flight GPU readbacks for this mallet and force Full-Frame search on next frame.
        malletCalibrationGenerations[malletId]++;
        ClearFilterForMallet(malletId);
        ResetMalletRoiState(malletId);
        consecutiveLostFrames[malletId] = 0;

        if (hasTrackedSampleHistory[malletId])
        {
            double timestampMs = lastTrackedSampleTimestampMs[malletId];
            hasTrackedSampleHistory[malletId] = false;
            if (double.IsFinite(timestampMs))
            {
                PublishDiagnostic(malletId, 0u, MalletTrackingMode.Lost, timestampMs);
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
        ClearAllFilters();
        for (int i = 0; i < MalletCount; i++)
        {
            malletCalibrationGenerations[i]++;
            ResetMalletRoiState(i);
            consecutiveLostFrames[i] = 0;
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
            ResetMalletRoiState(i);
            consecutiveLostFrames[i] = 0;
        }
    }

    private void RecordTrackedSample(int malletId, double timestampMs, Vector2 centroid)
    {
        if (malletId >= 0 && malletId < MalletCount && double.IsFinite(timestampMs))
        {
            if (hasLastCentroid[malletId] && hasTrackedSampleHistory[malletId])
            {
                double dtSec = (timestampMs - lastTrackedSampleTimestampMs[malletId]) / 1000.0;
                if (dtSec > 0.001 && dtSec < 0.25)
                {
                    Vector2 instVel = (centroid - lastCentroids[malletId]) / (float)dtSec;
                    if (float.IsFinite(instVel.x) && float.IsFinite(instVel.y))
                    {
                        lastPixelVelocities[malletId] = Vector2.Lerp(lastPixelVelocities[malletId], instVel, 0.5f);
                    }
                }
                else
                {
                    lastPixelVelocities[malletId] = Vector2.zero;
                }
            }
            else
            {
                lastPixelVelocities[malletId] = Vector2.zero;
            }

            hasTrackedSampleHistory[malletId] = true;
            lastTrackedSampleTimestampMs[malletId] = timestampMs;
            hasLastCentroid[malletId] = true;
            lastCentroids[malletId] = centroid;
            consecutiveLostFrames[malletId] = 0;
        }
    }

    private void PublishTrackingLostForMallet(int malletId, double timestampMs)
    {
        if (malletId >= 0 && malletId < MalletCount)
        {
            hasTrackedSampleHistory[malletId] = false;
            ResetMalletRoiState(malletId);
            consecutiveLostFrames[malletId]++;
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
