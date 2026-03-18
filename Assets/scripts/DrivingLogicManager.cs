/*
// DrivingLogicManager.cs
using UnityEngine;
using MyGame.PathPlanning;
using MyGame.Sensors;

namespace MyGame.VehicleControl
{
    public class DrivingLogicManager
    {
        public float maxSteerAngle;
        public float driveSpeedFast;
        public float driveSpeedSlow;
        public float arriveThreshold;
        public float finalApproachThreshold;
        public float updateInterval;
        public float startupSlowTime;
        public float steeringSmoothing;
        public float maxSteeringStep;
        public float minSpeedThreshold;

        public float startupTimer = 0f;
        public float lastUpdateTime = 0f;
        public bool hasArrived = false;
        public float accumulatedTime = 0f;
        public float currentSteeringAngle = 0f;

        // 保留唯一的构造函数
        public DrivingLogicManager(
            float maxSteerAngle,
            float driveSpeedFast,
            float driveSpeedSlow,
            float arriveThreshold,
            float finalApproachThreshold,
            float updateInterval,
            float startupSlowTime,
            float steeringSmoothing,
            float maxSteeringStep,
            float minSpeedThreshold)
        {
            this.maxSteerAngle = maxSteerAngle;
            this.driveSpeedFast = driveSpeedFast;
            this.driveSpeedSlow = driveSpeedSlow;
            this.arriveThreshold = arriveThreshold;
            this.finalApproachThreshold = finalApproachThreshold;
            this.updateInterval = updateInterval;
            this.startupSlowTime = startupSlowTime;
            this.steeringSmoothing = steeringSmoothing;
            this.maxSteeringStep = maxSteeringStep;
            this.minSpeedThreshold = minSpeedThreshold;
        }

        public void UpdateDrivingLogic(
            Vector3 currentPos,
            Vector2 currentPos2D,
            Vector2 destination2D,
            ref bool escapeReverseMode,
            ref float escapeReverseTimer,
            ref bool reverseDueToProgressFailure,
            ReverseModeController reverseController,
            SensorManager sensorManager,
            VehicleController vehicleController,
            PathPlanningManager pathManager)
        {
            float distToDest = Vector2.Distance(currentPos2D, destination2D);

            if (distToDest < arriveThreshold)
            {
                vehicleController.StopCar();
                hasArrived = true;
                Debug.Log("Arrived at destination.");
                return;
            }
            bool finalApproach = (distToDest < finalApproachThreshold);

            // 从路径规划中获取当前目标点
            Vector2 temporaryTarget = pathManager.GetCurrentTarget(currentPos2D, destination2D);

            // 启动阶段先保持慢速
            if (startupTimer < startupSlowTime && !escapeReverseMode)
            {
                vehicleController.SetAllWheelSpeed(driveSpeedSlow);
                Debug.Log($"Startup slow drive: time={startupTimer:F2}");
                return;
            }

            // 示例：简单计算车辆正向与目标方向的夹角
            Vector2 forwardDir2D = new Vector2(vehicleController.CorrectedForward.x, vehicleController.CorrectedForward.z).normalized;
            Vector2 targetDir2D = (temporaryTarget - currentPos2D).normalized;
            float desiredAngle = Vector2.SignedAngle(forwardDir2D, targetDir2D);
            currentSteeringAngle = vehicleController.SmoothSteeringAngle(currentSteeringAngle, desiredAngle, steeringSmoothing, maxSteeringStep);

            // 根据距离选择车速
            float chosenSpeed = (distToDest < finalApproachThreshold) ? driveSpeedSlow : driveSpeedFast;
            vehicleController.SetFrontAxleAngle(currentSteeringAngle);
            vehicleController.SetAllWheelSpeed(chosenSpeed);

            accumulatedTime += updateInterval;
            startupTimer += updateInterval;
            lastUpdateTime += updateInterval;
        }
    }
}
*/