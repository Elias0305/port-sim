// PathPlanningManager.cs
using UnityEngine;
using System.Collections.Generic;

namespace MyGame.PathPlanning
{
    public class PathPlanningManager
    {
        public MyGame.GridMap grid;
        public List<Vector2> plannedPath = new List<Vector2>();
        public int currentWaypointIndex = 0;
        /*
        public PathPlanningManager(int gridWidth, int gridHeight, float cellSize, Vector2 gridOrigin, float baseHeight, float obstacleTolerance)
        {
            grid = new MyGame.GridMap(gridWidth, gridHeight, cellSize, gridOrigin);
            grid.UpdateWalkableStatusByHeight(baseHeight, obstacleTolerance);
        }
        
        public void PlanPath(Vector2 startPos, Vector2 destination)
        {
            plannedPath = PathPlanner.PlanPath(startPos, destination, grid);
            currentWaypointIndex = 0;
            Debug.Log($"Planned path with {plannedPath.Count} waypoints.");
        }
        
        // 返回当前目标点（若车辆已接近某个路径点则切换到下一个）
        public Vector2 GetCurrentTarget(Vector2 currentPos, Vector2 destination, float threshold = 2f)
        {
            Vector2 target = destination;
            if (plannedPath != null && plannedPath.Count > 0 && currentWaypointIndex < plannedPath.Count)
            {
                target = plannedPath[currentWaypointIndex];
                if (Vector2.Distance(currentPos, target) < threshold)
                {
                    currentWaypointIndex++;
                    if (currentWaypointIndex < plannedPath.Count)
                        target = plannedPath[currentWaypointIndex];
                    else
                        target = destination;
                }
            }
            return target;
        }
        */
    }
}
