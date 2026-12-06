using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shows the minigame score above the camera preview while the control bar's minigame
/// is active. The cursor moves one cell every cellDuration and each written cell turns green or
/// red as <see cref="RhythmMinigameJudge"/> settles it. A metronome clicks every
/// <c>beatCells</c> cells, with <c>leadInBeats</c> count-in clicks before the first cell.
/// The cursor and the judge run on the audio clock, delayed by the output latency, so
/// the cursor moves when a click is heard rather than when it is mixed.
/// </summary>
[DisallowMultipleComponent]
public sealed class RhythmMinigameView : MonoBehaviour
{
    [SerializeField] private RectTransform viewport;
    [SerializeField, Min(0.1f)] private float cellDuration = 0.5f;
    [SerializeField, Min(1)] private int beatCells = 3;
    [SerializeField, Min(0)] private int leadInBeats = 4;
    [SerializeField, Range(0f, 0.25f)] private float pairWindow = 0.1f;
    [SerializeField, Range(0f, 1f)] private float metronomeVolume = 0.6f;
    [SerializeField, Range(-0.3f, 0.5f), Tooltip("Seconds added to Unity's mixer latency. " +
        "Raise it when clicks sound after the cursor moves, for example on Bluetooth speakers; lower it when they sound first.")]
    private float audioLatencyOffset;

    internal static readonly Color EmptyColor = Color.white;
    internal static readonly Color SuccessColor = new Color32(76, 195, 105, 255);
    internal static readonly Color FailureColor = new Color32(232, 83, 83, 255);
    private static readonly Color InkColor = new Color32(14, 42, 59, 255);
    private static readonly Color CursorColor = new Color32(245, 166, 35, 255);
    private const float MaxHeight = 100f;
    private const float MinWidth = 360f;
    private const float Margin = 6f;
    private const float TitleHeight = 24f;
    private const float Line = 1.5f;
    private const float CursorThickness = 3f;
    // Lets the audio thread schedule the first click; the cursor starts the same delay later.
    internal const float ScheduleDelay = 0.1f;

    private readonly Vector3[] corners = new Vector3[4];
    private readonly List<Cell> cells = new List<Cell>();
    private ScreenControlState controls;
    private RhythmMinigameJudge judge;
    private RectTransform strip;
    private RectTransform cellRow;
    private RectTransform cursor;
    private Text headerTitle;
    private Text title;
    private Text status;
    private Font font;
    private Texture2D ringTexture;
    private AudioSource metronome;
    private AudioClip metronomeClip;
    private readonly RhythmMinigameClock audioClock = new RhythmMinigameClock();
    private double clockOrigin;
    private float outputLatency;

    internal RhythmMinigameJudge Judge => judge;
    internal RectTransform Strip => strip;
    internal Text Title => title;
    internal Text Status => status;
    internal AudioSource Metronome => metronome;
    internal RectTransform CursorRect => cursor;
    internal int VisibleCellCount => judge == null ? 0 : judge.CellCount;
    internal Image CellBackground(int index) => cells[index].Background;
    internal bool CellHasRing(int index) => cells[index].Ring.enabled;
    internal bool CellHasStroke(int index) => cells[index].Stroke.enabled;

    private void Awake()
    {
        if (viewport == null)
        {
            Debug.LogError("RhythmMinigameView requires the camera viewport.", this);
            enabled = false;
            return;
        }
        font = Font.CreateDynamicFontFromOSFont(
            new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial" }, 16);
        ringTexture = CreateRingTexture(128, 0.13f);
        headerTitle = viewport.parent.parent.Find("Header/Title")?.GetComponent<Text>();
        Build();
        var speaker = new GameObject("Minigame Metronome");
        speaker.transform.SetParent(transform, false);
        metronome = speaker.AddComponent<AudioSource>();
        metronome.playOnAwake = false;
        metronome.spatialBlend = 0f;
    }

    private void OnEnable()
    {
        ScreenControlBar bar = ScreenControlBar.Resolve(this, null);
        controls = bar != null ? bar.State : null;
        if (controls != null) controls.MinigameChanged += OnMinigameChanged;
        GameEventBus.OnValidHit += OnHit;
        if (controls != null && controls.IsMinigameActive) Begin();
    }

    private void OnDisable()
    {
        GameEventBus.OnValidHit -= OnHit;
        if (controls != null)
        {
            controls.MinigameChanged -= OnMinigameChanged;
            controls.StopMinigame();
        }
        controls = null;
        Close();
    }

    private void OnDestroy()
    {
        StopMetronome();
        if (font != null) Destroy(font);
        if (ringTexture != null) Destroy(ringTexture);
    }

    private void OnMinigameChanged(bool active)
    {
        if (active) Begin();
        else Close();
    }

    internal void Begin()
    {
        if (strip == null) return;
        ScreenInstrument instrument = controls != null ? controls.Instrument : ScreenInstrument.Janggu;
        IReadOnlyList<MinigameStroke> score = RhythmMinigameScores.For(instrument);
        float leadIn = leadInBeats * RhythmMinigameMetronome.BeatSeconds(beatCells, cellDuration);
        clockOrigin = SampleClock();
        outputLatency = EstimateOutputLatency();
        // Game time 0 is now; the track and the first count-in click start after the scheduling delay.
        judge = new RhythmMinigameJudge(score, ScheduleDelay + leadIn, cellDuration, pairWindow);
        StartMetronome(score.Count, clockOrigin - audioClock.Shift + ScheduleDelay);
        judge.CellJudged += Paint;
        title.text = instrument == ScreenInstrument.Buk ? "북" : "장구";
        EnsureCells(score.Count);
        for (int i = 0; i < cells.Count; i++)
        {
            bool used = i < score.Count;
            cells[i].Root.gameObject.SetActive(used);
            if (used) cells[i].Show(score[i], i, score.Count);
        }
        strip.gameObject.SetActive(true);
        Tick(GameTime());
        Layout();
    }

    internal void Close()
    {
        if (judge != null) judge.CellJudged -= Paint;
        judge = null;
        StopMetronome();
        if (strip != null) strip.gameObject.SetActive(false);
    }

    private void OnHit(HitEvent hit)
    {
        if (judge != null) HandleHit(hit, GameTime());
    }

    private double SampleClock() => audioClock.Sample(AudioSettings.dspTime, Time.realtimeSinceStartupAsDouble);

    /// <summary>Seconds since Begin in the audio being heard.</summary>
    private float GameTime() => (float)(SampleClock() - clockOrigin) - outputLatency;

    // Unity mixes this far ahead of the speaker; the device's own latency is not reported.
    private float EstimateOutputLatency()
    {
        AudioSettings.GetDSPBufferSize(out int bufferLength, out int bufferCount);
        int rate = AudioSettings.outputSampleRate;
        float mixer = rate > 0 ? bufferLength * (float)bufferCount / rate : 0f;
        return Mathf.Max(0f, mixer + audioLatencyOffset);
    }

    internal void HandleHit(HitEvent hit, float now)
    {
        if (judge == null || !GameEventBus.IsActiveContext(hit.ContextVersion)) return;
        if (RhythmMinigameScores.TryMapHead(hit.InstrumentId, out MinigameHead head))
        {
            judge.Hit(head, now);
            Tick(now);
        }
    }

    private void Update()
    {
        if (judge != null) Tick(GameTime());
    }

    internal void Tick(float now)
    {
        if (judge == null) return;
        judge.Advance(now);
        int current = judge.CellAt(now);
        bool showCursor = current >= 0 && current < judge.CellCount;
        if (cursor.gameObject.activeSelf != showCursor) cursor.gameObject.SetActive(showCursor);
        if (showCursor)
        {
            cursor.anchorMin = new Vector2(current / (float)judge.CellCount, 0f);
            cursor.anchorMax = new Vector2((current + 1) / (float)judge.CellCount, 1f);
        }
        string text;
        if (current < 0)
        {
            float beat = RhythmMinigameMetronome.BeatSeconds(beatCells, cellDuration);
            int beats = Mathf.CeilToInt((judge.StartTime - now) / beat - 0.001f);
            text = "준비 " + Mathf.Clamp(beats, 1, Mathf.Max(1, leadInBeats));
        }
        else if (judge.IsFinished)
            text = $"완료 · 성공 {judge.SuccessCount} / {judge.TargetCount}";
        else
            text = $"성공 {judge.SuccessCount} / {judge.TargetCount}";
        if (status.text != text) status.text = text;
    }

    private void StartMetronome(int cellCount, double dspStart)
    {
        StopMetronome();
        if (metronome == null || metronomeVolume <= 0f) return;
        int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
        float[] samples = RhythmMinigameMetronome.Build(rate, cellCount, beatCells, leadInBeats, cellDuration, metronomeVolume);
        metronomeClip = AudioClip.Create("Minigame Metronome", samples.Length, 1, rate, false);
        metronomeClip.SetData(samples, 0);
        metronome.clip = metronomeClip;
        metronome.PlayScheduled(dspStart);
    }

    private void StopMetronome()
    {
        if (metronome != null)
        {
            metronome.Stop();
            metronome.clip = null;
        }
        if (metronomeClip != null) Destroy(metronomeClip);
        metronomeClip = null;
    }

    private void Paint(int cell, MinigameCellResult result)
    {
        cells[cell].Background.color = result == MinigameCellResult.Success ? SuccessColor : FailureColor;
    }

    private void LateUpdate()
    {
        if (judge != null) Layout();
    }

    // Centres the strip over the displayed video, between the canvas top and the preview frame,
    // and trims its left side when the video starts under the header title.
    internal void Layout()
    {
        var root = (RectTransform)strip.parent;
        var frame = (RectTransform)viewport.parent;
        viewport.GetWorldCorners(corners);
        float left = float.MaxValue, right = float.MinValue;
        for (int i = 0; i < 4; i++)
        {
            float edge = root.InverseTransformPoint(corners[i]).x;
            left = Mathf.Min(left, edge);
            right = Mathf.Max(right, edge);
        }
        frame.GetWorldCorners(corners);
        float frameTop = float.MinValue;
        for (int i = 0; i < 4; i++) frameTop = Mathf.Max(frameTop, root.InverseTransformPoint(corners[i]).y);

        Rect bounds = root.rect;
        float width = Mathf.Min(Mathf.Max(right - left, MinWidth), bounds.width - 2f * Margin);
        float height = Mathf.Clamp(bounds.yMax - frameTop - 2f * Margin, 48f, MaxHeight);
        float y = (bounds.yMax + frameTop) / 2f;
        float x = Mathf.Clamp((left + right) / 2f, bounds.xMin + Margin + width / 2f, bounds.xMax - Margin - width / 2f);
        float stripRight = x + width / 2f;
        float titleRight = HeaderTitleRight(root, y - height / 2f, y + height / 2f);
        if (titleRight > stripRight - width && stripRight - titleRight >= MinWidth)
        {
            width = stripRight - titleRight;
            x = stripRight - width / 2f;
        }
        strip.sizeDelta = new Vector2(width, height);
        strip.localPosition = new Vector3(x, y, 0f);

        Rect row = cellRow.rect;
        int count = judge.CellCount;
        float symbol = Mathf.Max(0f, Mathf.Min(row.width / count, row.height) * 0.76f);
        for (int i = 0; i < count; i++) cells[i].Symbol.sizeDelta = new Vector2(symbol, symbol);
    }

    // The header title is left aligned, so its text ends at its left edge plus the preferred width.
    internal float HeaderTitleRight(RectTransform root, float bottom, float top)
    {
        if (headerTitle == null || !headerTitle.isActiveAndEnabled || string.IsNullOrEmpty(headerTitle.text))
            return float.MinValue;
        RectTransform rect = headerTitle.rectTransform;
        rect.GetWorldCorners(corners);
        Vector3 min = root.InverseTransformPoint(corners[0]);
        Vector3 max = root.InverseTransformPoint(corners[2]);
        if (max.y <= bottom || min.y >= top) return float.MinValue;
        float scale = (max.x - min.x) / Mathf.Max(1f, rect.rect.width);
        return min.x + headerTitle.preferredWidth * scale + 2f * Margin;
    }

    private void Build()
    {
        Transform parent = viewport.parent.parent;
        strip = CreateRect("RhythmMinigame", parent);
        strip.anchorMin = strip.anchorMax = strip.pivot = new Vector2(0.5f, 0.5f);
        AddImage(strip, Color.white);

        title = AddText(TopRow("Title", 0f, 0.5f), TextAnchor.MiddleLeft);
        status = AddText(TopRow("Status", 0.5f, 1f), TextAnchor.MiddleRight);

        RectTransform grid = CreateRect("Score", strip);
        Stretch(grid, new Vector2(Margin, Margin), new Vector2(-Margin, -TitleHeight - Margin));
        AddImage(grid, Color.black);
        cellRow = CreateRect("Cells", grid);
        Stretch(cellRow, new Vector2(Line, Line), new Vector2(-Line, -Line));

        cursor = CreateRect("Cursor", cellRow);
        cursor.offsetMin = new Vector2(-CursorThickness / 2f, -CursorThickness / 2f);
        cursor.offsetMax = new Vector2(CursorThickness / 2f, CursorThickness / 2f);
        CursorEdge(Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, CursorThickness));
        CursorEdge(new Vector2(0f, 1f), Vector2.one, new Vector2(0f, CursorThickness));
        CursorEdge(Vector2.zero, new Vector2(0f, 1f), new Vector2(CursorThickness, 0f));
        CursorEdge(new Vector2(1f, 0f), Vector2.one, new Vector2(CursorThickness, 0f));
        strip.gameObject.SetActive(false);
    }

    private RectTransform TopRow(string name, float from, float to)
    {
        RectTransform rect = CreateRect(name, strip);
        rect.anchorMin = new Vector2(from, 1f);
        rect.anchorMax = new Vector2(to, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.offsetMin = new Vector2(Margin + 2f, -TitleHeight - Margin / 2f);
        rect.offsetMax = new Vector2(-Margin - 2f, -Margin / 2f);
        return rect;
    }

    private void CursorEdge(Vector2 anchorMin, Vector2 anchorMax, Vector2 size)
    {
        RectTransform edge = CreateRect("Edge", cursor);
        edge.anchorMin = anchorMin;
        edge.anchorMax = anchorMax;
        edge.pivot = new Vector2(anchorMin.x, anchorMin.y);
        edge.anchoredPosition = Vector2.zero;
        edge.sizeDelta = size;
        AddImage(edge, CursorColor);
    }

    private void EnsureCells(int count)
    {
        while (cells.Count < count) cells.Add(new Cell(cellRow, ringTexture, cells.Count));
        cursor.SetAsLastSibling();
    }

    private Text AddText(RectTransform rect, TextAnchor alignment)
    {
        Text text = rect.gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = 16;
        text.color = InkColor;
        text.alignment = alignment;
        text.raycastTarget = false;
        return text;
    }

    private static Image AddImage(RectTransform rect, Color color)
    {
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static RectTransform CreateRect(string name, Transform parent)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, Vector2 offsetMin, Vector2 offsetMax)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
    }

    private static Texture2D CreateRingTexture(int size, float thickness)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "Minigame Ring",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave
        };
        var pixels = new Color32[size * size];
        float centre = size / 2f;
        float outer = centre - 1f;
        float inner = outer - size * thickness;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(centre, centre));
            float alpha = Mathf.Clamp01(outer - distance + 0.5f) * Mathf.Clamp01(distance - inner + 0.5f);
            pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }

    private sealed class Cell
    {
        public readonly RectTransform Root;
        public readonly RectTransform Symbol;
        public readonly Image Background;
        public readonly RawImage Ring;
        public readonly Image Stroke;

        public Cell(RectTransform row, Texture ringTexture, int index)
        {
            Root = CreateRect("Cell " + (index + 1), row);
            Background = AddImage(Root, EmptyColor);
            Symbol = CreateRect("Symbol", Root);
            Symbol.anchorMin = Symbol.anchorMax = Symbol.pivot = new Vector2(0.5f, 0.5f);
            Ring = Symbol.gameObject.AddComponent<RawImage>();
            Ring.texture = ringTexture;
            Ring.color = InkColor;
            Ring.raycastTarget = false;
            RectTransform line = CreateRect("Stroke", Symbol);
            Stroke = AddImage(line, Color.black);
        }

        public void Show(MinigameStroke stroke, int index, int count)
        {
            // Cells share the black row background, which shows through as grid lines.
            Root.anchorMin = new Vector2(index / (float)count, 0f);
            Root.anchorMax = new Vector2((index + 1) / (float)count, 1f);
            Root.offsetMin = Vector2.zero;
            Root.offsetMax = new Vector2(index == count - 1 ? 0f : -Line, 0f);
            Background.color = EmptyColor;
            Ring.enabled = stroke == MinigameStroke.Deong || stroke == MinigameStroke.Kung || stroke == MinigameStroke.Buk;
            Stroke.enabled = stroke == MinigameStroke.Deong || stroke == MinigameStroke.Deok;
            var line = Stroke.rectTransform;
            float inset = stroke == MinigameStroke.Deok ? 0.18f : 0f;
            line.anchorMin = new Vector2(0.455f, inset);
            line.anchorMax = new Vector2(0.545f, 1f - inset);
            line.offsetMin = line.offsetMax = Vector2.zero;
        }
    }
}
