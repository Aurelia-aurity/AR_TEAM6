using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class ScreenSpaceHitDetectorTests
{
    private readonly List<HitEvent> hits = new List<HitEvent>();
    private ScreenSpaceHitDetector detector;

    private static void ResetEventBus()
    {
        typeof(GameEventBus).GetMethod("ResetCameraInput",
            BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    [SetUp]
    public void SetUp()
    {
        ResetEventBus();
        hits.Clear();
        detector = new ScreenSpaceHitDetector
        {
            MinApproachSpeed = 0.75f,
            MaxApproachSpeed = 4.5f,
            DecelRatio = 0.48f,
            MinHitIntervalMs = 65.0,
            ZonePadding = 0.02f,
            VelocitySmoothing = 1.0f
        };
        GameEventBus.OnValidHit += hits.Add;
    }

    [TearDown]
    public void TearDown()
    {
        GameEventBus.OnValidHit -= hits.Add;
        detector?.Dispose();
        ResetEventBus();
    }

    [Test]
    public void FastApproachFollowedByStopOrReversalInsideZone_TriggersOnceWithSpeedMappedForce()
    {
        detector.RegisterZone(new ScreenSpaceZone
        {
            PadId = "janggu_head_a_inner",
            IsInner = true,
            UseFixedViewportRect = true,
            FixedViewportRect = new Rect(0.40f, 0.40f, 0.20f, 0.20f)
        });

        // Low-speed strike (speed ~ 1.0 viewport/s) followed by sudden stop
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.56f), 0.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.54f), 20.0); // 1.0/s
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.54f), 40.0); // 0.0/s -> stop

        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].InstrumentId, Is.EqualTo("janggu_head_a_inner"));
        Assert.That(hits[0].MalletId, Is.EqualTo(0));
        float softForce = hits[0].HitForce;

        // High-speed strike (speed ~ 4.5 viewport/s) followed by rebound reversal on mallet 1
        detector.ProcessViewportSampleForTesting(1, new Vector2(0.50f, 0.68f), 0.0);
        detector.ProcessViewportSampleForTesting(1, new Vector2(0.50f, 0.59f), 20.0); // 4.5/s downward
        detector.ProcessViewportSampleForTesting(1, new Vector2(0.50f, 0.50f), 40.0); // 4.5/s downward into center
        detector.ProcessViewportSampleForTesting(1, new Vector2(0.50f, 0.56f), 60.0); // upward rebound -> dot < 0.25

        Assert.That(hits, Has.Count.EqualTo(2));
        Assert.That(hits[1].MalletId, Is.EqualTo(1));
        Assert.That(hits[1].HitForce, Is.GreaterThan(softForce + 0.5f),
            "High approach speed must map to substantially stronger HitForce than low approach speed.");
    }

    [Test]
    public void StationaryOrSlowMovementInsideZone_DoesNotTrigger()
    {
        detector.RegisterZone(new ScreenSpaceZone
        {
            PadId = "janggu_head_a_inner",
            IsInner = true,
            UseFixedViewportRect = true,
            FixedViewportRect = new Rect(0.40f, 0.40f, 0.20f, 0.20f)
        });

        // Stationary at center
        for (int i = 0; i < 6; i++)
        {
            detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.50f), i * 20.0);
        }

        // Slow drift (0.25/s < 0.75/s) then stop
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.505f, 0.50f), 140.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.510f, 0.50f), 160.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.510f, 0.50f), 180.0);

        Assert.That(hits, Is.Empty);
    }

    [Test]
    public void FastStopOutsideZone_DoesNotTrigger()
    {
        detector.RegisterZone(new ScreenSpaceZone
        {
            PadId = "janggu_head_a_inner",
            IsInner = true,
            UseFixedViewportRect = true,
            FixedViewportRect = new Rect(0.40f, 0.40f, 0.20f, 0.20f)
        });

        // Fast downward swing + stop at x=0.10 (well outside [0.40, 0.60])
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.10f, 0.70f), 0.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.10f, 0.55f), 20.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.10f, 0.55f), 40.0);

        Assert.That(hits, Is.Empty);
    }

    [Test]
    public void RapidJitterWithin65msCooldown_TriggersOnlyOnce()
    {
        detector.RegisterZone(new ScreenSpaceZone
        {
            PadId = "janggu_head_a_inner",
            IsInner = true,
            UseFixedViewportRect = true,
            FixedViewportRect = new Rect(0.40f, 0.40f, 0.20f, 0.20f)
        });

        // First hit at t=40ms
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.62f), 0.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.52f), 20.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.52f), 40.0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Second rapid oscillation at t=60ms..80ms (within 65ms cooldown from t=40ms -> must be suppressed)
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.60f), 60.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.50f), 80.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.50f), 95.0);
        Assert.That(hits, Has.Count.EqualTo(1));

        // Third strike after cooldown (>= 40 + 65 = 105ms) -> must trigger
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.62f), 115.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.52f), 135.0);
        detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.52f), 155.0);
        Assert.That(hits, Has.Count.EqualTo(2));
    }

    [Test]
    public void MovingOrScalingInstrument_UpdatesProjected2DZoneAutomatically()
    {
        var camObj = new GameObject("ProjectionCamera");
        var drumObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
        try
        {
            var cam = camObj.AddComponent<Camera>();
            cam.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            cam.fieldOfView = 38f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 10f;
            cam.aspect = 16f / 9f;

            drumObj.transform.position = new Vector3(0.0f, 0.0f, 1.5f);
            drumObj.transform.localScale = new Vector3(0.25f, 0.25f, 0.05f);

            detector.ProjectionCamera = cam;
            detector.RegisterZone(new ScreenSpaceZone
            {
                PadId = "janggu_head_a_inner",
                MeshFilter = drumObj.GetComponent<MeshFilter>(),
                IsInner = true
            });

            // Strike at original center (0, 0, 1.5) -> hits
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.30f, 1.5f), Confidence = 1f, TimestampMs = 0.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 20.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 40.0 });
            Assert.That(hits, Has.Count.EqualTo(1));

            // Move and scale instrument to the right: x = +0.55m
            drumObj.transform.position = new Vector3(0.55f, 0.0f, 1.5f);
            drumObj.transform.localScale = new Vector3(0.35f, 0.35f, 0.05f);

            // Striking old center (0, 0, 1.5) after cooldown must NOT trigger
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.30f, 1.5f), Confidence = 1f, TimestampMs = 200.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 220.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 240.0 });
            Assert.That(hits, Has.Count.EqualTo(1), "Old position must miss after moving instrument.");

            // Striking new position (+0.55, 0, 1.5) must trigger
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0.55f, 0.30f, 1.5f), Confidence = 1f, TimestampMs = 400.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0.55f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 420.0 });
            detector.ProcessMalletState(new MalletState { MalletId = 0, Position = new Vector3(0.55f, 0.00f, 1.5f), Confidence = 1f, TimestampMs = 440.0 });
            Assert.That(hits, Has.Count.EqualTo(2), "New instrument position must trigger after transform update.");
        }
        finally
        {
            Object.DestroyImmediate(drumObj);
            Object.DestroyImmediate(camObj);
        }
    }

    [Test]
    public void ContinuousStrikesWhileStayingInsideSameZone_TriggersThreeTimesWithoutLeavingZone()
    {
        detector.VelocitySmoothing = 0.65f;
        detector.MinHitIntervalMs = 65.0;
        detector.RegisterZone(new ScreenSpaceZone
        {
            PadId = "janggu_head_a_inner",
            IsInner = true,
            UseFixedViewportRect = true,
            FixedViewportRect = new Rect(0.40f, 0.40f, 0.20f, 0.20f)
        });

        // All positions remain strictly inside [0.40, 0.60] x [0.40, 0.60] (never leaving the drum zone).
        double t = 0.0;
        for (int strike = 0; strike < 3; strike++)
        {
            // Lift slowly inside zone to upper part of pad (0.50, 0.56)
            detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.56f), t);
            t += 25.0;
            // Fast downward swing inside zone: -0.05 in 20ms => 2.5 viewport/s
            detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.51f), t);
            t += 20.0;
            // Rebound / deceleration inside zone
            detector.ProcessViewportSampleForTesting(0, new Vector2(0.50f, 0.53f), t);
            t += 55.0; // Total cycle = 100ms (> 70ms cooldown)
        }

        Assert.That(hits, Has.Count.EqualTo(3),
            "Three consecutive in-zone strikes spaced >70ms apart must trigger 3 HitEvents without leaving the zone.");
    }
}
