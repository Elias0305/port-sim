using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using MyGame;

public class CentralDispatcher : MonoBehaviour
{
    // ====== 1. 添加到类的字段区域（在现有字段后面） ======

    [Header("=== RL Dispatch Settings ===")]
    public bool useRLDispatch = false;  // 启用RL调度
    public DispatchRules.RuleType currentRule = DispatchRules.RuleType.ShortestDistance;

    // 卡车空闲开始时间（用于计算等待时长）
    private Dictionary<int, float> truckIdleStartTime = new Dictionary<int, float>();


    // ====== 2. 添加以下公开getter方法（供KPIManager调用） ======

    #region === KPI Getters ===

    /// <summary>获取空闲卡车数量</summary>
    public int GetIdleTruckCount() => idleTrucks.Count;

    /// <summary>获取空闲A类起重机数量</summary>
    public int GetIdleACraneCount() => idleACranes.Count;

    /// <summary>获取空闲B类起重机数量</summary>
    public int GetIdleBCraneCount() => idleBCranes.Count;

    /// <summary>获取任务队列长度</summary>
    public int GetJobQueueLength() => jobQueue.Count;

    /// <summary>获取等待卸货的卡车数量</summary>
    public int GetPendingDropoffCount() => pendingDropoffs.Count;

    /// <summary>获取卡车位置</summary>
    public Vector3 GetTruckPosition(int truckID)
    {
        if (trucks.TryGetValue(truckID, out var truck) && truck != null)
            return truck.transform.position;
        return Vector3.zero;
    }

    /// <summary>获取起重机位置</summary>
    public Vector3 GetCranePosition(int craneID)
    {
        if (cranes.TryGetValue(craneID, out var crane) && crane != null)
            return crane.transform.position;
        return Vector3.zero;
    }

    /// <summary>获取卡车空闲等待时间</summary>
    public float GetTruckIdleWaitTime(int truckID)
    {
        if (truckIdleStartTime.TryGetValue(truckID, out float startTime))
            return Time.time - startTime;
        return 0f;
    }

    /// <summary>获取所有空闲卡车ID列表</summary>
    public List<int> GetIdleTruckIDs() => new List<int>(idleTrucks);

    /// <summary>获取所有起重机ID列表</summary>
    public List<int> GetAllCraneIDs() => new List<int>(cranes.Keys);

    /// <summary>获取A类起重机ID列表</summary>
    public List<int> GetACraneIDs()
    {
        var result = new List<int>();
        foreach (var kvp in cranes)
        {
            if (kvp.Value.craneClass == CraneAutoOperationManager.CraneClass.A)
                result.Add(kvp.Key);
        }
        return result;
    }

    /// <summary>获取B类起重机ID列表</summary>
    public List<int> GetBCraneIDs()
    {
        var result = new List<int>();
        foreach (var kvp in cranes)
        {
            if (kvp.Value.craneClass == CraneAutoOperationManager.CraneClass.B)
                result.Add(kvp.Key);
        }
        return result;
    }

    #endregion

    public static CentralDispatcher Instance { get; private set; }

    // Registered cranes and trucks
    private Dictionary<int, CraneAutoOperationManager> cranes = new Dictionary<int, CraneAutoOperationManager>();
    private Dictionary<int, AutoDriveWithReverseAndSlowDown> trucks = new Dictionary<int, AutoDriveWithReverseAndSlowDown>();
    private readonly Dictionary<int, int> truckToCrane = new();

    // Pending tasks: (containerID, truckID)
    private readonly Queue<(int jobID, int aCraneID)> jobQueue = new();
    private int nextJobID = 1;
    // Idle resources
    private readonly HashSet<int> idleCranes = new HashSet<int>();
    private readonly HashSet<int> idleTrucks = new HashSet<int>();
    private readonly HashSet<int> idleACranes = new HashSet<int>();
    private readonly HashSet<int> idleBCranes = new HashSet<int>();
    // 字段（CentralDispatcher 类里）
    private readonly HashSet<int> storedContainers = new HashSet<int>();
    public bool IsStored(int containerID) => storedContainers.Contains(containerID);
    // 载货后等待 B 卸货的队列（B 忙时不会丢单）
    private readonly Queue<(int aCraneID, int truckID)> pendingDropoffs = new();
    private readonly HashSet<int> waitingDropoffTrucks = new(); // 防重复入队

    // ★ 新增：记录"已完成装货，正在去B或等待B"的卡车
    // 这是唯一的新增字段，用于防止这些卡车被A重新调用
    private readonly HashSet<int> trucksLoadedAndEnRouteToB = new();

    // 允许车辆/外部查询已注册的起重机
    public bool TryGetCrane(int id, out CraneAutoOperationManager crane)
        => cranes.TryGetValue(id, out crane);
    private readonly HashSet<int> aCraneHasPendingJob = new();
    public bool autoGenerateJobs = true;
    // 允许车辆查询：自己当前映射到哪台起重机（A 阶段映射到 A，B 阶段映射到 B）
    public bool TryGetMappedCraneForTruck(int truckID, out int craneID)
        => truckToCrane.TryGetValue(truckID, out craneID);
    private readonly Dictionary<int, int> craneOccupiedByTruck = new();
    private readonly Dictionary<int, int> truckStayingAtCrane = new();  // truckID -> craneID
    private readonly HashSet<int> cranesWaitingForTruckToLeave = new();
    [Header("=== Staging Area (中转站) ===")]
    [Tooltip("中转站位置（世界坐标）")]
    public Transform[] stagingPoints;  // 在 Inspector 中设置多个中转站点

    // 记录哪些卡车正在前往中转站
    private readonly HashSet<int> trucksGoingToStaging = new();

    // 记录每辆 idle 卡车停在哪个 crane（用于判断是否需要去中转站）
    private readonly Dictionary<int, int> idleTruckAtCrane = new();

    void Awake()
    {
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Debug.unityLogger.logEnabled = false;

        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        // DontDestroyOnLoad(gameObject);

        // Register all existing trucks
        foreach (var idComp in FindObjectsOfType<truckIdentifier>())
        {
            var drive = idComp.GetComponent<AutoDriveWithReverseAndSlowDown>();
            if (drive != null)
            {
                RegisterTruck(drive, idComp.truckID);

                Debug.Log($"[Dispatcher] Registered Truck {idComp.truckID}");
            }
            else
            {
                Debug.LogError($"[Dispatcher] Truck {idComp.truckID} missing AutoDrive script");
            }
        }

        // Optionally start a dispatch loop
        StartCoroutine(DispatchLoop());
    }

    // Continually attempt to dispatch whenever state changes
    private IEnumerator DispatchLoop()
    {
        while (true)
        {
            TryServePendingDropoffs();
            TryDispatch();
            yield return new WaitForSeconds(0.5f);
        }
    }
    private void EnsureOnePendingJobForA(int aCraneID)
    {
        if (!autoGenerateJobs) return;
        if (aCraneHasPendingJob.Contains(aCraneID)) return;

        int jobID = nextJobID++;
        jobQueue.Enqueue((jobID, aCraneID));
        aCraneHasPendingJob.Add(aCraneID);

        Debug.Log($"[Dispatcher] Auto JOB {jobID} queued for A-crane {aCraneID}");
    }
    private Vector3 GetNearestStagingPoint(Vector3 fromPos)
    {
        if (stagingPoints == null || stagingPoints.Length == 0)
        {
            // 如果没有设置中转站，返回一个默认位置（可以根据场景调整）
            Debug.LogWarning("[Dispatcher] No staging points configured!");
            return fromPos + new Vector3(20f, 0f, 20f);  // 简单偏移
        }

        Vector3 best = stagingPoints[0].position;
        float bestDist = float.MaxValue;

        foreach (var sp in stagingPoints)
        {
            if (sp == null) continue;
            float d = (sp.position - fromPos).sqrMagnitude;
            if (d < bestDist)
            {
                bestDist = d;
                best = sp.position;
            }
        }

        return best;
    }
    private void SendTruckToStaging(int truckID)
    {
        if (!trucks.TryGetValue(truckID, out var truck))
            return;

        Vector3 truckPos = truck.transform.position;
        Vector3 stagingPos = GetNearestStagingPoint(truckPos);

        trucksGoingToStaging.Add(truckID);

        // 调用卡车的 GoToStaging 方法
        truck.GoToStaging(stagingPos);

        Debug.Log($"[Dispatcher] Truck {truckID} -> Staging at {stagingPos}");
    }
    /// <summary>
    /// Called by external systems or spawner when a new container appears.
    /// </summary>
    public void QueueTask(int containerID, int craneID)
    {
        jobQueue.Enqueue((containerID, craneID));
        aCraneHasPendingJob.Add(craneID); // 认为该A机已有待处理job
        Debug.Log($"[Dispatcher] Received task(job={containerID}) -> A-crane {craneID}");
        TryDispatch();
    }
    public void EnqueueJob(int aCraneID)
    {
        int jobID = nextJobID++;
        jobQueue.Enqueue((jobID, aCraneID));
        Debug.Log($"[Dispatcher] New JOB {jobID} -> A-crane {aCraneID}");
        TryDispatch();
    }

    /// <summary>
    /// Register a crane instance; mark it idle and try dispatch.
    /// </summary>
    public void RegisterCrane(CraneAutoOperationManager crane)
    {
        int id = crane.craneID;
        cranes[id] = crane;
        craneOccupiedByTruck[id] = -1;
        if (crane.craneClass == CraneAutoOperationManager.CraneClass.A)
        {
            idleACranes.Add(id);
            EnsureOnePendingJobForA(id);

        }
        else
            idleBCranes.Add(id);

        crane.OnReadyForPickup += HandleCraneReadyForPickup;
        crane.OnReadyForDropoff += HandleCraneReadyForDropoff;

        Debug.Log($"[Dispatcher] Registered Crane {id} (Class {crane.craneClass})");

        TryDispatch();
    }

    /// <summary>
    /// Register a truck instance; mark it idle and try dispatch.
    /// </summary>
    public void RegisterTruck(AutoDriveWithReverseAndSlowDown truck, int truckID)
    {
        if (truck == null)
        {
            Debug.LogError("[Dispatcher] RegisterTruck called with null truck.");
            return;
        }

        if (truckID < 0)
        {
            Debug.LogError($"[Dispatcher] RegisterTruck: invalid truckID={truckID} from truck='{truck.name}'. " +
                           $"Check truckIdentifier + rigid.cs _truckID init.");
            return;
        }

        bool alreadySame = trucks.TryGetValue(truckID, out var existing) && existing == truck;

        // Always keep latest reference (safe)
        trucks[truckID] = truck;
        idleTrucks.Add(truckID);
        truckIdleStartTime[truckID] = Time.time;

        // Rebind events safely (idempotent)
        truck.OnArrivedAtPickup -= HandleTruckArrivedAtPickup;
        truck.OnArrivedAtPickup += HandleTruckArrivedAtPickup;
        truck.OnArrivedAtDropoff -= HandleTruckArrivedAtDropoff;
        truck.OnArrivedAtDropoff += HandleTruckArrivedAtDropoff;

        if (!alreadySame)
            Debug.Log($"[Dispatcher] Registered Truck {truckID} ({truck.name})");

        TryDispatch();
    }

    private bool HasIdleTruckStayingAt(int craneID)
    {
        foreach (var kvp in truckStayingAtCrane)
        {
            if (kvp.Value == craneID)
            {
                Debug.Log($"[Dispatcher] Crane {craneID} has idle Truck {kvp.Key} staying there");
                return true;
            }
        }
        return false;
    }
    private void MarkTruckStayingAt(int truckID, int craneID)
    {
        truckStayingAtCrane[truckID] = craneID;
        Debug.Log($"[Dispatcher] Truck {truckID} is now STAYING at Crane {craneID}");
    }

    /// <summary>
    /// 清除卡车的停留记录（当它接收新任务时）
    /// </summary>
    private void ClearTruckStaying(int truckID)
    {
        if (truckStayingAtCrane.TryGetValue(truckID, out int craneID))
        {
            truckStayingAtCrane.Remove(truckID);
            Debug.Log($"[Dispatcher] Truck {truckID} LEAVING Crane {craneID} (received new task)");
        }
    }

    private void ReleaseCrane(int craneID, int expectedTruckID = -1)
    {
        if (craneOccupiedByTruck.TryGetValue(craneID, out int currentTruck))
        {
            // 安全检查：只释放预期的卡车占用的 crane
            if (expectedTruckID >= 0 && currentTruck != expectedTruckID)
            {
                Debug.LogWarning($"[Dispatcher] Crane {craneID} occupied by Truck {currentTruck}, not {expectedTruckID}. Skip release.");
                return;
            }
            craneOccupiedByTruck[craneID] = -1;
            Debug.Log($"[Dispatcher] Crane {craneID} RELEASED (was Truck {currentTruck})");
        }
    }
    private void ReleaseCraneByTruck(int truckID)
    {
        foreach (var kvp in craneOccupiedByTruck)
        {
            if (kvp.Value == truckID)
            {
                craneOccupiedByTruck[kvp.Key] = -1;
                Debug.Log($"[Dispatcher] Crane {kvp.Key} RELEASED by Truck {truckID}");
                // 不 break，因为卡车可能先后占用 A 和 B（虽然正常流程不会同时占用两个）
            }
        }
    }
    // ★ 保持原有逻辑不变 - 取货点：通知对应的 A 类起重机
    private void HandleTruckArrivedAtPickup(int truckID)
    {
        if (truckID < 0)
        {
            Debug.LogError($"[Dispatcher] ArrivedAtPickup got invalid truckID={truckID}. " +
                           $"This means the truck never initialized _truckID (see rigid.cs Awake).");
            return;
        }
        if (truckToCrane.TryGetValue(truckID, out var aId) && cranes.TryGetValue(aId, out var crane))
        {
            crane.NotifyTruckArrivedAtPickup(truckID);
            Debug.Log($"[Dispatcher] Truck {truckID} reached A-crane {aId}.");
        }
        else
        {
            Debug.LogWarning($"[Dispatcher] ArrivedAtPickup: no mapped A-crane for truck {truckID}");
        }
    }

    // ★ 保持原有逻辑不变 - 卸货点：通知对应的 B 类起重机
    private void HandleTruckArrivedAtDropoff(int truckID)
    {
        if (truckToCrane.TryGetValue(truckID, out var bId) && cranes.TryGetValue(bId, out var crane))
        {
            crane.NotifyTruckArrivedAtYard(truckID);
            Debug.Log($"[Dispatcher] Truck {truckID} reached B-yard (B-crane {bId}).");
        }
        else
        {
            Debug.LogWarning($"[Dispatcher] ArrivedAtDropoff: no mapped B-crane for truck {truckID}");
        }
    }

    // 返回：最近 B 类起重机的ID 以及它的卡车停车点（世界坐标）
    private (int bCraneId, Vector3 worldPos) ChooseNearestBCraneSpot(Vector3 fromWorld)
    {
        int bestId = -1;
        float best = float.MaxValue;
        Vector3 bestPos = fromWorld;

        foreach (var kv in cranes)                   // 假设 cranes: Dictionary<int, CraneAutoOperationManage>
        {
            var c = kv.Value;
            if (c.craneClass != CraneAutoOperationManager.CraneClass.B) continue;

            // B类的"dropPoint"就是卡车来卸箱的停车点；若空就退回B起重机自身位置
            Vector3 p =
            c.dropPoint ? c.dropPoint.position :
            (c.truckdropPoints != null && c.truckdropPoints.Length > 0
                ? c.truckdropPoints[0].position
                : c.transform.position);

            float d = (p - fromWorld).sqrMagnitude;
            if (d < best) { best = d; bestId = kv.Key; bestPos = p; }
        }
        return (bestId, bestPos);
    }

    /// <summary>
    /// Notify that a crane has become idle.
    /// </summary>
    /// 
    // CentralDispatcher.cs
    public void MarkTruckIdle(int tid)
    {
        if (trucks.TryGetValue(tid, out var t) && t != null)
        {
            // 需要你在 rigid.cs 里加的 public bool IsLoaded()
            if (t.IsLoaded())
            {
                Debug.LogWarning($"[Dispatcher] MarkTruckIdle ignored: Truck {tid} is still LOADED.");
                return;
            }
        }
        idleTrucks.Add(tid);
        TryDispatch();
    }

    private (int bCraneId, Vector3 worldPos) ChooseNearestIdleBCraneSpot(Vector3 fromWorld)
    {
        int bestId = -1;
        float best = float.MaxValue;
        Vector3 bestPos = fromWorld;

        foreach (var id in idleBCranes)
        {
            // 跳过有卡车停留的 B-crane
            if (HasTruckStayingAtCrane(id))
            {
                Debug.Log($"[Dispatcher] B-Crane {id} has truck staying, skip");
                continue;
            }

            if (!cranes.TryGetValue(id, out var c)) continue;
            if (c.craneClass != CraneAutoOperationManager.CraneClass.B) continue;

            Vector3 p =
                c.dropPoint ? c.dropPoint.position :
                (c.truckdropPoints != null && c.truckdropPoints.Length > 0
                    ? c.truckdropPoints[0].position
                    : c.transform.position);

            float d = (p - fromWorld).sqrMagnitude;
            if (d < best) { best = d; bestId = id; bestPos = p; }
        }
        return (bestId, bestPos);
    }
    private IEnumerator SpawnAWhenReady(CraneAutoOperationManager crane)
    {
        var all = FindObjectsOfType<ContainerSpawner>();
        ContainerSpawner spawner = null;
        foreach (var s in all)
        {
            if (s != null && s.craneID == crane.craneID) { spawner = s; break; }
        }
        if (spawner == null)
        {
            Debug.LogError($"[Dispatcher] No ContainerSpawner matches A-crane {crane.craneID}");
            yield break;
        }


        while (!crane.ReadyForNextJob())            // 每 0.5s 查一次
        {
            yield return new WaitForSeconds(0.5f);
            Debug.Log("[Dispatcher] ask for container and A crane");
        }

        spawner.SpawnOne();
        Debug.Log("[Dispatcher] A-crane ready → SpawnOne()");
        idleACranes.Add(crane.craneID);
        TryDispatch();
    }
    /// <summary>
    /// Notify that a truck has arrived and is now idle.
    /// </summary>
    public void NotifyTruckIdle(int truckID)
    {
        if (trucks.TryGetValue(truckID, out var t) && t.IsLoaded())
        {
            Debug.LogWarning($"[Dispatcher] Truck {truckID} still LOADED -> refuse to mark idle.");
            return;
        }

        trucksLoadedAndEnRouteToB.Remove(truckID);
        trucksGoingToStaging.Remove(truckID);  // 清除去中转站标记

        // 记录卡车停在哪个 crane
        int lastCrane = -1;
        if (truckToCrane.TryGetValue(truckID, out lastCrane))
        {
            idleTruckAtCrane[truckID] = lastCrane;
            Debug.Log($"[Dispatcher] Truck {truckID} idle at Crane {lastCrane}");
        }

        truckToCrane.Remove(truckID);
        idleTrucks.Add(truckID);

        // 先尝试分配任务
        TryDispatch();

        // 如果卡车还在 idle 列表中（没有被分配任务），而且停在 crane 处，就去中转站
        if (idleTrucks.Contains(truckID) && lastCrane >= 0)
        {
            Debug.Log($"[Dispatcher] No task for Truck {truckID}, sending to staging area");
            idleTrucks.Remove(truckID);  // 暂时移出 idle（但仍然可以被分配任务）
            SendTruckToStaging(truckID);
        }
    }
    public void NotifyCraneIdle(int craneID)
    {
        if (!cranes.TryGetValue(craneID, out var crane))
        {
            Debug.LogError($"[Dispatcher] NotifyCraneIdle: unknown crane {craneID}");
            return;
        }

        Debug.Log($"[Dispatcher] Crane {craneID} is now idle");
        cranesWaitingForTruckToLeave.Add(craneID);


        if (crane.craneClass == CraneAutoOperationManager.CraneClass.A)
        {
            idleACranes.Add(craneID);
            EnsureOnePendingJobForA(craneID);
        }
        else
        {
            idleBCranes.Add(craneID);
            TryServePendingDropoffs();
        }
    }
    public void NotifyTruckLeavingCrane(int truckID, int craneID)
    {
        Debug.Log($"[Dispatcher] Truck {truckID} is LEAVING Crane {craneID}");

        // 如果这个 crane 正在等待卡车离开，现在可以真正变成 idle 了
        if (cranesWaitingForTruckToLeave.Remove(craneID))
        {
            if (cranes.TryGetValue(craneID, out var crane))
            {
                if (crane.craneClass == CraneAutoOperationManager.CraneClass.A)
                {
                    idleACranes.Add(craneID);
                    Debug.Log($"[Dispatcher] A-Crane {craneID} is now TRULY idle");
                }
                else
                {
                    idleBCranes.Add(craneID);
                    Debug.Log($"[Dispatcher] B-Crane {craneID} is now TRULY idle");
                    TryServePendingDropoffs();
                }
                TryDispatch();
            }
        }
    }
    public void NotifyContainerStored(int containerID, Vector3 worldPos, Quaternion worldRot)
    {
        Debug.Log($"[Dispatcher] Container {containerID} try to locked.");
        // 1) 查到这个箱子的 Transform
        var tr = ContainerManager.Instance.GetContainerByID(containerID);   // ← 正确查找
        if (tr == null)
        {
            // 兜底：场景里扫一遍（一次性）
            foreach (var ci in GameObject.FindObjectsOfType<ContainerIdentifier>())
                if (ci.containerID == containerID) { tr = ci.transform; break; }
        }
        if (tr == null) return;
        Debug.Log($"[Dispatcher] Container {containerID} whether it has a tr.");


        // 2) 脱离任何父物体，放到指定世界位姿
        tr.SetParent(null, true);
        tr.position = worldPos;
        tr.rotation = worldRot;

        // 3) 冻结 Unity 刚体
        var rb = tr.GetComponent<Rigidbody>();
        if (rb)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }

        // 4) 冻结 AGX 刚体（没有 API 时直接禁用组件即可）
        var agx = ResolveContainerRB(tr);
        if (agx)
        {
            agx.LinearVelocity = Vector3.zero;
            agx.AngularVelocity = Vector3.zero;
            agx.enabled = false;
        }

        // 5) 标记已入库
        storedContainers.Add(containerID);
        Debug.Log($"[Dispatcher] Container {containerID} stored & locked at yard.");
    }

    public void NotifyTruckArrivedAtStaging(int truckID)
    {
        Debug.Log($"[Dispatcher] Truck {truckID} arrived at staging area");

        trucksGoingToStaging.Remove(truckID);
        idleTruckAtCrane.Remove(truckID);  // 不再停在任何 crane

        // 重新加入 idle 列表
        if (!idleTrucks.Contains(truckID))
        {
            idleTrucks.Add(truckID);
        }

        // 尝试分配任务
        TryDispatch();
    }


    // 放在 CentralDispatcher 类里任意位置（例如类末尾前）
    private static AGXUnity.RigidBody ResolveContainerRB(Transform t)
    {
        if (t == null) return null;
        return t.GetComponent<AGXUnity.RigidBody>()
            ?? t.GetComponentInParent<AGXUnity.RigidBody>()
            ?? t.GetComponentInChildren<AGXUnity.RigidBody>();
    }

    // ★ 关键修复：A-crane 通知卡车去取货时的保护
    private void HandleCraneReadyForPickup(int craneID, int truckID, Vector2 pickupPos)
    {
        // ★ 新增保护：如果卡车已经装货完成正在去B或等待B，忽略A的pickup请求
        if (trucksLoadedAndEnRouteToB.Contains(truckID))
        {
            Debug.LogWarning($"[Dispatcher] Ignore pickup from A{craneID}: truck {truckID} is already loaded and en-route to B.");
            return;
        }

        // 只有"已经进入去卸货阶段（映射到某台 B 机）"才拦截
        if (truckToCrane.TryGetValue(truckID, out var mapped) &&
            cranes.TryGetValue(mapped, out var mappedCrane) &&
            mappedCrane.craneClass == CraneAutoOperationManager.CraneClass.B)
        {
            Debug.LogWarning($"[Dispatcher] Ignore pickup from A{craneID}: truck {truckID} already mapped to B{mapped}.");
            return;
        }

        if (trucks.TryGetValue(truckID, out var truck))
        {
            Debug.Log($"[Dispatcher] Instructing Truck {truckID} to pickup at {pickupPos}");

            // ★ 清除所有临时状态
            idleTrucks.Remove(truckID);
            trucksGoingToStaging.Remove(truckID);  // 如果正在去中转站，取消
            idleTruckAtCrane.Remove(truckID);      // 不再停在 crane

            Vector3 pickupWorld = new Vector3(pickupPos.x, -39f, pickupPos.y);
            truckToCrane[truckID] = craneID;
            trucks[truckID].GoToPickup(pickupWorld, craneID);
        }
        else
            Debug.LogError($"[Dispatcher] Unknown truck {truckID} in OnReadyForPickup");
    }
    private readonly Dictionary<int, int> truckLastCrane = new();  // truckID -> craneID
    private void NotifyTruckLeavingFromPreviousLocation(int truckID)
    {
        if (truckLastCrane.TryGetValue(truckID, out int lastCraneID))
        {
            NotifyTruckLeavingCrane(truckID, lastCraneID);
            truckLastCrane.Remove(truckID);
        }
    }
    // ★ 关键修复：A类装箱完成 → 标记卡车状态，防止被A重新调用
    private void HandleCraneReadyForDropoff(int craneID, int truckID, Vector2 _ignored)
    {
        if (!trucks.TryGetValue(truckID, out var truck))
        {
            Debug.LogError($"[Dispatcher] OnReadyForDropoff: unknown truck {truckID}");
            return;
        }

        // ★ 关键：标记这辆卡车已装货完成，正在去B或等待B
        trucksLoadedAndEnRouteToB.Add(truckID);

        idleTrucks.Remove(truckID);
        NotifyTruckLeavingCrane(truckID, craneID);

        // 以当前A起重机位置为参考，挑最近的B类起重机停车点
        var from = cranes[craneID].transform.position;
        var (bId, worldPos) = ChooseNearestAvailableBCrane(from);

        if (bId < 0)
        {
            if (!waitingDropoffTrucks.Contains(truckID))
            {
                pendingDropoffs.Enqueue((craneID, truckID));
                waitingDropoffTrucks.Add(truckID);
            }
            Debug.LogWarning($"[Dispatcher] No B available -> queue dropoff: Truck {truckID} (from A{craneID}).");

            SendLoadedTruckToStaging(truckID);

            return;
        }

        idleBCranes.Remove(bId);

        // 记录"下一段"绑定：这辆车去找哪台B起重机
        truckToCrane[truckID] = bId;
        cranes[bId].BindAssignedTruck(truckID);               // 让 B 机知道它的车是谁
        cranes[bId].BeginYardJob(truckID, trucks[truckID].transform);

        // 真正下发"去卸货"的命令
        truck.GoToDropoff(worldPos);

        Debug.Log($"[Dispatcher] Truck {truckID} -> B-Crane {bId} @ {worldPos}");
    }
    private readonly Dictionary<int, int> truckLoadedAtACrane = new();

    // 记录哪些装货卡车正在中转站等待 B
    private readonly HashSet<int> loadedTrucksAtStaging = new();


    // ========================
    // 新增方法：派装货卡车去中转站等待
    // ========================

    private void SendLoadedTruckToStaging(int truckID)
    {
        if (!trucks.TryGetValue(truckID, out var truck))
            return;

        Vector3 truckPos = truck.transform.position;
        Vector3 stagingPos = GetNearestStagingPoint(truckPos);

        loadedTrucksAtStaging.Add(truckID);

        // 调用卡车的 GoToStaging 方法
        truck.GoToStagingWithLoad(stagingPos);  // 新方法：带货去中转站

        Debug.Log($"[Dispatcher] Loaded Truck {truckID} -> Staging (waiting for B)");
    }


    /// <summary>
    /// 选择最近的、未被占用的、空闲的 B-crane
    /// </summary>
    private (int bCraneId, Vector3 worldPos) ChooseNearestAvailableBCrane(Vector3 fromWorld)
    {
        int bestId = -1;
        float best = float.MaxValue;
        Vector3 bestPos = fromWorld;

        foreach (var id in idleBCranes)
        {
            // ★★★ 关键：跳过有 idle 卡车停留的 B-crane ★★★
            if (HasIdleTruckStayingAt(id))
            {
                continue;
            }

            if (!cranes.TryGetValue(id, out var c)) continue;
            if (c.craneClass != CraneAutoOperationManager.CraneClass.B) continue;

            Vector3 p =
                c.dropPoint ? c.dropPoint.position :
                (c.truckdropPoints != null && c.truckdropPoints.Length > 0
                    ? c.truckdropPoints[0].position
                    : c.transform.position);

            float d = (p - fromWorld).sqrMagnitude;
            if (d < best) { best = d; bestId = id; bestPos = p; }
        }
        return (bestId, bestPos);
    }


    /// <summary>
    /// Core dispatch loop: match tasks to idle cranes and trucks.
    /// </summary>
    private void TryServePendingDropoffs()
    {
        if (pendingDropoffs.Count == 0) return;
        if (idleBCranes.Count == 0) return;

        int guard = pendingDropoffs.Count; // 防止死循环
        while (guard-- > 0 && pendingDropoffs.Count > 0 && idleBCranes.Count > 0)
        {
            var (aId, tid) = pendingDropoffs.Dequeue();
            waitingDropoffTrucks.Remove(tid);

            if (!trucks.TryGetValue(tid, out var truck) || truck == null)
            {
                trucksLoadedAndEnRouteToB.Remove(tid);  // 清理无效卡车
                loadedTrucksAtStaging.Remove(tid);
                truckLoadedAtACrane.Remove(tid);
                continue;
            }
            if (!cranes.ContainsKey(aId)) continue;

            // 用卡车装货时的 A-crane 位置来选择最近的 B
            // 如果卡车现在在中转站，用记录的 A-crane 位置
            Vector3 fromPos;
            if (truckLoadedAtACrane.TryGetValue(tid, out int originalACrane) && cranes.ContainsKey(originalACrane))
            {
                fromPos = cranes[originalACrane].transform.position;
            }
            else
            {
                fromPos = cranes[aId].transform.position;
            }

            var (bId, worldPos) = ChooseNearestAvailableBCrane(fromPos);

            if (bId < 0)
            {
                // 刚好被别的车抢走了，放回队列
                pendingDropoffs.Enqueue((aId, tid));
                waitingDropoffTrucks.Add(tid);
                break;
            }

            idleBCranes.Remove(bId);
            loadedTrucksAtStaging.Remove(tid);
            truckLoadedAtACrane.Remove(tid);
            truckToCrane[tid] = bId;
            cranes[bId].BindAssignedTruck(tid);
            cranes[bId].BeginYardJob(tid, trucks[tid].transform);

            // ★ 直接让卡车去B
            truck.GoToDropoff(worldPos);

            Debug.Log($"[Dispatcher] (dequeue) Truck {tid} -> B{bId} @ {worldPos}");
        }
    }

    private void TryDispatch()
    {
        // 收集所有可用卡车：idle 的 + 正在去中转站的
        var availableTrucks = new HashSet<int>(idleTrucks);
        foreach (var tid in trucksGoingToStaging)
        {
            if (trucks.TryGetValue(tid, out var t) && !t.IsLoaded())
            {
                availableTrucks.Add(tid);
            }
        }

        while (jobQueue.Count > 0 && availableTrucks.Count > 0 && idleACranes.Count > 0)
        {
            var (jobID, aCraneID) = jobQueue.Dequeue();

            // 检查 A-crane 是否有卡车停留
            if (HasTruckStayingAtCrane(aCraneID))
            {
                // 优先让停在这里的卡车执行任务
                int stayingTruck = GetTruckStayingAtCrane(aCraneID);
                if (stayingTruck >= 0 && availableTrucks.Contains(stayingTruck))
                {
                    // 直接用这辆卡车
                    DispatchTruckToACrane(stayingTruck, aCraneID, jobID);
                    availableTrucks.Remove(stayingTruck);
                    continue;
                }
                else
                {
                    // 有卡车停留但不可用，重新入队
                    Debug.Log($"[Dispatcher] A-Crane {aCraneID} blocked by staying truck, requeue JOB {jobID}");
                    jobQueue.Enqueue((jobID, aCraneID));
                    break;
                }
            }

            if (!idleACranes.Remove(aCraneID))
            {
                jobQueue.Enqueue((jobID, aCraneID));
                break;
            }
            aCraneHasPendingJob.Remove(aCraneID);

            // 选择最佳卡车（包括正在去中转站的）
            int bestTruck = SelectBestAvailableTruck(aCraneID, availableTrucks);

            if (bestTruck < 0)
            {
                idleACranes.Add(aCraneID);
                jobQueue.Enqueue((jobID, aCraneID));
                Debug.LogWarning($"[Dispatcher] No eligible truck for A-crane {aCraneID}, requeue JOB {jobID}");
                break;
            }

            DispatchTruckToACrane(bestTruck, aCraneID, jobID);
            availableTrucks.Remove(bestTruck);
        }
    }

    private bool HasTruckStayingAtCrane(int craneID)
    {
        foreach (var kvp in idleTruckAtCrane)
        {
            if (kvp.Value == craneID) return true;
        }
        return false;
    }

    private int GetTruckStayingAtCrane(int craneID)
    {
        foreach (var kvp in idleTruckAtCrane)
        {
            if (kvp.Value == craneID) return kvp.Key;
        }
        return -1;
    }

    private int SelectBestAvailableTruck(int aCraneID, HashSet<int> availableTrucks)
    {
        Vector3 aPos = cranes[aCraneID].transform.position;

        // 构建可用卡车列表
        List<int> eligibleTrucks = new List<int>();
        foreach (var tid in availableTrucks)
        {
            if (!trucks.TryGetValue(tid, out var truck)) continue;
            if (truck.IsLoaded()) continue;
            if (truckToCrane.ContainsKey(tid)) continue;
            if (trucksLoadedAndEnRouteToB.Contains(tid)) continue;
            eligibleTrucks.Add(tid);
        }

        if (eligibleTrucks.Count == 0)
            return -1;

        // ★★★ 如果启用RL调度，从RLAgent获取规则 ★★★
        if (useRLDispatch && RLDispatchAgent.Instance != null && KPIManager.Instance != null)
        {
            float[] state = KPIManager.Instance.CurrentState;
            float reward = KPIManager.Instance.LastStepReward;
            bool done = KPIManager.Instance.IsEpisodeDone;

            currentRule = RLDispatchAgent.Instance.GetAction(state, reward, done);
            Debug.Log($"[Dispatcher] RL selected rule: {currentRule}");
        }

        // 使用选定的规则选择卡车
        return DispatchRules.SelectTruck(
            currentRule,
            eligibleTrucks,
            aCraneID,
            aPos,
            GetTruckPosition,
            GetTruckIdleWaitTime,
            null  // 队列长度（可选）
        );
    }
    private void DispatchTruckToACrane(int truckID, int aCraneID, int jobID)
    {
        idleTrucks.Remove(truckID);
        trucksGoingToStaging.Remove(truckID);
        idleTruckAtCrane.Remove(truckID);

        truckToCrane[truckID] = aCraneID;

        Debug.Log($"[Dispatcher] Dispatch JOB {jobID}: A{aCraneID} -> Truck {truckID}");
        cranes[aCraneID].AssignTask(jobID, truckID);

        if (KPIManager.Instance != null)
        {
            KPIManager.Instance.OnTaskAssigned(jobID, truckID, aCraneID);
        }
    }



}