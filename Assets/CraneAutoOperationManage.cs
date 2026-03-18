using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AGXUnity;
using AGXUnity.Collide;
using MyGame;               // <-- 如果 CraneClass 在 MyPort 下

/// <summary>
/// 针对后轮控制转向并添加爪子与集装箱角度一致的 CraneAutoOperationManager
/// </summary>
public class CraneAutoOperationManager : MonoBehaviour
{
    #region

    private Transform targetDropTruck;     // 放置目标卡车的 Transform
    public float dropStopDistance = 0.5f; // 靠近放置卡车的停止距离

    [Header("=== Vehicle & Rear-Wheel Steering ===")]
    [Tooltip("Constraint controlling the rear-wheel steering hinge")] public Constraint steeringConstraint;
    [Tooltip("Driving wheel speed constraints (TargetSpeedController on wheels)")] public List<Constraint> wheelConstraints;
    public float maxSteerAngleDeg = 30f;
    public float steerKp = 4.0f;
    public float steerSmoothSpeed = 60f;
    public float fastSpeed = 6f;
    public float slowSpeed = 1f;
    public float reverseSpeed = 3f;
    public float stopDistance = 0.5f;
    public float slowDownDistance = 3f;
    public float reverseDistance = 0.8f;
    public float reverseAngleThreshold = 30f;
    public float reverseTimeout = 1.5f;

    [Header("=== Crane Parts ===")]
    public Constraint boomConstraint;
    public Constraint rodLeftConstraint;
    public Constraint rodRightConstraint;
    public Constraint cantileverHinge;
    public Constraint cantileverHinge1;

    public Constraint gripperLeftConstraint;
    public Constraint gripperRightConstraint;
    public List<Constraint> gripperAttachConstraints;

    [Header("=== Heights & Margins ===")]
    public float travelRodHeight = 3f;
    public float pickupClearance = 0.1f;
    public float pickLiftAdditional = 2f;
    public float gripperMargin = 0.1f;

    [Header("=== Alignment Settings ===")]
    public float boomStep = 0.02f;
    public float rodStep = 0.02f;
    public float clawStep = 0.01f;

    [Header("=== Reference Points ===")]
    public Transform leftGripperRef;
    public Transform rightGripperRef;
    public Transform leftContainerRef;
    public Transform rightContainerRef;

    [Header("=== Crane Yaw Rotation ===")]
    public float cantTurnSpeedDeg = 5f;

    [Header("=== Diagnostics ===")]
    public Transform craneTransform;
    public Transform gripperTransform;
    public Transform gripperTransform01;

    [Header("=== Front Wheel References ===")]
    public AGXUnity.RigidBody frontLeftWheelBody;
    public AGXUnity.RigidBody frontRightWheelBody;

    [Header("=== Velocity Reference ===")]
    [Tooltip("当速度低于此阈值时，退回使用 transform.forward 作为方向参考")]
    public float minSpeedThreshold = 0.1f;

    [Header("=== Drop Timing Settings ===")]
    [Tooltip("卸货点（世界坐标）。若留空，则用 targetDropTruck 的位置。")]
    public Transform dropPoint;
    [Tooltip("卡车距离卸货点多近时，认为已到位（米）")]
    public float truckArrivalThreshold = 1.0f;
    [Tooltip("最大等待时间（秒），超时就直接放箱）")]
    public float waitForTruckTimeout = 60f;

    // Controllers
    private LockController steerLock;
    private TargetSpeedController[] wheelCtrls;
    private LockController boomLock, rodLk, rodRk, cantLock, cantLock1, gripLLock, gripRLock;

    private Transform targetContainer;
    [HideInInspector]
    public bool isOperating = false;
    private float currentSteerDeg = 0f;
    // 记录一开始的起点
    private Vector3 initialPoint;
    private Transform startTarget;
    // 记录当前任务分配到的卡车 ID
    private int assignedTruckID = -1;
    // 缓存卡车的自动驾驶脚本引用
    private AutoDriveWithReverseAndSlowDown truckDrive;

    /// <summary>Fired when this crane has container lifted and is ready for truck pickup.</summary>
    public event System.Action<int /*craneID*/, int /*truckID*/, Vector2 /*pickupPos*/> OnReadyForPickup;

    /// <summary>Fired when this crane has moved container to drop-height and is ready for truck drop-off.</summary>
    public event System.Action<int, int, Vector2> OnReadyForDropoff;
    [Header("=== Home / Return ===")]
    public Transform homePoint;  // 可在Inspector手动指定；不指定则自动生成

    public enum CraneClass { A, B }

    [Header("=== Crane Identity ===")]
    [Tooltip("起重机分类：A=堆场→卡车，B=卡车→堆场")]
    public CraneClass craneClass = CraneClass.A;

    [Tooltip("本机唯一编号，由中控系统分配或手动输入")]
    public int craneID = 0;

    [Header("=== Cantilever Align ===")]
    public float cantAlignEpsDeg = 1.0f;      // 角度误差容忍
    public float cantAlignMaxTime = 3.0f;     // 单次对齐最大等待


    [Header("=== B-Class Crane Settings ===")]
    [Tooltip("B 类起重机把箱子放到堆场的固定点列表，一排三个，之后下一排")]
    // === B-Crane stacking ===
    public Transform[] truckdropPoints;
    // [HideInInspector]
    public Transform[] bStackPoints;        // 堆位(按顺序循环用)，放在“2点”区域外的安全地带
    private int[] bStackLayers;
    [SerializeField] private int maxLayersPerStack = 2;  // 每个堆位最多几层

    public Transform bRetreatPoint;         // 起重机取箱后先后退到此处(留出通道，可选)
    public float truckClearRadius = 18f;    // 等卡车离开半径
    public Transform stackTemplate;         // 可选：样品箱/模板(决定朝向与高度)
    public int bRowLen = 4;                 // 一排几个(需要时可用)
    private int bNextStackIndex = 0;

    private bool _truckArrivedAtPickup = false;

    [Header("Carry (no AGX)")]
    public bool useAGXAttach = false;           // 关：用挂载；开：用AGX约束

    private Transform carried;                 // 正在被抓的箱子
    private AGXUnity.RigidBody carriedRB;      // 这个箱子的 AGX 刚体
    private bool carrying;
    private Vector3 carriedLocalPos;
    private Quaternion carriedLocalRot;



    // 开关：不想刷日志时改成 false
    [Header("=== Trailer Markers ===")]
    public string trailerNodeName = "Trailer";
    public string cubeNodeName = "Cube";
    public string cubeUpName = "Cube up";
    public string cubeDownName = "Cube down";

    public bool debugTrailerRefs = true;
    public void BindAssignedTruck(int id) { assignedTruckID = id; }

    private static string V30(Vector3 v) => $"({v.x:F2},{v.y:F2},{v.z:F2})";
    private void DBG(string s) { if (debugTrailerRefs) Debug.Log(s); }


    [SerializeField] Constraint chassisGroundLock;   // 拖到 Inspector，默认 disabled

    void SetPark(bool on)
    {
        if (chassisGroundLock != null) chassisGroundLock.enabled = on;
    }

    public void NotifyTruckArrivedAtPickup(int truckID)
    {
        if (truckID == this.assignedTruckID)
        {
            _truckArrivedAtPickup = true;

            // 通知KPI：卡车到达A
            if (KPIManager.Instance != null && craneClass == CraneClass.A)
            {
                KPIManager.Instance.OnTruckArrivedAtA(truckID, craneID);
            }
        }
    }
    private static string V3(Vector3 v) => $"({v.x:F2},{v.y:F2},{v.z:F2})";
    private static string V2(Vector2 v) => $"({v.x:F2},{v.y:F2})";

    // 字段（放在字段区）
    [Header("=== Cargo Mount (simple) ===")]
    public bool mountAsKinematic = true;
    private Transform mountedParent;           // 记录拖车的 Cube
    private AGXUnity.RigidBody mountedRB;     // 记录箱子的 RigidBody
    public float mountClearance = 0.05f;   // 贴合甲板时的微小间隙
    public float mountClearance01 = 0.05f;   // 贴合甲板时的微小间隙

    [Header("=== Trailer Deck ===")]
    public float deckTopOffset = 0.00f;   // 甲板顶面相对 Cube up/down 的补偿（米）
    [Header("=== Boom Align ===")]
    [Tooltip("1=原方向，-1=反方向")]
    [SerializeField] private int boomAlignSign = 1;   // Inspector 设置 1 或 -1
    private int BoomSign => (boomAlignSign >= 0) ? 1 : -1;
    [Header("=== Abstract Service Mode ===")]
    public bool abstractServiceMode = true;
    public float loadServiceSec = 20f;     // A机装车服务时间
    public float unloadServiceSec = 20f;   // B机卸车服务时间
    public bool hideSourceContainerOnLoad = true;

    private int assignedContainerID = -1;

    // --- B crane arrival signal ---
    private bool _truckArrivedAtYard = false;   // 卡车已到 B 机的停车位
                                                // 启动 B 类起重机的卸箱流程（由中控调用）
    public void BeginYardJob(int truckID, Transform truckTf)
    {
        assignedTruckID = truckID;
        targetDropTruck = truckTf;
        _truckArrivedAtYard = false;
        isOperating = true;

        // 缓存 truckDrive
        truckDrive = targetDropTruck.GetComponent<AutoDriveWithReverseAndSlowDown>();

        if (abstractServiceMode)
            StartCoroutine(AbstractBUnloadFlow());
        else
            StartCoroutine(BOperationSequence());
    }

    public void NotifyTruckArrivedAtYard(int truckID)
    {
        if (truckID == assignedTruckID)
        {
            _truckArrivedAtYard = true;
            Debug.Log($"[B-Crane {craneID}] Truck {truckID} arrived at drop point.");
        }
    }


    // --- Home pose snapshot (A/B通用) ---
    private float _homeBoomPos, _homeCantDeg, _homeRodHeight;


    // 平滑回到“初始姿态”
    private IEnumerator RestoreHomePose()
    {
        // 杆先抬到安全高度再复位 boom/cant
        yield return AdjustRods(Mathf.Max(_homeRodHeight, 1.30f));

        if (boomLock != null)
        {
            while (Mathf.Abs(boomLock.Position - _homeBoomPos) > 0.01f)
            {
                boomLock.Position = Mathf.MoveTowards(boomLock.Position, _homeBoomPos, boomStep);
                yield return null;
            }
        }
        if (cantLock != null)
        {
            float now = cantLock.Position * Mathf.Rad2Deg;
            while (Mathf.Abs(now - _homeCantDeg) > 0.1f)
            {
                now = Mathf.MoveTowards(now, _homeCantDeg, cantTurnSpeedDeg * Time.deltaTime);
                cantLock.Position = now * Mathf.Deg2Rad;
                cantLock1.Position = cantLock.Position;
                yield return null;
            }
        }
        // 再把杆落回home（若需要）
        if (_homeRodHeight > 0f)
            yield return AdjustRods(_homeRodHeight);
    }




    private void AttachContainerToTruck()
    {
        // 不用 AGX 连接：直接挂到挂车中心，并把 Y 顶到甲板面
        Transform center, upRef, downRef;
        if (!TryGetTrailerRefs(out center, out upRef, out downRef) || targetContainer == null)
            return;

        // 1) 用 up/down 的最高点作为“甲板顶面”，再加可调补偿
        float deckY = Mathf.Max(upRef.position.y, downRef.position.y) + deckTopOffset;

        // 2) 算出箱子半高（世界）
        Bounds b = GetHierarchyBounds(targetContainer);
        float halfH = b.extents.y;

        // 3) 关掉箱子的 AGX 刚体，避免被解算继续拉扯
        var rb = ResolveContainerRB(targetContainer);
        if (rb != null) rb.enabled = false;

        // 4) 解除与爪子的关系
        if (useAGXAttach) SetAttach(false);  // 保险
        DetachContainerFromGripper();

        // 5) 设父节点为挂车中心（保持世界位姿），然后把世界 Y 顶到“甲板顶 + 半高 + 间隙”
        targetContainer.SetParent(center, true);
        var p = targetContainer.position;
        p.y = deckY + halfH + mountClearance;
        targetContainer.position = p;
        // 6) 关键：把箱子中心线吸附到拖车中心线（只消横向偏移）
        Vector3 a = upRef.position; a.y = 0f;
        Vector3 b2 = downRef.position; b2.y = 0f;
        Vector3 u = (b2 - a);
        if (u.sqrMagnitude < 1e-6f) u = center.forward;
        u.y = 0f; u.Normalize();

        // 拖车中心线的横向法线 n（XZ）
        Vector3 n = new Vector3(-u.z, 0f, u.x);

        // 箱子中心（优先用左右参考点；没有就用 bounds.center）
        Vector3 boxCenter = GetBoxCenterWorld(targetContainer);
        boxCenter.y = 0f;

        Vector3 centerXZ = center.position; centerXZ.y = 0f;

        // 横向误差：箱子中心到拖车中心线的距离（带符号）
        float latErr = Vector3.Dot(boxCenter - centerXZ, n);

        // 把箱子往 -n 方向推回中心线
        if (Mathf.Abs(latErr) > 0.001f)
        {
            Vector3 shift = -n * latErr;
            var pp = targetContainer.position;
            pp.x += shift.x;
            pp.z += shift.z;
            targetContainer.position = pp;
            Debug.Log($"[CraneAuto] Snap-to-centerline: latErr={latErr:F3}m, shift=({shift.x:F3},{shift.z:F3})");
        }

        Debug.Log($"[CraneAuto] Mount on deck. deckY={deckY:F3}, halfH={halfH:F3}, y={p.y:F3}");
    }
    private Vector3 GetBoxCenterWorld(Transform box)
    {
        if (box == null) return Vector3.zero;

        // 优先：leftrefcon/rightrefcon（你项目里存在）
        Transform L = FindDeepChild(box, "leftrefcon") ?? FindDeepChildStartsWith(box, "leftrefcon");
        Transform R = FindDeepChild(box, "rightrefcon") ?? FindDeepChildStartsWith(box, "rightrefcon");
        if (L != null && R != null) return 0.5f * (L.position + R.position);

        // 退化：bounds center
        return GetHierarchyBounds(box).center;
    }

    // 计算任意物体层级的整体包围盒（优先 Renderer，其次 Collider）
    private static Bounds GetHierarchyBounds(Transform t)
    {
        var rends = t.GetComponentsInChildren<Renderer>();
        if (rends.Length > 0)
        {
            var b = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) b.Encapsulate(rends[i].bounds);
            return b;
        }
        var cols = t.GetComponentsInChildren<Collider>();
        if (cols.Length > 0)
        {
            var b = cols[0].bounds;
            for (int i = 1; i < cols.Length; i++) b.Encapsulate(cols[i].bounds);
            return b;
        }
        // 没有渲染器/碰撞体就退回当前位置一个极小盒
        return new Bounds(t.position, Vector3.one * 0.01f);
    }


    // 解除挂接
    private void DetachContainerFromTruck()
    {
        if (!mountAsKinematic) return;
        if (targetContainer != null && targetContainer.parent == mountedParent)
            targetContainer.SetParent(null, true);
        if (mountedRB != null) mountedRB.enabled = true;                  // 重新进入模拟
        mountedParent = null; mountedRB = null;
        Debug.Log("[CraneAuto] Container unmounted from trailer.");
    }
    // === 把左右爪子回到中位（Z 向回中）===
    private IEnumerator AlignClawsToHomeZ()
    {
        if (gripLLock == null || gripRLock == null) yield break;

        // 以两侧锁的“平均值”为中位，这里目标统一回到 0
        while (Mathf.Abs(gripLLock.Position) > 1e-3f || Mathf.Abs(gripRLock.Position) > 1e-3f)
        {
            float l = Mathf.MoveTowards(gripLLock.Position, 0f, clawStep);
            float r = Mathf.MoveTowards(gripRLock.Position, 0f, clawStep);
            gripLLock.Position = l;
            gripRLock.Position = r;
            yield return null;
        }
    }
    private IEnumerator AlignboomToHome()
    {
        if (boomLock != null)
        {
            while (Mathf.Abs(boomLock.Position - _homeBoomPos) > 0.01f)
            {
                boomLock.Position = Mathf.MoveTowards(boomLock.Position, _homeBoomPos, boomStep);
                yield return null;
            }

        }
    }
    #endregion
    void Start()
    {
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Debug.unityLogger.logEnabled = false;

        // 用车身位置或手动指定的 homePoint 作为“回起点”
        if (homePoint == null)
        {
            var go = new GameObject($"{name}_Home");
            go.transform.position = transform.position;
            go.transform.rotation = transform.rotation;
            homePoint = go.transform;
        }
        // startTarget = homePoint;


        // if (craneTransform == null)
        //     craneTransform = transform.root;

        if (steeringConstraint != null)
            steerLock = steeringConstraint.GetController<LockController>(Constraint.ControllerType.Rotational);

        wheelCtrls = new TargetSpeedController[wheelConstraints.Count];
        for (int i = 0; i < wheelConstraints.Count; i++)
            if (wheelConstraints[i] != null)
                wheelCtrls[i] = wheelConstraints[i].GetController<TargetSpeedController>();

        boomLock = GetLock(boomConstraint);
        rodLk = GetLock(rodLeftConstraint);
        rodRk = GetLock(rodRightConstraint);
        cantLock = GetLock(cantileverHinge);
        cantLock1 = GetLock(cantileverHinge1);
        gripLLock = GetLock(gripperLeftConstraint);
        gripRLock = GetLock(gripperRightConstraint);

        SetAttach(false);


        isOperating = false;
        // 向中控注册自己，等待 AssignTask() 被调用
        CentralDispatcher.Instance.RegisterCrane(this);

        if (boomLock != null) _homeBoomPos = boomLock.Position;
        if (cantLock != null) _homeCantDeg = cantLock.Position * Mathf.Rad2Deg;
        _homeRodHeight = (rodLk != null ? rodLk.Position : 0f);   // 见下一条

        if (craneClass == CraneClass.B && stackTemplate != null &&
    (bStackPoints == null || bStackPoints.Length == 0))
        {
            var list = new List<Transform>();
            foreach (Transform c in stackTemplate) list.Add(c); // 拿子节点当堆位
            if (list.Count == 0) list.Add(stackTemplate);       // 没子节点就用自己
            bStackPoints = list.ToArray();
        }
        // after CentralDispatcher.Instance.RegisterCrane(this);
        if (bStackPoints != null && (bStackLayers == null || bStackLayers.Length != bStackPoints.Length))
            bStackLayers = new int[bStackPoints.Length];   // 每个堆位当前层数

        if (KPIManager.Instance != null)
        {
            KPIManager.Instance.RegisterCrane(craneID);
        }

    }

    private IEnumerator OperationSequence()
    {
        Vector2 pickupPos = new Vector2(
          dropPoint.position.x,
          dropPoint.position.z
         );

        OnReadyForPickup?.Invoke(craneID, assignedTruckID, pickupPos);

        // === 0) 抢占本 A-crane 最新箱子 ===
       
        // 等卡车到位
        // yield return WaitForTruckArrival();
        // 新：等“中控转发的到达事件”
        _truckArrivedAtPickup = false;
        float t = 0f;
        while (!_truckArrivedAtPickup && t < waitForTruckTimeout)  // 你已有 waitForTruckTimeout
        {
            t += Time.deltaTime;
            yield return null;
        }
        yield return AdjustRods(travelRodHeight);
        stopDistance = 5.5f;

        yield return PurePursuitApproach();
        // 3. 扩展臂架
        yield return AlignBoomToContainerSide();

        Transform  upRef01, downRef01;
        // 5. Z 方向对齐爪子
        if (TryGetContainerSlopeRefs(targetContainer, out upRef01, out downRef01))
        {
            yield return AlignCantileverToTruckBySlope(upRef01, downRef01);  // ← 用堆场箱子的左右参考点
        }

        yield return AlignClawsOnContainerZ();


        // 6. 降下吊杆，抓取
        float containerHeight = GetContainerDimension(true);
        //yield return AdjustRods(containerHeight - pickupClearance);
        yield return AdjustRods(pickupClearance);
        // 4. 旋转 cantilever 使爪子与集装箱标记点连线斜率一致
        // yield return AlignCantileverToContainerBySlope();

        CloseClawsToGrip();
        SeatContainerUnderGripper();   // ← 新增：把箱子顶面贴到爪子底面
        AttachContainerToGripper();
        yield return new WaitForSeconds(1f);
        // yield return AlignCantileverToContainerBySlope();

        // 7. 抬起货柜
        yield return AdjustRods(1.4f);
        Debug.Log("[CraneAuto] Pickup complete.");

        // 8. 放置集装箱到指定卡车附近
        Debug.Log("[CraneAuto] Start drop sequence...");

        // yield return WaitForTruckArrival();

        Debug.Log("[CraneAuto] Start drop sequence...");

        // 以“挂车中心(Cube)”为靠近目标；若找不到，退回 dropPoint / truck Transform
        Transform center, upRef, downRef;
        bool hasTrailerRefs = TryGetTrailerRefs(out center, out upRef, out downRef);
        Transform dropTarget = hasTrailerRefs ? center : (dropPoint != null ? dropPoint : targetDropTruck);

        // 1) 驶到挂车中心附近（靠近目标仍用 Cube）
        var savedTarget = targetContainer;
        var savedStop = stopDistance;
        targetContainer = dropTarget;
        stopDistance = 4.5f;

        yield return PurePursuitApproach();

        // 2) 到位后锁车身，防止底盘小漂移导致对不准
        SetPark(true);

        // 3) 先把 cantilever yaw 对齐到拖车方向（用 trailer up/down，而不是 TryGetContainerSlopeRefs）
        if (hasTrailerRefs)
        {
            yield return AlignCantileverToTruckBySlope(upRef, downRef);
        }

        // 4) 核心：把“抓着的箱子中心线”对到“拖车中心线”
        //    （等价于：让箱子中心在拖车横向法向上的偏移=0，只消横向误差）
        if (hasTrailerRefs)
        {
            yield return AlignGripperMidToCenterByProjection(center, upRef, downRef, tol: boomStep * 1.5f);
            // 可选：再来一次收敛（yaw 调完后，boom 误差通常还会剩一点）
            yield return AlignGripperMidToCenterByProjection(center, upRef, downRef, tol: boomStep * 1.5f);
        }

        // 5) 还原 targetContainer，后续“放箱/解绑”继续用真实箱子对象
        targetContainer = savedTarget;
        stopDistance = savedStop;
        Debug.Log("[CraneAuto][DropAlign] aligned carried-box centerline to trailer centerline.");

       
        // 3) 降高度、放箱
        yield return AdjustRods(pickupClearance + 0.7f);
        OpenClaws();
        // yield return new WaitForSeconds(1f);
        // 松开
        if (useAGXAttach) SetAttach(false);
        else DetachContainerFromGripper();
        AttachContainerToTruck();
        MountContainerOnTruck(center, upRef, downRef);
        yield return ResetGripperAndBoom();
        yield return RestoreHomePose();

        
        // 5) 抬杆并回起点（你的原逻辑保持不变）
        yield return AdjustRods(1.30f);
        Debug.Log("[CraneAuto] Returning to start point...");
        var origContainer = targetContainer;
        var origStopDist = stopDistance;
        targetContainer = homePoint;
        stopDistance = 3.0f;
        yield return ReturnHomeSmart();
        // targetContainer = origContainer;
        // stopDistance = origStopDist;
        Debug.Log("[CraneAuto] Arrived back at start.");
        // 4) （可选）告诉中控：这辆车已经装箱（仍用 dropTarget 的 XZ 作为 Dropoff 起点）
        if (KPIManager.Instance != null)
        {
            // jobID 在您的代码中可能存储在不同的变量
            // 这里假设是 assignedContainerID
            KPIManager.Instance.OnLoadingComplete(assignedTruckID, craneID, assignedContainerID);
        }

        OnReadyForDropoff?.Invoke(craneID, assignedTruckID, Vector2.zero);

        assignedTruckID = -1;
        isOperating = false;
        CentralDispatcher.Instance.NotifyCraneIdle(craneID);
        yield return AdjustRods(0.0f);


    }

    /// <summary>
    /// B 类流程：
    /// 1) 等待卡车到位 → 2) 驶向卡车 → 3) 对齐爪子 → 4) 抓箱 →
    /// 5) 驶向下一个堆场放置点 → 6) 放箱 → 7) 返回起点 → 8) 完成通知
    /// </summary>
    private IEnumerator BOperationSequence()
    {
        Debug.Log($"[B-Crane {craneID}] Begin job for Truck {assignedTruckID}.");

        // BOperationSequence() 开头，驶向卡车/对齐前：
        _truckArrivedAtYard = false;
        float t = 0f;
        Debug.Log($"[B-Crane {craneID}] Waiting truck {assignedTruckID} at yard...");

        yield return WaitForTruckAtYard();
        Debug.Log($"[B-Crane {craneID}] Truck in position, start unload.");


        yield return AdjustRods(travelRodHeight);



        // 2. 驶向卡车
        Transform center, upRef, downRef;
        bool hasTrailer = TryGetTrailerRefs(out center, out upRef, out downRef);
        // targetContainer = hasTrailer ? center : targetDropTruck;   //  以“Cube”为靠近目标
        var savedContainer = targetContainer;   // 已有

        

        Transform truckBox;
        if (TryFindContainerOnTruck(targetDropTruck, out truckBox))
        {
            targetContainer = truckBox; // 供 GetContainerDimension / 对齐使用
            Debug.Log($"[B-Crane {craneID}] use truck container: {truckBox.name}");
        }
        else
        {
            // 找不到时维持原逻辑：用拖车中心做近似
            targetContainer = hasTrailer ? center : targetDropTruck;
            Debug.LogWarning($"[B-Crane {craneID}] truck container not found, fallback to trailer center.");
        }


        stopDistance = 5.5f;       // 保持倒车停止距离

        yield return PurePursuitApproach();
        // 2) 依据挂车的斜率微调：先伸缩悬臂，再旋转爪子到一致角度
        float containerHeight = GetContainerDimension(true);

        yield return AlignBoomToContainerSideB1();
        // SetPark(true);
        // targetContainer = savedContainer;

        yield return AlignCantileverToTruckBySlope(upRef, downRef);
        // SetPark(false);


        SetPark(true);

        // 3. 对齐爪子到集装箱（同 A 类）
        yield return AlignClawsOnContainerZ();
        yield return AdjustRods(pickupClearance);
        DetachContainerFromTruck();

        // 4. 抓箱
        CloseClawsToGrip();
        SeatContainerUnderGripper();   // ← 新增：把箱子顶面贴到爪子底面
        AttachContainerToGripper();


        yield return new WaitForSeconds(1f);


        // 7. 抬起货柜
        yield return AdjustRods(1.8f);
        // yield return ResetGripperCantBoomForReverse();
        Debug.Log("[CraneAuto] Pickup complete.");
        SetPark(false);
        // 让卡车走：沿用你已有的通知（若已有就保留）
        // var leavingTruck = targetDropTruck;
        // 等卡车让出通道

        // 可选：先后退到安全点，避免和卡车转弯相碰
        if (bRetreatPoint != null)
        {
            targetContainer = bRetreatPoint;
            stopDistance = 6.0f;
            yield return PurePursuitApproach(true);
            SetPark(true);
            // yield return ResetGripperCantBoomForReverse();
           
        }
        CentralDispatcher.Instance.NotifyTruckIdle(assignedTruckID);
        if (TryGetTrailerRefs(out center, out upRef, out downRef))
        {
            yield return WaitTruckCleared(center, truckClearRadius, 60f);
        }
        Debug.Log("[CraneAuto] They has been cleared");
        // === 前往下一堆位 ===
        if (bStackPoints != null && bStackPoints.Length > 0)
        {
            int idx = SelectNextStackIndex();
            if (idx < 0) { Debug.Log("[B-Crane] all stacks full"); yield break; }
            Transform yardPoint = bStackPoints[idx];
            int usedIdx = idx; // 记录下来，放箱后回写层数


            Debug.Log("[CraneAuto] starting to go to yard");
            SetPark(false);
            // 驶向堆位
            targetContainer = yardPoint;
            stopDistance = dropStopDistance;         // 保留你原来的停止距离
            yield return AdjustRods(1.4f);

            yield return PurePursuitApproach();

            // 伸缩/旋转对齐（先伸悬臂，再旋爪子）
            yield return AlignBoomToContainerSideB1();    // 复用你已有的“对准 X 侧边”
                                                         // BOperationSequence() 里，驶到 yardPoint 并 AlignBoomToContainerSideB() 之后
            if (TryGetContainerSlopeRefs(yardPoint, out upRef, out downRef))
            {
                yield return AlignCantileverToTruckBySlope(upRef, downRef);  // ← 用堆场箱子的左右参考点
                yield return AlignClawsSymmetricToRefs(upRef, downRef);       // 等量反向滑到位
            }


            yield return AlignClawsOnContainerZ();


            // 放箱（高度=模板高度或你原逻辑）
            yield return AdjustRods(pickupClearance + 0.2f);
            OpenClaws();
            if (useAGXAttach) SetAttach(false); else DetachContainerFromGripper();
            carrying = false;                         // ← 放箱后一定置 false
            carried = null;
            
            
            

            var idComp = truckBox.GetComponent<ContainerIdentifier>();
            if (idComp != null)
            {
                CentralDispatcher.Instance.NotifyContainerStored(
                    idComp.containerID,                // 哪只箱子
                    truckBox.position,          // 最终世界位置
                    truckBox.rotation           // 最终朝向
                );
            }
            else { Debug.Log("[CraneAutoB] donnot get the truckBOX"); }

            // （可选）再做一次防抖：清零速度，避免被物理拖走
            var rb = truckBox.GetComponent<Rigidbody>();
            if (rb) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }

            truckBox.SetParent(yardPoint, true);
            targetContainer = truckBox;
            AttachContainerToYard(yardPoint, bStackLayers[idx]);

            // carrying = true;
            yield return AdjustRods(travelRodHeight);





            // 该堆位层数 +1
            bStackLayers[idx]++;

            bNextStackIndex = (usedIdx + 1) % bStackPoints.Length;  // 下次从下一个开始找

        }

        //yield return AlignClawsToHomeZ();
        yield return ResetGripperAndBoom();

        // 3) 监听它到位后通知调度器，并且退订自己
        /*System.Action<AutoDriveWithReverseAndSlowDown> onArrived = null;
        onArrived = (drv) =>
        {
            CentralDispatcher.Instance.NotifyCraneIdle(craneID);
            truckDrive.OnArrived -= onArrived;
            Debug.Log("[CraneAutoB] tell the cp finnished work");
        };
        truckDrive.OnArrived += onArrived;*/

        // 自增，下次用下一个堆场点
        // currentStackIndex++;


        // 7. 返回起点（复用 A 类的返回逻辑）
        var origContainer = targetContainer;
        var origStopDist = stopDistance;
        targetContainer = homePoint;           // 你之前在 Start() 里创建的起点 target
        stopDistance = 5.5f;       // 保持倒车停止距离
        yield return ReturnHomeSmart();
        yield return AdjustRods(0.0f);

        Debug.Log("[CraneAutoB] Arrived back at start.");


        // 8. 完成，通知中控
        isOperating = false;
        CentralDispatcher.Instance.NotifyCraneIdle(craneID);
        CentralDispatcher.Instance.MarkTruckIdle(assignedTruckID);

    }
    private IEnumerator AbstractASequence()
    {
        // 复用你原来的 pickup 点：OperationSequence() 也是用 dropPoint 当取货停车点
        Vector2 pickupPos = new Vector2(dropPoint.position.x, dropPoint.position.z);
        OnReadyForPickup?.Invoke(craneID, assignedTruckID, pickupPos);

        // 等卡车到位（复用你原来的到达标志）
        _truckArrivedAtPickup = false;
        float t = 0f;
        while (!_truckArrivedAtPickup && t < waitForTruckTimeout)
        {
            t += Time.deltaTime;
            yield return null;
        }
        if (KPIManager.Instance != null && craneClass == CraneClass.A)
        {
            KPIManager.Instance.OnLoadingStarted(assignedTruckID, craneID);
        }

        // 模拟“装车服务时间”
        yield return new WaitForSeconds(loadServiceSec);
        if (KPIManager.Instance != null && assignedTruckID >= 0)
        {
            KPIManager.Instance.OnLoadingComplete(assignedTruckID, craneID, assignedContainerID);
        }

        // 1) 车上显示货物 + 记录 containerID
        if (truckDrive != null)
            truckDrive.SetLoaded(true, assignedContainerID);

        // 2) 隐藏源箱子（可选：不再让它参与物理）
       /* if (hideSourceContainerOnLoad && targetContainer != null)
            targetContainer.gameObject.SetActive(false);*/

        // 3) 通知 Dispatcher：可以去B机卸货了
        OnReadyForDropoff?.Invoke(craneID, assignedTruckID, Vector2.zero);

        // 4) A机结束本任务，变 idle（这样 Dispatcher 才会 Spawn 下一箱）
        isOperating = false;
        CentralDispatcher.Instance.NotifyCraneIdle(craneID);
    }
    private IEnumerator AbstractBUnloadFlow()
    {
        // ★ 1. 卡车开始前往B（此时记录到达时间）
        if (KPIManager.Instance != null && assignedTruckID >= 0)
        {
            KPIManager.Instance.OnTruckArrivedAtB(assignedTruckID, craneID);
        }

        // 2. 等卡车到位
        float t = 0f;
        while (!_truckArrivedAtYard && t < waitForTruckTimeout)
        {
            t += Time.deltaTime;
            yield return null;
        }

        // ★ 3. 卡车到位后，开始卸载（此时计算等待时间）
        if (KPIManager.Instance != null && assignedTruckID >= 0)
        {
            // 注意：移除重复的 OnTruckArrivedAtB 调用！
            KPIManager.Instance.OnUnloadingStarted(assignedTruckID, craneID);
        }

        yield return new WaitForSeconds(unloadServiceSec);


        if (truckDrive == null)
            truckDrive = targetDropTruck.GetComponent<AutoDriveWithReverseAndSlowDown>();

        int cid = (truckDrive != null) ? truckDrive.LoadedContainerID : -1;

        // 1) 车卸空（隐藏车上货物）
        if (truckDrive != null)
            truckDrive.SetLoaded(false);
        // 通知KPI：卸载完成（一个完整任务周期结束）
        if (KPIManager.Instance != null && assignedTruckID >= 0)
        {
            // 使用jobID作为任务标识，这里简化用containerID
            KPIManager.Instance.OnUnloadingComplete(assignedTruckID, craneID, cid);
        }


        // 3) 放行卡车 + B机回到 idle
        CentralDispatcher.Instance.NotifyTruckIdle(assignedTruckID);
        isOperating = false;
        CentralDispatcher.Instance.NotifyCraneIdle(craneID);
    }

    // 放在 CraneAutoOperationManager.cs 内部

    /// <summary>
    /// 在卸货前等待卡车到 dropPoint 附近
    /// </summary>
    private IEnumerator WaitForTruckArrival()
    {
        Vector3 point = dropPoint != null
            ? dropPoint.position
            : targetDropTruck.position;
        float timer = 0f;
        Debug.Log("[CraneAuto] Waiting for truck to arrive at drop point...");
        while (!_truckArrivedAtPickup && Vector3.Distance(targetDropTruck.position, point) > truckArrivalThreshold)
        {
            timer += Time.deltaTime;
            if (timer >= waitForTruckTimeout)
            {
                Debug.LogWarning("[CraneAuto] WaitForTruckArrival timed out.");
                break;
            }
            yield return null;
        }
        _truckArrivedAtPickup = false;
        Debug.Log("[CraneAuto] Truck is in position (or timeout). Proceeding to drop.");
    }

    /// <summary>
    /// 采用纯趋近(Pure Pursuit)的方式靠近容器
    /// </summary>
    private IEnumerator PurePursuitApproach(bool preferReverse = false)
    {
        Debug.Log("[CraneAuto] Pure Pursuit Approach start...");
        bool reversing = preferReverse;
        Debug.Log($"[preferReverse={preferReverse:F3}");

        float lastDist = float.MaxValue;
        int badFrames = 0;
        const int switchFrames = 10;     // 连续若干帧“变远”就切换方向
        const float progressEps = 0.02f; // 进退判断阈值

        float reverseTimer = 0f;

        // 缩写：底盘的 Transform
        Transform body = craneTransform;


        while (true)
        {
            // 1) 距离检测
            Vector3 gripPos = gripperTransform.position;
            Vector3 contPos = targetContainer.position;
            Vector3 toCont = contPos - gripPos;
            toCont.y = 0;
            float dist = toCont.magnitude;
            // —— 进展监控：连续“变远”就切换方向 —— 
            if (dist > lastDist + progressEps) badFrames++; else badFrames = 0;
            lastDist = dist;

            if (badFrames >= switchFrames)
            {
                reversing = !reversing;
                badFrames = 0;
                Debug.Log($"[CraneAuto] Switch driving mode: reversing={reversing}");
            }

            Vector2 gripXZ = new Vector2(gripPos.x, gripPos.z);
            Vector2 targXZ = new Vector2(contPos.x, contPos.z);
            float distXZ = Vector2.Distance(gripXZ, targXZ);

            if (Time.frameCount % 10 == 0)
            { // 降低刷屏频率
                Debug.Log($"[CraneAuto][Dist] target='{targetContainer?.name ?? "<null>"}' " +
                          $"gripXZ={V2(gripXZ)}, targXZ={V2(targXZ)}, distXZ={distXZ:F2}, stop={stopDistance:F2}");
            }
            if (dist <= stopDistance)
            {
                StopWheels();
                Debug.Log("[CraneAuto] Reached stopDistance, stopped.");
                break;
            }

            // 计算前轮线速度平均向量
            Vector3 velFL = frontLeftWheelBody.LinearVelocity;
            Vector3 velFR = frontRightWheelBody.LinearVelocity;
            Vector3 avgVel = (velFL + velFR) * 0.5f;

            // 如果速度足够大，就用它做参考方向，否则退回用车体朝向
            Vector3 refDir;
            if (avgVel.magnitude > minSpeedThreshold)
            {
                refDir = avgVel.normalized;
            }
            else
            {
                // fallback：你之前用的 Transform.forward
                refDir = craneTransform.forward;
            }
            Debug.Log($"[CraneAuto] refDir={refDir:F1}");
            if (reversing)
                refDir = -refDir;
            refDir.y = 0;
            refDir.Normalize();
            Vector2 ref2D = new Vector2(refDir.x, refDir.z);
            Vector2 goal2D = toCont.normalized;

            // 3) 计算 signed angle（目标方向 相对 参考方向）
            float signedAng = Vector2.SignedAngle(ref2D, goal2D);
            // 对应后轮转向角度
            float targetSteer = Mathf.Clamp(signedAng, -maxSteerAngleDeg, maxSteerAngleDeg);


           /* Vector2 pos2D = new Vector2(body.position.x, body.position.z);
            Vector2 tar2D = new Vector2(targetContainer.position.x, targetContainer.position.z);
            Vector2 ref2D = new Vector2(refDir.x, refDir.z).normalized;

            // —— 1) 动态前瞻点（距目标前方 look 米）——
            Vector2 dirToTar = (tar2D - pos2D).normalized;
            float look = Mathf.Lerp(1.5f, 4.0f, Mathf.InverseLerp(0f, slowDownDistance, dist));
            Vector2 aim2D = tar2D + dirToTar * look;
            Vector2 goal2D = (aim2D - pos2D).normalized;

            // —— 2) 航向误差（角度）——
            float headingErrDeg = Vector2.SignedAngle(ref2D, goal2D);

            // —— 3) 横向偏差项（速度越快越保守）——
            Vector2 right2D = new Vector2(ref2D.y, -ref2D.x); // ref2D 右手法向
            float cross = Vector2.Dot(tar2D - pos2D, right2D); // 目标在右为正
            float v = Mathf.Max(0.1f, avgVel.magnitude);   // 你上面已算的 avgVel
            float crossDeg = Mathf.Rad2Deg * Mathf.Atan(2.0f * cross / (v + 0.5f));

            // —— 4) 合成转向并限幅 —— 
            float targetSteer = Mathf.Clamp(headingErrDeg + crossDeg, -maxSteerAngleDeg, maxSteerAngleDeg);*/


            // 4) 模式切换：条件进入倒车模式
            if (!reversing
                && dist < reverseDistance
                && Mathf.Abs(Vector2.SignedAngle(
                       new Vector2(body.forward.x, body.forward.z),
                       goal2D)) > reverseAngleThreshold+30f)
            {
                reversing = true;
                reverseTimer = 0f;
                Debug.Log("[CraneAuto] Enter reverse mode");
            }

            // —— 倒车模式逻辑 —— 
            if (reversing)
            {
                // 平滑转向
                currentSteerDeg = Mathf.MoveTowards(
                    currentSteerDeg,
                    targetSteer,
                    steerSmoothSpeed * Time.deltaTime);
                steerLock.Position = 5 *currentSteerDeg * Mathf.Deg2Rad;

                // 倒车
                SetWheelSpeed(-reverseSpeed);
                reverseTimer += Time.deltaTime;
                Debug.Log($"[CraneAuto] Reversing: steer={currentSteerDeg:F1}°, time={reverseTimer:F2}s");

                // 退出倒车：对准或超时
                if ((Mathf.Abs(currentSteerDeg) < reverseAngleThreshold || reverseTimer > reverseTimeout) && (!preferReverse))
                {
                    reversing = false;
                    Debug.Log("[CraneAuto] Exit reverse mode");
                }
                yield return null;
                continue;
            }
            if (!reversing)
            {
                // —— 正向行驶逻辑 —— 
                // 平滑转向
                currentSteerDeg = Mathf.MoveTowards(
                currentSteerDeg,
                targetSteer,
                steerSmoothSpeed * Time.deltaTime);
                steerLock.Position = 5 *currentSteerDeg * Mathf.Deg2Rad;

                // 速度控制：远快近慢
                float speed = dist > slowDownDistance ? fastSpeed : slowSpeed;
                SetWheelSpeed(speed);
                Debug.Log($"[CraneAuto] Driving: dist={dist:F2}, steer={currentSteerDeg:F1}°, speed={speed:F2}");

                yield return null;
            }
        }

        Debug.Log("[CraneAuto] Pure Pursuit Approach complete.");
    }
    private IEnumerator ReturnHomeSmart()
    {
        if (homePoint == null) yield break;

        // 一律先倒车；PurePursuitApproach 内部已含：
        //  - 连续若干帧距离变远 → 自动切换行驶方向
        //  - 倒车对准/超时 → 自动退出倒车
        yield return PurePursuitApproach(true);
    }
    // 回到起点且空闲（沿用接近目标的2D距离判据）
    public bool ReadyForNextJob()
    {
        if (homePoint == null || gripperTransform == null) return false;
        if (isOperating) return false;   // 正在执行就不算

        Vector2 g = new Vector2(gripperTransform.position.x, gripperTransform.position.z);
        Vector2 h = new Vector2(homePoint.position.x, homePoint.position.z);

        return Vector2.Distance(g, h) <= 5.5f;  // returnStopDistance 已在你脚本里
    }

    /// <summary>
    /// 扩展臂架到集装箱侧
    /// </summary>
    /// 
    // 放在 CraneAutoOperationManager.cs 类内（与其它 IEnumerator 辅助函数同级）
    private IEnumerator ResetGripperAndBoom()
    {
        // 1) 先抬到行驶高度，避免回正/收臂时刮蹭
        yield return AdjustRods(travelRodHeight);

        // 2) 爪子左右回中（你已有的协程）
        yield return AlignClawsToHomeZ();

        // 3) 爪子 yaw 角一点一点回正（回到记录的 _homeCantDeg）
        if (cantLock != null && cantLock1 != null)
        {
            // 用 DeltaAngle 处理 0/360 跳变
            while (Mathf.Abs(Mathf.DeltaAngle(cantLock.Position * Mathf.Rad2Deg, _homeCantDeg)) > 0.1f)
            {
                float now = cantLock.Position * Mathf.Rad2Deg;
                float next = Mathf.MoveTowardsAngle(now, _homeCantDeg, cantTurnSpeedDeg * Time.deltaTime);
                cantLock.Position = next * Mathf.Deg2Rad;
                cantLock1.Position = cantLock.Position;
                yield return null;
            }
        }

        // 4) 悬臂按原始伸出量一点一点收回（回到 _homeBoomPos）
        if (boomLock != null)
        {
            while (Mathf.Abs(boomLock.Position - _homeBoomPos) > 0.01f)
            {
                boomLock.Position = Mathf.MoveTowards(boomLock.Position, _homeBoomPos, boomStep);
                yield return null;
            }
        }
    }

    private IEnumerator AlignBoomToContainerSide()
    {
        if (targetContainer == null) yield break;

        // 1) 拿箱子的 left/right 参考点（你脚本里已经有 TryGetContainerLRRefs）
        Transform L, R;
        if (!TryGetContainerLRRefs(targetContainer, out L, out R) || L == null || R == null)
        {
            Debug.LogWarning("[CraneAuto] No container LR refs, fallback to old boom align.");
            yield break;
        }

        // 2) 箱子中心 & 方向（u=箱体长度方向，v=横向法向）
        Vector3 c = 0.5f * (L.position + R.position); c.y = 0f;
        Vector3 u = (R.position - L.position); u.y = 0f;
        if (u.sqrMagnitude < 1e-6f) u = targetContainer.forward;
        u.y = 0f; u.Normalize();

        Vector3 v = new Vector3(-u.z, 0f, u.x); // 横向法向（XZ）

        // 3) 决定“对哪一侧”：看当前爪子中点在 v 的哪一边
        Vector3 mid = 0.5f * (leftGripperRef.position + rightGripperRef.position); mid.y = 0f;
        float sideSign = Mathf.Sign(Vector3.Dot(mid - c, v));
        if (Mathf.Approximately(sideSign, 0f)) sideSign = +1f;

        // 4) 侧边偏移距离（你之前 halfWidth 写死 3.2，这里建议用更小更合理的“侧边贴近量”）
        //    如果你希望爪子中心对准箱体中心：sideOffset=0
        //    如果你希望悬臂伸到“箱子一侧”方便抓取：sideOffset=0.55~1.2 之间调
        float sideOffset = 0.85f;

        Vector3 desired = c + v * sideSign * sideOffset;

        // 5) 只沿 v 方向对齐（稳健：probe+dedp+牛顿步）
        yield return AlignBoom_GripperMid_ToPointByAxis(desired, v, tol: boomStep * 2.0f, maxIter: 600);

        Debug.Log("[CraneAuto] Boom aligned to container side (refs+projection).");
    }
    // 仅通过 boomLock.Position，让“两爪中点”在给定轴 axis(v) 上对齐到目标点 targetPoint
    private IEnumerator AlignBoom_GripperMid_ToPointByAxis(
        Vector3 targetPoint,
        Vector3 axisV,                 // 必须是 XZ 平面单位向量
        float tol = 0.03f,
        int maxIter = 600)
    {
        if (boomLock == null || leftGripperRef == null || rightGripperRef == null)
            yield break;

        axisV.y = 0f;
        if (axisV.sqrMagnitude < 1e-6f) yield break;
        axisV.Normalize();

        System.Func<Vector3> getGripMid = () =>
        {
            Vector3 mid = 0.5f * (leftGripperRef.position + rightGripperRef.position);
            mid.y = 0f;
            return mid;
        };

        System.Func<float> measureE = () =>
        {
            Vector3 mid = getGripMid();
            Vector3 d = (mid - targetPoint);
            d.y = 0f;
            return Vector3.Dot(d, axisV);     // e>0：中点在 +v 侧
        };

        float probe = Mathf.Max(boomStep, 0.005f);

        for (int i = 0; i < maxIter; i++)
        {
            float e0 = measureE();
            if (Mathf.Abs(e0) <= tol)
                yield break;

            float p = boomLock.Position;

            // 对称差分估计 de/dp
            boomLock.Position = p + probe;
            yield return new WaitForFixedUpdate();
            float ePlus = measureE();

            boomLock.Position = p - probe;
            yield return new WaitForFixedUpdate();
            float eMinus = measureE();

            boomLock.Position = p;
            yield return new WaitForFixedUpdate();

            float dedp = (ePlus - eMinus) / (2f * probe);

            float delta;
            if (Mathf.Abs(dedp) < 1e-5f)
            {
                bool plusBetter = Mathf.Abs(ePlus) < Mathf.Abs(eMinus);
                delta = (plusBetter ? +1f : -1f) * Mathf.Clamp(0.5f * probe, 0.5f * boomStep, 2f * boomStep);
            }
            else
            {
                float newton = -e0 / dedp;
                delta = Mathf.Clamp(newton, -6f * boomStep, 6f * boomStep);
                if (Mathf.Abs(delta) < 0.5f * boomStep) delta = Mathf.Sign(delta) * 0.5f * boomStep;
            }

            boomLock.Position = p + delta;
            yield return new WaitForFixedUpdate();
        }

        Debug.LogWarning("[BoomAlign] maxIter reached when aligning gripper-mid to point.");
    }

    private IEnumerator AlignBoomToContainerSideB()
    {
        /*float containerCenterZ = targetContainer.position.x;
        //float halfWidth = GetContainerDimension(false) * 1.0f;
        float halfWidth = 2.20f;
        Debug.Log($"[CraneAuto] B Aligning boom. CenterZ={containerCenterZ:F2}, halfWid={halfWidth:F2}");

        while (true)
        {
            Vector3 gripWorld = gripperTransform.position;
            float gripZ = gripWorld.x;
            float offsetSign = (gripZ > containerCenterZ) ? +1f : -1f;
            float targetZ = containerCenterZ - BoomSign * 0.55f;
            float dx = BoomSign * (-targetZ + gripZ);
            if (Mathf.Abs(dx) <= boomStep)
                break;
            if (boomLock != null)
                boomLock.Position += Mathf.Sign(dx) * boomStep;
            Debug.Log($"[CraneAuto] B Boom: gripZ={gripZ:F2}, targetZ={targetZ:F2},  containerCenterZ={containerCenterZ:F1},dx={dx:F4}");
            yield return null;
        }
        Debug.Log("[CraneAuto] B Boom aligned.");*/
        Transform center, upRef, downRef;
        bool ok = TryGetTrailerRefs(out center, out upRef, out downRef);
        if (!ok) { center = targetContainer; }
        yield return AlignGripperMidToCenterByProjection(center, upRef, downRef, tol: boomStep * 1.5f);
        Debug.Log("[CraneAuto] B1 Boom aligned (center match).");
    }
    // 优先用 carried；没有就到爪子下面找带 ContainerIdentifier 的节点
    private Transform ResolveCarriedBox()
    {
        if (carried != null) return carried;
        if (gripperTransform != null)
        {
            var id = gripperTransform.GetComponentInChildren<ContainerIdentifier>();
            if (id != null) return id.transform;
        }
        return null;
    }

    // 沿“挂车斜率（up->down）的法向”把“爪子中心”对齐“目标中心”，仅用 boomLock 推进
    // 沿挂车“斜率(up->down)的法向v轴”把两爪中点对齐挂车中心；自动适配正负，不用关心象限
    // —— 让“箱子中心”在挂车的横向(v轴)上对齐“挂车中心”；仅调 boomLock —— //
    private IEnumerator AlignGripperMidToCenterByProjection(
        Transform trailerCenter, Transform upRef, Transform downRef,
        float tol = 0.02f, int maxIter = 1600)
    {
        if (boomLock == null || trailerCenter == null ||
            leftGripperRef == null || rightGripperRef == null)
            yield break;

        // 0) 取“箱子中心”(世界坐标)：优先用 ContainerIdentifier 的左右参照点
        // 读取“箱子中心”(世界坐标)：优先按子节点名 leftrefcon/rightrefcon 或大小写变体查找
        // —— 始终从“被抓箱子”读中心（世界坐标） —— 
        System.Func<Vector3> getBoxCenter = () =>
        {
            Transform box = ResolveCarriedBox();                 // ← 关键：不再用 targetContainer
            if (box != null)
            {
                // 先按子节点名找左右参照点（你的项目用 leftrefcon/rightrefcon）
                Transform L = FindDeepChild(box, "leftrefcon")
                              ?? FindDeepChild(box, "leftRefCon")
                              ?? FindDeepChildStartsWith(box, "leftrefcon")
                              ?? FindDeepChildStartsWith(box, "leftRefCon");
                Transform R = FindDeepChild(box, "rightrefcon")
                              ?? FindDeepChild(box, "rightRefCon")
                              ?? FindDeepChildStartsWith(box, "rightrefcon")
                              ?? FindDeepChildStartsWith(box, "rightRefCon");
                if (L != null && R != null)
                {
                    var c = 0.5f * (L.position + R.position);
                    c.y = 0f;
                    return c;
                }
                // 兜底：用箱体 Transform
                var p = box.position; p.y = 0f;
                return p;
            }

            // 最后兜底：两爪中点，避免空引用
            var mid = 0.5f * (leftGripperRef.position + rightGripperRef.position);
            mid.y = 0f;
            return mid;
        };

        // 1) 建立挂车的局部基：u=斜率(up->down)，v=横向(左手法向)；全部世界坐标
        Vector3 upP = upRef ? upRef.position : gripperTransform.position;
        Vector3 dnP = downRef ? downRef.position : (gripperTransform.position + gripperTransform.forward);
        upP.y = 0f; dnP.y = 0f;
        Vector3 u = dnP - upP; if (u.sqrMagnitude < 1e-6f) u = gripperTransform.forward;
        u.y = 0f; u.Normalize();
        Vector3 v = new Vector3(-u.z, 0f, u.x); // 车宽方向
        Vector3 tC = trailerCenter.position; tC.y = 0f;

        // 2) 误差函数：只看 v 轴上的有符号偏移 e (>0: 箱子在 +v 侧)
        System.Func<float> measureE = () =>
        {
            Vector3 boxC = getBoxCenter();
            return Vector3.Dot(boxC - tC, v);
        };

        // —— 每步都重新测一次 de/dp，并用牛顿步推进 —— //
        float probe = Mathf.Max(boomStep, 0.005f);

        for (int i = 0; i < maxIter; ++i)
        {
            float e0 = measureE();
            float absE = Mathf.Abs(e0);
            if (absE <= tol)
            {
                Debug.Log($"[BoomCenter] done e={e0:F4} (tol={tol})");
                yield break;
            }

            // 当前 p
            float p = boomLock.Position;

            // 对称微分：在 p±probe 量到 e
            boomLock.Position = p + probe;
            yield return new WaitForFixedUpdate();
            float ePlus = measureE();

            boomLock.Position = p - probe;
            yield return new WaitForFixedUpdate();
            float eMinus = measureE();

            // 复位到 p
            boomLock.Position = p;
            yield return new WaitForFixedUpdate();

            // de/dp（对称差分更稳，避免象限翻转带来的误判）
            float dedp = (ePlus - eMinus) / (2f * probe);

            float delta;
            if (Mathf.Abs(dedp) < 1e-5f)
            {
                // 几何耦合极弱：选择能让 |e| 更小的那一侧，给一个很小的“试探步”
                bool plusBetter = Mathf.Abs(ePlus) < Mathf.Abs(eMinus);
                delta = (plusBetter ? +1f : -1f) * Mathf.Clamp(0.5f * probe, 0.5f * boomStep, 2f * boomStep);
            }
            else
            {
                // 牛顿步：p_new = p - e / (de/dp)，并限幅（防过冲/抖动）
                float newton = -e0 / dedp;
                delta = Mathf.Clamp(newton, -6f * boomStep, 6f * boomStep);
                // 也可再限一个最小步长，避免卡死
                if (Mathf.Abs(delta) < 0.5f * boomStep) delta = Mathf.Sign(delta) * 0.5f * boomStep;
            }

            boomLock.Position = p + delta;
            yield return new WaitForFixedUpdate();

            if ((i % 10) == 0)
            {
                // 调试输出：看 e、de/dp 和本步 delta
                Vector3 boxC = getBoxCenter();
                Vector3 d = boxC - tC; d.y = 0f;
                float du = Vector3.Dot(d, u), dv = Vector3.Dot(d, v);
                string q = (du >= 0f ? (dv >= 0f ? "Q1" : "Q4") : (dv >= 0f ? "Q2" : "Q3"));
                Debug.Log($"[BoomCenter] i={i}, e={e0:F4}, dedp={dedp:F4}, step={delta:F4}, quad={q}, u={du:F2}, v={dv:F2}");
            }
        }

        Debug.LogWarning("[BoomCenter] maxIter reached.");

    }




    private IEnumerator AlignBoomToContainerSideB1()
    {
        float containerCenterZ = targetContainer.position.x;
        //float halfWidth = GetContainerDimension(false) * 1.0f;
        float halfWidth = 2.20f;
        Debug.Log($"[CraneAuto] B1 Aligning boom. CenterZ={containerCenterZ:F2}, halfWid={halfWidth:F2}");

        while (true)
        {
            Vector3 gripWorld = gripperTransform.position;
            float gripZ = gripWorld.x;
            float offsetSign = (gripZ > containerCenterZ) ? +1f : -1f;
            float targetZ = containerCenterZ - BoomSign * 1.05f;
            float dx = BoomSign * (-targetZ + gripZ);
            if (Mathf.Abs(dx) <= boomStep)
                break;
            if (boomLock != null)
                boomLock.Position += Mathf.Sign(dx) * boomStep;
            Debug.Log($"[CraneAuto] B Boom: gripZ={gripZ:F2}, targetZ={targetZ:F2},  containerCenterZ={containerCenterZ:F1},dx={dx:F4}");
            yield return null;
        }
        Debug.Log("[CraneAuto] B Boom aligned.");
    }

    /// <summary>
    /// 在抓完集装箱、到达卡车附近后，
    /// 在当前悬臂伸出量基础上，
    /// 将悬臂一点一点伸到卡车中心侧边
    /// </summary>
    // 抓箱后、到达卡车附近：先沿 X 对齐到挂车中心，再按 up/down 的斜率微调 Z 方向

    private IEnumerator AlignBoomToTruckSide()
    {
        float lastSignX = +1f;

        // 1) X 轴对齐
        Debug.Log("[CraneAuto] Aligning boom on X axis to truck center...");
        Transform center, up, down;
        bool ok = TryGetTrailerRefs(out center, out up, out down);
        if (!ok) { Debug.LogWarning("[CraneAuto] Trailer refs not found. Skip boom align."); yield break; }

        while (true)
        {
            float gripZ = gripperTransform.position.z;

            float halfWidth = GetContainerDimension(false) * 0.5f - gripperMargin;
            float sign = Mathf.Sign(center.position.z - gripperTransform.position.z); // 站在哪侧就往哪侧
            float truckZ = center.position.z - BoomSign * 0.5f * sign * halfWidth; // 刚好落到“侧边”而不是中心
            float dx = truckZ - gripZ;
            if (Mathf.Abs(dx) <= boomStep) break;
            lastSignX = Mathf.Sign(dx);
            if (boomLock != null)
                boomLock.Position += Mathf.Sign(dx) * boomStep * BoomSign;
            yield return null;
        }

        // 2) Z 轴：根据 up/down 的斜率做微调
        Vector3 upP = up.position; upP.y = 0f;
        Vector3 dnP = down.position; dnP.y = 0f;
        float dxT = dnP.x - upP.x;
        float dzT = dnP.z - upP.z;
        float s_target = dzT / (Mathf.Approximately(dxT, 0f) ? Mathf.Sign(dzT) * 1e-4f : dxT);

        float dxC = gripperTransform.position.x - upP.x;
        float dzC = gripperTransform.position.z - upP.z;
        float s_curr = dzC / (Mathf.Approximately(dxC, 0f) ? Mathf.Sign(dzC) * 1e-4f : dxC);

        float prevErr = s_curr - s_target;
        float zSign = ((Mathf.Abs(lastSignX) < 1e-3f) ? +1f : lastSignX) * BoomSign;

        while (Mathf.Abs(prevErr) > 0.5f)
        {
            if (boomLock != null)
                boomLock.Position += zSign * boomStep;
            yield return null;

            dxC = gripperTransform.position.x - upP.x;
            dzC = gripperTransform.position.z - upP.z;
            s_curr = dzC / (Mathf.Approximately(dxC, 0f) ? Mathf.Sign(dzC) * 1e-4f : dxC);
            float err = s_curr - s_target;

            if (Mathf.Abs(err) > Mathf.Abs(prevErr)) zSign = -zSign;
            prevErr = err;
        }
        Debug.Log("[CraneAuto] Boom aligned to trailer slope.");
    }



    // 让 cantilever(爪子) 与挂车 (Cube up/down) 的斜率一致

    private IEnumerator AlignCantileverToTruckBySlope()
    {
        Transform center, upRef, downRef;
        if (!TryGetTrailerRefs(out center, out upRef, out downRef))
            yield break;

        yield return AlignCantileverToTruckBySlope(upRef, downRef);
    }
    // 放在 CraneAutoOperationManage.cs，替换整段重载版本
    // 对准卡车斜率（鲁棒版）：实时比较两斜率；不收敛则翻转方向/目标+180°

    // 让 cantilever(爪子) 的朝向与挂车 up->down 的斜率一致（XZ 平面）
    private IEnumerator AlignCantileverToTruckBySlope(Transform upRef, Transform downRef)
    {
        if (cantLock == null || leftGripperRef == null || rightGripperRef == null
            || upRef == null || downRef == null ) yield break;

        while (true)
        {
            // 1) 拖车斜率角（XZ）
            Vector3 a = upRef.position, b = downRef.position;
            float truckDeg = Mathf.Atan2(b.z - a.z, b.x - a.x) * Mathf.Rad2Deg;

            // 2) 爪子当前斜率角（XZ）
            Vector3 lg = leftGripperRef.position, rg = rightGripperRef.position;
            float gripDeg = Mathf.Atan2(rg.z - lg.z, rg.x - lg.x) * Mathf.Rad2Deg;
            Debug.Log($"[AantAlign] rggripz={rg.z:F1}, rggripx={rg.x:F1}, lggripz={lg.z:F1}, lggripx={lg.x:F1}, Az={a.z:F1}, Ax={a.x:F1}, Bz={b.z:F1}, Bx={b.x:F1}");
            // 3) 误差（-180~180）
            float err = Mathf.DeltaAngle(gripDeg, truckDeg);
            Debug.Log($"[CantAlign] truck={truckDeg:F1}, grip={gripDeg:F1}, err={err:F1}");

            if ((Mathf.Abs(err) <= 2.0f)|| (Mathf.Abs(err) >= 178.0f)) break;                 // 收敛阈值

            // 按角速度推进一步（角度语义，避免0/360跳变）
            float step = Mathf.MoveTowardsAngle(0f, err, cantTurnSpeedDeg * Time.deltaTime);
            float nowCantDeg = cantLock.Position * Mathf.Rad2Deg;
            cantLock.Position = (nowCantDeg + BoomSign * step) * Mathf.Deg2Rad;
            cantLock1.Position = cantLock.Position;

            // Debug（可留）
            Debug.Log($"[CantAlign] truck={truckDeg:F1}, grip={gripDeg:F1}, err={err:F1}, step={step:F2}");

            yield return null;
        }

        Debug.Log("[CraneAuto] Cant aligned to trailer slope.");
    }
    // 让左右爪以“等量反向”的方式同时滑到堆场箱子的 left/right 参考点
    private IEnumerator AlignClawsSymmetricToRefs(Transform leftRef, Transform rightRef)
    {
        if (gripLLock == null || gripRLock == null ||
            leftGripperRef == null || rightGripperRef == null ||
            leftRef == null || rightRef == null)
            yield break;

        // 以堆场箱子的左右端点确定 XZ 平面上的“滑移方向”
        Vector3 dir3D = rightRef.position - leftRef.position; dir3D.y = 0f;
        if (dir3D.sqrMagnitude < 1e-6f) yield break;
        Vector3 slideDir = dir3D.normalized;

        while (true)
        {
            Vector3 gL = leftGripperRef.position;
            Vector3 gR = rightGripperRef.position;

            // 左：gripL 相对 leftRef 在 slideDir 上的投影误差（>0 表示在目标“前方”，应往 -slideDir 退）
            float eL = Vector3.Dot(gL - leftRef.position, slideDir);
            // 右：gripR 相对 rightRef 在 slideDir 上的投影误差（>0 表示在目标“后方”，应往 +slideDir 进）
            float eR = Vector3.Dot(rightRef.position - gR, slideDir);

            // 两侧都进入阈值就收敛
            if (Mathf.Abs(eL) <= clawStep && Mathf.Abs(eR) <= clawStep) break;

            // —— 等量反向：一步的“共同步长”
            float step = Mathf.Min(Mathf.Abs(eL), Mathf.Abs(eR), clawStep);
            if (step <= 1e-5f) step = clawStep;  // 防极小量/零

            // 左爪朝 -sign(eL) 方向动，右爪朝 +sign(eR) 方向动；“同一数值step”，中心基本不漂移
            if (!Mathf.Approximately(eL, 0f) && gripLLock != null)
                gripLLock.Position += Mathf.Sign(eL) * step;

            if (!Mathf.Approximately(eR, 0f) && gripRLock != null)
                gripRLock.Position += Mathf.Sign(eR) * step;

            yield return null;
        }
        Debug.Log("[CraneAuto] Claws symmetrically aligned to yard refs.");
    }

    private IEnumerator WaitForTruckAtYard()
    {
        if (targetDropTruck == null) yield break;

        // 到位判据：1) Dispatcher 通知 _truckArrivedAtYard；或 2) 与 dropPoint 的距离 < 阈值
        // 固定等在堆场点：优先 dropPoint；否则用第 0 个 stackingYardPoints；再不行用 B 机自身
        Vector3 point =
            dropPoint ? dropPoint.position :
            ((truckdropPoints != null && truckdropPoints.Length > 0)
                ? truckdropPoints[0].position
                : transform.position);
        float timer = 0f;
        Debug.Log($"[B-Crane {craneID}] Waiting truck {assignedTruckID} at yard...");

        while (!_truckArrivedAtYard && Vector3.Distance(targetDropTruck.position, point) > truckArrivalThreshold)
        {
            timer += Time.deltaTime;
            if (timer >= waitForTruckTimeout) { Debug.LogWarning("[B-Crane] WaitForTruckAtYard timeout."); break; }
            yield return null;
        }
        _truckArrivedAtYard = false;  // 复位
        Debug.Log("[B-Crane] Truck is at yard (or timeout).");
    }

    // 把 targetContainer 挂到堆位 anchor 上（layer = 0/1/2...）
    private void AttachContainerToYard(Transform anchor, int layer)
    {
        if (targetContainer == null || anchor == null) return;

        // 1) 取得/创建挂点：anchor/mount_{layer}
        string n = $"mount_{layer}";
        Transform mount = anchor.Find(n);
        if (mount == null)
        {
            mount = new GameObject(n).transform;
            mount.SetParent(anchor, false);
        }

        // 2) 设挂点相对位置（只改高度；朝向继承 anchor）
        float h = 1.0f;               // 箱子高度(世界)
        mount.localPosition = new Vector3(0f, layer * h + 0.5f * h, 0f);
        mount.localRotation = Quaternion.identity;           // 仅继承 anchor 的 yaw

        // 3) 清理物理&约束，静态化
        var rb = targetContainer.GetComponent<Rigidbody>();
        if (rb)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;                           // 像“卡车甲板”那样静置
        }
        // 若你有 AGX 约束，按你抓/放的分支把它们 Destroy/Disable（和从爪子脱离时一致）

        // 4) 设为挂点的子物体并对齐
        targetContainer.SetParent(mount, false);
        targetContainer.localPosition = Vector3.zero;
        targetContainer.localRotation = Quaternion.identity;

        // 5) 内部状态
        carrying = false;    // 你已有这条
        carried = null;


    }


    /// <summary>
    private IEnumerator AlignCantileverToContainerBySlope()
    {
        if (cantLock == null || leftContainerRef == null || rightContainerRef == null || leftGripperRef == null || rightGripperRef == null)
            yield break;

        // 计算集装箱两个标记在 xz 平面的斜率角
        Vector3 lc = leftContainerRef.position;
        Vector3 rc = rightContainerRef.position;
        float dxContainer = rc.x - lc.x;
        float dzContainer = rc.z - lc.z;
        float angleContainer = Mathf.Atan2(dzContainer, dxContainer) * Mathf.Rad2Deg;

        // 计算爪子两个标记在 xz 平面的斜率角
        Vector3 lg = leftGripperRef.position;
        Vector3 rg = rightGripperRef.position;
        float dxGripper = rg.x - lg.x;
        float dzGripper = rg.z - lg.z;
        float angleGripper = Mathf.Atan2(dzGripper, dxGripper) * Mathf.Rad2Deg;

        // 差值. 集装箱角度 - 爪子角度
        float delta = Mathf.DeltaAngle(angleGripper, angleContainer);

        // 限制在 ±10°
        float clamped = Mathf.Clamp(delta, -10f, 10f);
        float currentDeg = cantLock.Position * Mathf.Rad2Deg;
        float targetDeg = clamped;

        // 平滑设置 cantLock 到目标角度, 使用 cantTurnSpeedDeg
        while (Mathf.Abs(currentDeg - targetDeg) > 0.1f)
        {
            currentDeg = Mathf.MoveTowards(currentDeg, targetDeg, cantTurnSpeedDeg * Time.deltaTime);
            cantLock.Position = currentDeg * Mathf.Deg2Rad;
            cantLock1.Position = cantLock.Position;
            yield return null;
        }

        Debug.Log($"[CraneAuto] Cantilever aligned by slope. ContainerAngle={angleContainer:F1}, GripperAngle={angleGripper:F1}, applied={clamped:F1}° ");
    }
    // A类放车、B类卸车都可用：自动从 Trailer/Cube 里找 up/down
    // 将 targetContainer 的水平朝向与左右爪连线一致，并把中心对到两爪中点
    private float GetGripperBottomY()
    {
        float yMin = float.PositiveInfinity;
        var cols = gripperTransform ? gripperTransform.GetComponentsInChildren<Collider>() : null;
        if (cols != null)
        {
            foreach (var c in cols)
            {
                if (c != null && c.enabled) yMin = Mathf.Min(yMin, c.bounds.min.y);
            }
        }
        // 若没找到碰撞体，可按需给个备选：gripperTransform.position.y
        return float.IsPositiveInfinity(yMin) ? gripperTransform.position.y : yMin;
    }

    // 取“箱子上表面到中心”的世界半高
    private float GetContainerHalfHeightWorld(Transform container)
    {
        var c = container ? container.GetComponentInChildren<Collider>() : null;
        if (c != null) return c.bounds.extents.y;                // 世界半高，含姿态
        return GetContainerDimension(true) * 0.5f;               // 退化：用标称高度
    }

    // —— 让箱子上表面“贴住”爪子下表面（并把水平中心对齐两爪中点）
    private void SeatContainerUnderGripper()
    {
        if (targetContainer == null || leftGripperRef == null || rightGripperRef == null || gripperTransform == null)
            return;

        // 1) XZ：中心对齐到两爪中点（保留你已有的朝向/斜率对齐逻辑）
        Vector3 gMid = (leftGripperRef.position + rightGripperRef.position) * 0.5f;
        Vector3 pos = targetContainer.position;
        pos.x = gMid.x; pos.z = gMid.z;

        // 2) Y：箱子上表面 = 爪子下表面 - 间隙
        float gripperBottom = GetGripperBottomY();
        float halfH = GetContainerHalfHeightWorld(targetContainer);
        pos.y = (gripperBottom - mountClearance01) - halfH;

        targetContainer.position = pos;

        // 稳定一下
        var rb = targetContainer.GetComponent<Rigidbody>();
        if (rb) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        var agx = ResolveContainerRB(targetContainer); // 若你有 AGX 刚体
        if (agx) { agx.LinearVelocity = Vector3.zero; agx.AngularVelocity = Vector3.zero; }
    }


    // 爪子沿集装箱斜率方向对齐（支持爪子相对箱体已旋转 180° 的情况）
    private IEnumerator AlignClawsOnContainerZ()
    {
        if (gripLLock == null || gripRLock == null ||
            leftGripperRef == null || rightGripperRef == null 
            )
            yield break;
        Transform L, R;
        if (!TryGetContainerLRRefs(targetContainer, out L, out R))
        {
            Debug.LogWarning("[CraneAuto] Container LR refs not found on targetContainer.");
            yield break;
        }

        /*Transform L = leftContainerRef;
        Transform R = rightContainerRef;*/
        // 1) 读入端点（世界坐标）
        Vector3 lc = L.position;
        Vector3 rc = R.position;

        // —— 按“就近原则”决定配对（两种配对求和距离，取更小者）——
        Vector2 gL = new Vector2(leftGripperRef.position.x, leftGripperRef.position.z);
        Vector2 gR = new Vector2(rightGripperRef.position.x, rightGripperRef.position.z);
        Vector2 cL = new Vector2(lc.x, lc.z);
        Vector2 cR = new Vector2(rc.x, rc.z);

        float costKeep = (gL - cL).sqrMagnitude + (gR - cR).sqrMagnitude; // 左->左, 右->右
        float costSwap = (gL - cR).sqrMagnitude + (gR - cL).sqrMagnitude; // 左->右, 右->左
        bool flipped = costSwap < costKeep;

        // 根据配对结果，确定本次对齐使用的“语义左/右”容器端点
        Vector3 contL = flipped ? rc : lc;   // 更靠近左爪的端点
        Vector3 contR = flipped ? lc : rc;   // 更靠近右爪的端点

        // 2) 计算容器左右端点在 XZ 平面的单位方向（爪子只沿此方向滑）
        Vector3 dir3D = contR - contL; dir3D.y = 0f;
        if (dir3D.sqrMagnitude < 1e-6f) yield break; // 退避：端点重合
        Vector3 slideDir = dir3D.normalized;

        // 3) 迭代滑移：各自朝对应端点推进
        while (true)
        {
            Vector3 gripL = leftGripperRef.position;
            Vector3 gripR = rightGripperRef.position;

            // 投影到滑移方向上的“标量误差”
            // （保持你原来的符号习惯：左用 grip-cont，右用 cont-grip）
            float projL = Vector3.Dot(gripL - contL, slideDir);   // >0 表示左爪在目标“前方”
            float projR = Vector3.Dot(contR - gripR, slideDir);   // >0 表示右爪在目标“前方(相反写法)”

            // 终止条件：两侧都在一步精度内
            if (Mathf.Abs(projL) <= clawStep && Mathf.Abs(projR) <= clawStep)
                break;

            if (gripLLock != null && !Mathf.Approximately(projL, 0f))
                gripLLock.Position += Mathf.Sign(projL) * clawStep;

            if (gripRLock != null && !Mathf.Approximately(projR, 0f))
                gripRLock.Position += Mathf.Sign(projR) * clawStep;
            Debug.Log($"[CraneAuto] Projections → Left={projL:F3}, Right={projR:F3},contL={contL:F3}, gripL={gripL:F3},contR={contR:F3}, gripR={gripR:F3}");
            yield return null;
        }

        Debug.Log($"[CraneAuto] Claws aligned along container slope. flipped={flipped}");
    }

    /// <summary>
    /// 获取车辆当前的运动方向，若速度过小则退回使用 craneTransform.forward
    /// </summary>
    /// <summary>
    /// 若车速足够大，返回速度方向；否则退回使用朝向（带前向修正）
    /// </summary>
    private void MountContainerOnTruck(Transform center, Transform upRef, Transform downRef)
    {
        if (targetContainer == null) { Debug.LogError("[A-Crane] container missing on mount."); return; }

        // 1) 水平朝向（拖车 up->down 的 XZ 方向）
        Vector3 fwd = (downRef.position - upRef.position); fwd.y = 0f;
        if (fwd.sqrMagnitude < 1e-6f) fwd = transform.forward;      // 兜底
        Quaternion yawOnly = Quaternion.LookRotation(fwd.normalized, Vector3.up);
        // 保留“水平”航向，清掉俯仰/侧倾
        targetContainer.rotation = yawOnly;

        // 2) 高度：甲板顶 + 箱子半高 + 余量
        float halfH = 2.40f * 0.5f;
        Vector3 pos = targetContainer.position;
        pos.y = center.position.y + deckTopOffset + halfH + mountClearance;
        targetContainer.position = pos;

        // 3) 如用父子挂载（非 AGX 约束），建议刚体临时 kinematic
        var rb = targetContainer.GetComponent<Rigidbody>();
        if (rb) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        Debug.Log("[A-Crane] mounted container (yaw aligned, height set).");
    }
    // 在卡车层级里（优先）或拖车中心附近找到车上的集装箱
    private bool TryFindContainerOnTruck(Transform truck, out Transform container)
    {
        container = null;
        if (truck == null) return false;

        // a) 直接在卡车子节点里找 ContainerIdentifier（最稳妥）
        var id = truck.GetComponentInChildren<ContainerIdentifier>();
        if (id != null) { container = id.transform; return true; }

        // b) 兜底：以拖车中心为圆心，做一次小范围搜索
        Transform center, upRef, downRef;
        if (TryGetTrailerRefs(out center, out upRef, out downRef) && center != null)
        {
            const float r = 3.5f; // 视你的车板宽度调整
            var cols = Physics.OverlapSphere(center.position, r, ~0, QueryTriggerInteraction.Ignore);
            foreach (var c in cols)
            {
                var cid = c.GetComponentInParent<ContainerIdentifier>();
                if (cid != null) { container = cid.transform; return true; }
            }
        }
        return false;
    }

    #region Utility
    private void SetAttach(bool attach)
    {
        foreach (var c in gripperAttachConstraints)
            if (c != null)
                c.enabled = attach;
    }

    private void SetWheelSpeed(float spd)
    {
        foreach (var w in wheelCtrls)
            if (w != null)
                w.Speed = spd;
    }

    private void StopWheels()
    {
        SetWheelSpeed(0f);
    }

    private IEnumerator AdjustRods(float targetHeight)
    {
        if (rodLk == null || rodRk == null) yield break;
        while (Mathf.Abs(rodLk.Position - targetHeight) > rodStep)
        {
            float next = Mathf.MoveTowards(rodLk.Position, targetHeight, rodStep);
            rodLk.Position = next;
            rodRk.Position = next;
            yield return null;
        }
    }

    private float GetContainerDimension(bool getHeight)
    {
        Collider col = targetContainer.GetComponent<Collider>();
        if (col != null)
            return getHeight ? col.bounds.size.y : col.bounds.size.x;
        Box b = targetContainer.GetComponentInChildren<Box>();
        if (b != null)
        {
            Vector3 half = b.HalfExtents;
            return getHeight ? half.y * 2f : half.x * 2f;
        }
        return 1f;
    }

    private void CloseClawsToGrip()
    {
        if (gripLLock != null)
            gripLLock.Position += gripperMargin;
        if (gripRLock != null)
            gripRLock.Position -= gripperMargin;
        // 夹紧

        if (useAGXAttach) SetAttach(true);
        else AttachContainerToGripper();
    }
    /// <summary>
    /// 打开爪子，释放集装箱
    /// </summary>
    private void OpenClaws()
    {
        if (gripLLock != null)
            gripLLock.Position -= gripperMargin;
        if (gripRLock != null)
            gripRLock.Position += gripperMargin;
    }

    private LockController GetLock(Constraint c)
    {
        return c != null ? c.GetController<LockController>() : null;
    }


    // 当前 targetContainer 上找到可用的 AGX 刚体（不缓存）
    private AGXUnity.RigidBody ResolveContainerRB(Transform container)
    {
        if (container == null) return null;
        return container.GetComponent<AGXUnity.RigidBody>()
            ?? container.GetComponentInParent<AGXUnity.RigidBody>()
            ?? container.GetComponentInChildren<AGXUnity.RigidBody>();
    }
    private void AttachContainerToGripper()
    {
        if (gripperTransform01 == null || targetContainer == null) return;

        carried = targetContainer;                           // 独立保存
        carriedRB = ResolveContainerRB(carried);
        if (carriedRB != null) carriedRB.enabled = false;    // 退出 AGX 解算

        // —— 与 LateUpdate 同一“中点+Yaw”的局部系 —— 
        Vector3 L = leftGripperRef.position;
        Vector3 R = rightGripperRef.position;
        Vector3 mid = 0.5f * (L + R);

        Vector3 dir = (R - L); dir.y = 0f;
        if (dir.sqrMagnitude < 1e-6f)
            dir = (gripperTransform01 != null ? gripperTransform01.forward : Vector3.forward);

        float yawDeg = Quaternion.LookRotation(dir.normalized, Vector3.up).eulerAngles.y;
        Quaternion basisYaw = Quaternion.Euler(0f, yawDeg, 0f);

        // 仅水平面的相对位姿
        carriedLocalPos = Quaternion.Inverse(basisYaw) * (carried.position - mid);
        float contYaw = carried.eulerAngles.y;
        carriedLocalRot = Quaternion.Euler(0f, Mathf.DeltaAngle(yawDeg, contYaw), 0f);

        carried.SetParent(gripperTransform01, true);
        // —— 抓起后做一次四点贴合（仅做平移），确保四参考点对齐 ——
        // 已有变量：basisYaw、mid、carried、carriedLocalPos（见上文计算）  :contentReference[oaicite:1]{index=1}
        Transform lf1, lf2, rf1, rf2, lc1, lc2, rc1, rc2;
        if (TryGetGripperFourRefs(out lf1, out lf2, out rf1, out rf2) &&
            TryGetContainerFourRefs(carried, out lc1, out lc2, out rc1, out rc2))
        {
            // 先按“左右最近”判断是否需要 L/R 互换（与你现有 LR 配对一致）
            Transform Lroot, Rroot;
            if (!TryGetContainerLRRefs(carried, out Lroot, out Rroot)) {  }
            else
            {
                Vector2 gL = new Vector2(leftGripperRef.position.x, leftGripperRef.position.z);
                Vector2 gR = new Vector2(rightGripperRef.position.x, rightGripperRef.position.z);
                Vector2 cL = new Vector2(Lroot.position.x, Lroot.position.z);
                Vector2 cR = new Vector2(Rroot.position.x, Rroot.position.z);

                float keep = (gL - cL).sqrMagnitude + (gR - cR).sqrMagnitude;
                float swap = (gL - cR).sqrMagnitude + (gR - cL).sqrMagnitude;
                bool flipped = swap < keep;
                if (flipped)
                {
                    // 左右根交换 ⇒ 左侧候选改用 rc1/rc2，右侧候选改用 lc1/lc2
                    var t1 = lc1; var t2 = lc2; lc1 = rc1; lc2 = rc2; rc1 = t1; rc2 = t2;
                }
            }

            // 再按“前后最近”决定每侧 c1/c2 是否与 f1/f2 互换
            // 左侧
            {
                float keep = (lf1.position - lc1.position).sqrMagnitude + (lf2.position - lc2.position).sqrMagnitude;
                float swap = (lf1.position - lc2.position).sqrMagnitude + (lf2.position - lc1.position).sqrMagnitude;
                if (swap < keep) { var t = lc1; lc1 = lc2; lc2 = t; }
            }
            // 右侧
            {
                float keep = (rf1.position - rc1.position).sqrMagnitude + (rf2.position - rc2.position).sqrMagnitude;
                float swap = (rf1.position - rc2.position).sqrMagnitude + (rf2.position - rc1.position).sqrMagnitude;
                if (swap < keep) { var t = rc1; rc1 = rc2; rc2 = t; }
            }

            // 用四个点的平均位移做一次平移微调（不改旋转）
            Vector3 d =
                (lf1.position - lc1.position) +
                (lf2.position - lc2.position) +
                (rf1.position - rc1.position) +
                (rf2.position - rc2.position);
            d *= 0.25f;

            carried.position += d;

            // 同步修正携带局部位移，避免 LateUpdate 把它“拉回去”
            carriedLocalPos += Quaternion.Inverse(basisYaw) * d;

            Debug.Log($"four points have done/");
        }
        carried.SetParent(gripperTransform01, true); 

        carrying = true;
        Debug.Log($"[Carry] parent={carried.parent?.name}");
    }
    // 爪子四点：leftGripperRef 下找 lf1/lf2；rightGripperRef 下找 rf1/rf2
    bool TryGetGripperFourRefs(out Transform lf1, out Transform lf2, out Transform rf1, out Transform rf2)
    {
        lf1 = lf2 = rf1 = rf2 = null;
        if (!leftGripperRef || !rightGripperRef) return false;

        lf1 = FindDeepChild(leftGripperRef, "lf1");
        lf2 = FindDeepChild(leftGripperRef, "lf2");
        rf1 = FindDeepChild(rightGripperRef, "rf1");
        rf2 = FindDeepChild(rightGripperRef, "rf2");
        return lf1 && lf2 && rf1 && rf2;
    }

    // 箱子四点：leftrefcon 下 lc1/lc2；rightrefcon 下 rc1/rc2
    bool TryGetContainerFourRefs(Transform cont,
        out Transform lc1, out Transform lc2, out Transform rc1, out Transform rc2)
    {
        lc1 = lc2 = rc1 = rc2 = null;
        if (!cont) return false;




        lc1 = FindDeepChild(cont, "lc1");
        lc2 = FindDeepChild(cont, "lc2");
        rc1 = FindDeepChild(cont, "rc1");
        rc2 = FindDeepChild(cont, "rc2");
        return lc1 && lc2 && rc1 && rc2;
    }
    // === 抓起后快速把爪子&悬臂复原，方便倒车 ===
    private IEnumerator ResetGripperCantBoomForReverse()
    {
        

       

        // 3) 悬臂伸缩回到起始位置（原 boom 伸出量）
        if (boomLock != null)
        {
            while (Mathf.Abs(boomLock.Position - _homeBoomPos) > 1.1f)
            {
                boomLock.Position = Mathf.MoveTowards(boomLock.Position, _homeBoomPos, boomStep);
                yield return null;
            }
        }
        
        // 2) 爪子（cantilever/yaw）回到起始角
        if (cantLock != null)
        {
            // 用 MoveTowardsAngle + DeltaAngle，避免 0/360 跳变
            while (Mathf.Abs(Mathf.DeltaAngle(cantLock.Position * Mathf.Rad2Deg, _homeCantDeg)) > 0.1f)
            {
                float now = cantLock.Position * Mathf.Rad2Deg;
                float next = Mathf.MoveTowardsAngle(now, _homeCantDeg,  cantTurnSpeedDeg * Time.deltaTime);
                cantLock.Position = next * Mathf.Deg2Rad;
                cantLock1.Position = cantLock.Position;

                yield return null;
            }
        }
    }



    private void DetachContainerFromGripper()
    {
        if (!carrying) return;
        carrying = false;

        if (carried != null && carried.parent == gripperTransform01)
            carried.SetParent(null, true);

        if (carriedRB != null) carriedRB.enabled = true;

        carried = null;
        carriedRB = null;
    }

    void LateUpdate()
    {
        if (carrying && carried != null && leftGripperRef != null && rightGripperRef != null)
        {
            // —— 以左右爪参考点“中点+水平朝向(Yaw)”为携带参考系 ——
            Vector3 L = leftGripperRef.position;
            Vector3 R = rightGripperRef.position;
            Vector3 mid = 0.5f * (L + R);

            Vector3 dir = (R - L); dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f)
                dir = (gripperTransform01 != null ? gripperTransform01.forward : Vector3.forward);

            // 只取 Yaw
            float yawDeg = Quaternion.LookRotation(dir.normalized, Vector3.up).eulerAngles.y;
            Quaternion basisYaw = Quaternion.Euler(0f, yawDeg, 0f);

            // 用“水平基坐标”还原
            carried.position = mid + basisYaw * carriedLocalPos;
            carried.rotation = basisYaw * carriedLocalRot;
        }


    }

    #endregion
    // === 从目标集装箱上动态解析左右参考点（一次调用搞定） ===
    private bool TryGetContainerLRRefs(Transform cont, out Transform left, out Transform right)
    {
        left = right = null;
        if (cont == null) return false;

        // 1) 直接按约定名字找（你说过 prefab 里有 "leftRefCon"/"rightRefCon"）
        left = cont.Find("leftrefcon");
        right = cont.Find("rightrefcon");

        // 2) 如果名字不同，兜底在子层级里搜一遍
        if (left == null || right == null)
        {
            foreach (var t in cont.GetComponentsInChildren<Transform>(true))
            {
                if (left == null && t.name.Equals("leftrefcon", System.StringComparison.OrdinalIgnoreCase)) left = t;
                if (right == null && t.name.Equals("rightrefcon", System.StringComparison.OrdinalIgnoreCase)) right = t;
            }
        }
        return left != null && right != null;
    }

    private IEnumerator WaitTruckCleared(Transform truck, float minDist, float timeout)
    {
        float t = 0f;
        while (truck != null && t < timeout)
        {
            Vector2 me = new Vector2(gripperTransform.position.x, gripperTransform.position.z);
            Vector2 tp = new Vector2(truck.position.x, truck.position.z);
            float d = Vector2.Distance(me, tp);
            // 你想要的调试点
            Debug.Log($"[B-Crane] wait truck clear: d={d:F1}m");
            Debug.Log($"[B-Crane] wait truck clear: me={me} tp={tp}, ");
            if (d > minDist) break;
            t += Time.deltaTime;
            yield return null;
        }
    }


    private int SelectNextStackIndex()
    {
        if (bStackPoints == null || bStackPoints.Length == 0) return -1;

        int N = bStackPoints.Length;
        for (int k = 0; k < N; k++)
        {
            int i = (bNextStackIndex + k) % N;
            if (bStackLayers == null || bStackLayers.Length != N) return i; // 兜底
            if (bStackLayers[i] < maxLayersPerStack) return i;              // 该堆位还没满
        }
        return -1; // 全满了
    }

    // 获取拖车基准：中心(Cube) & 上/下(Cube up/down)
    private Transform FindDeepChild(Transform parent, string name)
    {
        if (!parent) return null;
        foreach (Transform t in parent.GetComponentsInChildren<Transform>(true))
            if (t.name == name) return t;
        return null;
    }

    private Transform FindDeepChildStartsWith(Transform parent, string prefix)
    {
        if (!parent) return null;
        foreach (Transform t in parent.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    // 获取拖车基准：中心(Cube) & 上/下(Cube up/down)
    // 现在：只在 Trailer 之下查找，不再退回整车 Transform
    private bool TryGetTrailerRefs(out Transform center, out Transform up, out Transform down)
    {
        center = up = down = null;
        if (!targetDropTruck) { DBG("[TrailerRefs] targetDropTruck == null"); return false; }

        // ① Trailer 节点（精确匹配失败，则用 startsWith 兜底，比如 'Trailer (1)'）
        Transform trailer = FindDeepChild(targetDropTruck, trailerNodeName)
                         ?? FindDeepChildStartsWith(targetDropTruck, trailerNodeName);
        if (!trailer) { DBG($"[TrailerRefs] Trailer '{trailerNodeName}' NOT found under '{targetDropTruck.name}'"); return false; }

        // ② Cube 节点（必须存在）
        Transform cubeRoot = FindDeepChild(trailer, cubeNodeName);
        if (!cubeRoot) { DBG($"[TrailerRefs] Cube '{cubeNodeName}' NOT found under '{trailer.name}'"); return false; }

        // ③ 上/下标记（必须存在）
        up = FindDeepChild(cubeRoot, cubeUpName);
        down = FindDeepChild(cubeRoot, cubeDownName);
        if (!up || !down)
        {
            DBG($"[TrailerRefs] '{cubeUpName}' or '{cubeDownName}' NOT found under '{cubeRoot.name}'");
            return false;
        }

        // ④ center=Cube（不再退回到 truck Transform，避免距离算错）
        center = cubeRoot;

        // Debug 输出
        DBG($"[TrailerRefs] truck   : {targetDropTruck.name} @ {V30(targetDropTruck.position)}");
        DBG($"[TrailerRefs] trailer : {trailer.name} @ {V30(trailer.position)}");
        DBG($"[TrailerRefs] center  : {center.name}  @ {V30(center.position)}");
        DBG($"[TrailerRefs] up      : {up.name}      @ {V30(up.position)}");
        DBG($"[TrailerRefs] down    : {down.name}    @ {V30(down.position)}");

        // 斜率角度（仅供检查）
        Vector3 a = up.position; a.y = 0f;
        Vector3 b = down.position; b.y = 0f;
        float angleDeg = Mathf.Atan2(b.z - a.z, b.x - a.x) * Mathf.Rad2Deg;
        DBG($"[TrailerRefs] slopeAngleXZ = {angleDeg:F1} deg");

        return true;
    }
    // CraneAutoOperationManage.cs
    // 在堆场箱体(复制自集装箱)上找左右参考点，名字按你项目里：leftrefcon / rightrefcon
    private bool TryGetContainerSlopeRefs(Transform container, out Transform upRef, out Transform downRef)
    {
        upRef = downRef = null;
        if (!container) return false;

        // 复用已有的深搜工具
        var left = FindDeepChild(container, "leftrefcon") ?? FindDeepChildStartsWith(container, "leftrefcon");
        var right = FindDeepChild(container, "rightrefcon") ?? FindDeepChildStartsWith(container, "rightrefcon");

        if (left && right) { upRef = left; downRef = right; return true; }
        return false;
    }

    /// <summary>
    /// 中控给本机分配新任务后调用
    /// </summary>
    public void AssignTask(int containerID, int truckID)
    {
        Debug.Log($"[Crane {craneID}] 接收到任务，集装箱 {containerID}，卡车 {truckID}");
        if (isOperating) return;

        assignedContainerID = containerID;   // ✅ 必须补上（抽象模式也需要一个ID占位）

        // A方案：抽象模式不再需要真实container
        if (!abstractServiceMode)
        {
            targetContainer = ContainerManager.Instance
                .GetContainerByID(containerID)?.transform;
        }
        else
        {
            targetContainer = null;
        }

        assignedTruckID = truckID;
        targetDropTruck = truckManager.Instance.GettruckByID(truckID);

        truckDrive = targetDropTruck != null
            ? targetDropTruck.GetComponent<AutoDriveWithReverseAndSlowDown>()
            : null;

        isOperating = true;
        if (abstractServiceMode)
        {
            if (craneClass == CraneClass.A) StartCoroutine(AbstractASequence());
            else StartCoroutine(AbstractBUnloadFlow()); // 注意：B类通常由 BeginYardJob 启动，这里只是兜底
            return;
        }
        if (craneClass == CraneClass.A)
        {
            /*var latest = ContainerSpawner.GetLastSpawnedFor(craneID);
            if (latest != null) targetContainer = latest;*/
            StartCoroutine(OperationSequence());
        }
        else
            StartCoroutine(BOperationSequence());
    }


    void Update()
    {
        if (craneTransform != null && gripperTransform != null)
        {
            Vector3 gripWorld = gripperTransform.position;
            // Debug.Log($"[CraneAuto] Gripper pos: {gripWorld:F2}");
        }
    }
}
