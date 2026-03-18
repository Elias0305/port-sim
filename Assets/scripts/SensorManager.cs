// SensorManager.cs
using UnityEngine;

namespace MyGame.Sensors
{
    public class SensorManager
    {
        public float sensorDistance;
        public float[] sensorAngles;
        public int hitRequiredFrames;
        public int noHitReducePerFrame;
        public LayerMask obstacleLayerMask;

        // 前方传感器数据
        public bool[] sensorHitFront;
        public float[] sensorDistFront;
        public int[] sensorCountFront;
        public float[] prevSensorDistFront;

        // 后方传感器数据
        public bool[] sensorHitRear;
        public float[] sensorDistRear;
        public int[] sensorCountRear;
        public float[] prevSensorDistRear;

        private Rigidbody runkoBody;

        public SensorManager(Rigidbody runkoBody, float sensorDistance, float[] sensorAngles,
                             int hitRequiredFrames, int noHitReducePerFrame, LayerMask obstacleLayerMask,
                             /* 可传入前向校正角度以便计算 CorrectedForward */ object forwardCorrectionEulerPlaceholder)
        {
            this.runkoBody = runkoBody;
            this.sensorDistance = sensorDistance;
            this.sensorAngles = sensorAngles;
            this.hitRequiredFrames = hitRequiredFrames;
            this.noHitReducePerFrame = noHitReducePerFrame;
            this.obstacleLayerMask = obstacleLayerMask;

            int n = sensorAngles.Length;
            sensorHitFront = new bool[n];
            sensorDistFront = new float[n];
            sensorCountFront = new int[n];
            prevSensorDistFront = new float[n];

            sensorHitRear = new bool[n];
            sensorDistRear = new float[n];
            sensorCountRear = new int[n];
            prevSensorDistRear = new float[n];

            for (int i = 0; i < n; i++)
            {
                sensorHitFront[i] = false;
                sensorDistFront[i] = sensorDistance;
                sensorCountFront[i] = 0;
                prevSensorDistFront[i] = sensorDistance;
                sensorHitRear[i] = false;
                sensorDistRear[i] = sensorDistance;
                sensorCountRear[i] = 0;
                prevSensorDistRear[i] = sensorDistance;
            }
        }

        // 前方传感器检测
        public void PerformSensorDetectionFront(Vector3 pivotPos, Vector3 correctedForward)
        {
            int n = sensorAngles.Length;
            for (int i = 0; i < n; i++)
            {
                float ang = sensorAngles[i];
                Vector3 dir = Quaternion.Euler(0f, ang, 0f) * correctedForward;
                bool hit = Physics.Raycast(pivotPos, dir, sensorDistance, obstacleLayerMask);
                sensorCountFront[i] = UpdateHitCount(sensorCountFront[i], hit);
                sensorHitFront[i] = (sensorCountFront[i] >= hitRequiredFrames);
                if (hit)
                {
                    RaycastHit hitInfo;
                    if (Physics.Raycast(pivotPos, dir, out hitInfo, sensorDistance, obstacleLayerMask))
                        sensorDistFront[i] = hitInfo.distance;
                }
                else
                {
                    sensorDistFront[i] = sensorDistance;
                }
            }
        }

        // 后方传感器检测
        public void PerformSensorDetectionRear(Vector3 pivotPos, Vector3 correctedForward)
        {
            int n = sensorAngles.Length;
            for (int i = 0; i < n; i++)
            {
                float ang = sensorAngles[i];
                Vector3 dir = Quaternion.Euler(0f, ang, 0f) * correctedForward;
                bool hit = Physics.Raycast(pivotPos, dir, sensorDistance, obstacleLayerMask);
                sensorCountRear[i] = UpdateHitCount(sensorCountRear[i], hit);
                sensorHitRear[i] = (sensorCountRear[i] >= hitRequiredFrames);
                if (hit)
                {
                    RaycastHit hitInfo;
                    if (Physics.Raycast(pivotPos, dir, out hitInfo, sensorDistance, obstacleLayerMask))
                        sensorDistRear[i] = hitInfo.distance;
                }
                else
                {
                    sensorDistRear[i] = sensorDistance;
                }
            }
        }

        private int UpdateHitCount(int oldCount, bool hit)
        {
            int newCount = oldCount;
            if (hit) newCount++;
            else newCount -= noHitReducePerFrame;
            return (newCount < 0) ? 0 : newCount;
        }
    }
}
