// ReverseModeController.cs
using UnityEngine;
using MyGame.Sensors;

namespace MyGame.VehicleControl
{
    public class ReverseModeController
    {
        public bool escapeReverseMode = false;
        public float escapeReverseTimer = 0f;
        public bool reverseDueToProgressFailure = false;
        public int consecutiveAlignedFrames = 0;

        public float reverseExitAngleThreshold;
        public int framesToExitReverse;
        public float maxReverseDuration;
        public float reverseExitThreshold;
        public float driveSpeedReverse;
        public float driveSpeedSlow;

        public ReverseModeController(float reverseExitAngleThreshold, int framesToExitReverse,
                                     float maxReverseDuration, float reverseExitThreshold,
                                     float driveSpeedReverse, float driveSpeedSlow)
        {
            this.reverseExitAngleThreshold = reverseExitAngleThreshold;
            this.framesToExitReverse = framesToExitReverse;
            this.maxReverseDuration = maxReverseDuration;
            this.reverseExitThreshold = reverseExitThreshold;
            this.driveSpeedReverse = driveSpeedReverse;
            this.driveSpeedSlow = driveSpeedSlow;
        }

        // 根据传感器数据和车辆基准方向计算倒车时的转向角
        public float ComputeEscapeSteeringAngle(SensorManager sensorManager, Vector3 baseDir, float maxSteerAngle)
        {
            Vector2 baseDir2D = new Vector2(baseDir.x, baseDir.z).normalized;
            Vector2 repVec = Vector2.zero;
            int n = sensorManager.sensorAngles.Length;

            // 后传感器贡献
            for (int i = 0; i < n; i++)
            {
                if (sensorManager.sensorHitRear[i] && sensorManager.sensorDistRear[i] < sensorManager.sensorDistance)
                {
                    float w = (sensorManager.sensorDistance - sensorManager.sensorDistRear[i]) / sensorManager.sensorDistance;
                    float repMag = w * 10f; // 可调整的常数
                    Vector3 sensorDir3D = Quaternion.Euler(0f, sensorManager.sensorAngles[i], 0f) * baseDir;
                    repVec += -repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
                }
            }
            // 前传感器以较小权重计入
            for (int i = 0; i < n; i++)
            {
                if (sensorManager.sensorHitFront[i] && sensorManager.sensorDistFront[i] < sensorManager.sensorDistance)
                {
                    float w = (sensorManager.sensorDistance - sensorManager.sensorDistFront[i]) / sensorManager.sensorDistance;
                    float repMag = w * 10f;
                    Vector3 sensorDir3D = Quaternion.Euler(0f, sensorManager.sensorAngles[i], 0f) * baseDir;
                    repVec += -0.5f * repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
                }
            }
            if (repVec.magnitude < 0.001f)
            {
                // 当 repVec 近似为零时，简单根据左右平均距离确定方向
                float avgLeft = 0f, avgRight = 0f;
                int leftCount = 0, rightCount = 0;
                for (int i = 0; i < n; i++)
                {
                    if (sensorManager.sensorAngles[i] < 0)
                    {
                        avgLeft += sensorManager.sensorDistRear[i];
                        leftCount++;
                    }
                    else if (sensorManager.sensorAngles[i] > 0)
                    {
                        avgRight += sensorManager.sensorDistRear[i];
                        rightCount++;
                    }
                }
                avgLeft = (leftCount > 0) ? avgLeft / leftCount : sensorManager.sensorDistance;
                avgRight = (rightCount > 0) ? avgRight / rightCount : sensorManager.sensorDistance;
                return (avgLeft > avgRight) ? -maxSteerAngle : maxSteerAngle;
            }
            repVec.Normalize();
            float angle = Vector2.SignedAngle(baseDir2D, repVec);
            if (escapeReverseMode)
                angle = -angle;
            return Mathf.Clamp(angle, -maxSteerAngle, maxSteerAngle);
        }

        // 可添加其他判断倒车退出条件的方法……
        public bool ShouldExitReverseMode(float minFrontDistance)
        {
            return (minFrontDistance >= reverseExitThreshold || escapeReverseTimer >= maxReverseDuration);
        }
    }
}
