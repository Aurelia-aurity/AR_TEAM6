using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

// Windows Editor overlay for a calibrated camera stream.
public sealed class LiveMarkerAxes : MaskableGraphic
{
    internal const string DefaultCalibrationProfilePath = "docs/calibration/droidcam-primary-1280x720.json";
    private const double WorkerTimeoutSeconds = 5;
    private string expectedDeviceName;
    private string calibrationProfilePath = DefaultCalibrationProfilePath;
    private Vector2Int frameSize;
    private Color32[] pixels;
    private byte[] gray;
    private Process worker;
    private Task<Observation> pending;
    private Task workerCleanup;
    private MarkerInstrumentImage instrument;
    private GameObject jangguPrefab, bukPrefab;
    private ScreenInstrument selectedInstrument = ScreenInstrument.Janggu;

    [Serializable]
    private sealed class Profile
    {
        public int[] image_size_px = null;
        public CameraProfile camera = null;
    }

    [Serializable]
    private sealed class CameraProfile
    {
        public int frame_width_px = 0;
        public int frame_height_px = 0;
    }

    internal sealed class Observation
    {
        public Vector2Int FrameSize;
        public readonly Vector2[] Points = new Vector2[4];
        public Vector3 Origin, HeadDirection, TableNormal;
        public Vector4 Intrinsics;
        public readonly float[] Distortion = new float[5];
        public float ReprojectionErrorPx;
    }

    internal sealed class MarkerPoseStabilizer
    {
        public const int DefaultWindowSize = 12;
        public const double MaxSampleAgeSeconds = 1.5;
        public const float MoveResetDistanceMeters = 0.15f;

        private readonly List<(double time, Observation obs)> window = new List<(double, Observation)>(DefaultWindowSize);
        private readonly List<float> scratch = new List<float>(DefaultWindowSize);

        public int Count => window.Count;
        public float LatestReprojectionErrorPx { get; private set; }

        public void Reset()
        {
            window.Clear();
            LatestReprojectionErrorPx = 0.0f;
        }

        public Observation PushAndStabilize(Observation sample, double timeSeconds)
        {
            if (sample == null)
            {
                return null;
            }

            if (window.Count > 0)
            {
                Vector3 previous = window[window.Count - 1].obs.Origin;
                if (Vector3.Distance(previous, sample.Origin) > MoveResetDistanceMeters)
                {
                    window.Clear();
                }
            }

            for (int i = window.Count - 1; i >= 0; i--)
            {
                if (timeSeconds - window[i].time > MaxSampleAgeSeconds)
                {
                    window.RemoveAt(i);
                }
            }

            window.Add((timeSeconds, sample));
            while (window.Count > DefaultWindowSize)
            {
                window.RemoveAt(0);
            }

            LatestReprojectionErrorPx = sample.ReprojectionErrorPx;
            var stabilized = new Observation
            {
                FrameSize = sample.FrameSize,
                Intrinsics = sample.Intrinsics,
                ReprojectionErrorPx = sample.ReprojectionErrorPx,
                Origin = new Vector3(
                    Median(o => o.Origin.x),
                    Median(o => o.Origin.y),
                    Median(o => o.Origin.z))
            };
            Array.Copy(sample.Distortion, stabilized.Distortion, sample.Distortion.Length);

            for (int p = 0; p < stabilized.Points.Length; p++)
            {
                int index = p;
                stabilized.Points[p] = new Vector2(
                    Median(o => o.Points[index].x),
                    Median(o => o.Points[index].y));
            }

            Vector3 normalSum = Vector3.zero;
            Vector3 headSum = Vector3.zero;
            for (int i = 0; i < window.Count; i++)
            {
                normalSum += window[i].obs.TableNormal.normalized;
                headSum += window[i].obs.HeadDirection.normalized;
            }

            Vector3 up = normalSum.sqrMagnitude > 1e-8f ? normalSum.normalized : sample.TableNormal.normalized;
            Vector3 orthoHead = headSum - Vector3.Dot(headSum, up) * up;
            Vector3 head = orthoHead.sqrMagnitude > 1e-8f ? orthoHead.normalized : sample.HeadDirection.normalized;
            stabilized.TableNormal = up;
            stabilized.HeadDirection = head;
            return stabilized;
        }

        private float Median(Func<Observation, float> selector)
        {
            scratch.Clear();
            for (int i = 0; i < window.Count; i++)
            {
                scratch.Add(selector(window[i].obs));
            }

            scratch.Sort();
            int n = scratch.Count;
            if ((n & 1) == 1)
            {
                return scratch[n / 2];
            }

            return 0.5f * (scratch[n / 2 - 1] + scratch[n / 2]);
        }
    }

    internal event Action PlacementLost;
    internal PlayContextSnapshot Snapshot(long version) => instrument != null && instrument.isActiveAndEnabled
        ? instrument.Snapshot(version, session, (InstrumentType)selectedInstrument) : null;
    public bool PlacementConfirmed { get; private set; }
    public bool CanConfirm => instrument != null && instrument.isActiveAndEnabled
        && points != null && Time.realtimeSinceStartupAsDouble < visibleUntil;
    public int StableSampleCount => stabilizer.Count;
    public float LastReprojectionErrorPx => stabilizer.LatestReprojectionErrorPx;

    private readonly MarkerPoseStabilizer stabilizer = new MarkerPoseStabilizer();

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
        GameObject bukPrefab = null, string deviceName = null, string calibrationProfilePath = null)
    {
        var go = new GameObject("MarkerAxes", typeof(RectTransform), typeof(CanvasRenderer), typeof(LiveMarkerAxes));
        var axes = go.GetComponent<LiveMarkerAxes>();
        axes.rectTransform.SetParent(image, false);
        axes.rectTransform.anchorMin = Vector2.zero;
        axes.rectTransform.anchorMax = Vector2.one;
        axes.rectTransform.offsetMin = axes.rectTransform.offsetMax = Vector2.zero;
        axes.raycastTarget = false;
        axes.expectedDeviceName = deviceName?.Trim();
        if (!string.IsNullOrWhiteSpace(calibrationProfilePath))
            axes.calibrationProfilePath = calibrationProfilePath.Trim();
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
        bool newSession = frame.SessionId != session;
        if (newSession || flipped != frame.VerticallyMirrored || rotation != frame.ClockwiseRotation)
        {
            Invalidate();
            session = frame.SessionId;
            flipped = frame.VerticallyMirrored;
            rotation = frame.ClockwiseRotation;
        }
        if (newSession) failed = false;
        if (rotation != 0)
        {
            RejectFrame($"Marker axes require an upright input (0° rotation). Received {rotation}°.");
            return;
        }
        if (!string.IsNullOrEmpty(expectedDeviceName) && !string.Equals(device, expectedDeviceName, StringComparison.Ordinal))
        {
            RejectFrame($"Marker axes require camera '{expectedDeviceName}'. Received '{device}'.");
            return;
        }
        if (failed || frame.Texture == null) return;

        double now = Time.realtimeSinceStartupAsDouble;
        try
        {
            if (frameSize == default) LoadProfile();
            if (frame.Texture.width != frameSize.x || frame.Texture.height != frameSize.y)
            {
                RejectFrame($"Marker axes require {frameSize.x}x{frameSize.y} for the configured profile. "
                    + $"Received {frame.Texture.width}x{frame.Texture.height}.");
                return;
            }
            warning = null;
            if (PlacementConfirmed || pending != null || workerCleanup is { IsCompleted: false }
                || now - requestedAt < 0.1)
                return;

            if (frame.Texture is WebCamTexture webcam)
                pixels = webcam.GetPixels32(pixels);
            else if (frame.Texture is Texture2D texture && texture.isReadable)
                pixels = texture.GetPixels32();
            else return;

            worker ??= StartWorker(calibrationProfilePath, frameSize);
            var input = worker.StandardInput.BaseStream;
            var output = worker.StandardOutput.BaseStream;
            var ownedPixels = pixels;
            var ownedGray = gray ??= new byte[checked(frameSize.x * frameSize.y)];
            var size = frameSize;
            bool flip = flipped;
            requestedAt = now;
            discardPending = false;
            // Only this request may use the pipes and pixel buffers until it completes.
            pending = Task.Run(() => Detect(input, output, ownedPixels, ownedGray, size, flip));
        }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private void RejectFrame(string message)
    {
        Invalidate();
        if (warning != message) Debug.LogWarning(message, this);
        warning = message;
    }

    private void LoadProfile()
    {
        string repository = Path.GetFullPath(Path.Combine(Application.dataPath, "../../.."));
        calibrationProfilePath = Path.GetFullPath(Path.Combine(repository, calibrationProfilePath));
        var profile = JsonUtility.FromJson<Profile>(File.ReadAllText(calibrationProfilePath));
        if (profile?.image_size_px is { Length: 2 } size)
            frameSize = new Vector2Int(size[0], size[1]);
        else if (profile?.image_size_px == null && profile?.camera != null)
            frameSize = new Vector2Int(profile.camera.frame_width_px, profile.camera.frame_height_px);
        if (frameSize.x <= 0 || frameSize.y <= 0)
        {
            frameSize = default;
            throw new InvalidDataException($"No valid frame size in marker calibration '{calibrationProfilePath}'.");
        }
    }

    private static Process StartWorker(string profilePath, Vector2Int size)
    {
        string project = Path.GetDirectoryName(Application.dataPath);
        string environment = Path.Combine(project, "Library/MarkerPython");
        string launcher = Path.Combine(environment, "Scripts/python.exe");
        string script = Path.GetFullPath(Path.Combine(project, "../../tools/live_marker_axes.py"));
        if (!File.Exists(launcher) || !File.Exists(script))
            throw new FileNotFoundException("Set up the Windows Editor marker worker as described in docs/calibration/README.md.");
        // Start the interpreter itself so Kill targets the process that owns the pipes.
        string python = null;
        foreach (string line in File.ReadLines(Path.Combine(environment, "pyvenv.cfg")))
        {
            int separator = line.IndexOf('=');
            if (separator >= 0 && line.Substring(0, separator).Trim() == "home")
            {
                python = Path.Combine(line.Substring(separator + 1).Trim(), "python.exe");
                break;
            }
        }
        if (!File.Exists(python)) throw new FileNotFoundException("Marker Python base interpreter is missing.", python);
        string arguments = $"-u \"{script}\" --profile \"{profilePath}\" --expected-size {size.x} {size.y}";
        var start = new ProcessStartInfo(python, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.EnvironmentVariables["__PYVENV_LAUNCHER__"] = launcher;
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the marker worker.");
    }

    private static Vector3 ReadCameraVector(BinaryReader reader) =>
        new Vector3(reader.ReadSingle(), -reader.ReadSingle(), reader.ReadSingle());

    private static Observation Detect(Stream input, Stream output, Color32[] pixels, byte[] gray,
        Vector2Int size, bool flip)
    {
        int width = size.x, height = size.y;
        for (int y = 0; y < height; y++)
        {
            int source = (flip ? y : height - 1 - y) * width;
            for (int x = 0; x < width; x++)
            {
                Color32 c = pixels[source + x];
                gray[y * width + x] = (byte)((77 * c.r + 150 * c.g + 29 * c.b) >> 8);
            }
        }
        input.Write(gray, 0, gray.Length);
        input.Flush();
        using var reader = new BinaryReader(output, Encoding.UTF8, leaveOpen: true);
        byte status = reader.ReadByte();
        if (status == 0) return null;
        if (status != 1) throw new InvalidDataException("Invalid marker worker reply.");
        var result = new Observation { FrameSize = size };
        for (int i = 0; i < result.Points.Length; i++)
            result.Points[i] = new Vector2((reader.ReadSingle() + .5f) / width, 1 - (reader.ReadSingle() + .5f) / height);
        result.Origin = ReadCameraVector(reader);
        result.HeadDirection = ReadCameraVector(reader);
        result.TableNormal = ReadCameraVector(reader);
        result.Intrinsics = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        for (int i = 0; i < result.Distortion.Length; i++) result.Distortion[i] = reader.ReadSingle();
        result.ReprojectionErrorPx = reader.ReadSingle();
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
                if (result != null)
                    result = stabilizer.PushAndStabilize(result, now);
                points = result?.Points;
                if (!PlacementConfirmed && instrument != null) instrument.Present(result);
                visibleUntil = requestedAt + .4;
                SetVerticesDirty();
            }
            catch (Exception ex) { ReportFailure(ex); }
            pending = null;
        }
        else if (pending != null && now - requestedAt >= WorkerTimeoutSeconds)
        {
            ReportFailure(new TimeoutException("The marker worker stopped responding."));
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
        stabilizer.Reset();
        points = null;
        if (instrument != null) instrument.Present(null);
        SetVerticesDirty();
    }

    private void ReportFailure(Exception ex)
    {
        failed = true;
        StopWorker();
        Invalidate();
        Debug.LogWarning($"Marker axes unavailable: {ex.Message}", this);
    }

    private void StopWorker()
    {
        var process = worker;
        var request = pending;
        worker = null;
        pending = null;
        if (process == null) return;

        // A pending request owns the streams. Terminate its child to unblock I/O,
        // then let cleanup close the streams after that request has completed.
        bool busy = request is { IsCompleted: false };
        if (busy)
        {
            pixels = null;
            gray = null;
            TerminateWorker(process);
        }
        else CloseWorkerInput(process);
        workerCleanup = Task.Run(() => FinishWorker(process, request, busy));
    }

    private static async Task FinishWorker(Process process, Task request, bool inputOpen)
    {
        if (request != null)
        {
            if (await Task.WhenAny(request, Task.Delay(1000)).ConfigureAwait(false) != request)
            {
                TerminateWorker(process);
                // Release the restart gate while the old I/O unwinds with its own buffers.
                _ = request.ContinueWith(completed =>
                {
                    _ = completed.Exception;
                    process.Dispose();
                }, TaskScheduler.Default);
                return;
            }
            _ = request.Exception; // Observe faults caused by an intentional stop.
        }
        using (process)
        {
            try
            {
                if (inputOpen) CloseWorkerInput(process);
                if (!process.WaitForExit(250)) TerminateWorker(process);
                process.StandardOutput.Close();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Marker worker cleanup failed: {ex.Message}");
            }
        }
    }

    private static void CloseWorkerInput(Process process)
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { } // The child already closed its end of the pipe.
    }

    private static void TerminateWorker(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { } // The child exited between the two calls.
        catch (Win32Exception ex)
        {
            if (!process.HasExited) Debug.LogWarning($"Could not terminate the marker worker: {ex.Message}");
        }
    }

    protected override void OnEnable()
    {
        failed = false;
        base.OnEnable();
    }

    protected override void OnDisable()
    {
        StopWorker();
        Invalidate();
        base.OnDisable();
    }

    protected override void OnDestroy()
    {
        StopWorker();
        if (instrument != null) Destroy(instrument.gameObject);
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
