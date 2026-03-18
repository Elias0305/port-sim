using System.Collections;
using UnityEngine;
using AGXUnity;

public class ReachStackerManager : MonoBehaviour
{
    [Header("AGX Prismatic Constraints")]
    // 吊臂（与爪连接部分）的 Prismatic 约束
    public Constraint boomConstraint;
    // 左侧伸缩杆的 Prismatic 约束
    public Constraint rodLeftConstraint;
    // 右侧伸缩杆的 Prismatic 约束
    public Constraint rodRightConstraint;

    [Header("Target Positions (in meters)")]
    // 吊臂目标伸长距离
    public float boomTarget = 5.0f;
    // 左右伸缩杆目标位置（升起高度）
    public float rodLeftTarget = 2.0f;
    public float rodRightTarget = 2.0f;

    [Header("Movement Speeds (m/s)")]
    public float boomSpeed = 1.0f;
    public float rodSpeed = 1.0f;

    // 当前锁定位置记录
    private float currentBoom = 0.0f;
    private float currentRodLeft = 0.0f;
    private float currentRodRight = 0.0f;

    // 当与目标值差距小于此值时，视为到达目标
    private const float EPSILON = 0.01f;

    // 存储各 Constraint 对应的 LockController（通过 GetController 获取）
    private LockController boomLock;
    private LockController rodLeftLock;
    private LockController rodRightLock;

    void Start()
    {
        // 初始化吊臂 LockController
        if (boomConstraint != null)
        {
            boomLock = boomConstraint.GetController<LockController>();
            if (boomLock == null)
                Debug.LogError("吊臂 Constraint 没有 LockController，请在 Inspector 中添加 LockController！");
            else
            {
                boomLock.Enable = true;
                boomLock.Position = 0.0f;
            }
        }
        else
        {
            Debug.LogError("未指定吊臂 Constraint！");
        }

        // 初始化左侧伸缩杆 LockController
        if (rodLeftConstraint != null)
        {
            rodLeftLock = rodLeftConstraint.GetController<LockController>();
            if (rodLeftLock == null)
                Debug.LogError("左侧伸缩杆 Constraint 没有 LockController，请在 Inspector 中添加 LockController！");
            else
            {
                rodLeftLock.Enable = true;
                rodLeftLock.Position = 0.0f;
            }
        }
        else
        {
            Debug.LogError("未指定左侧伸缩杆 Constraint！");
        }

        // 初始化右侧伸缩杆 LockController
        if (rodRightConstraint != null)
        {
            rodRightLock = rodRightConstraint.GetController<LockController>();
            if (rodRightLock == null)
                Debug.LogError("右侧伸缩杆 Constraint 没有 LockController，请在 Inspector 中添加 LockController！");
            else
            {
                rodRightLock.Enable = true;
                rodRightLock.Position = 0.0f;
            }
        }
        else
        {
            Debug.LogError("未指定右侧伸缩杆 Constraint！");
        }

        // 启动顺序动作：先伸长吊臂，再同时升起左右伸缩杆
        StartCoroutine(SequenceRoutine());
    }

    // 顺序执行动作的协程：先伸长吊臂，再升起伸缩杆
    private IEnumerator SequenceRoutine()
    {
        yield return StartCoroutine(MoveRods());
        yield return StartCoroutine(MoveBoom());

    }



    // 逐帧平滑更新左右伸缩杆 Lock 的 Position
    private IEnumerator MoveRods()
    {
        while ((Mathf.Abs(currentRodLeft - rodLeftTarget) > EPSILON) ||
               (Mathf.Abs(currentRodRight - rodRightTarget) > EPSILON))
        {
            currentRodLeft = Mathf.MoveTowards(currentRodLeft, rodLeftTarget, rodSpeed * Time.deltaTime);
            currentRodRight = Mathf.MoveTowards(currentRodRight, rodRightTarget, rodSpeed * Time.deltaTime);

            if (rodLeftLock != null)
                rodLeftLock.Position = currentRodLeft;
            if (rodRightLock != null)
                rodRightLock.Position = currentRodRight;

            yield return null;
        }
    }
    // 逐帧平滑更新吊臂 Lock 的 Position
    private IEnumerator MoveBoom()
    {
        while (Mathf.Abs(currentBoom - boomTarget) > EPSILON)
        {
            currentBoom = Mathf.MoveTowards(currentBoom, boomTarget, boomSpeed * Time.deltaTime);
            if (boomLock != null)
                boomLock.Position = currentBoom;
            yield return null;
        }
    }
}
