using System;
using UnityEngine;

/// <summary>
/// Runtime strike-surface builder and HitDetectionCore host for Main.unity.
/// Rebuilds pads and resets strike locks whenever the selected instrument changes.
/// </summary>
[DisallowMultipleComponent]
public sealed class InstrumentHitDetector : MonoBehaviour
{
    private static readonly (string meshName, string padId)[] JangguPads =
    {
        ("Head_A_Inner", "janggu_head_a_inner"),
        ("Head_A_Outer", "janggu_head_a_outer"),
        ("Head_B_Inner", "janggu_head_b_inner"),
        ("Head_B_Outer", "janggu_head_b_outer")
    };

    private static readonly (string meshName, string padId)[] BukPads =
    {
        ("Head_A_Inner", "buk_head_a_inner"),
        ("Head_A_Outer", "buk_head_a_outer"),
        ("Head_B_Inner", "buk_head_b_inner"),
        ("Head_B_Outer", "buk_head_b_outer")
    };

    [SerializeField] private Transform jangguRoot;
    [SerializeField] private Transform bukRoot;
    [SerializeField] private Camera projectionCamera;
    [SerializeField] private bool use2DImpulseTrigger = true;

    [Header("2D Impulse Trigger")]
    [SerializeField, Min(0.05f)] private float minApproachSpeed = 0.75f;
    [SerializeField, Min(0.5f)] private float maxApproachSpeed = 4.5f;
    [SerializeField, Range(0.05f, 0.95f)] private float decelRatio = 0.48f;
    [SerializeField, Min(0.0f)] private float impulseMinHitIntervalMs = 65.0f;
    [SerializeField, Min(0.0f)] private float zonePadding = 0.02f;
    [SerializeField] private bool debugHitLogs = false;

    [Header("3D Surface Crossing (Fallback)")]
    [SerializeField, Min(0.02f)] private float rearmDistance = 0.06f;
    [SerializeField, Min(0.1f)] private float minVelocityToTrigger = 1.2f;
    [SerializeField, Min(0.5f)] private float maxVelocityToMap = 12.0f;
    [SerializeField, Min(16.0f)] private float maxTrackingGapMs = 150.0f;
    [SerializeField, Min(0.0f)] private float minHitIntervalMs = 0.0f;
    [SerializeField, Min(0.0f)] private float peakVelocityWindowMs = 45.0f;

    [SerializeField] private bool limitTrackingRecoveryWindow;
    [SerializeField, Min(0f)] private double trackingRecoveryWindowMs = 200;
    [SerializeField] private bool limitRecoveryDistance;
    [SerializeField, Min(0f)] private float maxRecoveryDistance = .5f;
    [SerializeField, Min(0f)] private float maxRecoverySpeed = 10f;
    [SerializeField] private bool useSwingSpeedMagnitude = false;

    private HitDetectionCore core;
    private ScreenSpaceHitDetector screenSpaceDetector;
    private DrumStrikeSurfaces surfaces;

    public int ActivePadCount { get; private set; }
    public bool IsUsing2DImpulseTrigger => screenSpaceDetector != null;

    private void OnEnable()
    {
        if (use2DImpulseTrigger && projectionCamera == null)
        {
            GameObject camObj = GameObject.Find("InstrumentProjectionCamera");
            if (camObj != null)
            {
                projectionCamera = camObj.GetComponent<Camera>();
            }
        }

        if (use2DImpulseTrigger && projectionCamera != null)
        {
            screenSpaceDetector = new ScreenSpaceHitDetector
            {
                ProjectionCamera = projectionCamera,
                MinApproachSpeed = minApproachSpeed,
                MaxApproachSpeed = maxApproachSpeed,
                DecelRatio = decelRatio,
                MinHitIntervalMs = impulseMinHitIntervalMs,
                ZonePadding = zonePadding,
                MaxTrackingGapMs = maxTrackingGapMs,
                DebugHitLogs = debugHitLogs
            };
            if (debugHitLogs)
            {
                Debug.Log($"[InstrumentHitDetector] Active Mode: 2D Impulse Trigger (camera='{projectionCamera.name}', minApproach={minApproachSpeed:F2}, cooldown={impulseMinHitIntervalMs:F0}ms).", this);
            }
        }
        else
        {
            core = new HitDetectionCore
            {
                TrackingRecoveryWindowMs = limitTrackingRecoveryWindow ? trackingRecoveryWindowMs : double.PositiveInfinity,
                MaxRecoveryDistance = limitRecoveryDistance ? maxRecoveryDistance : float.PositiveInfinity,
                MaxRecoverySpeed = maxRecoverySpeed,
                UseSwingSpeedMagnitude = useSwingSpeedMagnitude,
                RearmDistance = rearmDistance,
                MinVelocityToTrigger = minVelocityToTrigger,
                MaxVelocityToMap = maxVelocityToMap,
                MaxTrackingGapMs = maxTrackingGapMs,
                MinHitIntervalMs = minHitIntervalMs,
                PeakVelocityWindowMs = peakVelocityWindowMs
            };
            if (debugHitLogs)
            {
                Debug.Log($"[InstrumentHitDetector] Active Mode: 3D Surface Crossing Fallback (use2D={use2DImpulseTrigger}, cameraFound={projectionCamera != null}, rearm={rearmDistance:F2}m).", this);
            }
        }

        RebuildPads(GameEventBus.SelectedInstrument);
        screenSpaceDetector?.Subscribe();
        core?.Subscribe();
        GameEventBus.OnInstrumentSelected += RebuildPads;
    }

    private void OnDisable()
    {
        GameEventBus.OnInstrumentSelected -= RebuildPads;
        screenSpaceDetector?.Dispose();
        screenSpaceDetector = null;
        core?.Dispose();
        core = null;
        surfaces?.Dispose();
        surfaces = null;
        ActivePadCount = 0;
    }

    public void RebuildPads(InstrumentType instrument)
    {
        if (core == null && screenSpaceDetector == null)
        {
            return;
        }

        screenSpaceDetector?.ClearZones();
        core?.ClearPads();
        surfaces?.Dispose();
        surfaces = null;
        ActivePadCount = 0;

        Transform root;
        (string meshName, string padId)[] specs;
        switch (instrument)
        {
            case InstrumentType.Janggu:
                root = jangguRoot;
                specs = JangguPads;
                break;
            case InstrumentType.Buk:
                root = bukRoot;
                specs = BukPads;
                break;
            default:
                return;
        }

        if (root == null)
        {
            return;
        }

        if (core != null)
        {
            string prefix = instrument == InstrumentType.Janggu ? "janggu" : "buk";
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
            return;
        }

        // Preserve Main's default 2D impulse path; the shared surfaces serve its 3D fallback.
        MeshFilter[] meshes = root.GetComponentsInChildren<MeshFilter>(true);
        foreach (var spec in specs)
        {
            MeshFilter head = Array.Find(meshes, mesh => mesh != null && mesh.name == spec.meshName);
            if (head == null || head.sharedMesh == null)
            {
                Debug.LogWarning($"InstrumentHitDetector could not find mesh '{spec.meshName}' under '{root.name}'.", this);
                continue;
            }
            screenSpaceDetector.RegisterZone(new ScreenSpaceZone
            {
                PadId = spec.padId,
                MeshFilter = head,
                IsInner = spec.meshName.EndsWith("Inner", StringComparison.Ordinal)
            });
            ActivePadCount++;
        }
    }
}
