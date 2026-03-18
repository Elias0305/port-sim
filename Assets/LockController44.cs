// ConstraintStepper.cs
using System.Collections;
using UnityEngine;
using AGXUnity;

public class ConstraintStepper : MonoBehaviour
{
    [Header("把你的 Gripper_constraint 拖到这里")]
    public Constraint target;

    [Header("Rotational=转动铰链；Translational=直线滑块")]
    public Constraint.ControllerType controllerType = Constraint.ControllerType.Rotational;

    [Tooltip("每步加多少：转动用弧度(比如0.001≈0.057°)，直线用米(比如0.001=1mm)")]
    public float step = 0.001f;

    [Tooltip("每步之间的间隔秒")]
    public float interval = 0.02f;

    Coroutine _co;

    void OnEnable()
    {
        if (target == null) Debug.LogError("[Stepper] 请把 Constraint 拖到 target");
    }

    // 开始连续“往上加”
    public void StartStepUp()
    {
        if (_co == null) _co = StartCoroutine(Stepper(+1));
    }

    // 停止
    public void StopStep()
    {
        if (_co != null) { StopCoroutine(_co); _co = null; }
    }

    IEnumerator Stepper(int sign)
    {
        var lockCtrl = target.GetController<LockController>(controllerType);
        if (lockCtrl == null) { Debug.LogError("[Stepper] 没找到 LockController"); yield break; }

        while (true)
        {
            lockCtrl.Position += sign * step;
            Debug.Log($"[Stepper] pos={lockCtrl.Position:F6}");
            yield return new WaitForSeconds(interval);
        }
    }

    // 也支持按键：按“= / +”开始加，松开停止；按“-”开始减，松开停止
    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.Plus)) StartStepUp();
        if (Input.GetKeyUp(KeyCode.Equals) || Input.GetKeyUp(KeyCode.Plus)) StopStep();

        if (Input.GetKeyDown(KeyCode.Minus))
        {
            if (_co == null) _co = StartCoroutine(Stepper(-1));
        }
        if (Input.GetKeyUp(KeyCode.Minus)) StopStep();
    }
}
