using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Supported 2D strike boundary shapes in a surface transform's local XY plane.
/// </summary>
public enum PadShape
{
    Rectangle = 0,
    Circle = 1,
    Annulus = 2
}

/// <summary>
/// A strike surface. Bounds are in the required surface transform's local XY plane.
/// </summary>
public sealed class InstrumentPad
{
    public string PadId;
    public Rect HitBox2D;
    public Transform HitSurface;
    public PadShape Shape;
    public Vector2 Center;
    public float InnerRadius;
    public float OuterRadius;
}

/// <summary>Scene-owned 3D hit settings, initialized from HitDetectionCore defaults.</summary>
[Serializable]
public sealed class HitDetectionSettings : ISerializationCallbackReceiver
{
    [SerializeField, Min(0f)] private float rearmDistance;
    [SerializeField, Min(0f)] private float minVelocityToTrigger;
    // 이전 씬의 선형 강도 설정을 중·강 속도 경계로 변환하기 위해 보관한다.
    [SerializeField, HideInInspector] private float maxVelocityToMap;
    [SerializeField, HideInInspector] private int soundSpeedSettingsVersion;
    [SerializeField, Min(0f)] private float mediumSoundSpeed;
    [SerializeField, Min(0f)] private float strongSoundSpeed;
    [SerializeField, Min(0f)] private double maxTrackingGapMs;
    [SerializeField, Min(0f)] private double minHitIntervalMs;
    [SerializeField, Min(0f)] private double peakVelocityWindowMs;
    [SerializeField, Tooltip("Disable for unlimited recovery time.")] private bool limitTrackingRecoveryWindow;
    [SerializeField, Min(0f)] private double trackingRecoveryWindowMs = 200;
    [SerializeField, Tooltip("Disable for unlimited recovery distance.")] private bool limitRecoveryDistance;
    [SerializeField, Min(0f)] private float maxRecoveryDistance = .5f;
    [SerializeField, Tooltip("Disable for unlimited recovery speed.")] private bool limitRecoverySpeed = true;
    [SerializeField, Min(0f)] private float maxRecoverySpeed;
    [SerializeField] private bool useSwingSpeedMagnitude;

    public HitDetectionSettings()
    {
        var defaults = new HitDetectionCore();
        rearmDistance = defaults.RearmDistance;
        minVelocityToTrigger = defaults.MinVelocityToTrigger;
        maxVelocityToMap = defaults.MaxVelocityToMap;
        mediumSoundSpeed = defaults.MediumSoundSpeed;
        strongSoundSpeed = defaults.StrongSoundSpeed;
        maxTrackingGapMs = defaults.MaxTrackingGapMs;
        minHitIntervalMs = defaults.MinHitIntervalMs;
        peakVelocityWindowMs = defaults.PeakVelocityWindowMs;
        maxRecoverySpeed = defaults.MaxRecoverySpeed;
        useSwingSpeedMagnitude = defaults.UseSwingSpeedMagnitude;
    }

    public void ApplyTo(HitDetectionCore core)
    {
        if (core == null) throw new ArgumentNullException(nameof(core));
        core.RearmDistance = rearmDistance;
        core.MinVelocityToTrigger = minVelocityToTrigger;
        core.MediumSoundSpeed = mediumSoundSpeed;
        core.StrongSoundSpeed = strongSoundSpeed;
        core.MaxTrackingGapMs = maxTrackingGapMs;
        core.MinHitIntervalMs = minHitIntervalMs;
        core.PeakVelocityWindowMs = peakVelocityWindowMs;
        core.TrackingRecoveryWindowMs = limitTrackingRecoveryWindow ? trackingRecoveryWindowMs : double.PositiveInfinity;
        core.MaxRecoveryDistance = limitRecoveryDistance ? maxRecoveryDistance : float.PositiveInfinity;
        if (limitRecoverySpeed)
            core.MaxRecoverySpeed = maxRecoverySpeed;
        else
            core.MaxRecoverySpeed = float.PositiveInfinity;
        core.UseSwingSpeedMagnitude = useSwingSpeedMagnitude;
    }

    public void OnBeforeSerialize() => soundSpeedSettingsVersion = 1;

    public void OnAfterDeserialize()
    {
        if (soundSpeedSettingsVersion != 0) return;
        float range = Mathf.Max(0f, maxVelocityToMap - minVelocityToTrigger);
        mediumSoundSpeed = minVelocityToTrigger + range * InstrumentSoundBinding.MediumForceThreshold;
        strongSoundSpeed = minVelocityToTrigger + range * InstrumentSoundBinding.StrongForceThreshold;
        soundSpeedSettingsVersion = 1;
    }
}

/// <summary>
/// Module C hit detection. It consumes MalletState and publishes HitEvent.
/// </summary>
public sealed class HitDetectionCore : IDisposable
{
    private const float MinSurfaceScale = 1e-6f;

    /// <summary>Distance in world units the tip must retreat in front of the surface to strike again.</summary>
    public float RearmDistance { get; set; } = 0.005f;
    /// <summary>Margin, in the struck surface local units, beyond its head outline; lifting past it also rearms.</summary>
    public float LiftExitMargin { get; set; } = 0.01f;
    public float MinVelocityToTrigger { get; set; } = 1.5f;
    public float MediumSoundSpeed { get; set; } = 3.93f;
    public float StrongSoundSpeed { get; set; } = 5.55f;

    // Main의 기존 3D fallback 설정을 이전과 같은 소리 경계로 연결한다.
    private float legacyMaxVelocityToMap = 15f;
    public float MaxVelocityToMap
    {
        get => legacyMaxVelocityToMap;
        set
        {
            legacyMaxVelocityToMap = value;
            float range = Mathf.Max(0f, value - MinVelocityToTrigger);
            MediumSoundSpeed = MinVelocityToTrigger + range * InstrumentSoundBinding.MediumForceThreshold;
            StrongSoundSpeed = MinVelocityToTrigger + range * InstrumentSoundBinding.StrongForceThreshold;
        }
    }
    public double MaxTrackingGapMs { get; set; } = 100.0;
    /// <summary>Minimum cooldown in milliseconds between consecutive hits from the same mallet (0 disables).</summary>
    public double MinHitIntervalMs { get; set; } = 0.0;
    /// <summary>Lookback window in milliseconds to retain peak inward swing velocity across jittery crossing frames (0 disables).</summary>
    public double PeakVelocityWindowMs { get; set; } = 45.0;

    /// <summary>Recovery window from the last valid sample; positive infinity disables the time limit.</summary>
    public double TrackingRecoveryWindowMs { get; set; } = double.PositiveInfinity;
    public float MaxRecoveryDistance { get; set; } = float.PositiveInfinity;
    public float MaxRecoverySpeed { get; set; } = 10.0f;
    public bool UseSwingSpeedMagnitude { get; set; } = true;

    private readonly List<InstrumentPad> activePads = new List<InstrumentPad>();
    private readonly MalletHitState leftMallet = new MalletHitState();
    private readonly MalletHitState rightMallet = new MalletHitState();
    private bool isSubscribed;
    private long historyVersion;

    /// <summary>
    /// Adds a strike surface to check for hits.
    /// </summary>
    /// <exception cref="ArgumentNullException">The pad is null.</exception>
    /// <exception cref="ArgumentException">The pad has no live surface transform.</exception>
    public void RegisterPad(InstrumentPad pad)
    {
        if (pad == null)
        {
            throw new ArgumentNullException(nameof(pad));
        }

        if (!pad.HitSurface)
        {
            throw new ArgumentException("The pad requires a valid hit surface.", nameof(pad));
        }

        activePads.Add(pad);
    }

    /// <summary>
    /// Removes all registered pads and resets both mallets.
    /// </summary>
    public void ClearPads()
    {
        activePads.Clear();
        ResetTrackingState();
    }

    /// <summary>
    /// Clears tracking history and strike locks for both mallets while keeping registered pads.
    /// </summary>
    public void ResetTrackingState()
    {
        leftMallet.Unlock();
        rightMallet.Unlock();
        leftMallet.ResetTracking();
        rightMallet.ResetTracking();
    }

    /// <summary>
    /// Clears tracking history and strike lock for one valid mallet ID (0 or 1).
    /// </summary>
    public void ResetMallet(int malletId)
    {
        MalletHitState mallet = GetMalletState(malletId);
        if (mallet == null)
        {
            return;
        }

        mallet.Unlock();
        mallet.ResetTracking();
    }

    /// <summary>
    /// Subscribes to tracked mallet samples and tracking-lost notifications.
    /// </summary>
    public void Subscribe()
    {
        if (!isSubscribed)
        {
            GameEventBus.OnMalletsTracked += ProcessMalletStates;
            GameEventBus.OnTrackingLostAt += HandleTrackingLost;
            isSubscribed = true;
        }
    }

    /// <summary>
    /// Stops receiving tracked samples and clears sample history and strike locks.
    /// </summary>
    public void Unsubscribe()
    {
        if (isSubscribed)
        {
            GameEventBus.OnMalletsTracked -= ProcessMalletStates;
            GameEventBus.OnTrackingLostAt -= HandleTrackingLost;
            isSubscribed = false;
            ResetTrackingState();
        }
    }

    /// <summary>
    /// Unsubscribes from tracking and clears pads and mallet state.
    /// </summary>
    public void Dispose()
    {
        Unsubscribe();
        ClearPads();
    }

    /// <summary>
    /// Processes the tracking samples for both mallets independently.
    /// </summary>
    public void ProcessMalletStates(MalletState leftState, MalletState rightState)
    {
        ProcessMalletState(leftState);
        ProcessMalletState(rightState);
    }

    /// <summary>
    /// Updates one mallet and publishes a hit when consecutive samples cross a registered surface at sufficient speed.
    /// </summary>
    public void ProcessMalletState(MalletState state)
    {
        if (!GameEventBus.IsActiveContext(state.ContextVersion))
        {
            return;
        }

        MalletHitState mallet = GetMalletState(state.MalletId);
        if (mallet == null || !IsFinite(state.TimestampMs) || !IsFinite(state.Confidence))
        {
            return;
        }

        if (historyVersion != state.ContextVersion)
        {
            ResetTrackingState();
            historyVersion = state.ContextVersion;
        }

        if (!mallet.CanAcceptTimestamp(state.TimestampMs))
        {
            return;
        }

        if (state.Confidence <= 0.0f)
        {
            mallet.AcceptTimestamp(state.TimestampMs);
            InterruptTracking(mallet);
            return;
        }

        if (!IsFinite(state.Position) || !IsFinite(state.Velocity))
        {
            return;
        }

        // The lock only blocks the struck head, so the rest of this method still checks the opposite head.
        if (mallet.IsWaitingForLift && TryUnlockAfterLift(mallet, state.Position))
        {
            // The rearming sample only starts a new stroke, so its retreat speed must not count as a strike.
            mallet.TrackingInterrupted = false;
            mallet.AcceptTimestamp(state.TimestampMs);
            mallet.PreviousSample = state;
            mallet.ClearVelocityHistory();
            return;
        }

        MalletState? previous = mallet.PreviousSample;
        if (!previous.HasValue)
        {
            mallet.TrackingInterrupted = false;
            mallet.AcceptTimestamp(state.TimestampMs);
            mallet.PreviousSample = state;
            return;
        }

        double elapsedMs = state.TimestampMs - previous.Value.TimestampMs;
        bool recovering = mallet.TrackingInterrupted || elapsedMs > MaxTrackingGapMs;
        mallet.TrackingInterrupted = false;
        if (recovering && !CanRecover(previous.Value, state, elapsedMs))
        {
            mallet.AcceptTimestamp(state.TimestampMs);
            mallet.PreviousSample = state;
            mallet.ClearVelocityHistory();
            return;
        }

        if (recovering)
            mallet.ClearVelocityHistory();

        float dtSeconds = (float)(elapsedMs / 1000.0);
        if (dtSeconds <= 0f || !IsFinite(dtSeconds))
        {
            return;
        }

        Vector3 previousPosition = previous.Value.Position;
        Vector3 velocity = (state.Position - previousPosition) / dtSeconds;
        if (!IsFinite(velocity))
        {
            return;
        }

        mallet.AcceptTimestamp(state.TimestampMs);
        mallet.PreviousSample = state;
        mallet.RecordVelocity(velocity, state.TimestampMs);

        if (MinHitIntervalMs > 0.0
            && mallet.HasLastHitTimestamp
            && (state.TimestampMs - mallet.LastHitTimestampMs) < MinHitIntervalMs)
        {
            return;
        }

        for (int i = 0; i < activePads.Count; i++)
        {
            InstrumentPad pad = activePads[i];
            if (!pad.HitSurface
                || (mallet.IsWaitingForLift && IsSameHead(pad, mallet.LockedPad))
                || !TryGetContact(pad, mallet, previousPosition, state.Position, velocity, state.TimestampMs, out Vector3 contact, out float inwardSpeed))
            {
                continue;
            }

            float normalizedHitStrength = CalculateNormalizedHitStrength(inwardSpeed);
            mallet.LockUntilLift(pad, state.TimestampMs);
            mallet.ClearVelocityHistory();
            GameEventBus.OnValidHit?.Invoke(new HitEvent
            {
                ContextVersion = state.ContextVersion,
                InstrumentId = pad.PadId,
                HitPosition = contact,
                HitForce = normalizedHitStrength,
                MalletId = state.MalletId
            });
            return;
        }
    }

    private void HandleTrackingLost(int malletId, double timestampMs)
    {
        if (!IsFinite(timestampMs))
        {
            return;
        }

        MalletHitState mallet = GetMalletState(malletId);
        if (mallet == null || !mallet.IsTimestampAtOrAfterLatest(timestampMs))
        {
            return;
        }

        if (double.IsNaN(TrackingRecoveryWindowMs) || TrackingRecoveryWindowMs <= 0.0)
            mallet.Unlock();
        InterruptTracking(mallet);
        mallet.AcceptTimestamp(timestampMs);
    }

    private void InterruptTracking(MalletHitState mallet)
    {
        mallet.TrackingInterrupted = true;
        mallet.ClearVelocityHistory();
        if (double.IsNaN(TrackingRecoveryWindowMs) || TrackingRecoveryWindowMs <= 0.0)
            mallet.PreviousSample = null;
        // Recovery must not bypass a previous hit's lift requirement.
    }

    private bool CanRecover(MalletState previous, MalletState current, double elapsedMs)
    {
        if (double.IsNaN(TrackingRecoveryWindowMs) || elapsedMs <= 0.0
            || elapsedMs > TrackingRecoveryWindowMs
            || float.IsNaN(MaxRecoveryDistance) || MaxRecoveryDistance <= 0f
            || float.IsNaN(MaxRecoverySpeed) || MaxRecoverySpeed <= 0f)
            return false;

        float distance = Vector3.Distance(previous.Position, current.Position);
        return IsFinite(distance) && distance <= MaxRecoveryDistance
            && distance / (elapsedMs / 1000.0) <= MaxRecoverySpeed;
    }

    private MalletHitState GetMalletState(int malletId)
    {
        if (malletId == 0)
        {
            return leftMallet;
        }

        if (malletId == 1)
        {
            return rightMallet;
        }

        return null;
    }

    /// <summary>
    /// Releases the strike lock once the tip has retreated in front of the struck head or left its outline.
    /// Returns true when the lock was released by this sample.
    /// </summary>
    private bool TryUnlockAfterLift(MalletHitState mallet, Vector3 tipPosition)
    {
        Transform surface = mallet.LockedPad.HitSurface;
        if (!surface)
        {
            // 타격면이 제거되면 해당 면에 걸린 잠금을 해제한다.
            mallet.Unlock();
            return true;
        }

        // 타격면 기준 거리. 면 앞쪽이 양수다.
        float liftDistance = Vector3.Dot(tipPosition - surface.position, surface.forward);
        if (IsFinite(liftDistance) && liftDistance > RearmDistance)
        {
            mallet.Unlock();
            return true;
        }

        // 채를 위·아래·옆으로 들어 올려 친 가죽 범위를 벗어나도 다시 칠 수 있게 한다.
        if (HasLeftLockedHead(mallet.LockedPad, tipPosition))
        {
            mallet.Unlock();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Pads facing the same way as the struck pad belong to the same drum head (for example its centre and rim).
    /// </summary>
    private static bool IsSameHead(InstrumentPad pad, InstrumentPad lockedPad)
    {
        if (pad == lockedPad)
        {
            return true;
        }

        Transform lockedSurface = lockedPad.HitSurface;
        return pad.HitSurface && lockedSurface && Vector3.Dot(pad.HitSurface.forward, lockedSurface.forward) > 0f;
    }

    /// <summary>
    /// Checks whether the tip is outside every outline of the struck head, expanded by LiftExitMargin.
    /// </summary>
    private bool HasLeftLockedHead(InstrumentPad lockedPad, Vector3 tipPosition)
    {
        float margin = IsFinite(LiftExitMargin) ? Mathf.Max(0f, LiftExitMargin) : 0f;
        for (int i = 0; i < activePads.Count; i++)
        {
            InstrumentPad pad = activePads[i];
            if (!pad.HitSurface || !IsSameHead(pad, lockedPad) || !HasValidSurfaceScale(pad.HitSurface))
            {
                continue;
            }

            Vector3 local = pad.HitSurface.InverseTransformPoint(tipPosition);
            if (IsFinite(local) && IsWithinHeadOutline(pad, new Vector2(local.x, local.y), margin))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWithinHeadOutline(InstrumentPad pad, Vector2 point, float margin)
    {
        switch (pad.Shape)
        {
            case PadShape.Circle:
            case PadShape.Annulus:
                // The annulus hole is still part of the same head, so only its outer edge counts.
                return IsPointInCircle(point, pad.Center, pad.OuterRadius + margin);
            default:
                Rect bounds = pad.HitBox2D;
                if (!IsFinite(bounds.x) || !IsFinite(bounds.y) || !IsFinite(bounds.width) || !IsFinite(bounds.height)
                    || bounds.width <= 0f || bounds.height <= 0f)
                {
                    return false;
                }

                return Rect.MinMaxRect(bounds.xMin - margin, bounds.yMin - margin, bounds.xMax + margin, bounds.yMax + margin)
                    .Contains(point);
        }
    }

    /// <summary>
    /// Checks the inward speed and determines where the movement segment crosses the pad within its bounds.
    /// </summary>
    private bool TryGetContact(
        InstrumentPad pad,
        MalletHitState mallet,
        Vector3 previousWorld,
        Vector3 currentWorld,
        Vector3 velocity,
        double timestampMs,
        out Vector3 contact,
        out float inwardSpeed)
    {
        Transform surface = pad.HitSurface;
        contact = default;
        inwardSpeed = UseSwingSpeedMagnitude ? velocity.magnitude : CalculateInwardSpeed(velocity, surface);
        if (PeakVelocityWindowMs > 0.0 && IsFinite(inwardSpeed) && inwardSpeed > 0.0f)
        {
            float peakInward = mallet.GetPeakInwardSpeed(surface, timestampMs, PeakVelocityWindowMs, UseSwingSpeedMagnitude);
            if (IsFinite(peakInward) && peakInward > inwardSpeed)
            {
                inwardSpeed = peakInward;
            }
        }
        if (!HasValidSurfaceScale(surface) || !IsFinite(inwardSpeed) || inwardSpeed <= MinVelocityToTrigger)
        {
            return false;
        }

        Vector3 previous = surface.InverseTransformPoint(previousWorld);
        Vector3 current = surface.InverseTransformPoint(currentWorld);
        if (!IsFinite(previous) || !IsFinite(current))
        {
            return false;
        }

        // 채 끝점이 타격면 앞에서 출발해 면에 닿거나 통과했는지 확인한다.
        if (!TryGetCrossingFraction(previous.z, current.z, out float fraction))
        {
            return false;
        }

        // 타격면에 닿은 지점이 패드 범위 안인지 확인한다.
        if (!IsContactWithinPad(pad, previous, current, fraction))
        {
            return false;
        }

        contact = Vector3.Lerp(previousWorld, currentWorld, fraction);
        return IsFinite(contact);
    }

    private static bool HasValidSurfaceScale(Transform surface)
    {
        Vector3 scale = surface.lossyScale;
        return IsFinite(scale)
            && Mathf.Abs(scale.x) > MinSurfaceScale
            && Mathf.Abs(scale.y) > MinSurfaceScale
            && Mathf.Abs(scale.z) > MinSurfaceScale;
    }

    /// <summary>
    /// Returns the velocity component directed into the strike surface.
    /// </summary>
    private static float CalculateInwardSpeed(Vector3 velocity, Transform surface)
    {
        Vector3 inwardDirection = -surface.forward;
        return Vector3.Dot(velocity, inwardDirection);
    }

    /// <summary>
    /// Finds where a movement segment reaches the plane from the front.
    /// </summary>
    private static bool TryGetCrossingFraction(float previousZ, float currentZ, out float fraction)
    {
        fraction = default;
        bool crossesPlaneFromFront = previousZ > 0f && currentZ <= 0f;
        if (!crossesPlaneFromFront)
        {
            return false;
        }

        float denom = previousZ - currentZ;
        if (denom <= 0f || !IsFinite(denom))
        {
            return false;
        }

        // 두 샘플 사이에서 타격면에 닿는 비율
        fraction = Mathf.Clamp01(previousZ / denom);
        return IsFinite(fraction);
    }

    /// <summary>
    /// Checks whether the intersection lies inside the pad's XY bounds.
    /// </summary>
    private static bool IsContactWithinPad(InstrumentPad pad, Vector3 previous, Vector3 current, float fraction)
    {
        Vector3 contact = Vector3.Lerp(previous, current, fraction);
        if (!IsFinite(contact))
        {
            return false;
        }

        Vector2 point = new Vector2(contact.x, contact.y);
        switch (pad.Shape)
        {
            case PadShape.Circle:
                return IsPointInCircle(point, pad.Center, pad.OuterRadius);
            case PadShape.Annulus:
                return IsPointInAnnulus(point, pad.Center, pad.InnerRadius, pad.OuterRadius);
            default:
                return IsPointInRect(point, pad.HitBox2D);
        }
    }

    private static bool IsPointInRect(Vector2 point, Rect bounds)
    {
        if (!IsFinite(bounds.x) || !IsFinite(bounds.y) || !IsFinite(bounds.width) || !IsFinite(bounds.height))
        {
            return false;
        }

        if (bounds.width <= 0f || bounds.height <= 0f)
        {
            return false;
        }

        return bounds.Contains(point);
    }

    private static bool IsPointInCircle(Vector2 point, Vector2 center, float outerRadius)
    {
        if (!IsFinite(center) || !IsFinite(outerRadius) || outerRadius <= 0f)
        {
            return false;
        }

        double dx = (double)point.x - center.x;
        double dy = (double)point.y - center.y;
        double distSq = dx * dx + dy * dy;
        double outerSq = (double)outerRadius * outerRadius;
        return distSq <= outerSq;
    }

    private static bool IsPointInAnnulus(Vector2 point, Vector2 center, float innerRadius, float outerRadius)
    {
        if (!IsFinite(center) || !IsFinite(innerRadius) || !IsFinite(outerRadius)
            || innerRadius < 0f || outerRadius <= innerRadius)
        {
            return false;
        }

        double dx = (double)point.x - center.x;
        double dy = (double)point.y - center.y;
        double distSq = dx * dx + dy * dy;
        double outerSq = (double)outerRadius * outerRadius;
        if (distSq > outerSq)
        {
            return false;
        }

        // Strict > on innerRadius prevents overlap with a Circle pad sharing OuterRadius == innerRadius.
        double innerSq = (double)innerRadius * innerRadius;
        return innerRadius <= 0f || distSq > innerSq;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private static bool IsFinite(Vector2 value) => IsFinite(value.x) && IsFinite(value.y);
    private static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

    /// <summary>
    /// Maps the inward strike speed to a hit strength between 0 and 1.
    /// </summary>
    private float CalculateNormalizedHitStrength(float speed)
    {
        float mediumSpeed = Mathf.Max(0f, MediumSoundSpeed);
        float strongSpeed = Mathf.Max(mediumSpeed, StrongSoundSpeed);
        float mediumForce = InstrumentSoundBinding.MediumForceThreshold;
        float strongForce = InstrumentSoundBinding.StrongForceThreshold;
        float speedRange = strongSpeed - mediumSpeed;
        if (speed >= strongSpeed)
        {
            if (speedRange <= Mathf.Epsilon) return 1f;
            return Mathf.Clamp01(strongForce + (speed - strongSpeed) * (strongForce - mediumForce) / speedRange);
        }
        if (speed >= mediumSpeed)
            return Mathf.Min(strongForce - 0.000001f,
                Mathf.Lerp(mediumForce, strongForce, (speed - mediumSpeed) / speedRange));
        return Mathf.Min(mediumForce - 0.000001f,
            mediumForce * Mathf.Clamp01(speed / mediumSpeed));
    }

    /// <summary>
    /// Stores the tracking history and strike lock for one mallet.
    /// </summary>
    private sealed class MalletHitState
    {
        private const int VelocityHistoryCapacity = 4;

        public MalletState? PreviousSample { get; set; }
        public bool TrackingInterrupted { get; set; }
        private double? latestTimestampMs;
        public InstrumentPad LockedPad { get; private set; }
        public bool IsWaitingForLift => LockedPad != null;
        public bool HasLastHitTimestamp { get; private set; }
        public double LastHitTimestampMs { get; private set; }

        private readonly Vector3[] velocityRing = new Vector3[VelocityHistoryCapacity];
        private readonly double[] velocityTimeRing = new double[VelocityHistoryCapacity];
        private int velocityRingCount;
        private int velocityRingHead;

        /// <summary>
        /// Checks whether a finite timestamp is strictly newer than the last accepted timestamp.
        /// </summary>
        public bool CanAcceptTimestamp(double timestampMs)
        {
            if (!IsFinite(timestampMs))
            {
                return false;
            }

            return !latestTimestampMs.HasValue || timestampMs > latestTimestampMs.Value;
        }

        /// <summary>
        /// Checks whether a tracking-lost timestamp is at or newer than the last accepted timestamp.
        /// </summary>
        public bool IsTimestampAtOrAfterLatest(double timestampMs)
        {
            if (!IsFinite(timestampMs))
            {
                return false;
            }

            return !latestTimestampMs.HasValue || timestampMs >= latestTimestampMs.Value;
        }

        /// <summary>
        /// Records a timestamp that has already been validated.
        /// </summary>
        public void AcceptTimestamp(double timestampMs)
        {
            latestTimestampMs = timestampMs;
        }

        public void RecordVelocity(Vector3 velocity, double timestampMs)
        {
            velocityRing[velocityRingHead] = velocity;
            velocityTimeRing[velocityRingHead] = timestampMs;
            velocityRingHead = (velocityRingHead + 1) % VelocityHistoryCapacity;
            if (velocityRingCount < VelocityHistoryCapacity)
            {
                velocityRingCount++;
            }
        }

        public float GetPeakInwardSpeed(Transform surface, double nowMs, double windowMs, bool useMagnitude)
        {
            float best = float.NegativeInfinity;
            double minTime = nowMs - windowMs;
            for (int i = 0; i < velocityRingCount; i++)
            {
                double ts = velocityTimeRing[i];
                if (ts < minTime || ts > nowMs)
                {
                    continue;
                }

                float speed = useMagnitude ? velocityRing[i].magnitude : CalculateInwardSpeed(velocityRing[i], surface);
                if (IsFinite(speed) && speed > best)
                {
                    best = speed;
                }
            }

            return best;
        }

        public void ClearVelocityHistory()
        {
            velocityRingCount = 0;
            velocityRingHead = 0;
        }

        /// <summary>
        /// Clears the stored sample and timestamp used for tracking.
        /// </summary>
        public void ResetTracking()
        {
            PreviousSample = null;
            TrackingInterrupted = false;
            latestTimestampMs = null;
            HasLastHitTimestamp = false;
            LastHitTimestampMs = 0.0;
            ClearVelocityHistory();
        }

        /// <summary>
        /// Locks the mallet against further hits until it retreats from the struck pad.
        /// </summary>
        public void LockUntilLift(InstrumentPad pad, double hitTimestampMs)
        {
            LockedPad = pad;
            HasLastHitTimestamp = true;
            LastHitTimestampMs = hitTimestampMs;
        }

        /// <summary>
        /// Releases the strike lock so the mallet can hit again.
        /// </summary>
        public void Unlock()
        {
            LockedPad = null;
        }
    }
}
