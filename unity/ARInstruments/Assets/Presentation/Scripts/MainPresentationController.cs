using System.Collections;
using UnityEngine;

/// <summary>
/// Connects ScreenControlBar UI state and active instrument models in Main.unity
/// to the shared GameEventBus without cross-module assembly references.
/// </summary>
[DisallowMultipleComponent]
public sealed class MainPresentationController : MonoBehaviour
{
    [SerializeField] private ScreenControlBar controlBar;
    [SerializeField] private GameObject jangguObject;
    [SerializeField] private GameObject bukObject;
    [SerializeField] private CalibrationManager calibrationManager;
    [SerializeField] private TrackingStatusHud statusHud;
    [SerializeField] private MainAdminPanel adminPanel;
    [SerializeField] private bool autoStartOnPlay = true;

    private bool isSyncingInstrument;
    private bool autoStartTriggered;
    private Coroutine autoStartCoroutine;

    public bool AutoStartOnPlay
    {
        get => autoStartOnPlay;
        set => autoStartOnPlay = value;
    }

    private void OnEnable()
    {
        if (controlBar == null)
        {
            controlBar = GetComponent<ScreenControlBar>();
        }

        if (controlBar != null)
        {
            controlBar.State.RunRequested += OnRunRequested;
            controlBar.State.InstrumentChanged += OnUiInstrumentChanged;
            controlBar.State.ModeChanged += OnUiModeChanged;
        }

        GameEventBus.OnRunSessionCompleted += OnRunSessionCompleted;
        GameEventBus.OnSessionRunningChanged += OnSessionRunningChanged;
        GameEventBus.OnInstrumentSelected += OnBusInstrumentSelected;

        ScreenInstrument initialInstrument = controlBar != null
            ? controlBar.State.Instrument
            : (ScreenInstrument)GameEventBus.SelectedInstrument;
        ApplyInstrumentVisual(initialInstrument);
        GameEventBus.PublishInstrumentSelected((InstrumentType)initialInstrument);

        if (adminPanel != null)
        {
            adminPanel.SetVisible(controlBar != null && controlBar.State.Mode == ScreenMode.Administrator);
            adminPanel.SetActiveInstrument(initialInstrument);
        }

        if (controlBar != null && !controlBar.State.IsPending
            && controlBar.State.IsRunning != GameEventBus.IsSessionRunning)
        {
            controlBar.State.ReportRunning(GameEventBus.IsSessionRunning);
        }

        autoStartTriggered = false;
        if (autoStartOnPlay && Application.isPlaying)
        {
            autoStartCoroutine = StartCoroutine(AutoStartAfterFirstFrame());
        }
    }

    private void OnDisable()
    {
        if (autoStartCoroutine != null)
        {
            StopCoroutine(autoStartCoroutine);
            autoStartCoroutine = null;
        }
        autoStartTriggered = false;

        if (controlBar != null)
        {
            controlBar.State.RunRequested -= OnRunRequested;
            controlBar.State.InstrumentChanged -= OnUiInstrumentChanged;
            controlBar.State.ModeChanged -= OnUiModeChanged;
        }

        GameEventBus.OnRunSessionCompleted -= OnRunSessionCompleted;
        GameEventBus.OnSessionRunningChanged -= OnSessionRunningChanged;
        GameEventBus.OnInstrumentSelected -= OnBusInstrumentSelected;
    }

    private IEnumerator AutoStartAfterFirstFrame()
    {
        yield return null;
        autoStartCoroutine = null;
        TryTriggerAutoStart(forceInTests: false);
    }

    internal bool TryTriggerAutoStart(bool forceInTests = false)
    {
        if (!isActiveAndEnabled || !autoStartOnPlay || autoStartTriggered)
        {
            return false;
        }

        if (!forceInTests && IsAutomatedTestEnvironment())
        {
            return false;
        }

        autoStartTriggered = true;
        if (controlBar != null && !controlBar.State.IsRunning && !controlBar.State.IsPending
            && !GameEventBus.IsSessionRunning)
        {
            controlBar.State.ToggleRun();
            return true;
        }

        return false;
    }

    private static bool IsAutomatedTestEnvironment()
    {
        if (Application.isBatchMode || GameObject.Find("Code-based tests runner") != null)
        {
            return true;
        }

#if UNITY_EDITOR
        // Unity Test Framework stores active EditMode/PlayMode test runs in ScriptableSingleton<TestJobDataHolder>,
        // which persists across EnterPlayMode() domain reloads in the Unity Editor GUI.
        System.Reflection.Assembly[] assemblies = System.AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < assemblies.Length; i++)
        {
            System.Type holderType = assemblies[i].GetType(
                "UnityEditor.TestTools.TestRunner.TestRun.TestJobDataHolder",
                throwOnError: false);
            if (holderType == null)
            {
                continue;
            }

            System.Reflection.PropertyInfo instanceProp = holderType.GetProperty(
                "instance",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy);
            object holder = instanceProp?.GetValue(null);
            if (holder == null)
            {
                break;
            }

            System.Reflection.FieldInfo runsField = holderType.GetField(
                "TestRuns",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (runsField?.GetValue(holder) is System.Collections.IEnumerable runs)
            {
                foreach (object run in runs)
                {
                    if (run == null)
                    {
                        continue;
                    }

                    System.Type runType = run.GetType();
                    System.Reflection.FieldInfo isRunningField = runType.GetField(
                        "isRunning",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (isRunningField?.GetValue(run) is bool fieldRunning && fieldRunning)
                    {
                        return true;
                    }

                    System.Reflection.PropertyInfo isRunningProp = runType.GetProperty(
                        "isRunning",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (isRunningProp?.GetValue(run) is bool propRunning && propRunning)
                    {
                        return true;
                    }
                }
            }

            break;
        }
#endif

        return false;
    }

    private void OnRunRequested(int requestId, bool requestedRunning)
    {
        GameEventBus.PublishRunSessionRequest(new RunSessionRequest(requestId, requestedRunning));
    }

    private void OnRunSessionCompleted(RunSessionResult result)
    {
        controlBar?.State.CompleteRunRequest(result.RequestId, result.Succeeded, result.ErrorMessage);
    }

    private void OnSessionRunningChanged(bool isRunning)
    {
        if (controlBar != null && !controlBar.State.IsPending && controlBar.State.IsRunning != isRunning)
        {
            controlBar.State.ReportRunning(isRunning);
        }
    }

    private void OnUiInstrumentChanged(ScreenInstrument instrument)
    {
        if (isSyncingInstrument)
        {
            return;
        }

        isSyncingInstrument = true;
        try
        {
            ApplyInstrumentVisual(instrument);
            GameEventBus.PublishInstrumentSelected((InstrumentType)instrument);
        }
        finally
        {
            isSyncingInstrument = false;
        }
    }

    private void OnBusInstrumentSelected(InstrumentType instrument)
    {
        if (isSyncingInstrument)
        {
            return;
        }

        isSyncingInstrument = true;
        try
        {
            ScreenInstrument uiInstrument = (ScreenInstrument)instrument;
            if (controlBar != null && controlBar.State.Instrument != uiInstrument)
            {
                controlBar.State.SelectInstrument(uiInstrument);
            }

            ApplyInstrumentVisual(uiInstrument);
        }
        finally
        {
            isSyncingInstrument = false;
        }
    }

    private void OnUiModeChanged(ScreenMode mode)
    {
        if (adminPanel != null)
        {
            adminPanel.SetVisible(mode == ScreenMode.Administrator);
        }

        if (mode == ScreenMode.Administrator && calibrationManager != null
            && calibrationManager.CurrentStep == CalibrationStep.NotStarted)
        {
            // Keep calibration ready when switching to Administrator mode without interrupting active play.
            calibrationManager.enabled = true;
        }
    }

    private void ApplyInstrumentVisual(ScreenInstrument instrument)
    {
        if (jangguObject != null)
        {
            jangguObject.SetActive(instrument == ScreenInstrument.Janggu);
        }

        if (bukObject != null)
        {
            bukObject.SetActive(instrument == ScreenInstrument.Buk);
        }

        if (adminPanel != null)
        {
            adminPanel.SetActiveInstrument(instrument);
        }
    }
}
