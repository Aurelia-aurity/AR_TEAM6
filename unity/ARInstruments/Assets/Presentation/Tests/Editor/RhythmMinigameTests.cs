using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

public sealed class RhythmMinigameTests
{
    private const MinigameStroke R = MinigameStroke.Rest;
    private const MinigameStroke D = MinigameStroke.Deong;
    private const MinigameStroke K = MinigameStroke.Kung;
    private const MinigameStroke T = MinigameStroke.Deok;
    private const MinigameStroke B = MinigameStroke.Buk;

    [Test]
    public void ScoresMatchTheAttachedNotation()
    {
        CollectionAssert.AreEqual(new[] { D, R, R, K, R, R, K, R, T, K, R, R }, RhythmMinigameScores.Janggu);
        CollectionAssert.AreEqual(new[] { B, R, R, B, R, R, R, B, R, B, R, R }, RhythmMinigameScores.Buk);
        Assert.AreSame(RhythmMinigameScores.Buk, RhythmMinigameScores.For(ScreenInstrument.Buk));
        Assert.AreSame(RhythmMinigameScores.Janggu, RhythmMinigameScores.For(ScreenInstrument.Janggu));
    }

    [Test]
    public void HeadsMapFromCentreAndRimRegions()
    {
        var expected = new Dictionary<string, MinigameHead>
        {
            ["janggu_head_a_inner"] = MinigameHead.JangguA, ["janggu_head_a_outer"] = MinigameHead.JangguA,
            ["janggu_head_b_inner"] = MinigameHead.JangguB, ["janggu_head_b_outer"] = MinigameHead.JangguB,
            ["buk_head_a_inner"] = MinigameHead.Buk, ["buk_head_b_outer"] = MinigameHead.Buk
        };
        foreach (var pair in expected)
        {
            Assert.IsTrue(RhythmMinigameScores.TryMapHead(pair.Key, out MinigameHead head), pair.Key);
            Assert.AreEqual(pair.Value, head, pair.Key);
        }
        Assert.IsFalse(RhythmMinigameScores.TryMapHead("unknown", out _));
        Assert.IsFalse(RhythmMinigameScores.TryMapHead(null, out _));
    }

    [Test]
    public void CursorMovesOneCellPerHalfSecond()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Janggu, 10f);
        Assert.AreEqual(-1, judge.CellAt(9.99f));
        Assert.AreEqual(0, judge.CellAt(10f));
        Assert.AreEqual(0, judge.CellAt(10.49f));
        Assert.AreEqual(1, judge.CellAt(10.5f));
        Assert.AreEqual(11, judge.CellAt(15.99f));
        Assert.AreEqual(12, judge.CellAt(16f));
        Assert.AreEqual(12, judge.CellAt(100f));
    }

    [Test]
    public void CorrectStrokesSucceedAndUnplayedCellsFailWhenTheyClose()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Janggu, 0f);
        var judged = new List<(int, MinigameCellResult)>();
        judge.CellJudged += (cell, result) => judged.Add((cell, result));

        judge.Hit(MinigameHead.JangguA, 0.10f);
        judge.Hit(MinigameHead.JangguB, 0.14f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(0), "덩 needs both heads");

        judge.Hit(MinigameHead.JangguB, 1.60f);
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(3), "a single head waits for a possible pair");
        judge.Advance(1.71f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(3));

        judge.Advance(3.49f);
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(6), "the cell is still open");
        judge.Advance(3.5f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(6), "nothing was played in the cell");

        judge.Hit(MinigameHead.JangguA, 4.2f);
        judge.Advance(4.4f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(8));
        Assert.IsFalse(judge.IsFinished);

        judge.Advance(6f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(9));
        Assert.IsTrue(judge.IsFinished);
        Assert.AreEqual(5, judge.TargetCount);
        Assert.AreEqual(3, judge.SuccessCount);
        Assert.AreEqual(2, judge.FailureCount);
        CollectionAssert.AreEqual(new[]
        {
            (0, MinigameCellResult.Success), (3, MinigameCellResult.Success), (6, MinigameCellResult.Failure),
            (8, MinigameCellResult.Success), (9, MinigameCellResult.Failure)
        }, judged);
    }

    [Test]
    public void WrongStrokesFailAndTheFirstStrokeDecides()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Janggu, 0f);
        judge.Hit(MinigameHead.JangguA, 0.1f);
        judge.Advance(0.3f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(0), "덕 alone is not 덩");
        judge.Hit(MinigameHead.JangguB, 0.35f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(0), "the cell stays judged");

        judge.Hit(MinigameHead.JangguA, 1.6f);
        judge.Hit(MinigameHead.JangguB, 1.65f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(3), "덩 is not 쿵");

        judge.Hit(MinigameHead.JangguB, 3.1f);
        judge.Advance(3.3f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(6));
        judge.Hit(MinigameHead.JangguA, 3.35f);
        judge.Advance(3.6f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(6), "a later stroke changes nothing");

        judge.Hit(MinigameHead.Buk, 4.1f);
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(8), "a buk stroke is not 덕");
    }

    [Test]
    public void HitsOnRestsAndBeforeTheFirstCellAreIgnored()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Janggu, 1f);
        judge.Hit(MinigameHead.JangguA, 0.5f);
        judge.Hit(MinigameHead.JangguB, 0.55f);
        judge.Advance(0.99f);
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(0));

        judge.Hit(MinigameHead.JangguA, 1.6f);
        judge.Hit(MinigameHead.JangguB, 1.9f);
        judge.Advance(2.4f);
        Assert.AreEqual(0, judge.SuccessCount);
        Assert.AreEqual(1, judge.FailureCount, "only the unplayed 덩 cell fails");
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(1));
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(2));
    }

    [Test]
    public void APairStartedNearTheCellEndBelongsToThatCell()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Janggu, 0f);
        judge.Hit(MinigameHead.JangguB, 0.46f);
        judge.Advance(0.52f);
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(0), "the cell waits for the pair");
        judge.Hit(MinigameHead.JangguA, 0.53f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(0));

        judge.Hit(MinigameHead.JangguB, 1.98f);
        judge.Advance(2.05f);
        Assert.AreEqual(MinigameCellResult.None, judge.ResultAt(3));
        judge.Advance(2.1f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(3));
    }

    [Test]
    public void BukAcceptsEitherHead()
    {
        var judge = new RhythmMinigameJudge(RhythmMinigameScores.Buk, 0f);
        judge.Hit(MinigameHead.Buk, 0.2f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(0), "buk strokes are judged at once");
        judge.Hit(MinigameHead.Buk, 1.7f);
        judge.Hit(MinigameHead.JangguA, 3.7f);
        judge.Advance(6f);
        Assert.AreEqual(MinigameCellResult.Success, judge.ResultAt(3));
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(7));
        Assert.AreEqual(MinigameCellResult.Failure, judge.ResultAt(9));
        Assert.IsTrue(judge.IsFinished);
        Assert.AreEqual(4, judge.TargetCount);
        Assert.AreEqual(2, judge.SuccessCount);
    }

    [Test]
    public void MetronomeCountsInFourBeatsAndAccentsTheFirstBeatOfEachBar()
    {
        const int rate = 8000;
        Assert.AreEqual(8, RhythmMinigameMetronome.ClickCount(12, 3, 4));
        float[] track = RhythmMinigameMetronome.Build(rate, 12, 3, 4, 0.5f, 1f);
        int click = Mathf.CeilToInt(RhythmMinigameMetronome.ClickSeconds * rate);
        Assert.AreEqual(Mathf.RoundToInt(7 * 1.5f * rate) + click, track.Length, "the last click ends the track");

        float[] peaks = ClickPeaks(track, 8, rate, click);
        for (int k = 0; k < 8; k++)
        {
            bool accent = k == 0 || k == 4;
            float level = accent ? 1f : RhythmMinigameMetronome.BeatLevel;
            Assert.That(peaks[k], Is.InRange(0.6f * level, level), $"click {k} level");
            if (!accent) Assert.Greater(Mathf.Min(peaks[0], peaks[4]), peaks[k],
                "the first count-in beat and the first cell are accented");
        }

        float[] shortCountIn = RhythmMinigameMetronome.Build(rate, 12, 3, 2, 0.5f, 1f);
        float[] shortPeaks = ClickPeaks(shortCountIn, 6, rate, click);
        Assert.Greater(shortPeaks[0], shortPeaks[1], "the very first click is always high");
        Assert.Greater(shortPeaks[2], shortPeaks[1], "the first cell is high");
        Assert.Greater(shortPeaks[2], shortPeaks[3]);
    }

    private static float[] ClickPeaks(float[] track, int clicks, int rate, int click)
    {
        var peaks = new float[clicks];
        for (int k = 0; k < clicks; k++)
        {
            int offset = Mathf.RoundToInt(k * 1.5f * rate);
            Assert.AreEqual(0f, track[offset], $"click {k} starts without a pop");
            for (int i = 0; i < click; i++) peaks[k] = Mathf.Max(peaks[k], Mathf.Abs(track[offset + i]));
            int next = k < clicks - 1 ? Mathf.RoundToInt((k + 1) * 1.5f * rate) : track.Length;
            float between = 0f;
            for (int i = offset + click; i < next; i++) between = Mathf.Max(between, Mathf.Abs(track[i]));
            Assert.AreEqual(0f, between, $"silence after click {k}");
        }
        return peaks;
    }

    [Test]
    public void AudioClockFillsGapsBetweenBuffersAndNeverStepsBack()
    {
        var clock = new RhythmMinigameClock();
        Assert.AreEqual(10.0, clock.Sample(10.0, 100.0), 1e-9);
        Assert.AreEqual(10.004, clock.Sample(10.0, 100.004), 1e-9, "a stale DSP reading is extrapolated");
        Assert.AreEqual(10.0053, clock.Sample(10.0053, 100.005), 1e-9, "a new buffer resets the extrapolation");
        Assert.AreEqual(10.0253, clock.Sample(10.0053, 100.025), 1e-9);
        Assert.AreEqual(10.0253, clock.Sample(10.0106, 100.026), 1e-9, "a late buffer does not move the clock back");
        Assert.AreEqual(10.0306, clock.Sample(10.0306, 100.031), 1e-9, "the clock rejoins the DSP clock once it leads");
        Assert.AreEqual(0.0, clock.Shift);

        double before = clock.Sample(10.0306, 100.032);
        double after = clock.Sample(0.5, 100.040);
        Assert.AreEqual(before + 0.008, after, 1e-9, "an audio restart keeps the clock continuous");
        Assert.AreEqual(after - 0.5, clock.Shift, 1e-9, "Shift maps the clock back to dspTime");
        Assert.AreEqual(after + 0.01, clock.Sample(0.51, 100.050), 1e-9);

        var silent = new RhythmMinigameClock();
        silent.Sample(0.0, 5.0);
        Assert.AreEqual(0.5, silent.Sample(0.0, 5.5), 1e-9, "without audio the clock follows realtime");
    }

    [Test]
    public void MinigameRunsOnlyWithTheSession()
    {
        var state = new ScreenControlState();
        var changes = new List<bool>();
        state.MinigameChanged += changes.Add;
        state.ToggleMinigame();
        Assert.IsFalse(state.IsMinigameActive);
        Assert.AreEqual("실행 중에만 미니게임을 시작할 수 있습니다.", state.Message);

        state.ReportRunning(true);
        state.ToggleMinigame();
        Assert.IsTrue(state.IsMinigameActive);
        Assert.AreEqual("", state.Message);
        state.ToggleMinigame();
        Assert.IsFalse(state.IsMinigameActive);

        state.ToggleMinigame();
        state.SelectInstrument(ScreenInstrument.Buk);
        Assert.IsFalse(state.IsMinigameActive, "the score follows the instrument");

        state.ToggleMinigame();
        int id = 0;
        state.RunRequested += (request, running) => id = request;
        state.ToggleRun();
        Assert.IsTrue(state.IsMinigameActive, "a pending stop keeps the game");
        state.CompleteRunRequest(id, false);
        Assert.IsTrue(state.IsMinigameActive, "a failed stop keeps the game");
        state.ToggleRun();
        state.CompleteRunRequest(id, true);
        Assert.IsFalse(state.IsMinigameActive);

        state.ReportRunning(true);
        state.ToggleMinigame();
        state.ReportRunning(false);
        Assert.IsFalse(state.IsMinigameActive);
        CollectionAssert.AreEqual(new[] { true, false, true, false, true, false, true, false }, changes);
    }

    [UnityTest]
    public IEnumerator CameraPrefabShowsTheScoreAboveTheVideoAndColoursCells()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        yield return new EnterPlayMode();
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Presentation/Prefabs/CameraDisplay.prefab");
        var instance = Object.Instantiate(asset);
        var camera = new GameObject("Capture Camera").AddComponent<Camera>();
        var canvas = instance.GetComponent<Canvas>();
        var target = CameraDisplayViewTests.PrepareCapture(canvas, camera, 1280, 720);
        yield return null;
        var bar = instance.GetComponent<ScreenControlBar>();
        var view = instance.GetComponent<RhythmMinigameView>();
        Assert.IsNotNull(view);
        var button = bar.transform.Find("ScreenControls/SafeArea/BottomBar/Minigame").GetComponent<Button>();
        var label = button.GetComponentInChildren<Text>();
        Assert.AreEqual("미니게임", label.text);
        Assert.IsFalse(view.Strip.gameObject.activeSelf);

        button.onClick.Invoke();
        Assert.IsFalse(bar.State.IsMinigameActive, "the session is not running yet");
        Assert.IsFalse(view.Strip.gameObject.activeSelf);

        bar.State.ReportRunning(true);
        button.onClick.Invoke();
        Assert.AreEqual("미니게임 종료", label.text);
        Assert.IsTrue(view.Strip.gameObject.activeSelf);
        Assert.AreEqual("장구", view.Title.text);
        Assert.AreEqual(12, view.VisibleCellCount);
        IReadOnlyList<MinigameStroke> score = RhythmMinigameScores.Janggu;
        for (int i = 0; i < score.Count; i++)
        {
            bool ring = score[i] == D || score[i] == K;
            bool stroke = score[i] == D || score[i] == T;
            Assert.AreEqual(ring, view.CellHasRing(i), $"ring in cell {i + 1}");
            Assert.AreEqual(stroke, view.CellHasStroke(i), $"stroke in cell {i + 1}");
        }

        float start = view.Judge.StartTime;
        Assert.AreEqual(RhythmMinigameView.ScheduleDelay + 6f, start, 1e-4f,
            "four metronome beats of three cells lead in after the scheduling delay");
        Assert.AreEqual("준비 4", view.Status.text);
        view.Tick(start - 4.6f);
        Assert.AreEqual("준비 4", view.Status.text);
        view.Tick(start - 4.4f);
        Assert.AreEqual("준비 3", view.Status.text);
        view.Tick(start - 1.4f);
        Assert.AreEqual("준비 1", view.Status.text);
        AudioClip click = view.Metronome.clip;
        Assert.IsNotNull(click, "the metronome is scheduled with the game");
        Assert.AreEqual(7 * 1.5f + RhythmMinigameMetronome.ClickSeconds, click.length, 0.01f);
        Assert.IsFalse(view.CursorRect.gameObject.activeSelf);

        Canvas.ForceUpdateCanvases();
        view.Layout();
        var root = (RectTransform)instance.transform;
        var viewport = instance.GetComponent<CameraDisplayView>().ViewportRect;
        var frame = (RectTransform)viewport.parent;
        Rect strip = LocalRect(root, view.Strip);
        Rect video = LocalRect(root, viewport);
        Assert.That(strip.yMin, Is.GreaterThanOrEqualTo(LocalRect(root, frame).yMax - 0.5f), "above the preview");
        Assert.That(strip.yMax, Is.LessThanOrEqualTo(root.rect.yMax + 0.5f), "inside the screen");
        var header = root.Find("Header/Title").GetComponent<Text>();
        header.text = "LIVE CAMERA PREVIEW";
        view.Layout();
        strip = LocalRect(root, view.Strip);
        Rect headerRect = LocalRect(root, header.rectTransform);
        Assert.That(video.xMin, Is.LessThan(headerRect.xMin + header.preferredWidth), "this layout starts the video under the title");
        Assert.That(strip.xMin, Is.GreaterThanOrEqualTo(headerRect.xMin + header.preferredWidth), "the title stays readable");
        Assert.AreEqual(video.xMax, strip.xMax, 0.5f, "the strip still ends with the video");
        header.text = "";
        view.Layout();
        strip = LocalRect(root, view.Strip);
        Assert.AreEqual(video.center.x, strip.center.x, 0.5f, "centred on the video");
        Assert.AreEqual(video.width, strip.width, 0.5f, "as wide as the video");

        Publish("janggu_head_a_inner", start + 0.05f, view);
        Publish("janggu_head_b_outer", start + 0.08f, view);
        view.Tick(start + 0.2f);
        Assert.IsTrue(view.CursorRect.gameObject.activeSelf);
        Assert.AreEqual(0f, view.CursorRect.anchorMin.x, 1e-4f);
        Assert.AreEqual(RhythmMinigameView.SuccessColor, view.CellBackground(0).color);
        Assert.AreEqual("성공 1 / 5", view.Status.text);

        Publish("janggu_head_a_inner", start + 1.6f, view);
        view.Tick(start + 1.8f);
        Assert.AreEqual(3f / 12f, view.CursorRect.anchorMin.x, 1e-4f);
        Assert.AreEqual(RhythmMinigameView.FailureColor, view.CellBackground(3).color);
        Assert.AreEqual(RhythmMinigameView.EmptyColor, view.CellBackground(1).color, "rests stay blank");

        view.Tick(start + 6.1f);
        Assert.IsFalse(view.CursorRect.gameObject.activeSelf);
        Assert.AreEqual("완료 · 성공 1 / 5", view.Status.text);
        Assert.AreEqual(RhythmMinigameView.FailureColor, view.CellBackground(9).color);

        button.onClick.Invoke();
        Assert.IsFalse(view.Strip.gameObject.activeSelf);
        Assert.AreEqual("미니게임", label.text);
        Assert.IsNull(view.Metronome.clip, "closing the game stops the metronome");
        yield return null;
        Assert.IsTrue(click == null, "the click track is released");

        bar.State.SelectInstrument(ScreenInstrument.Buk);
        button.onClick.Invoke();
        Assert.AreEqual("북", view.Title.text);
        Assert.AreEqual(RhythmMinigameView.EmptyColor, view.CellBackground(0).color, "a new game starts blank");
        for (int i = 0; i < RhythmMinigameScores.Buk.Count; i++)
        {
            Assert.AreEqual(RhythmMinigameScores.Buk[i] == B, view.CellHasRing(i), $"buk ring in cell {i + 1}");
            Assert.IsFalse(view.CellHasStroke(i));
        }
        bar.State.ReportRunning(false);
        Assert.IsFalse(view.Strip.gameObject.activeSelf, "stopping the session closes the game");

        CameraDisplayViewTests.ReleaseCapture(canvas, camera, target);
        Object.Destroy(camera.gameObject);
        Object.Destroy(instance);
        yield return new ExitPlayMode();
    }

    private static Rect LocalRect(RectTransform root, RectTransform rect)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        Vector2 min = root.InverseTransformPoint(corners[0]);
        Vector2 max = root.InverseTransformPoint(corners[2]);
        return Rect.MinMaxRect(Mathf.Min(min.x, max.x), Mathf.Min(min.y, max.y),
            Mathf.Max(min.x, max.x), Mathf.Max(min.y, max.y));
    }

    private static void Publish(string region, float time, RhythmMinigameView view)
    {
        view.HandleHit(new HitEvent { ContextVersion = GameEventBus.ContextVersion, InstrumentId = region }, time);
    }
}
