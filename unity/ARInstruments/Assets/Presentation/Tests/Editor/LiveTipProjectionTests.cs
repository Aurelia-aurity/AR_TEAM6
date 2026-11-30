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
        model.localRotation = Quaternion.Euler(90f, 0f, 0f);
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

    private PlayContextSnapshot CreateContext(Vector4 intrinsics, float[] distortion) =>
        new PlayContextSnapshot(1, System.Guid.NewGuid(), InstrumentType.Janggu, model,
            PlaneCenter, intrinsics, distortion);
}
