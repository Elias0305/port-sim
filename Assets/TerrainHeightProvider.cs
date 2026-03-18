using UnityEngine;
using MyGame;
/// 把烘焙得到的地形高度表存到这个组件上，并提供“给定(x,z)取地面Y”的接口
[DisallowMultipleComponent]
public class TerrainHeightProvider : MonoBehaviour
{
    [Header("Grid")]
    public Vector2 originXZ;       // 网格左下角（世界坐标, x=东西, z=南北）
    public float cellSize = 1.0f;  // 栅格间距(米)
    public int nx;                 // x 方向采样点数
    public int nz;                 // z 方向采样点数

    [Tooltip("按行主序( x 最快 )存储的高度数组，长度=nx*nz")]
    public float[] heights;        // 可序列化，随场景保存

    public const float NoData = float.NegativeInfinity;

    /// 用烘焙数据初始化
    public void SetData(float[,] H, float x0, float z0, float cs)
    {
        nx = H.GetLength(0);
        nz = H.GetLength(1);
        originXZ = new Vector2(x0, z0);
        cellSize = cs;
        heights = new float[nx * nz];
        int k = 0;
        for (int iz = 0; iz < nz; ++iz)
            for (int ix = 0; ix < nx; ++ix)
                heights[k++] = H[ix, iz];
    }

    /// 采样：给定世界坐标(x,z)，做双线性插值得到地面高度；越界返回 NoData
    public float SampleY(float x, float z)
    {
        if (heights == null || heights.Length == 0 || nx < 2 || nz < 2) return NoData;

        float fx = (x - originXZ.x) / cellSize;
        float fz = (z - originXZ.y) / cellSize;

        int ix = Mathf.FloorToInt(fx);
        int iz = Mathf.FloorToInt(fz);
        if (ix < 0 || iz < 0 || ix >= nx - 1 || iz >= nz - 1) return NoData;

        float tx = fx - ix;
        float tz = fz - iz;

        float h00 = heights[iz * nx + ix];
        float h10 = heights[iz * nx + (ix + 1)];
        float h01 = heights[(iz + 1) * nx + ix];
        float h11 = heights[(iz + 1) * nx + (ix + 1)];

        // 双线性插值
        float hx0 = Mathf.Lerp(h00, h10, tx);
        float hx1 = Mathf.Lerp(h01, h11, tx);
        return Mathf.Lerp(hx0, hx1, tz);
    }

    /// 调试：画网格边界
    void OnDrawGizmosSelected()
    {
        if (nx < 2 || nz < 2) return;
        Gizmos.color = new Color(0, 0.8f, 1, 0.3f);
        Vector3 a = new Vector3(originXZ.x, 0, originXZ.y);
        Vector3 b = a + new Vector3((nx - 1) * cellSize, 0, 0);
        Vector3 c = a + new Vector3((nx - 1) * cellSize, 0, (nz - 1) * cellSize);
        Vector3 d = a + new Vector3(0, 0, (nz - 1) * cellSize);
        Gizmos.DrawLine(a, b); Gizmos.DrawLine(b, c); Gizmos.DrawLine(c, d); Gizmos.DrawLine(d, a);
    }
}
