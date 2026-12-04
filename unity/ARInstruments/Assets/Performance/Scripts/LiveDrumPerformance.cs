using UnityEngine;

/// <summary>Owns the strike surfaces and hit detection for a live drum play context.</summary>
[DisallowMultipleComponent]
public sealed class LiveDrumPerformance : MonoBehaviour
{
    [SerializeField] private HitDetectionSettings hitSettings = new HitDetectionSettings();

    private void OnValidate()
    {
        if (hits != null) hitSettings.ApplyTo(hits.Detection);
    }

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
            hitSettings.ApplyTo(hits.Detection);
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
