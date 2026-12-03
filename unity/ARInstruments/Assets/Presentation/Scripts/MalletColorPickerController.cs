using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Admin-only click-to-sample HSV color calibrator and live pixel-count / marker diagnostic bar.
/// Communicates exclusively through GameEventBus to preserve Presentation module boundaries.
/// </summary>
[DisallowMultipleComponent]
public sealed class MalletColorPickerController : MonoBehaviour, IPointerClickHandler
{
    private const string LeftLowerPrefKey = "ARInstruments.MalletColor.LeftLower";
    private const string LeftUpperPrefKey = "ARInstruments.MalletColor.LeftUpper";
    private const string RightLowerPrefKey = "ARInstruments.MalletColor.RightLower";
    private const string RightUpperPrefKey = "ARInstruments.MalletColor.RightUpper";
    private const int SampleRadiusPixels = 3;
    private const int CoreRadiusPixels = 1;

    public bool PersistCalibration { get; set; } = true;

    private CameraDisplayView display;
    private ScreenControlBar controlBar;
    private ScreenControlState boundState;
    private LiveMarkerAxes markerAxes;

    private Texture latestTexture;
    private int latestRotation;
    private bool latestVerticallyMirrored;
    private Color32[] pixelBuffer;

    private int pendingMalletId = -1;
    private uint leftAreaPixels;
    private uint rightAreaPixels;
    private MalletTrackingMode leftMode = MalletTrackingMode.Lost;
    private MalletTrackingMode rightMode = MalletTrackingMode.Lost;
    private double leftTimestampMs = double.NegativeInfinity;
    private double rightTimestampMs = double.NegativeInfinity;
    private bool hasLastPickedHsv;
    private int lastPickedMalletId = -1;
    private Vector3 lastPickedLowerHsv;
    private Vector3 lastPickedUpperHsv;
    private bool diagnosticDirty = true;

    private GameObject toolbarRoot;
    private RectTransform safeArea;
    private Rect lastAppliedSafeArea;
    private int lastScreenWidth;
    private int lastScreenHeight;
    private GameObject pickOverlay;
    private Text leftButtonLabel;
    private Text rightButtonLabel;
    private Text diagnosticLabel;
    private Font ownedFont;

    internal void Bind(CameraDisplayView targetDisplay, ScreenControlBar targetBar, LiveMarkerAxes targetAxes)
    {
        display = targetDisplay;
        controlBar = targetBar;
        markerAxes = targetAxes;

        EnsureUiBuilt();
        BindControlState();
        ApplySavedCalibrationIfAny();
        RefreshUi();
    }

    internal void UpdateFrame(CameraFrameData frame)
    {
        latestTexture = frame.Texture;
        latestRotation = frame.ClockwiseRotation;
        latestVerticallyMirrored = frame.VerticallyMirrored;
    }

    internal void ClearFrame()
    {
        latestTexture = null;
        CancelPicking();
    }

    private void OnEnable()
    {
        GameEventBus.OnRawMalletSample += OnRawMalletSample;
        GameEventBus.OnTrackingLostAt += OnTrackingLostAt;
        GameEventBus.OnMalletTrackingDiagnostic += OnMalletTrackingDiagnostic;
        GameEventBus.OnMalletColorCalibrationUpdated += OnMalletColorCalibrationUpdated;
        GameEventBus.OnMalletColorCalibrationReset += OnMalletColorCalibrationReset;
        BindControlState();
        ApplySavedCalibrationIfAny();
        RefreshUi();
    }

    private void OnDisable()
    {
        GameEventBus.OnRawMalletSample -= OnRawMalletSample;
        GameEventBus.OnTrackingLostAt -= OnTrackingLostAt;
        GameEventBus.OnMalletTrackingDiagnostic -= OnMalletTrackingDiagnostic;
        GameEventBus.OnMalletColorCalibrationUpdated -= OnMalletColorCalibrationUpdated;
        GameEventBus.OnMalletColorCalibrationReset -= OnMalletColorCalibrationReset;
        UnbindControlState();
        latestTexture = null;
        CancelPicking();
        if (toolbarRoot != null)
        {
            toolbarRoot.SetActive(false);
        }
    }

    private void OnDestroy()
    {
        if (ownedFont != null)
        {
            Destroy(ownedFont);
            ownedFont = null;
        }
    }

    private void Update()
    {
        ApplySafeArea();
        if (toolbarRoot != null && toolbarRoot.activeSelf && (diagnosticDirty || markerAxes != null))
        {
            RefreshDiagnosticText();
        }
    }

    private void ApplySafeArea()
    {
        if (safeArea == null || Screen.width <= 0 || Screen.height <= 0)
        {
            return;
        }

        Rect safe = Screen.safeArea;
        if (safe == lastAppliedSafeArea && Screen.width == lastScreenWidth && Screen.height == lastScreenHeight)
        {
            return;
        }

        lastAppliedSafeArea = safe;
        lastScreenWidth = Screen.width;
        lastScreenHeight = Screen.height;
        safeArea.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
        safeArea.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
        safeArea.offsetMin = Vector2.zero;
        safeArea.offsetMax = Vector2.zero;
    }

    private void BindControlState()
    {
        UnbindControlState();
        ScreenControlBar resolved = ScreenControlBar.Resolve(this, controlBar);
        if (resolved == null)
        {
            return;
        }

        boundState = resolved.State;
        boundState.ModeChanged += OnModeChanged;
    }

    private void UnbindControlState()
    {
        if (boundState != null)
        {
            boundState.ModeChanged -= OnModeChanged;
            boundState = null;
        }
    }

    private void OnModeChanged(ScreenMode mode)
    {
        if (mode != ScreenMode.Administrator)
        {
            CancelPicking();
        }

        RefreshUi();
    }

    private void OnRawMalletSample(RawMalletSample sample)
    {
        if (sample.MalletId == 0 && sample.TimestampMs >= leftTimestampMs)
        {
            leftTimestampMs = sample.TimestampMs;
            leftAreaPixels = sample.PixelArea;
            if (leftMode == MalletTrackingMode.Lost)
            {
                leftMode = MalletTrackingMode.Full;
            }
            diagnosticDirty = true;
        }
        else if (sample.MalletId == 1 && sample.TimestampMs >= rightTimestampMs)
        {
            rightTimestampMs = sample.TimestampMs;
            rightAreaPixels = sample.PixelArea;
            if (rightMode == MalletTrackingMode.Lost)
            {
                rightMode = MalletTrackingMode.Full;
            }
            diagnosticDirty = true;
        }
    }

    private void OnTrackingLostAt(int malletId, double timestampMs)
    {
        if (double.IsNaN(timestampMs) || double.IsInfinity(timestampMs))
        {
            return;
        }

        if (malletId == 0 && timestampMs >= leftTimestampMs)
        {
            leftTimestampMs = timestampMs;
            leftAreaPixels = 0;
            if (leftMode != MalletTrackingMode.Oversize)
            {
                leftMode = MalletTrackingMode.Lost;
            }
            diagnosticDirty = true;
        }
        else if (malletId == 1 && timestampMs >= rightTimestampMs)
        {
            rightTimestampMs = timestampMs;
            rightAreaPixels = 0;
            if (rightMode != MalletTrackingMode.Oversize)
            {
                rightMode = MalletTrackingMode.Lost;
            }
            diagnosticDirty = true;
        }
    }

    private void OnMalletTrackingDiagnostic(MalletTrackingDiagnostic diag)
    {
        if (double.IsNaN(diag.TimestampMs) || double.IsInfinity(diag.TimestampMs))
        {
            return;
        }

        if (diag.MalletId == 0 && diag.TimestampMs >= leftTimestampMs)
        {
            leftTimestampMs = diag.TimestampMs;
            leftAreaPixels = diag.PixelCount;
            leftMode = diag.Mode;
            diagnosticDirty = true;
        }
        else if (diag.MalletId == 1 && diag.TimestampMs >= rightTimestampMs)
        {
            rightTimestampMs = diag.TimestampMs;
            rightAreaPixels = diag.PixelCount;
            rightMode = diag.Mode;
            diagnosticDirty = true;
        }
    }

    private void OnMalletColorCalibrationUpdated(int malletId, Vector3 lowerHsv, Vector3 upperHsv)
    {
        if (malletId != 0 && malletId != 1)
        {
            return;
        }

        hasLastPickedHsv = true;
        lastPickedMalletId = malletId;
        lastPickedLowerHsv = lowerHsv;
        lastPickedUpperHsv = upperHsv;
        diagnosticDirty = true;
    }

    private void OnMalletColorCalibrationReset()
    {
        hasLastPickedHsv = false;
        lastPickedMalletId = -1;
        diagnosticDirty = true;
    }

    public void BeginPickLeft() => TogglePicking(0);
    public void BeginPickRight() => TogglePicking(1);

    public void ResetColorsToDefault()
    {
        CancelPicking();
        if (PersistCalibration && Application.isPlaying)
        {
            PlayerPrefs.DeleteKey(LeftLowerPrefKey);
            PlayerPrefs.DeleteKey(LeftUpperPrefKey);
            PlayerPrefs.DeleteKey(RightLowerPrefKey);
            PlayerPrefs.DeleteKey(RightUpperPrefKey);
        }

        GameEventBus.PublishMalletColorCalibrationReset();
        RefreshUi();
    }

    private void TogglePicking(int malletId)
    {
        if (pendingMalletId == malletId)
        {
            CancelPicking();
        }
        else
        {
            pendingMalletId = malletId;
            if (pickOverlay != null)
            {
                pickOverlay.SetActive(true);
            }
        }

        RefreshUi();
    }

    private void CancelPicking()
    {
        pendingMalletId = -1;
        if (pickOverlay != null)
        {
            pickOverlay.SetActive(false);
        }
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (pendingMalletId != 0 && pendingMalletId != 1)
        {
            return;
        }

        if (display == null || display.ViewportRect == null || latestTexture == null)
        {
            CancelPicking();
            RefreshUi();
            return;
        }

        RectTransform viewportRect = display.ViewportRect;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
            viewportRect,
            eventData.position,
            eventData.pressEventCamera,
            out Vector2 localPoint))
        {
            return;
        }

        Rect rect = viewportRect.rect;
        if (rect.width <= 0f || rect.height <= 0f)
        {
            return;
        }

        float viewportU = Mathf.InverseLerp(rect.xMin, rect.xMax, localPoint.x);
        float viewportV = Mathf.InverseLerp(rect.yMin, rect.yMax, localPoint.y);
        if (viewportU < 0f || viewportU > 1f || viewportV < 0f || viewportV > 1f)
        {
            return;
        }

        if (!TryMapViewportToTextureUv(
            viewportU,
            viewportV,
            display.MirrorEnabled,
            latestRotation,
            latestVerticallyMirrored,
            out float texU,
            out float texV))
        {
            return;
        }

        if (!TrySampleRegion(latestTexture, texU, texV, out Color32[] region, out Color32[] coreRegion))
        {
            CancelPicking();
            RefreshUi();
            return;
        }

        Color32[] filteredRegion = FilterOutlierColors(region, coreRegion);
        if (TryComputeHsvThresholdFromColors(filteredRegion, out Vector3 lower, out Vector3 upper))
        {
            int targetMallet = pendingMalletId;
            CancelPicking();
            ApplyAndPublish(targetMallet, lower, upper);
        }
        else
        {
            CancelPicking();
        }

        RefreshUi();
    }

    /// <summary>
    /// Inverse-maps normalized viewport coordinates (0,0 = bottom-left, 1,1 = top-right of displayed video)
    /// into raw Unity texture UV coordinates (0,0 = bottom-left of GetPixels32 buffer), undoing
    /// CameraDisplayView's MirrorRoot horizontal flip, clockwise rotation (0/90/180/270), and uvRect vertical mirror.
    /// </summary>
    internal static bool TryMapViewportToTextureUv(
        float viewportU,
        float viewportV,
        bool horizontalMirrored,
        int clockwiseRotation,
        bool verticallyMirrored,
        out float texU,
        out float texV)
    {
        texU = 0f;
        texV = 0f;
        if (!float.IsFinite(viewportU) || !float.IsFinite(viewportV)
            || viewportU < 0f || viewportU > 1f || viewportV < 0f || viewportV > 1f)
        {
            return false;
        }

        if (clockwiseRotation % 90 != 0)
        {
            return false;
        }

        float x1 = horizontalMirrored ? (1f - viewportU) : viewportU;
        float y1 = viewportV;

        int rot = ((clockwiseRotation % 360) + 360) % 360;
        float imgU;
        float imgV;
        switch (rot)
        {
            case 90:
                imgU = 1f - y1;
                imgV = x1;
                break;
            case 180:
                imgU = 1f - x1;
                imgV = 1f - y1;
                break;
            case 270:
                imgU = y1;
                imgV = 1f - x1;
                break;
            default:
                imgU = x1;
                imgV = y1;
                break;
        }

        texU = Mathf.Clamp01(imgU);
        texV = Mathf.Clamp01(verticallyMirrored ? (1f - imgV) : imgV);
        return true;
    }

    private bool TrySampleRegion(
        Texture texture,
        float normU,
        float normV,
        out Color32[] region,
        out Color32[] coreRegion)
    {
        region = null;
        coreRegion = null;
        int width = texture.width;
        int height = texture.height;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if (texture is WebCamTexture webcam)
        {
            pixelBuffer = webcam.GetPixels32(pixelBuffer);
        }
        else if (texture is Texture2D tex2D && tex2D.isReadable)
        {
            pixelBuffer = tex2D.GetPixels32();
        }
        else
        {
            return false;
        }

        if (pixelBuffer == null || pixelBuffer.Length < width * height)
        {
            return false;
        }

        int cx = Mathf.Clamp(Mathf.RoundToInt(normU * (width - 1)), 0, width - 1);
        int cy = Mathf.Clamp(Mathf.RoundToInt(normV * (height - 1)), 0, height - 1);
        int minX = Mathf.Max(0, cx - SampleRadiusPixels);
        int maxX = Mathf.Min(width - 1, cx + SampleRadiusPixels);
        int minY = Mathf.Max(0, cy - SampleRadiusPixels);
        int maxY = Mathf.Min(height - 1, cy + SampleRadiusPixels);

        var list = new List<Color32>((maxX - minX + 1) * (maxY - minY + 1));
        var coreList = new List<Color32>((CoreRadiusPixels * 2 + 1) * (CoreRadiusPixels * 2 + 1));
        for (int y = minY; y <= maxY; y++)
        {
            int row = y * width;
            bool inCoreY = Math.Abs(y - cy) <= CoreRadiusPixels;
            for (int x = minX; x <= maxX; x++)
            {
                Color32 c = pixelBuffer[row + x];
                list.Add(c);
                if (inCoreY && Math.Abs(x - cx) <= CoreRadiusPixels)
                {
                    coreList.Add(c);
                }
            }
        }

        region = list.ToArray();
        coreRegion = coreList.Count > 0 ? coreList.ToArray() : region;
        return region.Length > 0;
    }

    /// <summary>
    /// Rejects background outlier pixels (such as low-saturation gray/white/skin background around a thin mallet tip)
    /// by comparing the outer patch against the dominant chromaticity of the inner 3x3 core.
    /// </summary>
    internal static Color32[] FilterOutlierColors(Color32[] samples, Color32[] coreSamples)
    {
        if (samples == null || samples.Length == 0)
        {
            return samples;
        }

        Color32[] reference = (coreSamples != null && coreSamples.Length > 0) ? coreSamples : samples;
        var coreSats = new List<float>(reference.Length);
        var coreVals = new List<float>(reference.Length);
        double sinSum = 0.0;
        double cosSum = 0.0;

        for (int i = 0; i < reference.Length; i++)
        {
            Color.RGBToHSV(reference[i], out float h, out float s, out float v);
            coreSats.Add(s);
            coreVals.Add(v);
            float weight = Mathf.Max(0.05f, s * v);
            double rad = h * Math.PI * 2.0;
            sinSum += Math.Sin(rad) * weight;
            cosSum += Math.Cos(rad) * weight;
        }

        coreSats.Sort();
        coreVals.Sort();
        float coreMedianS = Percentile(coreSats, 0.5f);
        float coreMedianV = Percentile(coreVals, 0.5f);
        double meanAngle = Math.Atan2(sinSum, cosSum);
        if (meanAngle < 0.0)
        {
            meanAngle += Math.PI * 2.0;
        }
        float coreMeanHue = (float)(meanAngle / (Math.PI * 2.0));

        bool coreIsChromatic = coreMedianS >= 0.22f;
        float minSat = coreIsChromatic ? Mathf.Max(0.18f, coreMedianS * 0.55f) : 0.0f;
        float minVal = Mathf.Max(0.15f, coreMedianV * 0.45f);
        const float maxHueDelta = 0.12f;

        var kept = new List<Color32>(samples.Length);
        for (int i = 0; i < samples.Length; i++)
        {
            Color.RGBToHSV(samples[i], out float h, out float s, out float v);
            if (s < minSat || v < minVal)
            {
                continue;
            }

            if (coreIsChromatic)
            {
                float d = Mathf.Abs(h - coreMeanHue);
                if (d > 0.5f)
                {
                    d = 1.0f - d;
                }

                if (d > maxHueDelta)
                {
                    continue;
                }
            }

            kept.Add(samples[i]);
        }

        if (kept.Count >= 5)
        {
            return kept.ToArray();
        }

        return reference;
    }

    private void ApplyAndPublish(int malletId, Vector3 lower, Vector3 upper)
    {
        if (PersistCalibration && Application.isPlaying)
        {
            if (malletId == 0)
            {
                SaveVector3(LeftLowerPrefKey, lower);
                SaveVector3(LeftUpperPrefKey, upper);
            }
            else if (malletId == 1)
            {
                SaveVector3(RightLowerPrefKey, lower);
                SaveVector3(RightUpperPrefKey, upper);
            }
        }

        GameEventBus.PublishMalletColorCalibration(malletId, lower, upper);
    }

    private void ApplySavedCalibrationIfAny()
    {
        if (!PersistCalibration || !Application.isPlaying)
        {
            return;
        }

        if (TryLoadVector3(LeftLowerPrefKey, out Vector3 ll) && TryLoadVector3(LeftUpperPrefKey, out Vector3 lu))
        {
            GameEventBus.PublishMalletColorCalibration(0, ll, lu);
        }

        if (TryLoadVector3(RightLowerPrefKey, out Vector3 rl) && TryLoadVector3(RightUpperPrefKey, out Vector3 ru))
        {
            GameEventBus.PublishMalletColorCalibration(1, rl, ru);
        }
    }

    internal static bool TryComputeHsvThresholdFromColors(
        Color32[] samples,
        out Vector3 lowerHsv,
        out Vector3 upperHsv)
    {
        lowerHsv = default;
        upperHsv = default;
        if (samples == null || samples.Length == 0)
        {
            return false;
        }

        var hues = new List<float>(samples.Length);
        var sats = new List<float>(samples.Length);
        var vals = new List<float>(samples.Length);
        double sinSum = 0.0;
        double cosSum = 0.0;

        for (int i = 0; i < samples.Length; i++)
        {
            Color.RGBToHSV(samples[i], out float h, out float s, out float v);
            hues.Add(h);
            sats.Add(s);
            vals.Add(v);
            double rad = h * Math.PI * 2.0;
            sinSum += Math.Sin(rad);
            cosSum += Math.Cos(rad);
        }

        double meanAngle = Math.Atan2(sinSum, cosSum);
        if (meanAngle < 0.0)
        {
            meanAngle += Math.PI * 2.0;
        }

        float meanHue = (float)(meanAngle / (Math.PI * 2.0));
        var offsets = new List<float>(hues.Count);
        for (int i = 0; i < hues.Count; i++)
        {
            float d = hues[i] - meanHue;
            if (d > 0.5f) d -= 1.0f;
            if (d < -0.5f) d += 1.0f;
            offsets.Add(d);
        }

        offsets.Sort();
        sats.Sort();
        vals.Sort();

        float offLow = Percentile(offsets, 0.10f) - 0.055f;
        float offHigh = Percentile(offsets, 0.90f) + 0.055f;
        float hLow = Repeat01(meanHue + offLow);
        float hHigh = Repeat01(meanHue + offHigh);
        if (offHigh - offLow >= 0.95f)
        {
            hLow = 0.0f;
            hHigh = 1.0f;
        }

        float sLow = Mathf.Clamp(Percentile(sats, 0.10f) - 0.14f, 0.15f, 0.85f);
        float vLow = Mathf.Clamp(Percentile(vals, 0.10f) - 0.18f, 0.15f, 0.85f);
        lowerHsv = new Vector3(hLow, sLow, vLow);
        upperHsv = new Vector3(hHigh, 1.0f, 1.0f);
        return true;
    }

    private static float Percentile(List<float> sorted, float p)
    {
        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        float idx = Mathf.Clamp01(p) * (sorted.Count - 1);
        int lo = Mathf.FloorToInt(idx);
        int hi = Mathf.Min(sorted.Count - 1, lo + 1);
        return Mathf.Lerp(sorted[lo], sorted[hi], idx - lo);
    }

    private static float Repeat01(float value)
    {
        float r = value % 1.0f;
        return r < 0f ? r + 1.0f : r;
    }

    private void RefreshUi()
    {
        if (toolbarRoot == null)
        {
            return;
        }

        bool isAdmin = boundState != null && boundState.Mode == ScreenMode.Administrator;
        if (toolbarRoot.activeSelf != isAdmin)
        {
            toolbarRoot.SetActive(isAdmin);
        }

        if (!isAdmin)
        {
            return;
        }

        if (leftButtonLabel != null)
        {
            leftButtonLabel.text = pendingMalletId == 0 ? "화면 클릭 중(왼)" : "왼채 색 선택";
        }

        if (rightButtonLabel != null)
        {
            rightButtonLabel.text = pendingMalletId == 1 ? "화면 클릭 중(오)" : "오른채 색 선택";
        }

        RefreshDiagnosticText();
    }

    private static string FormatModeTag(MalletTrackingMode mode)
    {
        switch (mode)
        {
            case MalletTrackingMode.Roi:
                return "ROI";
            case MalletTrackingMode.Full:
                return "FULL";
            case MalletTrackingMode.Oversize:
                return "OVERSIZE";
            default:
                return "LOST";
        }
    }

    private void RefreshDiagnosticText()
    {
        if (diagnosticLabel == null)
        {
            return;
        }

        diagnosticDirty = false;
        string leftTag = FormatModeTag(leftMode);
        string rightTag = FormatModeTag(rightMode);
        string line1 = markerAxes != null
            ? $"L:{leftAreaPixels}px[{leftTag}] R:{rightAreaPixels}px[{rightTag}] | 마커:{markerAxes.StableSampleCount}/{LiveMarkerAxes.MarkerPoseStabilizer.DefaultWindowSize} ({markerAxes.LastReprojectionErrorPx:F2}px)"
            : $"L:{leftAreaPixels}px[{leftTag}] R:{rightAreaPixels}px[{rightTag}]";

        if (hasLastPickedHsv)
        {
            string side = lastPickedMalletId == 0 ? "L" : "R";
            diagnosticLabel.text =
                $"{line1}\n{side} HSV: H[{lastPickedLowerHsv.x:F2}..{lastPickedUpperHsv.x:F2}] S>={lastPickedLowerHsv.y:F2} V>={lastPickedLowerHsv.z:F2}";
        }
        else
        {
            diagnosticLabel.text = line1;
        }
    }

    private void EnsureUiBuilt()
    {
        if (toolbarRoot != null)
        {
            return;
        }

        if (ownedFont == null)
        {
            ownedFont = Font.CreateDynamicFontFromOSFont(
                new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial" }, 13);
        }

        var canvasGo = new GameObject("MalletColorPickerCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
        canvasGo.transform.SetParent(transform, false);
        var canvasRect = (RectTransform)canvasGo.transform;
        canvasRect.anchorMin = Vector2.zero;
        canvasRect.anchorMax = Vector2.one;
        canvasRect.offsetMin = canvasRect.offsetMax = Vector2.zero;
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 101;
        if (canvas.isRootCanvas)
        {
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        }

        var overlayGo = new GameObject("ColorPickOverlay", typeof(RectTransform), typeof(Image));
        overlayGo.transform.SetParent(canvasRect, false);
        var overlayRect = (RectTransform)overlayGo.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = overlayRect.offsetMax = Vector2.zero;
        overlayGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.01f);
        overlayGo.SetActive(false);
        pickOverlay = overlayGo;

        var safeGo = new GameObject("SafeArea", typeof(RectTransform));
        safeGo.transform.SetParent(canvasRect, false);
        safeArea = (RectTransform)safeGo.transform;
        safeArea.anchorMin = Vector2.zero;
        safeArea.anchorMax = Vector2.one;
        safeArea.offsetMin = safeArea.offsetMax = Vector2.zero;
        ApplySafeArea();

        var barGo = new GameObject("AdminColorBar", typeof(RectTransform), typeof(Image));
        barGo.transform.SetParent(safeArea, false);
        var barRect = (RectTransform)barGo.transform;
        barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(1f, 1f);
        barRect.anchoredPosition = new Vector2(-16f, -12f);
        barRect.sizeDelta = new Vector2(520f, 76f);
        barGo.GetComponent<Image>().color = new Color32(18, 27, 39, 230);
        toolbarRoot = canvasGo;

        Button leftBtn = CreateButton("PickLeftColor", barRect, "왼채 색 선택", new Vector2(8f, -6f), new Vector2(160f, 26f), out leftButtonLabel);
        leftBtn.onClick.AddListener(BeginPickLeft);

        Button rightBtn = CreateButton("PickRightColor", barRect, "오른채 색 선택", new Vector2(174f, -6f), new Vector2(166f, 26f), out rightButtonLabel);
        rightBtn.onClick.AddListener(BeginPickRight);

        Button resetBtn = CreateButton("ResetMalletColor", barRect, "기본색 복원", new Vector2(346f, -6f), new Vector2(166f, 26f), out _);
        resetBtn.onClick.AddListener(ResetColorsToDefault);

        var diagGo = new GameObject("DiagnosticText", typeof(RectTransform), typeof(Text));
        diagGo.transform.SetParent(barRect, false);
        var diagRect = (RectTransform)diagGo.transform;
        diagRect.anchorMin = diagRect.anchorMax = diagRect.pivot = new Vector2(0f, 1f);
        diagRect.anchoredPosition = new Vector2(10f, -35f);
        diagRect.sizeDelta = new Vector2(500f, 36f);
        diagnosticLabel = diagGo.GetComponent<Text>();
        diagnosticLabel.font = ownedFont;
        diagnosticLabel.fontSize = 11;
        diagnosticLabel.color = new Color32(188, 212, 232, 255);
        diagnosticLabel.alignment = TextAnchor.UpperLeft;
        diagnosticLabel.raycastTarget = false;
    }

    private Button CreateButton(string name, Transform parent, string text, Vector2 pos, Vector2 size, out Text label)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;
        go.GetComponent<Image>().color = new Color32(42, 57, 76, 255);
        var button = go.GetComponent<Button>();

        var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
        labelGo.transform.SetParent(rect, false);
        var labelRect = (RectTransform)labelGo.transform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
        label = labelGo.GetComponent<Text>();
        label.font = ownedFont;
        label.fontSize = 12;
        label.color = new Color32(233, 240, 247, 255);
        label.alignment = TextAnchor.MiddleCenter;
        label.text = text;
        label.raycastTarget = false;
        return button;
    }

    private static void SaveVector3(string prefix, Vector3 v)
    {
        PlayerPrefs.SetFloat(prefix + ".x", v.x);
        PlayerPrefs.SetFloat(prefix + ".y", v.y);
        PlayerPrefs.SetFloat(prefix + ".z", v.z);
    }

    private static bool TryLoadVector3(string prefix, out Vector3 v)
    {
        if (!PlayerPrefs.HasKey(prefix + ".x"))
        {
            v = default;
            return false;
        }

        v = new Vector3(
            PlayerPrefs.GetFloat(prefix + ".x"),
            PlayerPrefs.GetFloat(prefix + ".y"),
            PlayerPrefs.GetFloat(prefix + ".z"));
        return float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
