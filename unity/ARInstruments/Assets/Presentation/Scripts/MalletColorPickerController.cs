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
    private const int SampleRadiusPixels = 5;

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
    private double leftTimestampMs = double.NegativeInfinity;
    private double rightTimestampMs = double.NegativeInfinity;

    private GameObject toolbarRoot;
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
        BindControlState();
        ApplySavedCalibrationIfAny();
        RefreshUi();
    }

    private void OnDisable()
    {
        GameEventBus.OnRawMalletSample -= OnRawMalletSample;
        GameEventBus.OnTrackingLostAt -= OnTrackingLostAt;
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
        if (toolbarRoot != null && toolbarRoot.activeSelf)
        {
            RefreshDiagnosticText();
        }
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
        }
        else if (sample.MalletId == 1 && sample.TimestampMs >= rightTimestampMs)
        {
            rightTimestampMs = sample.TimestampMs;
            rightAreaPixels = sample.PixelArea;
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
        }
        else if (malletId == 1 && timestampMs >= rightTimestampMs)
        {
            rightTimestampMs = timestampMs;
            rightAreaPixels = 0;
        }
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

        if (display == null || display.VideoImageRect == null || latestTexture == null)
        {
            CancelPicking();
            RefreshUi();
            return;
        }

        RectTransform rectTransform = display.VideoImageRect;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
            rectTransform,
            eventData.position,
            eventData.pressEventCamera,
            out Vector2 localPoint))
        {
            return;
        }

        Rect rect = rectTransform.rect;
        if (rect.width <= 0f || rect.height <= 0f)
        {
            return;
        }

        float u = Mathf.InverseLerp(rect.xMin, rect.xMax, localPoint.x);
        float v = Mathf.InverseLerp(rect.yMin, rect.yMax, localPoint.y);
        if (u < 0f || u > 1f || v < 0f || v > 1f)
        {
            return;
        }

        float texV = latestVerticallyMirrored ? (1f - v) : v;
        if (!TrySampleRegion(latestTexture, u, texV, out Color32[] region))
        {
            CancelPicking();
            RefreshUi();
            return;
        }

        if (TryComputeHsvThresholdFromColors(region, out Vector3 lower, out Vector3 upper))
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

    private bool TrySampleRegion(Texture texture, float normU, float normV, out Color32[] region)
    {
        region = null;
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
        for (int y = minY; y <= maxY; y++)
        {
            int row = y * width;
            for (int x = minX; x <= maxX; x++)
            {
                list.Add(pixelBuffer[row + x]);
            }
        }

        region = list.ToArray();
        return region.Length > 0;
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

    private void RefreshDiagnosticText()
    {
        if (diagnosticLabel == null)
        {
            return;
        }

        if (markerAxes != null)
        {
            diagnosticLabel.text =
                $"L:{leftAreaPixels}px R:{rightAreaPixels}px | 마커:{markerAxes.StableSampleCount}/{LiveMarkerAxes.MarkerPoseStabilizer.DefaultWindowSize} ({markerAxes.LastReprojectionErrorPx:F2}px)";
        }
        else
        {
            diagnosticLabel.text = $"L:{leftAreaPixels}px R:{rightAreaPixels}px";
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

        var barGo = new GameObject("AdminColorBar", typeof(RectTransform), typeof(Image));
        barGo.transform.SetParent(canvasRect, false);
        var barRect = (RectTransform)barGo.transform;
        barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(1f, 1f);
        barRect.anchoredPosition = new Vector2(-16f, -12f);
        barRect.sizeDelta = new Vector2(436f, 58f);
        barGo.GetComponent<Image>().color = new Color32(18, 27, 39, 230);
        toolbarRoot = canvasGo;

        Button leftBtn = CreateButton("PickLeftColor", barRect, "왼채 색 선택", new Vector2(8f, -6f), new Vector2(132f, 26f), out leftButtonLabel);
        leftBtn.onClick.AddListener(BeginPickLeft);

        Button rightBtn = CreateButton("PickRightColor", barRect, "오른채 색 선택", new Vector2(146f, -6f), new Vector2(138f, 26f), out rightButtonLabel);
        rightBtn.onClick.AddListener(BeginPickRight);

        Button resetBtn = CreateButton("ResetMalletColor", barRect, "기본색 복원", new Vector2(290f, -6f), new Vector2(138f, 26f), out _);
        resetBtn.onClick.AddListener(ResetColorsToDefault);

        var diagGo = new GameObject("DiagnosticText", typeof(RectTransform), typeof(Text));
        diagGo.transform.SetParent(barRect, false);
        var diagRect = (RectTransform)diagGo.transform;
        diagRect.anchorMin = diagRect.anchorMax = diagRect.pivot = new Vector2(0f, 1f);
        diagRect.anchoredPosition = new Vector2(10f, -35f);
        diagRect.sizeDelta = new Vector2(416f, 20f);
        diagnosticLabel = diagGo.GetComponent<Text>();
        diagnosticLabel.font = ownedFont;
        diagnosticLabel.fontSize = 12;
        diagnosticLabel.color = new Color32(188, 212, 232, 255);
        diagnosticLabel.alignment = TextAnchor.MiddleLeft;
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
