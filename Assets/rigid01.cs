using UnityEngine;
using AGXUnity;  // Make sure you have 'using AGXUnity' so we can access Constraint, etc.

public class SimpleCarController : MonoBehaviour
{
    // ----- Rear wheels: used for driving -----
    [Header("Rear Wheel Constraints (Drive)")]
    public Constraint leftRearWheel;    // Assign in Inspector
    public Constraint rightRearWheel;   // Assign in Inspector

    // ----- Front wheels: used for steering (optional) -----
    [Header("Front Wheel Constraints (Steering)")]
    public Constraint leftFrontWheel;   // Assign in Inspector
    public Constraint rightFrontWheel;  // Assign in Inspector

    [Header("Car Settings")]
    public float driveSpeed = 10f;   // rad/s or "target speed" for driving wheels
    public float steerAngle = 30f;   // degrees for front wheel steering

    // We'll read basic keyboard input: W/S for forward/back, A/D for left/right
    void Update()
    {
        // ----- 1. Driving Control (Rear Wheels) -----
        float vertical = Input.GetAxis("Vertical");  // W=+1, S=-1
        float targetSpeed = vertical * driveSpeed;

        // Each rear wheel's hinge constraint should have a TargetSpeedController
        if (leftRearWheel != null)
        {
            var speedController = leftRearWheel.GetController<TargetSpeedController>();
            if (speedController != null)
            {
                speedController.Enable = true;         // Enable the speed controller
                speedController.Speed = targetSpeed;   // rad/s
            }
        }

        if (rightRearWheel != null)
        {
            var speedController = rightRearWheel.GetController<TargetSpeedController>();
            if (speedController != null)
            {
                speedController.Enable = true;
                speedController.Speed = targetSpeed;
            }
        }

        // ----- 2. Steering Control (Front Wheels) -----
        float horizontal = Input.GetAxis("Horizontal"); // A=-1, D=+1
        float desiredAngle = horizontal * steerAngle;   // e.g., -30бу to +30бу

        // We'll assume you have a LockController or Rotational Lock
        // that sets the front wheels' local rotation angle.
        if (leftFrontWheel != null)
        {
            var lockController = leftFrontWheel.GetController<LockController>(Constraint.ControllerType.Rotational);
            if (lockController != null)
            {
                // In degrees:
                lockController.Position = desiredAngle;
            }
        }

        if (rightFrontWheel != null)
        {
            var lockController = rightFrontWheel.GetController<LockController>(Constraint.ControllerType.Rotational);
            if (lockController != null)
            {
                lockController.Position = desiredAngle;
            }
        }
    }
}
