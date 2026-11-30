using NUnit.Framework;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEditor.SceneManagement;

public sealed class ScreenControlStateTests
{
    private static int receivedRequestId;
    [UnityTest]
    public IEnumerator MainSceneButtonsDriveStateAndMenuOpensAboveBar()
    {
        EditorSceneManager.OpenScene("Assets/Shared/Scenes/Main.unity");
        yield return new EnterPlayMode();
        var bar = Object.FindFirstObjectByType<ScreenControlBar>();
        Assert.IsNotNull(bar);
        yield return null;
        Canvas.ForceUpdateCanvases();
        Transform root = bar.transform.Find("ScreenControls/SafeArea");
        var run = root.Find("BottomBar/RunStop").GetComponent<Button>();
        var instrument = root.Find("BottomBar/Instrument").GetComponent<Button>();
        var instrumentLabel = instrument.GetComponentInChildren<Text>();
        var mode = root.Find("BottomBar/Mode").GetComponent<Button>();
        GameObject popup = root.Find("InstrumentPopup").gameObject;
        GameObject notice = root.Find("InstrumentDevelopmentNotice").gameObject;
        var noticeMessage = notice.transform.Find("Panel/Message").GetComponent<Text>();
        var confirm = notice.transform.Find("Panel/Confirm").GetComponent<Button>();
        var instrumentChanges = new List<ScreenInstrument>();
        bar.State.InstrumentChanged += instrumentChanges.Add;
        Assert.IsFalse(popup.activeSelf);
        Assert.IsFalse(notice.activeSelf);
        Assert.AreEqual("장구  ▴", instrumentLabel.text);
        yield return Click(instrument);
        Assert.IsTrue(popup.activeSelf);
        RectTransform options = (RectTransform)popup.transform.Find("Options");
        Assert.Greater(options.anchoredPosition.y, 64);
        string[] names = { "장구", "북", "징", "꽹과리" };
        for (int i = 0; i < names.Length; i++) Assert.AreEqual(names[i], options.GetChild(i).name);
        var bukOption = options.Find("북").GetComponent<Button>();
        yield return Click(bukOption);
        Assert.AreEqual(ScreenInstrument.Buk, bar.State.Instrument);
        Assert.AreEqual("북  ▴", instrumentLabel.text);
        Assert.AreEqual(1, instrumentChanges.Count);
        Assert.IsFalse(popup.activeSelf);
        mode.onClick.Invoke();
        Assert.AreEqual(ScreenMode.Administrator, bar.State.Mode);
        receivedRequestId = 0;
        bar.State.RunRequested += (id, running) => receivedRequestId = id;
        run.onClick.Invoke();
        Assert.IsFalse(run.interactable);
        Assert.AreEqual("시작 중…", run.GetComponentInChildren<Text>().text);
        bar.State.CompleteRunRequest(receivedRequestId, true);
        Assert.AreEqual("정지", run.GetComponentInChildren<Text>().text);
        Assert.IsTrue(run.interactable);

        yield return Click(instrument);
        yield return Click(bukOption);
        Assert.IsFalse(popup.activeSelf);
        Assert.IsFalse(notice.activeSelf);
        Assert.IsTrue(bar.State.IsRunning);
        Assert.AreEqual(1, instrumentChanges.Count);

        Assert.AreEqual("확인", confirm.GetComponentInChildren<Text>(true).text);
        foreach (var (name, message) in new[] { ("징", "징은 개발 중입니다"), ("꽹과리", "꽹과리는 개발 중입니다") })
        {
            yield return Click(instrument);
            yield return Click(options.Find(name).GetComponent<Button>());
            Assert.IsFalse(popup.activeSelf);
            Assert.IsTrue(notice.activeSelf);
            Assert.AreEqual(message, noticeMessage.text);
            Assert.AreEqual(ScreenInstrument.Buk, bar.State.Instrument);
            Assert.AreEqual("북  ▴", instrumentLabel.text);
            Assert.AreEqual(1, instrumentChanges.Count);
            Assert.IsTrue(bar.State.IsRunning);
            yield return Click(confirm);
            Assert.IsFalse(notice.activeSelf);
            Assert.AreEqual(instrument.gameObject, EventSystem.current.currentSelectedGameObject);
            Assert.IsTrue(bar.State.IsRunning);
        }

        yield return Click(instrument);
        yield return Click(options.Find("장구").GetComponent<Button>());
        Assert.IsFalse(popup.activeSelf);
        Assert.AreEqual(ScreenInstrument.Janggu, bar.State.Instrument);
        Assert.AreEqual("장구  ▴", instrumentLabel.text);
        CollectionAssert.AreEqual(new[] { ScreenInstrument.Buk, ScreenInstrument.Janggu }, instrumentChanges);
        yield return new ExitPlayMode();
    }

    private static IEnumerator Click(Button button)
    {
        // The canvas may batch newly shown graphics after the next test update.
        double deadline = Time.realtimeSinceStartupAsDouble + 2;
        while (button.image.depth < 0 && Time.realtimeSinceStartupAsDouble < deadline)
            yield return null;
        Assert.That(button.image.depth, Is.GreaterThanOrEqualTo(0), $"{button.name} must be rendered before clicking");

        var rect = (RectTransform)button.transform;
        Camera eventCamera = button.GetComponentInParent<GraphicRaycaster>().eventCamera;
        var pointer = new PointerEventData(EventSystem.current)
        {
            position = RectTransformUtility.WorldToScreenPoint(eventCamera, rect.TransformPoint(rect.rect.center)),
            button = PointerEventData.InputButton.Left
        };
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointer, hits);
        Assert.That(hits, Is.Not.Empty, $"{button.name} at {pointer.position}, screen {Screen.width}×{Screen.height}");
        GameObject target = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject);
        Assert.AreEqual(button.gameObject, target, button.name);
        ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerClickHandler);
    }

    [Test]
    public void StartWaitsForAcknowledgementAndIgnoresDoubleClick()
    {
        var state = new ScreenControlState();
        int id = 0, calls = 0;
        state.RunRequested += (request, running) => { id = request; calls++; Assert.IsTrue(running); };
        state.ToggleRun();
        state.ToggleRun();
        Assert.IsFalse(state.IsRunning);
        Assert.IsTrue(state.IsPending);
        Assert.AreEqual(1, calls);
        state.CompleteRunRequest(id, true);
        Assert.IsTrue(state.IsRunning);
        Assert.IsFalse(state.IsPending);
    }

    [Test]
    public void FailedStopKeepsRunningAndSuccessfulRetryStops()
    {
        var state = new ScreenControlState();
        int id = 0;
        state.RunRequested += (request, running) => id = request;
        state.ReportRunning(true);
        state.ToggleRun();
        state.CompleteRunRequest(id, false);
        Assert.IsTrue(state.IsRunning);
        state.ToggleRun();
        state.CompleteRunRequest(id, true);
        Assert.IsFalse(state.IsRunning);
    }

    [Test]
    public void LateAcknowledgementCannotCompleteNewRequest()
    {
        var state = new ScreenControlState();
        int id = 0;
        state.RunRequested += (request, running) => id = request;
        state.ToggleRun();
        int expired = id;
        state.CancelPending("timeout");
        state.ToggleRun();
        state.CompleteRunRequest(expired, true);
        Assert.IsFalse(state.IsRunning);
        Assert.IsTrue(state.IsPending);
        state.CompleteRunRequest(id, true);
        Assert.IsTrue(state.IsRunning);
    }

    [Test]
    public void MissingBackendDoesNotPretendToStart()
    {
        var state = new ScreenControlState();
        state.ToggleRun();
        Assert.IsFalse(state.IsRunning);
        Assert.IsFalse(state.IsPending);
        Assert.IsNotEmpty(state.Message);
    }

    [Test]
    public void ModeAndInstrumentSelectionsRetainIndependentState()
    {
        var state = new ScreenControlState();
        int changes = 0;
        state.InstrumentChanged += _ => changes++;
        state.SelectInstrument(ScreenInstrument.Jing);
        state.ToggleMode();
        Assert.AreEqual(ScreenMode.Administrator, state.Mode);
        state.ToggleMode();
        Assert.AreEqual(ScreenMode.User, state.Mode);
        Assert.AreEqual(ScreenInstrument.Jing, state.Instrument);
        Assert.AreEqual(1, changes);
        Assert.IsFalse(state.IsRunning);
    }

    [Test]
    public void SetModeUpdatesStateIdempotentlyAndRejectsInvalidValues()
    {
        var state = new ScreenControlState();
        int modeChanges = 0;
        ScreenMode latest = state.Mode;
        state.ModeChanged += mode => { modeChanges++; latest = mode; };

        state.SetMode(ScreenMode.User);
        Assert.AreEqual(0, modeChanges);

        state.SetMode(ScreenMode.Administrator);
        Assert.AreEqual(ScreenMode.Administrator, state.Mode);
        Assert.AreEqual(ScreenMode.Administrator, latest);
        Assert.AreEqual(1, modeChanges);

        state.SetMode(ScreenMode.Administrator);
        Assert.AreEqual(1, modeChanges);

        Assert.Throws<System.ArgumentOutOfRangeException>(() => state.SetMode((ScreenMode)99));
    }
}
