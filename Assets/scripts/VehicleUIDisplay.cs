// VehicleUIDisplay.cs
using UnityEngine;

namespace MyGame.Debugging
{
    public class VehicleUIDisplay : MonoBehaviour
    {
        public string carName;
        public float simulationTime;
        public int obstacleAvoidanceCount;
        public int indexOffset; // 如果有多辆车，可用于位置偏移

        void OnGUI()
        {
            GUIStyle customStyle = new GUIStyle(GUI.skin.label);
            customStyle.normal.textColor = Color.green;
            customStyle.fontSize = 16;
            GUI.Label(new Rect(10, 10 + indexOffset, 300, 20), $"[{carName}] Time: {simulationTime:F2}s", customStyle);
            GUI.Label(new Rect(10, 30 + indexOffset, 300, 20), $"[{carName}] Obstacle Avoidance Count: {obstacleAvoidanceCount}", customStyle);
        }
    }
}
