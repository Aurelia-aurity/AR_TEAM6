using UnityEngine;

/// <summary>Owns the strike surfaces and hit detection for a live drum play context.</summary>
[DisallowMultipleComponent]
public sealed class LiveDrumPerformance : MonoBehaviour
{
    /// <summary>Lowest mallet tip speed, in metres per second, that sounds a strike.</summary>
    [SerializeField, Min(0.1f)] private float minStrikeSpeed = 1.0f;

    private DrumStrikeSurfaces surfaces;
    private InstrumentHitRuntime hits;

    private void OnEnable()
    {
        GameEventBus.OnPerformanceContextProposed += PrepareContext;
        GameEventBus.OnContextVersionChanged += RetireContext;
    }

    private void OnDisable()
    {
        GameEventBus.OnPerformanceContextProposed -= PrepareContext;
        GameEventBus.OnContextVersionChanged -= RetireContext;
        ReleaseSurfaces();
    }

    private void PrepareContext(PlayContextSnapshot context)
    {
        if (context.Version != GameEventBus.ContextVersion || GameEventBus.IsContextActive)
            return;

        ReleaseSurfaces();
        string regionPrefix = context.Instrument switch
        {
            InstrumentType.Janggu => "janggu",
            InstrumentType.Buk => "buk",
            _ => null
        };
        bool ready = regionPrefix != null && DrumStrikeSurfaces.TryCreateWithOuterRegions(context.Model,
            new DrumHeadDefinition("Head_A_Inner", $"{regionPrefix}_head_a_inner"),
            new DrumHeadDefinition("Head_B_Inner", $"{regionPrefix}_head_b_inner"),
            new DrumHeadDefinition("Head_A_Outer", $"{regionPrefix}_head_a_outer"),
            new DrumHeadDefinition("Head_B_Outer", $"{regionPrefix}_head_b_outer"), out surfaces);
        if (ready)
        {
            hits = new InstrumentHitRuntime(surfaces.Pads);
            hits.Detection.TrackingRecoveryWindowMs = double.PositiveInfinity;
            hits.Detection.MaxRecoveryDistance = float.PositiveInfinity;
            hits.Detection.UseSwingSpeedMagnitude = true;
            hits.Detection.MinVelocityToTrigger = minStrikeSpeed;
            hits.Detection.RearmDistance = .005f;
            hits.Detection.MinHitIntervalMs = 0.0;
            hits.Detection.PeakVelocityWindowMs = 45.0;
            hits.Subscribe();
        }

        GameEventBus.ReportPerformanceContext(context.Version, ready);
    }

    private void RetireContext(long _) => ReleaseSurfaces();

    private void ReleaseSurfaces()
    {
        hits?.Dispose();
        hits = null;
        surfaces?.Dispose();
        surfaces = null;
    }
}
