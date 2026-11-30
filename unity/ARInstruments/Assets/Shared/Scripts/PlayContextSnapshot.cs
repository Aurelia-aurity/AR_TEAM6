using System;
using UnityEngine;

// Frozen camera calibration and model placement for one live drum run.
public sealed class PlayContextSnapshot
{
    public readonly long Version;
    public readonly Guid Session;
    public readonly InstrumentType Instrument;
    public readonly Transform Model;
    public readonly Matrix4x4 CameraToWorld;
    public readonly Plane StrikePlane;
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
        StrikePlane = new Plane(model.up, headCenter);
        this.intrinsics = intrinsics;
        this.distortion = (float[])distortion.Clone();
    }

    // A single camera observes a ray. For this demo the tips move at drum-centre height.
    // The detector and the tracker both use oriented pixels with the origin at the top left.
    public bool TryProjectTip(Vector2 pixel, out Vector3 position)
    {
        position = default;
        float xd = (pixel.x - intrinsics.z) / intrinsics.x;
        float yd = (pixel.y - intrinsics.w) / intrinsics.y;
        float u = xd, v = yd;
        for (int i = 0; i < 8; i++)
        {
            float r = u*u + v*v;
            float radial = 1 + r * (distortion[0] + r * (distortion[1] + r * distortion[4]));
            float dx = 2 * distortion[2] * u*v + distortion[3] * (r + 2*u*u);
            float dy = distortion[2] * (r + 2*v*v) + 2 * distortion[3] * u*v;
            u = (xd - dx) / radial;
            v = (yd - dy) / radial;
        }
        var ray = new Ray(CameraToWorld.MultiplyPoint3x4(Vector3.zero),
            CameraToWorld.MultiplyVector(new Vector3(u, -v, 1)));
        if (!StrikePlane.Raycast(ray, out float distance) || float.IsInfinity(distance) || float.IsNaN(distance)) return false;
        position = ray.GetPoint(distance);
        return true;
    }
}
