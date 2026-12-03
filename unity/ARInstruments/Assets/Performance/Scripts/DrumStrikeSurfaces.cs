using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Identifies a model mesh and the hit event region it represents.</summary>
public readonly struct DrumHeadDefinition
{
    public readonly string MeshName;
    public readonly string RegionId;

    public DrumHeadDefinition(string meshName, string regionId)
    {
        MeshName = meshName;
        RegionId = regionId;
    }
}

/// <summary>Owns generated strike surfaces, independently of cameras, input and preview UI.</summary>
public sealed class DrumStrikeSurfaces : IDisposable
{
    public InstrumentPad PadA { get; }
    public InstrumentPad PadB { get; }
    public IReadOnlyList<InstrumentPad> Pads { get; }
    private bool disposed;

    private DrumStrikeSurfaces(InstrumentPad padA, InstrumentPad padB, params InstrumentPad[] outerPads)
    {
        PadA = padA;
        PadB = padB;
        var pads = new List<InstrumentPad> { padA, padB };
        pads.AddRange(outerPads);
        Pads = pads.AsReadOnly();
    }

    public static bool TryCreate(Transform model, DrumHeadDefinition definitionA,
        DrumHeadDefinition definitionB, out DrumStrikeSurfaces surfaces)
    {
        surfaces = null;
        if (!model || string.IsNullOrWhiteSpace(definitionA.RegionId)
            || string.IsNullOrWhiteSpace(definitionB.RegionId) || definitionA.RegionId == definitionB.RegionId)
            return false;

        MeshFilter[] meshes = model.GetComponentsInChildren<MeshFilter>();
        MeshFilter headA = Array.Find(meshes, mesh => mesh.name == definitionA.MeshName);
        MeshFilter headB = Array.Find(meshes, mesh => mesh.name == definitionB.MeshName);
        if (!headA || !headA.sharedMesh || !headB || !headB.sharedMesh || headA == headB)
            return false;

        surfaces = new DrumStrikeSurfaces(CreatePad(model, headA, headB, definitionA.RegionId),
            CreatePad(model, headB, headA, definitionB.RegionId));
        return true;
    }

    private static InstrumentPad CreatePad(Transform model, MeshFilter head, MeshFilter opposite, string regionId)
    {
        Bounds bounds = head.sharedMesh.bounds;
        Transform meshTransform = head.transform;
        Vector3 headCenter = meshTransform.TransformPoint(bounds.center);
        Vector3 oppositeCenter = opposite.transform.TransformPoint(opposite.sharedMesh.bounds.center);
        // A/B labels do not imply an axis sign: Buk and Janggu use opposite layouts.
        Vector3 headAxis = meshTransform.TransformDirection(Vector3.right);
        float outwardSign = Vector3.Dot(headAxis, headCenter - oppositeCenter) >= 0f ? 1f : -1f;
        Transform strikeSurface = new GameObject(head.name + " Strike Surface").transform;
        Vector3 center = bounds.center;
        center.x = outwardSign > 0f ? bounds.max.x : bounds.min.x;
        Vector3 outward = meshTransform.TransformDirection(Vector3.right * outwardSign);
        Vector3 up = meshTransform.TransformDirection(Vector3.up);
        strikeSurface.SetPositionAndRotation(meshTransform.TransformPoint(center), Quaternion.LookRotation(outward, up));
        strikeSurface.SetParent(model, true);

        float width = meshTransform.TransformVector(Vector3.forward * bounds.size.z).magnitude;
        float height = meshTransform.TransformVector(Vector3.up * bounds.size.y).magnitude;
        return new InstrumentPad
        {
            PadId = regionId,
            HitSurface = strikeSurface,
            HitBox2D = new Rect(-width * 0.5f, -height * 0.5f, width, height)
        };
    }

    /// <summary>Creates separate circular centres and annular outer leather regions for live play.</summary>
    public static bool TryCreateWithOuterRegions(Transform model, DrumHeadDefinition innerA,
        DrumHeadDefinition innerB, DrumHeadDefinition outerA, DrumHeadDefinition outerB,
        out DrumStrikeSurfaces surfaces)
    {
        surfaces = null;
        if (!model) return false;
        var definitions = new[] { innerA, innerB, outerA, outerB };
        var ids = new HashSet<string>();
        var heads = new MeshFilter[4];
        MeshFilter[] meshes = model.GetComponentsInChildren<MeshFilter>();
        for (int i = 0; i < definitions.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(definitions[i].RegionId) || !ids.Add(definitions[i].RegionId))
                return false;
            heads[i] = Array.Find(meshes, mesh => mesh.name == definitions[i].MeshName);
            if (!heads[i] || !heads[i].sharedMesh) return false;
            for (int j = 0; j < i; j++) if (heads[i] == heads[j]) return false;
        }

        InstrumentPad a = CreatePad(model, heads[0], heads[1], innerA.RegionId);
        InstrumentPad b = CreatePad(model, heads[1], heads[0], innerB.RegionId);
        InstrumentPad ringA = CreatePad(model, heads[2], heads[1], outerA.RegionId);
        InstrumentPad ringB = CreatePad(model, heads[3], heads[0], outerB.RegionId);
        SetCircularBoundary(a, PadShape.Circle, 0f);
        SetCircularBoundary(b, PadShape.Circle, 0f);
        SetCircularBoundary(ringA, PadShape.Annulus, a.OuterRadius);
        SetCircularBoundary(ringB, PadShape.Annulus, b.OuterRadius);
        surfaces = new DrumStrikeSurfaces(a, b, ringA, ringB);
        return true;
    }

    private static void SetCircularBoundary(InstrumentPad pad, PadShape shape, float innerRadius)
    {
        pad.Shape = shape;
        pad.InnerRadius = innerRadius;
        pad.OuterRadius = Mathf.Min(pad.HitBox2D.width, pad.HitBox2D.height) * .5f;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (InstrumentPad pad in Pads) DestroySurface(pad.HitSurface);
    }

    private static void DestroySurface(Transform surface)
    {
        if (!surface) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(surface.gameObject);
        else UnityEngine.Object.DestroyImmediate(surface.gameObject);
    }
}
