using System;
using UnityEngine;

// Frozen camera calibration and model placement for one live drum run.
public sealed class PlayContextSnapshot
{
    public const float MinPlaneAlignmentDot = 0.25f;

    public readonly long Version;
    public readonly Guid Session;
    public readonly InstrumentType Instrument;
    public readonly Transform Model;
    public readonly Matrix4x4 CameraToWorld;
    public readonly Plane StrikePlane;
    public readonly Vector3 PlaneCenter;
    private readonly Vector4 intrinsics;
    private readonly float[] distortion;

    public PlayContextSnapshot(long version, Guid session, InstrumentType instrument, Transform model,
        Vector3 headCenter, Vector4 intrinsics, float[] distortion)
    {
        Version = version;
        Session = session;
        Instrument = instrument;
        Model = model;
        CameraToWorld = model.parent.localToWorldMatrix;
        PlaneCenter = headCenter;
        // Drum heads are vertical discs along model.right (head-to-head) and model.up (height).
        // Projecting onto the vertical axial plane (normal = model.forward) eliminates top/bottom parallax.
        Vector3 planeNormal = model.forward.sqrMagnitude > 1e-12f ? model.forward.normalized : Vector3.forward;
        StrikePlane = new Plane(planeNormal, headCenter);
        this.intrinsics = intrinsics;
        this.distortion = (float[])distortion.Clone();
    }

    // A single camera observes a ray. Projecting onto the vertical axial plane passing through both
    // drum head centers keeps top, center, and bottom strike heights accurate from oblique camera angles.
    // The detector and the tracker both use oriented pixels with the origin at the top left.
    public bool TryProjectTip(Vector2 pixel, out Vector3 position)
    {
        position = default;
        if (!float.IsFinite(intrinsics.x) || !float.IsFinite(intrinsics.y)
            || intrinsics.x <= 0f || intrinsics.y <= 0f)
            return false;

        float xd = (pixel.x - intrinsics.z) / intrinsics.x;
        float yd = (pixel.y - intrinsics.w) / intrinsics.y;
        if (!float.IsFinite(xd) || !float.IsFinite(yd))
            return false;

        float u = xd, v = yd;
        for (int i = 0; i < 8; i++)
        {
            float r = u * u + v * v;
            float radial = 1 + r * (distortion[0] + r * (distortion[1] + r * distortion[4]));
            if (!float.IsFinite(radial) || Mathf.Abs(radial) <= 1e-6f)
                return false;

            float dx = 2 * distortion[2] * u * v + distortion[3] * (r + 2 * u * u);
            float dy = distortion[2] * (r + 2 * v * v) + 2 * distortion[3] * u * v;
            u = (xd - dx) / radial;
            v = (yd - dy) / radial;
            if (!float.IsFinite(u) || !float.IsFinite(v))
                return false;
        }

        Vector3 rayOrigin = CameraToWorld.MultiplyPoint3x4(Vector3.zero);
        Vector3 rayDir = CameraToWorld.MultiplyVector(new Vector3(u, -v, 1));
        if (!float.IsFinite(rayDir.x) || !float.IsFinite(rayDir.y) || !float.IsFinite(rayDir.z)
            || rayDir.sqrMagnitude <= 1e-12f)
            return false;

        Vector3 unitRayDir = rayDir.normalized;
        var ray = new Ray(rayOrigin, unitRayDir);

        Plane activePlane = StrikePlane;
        if (Mathf.Abs(Vector3.Dot(unitRayDir, StrikePlane.normal)) < MinPlaneAlignmentDot)
        {
            // Grazing-angle guard: fall back to a camera-facing plane through PlaneCenter to prevent divergence.
            Vector3 toCamera = rayOrigin - PlaneCenter;
            Vector3 fallbackNormal = toCamera.sqrMagnitude > 1e-12f ? toCamera.normalized : -unitRayDir;
            activePlane = new Plane(fallbackNormal, PlaneCenter);
        }

        if (!activePlane.Raycast(ray, out float distance) || !float.IsFinite(distance))
            return false;

        Vector3 hit = ray.GetPoint(distance);
        if (!float.IsFinite(hit.x) || !float.IsFinite(hit.y) || !float.IsFinite(hit.z))
            return false;

        position = hit;
        return true;
    }
}
