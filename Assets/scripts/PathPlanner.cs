using UnityEngine;
using System.Collections.Generic;

namespace MyGame
{
    /// <summary>
    /// ImprovedPathPlanner 使用 Theta* 算法结合障碍物膨胀和距离惩罚，实现快速且具有足够稳定性的曲线路径规划。
    /// </summary>
    /// // PathPlanner.cs

    /// <summary>
    /// 简单的 2D 位姿结构：位置 + 朝向角（度）
    /// </summary>
    public struct Pose2D
    {
        public Vector2 position;
        public float headingDeg;

        // 额外提供一个只读属性 pos，兼容老代码
        public Vector2 pos => position;

        public Pose2D(Vector2 position, float headingDeg)
        {
            this.position = position;
            this.headingDeg = headingDeg;
        }
    }

    
    

    public static class ImprovedPathPlanner
    {
        /// <summary>
        /// 规划路径
        /// </summary>
        /// <param name="startWorld">起点世界坐标</param>
        /// <param name="targetWorld">目标世界坐标</param>
        /// <param name="grid">网格地图</param>
        /// <param name="vehicleWidth">车辆宽度（米）</param>
        /// <param name="clearance">额外安全间隔（米）</param>
        /// <returns>世界坐标的路径点列表</returns>
        /// 
        static readonly Dictionary<GridMap, float[,]> _distCache = new();

        static float[,] GetDistMap(GridMap grid)
        {
            if (grid == null) return null;

            if (_distCache.TryGetValue(grid, out var dm) && dm != null)
                return dm;

            dm = ComputeDistanceMap(grid);
            _distCache[grid] = dm;
            return dm;
        }

        public static void InvalidateDistMap(GridMap grid)
        {
            if (grid == null) return;
            _distCache.Remove(grid);
        }

        
        
        // PathPlanner.cs
        public static List<Vector2> PlanPathWithHeading(
    Vector2 startWorld,
    Vector2 targetWorld,
    GridMap grid,
    float vehicleWidth,
    float clearance,
    Vector2 startHeading2D,
    float headAlignMeters = 8f,
    bool useAStar = false,
    List<List<Vector2>> reservedPaths = null,
    float extraCorridorMargin = 2.0f,
    bool use2kNeighborhood = false,
    int neighborhoodK = 4, string logTag = "")
        {
            string P = string.IsNullOrEmpty(logTag) ? "[Planner]" : $"[Planner][{logTag}]";

            if (reservedPaths != null && reservedPaths.Count > 0)
            {
                float corridorRadius = 1.5f * vehicleWidth + clearance + extraCorridorMargin;//0.5
                InflateReservedPaths(grid, reservedPaths, corridorRadius);
            }


            // === 1) 沿车头方向前探 ===
            Vector2 u = (startHeading2D.sqrMagnitude > 1e-6f)
                        ? startHeading2D.normalized
                        : new Vector2(1, 0);

            Vector2 biasWorld = startWorld;
            int steps = Mathf.Max(1, Mathf.RoundToInt(headAlignMeters / grid.cellSize));
            for (int k = 1; k <= steps; k++)
            {
                Vector2 probe = startWorld + u * (k * grid.cellSize);
                var g = grid.WorldToGrid(probe);
                if (!InBounds(g, grid.width, grid.height))
                    break;
                if (!grid.nodes[g.x, g.y].walkable)   // 膨胀后有障碍就停
                    break;
                biasWorld = grid.GridToWorld(g);
            }

            // 前方直线“可用距离”
            float forwardFreeDist = Vector2.Distance(startWorld, biasWorld);

            // 车头和目标夹角
            Vector2 toGoal = (targetWorld - startWorld);
            if (toGoal.sqrMagnitude > 1e-6f)
                toGoal.Normalize();
            else
                toGoal = u;

            float angToGoal = Mathf.Abs(Vector2.SignedAngle(u, toGoal));   // 0~180°

            // === 关键：这里定义“需要先倒车”的条件 ===
            const float minForwardEscape = 3f;       // 前面直线可用 < 3m 就认为前方太挤
            const float angleReverseTh = 120f;     // 车头与目标夹角 > 120° 说明基本背对

            bool needReverseFirst =
                (forwardFreeDist < minForwardEscape) ||   // 前方空间太小
                (angToGoal > angleReverseTh);             // 车头几乎背着目标

            // === 2) 如果不需要先倒车 → 正常规划（前探 + PlanPath） ===
            if (!needReverseFirst)
            {
                Debug.Log($"{P}[Planner] forward OK & heading OK " +
                          $"(free={forwardFreeDist:F1}m, ang={angToGoal:F1}°) → normal PlanPath.");

                List<Vector2> core = PlanPath(biasWorld, targetWorld, grid, vehicleWidth, clearance);


                if (core == null || core.Count == 0)
                    return core;

                // 把真正起点插回路径开头，形成一小段直线
                if (Vector2.Distance(startWorld, biasWorld) > 0.1f)
                    core.Insert(0, startWorld);

                return core;
            }

            // === 3) 需要先倒车 → 直接调用“先倒再走”的规划 ===
            Debug.Log($"{P}[Planner] need reverse-first " +
                      $"(free={forwardFreeDist:F1}m, ang={angToGoal:F1}°) → PlanReverseThenForward.");

            var revFirst = PlanReverseThenForward(
                startWorld, targetWorld, grid, vehicleWidth, clearance, startHeading2D,
                 useAStar, use2kNeighborhood, neighborhoodK );


            if (revFirst != null && revFirst.Count > 1)
            {
                Debug.Log($"{P}[Planner] reversefirstplanned success.");

                return revFirst;
            }
            // 4) 保险起见的兜底：如果倒车规划失败，退回普通 PlanPath
            Debug.LogWarning($"{P}[Planner] Reverse-first failed, fallback to direct PlanPath.");
            return PlanPath(startWorld, targetWorld, grid, vehicleWidth, clearance);


        }

        // 先直线倒车一段，再从倒车终点到目标做正常路径规划
        // 先直线倒车到一个“更开阔”的区域，再从那里规划到目标
        // 在 PathPlanner.cs 里，保持函数签名不变

        


        private static List<Vector2> PlanReverseThenForward(
            Vector2 startWorld,
            Vector2 targetWorld,
            GridMap grid,
            float vehicleWidth,
            float clearance,
            Vector2 startHeading2D,
            bool useAStar,
            bool use2kNeighborhood,
            int neighborhoodK, string logTag = "")
        {
            string P = string.IsNullOrEmpty(logTag) ? "[Planner]" : $"[Planner][{logTag}]";
            int w = grid.width;
            int h = grid.height;

            // 1. 预先算距离场，用来判断离障碍的距离
            float[,] distMap = GetDistMap(grid);
            float inflate = vehicleWidth * 0.5f + clearance;
            float safeMargin = 1.0f;                      // 比膨胀边再多 1 m 的缓冲
            float minSafeClear = inflate + safeMargin;    // 判定“足够开阔”的阈值

            Vector2 u = startHeading2D.normalized;

            const float minBackDist = 4.0f;               // 至少倒 4 m 才有意义
            const float maxBackDist = 14.0f;              // 最多倒 14 m，就别再往后跑了
            float step = Mathf.Max(0.5f, grid.cellSize);  // 每 0.5~1 格采样一次

            bool found = false;
            float bestDist = 0f;
            Vector2 bestWorld = startWorld;

            // 2. 沿着车尾方向一直往后采样，找到“第一个够开阔”的点
            // 沿着车尾方向往后采样：不再“找到第一个就用”，而是选一个“换挡折角最小且可前进跟踪”的点
            float bestScore = float.PositiveInfinity;
            List<Vector2> bestForwardCore = null;
            float maxSwitchAngleDeg = 90f;   // 换挡折角上限：越小越“顺”，越容易前进跟踪
            float wAngle = 5f;              // 折角代价权重（越大越不允许大折角）
            for (float d = minBackDist; d <= maxBackDist; d += step)
            {
                Vector2 p = startWorld - u * d;
                Vector2Int g = grid.WorldToGrid(p);

                if (!InBounds(g, w, h))
                    break; // 出界，后面也不用看了

                if (!grid.nodes[g.x, g.y].walkable)
                    break; // 后方撞墙，直接结束

                float clear = distMap[g.x, g.y];
                if (clear < minSafeClear)
                    continue; // 不够开阔，继续往后试

                Vector2 pWorld = grid.GridToWorld(g);

                Vector2 dirBack = (-u).normalized;

                // 用“从候选点指向目标”的方向近似 forward 起始方向（不跑PlanPath）
                Vector2 dirFwdApprox = (targetWorld - pWorld);
                if (dirFwdApprox.sqrMagnitude < 1e-4f) continue;
                dirFwdApprox.Normalize();

                float switchAng = Vector2.Angle(dirBack, dirFwdApprox);
                float tAng = Mathf.Clamp01(switchAng / maxSwitchAngleDeg);

                if (switchAng > maxSwitchAngleDeg) continue;

                // score：折角越小越好、越开阔越好、倒车距离只是轻微项
                float score = wAngle * tAng * tAng;

                if (score < bestScore)
                {
                    bestScore = score;
                    bestDist = d;
                    bestWorld = pWorld;
                    found = true;
                }

            }

            if (!found)
            {
                Debug.LogWarning($"{P}[Planner] Reverse-first: no good escape point behind (angle-constrained).");
                return null;
            }


            // 3. 从这个脱困点再规划一条前进到终点的路径
            List<Vector2> forwardCore = PlanPath(bestWorld, targetWorld, grid, vehicleWidth, clearance, logTag);
            bool hasForward = (forwardCore != null && forwardCore.Count > 1);
            if (!hasForward)
            {
                Debug.LogWarning($"{P}[Planner] Reverse-first: forwardCore failed, treat as failure (no short-only path).");
                return null;
            }


            var path = new List<Vector2>();
            path.Add(startWorld);

            // 4. 起点 → bestWorld 的一条直线段（倒车）
            int nSeg = Mathf.Max(2, Mathf.RoundToInt(bestDist / step));
            for (int i = 1; i <= nSeg; i++)
            {
                float t = i / (float)nSeg;
                Vector2 p = Vector2.Lerp(startWorld, bestWorld, t);
                path.Add(p);
            }

            // 5. 接上前进段
            if (hasForward)
            {
                if ((forwardCore[0] - bestWorld).sqrMagnitude < 0.01f)
                    forwardCore.RemoveAt(0);
                path.AddRange(forwardCore);
            }

            Debug.Log($"{P}[Planner] Reverse-first path (short): back {bestDist:F1}m, then {(hasForward ? forwardCore.Count : 0)} pts.");

            return path;
        }




        public static List<Vector2> PlanPath(Vector2 startWorld,
                                             Vector2 targetWorld,
                                             GridMap grid,
                                             float vehicleWidth,
                                             float clearance, string logTag = "")
        {
            string P = string.IsNullOrEmpty(logTag) ? "[Planner]" : $"[Planner][{logTag}]";

            int w = grid.width;
            int h = grid.height;
            // 1. 计算距离变换，得到每个 cell 到最近障碍的距离（米）
            float[,] distMap = GetDistMap(grid);
            // 2. 膨胀障碍：如果某 cell 距障碍 < vehicleWidth/2 + clearance，则视为不可通行
            float inflate = vehicleWidth * 0.5f + clearance;
            bool[,] walkable = new bool[w, h];
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    walkable[x, y] = grid.nodes[x, y].walkable && distMap[x, y] >= inflate;

            // 3. 获取起终点 grid 坐标
            Vector2Int start = grid.WorldToGrid(startWorld);
            Vector2Int goal = grid.WorldToGrid(targetWorld);


            const float snapDisableMeters = 10f;   // S-G 太近时不做复杂吸附
            const int snapMaxRadius = 30;    // 就近搜索半径（格）

            float worldDistSG = Vector2.Distance(startWorld, targetWorld);

            bool startInBounds = InBounds(start, w, h);
            bool goalInBounds = InBounds(goal, w, h);

            // 0) 起点 / 终点出界：直接失败
            if (!startInBounds || !goalInBounds)
            {
                Debug.LogWarning($"{P}[Planner] start or goal out of grid.");
                return new List<Vector2>();
            }

            // 1) 起点在“硬障碍”里（原始网格不可走）→ 这里视为错误输入，直接失败
            if (!grid.nodes[start.x, start.y].walkable)
            {
                Debug.LogWarning($"{P}[Planner] Start is inside a solid obstacle, abort path planning.");
                return new List<Vector2>();
            }
           

            // 0) hard obstacle: still not allowed
            if (!grid.nodes[goal.x, goal.y].walkable)
            {
                Debug.LogWarning($"{P}[Planner] Goal is inside a solid obstacle. Abort.");
                return new List<Vector2>();
            }

            // 1) identify soft-block (hard walkable but blocked by inflate)
            bool startSoftBlocked = grid.nodes[start.x, start.y].walkable && !walkable[start.x, start.y];
            bool goalSoftBlocked = grid.nodes[goal.x, goal.y].walkable && !walkable[goal.x, goal.y];

            // 2) always allow start/goal cell if only soft-blocked
            if (startSoftBlocked)
            {
                walkable[start.x, start.y] = true;
                Debug.Log($"{P}[Planner] Start soft-blocked -> exempt start cell.");
            }
            if (goalSoftBlocked)
            {
                walkable[goal.x, goal.y] = true;
                Debug.Log($"{P}[Planner] Goal soft-blocked -> exempt goal cell (NO SNAP).");
            }

            // 3) optional: open a small relaxed pocket around start and goal to allow entering/leaving
            int relaxRadius = 2;           // 2 cells is usually enough
            float relaxFactor = 0.40f;     // allow near obstacles (inflate*0.4) in pocket
            float relaxMin = inflate * relaxFactor;

            if (startSoftBlocked)
            {
                for (int dx = -relaxRadius; dx <= relaxRadius; dx++)
                    for (int dy = -relaxRadius; dy <= relaxRadius; dy++)
                    {
                        int x = start.x + dx, y = start.y + dy;
                        if (!InBounds(new Vector2Int(x, y), w, h)) continue;
                        if (grid.nodes[x, y].walkable && distMap[x, y] >= relaxMin)
                            walkable[x, y] = true;
                    }
            }

            if (goalSoftBlocked)
            {
                for (int dx = -relaxRadius; dx <= relaxRadius; dx++)
                    for (int dy = -relaxRadius; dy <= relaxRadius; dy++)
                    {
                        int x = goal.x + dx, y = goal.y + dy;
                        if (!InBounds(new Vector2Int(x, y), w, h)) continue;
                        if (grid.nodes[x, y].walkable && distMap[x, y] >= relaxMin)
                            walkable[x, y] = true;
                    }
            }

            // 4) final check: goal must be walkable in mask (we never change goal coordinate)
            if (!walkable[goal.x, goal.y])
            {
                Debug.LogWarning($"{P}[Planner] Goal still not walkable after exemption/pocket. Return empty (no snap).");
                return new List<Vector2>();
            }


            // 4. Theta* 初始化
            float[,] gScore = new float[w, h];
            Vector2Int[,] parent = new Vector2Int[w, h];
            bool[,] closed = new bool[w, h];
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    gScore[x, y] = float.MaxValue;

            gScore[start.x, start.y] = 0f;
            parent[start.x, start.y] = start;

            // 优先队列 (List + Sort for simplicity)
            var open = new List<Vector2Int> { start };

            // 四邻 + 对角
            Vector2Int[] dirs = {
                new Vector2Int(1,0), new Vector2Int(-1,0),
                new Vector2Int(0,1), new Vector2Int(0,-1),
                new Vector2Int(1,1), new Vector2Int(-1,1),
                new Vector2Int(1,-1), new Vector2Int(-1,-1)
            };
            bool reached = false;
            while (open.Count > 0)
            {
                // 按 f = g + h 排序
                open.Sort((a, b) => (gScore[a.x, a.y] + Heuristic(a, goal))
                                .CompareTo(gScore[b.x, b.y] + Heuristic(b, goal)));
                var current = open[0];
                open.RemoveAt(0);

                if (current == goal)
                {
                    reached = true;               // 新增
                    break;
                }
                closed[current.x, current.y] = true;
                

                // 遍历邻居
                foreach (var d in dirs)
                {
                    var nbr = new Vector2Int(current.x + d.x, current.y + d.y);
                    float cellToGoalMeters = Vector2Int.Distance(nbr, goal) * grid.cellSize;

                    // 离终点 >= 15m 时，安全相关惩罚保持 100%
                    // 离终点 <= 3m 时，安全相关惩罚缩放到 30%
                    float safetyScale = Mathf.Clamp01((cellToGoalMeters - 3f) / (15f - 3f));
                    safetyScale = 0.3f + 0.7f * safetyScale;   // 在 [0.3 , 1.0] 之间

                    if (!InBounds(nbr, w, h) || !walkable[nbr.x, nbr.y] || closed[nbr.x, nbr.y])
                        continue;
                    if (Mathf.Abs(d.x) == 1 && Mathf.Abs(d.y) == 1)
                    {
                        var sideA = new Vector2Int(current.x + d.x, current.y);
                        var sideB = new Vector2Int(current.x, current.y + d.y);
                        if (!InBounds(sideA, w, h) || !InBounds(sideB, w, h) ||
                            !walkable[sideA.x, sideA.y] || !walkable[sideB.x, sideB.y])
                        {
                            continue;
                        }
                    }
                    // 软净空权重 / 曲率权重 / 最小转弯半径(米)
                    // —— 放在 foreach 之前的同一作用域内 ——
                    // 软净空权重 / 曲率权重 / 最小转弯半径(米)
                    const float kNearObs = 15.0f;      // 离障越近额外越贵
                    const float kCurv =35.0f;      // 转角越尖额外越贵
                    const float Rmin = 18.0f;      // 车辆可实现的最小转弯半径(按你的车调)
                    const float kBackProg = 3.0f;   // “离目标越走越远”的惩罚系数（越大越不爱后退/绕远）

                    const float kFlip = 18.0f;   // 快速来回换向（Z字/蛇形）额外惩罚
                    const float lambdaObs = 2.0f;     // 最大净空附加代价
                    const float alphaObs = 0.5f;     // 净空衰减率（越大衰减越快）
                    float ClearancePenalty(Vector2Int cell)
                    {
                        float d = distMap[cell.x, cell.y];              // 到障碍距离(米)
                        float extra = lambdaObs * Mathf.Exp(-alphaObs * d);
                        return kNearObs * extra;                        // 离边越近越贵
                    }

                    float CurvaturePenalty(Vector2Int p, Vector2Int c, Vector2Int n)
                    {
                        Vector2 v1 = (Vector2)(c - p);
                        Vector2 v2 = (Vector2)(n - c);
                        if (v1.sqrMagnitude < 1e-3f || v2.sqrMagnitude < 1e-3f)
                            return 0f;

                        // 估算这一小段“折线拐角”的等效转弯半径
                        float segLenCells = (v1.magnitude + v2.magnitude) * 0.5f;
                        float segLenMeters = segLenCells * grid.cellSize;

                        float angDeg = Mathf.Abs(Vector2.SignedAngle(v1, v2));  // 拐角角度
                        float angRad = angDeg * Mathf.Deg2Rad;
                        if (angRad < 1e-3f) return 0f;

                        // 圆弧几何：R ≈ L / (2 sin(Δθ/2))
                        float R = segLenMeters / (2f * Mathf.Max(Mathf.Sin(angRad * 0.5f), 1e-3f));

                        // R >= Rmin → 不罚；R < Rmin → 惩罚从 0~1 线性增加
                        float bad = Mathf.Clamp01((Rmin - R) / Rmin);

                        return kCurv * bad;
                    }

                    float BacktrackPenalty(Vector2Int prev, Vector2Int cur, Vector2Int nxt, Vector2Int goal)
                    {
                        float toGoalPrev = (goal - prev).sqrMagnitude;
                        float toGoalNxt = (goal - nxt).sqrMagnitude;

                        if (toGoalNxt <= toGoalPrev)
                            return 0f;

                        // 走远了 → 按 kBackProg 惩罚
                        return kBackProg * grid.cellSize;
                    }

                    float ReversalPenalty(Vector2Int prev, Vector2Int cur, Vector2Int nxt)
                    {
                        Vector2 v1 = (Vector2)(cur - prev);
                        Vector2 v2 = (Vector2)(nxt - cur);
                        if (v1.sqrMagnitude < 1e-3f || v2.sqrMagnitude < 1e-3f) return 0f;
                        float ang = Vector2.SignedAngle(v1, v2);            // (-180,180)
                        float turn = Mathf.Abs(Vector2.SignedAngle(v1, v2));

                        // 普通转弯不罚（否则绕障碍成本太高，容易触发 escape）
                        if (turn < 120f) return 0f;

                        // 接近掉头才罚
                        float t = Mathf.InverseLerp(120f, 180f, turn);
                        return kFlip * t * t;

                    }

                    // Theta* 松弛
                    Vector2Int parentCur = parent[current.x, current.y];
                    float tentativeG;




                    if (LineOfSight(parentCur, nbr, walkable))
                    {
                        // 直连到 parentCur
                        tentativeG = gScore[parentCur.x, parentCur.y] + (parentCur - nbr).magnitude * grid.cellSize;
                        tentativeG += safetyScale * ClearancePenalty(nbr);
                        tentativeG += safetyScale * CurvaturePenalty(parentCur, current, nbr);
                        tentativeG += BacktrackPenalty(parentCur, current, nbr, goal);
                        tentativeG += safetyScale * ReversalPenalty(parentCur, current, nbr);

                        if (tentativeG < gScore[nbr.x, nbr.y])
                        {
                            gScore[nbr.x, nbr.y] = tentativeG;
                            parent[nbr.x, nbr.y] = parentCur;
                            if (!open.Contains(nbr)) open.Add(nbr);
                        }
                    }
                    else
                    {
                        // 常规从 current
                        tentativeG = gScore[current.x, current.y] + (current - nbr).magnitude * grid.cellSize;
                        tentativeG += safetyScale * ClearancePenalty(nbr);
                        tentativeG += safetyScale * CurvaturePenalty(parent[current.x, current.y], current, nbr);
                        tentativeG += BacktrackPenalty(current, current, nbr, goal);
                        tentativeG += safetyScale * ReversalPenalty(current, current, nbr);

                        // === Turn-angle constraint & penalty (ensure vehicle can turn) ===
                        Vector2Int prev = parent[current.x, current.y];
                        bool hasPrev = prev.x >= 0;     // parent 初始化为 (-1,-1) 时表示无父节点
                        float maxTurnDeg = 25f;         // 单步最大允许转角：建议 25~45（你车转弯半径大就调大）

                        
                        if (prev.x >= 0)
                        {
                            Vector2 v1 = new Vector2(current.x - prev.x, current.y - prev.y);
                            Vector2 v2 = new Vector2(nbr.x - current.x, nbr.y - current.y);

                            if (v1.sqrMagnitude > 1e-6f && v2.sqrMagnitude > 1e-6f)
                            {
                                float turnDeg = Vector2.Angle(v1, v2);

                                // 你希望“正向拐弯钝角尽量大” => 等价于 turnDeg 尽量小
                                const float turnSoftDeg = 60f;   // 60°是比较稳的起点（允许45°转向，但会惩罚）
                                const float kTurn = 2.0f;

                                float t = Mathf.Clamp01(turnDeg / turnSoftDeg);
                                tentativeG += kTurn * t * t;

                                // 可选：只对接近掉头的情况额外加重（不禁止）
                                if (turnDeg > 150f)
                                    tentativeG += kTurn * 5f;
                            }
                        }



                        if (tentativeG < gScore[nbr.x, nbr.y])
                        {
                            gScore[nbr.x, nbr.y] = tentativeG;
                            parent[nbr.x, nbr.y] = current;
                            if (!open.Contains(nbr)) open.Add(nbr);
                        }
                    }
                    


                }
            }
            if (!reached)
            {
                // ====== 新增：Escape Path 模式 ======
                // 思路：从所有已经扩展过的 closed 集合里，选一个
                //   1) 距离终点尽量近（Heuristic 小）
                //   2) 离障碍尽量远（distMap 大）
                // 的“前沿点”，回溯出一条 escape 路径，用来指导倒车脱困。

                Vector2Int best = start;
                float bestScore = float.PositiveInfinity;

                const float beta = 0.5f;    // 安全优先权重，beta 越大越偏向“先远离障碍”

                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        if (!closed[x, y]) continue;              // 只看已经扩展过的点
                        if (x == start.x && y == start.y) continue;

                        var cell = new Vector2Int(x, y);

                        float hScore = Heuristic(cell, goal);     // 越小越接近目标
                        float clear = distMap[x, y];             // 越大越远离障碍

                        // 综合评分：f = h - beta * clear （越小越好）
                        float f = 10*hScore - beta * clear;

                        if (f < bestScore)
                        {
                            bestScore = f;
                            best = cell;
                        }
                    }
                }

                // 如果没能找到比 start 更好的点，就维持原逻辑：返回空路径
                if (best == start)
                    return new List<Vector2>();

                // 从 best 回溯出 escape 路径
                var escPath = new List<Vector2>();
                var pEsc = best;
                int guardEsc = w * h + 5;
                while (pEsc != start && guardEsc-- > 0)
                {
                    escPath.Add(grid.GridToWorld(pEsc));
                    pEsc = parent[pEsc.x, pEsc.y];
                }
                if (guardEsc <= 0) return new List<Vector2>();

                escPath.Add(grid.GridToWorld(start));
                escPath.Reverse();

                Debug.Log($"{P}[Planner] Goal unreachable, return ESCAPE path to {best} (len={escPath.Count}).");
                return escPath;
            }

            // --- 5. 正常情况：成功到达终点，回溯完整路径 ---
            var path = new List<Vector2>();
            var p2 = goal;
            int guard2 = w * h + 5;
            while (p2 != start && guard2-- > 0)
            {
                path.Add(grid.GridToWorld(p2));
                p2 = parent[p2.x, p2.y];
            }
            if (guard2 <= 0) return new List<Vector2>();
            path.Add(grid.GridToWorld(start));
            path.Reverse();
            if (path.Count > 0)
            {
                if (Vector2.Distance(path[path.Count - 1], targetWorld) > 0.2f)
                    path.Add(targetWorld);
            }

            return path;
        }

       

     


        /// <summary>
        /// Mark cells around other trucks' planned paths as non-walkable,
        /// so that this truck's planner avoids overlapping corridors.
        /// </summary>
        private static void InflateReservedPaths(
            GridMap grid,
            List<List<Vector2>> reservedPaths,
            float corridorRadius)
        {
            if (reservedPaths == null || reservedPaths.Count == 0)
                return;

            int w = grid.width;
            int h = grid.height;
            int radiusInCells = Mathf.CeilToInt(corridorRadius / grid.cellSize);
            float sqrRadius = corridorRadius * corridorRadius;

            // For each reserved path, rasterize a "tube" of blocked cells around it
            foreach (var path in reservedPaths)
            {
                if (path == null || path.Count == 0)
                    continue;

                foreach (var p in path)
                {
                    // central cell on the grid
                    var c = grid.WorldToGrid(p);

                    for (int dx = -radiusInCells; dx <= radiusInCells; dx++)
                    {
                        for (int dy = -radiusInCells; dy <= radiusInCells; dy++)
                        {
                            int x = c.x + dx;
                            int y = c.y + dy;
                            if (!InBounds(new Vector2Int(x, y), w, h))
                                continue;

                            if (!grid.nodes[x, y].walkable)
                                continue;

                            Vector2 cellCenter = grid.GridToWorld(new Vector2Int(x, y));
                            if ((cellCenter - p).sqrMagnitude <= sqrRadius)
                            {
                                // This cell lies inside the reserved corridor: mark it as blocked.
                                grid.nodes[x, y].walkable = false;
                            }
                        }
                    }
                }
            }
        }

        // 检查点是否在网格内
        private static bool InBounds(Vector2Int p, int w, int h)
        {
            return p.x >= 0 && p.x < w && p.y >= 0 && p.y < h;
        }

        // 启发式：欧氏距离
        private static float Heuristic(Vector2Int a, Vector2Int b)
        {
            return Vector2Int.Distance(a, b);
        }

        // Bresenham 直线通视检查
        // 用采样而不是 Bresenham，尽量避免“从格子角钻过去”的情况
        private static bool LineOfSight(Vector2Int a, Vector2Int b, bool[,] walkable)
        {
            int w = walkable.GetLength(0);
            int h = walkable.GetLength(1);

            int dx = Mathf.Abs(b.x - a.x);
            int dy = Mathf.Abs(b.y - a.y);
            int steps = Mathf.Max(dx, dy) * 2;   // 每个格子至少采样 2 次

            // 从 a -> b 做线性插值
            float x = a.x;
            float y = a.y;
            float sx = (b.x - a.x) / (float)steps;
            float sy = (b.y - a.y) / (float)steps;

            for (int i = 0; i <= steps; i++)
            {
                int ix = Mathf.RoundToInt(x);
                int iy = Mathf.RoundToInt(y);

                // 出界就认为不通
                if (ix < 0 || ix >= w || iy < 0 || iy >= h)
                    return false;

                if (!walkable[ix, iy])
                    return false;

                x += sx;
                y += sy;
            }

            return true;
        }
        // 优先级：更大净空(distMap) > 更近半径 > 更近曼哈顿距离。
        private static bool TryFindNearestWalkable(
            Vector2Int from, bool[,] walkable, float[,] distMap,
            int w, int h, int maxRadius, out Vector2Int best)
        {
            best = from;
            float bestClear = -1f;
            int bestCheb = int.MaxValue, bestMan = int.MaxValue;

            // 若起点本身在界内且可走，直接用它
            if (InBounds(from, w, h) && walkable[from.x, from.y])
            {
                best = from;
                return true;
            }

            for (int r = 1; r <= maxRadius; r++)
            {
                bool foundThisRing = false;
                // 扫描 Chebyshev 半径为 r 的边界（避免重复）
                for (int dx = -r; dx <= r; dx++)
                {
                    for (int dy = -r; dy <= r; dy++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) != r) continue; // 只看“环”
                        int xx = from.x + dx, yy = from.y + dy;
                        if (!InBounds(new Vector2Int(xx, yy), w, h)) continue;
                        if (!walkable[xx, yy]) continue;

                        // 评分：清障距离(越大越好)；其次 Chebyshev 半径；再其次 曼哈顿
                        float clear = distMap[xx, yy];
                        int cheb = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy));
                        int man = Mathf.Abs(dx) + Mathf.Abs(dy);

                        if (clear > bestClear ||
                           (Mathf.Approximately(clear, bestClear) && (cheb < bestCheb ||
                            (cheb == bestCheb && man < bestMan))))
                        {
                            bestClear = clear; bestCheb = cheb; bestMan = man;
                            best = new Vector2Int(xx, yy);
                            foundThisRing = true;
                        }
                    }
                }
                if (foundThisRing) return true; // 在本环已找到最优解
            }
            return false;
        }

        // 从 from 朝 towards 方向，按 Bresenham 走 maxSteps（Chebyshev 半径），返回遇到的第一个可走格
        private static bool TryFindFirstWalkableOnRay(
            Vector2Int from, Vector2Int towards,
            bool[,] walkable, int w, int h, int maxSteps,
            out Vector2Int best)
        {
            best = from;

            // 方向（网格坐标差）
            int dx = Mathf.Clamp(towards.x - from.x, -1, 1);
            int dy = Mathf.Clamp(towards.y - from.y, -1, 1);

            // 若两点重合或方向退化，用 8 邻里里“最接近 towards”的方向
            if (dx == 0 && dy == 0)
            {
                int bestCheb = int.MaxValue;
                for (int sx = -1; sx <= 1; sx++)
                    for (int sy = -1; sy <= 1; sy++)
                    {
                        if (sx == 0 && sy == 0) continue;
                        int cheb = Mathf.Max(Mathf.Abs(towards.x - (from.x + sx)),
                                             Mathf.Abs(towards.y - (from.y + sy)));
                        if (cheb < bestCheb) { bestCheb = cheb; dx = sx; dy = sy; }
                    }
            }

            int x = from.x, y = from.y;
            // 用 Bresenham 走到一个足够远的位置
            int tx = from.x + dx * maxSteps;
            int ty = from.y + dy * maxSteps;

            int Ddx = Mathf.Abs(tx - x), Ddy = Mathf.Abs(ty - y);
            int sx2 = x < tx ? 1 : -1;
            int sy2 = y < ty ? 1 : -1;
            int err = Ddx - Ddy;

            int step = 0;
            while (step++ < maxSteps)
            {
                // 跳过起点自身，找“第一个可走格”
                if (!(x == from.x && y == from.y) && InBounds(new Vector2Int(x, y), w, h) && walkable[x, y])
                {
                    best = new Vector2Int(x, y);
                    return true;
                }
                // 推进
                int e2 = err << 1;
                if (e2 > -Ddy) { err -= Ddy; x += sx2; }
                if (e2 < Ddx) { err += Ddx; y += sy2; }

                if (!InBounds(new Vector2Int(x, y), w, h)) break;
            }
            return false;
        }


        public static List<Pose2D> GenerateKinematicPath(
            List<Vector2> coarsePath,
            float minTurnRadius,
            float arcStep = 2.0f,
            float cornerThresholdDeg = 30f,
            int maxStepsPerCorner = 24,
            int maxTotalPoints = 450)// 判定“拐角”的阈值
        {
            var result = new List<Pose2D>();
            if (coarsePath == null || coarsePath.Count < 2)
                return result;

            // 起点姿态：用第一段的方向
            Vector2 p0 = coarsePath[0];
            Vector2 p1 = coarsePath[1];
            Vector2 d0 = (p1 - p0).normalized;
            float heading0 = Mathf.Atan2(d0.y, d0.x) * Mathf.Rad2Deg;
            result.Add(new Pose2D(p0, heading0));

            for (int i = 1; i < coarsePath.Count - 1; i++)
            {
                Vector2 prev = coarsePath[i - 1];
                Vector2 curr = coarsePath[i];
                Vector2 next = coarsePath[i + 1];

                Vector2 v1 = (curr - prev).normalized;
                Vector2 v2 = (next - curr).normalized;

                float ang1 = Mathf.Atan2(v1.y, v1.x);
                float ang2 = Mathf.Atan2(v2.y, v2.x);
                float dAng = Mathf.DeltaAngle(ang1 * Mathf.Rad2Deg, ang2 * Mathf.Rad2Deg);
                float turnAbs = Mathf.Abs(dAng);

                // 如果拐角很小，就直接加入当前点
                if (turnAbs < cornerThresholdDeg)
                {
                    float h = Mathf.Atan2(v2.y, v2.x) * Mathf.Rad2Deg;
                    result.Add(new Pose2D(curr, h));
                    continue;
                }

                // 否则：在这个拐角处插入一段圆弧（半径 = minTurnRadius）
                // 1) 计算两条边方向的单位向量
                Vector2 dirIn = v1;
                Vector2 dirOut = v2;

                // ---- SAFE FILLET: only insert arc when there is enough tangent length ----

                // 2) 计算圆弧夹角
                float dAngRad = dAng * Mathf.Deg2Rad;

                // 3) 需要的切点缩短长度（理想情况）
                float offsetNeed = minTurnRadius * Mathf.Tan(turnAbs * Mathf.Deg2Rad / 2f);

                float lenIn = Vector2.Distance(curr, prev);
                float lenOut = Vector2.Distance(next, curr);

                // 允许的最大 offset（两侧至少留一半直线段）
                // 注意：如果这里不够长，就不要硬插“固定半径圆弧”，否则会变成你看到的半圆怪路径
                float maxOffset = Mathf.Min(lenIn, lenOut) * 0.5f;

                // 不满足几何条件：直接把 curr 当作折线点加入（不插圆弧）
                if (offsetNeed > maxOffset - 1e-3f)
                {
                    float h = Mathf.Atan2(v2.y, v2.x) * Mathf.Rad2Deg;
                    result.Add(new Pose2D(curr, h));

                    // 可选：调试打印（建议先开一阵看是否还会出现怪弧）
                    // Debug.Log($"[Kinematic] skip arc @i={i} turn={turnAbs:F1}°, lenIn={lenIn:F2}, lenOut={lenOut:F2}, need={offsetNeed:F2} > max={maxOffset:F2}");
                    continue;
                }

                float offset = offsetNeed;

                

                // 切点
                Vector2 pIn = curr - dirIn * offset;
                Vector2 pOut = curr + dirOut * offset;

                // 4) 圆心：两条切线法线交点
                float sign = Mathf.Sign(dAng); // >0 左转，<0 右转
                Vector2 nIn = new Vector2(-dirIn.y, dirIn.x) * sign;
                Vector2 nOut = new Vector2(-dirOut.y, dirOut.x) * sign;

                Vector2 center;
                {
                    Vector2 b = pOut - pIn;
                    float det = nIn.x * (-nOut.y) - nIn.y * (-nOut.x);
                    if (Mathf.Abs(det) < 1e-3f)
                    {
                        // 退化：法线近似平行 -> 不插弧，回退到折线点
                        float h = Mathf.Atan2(v2.y, v2.x) * Mathf.Rad2Deg;
                        result.Add(new Pose2D(curr, h));
                        continue;
                    }
                    float t = (b.x * (-nOut.y) - b.y * (-nOut.x)) / det;
                    center = pIn + nIn * t;
                }

                // 5) 采样圆弧（半径固定=minTurnRadius，且此时几何条件已成立，不会“跑半圈”）
                Vector2 vecIn = pIn - center;
                Vector2 vecOut = pOut - center;

                float angStart = Mathf.Atan2(vecIn.y, vecIn.x);
                float angEnd = Mathf.Atan2(vecOut.y, vecOut.x);

                float totalArc = Mathf.DeltaAngle(angStart * Mathf.Rad2Deg, angEnd * Mathf.Rad2Deg) * Mathf.Deg2Rad;

                // 采样步数：弧长 / arcStep
                int steps = Mathf.Max(2, Mathf.CeilToInt(Mathf.Abs(totalArc * minTurnRadius / arcStep)));
                steps = Mathf.Min(steps, maxStepsPerCorner);

                for (int s = 1; s <= steps; s++)
                {
                    float tt = s / (float)steps;
                    float ang = angStart + totalArc * tt;
                    Vector2 p = center + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * minTurnRadius;

                    // 切线方向（与 sign 一致）
                    float hd = ang + Mathf.PI / 2f * sign;
                    result.Add(new Pose2D(p, hd * Mathf.Rad2Deg));

                    if (result.Count >= maxTotalPoints)
                    {
                        // 直接收尾：把终点补上（防止缺终点）
                        Vector2 last01 = coarsePath[coarsePath.Count - 1];
                        Vector2 prevLast01 = coarsePath[coarsePath.Count - 2];
                        Vector2 vLast01 = (last01 - prevLast01).normalized;
                        float headingLast01 = Mathf.Atan2(vLast01.y, vLast01.x) * Mathf.Rad2Deg;
                        result.Add(new Pose2D(last01, headingLast01));
                        return result;
                    }


                }

            }

            // 最后一段：直接从倒数第二点到终点
            Vector2 last = coarsePath[coarsePath.Count - 1];
            Vector2 prevLast = coarsePath[coarsePath.Count - 2];
            Vector2 vLast = (last - prevLast).normalized;
            float headingLast = Mathf.Atan2(vLast.y, vLast.x) * Mathf.Rad2Deg;
            result.Add(new Pose2D(last, headingLast));

            return result;
        }

        /// <summary>
        /// 多源 BFS 计算每个 cell 到最近障碍的曼哈顿格子距离，再乘 cellSize 转为米
        /// </summary>
        private static float[,] ComputeDistanceMap(GridMap grid)
        {
            int w = grid.width, h = grid.height;
            var dist = new float[w, h];
            var q = new Queue<Vector2Int>();
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    if (!grid.nodes[x, y].walkable)
                    {
                        dist[x, y] = 0;
                        q.Enqueue(new Vector2Int(x, y));
                    }
                    else
                        dist[x, y] = float.MaxValue;
                }
            }
            int[] dx = { -1, 1, 0, 0 }, dy = { 0, 0, -1, 1 };
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                float cd = dist[c.x, c.y];
                for (int i = 0; i < 4; i++)
                {
                    int nx = c.x + dx[i], ny = c.y + dy[i];
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                    if (dist[nx, ny] > cd + 1)
                    {
                        dist[nx, ny] = cd + 1;
                        q.Enqueue(new Vector2Int(nx, ny));
                    }
                }
            }
            // 转为米
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    dist[x, y] *= grid.cellSize;
            return dist;
        }

        /// <summary>
        /// 在车辆“车头朝向的反方向”（向后）搜索一个逃逸格子：
        /// 1）该格子是 walkable，并且
        /// 2）从该格子到目标格子存在 Theta* 路径。
        /// 找到则返回 true 和 escapeWorld（该格子的世界坐标）。
        /// </summary>
        public static bool TryFindEscapeCellBehind(
            Vector2 startWorld,
            Vector2 targetWorld,
            Vector2 startHeading2D,
            GridMap grid,
            float vehicleWidth,
            float clearance,
            float maxBackMeters,
            out Vector2 escapeWorld)
        {
            escapeWorld = startWorld;

            int w = grid.width, h = grid.height;

            // 复用已有的 distMap + 膨胀逻辑，保持和 PlanPath 一致
            float[,] distMap = ComputeDistanceMap(grid);
            float inflate = vehicleWidth * 0.5f + clearance;
            bool[,] walkable = new bool[w, h];
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    walkable[x, y] = grid.nodes[x, y].walkable && distMap[x, y] >= inflate;

            Vector2Int goal = grid.WorldToGrid(targetWorld);
            if (!InBounds(goal, w, h) || !walkable[goal.x, goal.y])
                return false; // 目标本身都不可行的话就没必要算逃逸了

            // 归一化“向后”方向
            Vector2 dirBack = startHeading2D.sqrMagnitude > 1e-6f
                ? -startHeading2D.normalized
                : new Vector2(0, -1);

            int maxSteps = Mathf.Max(1, Mathf.RoundToInt(maxBackMeters / grid.cellSize));

            // 沿着车尾方向，一格一格往后扫
            for (int k = 1; k <= maxSteps; k++)
            {
                Vector2 probe = startWorld + dirBack * (k * grid.cellSize);
                Vector2Int g = grid.WorldToGrid(probe);
                if (!InBounds(g, w, h)) break;
                if (!walkable[g.x, g.y]) continue;

                // 这个候选点在网格上是可行的，再检测从这里到目标是否有路径
                Vector2 candidateWorld = grid.GridToWorld(g);
                var pathFromEscape = PlanPath(candidateWorld, targetWorld, grid, vehicleWidth, clearance);

                if (pathFromEscape != null && pathFromEscape.Count >= 2)
                {
                    escapeWorld = candidateWorld;
                    return true;
                }
            }

            return false;
        }

        // 只用通视 + walkable 做后处理平滑，不再考虑那些软惩罚
        private static List<Vector2> SmoothPath(List<Vector2> path, bool[,] walkable, GridMap grid)
        {
            if (path == null || path.Count <= 2)
                return path;

            var result = new List<Vector2>();
            int n = path.Count;
            int i = 0;

            result.Add(path[0]);   // 起点

            while (i < n - 1)
            {
                int bestJ = i + 1;

                // 从路径尾部往前找，能跟 i 有直线通视的最远点
                for (int j = n - 1; j > i + 1; j--)
                {
                    Vector2Int gi = grid.WorldToGrid(path[i]);
                    Vector2Int gj = grid.WorldToGrid(path[j]);

                    if (InBounds(gi, grid.width, grid.height) &&
                        InBounds(gj, grid.width, grid.height) &&
                        LineOfSight(gi, gj, walkable))
                    {
                        bestJ = j;
                        break;
                    }
                }

                result.Add(path[bestJ]);
                i = bestJ;
            }

            return result;
        }
        // 和 LineOfSight 类似，但允许 from 那一格不可走；
        // 要求：除了起点格以外，沿线经过的所有格子都必须是 walkable。
        private static bool HasFreeLineFromInside(
            Vector2Int from, Vector2Int to,
            bool[,] walkable, int w, int h)
        {
            int x0 = from.x, y0 = from.y;
            int x1 = to.x, y1 = to.y;

            int dx = Mathf.Abs(x1 - x0);
            int dy = Mathf.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;

            while (true)
            {
                // 起点允许是不可走的，其它格必须是 walkable
                if (!(x0 == from.x && y0 == from.y))
                {
                    if (!InBounds(new Vector2Int(x0, y0), w, h) ||
                        !walkable[x0, y0])
                        return false;
                }

                if (x0 == x1 && y0 == y1)
                    break;

                int e2 = err << 1;
                if (e2 > -dy) { err -= dy; x0 += sx; }
                if (e2 < dx) { err += dx; y0 += sy; }
            }

            return true;
        }

    }
}