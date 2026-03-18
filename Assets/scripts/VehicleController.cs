// VehicleController.cs
using UnityEngine;
using AGXUnity;

namespace MyGame.VehicleControl
{
    public class VehicleController
    {
        private Constraint frontAxleLockConstraint;
        private Constraint[] speedConstraints;
        private Rigidbody runkoBody;
        private Vector3 forwardCorrectionEuler;
        private float minSpeedThreshold;

        public VehicleController(Rigidbody runkoBody, Constraint frontAxleLockConstraint,
                                 Constraint[] speedConstraints, Vector3 forwardCorrectionEuler, float minSpeedThreshold)
        {
            this.runkoBody = runkoBody;
            this.frontAxleLockConstraint = frontAxleLockConstraint;
            this.speedConstraints = speedConstraints;
            this.forwardCorrectionEuler = forwardCorrectionEuler;
            this.minSpeedThreshold = minSpeedThreshold;
        }

        public Vector3 CorrectedForward
        {
            get
            {
                if (runkoBody == null) return Vector3.forward;
                return runkoBody.transform.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
            }
        }

        public Vector3 GetVelocityDirection()
        {
            if (runkoBody == null) return Vector3.forward;
            Rigidbody rb = runkoBody.GetComponent<Rigidbody>();
            if (rb == null) return Vector3.forward;
            Vector3 vel = rb.linearVelocity;
            return (vel.magnitude > minSpeedThreshold) ? vel.normalized : runkoBody.transform.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
        }

        public void SetFrontAxleAngle(float angleDeg)
        {
            if (frontAxleLockConstraint == null) return;
            var lockCtrl = frontAxleLockConstraint.GetController<LockController>(Constraint.ControllerType.Rotational);
            if (lockCtrl != null)
            {
                lockCtrl.Enable = true;
                lockCtrl.Position = angleDeg * Mathf.Deg2Rad;
            }
        }

        public void SetAllWheelSpeed(float speed)
        {
            foreach (var constraint in speedConstraints)
            {
                if (constraint == null) continue;
                var speedCtrl = constraint.GetController<TargetSpeedController>();
                if (speedCtrl != null)
                {
                    speedCtrl.Enable = true;
                    speedCtrl.Speed = speed;
                }
            }
        }

        public void StopCar()
        {
            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(0f);
        }

        public float SmoothSteeringAngle(float currentAngle, float desiredAngle, float steeringSmoothing, float maxSteeringStep)
        {
            float delta = desiredAngle - currentAngle;
            float factor = steeringSmoothing;
            float maxDelta = maxSteeringStep * factor;
            return currentAngle + Mathf.Clamp(delta, -maxDelta, maxDelta);
        }
    }
}
