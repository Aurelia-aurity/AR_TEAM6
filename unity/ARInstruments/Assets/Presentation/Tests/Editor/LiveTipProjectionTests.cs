using NUnit.Framework;
using UnityEngine;

public sealed class LiveTipProjectionTests
{
    private static readonly Vector4 Intrinsics = new Vector4(800f, 600f, 1024f, 384f);
    private static readonly Vector3 PlaneCenter = new Vector3(0f, 0f, 2f);
    private GameObject cameraRoot;
    private Transform model;

    [SetUp]
    public void SetUp()
    {
        cameraRoot = new GameObject("Projection Camera");
        model = new GameObject("Instrument").transform;
        model.SetParent(cameraRoot.transform, false);
        // Upright drum facing camera: model.forward = (0, 0, 1) is the vertical axial StrikePlane normal.
        model.localRotation = Quaternion.identity;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(cameraRoot);
    }

    [TestCase(69f, 1f)]
    [TestCase(699f, -1f)]
    public void ProjectsTopDownPixelsThroughRadialDistortion(float pixelY, float expectedY)
    {
        var context = CreateContext(Intrinsics, new[] { .16f, 0f, 0f, 0f, 0f });

        Assert.That(context.TryProjectTip(new Vector2(1234f, pixelY), out Vector3 position), Is.True);
        Assert.That(position.x, Is.EqualTo(.5f).Within(1e-4f));
        Assert.That(position.y, Is.EqualTo(expectedY).Within(1e-4f));
        Assert.That(position.z, Is.EqualTo(PlaneCenter.z).Within(1e-4f));
    }

    [TestCase(-1f, 0f)]
    [TestCase(-.9999995f, 0f)]
    [TestCase(float.PositiveInfinity, 0f)]
    [TestCase(0f, float.MaxValue)]
    public void RejectsSingularOrNonFiniteDistortion(float radial, float tangential)
    {
        var context = CreateContext(Intrinsics, new[] { radial, 0f, tangential, 0f, 0f });

        Assert.That(context.TryProjectTip(new Vector2(1824f, 384f), out Vector3 position), Is.False);
        Assert.That(position, Is.EqualTo(Vector3.zero));
    }

    [TestCase(0f)]
    [TestCase(-800f)]
    [TestCase(float.PositiveInfinity)]
    public void RejectsInvalidFocalLength(float focalLength)
    {
        var intrinsics = Intrinsics;
        intrinsics.x = focalLength;
        var context = CreateContext(intrinsics, new float[5]);

        Assert.That(context.TryProjectTip(new Vector2(1234f, 384f), out Vector3 position), Is.False);
        Assert.That(position, Is.EqualTo(Vector3.zero));
    }

    [Test]
    public void ObliqueTopDownCamera_ProjectsTopCenterAndBottomDrumRimWithoutHorizontalParallaxDrift()
    {
        // Camera elevated at y=0.80m pitching downward 30 deg toward an upright drum at (0, 0, 1.50).
        cameraRoot.transform.SetPositionAndRotation(new Vector3(0f, 0.80f, 0f), Quaternion.Euler(30f, 0f, 0f));
        Vector3 drumCenter = new Vector3(0f, 0f, 1.50f);
        model.SetPositionAndRotation(drumCenter, Quaternion.identity);

        var context = new PlayContextSnapshot(
            1,
            System.Guid.NewGuid(),
            InstrumentType.Janggu,
            model,
            drumCenter,
            Intrinsics,
            new float[5]);

        // Top, center, and bottom points on the vertical right drum head (x = +0.25m, z = 1.50m).
        Vector3[] targets =
        {
            new Vector3(0.25f, 0.18f, 1.50f),
            new Vector3(0.25f, 0.00f, 1.50f),
            new Vector3(0.25f, -0.18f, 1.50f)
        };

        for (int i = 0; i < targets.Length; i++)
        {
            Vector3 target = targets[i];
            Vector3 camLocal = cameraRoot.transform.InverseTransformPoint(target);
            Vector2 pixel = new Vector2(
                Intrinsics.z + Intrinsics.x * (camLocal.x / camLocal.z),
                Intrinsics.w - Intrinsics.y * (camLocal.y / camLocal.z));

            Assert.That(context.TryProjectTip(pixel, out Vector3 projected), Is.True);
            Assert.That(projected.x, Is.EqualTo(target.x).Within(1e-3f),
                "Horizontal distance X to drum head must not drift across top/center/bottom strike heights.");
            Assert.That(projected.y, Is.EqualTo(target.y).Within(1e-3f),
                "Projected strike height Y must match top/center/bottom rim accurately.");
            Assert.That(projected.z, Is.EqualTo(target.z).Within(1e-3f),
                "Projected depth Z must stay on the vertical axial strike plane.");
        }
    }

    [TestCase(90f)]
    [TestCase(88f)]
    public void GrazingAngleSideView_FallsBackToCameraFacingPlaneWithFinitePosition(float yawDegrees)
    {
        // Side-on view where |Dot(rayDir, model.forward)| < 0.25 would diverge without the guard.
        model.localRotation = Quaternion.Euler(0f, yawDegrees, 0f);
        var context = CreateContext(Intrinsics, new float[5]);

        Assert.That(context.TryProjectTip(new Vector2(1104f, 324f), out Vector3 position), Is.True);
        Assert.That(float.IsFinite(position.x) && float.IsFinite(position.y) && float.IsFinite(position.z), Is.True);
        Assert.That(position.z, Is.EqualTo(PlaneCenter.z).Within(1e-3f),
            "Grazing-angle fallback must project onto a camera-facing plane through PlaneCenter rather than diverging.");
    }

    private PlayContextSnapshot CreateContext(Vector4 intrinsics, float[] distortion) =>
        new PlayContextSnapshot(1, System.Guid.NewGuid(), InstrumentType.Janggu, model,
            PlaneCenter, intrinsics, distortion);
}
