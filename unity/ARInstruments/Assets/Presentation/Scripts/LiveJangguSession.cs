using UnityEngine;

// Coordinates the UI and the versioned play context for the live placement screen.
public sealed class LiveJangguSession : MonoBehaviour
{
    private LiveMarkerAxes placement;
    private ScreenControlState controls;
    private long version;
    private bool trackingReady;
    private bool performanceReady;
    private long idleVersion;

    internal void Bind(LiveMarkerAxes axes, ScreenControlState state)
    {
        if (controls != null) return;
        placement = axes;
        controls = state;
        if (isActiveAndEnabled) Subscribe();
    }

    private void OnEnable()
    {
        if (controls != null) Subscribe();
    }

    private void Subscribe()
    {
        controls.RunRequested += RunRequested;
        controls.InstrumentChanged += InstrumentChanged;
        placement.PlacementLost += Stop;
        GameEventBus.OnTrackingContextReady += TrackingApplied;
        GameEventBus.OnPerformanceContextReady += PerformanceApplied;
        placement.SelectInstrument(controls.Instrument);
    }

    private void OnDisable()
    {
        if (controls == null) return;
        Stop();
        if (idleVersion > 0 && idleVersion == GameEventBus.ContextVersion)
            GameEventBus.ActivateContext(idleVersion);
        controls.RunRequested -= RunRequested;
        controls.InstrumentChanged -= InstrumentChanged;
        placement.PlacementLost -= Stop;
        GameEventBus.OnTrackingContextReady -= TrackingApplied;
        GameEventBus.OnPerformanceContextReady -= PerformanceApplied;
    }

    private void InstrumentChanged(ScreenInstrument instrument)
    {
        Stop();
        placement.SelectInstrument(instrument);
    }

    private void TrackingApplied(long appliedVersion, bool ready)
    {
        if (appliedVersion == version) trackingReady = ready;
    }

    private void PerformanceApplied(long appliedVersion, bool ready)
    {
        if (appliedVersion == version) performanceReady = ready;
    }

    private void RunRequested(int id, bool run)
    {
        if (!run)
        {
            if (version == 0)
                controls.CompleteRunRequest(id, true);
            else
                Stop();
            return;
        }
        ScreenInstrument selection = controls.Instrument;
        if (!placement.PlacementConfirmed || (selection != ScreenInstrument.Janggu && selection != ScreenInstrument.Buk))
        {
            controls.CompleteRunRequest(id, false, "장구 또는 북을 선택하고 배치를 확정해 주세요.");
            return;
        }

        var context = placement.Snapshot(GameEventBus.ContextVersion + 1);
        if (context == null)
        {
            placement.Invalidate();
            controls.CompleteRunRequest(id, false, "확정한 악기 모델을 찾을 수 없습니다. 배치를 다시 확정해 주세요.");
            return;
        }

        version = context.Version;
        trackingReady = false;
        performanceReady = false;
        GameEventBus.BeginContext(version);
        GameEventBus.ProposePlayContext(context);
        if (version != context.Version) return;
        if (trackingReady)
        {
            GameEventBus.ProposePerformanceContext(context);
            if (version != context.Version) return;
        }

        if (!trackingReady || !performanceReady)
        {
            string error = trackingReady ? "선택한 악기의 양쪽 가죽 타격면을 찾을 수 없습니다."
                : "채 추적 카메라의 연결과 보정 상태를 확인해 주세요.";
            ReleasePlayContext();
            controls.CompleteRunRequest(id, false, error);
            return;
        }
        GameEventBus.ActivateContext(version);
        GameEventBus.PublishSessionRunningChanged(true);
        controls.CompleteRunRequest(id, true);
    }

    private void Stop()
    {
        if (version == 0) return;
        ReleasePlayContext();
        GameEventBus.PublishSessionRunningChanged(false);
        controls.ReportRunning(false);
    }

    private void ReleasePlayContext()
    {
        version = 0;
        trackingReady = false;
        performanceReady = false;
        idleVersion = GameEventBus.ContextVersion + 1;
        GameEventBus.BeginContext(idleVersion);
    }
}
