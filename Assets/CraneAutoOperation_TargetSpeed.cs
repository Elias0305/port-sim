using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AGXUnity;

public class CraneAutoOperation_TargetSpeed : MonoBehaviour
{
    [Header("==== 轮胎约束（带 TargetSpeedController） ====")]
    public List<Constraint> wheelConstraints = new List<Constraint>();

    [Header("==== 参考坐标 ====")]
    public Transform gripperTransform;
    public float craneStartX = 0f;

    [Header("==== 关键位置坐标 (沿X轴) ====")]
    public float containerCenterX = 50f;
    public float destinationCenterX = 150f;

    [Header("==== 行驶控制参数 ====")]
    public float slowDownDistance = 20f;
    public float stopDistance = 5f;
    public float fastSpeed = 5f;
    public float slowSpeed = 1f;

    [Header("==== 吊臂/伸缩杆/抓手 ====")]
    public Constraint boomConstraint;
    public Constraint rodLeftConstraint;
    public Constraint rodRightConstraint;
    public Constraint gripperLeftConstraint;
    public Constraint gripperRightConstraint;

    [Header("==== 高度/锁值目标 ====")]
    public float targetGripperY = 3f;
    public float gripperLowerHeight = 0f;
    public float containerDropHeight = 0f;
    public float gripperDropPos = 1.0f;

    [Header("==== 调整速度参数 ====")]
    public float boomAdjustSpeed = 1f;
    public float rodStep = 0.1f;
    public float slowRetractionStep = 0.1f;

    [Header("==== 多条约束同时控制 ====")]
    public List<Constraint> containerConstraints = new List<Constraint>();

    [Header("==== 倒车 & 卡车脚本 ====")]
    [Tooltip("起重机倒车时使用的负速度 (rad/s)")]
    public float craneReverseSpeed = -2f;
    [Tooltip("卡车自动驾驶脚本 (例如 AutoDriveWithReverseAndSlowDown)")]
    public AutoDriveWithReverseAndSlowDown truckScript;
    [Tooltip("是否在流程结束后自动启用卡车脚本（若不希望自动启用则设为 false）")]
    public bool autoEnableTruckOnFinish = true;

    private TargetSpeedController[] wheelSpeedControllers;
    private LockController boomLock;
    private LockController rodLeftLock;
    private LockController rodRightLock;
    private LockController gripperLeftLock;
    private LockController gripperRightLock;
    private float currentDrivingSpeed = 0f;

    private float GripperWorldX
    {
        get
        {
            if (gripperTransform == null)
            {
                Debug.LogWarning("gripperTransform 未设置，返回 transform.position.x");
                return transform.position.x;
            }
            return craneStartX - gripperTransform.localPosition.z;
        }
    }

    void Start()
    {
        // 初始化轮胎 TargetSpeedController
        wheelSpeedControllers = new TargetSpeedController[wheelConstraints.Count];
        for (int i = 0; i < wheelConstraints.Count; i++)
        {
            if (wheelConstraints[i] != null)
            {
                var ctrl = wheelConstraints[i].GetController<TargetSpeedController>();
                if (ctrl != null)
                {
                    ctrl.Enable = true;
                    wheelSpeedControllers[i] = ctrl;
                }
            }
        }

        // 获取各部件 LockController
        boomLock = boomConstraint != null ? boomConstraint.GetController<LockController>() : null;
        rodLeftLock = rodLeftConstraint != null ? rodLeftConstraint.GetController<LockController>() : null;
        rodRightLock = rodRightConstraint != null ? rodRightConstraint.GetController<LockController>() : null;
        gripperLeftLock = gripperLeftConstraint != null ? gripperLeftConstraint.GetController<LockController>() : null;
        gripperRightLock = gripperRightConstraint != null ? gripperRightConstraint.GetController<LockController>() : null;

        // 初始时禁用所有 containerConstraints
        DisableAllContainerConstraints();

        // 关闭卡车脚本（确保其 Start() 执行，然后手动禁用）
        if (truckScript != null)
        {
            truckScript.enabled = false;
            Debug.Log("<color=orange>Start: 卡车脚本已关闭</color>");
        }

        StartCoroutine(AutoOperationSequence());
    }

    private IEnumerator AutoOperationSequence()
    {
        // Step1: rods上升 -> targetGripperY
        Debug.Log("<color=cyan>=== Step1: 提升伸缩杆到 targetGripperY ===</color>");
        yield return StartCoroutine(SetRodsToTarget(targetGripperY, rodStep));

        // Step2: 行驶到集装箱
        Debug.Log("<color=cyan>=== Step2: 行驶到集装箱 ===</color>");
        yield return StartCoroutine(MoveToX(containerCenterX));

        // Step3: 调整吊臂使抓手X对齐集装箱中心
        Debug.Log("<color=cyan>=== Step3: 调整吊臂 ===</color>");
        yield return StartCoroutine(AdjustBoomToTargetX(containerCenterX));

        // Step4: 下降伸缩杆到 gripperLowerHeight，并启用所有 containerConstraints（开启抓取）
        Debug.Log("<color=cyan>=== Step4: 下降伸缩杆到 gripperLowerHeight 并启用抓取约束 ===</color>");
        yield return StartCoroutine(SetRodsToTarget(gripperLowerHeight, rodStep));
        EnableAllContainerConstraints();

        // Step5: 伸缩杆上升2m（提起集装箱）
        float pickUpLift = gripperLowerHeight + 2f;
        Debug.Log("<color=cyan>=== Step5: 伸缩杆上升2m ===</color>");
        yield return StartCoroutine(SetRodsToTarget(pickUpLift, rodStep));

        // Step6: 行驶到终点
        Debug.Log("<color=cyan>=== Step6: 行驶到终点 ===</color>");
        yield return StartCoroutine(MoveToX(destinationCenterX));

        // Step7: 慢速回缩 -> containerDropHeight，禁用 containerConstraints，再张开抓手
        Debug.Log("<color=cyan>=== Step7: 慢速回缩、禁用抓取约束、张开抓手 ===</color>");
        if (boomLock != null)
            yield return StartCoroutine(MovePrismaticLockWithStep(boomLock, boomLock.Position * 0.5f, slowRetractionStep));
        yield return StartCoroutine(SetRodsToTarget(containerDropHeight, slowRetractionStep));
        DisableAllContainerConstraints();
        yield return StartCoroutine(MovePrismaticLockWithStep(gripperLeftLock, gripperDropPos, slowRetractionStep));
        yield return StartCoroutine(MovePrismaticLockWithStep(gripperRightLock, gripperDropPos, slowRetractionStep));
        yield return StartCoroutine(SetRodsToTarget(containerDropHeight + 1.0f, slowRetractionStep));

        Debug.Log("<color=green>==== CraneAutoOperation 流程结束 ====</color>");

        // Step8: 起重机倒车，并根据 autoEnableTruckOnFinish 启用卡车脚本
        Debug.Log("<color=cyan>=== Step8: 起重机倒车，并启用卡车脚本 ===</color>");
        StartCraneReverseAndTruck();
    }

    private void StartCraneReverseAndTruck()
    {
        // 起重机倒车：设置所有轮胎速度为负
        SetAllWheelSpeed(-craneReverseSpeed);
        Debug.Log($"<color=orange>起重机开始倒车，速度={craneReverseSpeed}</color>");

        // 只有当 autoEnableTruckOnFinish 为 true 时，启用卡车脚本
        if (truckScript != null && autoEnableTruckOnFinish)
        {
            truckScript.enabled = true;
            Debug.Log("<color=orange>卡车脚本已启用</color>");
        }
    }

    #region 多条约束同时控制
    private void DisableAllContainerConstraints()
    {
        foreach (var c in containerConstraints)
        {
            if (c != null)
            {
                c.enabled = false;
                Debug.Log($"<color=red>Disable: {c.name} disabled.</color>");
            }
        }
    }

    private void EnableAllContainerConstraints()
    {
        foreach (var c in containerConstraints)
        {
            if (c != null)
            {
                c.enabled = true;
                Debug.Log($"<color=red>Enable: {c.name} enabled.</color>");
            }
        }
    }
    #endregion

    #region 行驶控制：基于抓手世界X
    private IEnumerator MoveToX(float targetX)
    {
        while (true)
        {
            float currentX = GripperWorldX;
            float dist = Mathf.Abs(targetX - currentX);
            if (dist < stopDistance)
            {
                SetAllWheelSpeed(0f);
                currentDrivingSpeed = 0f;
                Debug.Log($"[MoveToX] 到达目标X={targetX}, 距离={dist:F2}");
                break;
            }
            else if (dist < slowDownDistance)
            {
                float dir = (targetX - currentX) > 0 ? 1f : -1f;
                currentDrivingSpeed = slowSpeed * dir;
                SetAllWheelSpeed(currentDrivingSpeed);
            }
            else
            {
                float dir = (targetX - currentX) > 0 ? 1f : -1f;
                currentDrivingSpeed = fastSpeed * dir;
                SetAllWheelSpeed(currentDrivingSpeed);
            }
            yield return null;
        }
    }

    private void SetAllWheelSpeed(float speed)
    {
        foreach (var ctrl in wheelSpeedControllers)
        {
            if (ctrl != null)
                ctrl.Speed = speed;
        }
    }
    #endregion

    #region 同步调整左右伸缩杆 Lock 值
    private IEnumerator SetRodsToTarget(float target, float step)
    {
        if (rodLeftLock == null || rodRightLock == null)
            yield break;
        float EPS = 0.01f;
        float rodValue = rodLeftLock.Position;
        while (Mathf.Abs(rodValue - target) > EPS)
        {
            rodValue = Mathf.MoveTowards(rodValue, target, step);
            rodLeftLock.Position = rodValue;
            rodRightLock.Position = rodValue;
            yield return null;
        }
    }
    #endregion

    #region 调整吊臂(boom)
    private IEnumerator AdjustBoomToTargetX(float targetX)
    {
        if (boomLock == null)
            yield break;
        float EPS = 0.05f;
        while (Mathf.Abs(GripperWorldX - targetX-3) > EPS)
        {
            float dir = (targetX +3- GripperWorldX) > 0 ? 1f : -1f;
            boomLock.Position += dir * boomAdjustSpeed * Time.deltaTime;
            yield return null;
        }
    }
    #endregion

    #region 公共工具：以固定步长平滑移动 LockController.Position
    private IEnumerator MovePrismaticLockWithStep(LockController lockCtrl, float target, float step)
    {
        if (lockCtrl == null)
            yield break;
        float EPS = 0.01f;
        float current = lockCtrl.Position;
        while (Mathf.Abs(current - target) > EPS)
        {
            current = Mathf.MoveTowards(current, target, step);
            lockCtrl.Position = current;
            yield return null;
        }
    }
    #endregion
}
