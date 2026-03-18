using UnityEngine;
using AGXUnity;
using agxCollide;

namespace MyGame
{
    /// <summary>
    /// Represents a 2D grid map. The grid is defined by its dimensions,
    /// the size of each cell, and an origin point (the world coordinate of the grid’s lower‐left corner).
    /// </summary>
    public class GridMap
    {
        public int width;      // number of cells in X direction
        public int height;     // number of cells in Y direction (we use this for Z)
        public float cellSize; // cell size in meters
        public Vector2 origin; // world position of the lower-left corner (e.g. (-200,-200))
        public Node[,] nodes;

        // Constructor
        public GridMap(int width, int height, float cellSize, Vector2 origin)
        {
            this.width = width;
            this.height = height;
            this.cellSize = cellSize;
            this.origin = origin;
            nodes = new Node[width, height];

            // Initialize each cell as walkable by default
            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    nodes[x, y] = new Node(new Vector2Int(x, y), true);
                }
            }
        }

        // Convert a world-space position (using x and z) to grid coordinates.
        public Vector2Int WorldToGrid(Vector2 worldPos)
        {
            Vector2 localPos = worldPos - origin;
            int gx = Mathf.FloorToInt(localPos.x / cellSize);
            int gy = Mathf.FloorToInt(localPos.y / cellSize);
            return new Vector2Int(gx, gy);
        }

        // Convert grid coordinates to a world-space position at the cell’s center.
        public Vector2 GridToWorld(Vector2Int gridPos)
        {
            float wx = origin.x + (gridPos.x + 0.5f) * cellSize;
            float wy = origin.y + (gridPos.y + 0.5f) * cellSize;
            return new Vector2(wx, wy);
        }

        /// <summary>
        /// Update each cell’s walkable status by raycasting from a high altitude to determine the ground height.
        /// If the hit point’s height is greater than (baseHeight + obstacleTolerance), the cell is considered blocked.
        /// </summary>
        /// <param name="baseHeight">The ground plane height (e.g. -39).</param>
        /// <param name="obstacleTolerance">Tolerance above the base height (e.g. 0.5 meters).</param>
        public void UpdateWalkableStatusByHeight(float baseHeight, float obstacleTolerance)
        {
            // 一步：先用射线检测自己的五个采样点，记录原始可通行状态
            bool[,] originalWalkable = new bool[width, height];

            // 采样偏移：中心 + 前/后/左/右 中点
            Vector2[] offsets = new Vector2[]
            {
        Vector2.zero,
        new Vector2(0f,  cellSize / 2f),
        new Vector2(0f, -cellSize / 2f),
        new Vector2(-cellSize / 2f, 0f),
        new Vector2( cellSize / 2f, 0f)
            };

            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    Vector2 center = GridToWorld(new Vector2Int(x, y));
                    bool hitObstacle = false;

                    // 对五个点发射射线：只要有一个点高于阈值或未击中，就认为该格子原始不可行走
                    foreach (var off in offsets)
                    {
                        Vector2 sample = center + off;
                        Ray ray = new Ray(new Vector3(sample.x, 100f, sample.y), Vector3.down);
                        if (Physics.Raycast(ray, out var hit, 200f))
                        {
                            if (hit.point.y > baseHeight + obstacleTolerance)
                            {
                                hitObstacle = true;
                                break;
                            }
                        }
                        else
                        {
                            // 没打到地面，也算障碍
                            hitObstacle = true;
                            break;
                        }
                    }

                    originalWalkable[x, y] = !hitObstacle;
                }
            }

            // 二步：基于 originalWalkable 做“一次邻居传播”——
            // 如果自己原本可行走，但任意一个四邻居 originalWalkable==false，也要标为不可行走。
            // 但这里检查的始终是 originalWalkable，新的“被传播”格子不会再继续传播。
            int[] dx = { -1, 1, 0, 0 };
            int[] dy = { 0, 0, -1, 1 };

            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    if (!originalWalkable[x, y])
                    {
                        // 原始就不可行走
                        nodes[x, y].walkable = false;
                    }
                    else
                    {
                        // 原始可行走，检查四邻居原始状态
                        bool blockByNeighbor = false;
                        for (int i = 0; i < 4; i++)
                        {
                            int nx = x + dx[i];
                            int ny = y + dy[i];
                            if (nx < 0 || nx >= width || ny < 0 || ny >= height)
                                continue;
                            if (!originalWalkable[nx, ny])
                            {
                                blockByNeighbor = true;
                                break;
                            }
                        }
                        nodes[x, y].walkable = !blockByNeighbor;
                    }
                }
            }
        }



        // 逐格射线，使用“本地地面高度”判障：topY - groundY > tolerance => 不可行走
        /// 使用 TerrainHeightProvider 提供的地面高程；障碍仍用 Unity 射线(最高命中)
        public void UpdateWalkableUsingProvider(
            TerrainHeightProvider provider,
            float rayStartY,
            float rayLength,
            LayerMask topMask,          // 用于“最高命中 topY”的层（地面+障碍）
            float obstacleTolerance
        )
        {
            if (provider == null || provider.heights == null || provider.heights.Length == 0)
            {
                Debug.LogError("[Grid] TerrainHeightProvider 为空或无数据");
                return;
            }

            bool[,] originalWalkable = new bool[width, height];

            int total = width * height;
            int cellsNoGround = 0, cellsObstacle = 0, cellsOk = 0;
            int samplePrint = 0, sampleMax = 20;

            // 5点采样减少漏检：中心+前后左右
            Vector2[] offsets = new Vector2[] {
        Vector2.zero,
        new Vector2(0f,  cellSize * 0.5f),
        new Vector2(0f, -cellSize * 0.5f),
        new Vector2(-cellSize * 0.5f, 0f),
        new Vector2( cellSize * 0.5f, 0f)
    };

            for (int gx = 0; gx < width; ++gx)
            {
                for (int gy = 0; gy < height; ++gy)
                {
                    Vector2 center = GridToWorld(new Vector2Int(gx, gy));
                    bool blocked = false;
                    bool gotGround = false;

                    foreach (var off in offsets)
                    {
                        Vector2 p = center + off;

                        // —— A) 直接用 provider 取地面高度 —— //
                        float groundY = provider.SampleY(p.x, p.y);
                        if (float.IsNegativeInfinity(groundY)) { blocked = true; break; }
                        gotGround = true;

                        // —— B) 用普通射线拿“最高命中 topY”（老办法不变） —— //
                        Vector3 origin = new Vector3(p.x, rayStartY, p.y);
                        float topY = groundY;
                        var hits = Physics.RaycastAll(new Ray(origin, Vector3.down), rayLength, topMask, QueryTriggerInteraction.Ignore);
                        for (int i = 0; i < hits.Length; ++i)
                            topY = Mathf.Max(topY, hits[i].point.y);

                        // —— C) 判定 —— //
                        float delta = topY - groundY;
                        if (delta > obstacleTolerance)
                        {
                            blocked = true;
                            if (samplePrint < sampleMax)
                            {
                                samplePrint++;
                                Debug.Log($"[GridProv][OBST] cell({gx},{gy}) pos=({p.x:F2},{p.y:F2}) gY={groundY:F3} tY={topY:F3} Δ={delta:F3} tol={obstacleTolerance:F3}");
                            }
                            break;
                        }
                        else
                        {
                            if (samplePrint < sampleMax)
                            {
                                samplePrint++;
                                Debug.Log($"[GridProv] cell({gx},{gy}) pos=({p.x:F2},{p.y:F2}) gY={groundY:F3} tY={topY:F3} Δ={delta:F3}");
                            }
                        }
                    }

                    if (!gotGround) cellsNoGround++;
                    if (blocked) cellsObstacle++; else cellsOk++;

                    originalWalkable[gx, gy] = !blocked;
                }
            }

            // 四邻居扩张（保留你原来的）
            int[] dx = { -1, 1, 0, 0 };
            int[] dy = { 0, 0, -1, 1 };
            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    if (!originalWalkable[x, y]) { nodes[x, y].walkable = false; continue; }

                    bool blockByNeighbor = false;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = x + dx[k], ny = y + dy[k];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        if (!originalWalkable[nx, ny]) { blockByNeighbor = true; break; }
                    }
                    nodes[x, y].walkable = !blockByNeighbor;
                }
            }

            Debug.Log($"[GridProv][Summary] total={total} ok={cellsOk} obst={cellsObstacle} noGround={cellsNoGround} topMask=0x{topMask.value:X}");
        }


    }

    /// <summary>
    /// Represents one cell (node) in the grid.
    /// </summary>
    public class Node
    {
        public Vector2Int gridPos;
        public bool walkable;
        public int gCost = int.MaxValue;
        public int hCost;
        public Node parent;
        // Records the move direction from the parent (used for turning cost)
        public Vector2 moveDir = Vector2.zero;
        public int fCost { get { return gCost + hCost; } }

        public Node(Vector2Int gridPos, bool walkable)
        {
            this.gridPos = gridPos;
            this.walkable = walkable;
        }
    }
}