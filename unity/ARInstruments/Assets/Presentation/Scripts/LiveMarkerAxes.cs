using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

// Windows Editor debug overlay for the calibrated DroidCam stream.
public sealed class LiveMarkerAxes : MaskableGraphic
{
    private const int Width = 1280, Height = 720;
    private Color32[] pixels;
    private byte[] gray;
    private Process worker;
    private Task<Observation> pending;
    private MarkerInstrumentImage instrument;
    private GameObject jangguPrefab, bukPrefab;
    private ScreenInstrument selectedInstrument = ScreenInstrument.Janggu;
    internal sealed class Observation
    {
        public readonly Vector2[] Points = new Vector2[4];
        public Vector3 Origin, HeadDirection, TableNormal;
        public Vector4 Intrinsics;
        public readonly float[] Distortion = new float[5];
    }
    internal event Action PlacementLost;
    internal PlayContextSnapshot Snapshot(long version) => instrument != null && instrument.isActiveAndEnabled
        ? instrument.Snapshot(version, session, (InstrumentType)selectedInstrument) : null;
    public bool PlacementConfirmed { get; private set; }
    public bool CanConfirm => instrument != null && instrument.isActiveAndEnabled
        && points != null && Time.realtimeSinceStartupAsDouble < visibleUntil;

    public void TogglePlacement()
    {
        if (PlacementConfirmed)
        {
            Invalidate();
            return;
        }
        if (!CanConfirm) return;
        PlacementConfirmed = true;
        points = null;
        discardPending = true;
        SetVerticesDirty();
    }

    private Vector2[] points;
    private double requestedAt, visibleUntil;
    private bool failed;
    private Guid session;
    private bool flipped;
    private int rotation;
    private bool discardPending;
    private string warning;

    public static LiveMarkerAxes Create(RectTransform image, GameObject prefab = null, Camera projection = null,
        GameObject bukPrefab = null)
    {
        var go = new GameObject("MarkerAxes", typeof(RectTransform), typeof(CanvasRenderer), typeof(LiveMarkerAxes));
        var axes = go.GetComponent<LiveMarkerAxes>();
        axes.rectTransform.SetParent(image, false);
        axes.rectTransform.anchorMin = Vector2.zero;
        axes.rectTransform.anchorMax = Vector2.one;
        axes.rectTransform.offsetMin = axes.rectTransform.offsetMax = Vector2.zero;
        axes.raycastTarget = false;
        axes.jangguPrefab = prefab;
        axes.bukPrefab = bukPrefab;
        if ((prefab != null || bukPrefab != null) && projection != null)
            axes.instrument = MarkerInstrumentImage.Create(image, prefab, projection);
        return axes;
    }

    internal void SelectInstrument(ScreenInstrument selection)
    {
        if (instrument == null || selectedInstrument == selection) return;
        Invalidate();
        selectedInstrument = selection;
        instrument.SetPrefab(selection switch
        {
            ScreenInstrument.Janggu => jangguPrefab,
            ScreenInstrument.Buk => bukPrefab,
            _ => null
        });
    }

    public void Submit(CameraFrameData frame, string device)
    {
        if (frame.SessionId != session || flipped != frame.VerticallyMirrored || rotation != frame.ClockwiseRotation)
        {
            Invalidate();
            session = frame.SessionId;
            flipped = frame.VerticallyMirrored;
            rotation = frame.ClockwiseRotation;
        }
        if (device != "DroidCam Video" || frame.Texture.width != Width || frame.Texture.height != Height)
        {
            Invalidate();
            string message = $"Marker axes require DroidCam Video at {Width}x{Height}; received {device} at {frame.Texture.width}x{frame.Texture.height}.";
            if (warning != message) Debug.LogWarning(message, this);
            warning = message;
            return;
        }
        warning = null;
        double now = Time.realtimeSinceStartupAsDouble;
        if (PlacementConfirmed || failed || pending != null || now - requestedAt < 0.1) return;
        try
        {
            if (worker == null) worker = StartWorker();
            if (frame.Texture is WebCamTexture webcam)
                pixels = webcam.GetPixels32(pixels);
            else if (frame.Texture is Texture2D texture && texture.isReadable)
                pixels = texture.GetPixels32();
            else return;

            requestedAt = now;
            discardPending = false;
            // The buffer belongs to this request until the single worker returns.
            var owned = pixels;
            var process = worker;
            bool flip = flipped;
            pending = Task.Run(() => Detect(process, owned, flip));
        }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private static Process StartWorker()
    {
        string project = Path.GetDirectoryName(Application.dataPath);
        string python = Path.Combine(project, "Library/MarkerPython/Scripts/python.exe");
        string script = Path.GetFullPath(Path.Combine(project, "../../tools/live_marker_axes.py"));
        if (!File.Exists(python) || !File.Exists(script))
            throw new FileNotFoundException("Set up the Windows Editor marker worker as described in docs/calibration/README.md.");
        return Process.Start(new ProcessStartInfo(python, $"-u \"{script}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        });
    }

    private static Vector3 ReadCameraVector(BinaryReader reader) =>
        new Vector3(reader.ReadSingle(), -reader.ReadSingle(), reader.ReadSingle());

    private Observation Detect(Process process, Color32[] owned, bool flip)
    {
        if (gray == null) gray = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            int source = (flip ? y : Height - 1 - y) * Width;
            for (int x = 0; x < Width; x++)
            {
                Color32 c = owned[source + x];
                gray[y * Width + x] = (byte)((77 * c.r + 150 * c.g + 29 * c.b) >> 8);
            }
        }
        var input = process.StandardInput.BaseStream;
        input.Write(gray, 0, gray.Length);
        input.Flush();
        var reader = new BinaryReader(process.StandardOutput.BaseStream);
        if (reader.ReadByte() == 0) return null;
        var result = new Observation();
        for (int i = 0; i < result.Points.Length; i++)
            result.Points[i] = new Vector2((reader.ReadSingle() + .5f) / Width, 1 - (reader.ReadSingle() + .5f) / Height);
        result.Origin = ReadCameraVector(reader);
        result.HeadDirection = ReadCameraVector(reader);
        result.TableNormal = ReadCameraVector(reader);
        result.Intrinsics = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        for (int i = 0; i < result.Distortion.Length; i++) result.Distortion[i] = reader.ReadSingle();
        return result;
    }

    private void Update()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (pending != null && pending.IsCompleted)
        {
            try
            {
                var result = pending.GetAwaiter().GetResult();
                if (discardPending || now >= requestedAt + .4) result = null;
                points = result?.Points;
                if (!PlacementConfirmed && instrument != null) instrument.Present(result);
                visibleUntil = requestedAt + .4;
                SetVerticesDirty();
            }
            catch (Exception ex) { ReportFailure(ex); }
            pending = null;
        }
        if (points != null && now >= visibleUntil)
        {
            points = null;
            if (instrument != null) instrument.Present(null);
            SetVerticesDirty();
        }
    }

    public void Invalidate()
    {
        if (PlacementConfirmed) PlacementLost?.Invoke();
        PlacementConfirmed = false;
        discardPending = true;
        points = null;
        if (instrument != null) instrument.Present(null);
        SetVerticesDirty();
    }

    private void ReportFailure(Exception ex)
    {
        failed = true;
        Invalidate();
        Debug.LogWarning($"Marker axes unavailable: {ex.Message}", this);
    }

    protected override void OnDisable()
    {
        Invalidate();
        base.OnDisable();
    }

    protected override void OnDestroy()
    {
        if (instrument != null) Destroy(instrument.gameObject);
        if (worker != null)
        {
            try { if (!worker.HasExited) worker.Kill(); }
            finally { worker.Dispose(); }
        }
        base.OnDestroy();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (points == null) return;
        Rect rect = rectTransform.rect;
        Vector2 origin = Rect.NormalizedToPoint(rect, points[0]);
        for (int i = 1; i <= 3; i++)
        {
            Vector2 end = Rect.NormalizedToPoint(rect, points[i]);
            Vector2 side = Vector2.Perpendicular((end - origin).normalized) * 2;
            Color color = i == 1 ? Color.red : i == 2 ? Color.green : Color.blue;
            int start = mesh.currentVertCount;
            mesh.AddVert(origin - side, color, Vector2.zero);
            mesh.AddVert(origin + side, color, Vector2.zero);
            mesh.AddVert(end + side, color, Vector2.zero);
            mesh.AddVert(end - side, color, Vector2.zero);
            mesh.AddTriangle(start, start + 1, start + 2);
            mesh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
