using System;
using UnityEngine;
using UnityEngine.UI;

/// Renders the marker-relative model into the same pixel space as the raw camera image.
public sealed class MarkerInstrumentImage : MaskableGraphic
{
    private const int ModelLayer = 31;
    private Camera projection;
    private GameObject prefab, model;
    private RenderTexture target;
    private Vector3 baseCenter;
    private Vector3 localHeadCenter;
    internal PlayContextSnapshot Snapshot(long version, Guid session, InstrumentType instrument)
    {
        if (model == null || !model.activeInHierarchy || model.transform.parent == null) return null;
        return new PlayContextSnapshot(version, session, instrument, model.transform,
            model.transform.TransformPoint(localHeadCenter), intrinsics, distortion);
    }
    private float headAxisSign;
    private Vector4 intrinsics;
    private float[] distortion;
    public override Texture mainTexture => target;

    internal static MarkerInstrumentImage Create(RectTransform image, GameObject prefab, Camera projection)
    {
        var go = new GameObject("MarkerInstrument", typeof(RectTransform), typeof(CanvasRenderer),
            typeof(MarkerInstrumentImage));
        var overlay = go.GetComponent<MarkerInstrumentImage>();
        var rect = overlay.rectTransform;
        rect.SetParent(image, false);
        rect.SetAsFirstSibling(); // Keep the debug axes above the model.
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        overlay.prefab = prefab;
        overlay.projection = projection;
        overlay.raycastTarget = false;
        overlay.enabled = false;
        return overlay;
    }

    internal void SetPrefab(GameObject value)
    {
        if (prefab == value) return;
        Present(null);
        if (model != null) Destroy(model);
        model = null;
        prefab = value;
    }

    internal void Present(LiveMarkerAxes.Observation pose)
    {
        if (pose == null || prefab == null)
        {
            if (model != null) model.SetActive(false);
            enabled = false;
            return;
        }
        if (model == null && !InitializeModel()) return;
        if (target == null) InitializeProjection(pose);
        Vector3 up = pose.TableNormal.normalized;
        Vector3 right = pose.HeadDirection * headAxisSign;
        Quaternion rotation = Quaternion.LookRotation(Vector3.Cross(right, up), up);
        model.transform.localRotation = rotation;
        // The bottom centre of the prefab lies on the marker's table plane.
        model.transform.localPosition = pose.Origin - rotation * baseCenter;
        model.SetActive(true);
        projection.Render();
        enabled = true;
    }

    private bool InitializeModel()
    {
        model = Instantiate(prefab, Vector3.zero, Quaternion.identity);
        foreach (var child in model.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = ModelLayer;
        var meshes = model.GetComponentsInChildren<MeshRenderer>();
        var headA = Array.Find(meshes, r => r.name == "Head_A_Inner");
        var headB = Array.Find(meshes, r => r.name == "Head_B_Inner");
        if (headA == null || headB == null)
        {
            Debug.LogWarning($"{prefab.name} requires both inner drum head meshes for marker placement.", this);
            SetPrefab(null);
            return false;
        }

        Bounds bounds = meshes[0].bounds;
        foreach (var mesh in meshes) bounds.Encapsulate(mesh.bounds);
        baseCenter = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        localHeadCenter = model.transform.InverseTransformPoint((headA.bounds.center + headB.bounds.center) * .5f);
        headAxisSign = Mathf.Sign(headA.bounds.center.x - headB.bounds.center.x);
        model.transform.SetParent(projection.transform, false);
        return true;
    }

    private void InitializeProjection(LiveMarkerAxes.Observation pose)
    {
        int width = pose.FrameSize.x, height = pose.FrameSize.y;
        intrinsics = pose.Intrinsics; // fx, fy, cx, cy in top-left-origin source pixels.
        distortion = pose.Distortion;
        target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        target.Create();
        projection.targetTexture = target;
        float n = projection.nearClipPlane;
        float cx = intrinsics.z + .5f, cy = intrinsics.w + .5f;
        projection.projectionMatrix = Matrix4x4.Frustum(-cx * n / intrinsics.x,
            (width - cx) * n / intrinsics.x, -(height - cy) * n / intrinsics.y,
            cy * n / intrinsics.y, n, projection.farClipPlane);
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (target == null) return;
        int width = target.width, height = target.height;
        // Warp the undistorted rendered image to match the stream's lens distortion.
        const int columns = 32, rows = 18;
        Rect rect = rectTransform.rect;
        for (int row = 0; row <= rows; row++)
        for (int col = 0; col <= columns; col++)
        {
            Vector2 uv = new Vector2((float)col / columns, (float)row / rows);
            float cx = intrinsics.z + .5f, cy = intrinsics.w + .5f;
            float x = (uv.x * width - cx) / intrinsics.x;
            float y = ((1 - uv.y) * height - cy) / intrinsics.y;
            float r2 = x * x + y * y;
            float radial = 1 + r2 * (distortion[0] + r2 * (distortion[1] + r2 * distortion[4]));
            float dx = x * radial + 2 * distortion[2] * x * y + distortion[3] * (r2 + 2 * x * x);
            float dy = y * radial + distortion[2] * (r2 + 2 * y * y) + 2 * distortion[3] * x * y;
            var mapped = new Vector2((dx * intrinsics.x + cx) / width, 1 - (dy * intrinsics.y + cy) / height);
            mesh.AddVert(Rect.NormalizedToPoint(rect, mapped), Color.white, uv);
            if (row == 0 || col == 0) continue;
            int i = row * (columns + 1) + col;
            mesh.AddTriangle(i - columns - 2, i - 1, i);
            mesh.AddTriangle(i - columns - 2, i, i - columns - 1);
        }
    }

    protected override void OnDestroy()
    {
        if (model != null) Destroy(model);
        if (target != null)
        {
            if (projection != null && projection.targetTexture == target)
            {
                projection.targetTexture = null;
                projection.ResetProjectionMatrix();
            }
            target.Release();
            Destroy(target);
        }
        base.OnDestroy();
    }
}
