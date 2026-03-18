using UnityEngine;
using System.Collections.Generic;
using MyGame; // 我们之前定义 GridMap, Node, PathPlanner 的命名空间

/// <summary>
/// 这个 MonoBehaviour 用于实时调试网格参数，并在 Scene 视图中可视化网格和规划出的路径。
/// Inspector 中可以调节所有与网格有关的参数，还会显示障碍物检测射线。
/// </summary>
public class GridDebugger : MonoBehaviour
{
    [Header("Grid Settings")]
    [Tooltip("X方向单元格数（例如 100）")]
    public int gridWidth = 100;

    [Tooltip("Z方向单元格数（例如 100）")]
    public int gridHeight = 100;

    [Tooltip("每个单元的尺寸（米）")]
    public float cellSize = 4f;

    [Tooltip("网格左下角的世界坐标（origin）")]
    public Vector2 gridOrigin = new Vector2(-200f, -200f);

    [Header("Obstacle Detection Settings")]
    [Tooltip("基准地面高度（例如 -39）")]
    public float baseHeight = -39f;

    [Tooltip("容差高度，超过 (baseHeight + tolerance) 视为障碍")]
    public float obstacleTolerance = 0.5f;
    [Tooltip("用于障碍物检测的 LayerMask")]
    public LayerMask obstacleLayerMask;

    [Tooltip("射线检测的起始高度")]
    public float raycastStartHeight = 100f;

    [Tooltip("射线检测的最大距离（米）")]
    public float raycastDistance = 200f;

    [Header("Path Planning (Optional)")]
    [Tooltip("启用后使用 A* 算法规划路径并显示")]
    public bool showPlannedPath = true;

    [Tooltip("路径规划的起点（世界坐标）")]
    public Vector2 startWorldPosition;

    [Tooltip("路径规划的终点（世界坐标）")]
    public Vector2 targetWorldPosition;

    [Header("Visualization Settings")]
    [Tooltip("Gizmos 绘制网格的高度（Y 轴）")]
    public float gridDrawY = 0.5f;

    // GridMap 实例（根据 Inspector 参数创建）
    private GridMap grid;

    // 规划路径（世界坐标方式的路径点列表）
    private List<Vector2> plannedPath = new List<Vector2>();
    /*
    void Awake()
    {
        CreateGrid(); // 在运行时也更新一次
    }
    */
    private void OnValidate()
    {
        CreateGrid(); // 在编辑器参数变动时更新
    }
    

    // 根据 Inspector 参数创建并更新网格，并进行路径规划（如果启用）
    private void CreateGrid()
    {
        grid = new GridMap(gridWidth, gridHeight, cellSize, gridOrigin);
        grid.UpdateWalkableStatusByHeight(baseHeight, obstacleTolerance);
        if (showPlannedPath)
        {
            // plannedPath = HybridPathPlanner.PlanPath(startPos, startHeading, destination2D, 5f, 10f, maxSteerAngle);
        }
    }

    private void OnDrawGizmos()
    {
        // 若 grid 为空，则创建
        if (grid == null)
        {
            CreateGrid();
        }
        /*
        // 绘制网格单元
        for (int x = 0; x < grid.width; x++)
        {
            for (int y = 0; y < grid.height; y++)
            {
                Vector2 cellCenter = grid.GridToWorld(new Vector2Int(x, y));
                Vector3 pos = new Vector3(cellCenter.x, gridDrawY, cellCenter.y);
                Gizmos.color = grid.nodes[x, y].walkable ? Color.green : Color.red;
                Gizmos.DrawCube(pos, new Vector3(cellSize * 0.9f, 0.2f, cellSize * 0.9f));
            }
        }

        // 绘制网格线
        Gizmos.color = Color.black;
        for (int x = 0; x <= grid.width; x++)
        {
            Vector3 start = new Vector3(gridOrigin.x + x * cellSize, gridDrawY, gridOrigin.y);
            Vector3 end = new Vector3(gridOrigin.x + x * cellSize, gridDrawY, gridOrigin.y + grid.height * cellSize);
            Gizmos.DrawLine(start, end);
        }
        for (int y = 0; y <= grid.height; y++)
        {
            Vector3 start = new Vector3(gridOrigin.x, gridDrawY, gridOrigin.y + y * cellSize);
            Vector3 end = new Vector3(gridOrigin.x + grid.width * cellSize, gridDrawY, gridOrigin.y + y * cellSize);
            Gizmos.DrawLine(start, end);
        }
        */
        // 绘制规划路径
        if (showPlannedPath && plannedPath != null && plannedPath.Count > 0)
        {
            Gizmos.color = Color.blue;
            for (int i = 0; i < plannedPath.Count - 1; i++)
            {
                Vector3 p1 = new Vector3(plannedPath[i].x, gridDrawY, plannedPath[i].y);
                Vector3 p2 = new Vector3(plannedPath[i + 1].x, gridDrawY, plannedPath[i + 1].y);
                Gizmos.DrawLine(p1, p2);
            }
        }
        /*
        // 绘制障碍检测的射线
        // 为了避免对全网格每个单元都进行 Raycast (可能过多)，你可以选择只绘制每隔一定间隔的单元的检测射线
        int step = Mathf.Max(1, grid.width / 20); // 每 step 个单元检测一次，调节此值看情况
        for (int x = 0; x < grid.width; x += step)
        {
            for (int y = 0; y < grid.height; y += step)
            {
                Vector2 cellCenter = grid.GridToWorld(new Vector2Int(x, y));
                // 射线起点使用 inspector 指定的 raycastStartHeight
                Vector3 rayOrigin = new Vector3(cellCenter.x, raycastStartHeight, cellCenter.y);
                Ray ray = new Ray(rayOrigin, Vector3.down);
                RaycastHit hit;
                // 尝试射线检测
                if (Physics.Raycast(ray, out hit, raycastDistance, obstacleLayerMask))
                {
                    // 如果检测到障碍物，用黄色绘制射线到命中位置，并用小球标记命中点
                    Gizmos.color = Color.yellow;
                    Gizmos.DrawLine(rayOrigin, hit.point);
                    Gizmos.DrawSphere(hit.point, 0.2f);
                }
                else
                {
                    // 如果没有检测到，用灰色绘制完整射线
                    Gizmos.color = Color.gray;
                    Gizmos.DrawLine(rayOrigin, rayOrigin + Vector3.down * raycastDistance);
                }
            }
        }
        */
    }
}
