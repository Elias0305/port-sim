// DebugDrawManager.cs
using UnityEngine;
using System.Collections.Generic;

namespace MyGame.Debugging
{
    public class DebugDrawManager
    {
        public void DrawSensors(Rigidbody runkoBody, Vector3 correctedForward, float frontPivotZ, float frontPivotHeight,
                                float rearPivotZ, float rearPivotHeight, float sensorDistance, float[] sensorAngles, LayerMask obstacleLayerMask)
        {
            if (runkoBody == null || sensorAngles == null || sensorAngles.Length == 0)
                return;

            Vector3 frontPivot = runkoBody.transform.position + correctedForward * frontPivotZ + runkoBody.transform.forward * frontPivotHeight;
            for (int i = 0; i < sensorAngles.Length; i++)
            {
                float ang = sensorAngles[i];
                Vector3 dir = Quaternion.Euler(0f, ang, 0f) * correctedForward;
                bool hit = Physics.Raycast(frontPivot, dir, sensorDistance, obstacleLayerMask);
                Gizmos.color = hit ? Color.red : Color.green;
                Gizmos.DrawLine(frontPivot, frontPivot + dir * sensorDistance);
            }

            Vector3 rearPivot = runkoBody.transform.position - runkoBody.transform.right * rearPivotZ + runkoBody.transform.forward * rearPivotHeight;
            for (int i = 0; i < sensorAngles.Length; i++)
            {
                float ang = sensorAngles[i];
                Vector3 dir = Quaternion.Euler(0f, ang, 0f) * correctedForward;
                bool hit = Physics.Raycast(rearPivot, dir, sensorDistance, obstacleLayerMask);
                Gizmos.color = hit ? Color.red : Color.cyan;
                Gizmos.DrawLine(rearPivot, rearPivot + dir * sensorDistance);
            }
        }

        public void DrawPlannedPath(List<Vector2> plannedPath)
        {
            if (plannedPath == null || plannedPath.Count == 0)
                return;

            Gizmos.color = Color.blue;
            for (int i = 0; i < plannedPath.Count - 1; i++)
            {
                Vector3 p1 = new Vector3(plannedPath[i].x, 0.1f, plannedPath[i].y);
                Vector3 p2 = new Vector3(plannedPath[i + 1].x, 0.1f, plannedPath[i + 1].y);
                Gizmos.DrawLine(p1, p2);
            }
        }
    }
}
