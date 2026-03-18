using System.Collections.Generic;
using UnityEngine;
using CesiumForUnity;
using AGXUnity;
using System.Reflection;

// 把 Cesium 瓦片在指定范围合并为 Mesh，并创建 AGX 静态三角网格地面
public class BakeCesiumToAgxTerrain : MonoBehaviour
{
    [Header("Inputs")]
    public Cesium3DTileset tileset;                // 你的 Cesium tileset
    public Transform center;                       // 锚点
    public Vector2 sizeMeters = new Vector2(150f, 100f); // X=东西, Y=南北

    public enum AnchorMode { Center, LowerLeft }
    public AnchorMode anchorMode = AnchorMode.Center;

    [Header("Output")]
    public string outputObjectName = "AGX_Terrain";
    public Transform parentForOutput;

    [ContextMenu("Bake Now")]
    public void BakeNow()
    {
        if (tileset == null)
        {
            Debug.LogError("[BakeCesiumToAgxTerrain] tileset 未指定。");
            return;
        }
        if (center == null) center = this.transform;

        // 计算查询范围（仅在 XZ 平面）
        Vector3 a = center.position;
        float halfX = sizeMeters.x * 0.5f;
        float halfZ = sizeMeters.y * 0.5f;

        Vector3 boundsCenterXZ = (anchorMode == AnchorMode.Center)
            ? new Vector3(a.x, 0f, a.z)
            : new Vector3(a.x + halfX, 0f, a.z + halfZ);

        Bounds targetXZ = new Bounds(boundsCenterXZ, new Vector3(sizeMeters.x, 1f, sizeMeters.y));

        // 收集 tileset 下的 MeshFilter
        MeshFilter[] mfs = tileset.GetComponentsInChildren<MeshFilter>(true);
        if (mfs == null || mfs.Length == 0)
        {
            Debug.LogWarning("[BakeCesiumToAgxTerrain] 未找到 MeshFilter。请确保目标区域瓦片已加载。");
            return;
        }

        var combine = new List<CombineInstance>(1024);
        foreach (var mf in mfs)
        {
            var mrLocal = mf.GetComponent<MeshRenderer>();
            if (mf.sharedMesh == null || mrLocal == null) continue;

            // 只看XZ的世界范围
            Bounds worldB = mrLocal.bounds;
            Bounds worldXZ = new Bounds(
                new Vector3(worldB.center.x, 0f, worldB.center.z),
                new Vector3(worldB.size.x, 1f, worldB.size.z)
            );
            if (!worldXZ.Intersects(targetXZ))
                continue;

            var ci = new CombineInstance
            {
                mesh = mf.sharedMesh,
                transform = mf.transform.localToWorldMatrix
            };
            combine.Add(ci);
        }

        if (combine.Count == 0)
        {
            Debug.LogWarning("[BakeCesiumToAgxTerrain] 选定范围内没有命中任何瓦片网格。");
            return;
        }

        // 合并
        Mesh bakedWorldMesh = new Mesh
        {
            indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
            name = "BakedCesiumTerrain"
        };
        bakedWorldMesh.CombineMeshes(combine.ToArray(), true, true, false);
        Mesh topMesh = BuildTopSurfaceMeshByRaycast(bakedWorldMesh, targetXZ, 1.0f); // 1m 分辨率

        // —— 生成输出物体 —— //
        GameObject go = new GameObject(outputObjectName);
        if (parentForOutput != null) go.transform.SetParent(parentForOutput, true);
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.transform.localScale = Vector3.one;

        // 可视化组件：只声明一次，后面如需改值只复用
        MeshFilter mfVis = go.AddComponent<MeshFilter>();
        mfVis.sharedMesh = topMesh;

        MeshRenderer mrVis = go.AddComponent<MeshRenderer>();
        if (mrVis.sharedMaterial == null)
            mrVis.sharedMaterial = new Material(Shader.Find("Standard"));

        // —— AGX: 静态刚体 + 三角网格形状 —— //
        var rb = go.AddComponent<AGXUnity.RigidBody>();
        rb.MotionControl = agx.RigidBody.MotionControl.STATIC;

        var agxMesh = go.AddComponent<AGXUnity.Collide.Mesh>();

        // 尝试把 Unity Mesh 绑定给 AGX Mesh（兼容不同版本，避免编译期API不匹配）
        bool assigned = TryBindUnityMeshToAgxMesh(agxMesh, topMesh);

        // 触发一次刷新，方便旧版本从 MeshFilter 自动拾取
        if (!assigned)
        {
            agxMesh.SendMessage("OnValidate", null, SendMessageOptions.DontRequireReceiver);
            agxMesh.SendMessage("Reset", null, SendMessageOptions.DontRequireReceiver);
        }

        int tris = topMesh.triangles.Length / 3;
        Debug.Log($"[BakeCesiumToAgxTerrain] 完成。合并 {combine.Count} 子网格 → {tris} 三角形。AGX绑定：{(assigned ? "直接绑定成功" : "使用自动拾取回退")}。");
    }

    // 兼容不同 AGX 版本的绑定函数：尽量不引入特定API名导致编译失败
    bool TryBindUnityMeshToAgxMesh(AGXUnity.Collide.Mesh agxMesh, Mesh unityMesh)
    {
        bool assigned = false;
        var meshType = agxMesh.GetType();

        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // 1) 公开属性 Source / Mesh
        var p = meshType.GetProperty("Source", flags);
        if (!assigned && p != null && p.CanWrite && p.PropertyType == typeof(Mesh))
        {
            p.SetValue(agxMesh, unityMesh);
            assigned = true;
        }
        p = meshType.GetProperty("Mesh", flags);
        if (!assigned && p != null && p.CanWrite && p.PropertyType == typeof(Mesh))
        {
            p.SetValue(agxMesh, unityMesh);
            assigned = true;
        }

        // 2) 公开方法 SetSource(mesh) / SetMesh(mesh)
        var m = meshType.GetMethod("SetSource", flags, null, new System.Type[] { typeof(Mesh) }, null);
        if (!assigned && m != null) { m.Invoke(agxMesh, new object[] { unityMesh }); assigned = true; }
        m = meshType.GetMethod("SetMesh", flags, null, new System.Type[] { typeof(Mesh) }, null);
        if (!assigned && m != null) { m.Invoke(agxMesh, new object[] { unityMesh }); assigned = true; }

        // 3) 私有序列化字段（通常叫 m_Source/m_mesh）
        if (!assigned)
        {
            foreach (var f in meshType.GetFields(flags))
            {
                if (f.FieldType == typeof(Mesh))
                {
                    f.SetValue(agxMesh, unityMesh);
                    assigned = true;
                    break;
                }
            }
        }

        // 4) 旧接口：SourceObject/SourceObjects（从同节点 MeshFilter 自动拾取）
        if (!assigned)
        {
            var po = meshType.GetProperty("SourceObject", flags);
            if (po != null && po.CanWrite && po.PropertyType == typeof(GameObject))
            {
                po.SetValue(agxMesh, agxMesh.gameObject);
                assigned = true;
            }
        }
        if (!assigned)
        {
            var pos = meshType.GetProperty("SourceObjects", flags);
            if (pos != null && pos.CanWrite)
            {
                var listType = pos.PropertyType; // IList<GameObject> 等
                var list = System.Activator.CreateInstance(listType);
                var add = listType.GetMethod("Add");
                if (add != null) add.Invoke(list, new object[] { agxMesh.gameObject });
                pos.SetValue(agxMesh, list);
                assigned = true;
            }
        }

        return assigned;
    }

    Mesh BuildTopSurfaceMeshFromTriangleSoup(
    Mesh sourceMesh,
    Bounds xzBounds,
    float cellSize // 例如 1.0f => 1m 网格
)
    {
        int nx = Mathf.Max(2, Mathf.RoundToInt(xzBounds.size.x / cellSize) + 1);
        int nz = Mathf.Max(2, Mathf.RoundToInt(xzBounds.size.z / cellSize) + 1);

        // 高度初始化为极小
        float[,] height = new float[nx, nz];
        for (int i = 0; i < nx; ++i)
            for (int k = 0; k < nz; ++k)
                height[i, k] = float.NegativeInfinity;

        // 读源网格顶点/索引（世界坐标）
        var verts = sourceMesh.vertices;
        var tris = sourceMesh.triangles;

        // 为了安全，计算一个简单的三角包围盒 -> 栅格更新（取最高y）
        for (int t = 0; t < tris.Length; t += 3)
        {
            Vector3 a = verts[tris[t + 0]];
            Vector3 b = verts[tris[t + 1]];
            Vector3 c = verts[tris[t + 2]];

            // 三角形的XZ包围盒映射到网格索引范围
            float minx = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
            float maxx = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minz = Mathf.Min(a.z, Mathf.Min(b.z, c.z));
            float maxz = Mathf.Max(a.z, Mathf.Max(b.z, c.z));

            int ix0 = Mathf.Clamp(Mathf.FloorToInt((minx - (xzBounds.center.x - 0.5f * xzBounds.size.x)) / cellSize), 0, nx - 1);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt((maxx - (xzBounds.center.x - 0.5f * xzBounds.size.x)) / cellSize), 0, nx - 1);
            int iz0 = Mathf.Clamp(Mathf.FloorToInt((minz - (xzBounds.center.z - 0.5f * xzBounds.size.z)) / cellSize), 0, nz - 1);
            int iz1 = Mathf.Clamp(Mathf.CeilToInt((maxz - (xzBounds.center.z - 0.5f * xzBounds.size.z)) / cellSize), 0, nz - 1);

            // 对包围盒内的栅格点，计算其在三角形上的插值高度（仅当投影点在三角形内部）
            for (int ix = ix0; ix <= ix1; ++ix)
            {
                float x = (xzBounds.center.x - 0.5f * xzBounds.size.x) + ix * cellSize;
                for (int iz = iz0; iz <= iz1; ++iz)
                {
                    float z = (xzBounds.center.z - 0.5f * xzBounds.size.z) + iz * cellSize;

                    // 点在三角形投影内？用重心坐标判断
                    Vector2 p = new Vector2(x, z);
                    Vector2 a2 = new Vector2(a.x, a.z);
                    Vector2 b2 = new Vector2(b.x, b.z);
                    Vector2 c2 = new Vector2(c.x, c.z);

                    float denom = (b2.y - c2.y) * (a2.x - c2.x) + (c2.x - b2.x) * (a2.y - c2.y);
                    if (Mathf.Abs(denom) < 1e-6f) continue;

                    float w1 = ((b2.y - c2.y) * (p.x - c2.x) + (c2.x - b2.x) * (p.y - c2.y)) / denom;
                    float w2 = ((c2.y - a2.y) * (p.x - c2.x) + (a2.x - c2.x) * (p.y - c2.y)) / denom;
                    float w3 = 1.0f - w1 - w2;

                    if (w1 >= -1e-4f && w2 >= -1e-4f && w3 >= -1e-4f)
                    {
                        float y = w1 * a.y + w2 * b.y + w3 * c.y; // 插值高度
                        if (y > height[ix, iz]) height[ix, iz] = y;
                    }
                }
            }
        }

        // 把未命中的栅格用邻域插值/平滑一下（简单起见，向下取邻近最大值）
        for (int it = 0; it < 2; ++it)
        {
            for (int ix = 0; ix < nx; ++ix)
                for (int iz = 0; iz < nz; ++iz)
                    if (float.IsNegativeInfinity(height[ix, iz]))
                    {
                        float best = float.NegativeInfinity;
                        for (int dx = -1; dx <= 1; ++dx)
                            for (int dz = -1; dz <= 1; ++dz)
                            {
                                int jx = ix + dx, jz = iz + dz;
                                if (jx < 0 || jx >= nx || jz < 0 || jz >= nz) continue;
                                best = Mathf.Max(best, height[jx, jz]);
                            }
                        if (!float.IsNegativeInfinity(best)) height[ix, iz] = best;
                    }
        }

        // 生成规则网格（只顶面，双三角/格子）
        var vList = new List<Vector3>(nx * nz);
        var uvList = new List<Vector2>(nx * nz);
        for (int iz = 0; iz < nz; ++iz)
        {
            float z = (xzBounds.center.z - 0.5f * xzBounds.size.z) + iz * cellSize;
            for (int ix = 0; ix < nx; ++ix)
            {
                float x = (xzBounds.center.x - 0.5f * xzBounds.size.x) + ix * cellSize;
                float y = float.IsNegativeInfinity(height[ix, iz]) ? xzBounds.center.y : height[ix, iz];
                vList.Add(new Vector3(x, y, z));
                uvList.Add(new Vector2(ix / (nx - 1f), iz / (nz - 1f)));
            }
        }

        var idx = new List<int>((nx - 1) * (nz - 1) * 6);
        for (int iz = 0; iz < nz - 1; ++iz)
        {
            for (int ix = 0; ix < nx - 1; ++ix)
            {
                int i0 = iz * nx + ix;
                int i1 = i0 + 1;
                int i2 = i0 + nx;
                int i3 = i2 + 1;
                // 两个三角形
                idx.Add(i0); idx.Add(i2); idx.Add(i1);
                idx.Add(i1); idx.Add(i2); idx.Add(i3);
            }
        }

        Mesh top = new Mesh();
        top.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        top.SetVertices(vList);
        top.SetUVs(0, uvList);
        top.SetTriangles(idx, 0);
        top.RecalculateNormals();
        top.RecalculateBounds();
        top.name = "BakedTopSurface";
        return top;
    }

    // 把任意三角网格在给定 XZ 矩形范围内，用射线采样成 2.5D 顶面网格
    Mesh BuildTopSurfaceMeshByRaycast(Mesh sourceMesh, Bounds xzBounds, float cellSize, float rayTopOffset = 200f, float rayLength = 1000f)
    {
        // 临时碰撞体（只在本函数里用）
        var temp = new GameObject("TEMP_RaycastCollider");
        var mc = temp.AddComponent<MeshCollider>();
        mc.sharedMesh = sourceMesh;
        mc.convex = false; // 必须非凸才能容纳大三角网格
        temp.transform.position = Vector3.zero;
        temp.layer = LayerMask.NameToLayer("Default"); // 用默认层

        int nx = Mathf.Max(2, Mathf.RoundToInt(xzBounds.size.x / cellSize) + 1);
        int nz = Mathf.Max(2, Mathf.RoundToInt(xzBounds.size.z / cellSize) + 1);
        float x0 = xzBounds.center.x - 0.5f * xzBounds.size.x;
        float z0 = xzBounds.center.z - 0.5f * xzBounds.size.z;

        var vList = new List<Vector3>(nx * nz);
        var uvList = new List<Vector2>(nx * nz);

        // 逐格采样
        for (int iz = 0; iz < nz; ++iz)
        {
            float z = z0 + iz * cellSize;
            for (int ix = 0; ix < nx; ++ix)
            {
                float x = x0 + ix * cellSize;

                // 从上往下打多重射线，取最高命中点
                Vector3 origin = new Vector3(x, xzBounds.center.y + rayTopOffset, z);
                Ray ray = new Ray(origin, Vector3.down);
                var hits = Physics.RaycastAll(ray, rayLength, ~0, QueryTriggerInteraction.Ignore);

                float bestY = float.NegativeInfinity;
                for (int h = 0; h < hits.Length; ++h)
                {
                    if (hits[h].collider == mc)
                    {
                        bestY = Mathf.Max(bestY, hits[h].point.y);
                    }
                }

                // 没命中就用中心高度兜底（极少发生）
                if (float.IsNegativeInfinity(bestY))
                    bestY = xzBounds.center.y;

                vList.Add(new Vector3(x, bestY, z));
                uvList.Add(new Vector2(ix / (nx - 1f), iz / (nz - 1f)));
            }
        }

        // 生成规则网格（三角带）
        var idx = new List<int>((nx - 1) * (nz - 1) * 6);
        for (int iz = 0; iz < nz - 1; ++iz)
        {
            for (int ix = 0; ix < nx - 1; ++ix)
            {
                int i0 = iz * nx + ix;
                int i1 = i0 + 1;
                int i2 = i0 + nx;
                int i3 = i2 + 1;
                idx.Add(i0); idx.Add(i2); idx.Add(i1);
                idx.Add(i1); idx.Add(i2); idx.Add(i3);
            }
        }

        Mesh top = new Mesh();
        top.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        top.SetVertices(vList);
        top.SetUVs(0, uvList);
        top.SetTriangles(idx, 0);
        top.RecalculateNormals();
        top.RecalculateBounds();
        top.name = "BakedTopSurface_Raycast";

        // 清理临时物体
        GameObject.DestroyImmediate(temp);

        return top;
    }


}
// 把任意三角网格在给定XZ矩形范围内重采样成规则高度网格（只取最高点），再生成干净的顶面网格


#if UNITY_EDITOR
[UnityEditor.CustomEditor(typeof(BakeCesiumToAgxTerrain))]
public class BakeCesiumToAgxTerrainEditor : UnityEditor.Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var t = (BakeCesiumToAgxTerrain)target;

        if (UnityEngine.GUILayout.Button("Bake Now"))
            t.BakeNow();

        UnityEditor.EditorGUILayout.HelpBox(
            "确保目标区域瓦片已加载到视野，再点击 Bake。",
            UnityEditor.MessageType.Info
        );
    }
}
#endif

