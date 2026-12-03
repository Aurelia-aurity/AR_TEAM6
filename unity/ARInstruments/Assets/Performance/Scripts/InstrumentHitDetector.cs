using UnityEngine;

/// <summary>Hosts Main.unity hit detection using the shared drum leather regions.</summary>
[DisallowMultipleComponent]
public sealed class InstrumentHitDetector : MonoBehaviour
{
    [SerializeField] private Transform jangguRoot;
    [SerializeField] private Transform bukRoot;
    [SerializeField, Min(0.05f)] private float rearmDistance = 0.2f;
    [SerializeField, Min(0.1f)] private float minVelocityToTrigger = 1.2f;
    [SerializeField, Min(0.5f)] private float maxVelocityToMap = 12.0f;
    [SerializeField, Min(16.0f)] private float maxTrackingGapMs = 150.0f;
    [SerializeField, Min(0.0f)] private float minHitIntervalMs = 0.0f;
    [SerializeField, Min(0.0f)] private float peakVelocityWindowMs = 45.0f;

    private HitDetectionCore core;
    private DrumStrikeSurfaces surfaces;
    public int ActivePadCount { get; private set; }

    private void OnEnable()
    {
        core = new HitDetectionCore
        {
            TrackingRecoveryWindowMs = double.PositiveInfinity,
            MaxRecoveryDistance = float.PositiveInfinity,
            RearmDistance = rearmDistance,
            MinVelocityToTrigger = minVelocityToTrigger,
            MaxVelocityToMap = maxVelocityToMap,
            MaxTrackingGapMs = maxTrackingGapMs,
            MinHitIntervalMs = minHitIntervalMs,
            PeakVelocityWindowMs = peakVelocityWindowMs
        };
        RebuildPads(GameEventBus.SelectedInstrument);
        core.Subscribe();
        GameEventBus.OnInstrumentSelected += RebuildPads;
    }

    private void OnDisable()
    {
        GameEventBus.OnInstrumentSelected -= RebuildPads;
        core?.Dispose();
        core = null;
        surfaces?.Dispose();
        surfaces = null;
        ActivePadCount = 0;
    }

    public void RebuildPads(InstrumentType instrument)
    {
        if (core == null) return;
        core.ClearPads();
        surfaces?.Dispose();
        surfaces = null;
        ActivePadCount = 0;

        Transform root;
        string prefix;
        switch (instrument)
        {
            case InstrumentType.Janggu:
                root = jangguRoot;
                prefix = "janggu";
                break;
            case InstrumentType.Buk:
                root = bukRoot;
                prefix = "buk";
                break;
            default:
                return;
        }
        if (!root) return;
        if (!DrumStrikeSurfaces.TryCreateWithOuterRegions(root,
            new DrumHeadDefinition("Head_A_Inner", $"{prefix}_head_a_inner"),
            new DrumHeadDefinition("Head_B_Inner", $"{prefix}_head_b_inner"),
            new DrumHeadDefinition("Head_A_Outer", $"{prefix}_head_a_outer"),
            new DrumHeadDefinition("Head_B_Outer", $"{prefix}_head_b_outer"), out surfaces))
        {
            Debug.LogWarning($"InstrumentHitDetector requires all four leather meshes under '{root.name}'.", this);
            return;
        }
        foreach (InstrumentPad pad in surfaces.Pads) core.RegisterPad(pad);
        ActivePadCount = surfaces.Pads.Count;
    }
}
