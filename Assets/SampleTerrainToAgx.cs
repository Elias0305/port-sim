using System.Collections.Generic;
using UnityEngine;

// 需要 AGX
using AGXUnity;
using System.Reflection;

public class SampleTerrainToAgx : MonoBehaviour
{
    [Header("区域设置（x=东西, z=南北, y=高度）")]
    public Transform anchor;               // 锚点。Center 模式=几何中心；LowerLeft=左下(西南)角
    public Vector2 sizeMeters = new Vector2(150f, 100f);
    public enum AnchorMode { Center, LowerLeft }
    public AnchorMode anchorMode = AnchorMode.Center;

    [Header("采样网格")]
    public float cellSize = 1.0f;          // 网格分辨率（米）
    public float rayTopOffset = 100f;      // 从锚点高度往上多少米发射
    public float rayLength = 150f;         // 射线长度（向下）
    public LayerMask hitMask = ~0;         // 命中层（默认全部）
    public bool drawGizmos = false;

    [Header("输出")]
    public string outputName = "AGX_Terrain_Sampled";
    public Transform parentForOutput;
    public Material previewMaterial;       // 可视化材质（可不填）

    [Header("可选：把每个格子填充成立柱（障碍）")]
    public bool alsoBuildColumns = false;
    public float baseFillHeight = 0f;      // 立柱从此高度开始往上填（通常是区域最低海拔或0）
    public float columnShrink = 0.9f;      // 立柱横向缩一点，避免相互重叠

    [ContextMenu("Bake (Raycast → AGX Mesh)")]
    public void Bake()
    {
        if (anchor == null) anchor = transform;

        // 1) 计算采样矩形在世界坐标中的“中心”和 Bounds
        float halfX = sizeMeters.x * 0.5f, halfZ = sizeMeters.y * 0.5f;
        Vector3 a = anchor.position;

        Vector3 centerWorld = (anchorMode == AnchorMode.Center)
            ? new Vector3(a.x, a.y, a.z)
            : new Vector3(a.x + halfX, a.y, a.z + halfZ);

        Bounds area = new Bounds(centerWorld, new Vector3(sizeMeters.x, 1f, sizeMeters.y));

        // 2) 射线采样（取最高命中点）
        int nx = Mathf.Max(2, Mathf.RoundToInt(sizeMeters.x / cellSize) + 1);
        int nz = Mathf.Max(2, Mathf.RoundToInt(sizeMeters.y / cellSize) + 1);

        float x0 = centerWorld.x - halfX;
        float z0 = centerWorld.z - halfZ;

        // 采样高度表
        float[,] H = new float[nx, nz];

        for (int iz = 0; iz < nz; ++iz)
        {
            float z = z0 + iz * cellSize;
            for (int ix = 0; ix < nx; ++ix)
            {
                float x = x0 + ix * cellSize;

                Vector3 origin = new Vector3(x, centerWorld.y + rayTopOffset, z);
                Ray ray = new Ray(origin, Vector3.down);
                var hits = Physics.RaycastAll(ray, rayLength, hitMask, QueryTriggerInteraction.Ignore);

                float bestY = float.NegativeInfinity;
                for (int h = 0; h < hits.Length; ++h)
                    bestY = Mathf.Max(bestY, hits[h].point.y);

                // 没命中就兜底为锚点高度（你也可以改成 baseFillHeight）
                if (float.IsNegativeInfinity(bestY))
                    bestY = centerWorld.y;

                H[ix, iz] = bestY;
            }
        }

        // 3) 构建规则网格（2.5D 顶面）
        Mesh topMesh = BuildGridMesh(H, x0, z0, cellSize);
        // 让网格以 centerWorld 为枢轴（局部坐标以(0,0,0)为中心）
        topMesh = RecenterMeshToPivot(topMesh, centerWorld);

        // 4) 生成输出物体（带可视化 + AGX 静态刚体 + 网格形状）
        GameObject go = new GameObject(outputName);
        if (parentForOutput) go.transform.SetParent(parentForOutput, true);
        go.transform.position = centerWorld;
        go.transform.rotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = topMesh;
        var mr = go.AddComponent<MeshRenderer>();
        if (previewMaterial != null) mr.sharedMaterial = previewMaterial;
        // === 新增：把高度表写入 TerrainHeightProvider ===
        var thp = go.GetComponent<TerrainHeightProvider>();
        if (thp == null) thp = go.AddComponent<TerrainHeightProvider>();
        thp.SetData(H, x0, z0, cellSize);
        // 可选：把这块地面放到 Ground 层，便于你后续 Raycast 过滤
        go.layer = LayerMask.NameToLayer("Ground");
        var rb = go.AddComponent<AGXUnity.RigidBody>();
        rb.MotionControl = agx.RigidBody.MotionControl.STATIC;

        var agxMesh = go.AddComponent<AGXUnity.Collide.Mesh>();
        BindUnityMeshToAgxMesh(agxMesh, topMesh); // 兼容不同 AGX 版本的绑定

        // 5) 可选：把每个格子变成立柱“填充物”（障碍）
        if (alsoBuildColumns)
            BuildColumns(H, x0, z0, cellSize, baseFillHeight, go.transform);

        Debug.Log($"[SampleTerrainToAgx] Done. {nx}x{nz} samples, triangles: {topMesh.triangles.Length / 3}");
    }

    // —— 生成规则网格（三角双面朝上） —— //
    Mesh BuildGridMesh(float[,] H, float x0, float z0, float cs)
    {
        int nx = H.GetLength(0);
        int nz = H.GetLength(1);

        var verts = new List<Vector3>(nx * nz);
        var uvs = new List<Vector2>(nx * nz);
        for (int iz = 0; iz < nz; ++iz)
        {
            float z = z0 + iz * cs;
            for (int ix = 0; ix < nx; ++ix)
            {
                float x = x0 + ix * cs;
                float y = H[ix, iz];
                verts.Add(new Vector3(x, y, z));
                uvs.Add(new Vector2(ix / Mathf.Max(1f, nx - 1f), iz / Mathf.Max(1f, nz - 1f)));
            }
        }

        var idx = new List<int>((nx - 1) * (nz - 1) * 6);
        for (int iz = 0; iz < nz - 1; ++iz)
            for (int ix = 0; ix < nx - 1; ++ix)
            {
                int i0 = iz * nx + ix;
                int i1 = i0 + 1;
                int i2 = i0 + nx;
                int i3 = i2 + 1;
                idx.Add(i0); idx.Add(i2); idx.Add(i1);
                idx.Add(i1); idx.Add(i2); idx.Add(i3);
            }

        var m = new Mesh();
        m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.SetVertices(verts);
        m.SetUVs(0, uvs);
        m.SetTriangles(idx, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        m.name = "RaycastTopSurface";
        return m;
    }

    // —— 把世界坐标网格改为以pivot为原点的局部网格 —— //
    Mesh RecenterMeshToPivot(Mesh worldMesh, Vector3 pivotWorld)
    {
        var v = worldMesh.vertices;
        for (int i = 0; i < v.Length; ++i) v[i] -= pivotWorld;
        var m = new Mesh();
        m.indexFormat = worldMesh.indexFormat;
        m.vertices = v;
        m.triangles = worldMesh.triangles;
        m.uv = worldMesh.uv;
        m.RecalculateNormals();
        m.RecalculateBounds();
        m.name = worldMesh.name + "_Recentered";
        return m;
    }

    // —— 兼容不同 AGX 版本：把 Unity Mesh 绑定到 AGX Collide.Mesh —— //
    void BindUnityMeshToAgxMesh(AGXUnity.Collide.Mesh agxMesh, Mesh unityMesh)
    {
        var t = agxMesh.GetType();
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // 尝试属性 Source/Mesh
        var p = t.GetProperty("Source", flags);
        if (p != null && p.CanWrite && p.PropertyType == typeof(Mesh)) { p.SetValue(agxMesh, unityMesh); return; }
        p = t.GetProperty("Mesh", flags);
        if (p != null && p.CanWrite && p.PropertyType == typeof(Mesh)) { p.SetValue(agxMesh, unityMesh); return; }

        // 方法 SetSource/SetMesh
        var m = t.GetMethod("SetSource", flags, null, new[] { typeof(Mesh) }, null);
        if (m != null) { m.Invoke(agxMesh, new object[] { unityMesh }); return; }
        m = t.GetMethod("SetMesh", flags, null, new[] { typeof(Mesh) }, null);
        if (m != null) { m.Invoke(agxMesh, new object[] { unityMesh }); return; }

        // 私有字段（通常叫 m_Source/m_mesh）
        foreach (var f in t.GetFields(flags))
            if (f.FieldType == typeof(Mesh)) { f.SetValue(agxMesh, unityMesh); return; }

        // 退化：让它从同节点 MeshFilter 自动拾取
        agxMesh.SendMessage("OnValidate", null, SendMessageOptions.DontRequireReceiver);
        agxMesh.SendMessage("Reset", null, SendMessageOptions.DontRequireReceiver);
    }

    // —— 可选：按采样高度把每个格子填成立柱（静态刚体 Box） —— //
    void BuildColumns(float[,] H, float x0, float z0, float cs, float baseY, Transform parent)
    {
        int nx = H.GetLength(0), nz = H.GetLength(1);
        float side = cs * Mathf.Clamp01(columnShrink);

        for (int iz = 0; iz < nz - 1; ++iz)    // 列数比顶点少 1
            for (int ix = 0; ix < nx - 1; ++ix)
            {
                // 用四个顶点的平均高度代表该格子的高度
                float h = (H[ix, iz] + H[ix + 1, iz] + H[ix, iz + 1] + H[ix + 1, iz + 1]) * 0.25f;
                float height = Mathf.Max(0.01f, h - baseY);
                Vector3 center = new Vector3(x0 + (ix + 0.5f) * cs, baseY + height * 0.5f, z0 + (iz + 0.5f) * cs);

                var boxGo = new GameObject($"Col_{ix}_{iz}");
                boxGo.transform.SetParent(parent, true);
                boxGo.transform.position = center;
                boxGo.transform.rotation = Quaternion.identity;
                boxGo.transform.localScale = Vector3.one;

                var rb = boxGo.AddComponent<AGXUnity.RigidBody>();
                rb.MotionControl = agx.RigidBody.MotionControl.STATIC;

                var shape = boxGo.AddComponent<AGXUnity.Collide.Box>();
                shape.HalfExtents = new Vector3(side * 0.5f, height * 0.5f, side * 0.5f);
            }
    }

    // —— 可视化采样点（可开关） —— //
    void OnDrawGizmosSelected()
    {
        if (!drawGizmos || anchor == null) return;
        float halfX = sizeMeters.x * 0.5f, halfZ = sizeMeters.y * 0.5f;
        Vector3 a = anchor.position;
        Vector3 centerWorld = (anchorMode == AnchorMode.Center)
            ? new Vector3(a.x, a.y, a.z)
            : new Vector3(a.x + halfX, a.y, a.z + halfZ);

        Gizmos.color = Color.cyan;
        Gizmos.DrawWireCube(centerWorld, new Vector3(sizeMeters.x, 0.2f, sizeMeters.y));
        Gizmos.color = Color.yellow;
        int nx = Mathf.Max(2, Mathf.RoundToInt(sizeMeters.x / cellSize) + 1);
        int nz = Mathf.Max(2, Mathf.RoundToInt(sizeMeters.y / cellSize) + 1);
        float x0 = centerWorld.x - halfX, z0 = centerWorld.z - halfZ;
        for (int iz = 0; iz < nz; iz++)
        {
            float z = z0 + iz * cellSize;
            for (int ix = 0; ix < nx; ix++)
            {
                float x = x0 + ix * cellSize;
                Vector3 o = new Vector3(x, centerWorld.y + rayTopOffset, z);
                Gizmos.DrawLine(o, o + Vector3.down * rayLength);
            }
        }
    }
}

#if UNITY_EDITOR
[UnityEditor.CustomEditor(typeof(SampleTerrainToAgx))]
public class SampleTerrainToAgxEditor : UnityEditor.Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var t = (SampleTerrainToAgx)target;
        UnityEditor.EditorGUILayout.Space();

        if (UnityEngine.GUILayout.Button("Bake (Raycast → AGX Mesh)", UnityEngine.GUILayout.Height(32)))
        {
            t.Bake();
        }

        using (new UnityEditor.EditorGUILayout.HorizontalScope())
        {
            if (UnityEngine.GUILayout.Button("Bake + Columns", UnityEngine.GUILayout.Height(24)))
            {
                t.alsoBuildColumns = true;
                t.Bake();
            }
            if (UnityEngine.GUILayout.Button("Columns Only", UnityEngine.GUILayout.Height(24)))
            {
                t.alsoBuildColumns = true;
                t.Bake();
            }
        }

        UnityEditor.EditorGUILayout.HelpBox(
            "Anchor 设为中心或左下角；Size 为米制尺寸；RayTopOffset/Length 控制射线；勾 alsoBuildColumns 生成填充立柱。",
            UnityEditor.MessageType.Info
        );
    }
}

public static class SampleTerrainToAgxMenu
{
    [UnityEditor.MenuItem("Tools/AGX/Bake Raycast → AGX Mesh (Selected)")]
    static void BakeSelected()
    {
        foreach (var comp in UnityEditor.Selection.GetFiltered<SampleTerrainToAgx>(UnityEditor.SelectionMode.Editable))
            comp.Bake();
    }
}
#endif
