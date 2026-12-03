using UnityEngine;

/// <summary>
/// Zero-GC 3D One Euro Filter (Casiez et al., 2012) for world-space mallet tracking (meters, m/s).
/// Smooths monocular jitter at rest while raising cutoff dynamically during fast strikes.
/// </summary>
public sealed class OneEuroFilter3D
{
    private const float TwoPi = 6.2831853071795864769f;
    private const float MinDeltaSeconds = 0.0005f;
    private const float MaxDeltaSeconds = 0.5f;

    private float minCutoff = 1.8f;
    private float beta = 1.2f;
    private float dCutoff = 1.0f;

    private Vector3 position;
    private Vector3 velocity;
    private Vector3 filteredDerivative;
    private double lastTimestampMs = -1.0;
    private bool isInitialized;

    public float MinCutoff => minCutoff;
    public float Beta => beta;
    public float DCutoff => dCutoff;
    public bool IsInitialized => isInitialized;

    public void SetParameters(float minCutoffHz, float speedSlopeBeta, float derivativeCutoffHz)
    {
        if (float.IsFinite(minCutoffHz))
        {
            minCutoff = Mathf.Max(0.01f, minCutoffHz);
        }

        if (float.IsFinite(speedSlopeBeta))
        {
            beta = Mathf.Max(0.0f, speedSlopeBeta);
        }

        if (float.IsFinite(derivativeCutoffHz))
        {
            dCutoff = Mathf.Max(0.01f, derivativeCutoffHz);
        }
    }

    public void Reset(Vector3 initialPosition, double timestampMs = -1.0)
    {
        if (!IsFinite(initialPosition) || (timestampMs >= 0.0 && !double.IsFinite(timestampMs)))
        {
            Clear();
            return;
        }

        position = initialPosition;
        velocity = Vector3.zero;
        filteredDerivative = Vector3.zero;
        lastTimestampMs = double.IsFinite(timestampMs) ? timestampMs : -1.0;
        isInitialized = true;
    }

    public void Clear()
    {
        isInitialized = false;
        lastTimestampMs = -1.0;
        position = Vector3.zero;
        velocity = Vector3.zero;
        filteredDerivative = Vector3.zero;
    }

    public void Update(
        Vector3 measurement,
        double timestampMs,
        out Vector3 smoothPosition,
        out Vector3 smoothVelocity)
    {
        if (!IsFinite(measurement) || !double.IsFinite(timestampMs))
        {
            smoothPosition = isInitialized ? position : Vector3.zero;
            smoothVelocity = Vector3.zero;
            return;
        }

        if (!isInitialized || lastTimestampMs < 0.0)
        {
            Reset(measurement, timestampMs);
            smoothPosition = position;
            smoothVelocity = Vector3.zero;
            return;
        }

        double deltaMs = timestampMs - lastTimestampMs;
        if (deltaMs <= 0.0)
        {
            smoothPosition = position;
            smoothVelocity = Vector3.zero;
            return;
        }

        float dt = Mathf.Clamp((float)(deltaMs / 1000.0), MinDeltaSeconds, MaxDeltaSeconds);
        lastTimestampMs = timestampMs;

        Vector3 rawDerivative = (measurement - position) / dt;
        float alphaD = ComputeAlpha(dCutoff, dt);
        filteredDerivative.x = LowPass(rawDerivative.x, filteredDerivative.x, alphaD);
        filteredDerivative.y = LowPass(rawDerivative.y, filteredDerivative.y, alphaD);
        filteredDerivative.z = LowPass(rawDerivative.z, filteredDerivative.z, alphaD);

        float cutoffX = minCutoff + beta * Mathf.Abs(filteredDerivative.x);
        float cutoffY = minCutoff + beta * Mathf.Abs(filteredDerivative.y);
        float cutoffZ = minCutoff + beta * Mathf.Abs(filteredDerivative.z);

        Vector3 priorPosition = position;
        position.x = LowPass(measurement.x, priorPosition.x, ComputeAlpha(cutoffX, dt));
        position.y = LowPass(measurement.y, priorPosition.y, ComputeAlpha(cutoffY, dt));
        position.z = LowPass(measurement.z, priorPosition.z, ComputeAlpha(cutoffZ, dt));
        velocity = (position - priorPosition) / dt;

        if (!IsFinite(position) || !IsFinite(velocity))
        {
            Clear();
            smoothPosition = Vector3.zero;
            smoothVelocity = Vector3.zero;
            return;
        }

        smoothPosition = position;
        smoothVelocity = velocity;
    }

    private static float ComputeAlpha(float cutoffHz, float dt)
    {
        float tau = 1.0f / (TwoPi * Mathf.Max(0.01f, cutoffHz));
        return 1.0f / (1.0f + tau / dt);
    }

    private static float LowPass(float value, float previous, float alpha)
    {
        return previous + alpha * (value - previous);
    }

    internal static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
    }
}
