using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A 2D screen-space strike zone derived from projecting a drum head mesh through the display projection camera.
/// </summary>
public sealed class ScreenSpaceZone
{
    public string PadId;
    public MeshFilter MeshFilter;
    public bool IsInner;
    public bool UseFixedViewportRect;
    public Rect FixedViewportRect;
}

/// <summary>
/// Zero-GC 2D screen-space impulse (deceleration / direction-reversal) hit detector.
/// Uses the same WorldToViewportPoint projection as MalletCursorPresenter so hits match visual cursor position.
/// </summary>
public sealed class ScreenSpaceHitDetector : IDisposable
{
    private const int MaxCooldownZones = 16;
    private const int PeakRingCapacity = 8;
    private const float MinVelocityEpsilon = 1e-4f;

    public Camera ProjectionCamera { get; set; }
    public float MinApproachSpeed { get; set; } = 0.75f;
    public float MaxApproachSpeed { get; set; } = 4.5f;
    public float DecelRatio { get; set; } = 0.48f;
    public float ReversalDotThreshold { get; set; } = 0.25f;
    public double PeakWindowMs { get; set; } = 80.0;
    public double MinHitIntervalMs { get; set; } = 65.0;
    public float ZonePadding { get; set; } = 0.02f;
    public double MaxTrackingGapMs { get; set; } = 150.0;
    public float VelocitySmoothing { get; set; } = 0.65f;
    public bool DebugHitLogs { get; set; } = false;

    private readonly List<ScreenSpaceZone> zones = new List<ScreenSpaceZone>(8);
    private readonly Mallet2DState leftMallet = new Mallet2DState();
    private readonly Mallet2DState rightMallet = new Mallet2DState();
    private bool isSubscribed;
    private long historyVersion;

    public int ZoneCount => zones.Count;

    public void RegisterZone(ScreenSpaceZone zone)
    {
        if (zone == null)
        {
            throw new ArgumentNullException(nameof(zone));
        }

        if (string.IsNullOrEmpty(zone.PadId))
        {
            throw new ArgumentException("ScreenSpaceZone requires a non-empty PadId.", nameof(zone));
        }

        if (!zone.UseFixedViewportRect && zone.MeshFilter == null)
        {
            throw new ArgumentException("ScreenSpaceZone requires a MeshFilter unless UseFixedViewportRect is true.", nameof(zone));
        }

        // Keep inner zones ordered before outer zones so inner regions take priority.
        if (zone.IsInner)
        {
            int insertIndex = 0;
            while (insertIndex < zones.Count && zones[insertIndex].IsInner)
            {
                insertIndex++;
            }
            zones.Insert(insertIndex, zone);
        }
        else
        {
            zones.Add(zone);
        }
    }

    public void ClearZones()
    {
        zones.Clear();
        ResetTrackingState();
    }

    public void ResetTrackingState()
    {
        leftMallet.ResetAll();
        rightMallet.ResetAll();
    }

    public void Subscribe()
    {
        if (!isSubscribed)
        {
            GameEventBus.OnMalletsTracked += ProcessMalletStates;
            GameEventBus.OnTrackingLostAt += HandleTrackingLost;
            isSubscribed = true;
        }
    }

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

    public void Dispose()
    {
        Unsubscribe();
        ClearZones();
    }

    public void ProcessMalletStates(MalletState leftState, MalletState rightState)
    {
        ProcessMalletState(leftState);
        ProcessMalletState(rightState);
    }

    public void ProcessMalletState(MalletState state)
    {
        if (!GameEventBus.IsActiveContext(state.ContextVersion))
        {
            return;
        }

        Mallet2DState mallet = GetMalletState(state.MalletId);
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

        if (state.Confidence <= 0.0f || !IsFinite(state.Position))
        {
            mallet.AcceptTimestamp(state.TimestampMs);
            mallet.BreakTrajectory();
            return;
        }

        if (!TryProjectWorldToViewport(state.Position, out Vector2 viewportPos))
        {
            mallet.AcceptTimestamp(state.TimestampMs);
            mallet.BreakTrajectory();
            return;
        }

        ProcessViewportSample(mallet, state.MalletId, state.ContextVersion, state.Position, viewportPos, state.TimestampMs);
    }

    /// <summary>
    /// Direct 2D viewport sample entry point (used internally and by pure 2D unit tests).
    /// </summary>
    public void ProcessViewportSampleForTesting(
        int malletId,
        Vector2 viewportPos,
        double timestampMs,
        long contextVersion = 0)
    {
        if (!GameEventBus.IsActiveContext(contextVersion))
        {
            return;
        }

        Mallet2DState mallet = GetMalletState(malletId);
        if (mallet == null || !IsFinite(timestampMs) || !IsFinite(viewportPos))
        {
            return;
        }

        if (historyVersion != contextVersion)
        {
            ResetTrackingState();
            historyVersion = contextVersion;
        }

        if (!mallet.CanAcceptTimestamp(timestampMs))
        {
            return;
        }

        ProcessViewportSample(mallet, malletId, contextVersion, Vector3.zero, viewportPos, timestampMs);
    }

    private void ProcessViewportSample(
        Mallet2DState mallet,
        int malletId,
        long contextVersion,
        Vector3 worldPosition,
        Vector2 viewportPos,
        double timestampMs)
    {
        if (!mallet.HasPreviousPosition)
        {
            mallet.AcceptTimestamp(timestampMs);
            mallet.SetPreviousPosition(viewportPos, timestampMs);
            return;
        }

        double elapsedMs = timestampMs - mallet.PreviousPositionTimestampMs;
        if (elapsedMs <= 0.0 || elapsedMs > MaxTrackingGapMs)
        {
            mallet.AcceptTimestamp(timestampMs);
            mallet.BreakTrajectory();
            mallet.SetPreviousPosition(viewportPos, timestampMs);
            return;
        }

        float dt = (float)(elapsedMs / 1000.0);
        if (dt <= 0.0f || !IsFinite(dt))
        {
            return;
        }

        Vector2 rawVel = (viewportPos - mallet.PreviousPosition) / dt;
        if (!IsFinite(rawVel))
        {
            return;
        }

        float alpha = Mathf.Clamp(VelocitySmoothing, 0.1f, 1.0f);
        Vector2 vel = mallet.HasVelocity
            ? Vector2.Lerp(mallet.SmoothedVelocity, rawVel, alpha)
            : rawVel;
        float speed = vel.magnitude;

        mallet.AcceptTimestamp(timestampMs);
        mallet.SetPreviousPosition(viewportPos, timestampMs);
        mallet.SetVelocity(vel);

        // Read recent peak BEFORE recording current sample so a sudden stop/reversal compares against prior approach.
        mallet.GetPeakApproach(timestampMs, PeakWindowMs, out float peakSpeed, out Vector2 peakDir);

        // Check strike condition: inside zone + sufficient recent peak speed + (deceleration OR direction reversal)
        int hitZoneIdx = FindContainingZone(viewportPos);
        if (peakSpeed >= MinApproachSpeed)
        {
            bool isDeceleration = speed <= peakSpeed * DecelRatio;
            bool isReversal = false;
            if (speed > MinVelocityEpsilon && peakDir.sqrMagnitude > 0.5f)
            {
                Vector2 currDir = vel / speed;
                isReversal = Vector2.Dot(currDir, peakDir) < ReversalDotThreshold;
            }

            if (isDeceleration || isReversal)
            {
                if (hitZoneIdx >= 0)
                {
                    if (mallet.CanHitZone(hitZoneIdx, timestampMs, MinHitIntervalMs))
                    {
                        ScreenSpaceZone zone = zones[hitZoneIdx];
                        float hitForce = ComputeHitForce(peakSpeed);
                        mallet.RecordHit(hitZoneIdx, timestampMs);
                        mallet.ClearPeakWindow();
                        mallet.ResetVelocity();
                        if (DebugHitLogs)
                        {
                            Debug.Log(
                                $"[2DHit] TRIGGER mallet={malletId} pad={zone.PadId} speed={speed:F2} peak={peakSpeed:F2} force={hitForce:F2} reason={(isReversal ? "REVERSAL" : "DECEL")}");
                        }
                        GameEventBus.OnValidHit?.Invoke(new HitEvent
                        {
                            ContextVersion = contextVersion,
                            InstrumentId = zone.PadId,
                            HitPosition = worldPosition,
                            HitForce = hitForce,
                            MalletId = malletId
                        });
                        return;
                    }
                    else if (DebugHitLogs)
                    {
                        Debug.Log(
                            $"[2DHit] BLOCKED(COOLDOWN) mallet={malletId} pad={zones[hitZoneIdx].PadId} speed={speed:F2} peak={peakSpeed:F2}");
                    }
                }
            }
        }
        else if (DebugHitLogs && hitZoneIdx >= 0 && speed > 0.1f)
        {
            Debug.Log(
                $"[2DHit] BLOCKED(LOW_SPEED) mallet={malletId} pad={zones[hitZoneIdx].PadId} speed={speed:F2} peak={peakSpeed:F2} min={MinApproachSpeed:F2}");
        }

        if (speed > MinVelocityEpsilon)
        {
            mallet.RecordApproach(speed, vel / speed, timestampMs);
        }
    }

    private int FindContainingZone(Vector2 viewportPos)
    {
        float pad = Mathf.Max(0.0f, ZonePadding);
        for (int i = 0; i < zones.Count; i++)
        {
            ScreenSpaceZone zone = zones[i];
            if (!TryGetZoneViewportBounds(zone, out float minX, out float maxX, out float minY, out float maxY))
            {
                continue;
            }

            float cx = 0.5f * (minX + maxX);
            float cy = 0.5f * (minY + maxY);
            float rx = 0.5f * (maxX - minX) + pad;
            float ry = 0.5f * (maxY - minY) + pad;
            if (rx <= 1e-5f || ry <= 1e-5f)
            {
                continue;
            }

            float nx = (viewportPos.x - cx) / rx;
            float ny = (viewportPos.y - cy) / ry;
            if (nx * nx + ny * ny <= 1.0f)
            {
                return i;
            }
        }

        return -1;
    }

    internal bool TryGetZoneViewportBounds(
        ScreenSpaceZone zone,
        out float minX,
        out float maxX,
        out float minY,
        out float maxY)
    {
        minX = maxX = minY = maxY = 0.0f;
        if (zone == null)
        {
            return false;
        }

        if (zone.UseFixedViewportRect)
        {
            Rect r = zone.FixedViewportRect;
            if (r.width <= 0.0f || r.height <= 0.0f)
            {
                return false;
            }

            minX = r.xMin;
            maxX = r.xMax;
            minY = r.yMin;
            maxY = r.yMax;
            return true;
        }

        Camera cam = ProjectionCamera;
        MeshFilter mf = zone.MeshFilter;
        if (cam == null || mf == null || mf.sharedMesh == null || !mf.gameObject.activeInHierarchy)
        {
            return false;
        }

        Bounds b = mf.sharedMesh.bounds;
        Vector3 bMin = b.min;
        Vector3 bMax = b.max;
        Transform t = mf.transform;

        minX = float.PositiveInfinity;
        minY = float.PositiveInfinity;
        maxX = float.NegativeInfinity;
        maxY = float.NegativeInfinity;
        int validCorners = 0;

        for (int ix = 0; ix < 2; ix++)
        {
            float lx = ix == 0 ? bMin.x : bMax.x;
            for (int iy = 0; iy < 2; iy++)
            {
                float ly = iy == 0 ? bMin.y : bMax.y;
                for (int iz = 0; iz < 2; iz++)
                {
                    float lz = iz == 0 ? bMin.z : bMax.z;
                    Vector3 worldCorner = t.TransformPoint(new Vector3(lx, ly, lz));
                    Vector3 vp = cam.WorldToViewportPoint(worldCorner);
                    if (!IsFinite(vp) || vp.z < cam.nearClipPlane || vp.z > cam.farClipPlane)
                    {
                        continue;
                    }

                    if (vp.x < minX) minX = vp.x;
                    if (vp.x > maxX) maxX = vp.x;
                    if (vp.y < minY) minY = vp.y;
                    if (vp.y > maxY) maxY = vp.y;
                    validCorners++;
                }
            }
        }

        return validCorners > 0 && maxX > minX && maxY > minY;
    }

    private bool TryProjectWorldToViewport(Vector3 worldPos, out Vector2 viewportPos)
    {
        viewportPos = default;
        Camera cam = ProjectionCamera;
        if (cam == null)
        {
            return false;
        }

        Vector3 vp = cam.WorldToViewportPoint(worldPos);
        if (!IsFinite(vp) || vp.z < cam.nearClipPlane || vp.z > cam.farClipPlane)
        {
            return false;
        }

        viewportPos = new Vector2(vp.x, vp.y);
        return true;
    }

    private float ComputeHitForce(float peakSpeed)
    {
        float span = MaxApproachSpeed - MinApproachSpeed;
        if (span <= 1e-4f)
        {
            return peakSpeed >= MaxApproachSpeed ? 1.0f : 0.15f;
        }

        float t = Mathf.Clamp01((peakSpeed - MinApproachSpeed) / span);
        return Mathf.Lerp(0.15f, 1.0f, t);
    }

    private void HandleTrackingLost(int malletId, double timestampMs)
    {
        if (!IsFinite(timestampMs))
        {
            return;
        }

        Mallet2DState mallet = GetMalletState(malletId);
        if (mallet == null || !mallet.IsTimestampAtOrAfterLatest(timestampMs))
        {
            return;
        }

        mallet.AcceptTimestamp(timestampMs);
        mallet.BreakTrajectory();
    }

    private Mallet2DState GetMalletState(int malletId)
    {
        if (malletId == 0) return leftMallet;
        if (malletId == 1) return rightMallet;
        return null;
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    private static bool IsFinite(Vector2 v) => IsFinite(v.x) && IsFinite(v.y);
    private static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

    private sealed class Mallet2DState
    {
        private bool hasLatestTimestamp;
        private double latestTimestampMs;

        public bool HasPreviousPosition { get; private set; }
        public Vector2 PreviousPosition { get; private set; }
        public double PreviousPositionTimestampMs { get; private set; }

        public bool HasVelocity { get; private set; }
        public Vector2 SmoothedVelocity { get; private set; }

        private readonly float[] ringSpeed = new float[PeakRingCapacity];
        private readonly Vector2[] ringDir = new Vector2[PeakRingCapacity];
        private readonly double[] ringTime = new double[PeakRingCapacity];
        private int ringCount;
        private int ringHead;

        private readonly double[] lastHitTimeByZone = new double[MaxCooldownZones];

        public Mallet2DState()
        {
            ClearCooldowns();
        }

        public bool CanAcceptTimestamp(double timestampMs)
        {
            return !hasLatestTimestamp || timestampMs > latestTimestampMs;
        }

        public bool IsTimestampAtOrAfterLatest(double timestampMs)
        {
            return !hasLatestTimestamp || timestampMs >= latestTimestampMs;
        }

        public void AcceptTimestamp(double timestampMs)
        {
            hasLatestTimestamp = true;
            latestTimestampMs = timestampMs;
        }

        public void SetPreviousPosition(Vector2 pos, double timestampMs)
        {
            HasPreviousPosition = true;
            PreviousPosition = pos;
            PreviousPositionTimestampMs = timestampMs;
        }

        public void SetVelocity(Vector2 vel)
        {
            HasVelocity = true;
            SmoothedVelocity = vel;
        }

        public void RecordApproach(float speed, Vector2 dir, double timestampMs)
        {
            ringSpeed[ringHead] = speed;
            ringDir[ringHead] = dir;
            ringTime[ringHead] = timestampMs;
            ringHead = (ringHead + 1) % PeakRingCapacity;
            if (ringCount < PeakRingCapacity)
            {
                ringCount++;
            }
        }

        public void GetPeakApproach(double nowMs, double windowMs, out float peakSpeed, out Vector2 peakDir)
        {
            peakSpeed = 0.0f;
            peakDir = Vector2.zero;
            double minTime = nowMs - Math.Max(0.0, windowMs);

            for (int i = 0; i < ringCount; i++)
            {
                double ts = ringTime[i];
                if (ts < minTime || ts > nowMs)
                {
                    continue;
                }

                float s = ringSpeed[i];
                if (s > peakSpeed)
                {
                    peakSpeed = s;
                    peakDir = ringDir[i];
                }
            }
        }

        public bool CanHitZone(int zoneIdx, double nowMs, double cooldownMs)
        {
            if (zoneIdx < 0 || zoneIdx >= MaxCooldownZones || cooldownMs <= 0.0)
            {
                return true;
            }

            return (nowMs - lastHitTimeByZone[zoneIdx]) >= cooldownMs;
        }

        public void RecordHit(int zoneIdx, double nowMs)
        {
            if (zoneIdx >= 0 && zoneIdx < MaxCooldownZones)
            {
                lastHitTimeByZone[zoneIdx] = nowMs;
            }
        }

        public void ClearPeakWindow()
        {
            ringCount = 0;
            ringHead = 0;
        }

        public void ResetVelocity()
        {
            HasVelocity = false;
            SmoothedVelocity = Vector2.zero;
        }

        public void BreakTrajectory()
        {
            HasPreviousPosition = false;
            HasVelocity = false;
            SmoothedVelocity = Vector2.zero;
            ClearPeakWindow();
        }

        public void ResetAll()
        {
            hasLatestTimestamp = false;
            latestTimestampMs = 0.0;
            BreakTrajectory();
            ClearCooldowns();
        }

        private void ClearCooldowns()
        {
            for (int i = 0; i < MaxCooldownZones; i++)
            {
                lastHitTimeByZone[i] = double.NegativeInfinity;
            }
        }
    }
}
