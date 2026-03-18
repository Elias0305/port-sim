using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using System;
using MyGame;
using UnityEngine.SceneManagement;

/// <summary>
/// KPIManager - 统一收集和输出调度层面的KPI指标
/// 用于DDQN训练的奖励计算和论文实验数据收集
/// </summary>
public class KPIManager : MonoBehaviour
{
    public static KPIManager Instance { get; private set; }

    #region === KPI 统计变量 ===

    [Header("=== Episode Settings ===")]
    public int targetTaskCount = 20;          // 目标完成任务数（达到后结束episode）
    public float maxEpisodeTime = 600f;       // 最大episode时长（秒）
    public bool autoResetOnComplete = false;  // 完成后是否自动重置
    public bool reloadSceneOnEpisodeEnd = true;  // Episode结束后重载场景
    public float reloadDelay = 0.5f;
    [Header("=== Current Episode Stats (ReadOnly) ===")]
    [SerializeField] private int completedTasks = 0;
    [SerializeField] private float episodeStartTime = 0f;
    [SerializeField] private float episodeElapsedTime = 0f;

    // === 核心调度KPI ===

    // 1. Makespan相关
    private float firstTaskStartTime = -1f;
    private float lastTaskCompleteTime = 0f;

    // 2. 任务周转时间
    private List<float> taskCycleTimes = new List<float>();
    private Dictionary<int, float> taskAssignTimes = new Dictionary<int, float>(); // jobID -> assignTime

    // 3. 卡车等待时间
    private Dictionary<int, float> truckWaitStartA = new Dictionary<int, float>();
    private Dictionary<int, float> truckWaitStartB = new Dictionary<int, float>();
    private List<float> truckWaitTimesA = new List<float>();
    private List<float> truckWaitTimesB = new List<float>();

    // 4. 起重机利用率
    private Dictionary<int, float> craneBusyStartTime = new Dictionary<int, float>();
    private Dictionary<int, float> craneTotalBusyTime = new Dictionary<int, float>();
    private Dictionary<int, bool> craneIsBusy = new Dictionary<int, bool>();

    // 5. 空驶统计
    private Dictionary<int, float> truckEmptyDistance = new Dictionary<int, float>();
    private Dictionary<int, float> truckLoadedDistance = new Dictionary<int, float>();
    private Dictionary<int, Vector3> truckLastPosition = new Dictionary<int, Vector3>();
    private Dictionary<int, bool> truckIsLoaded = new Dictionary<int, bool>();

    // 6. 冲突事件
    private int totalConflictEvents = 0;
    private int totalReplanEvents = 0;

    // 7. 实时奖励计算（用于RL）
    private float lastRewardTime = 0f;
    private float accumulatedReward = 0f;
    private bool episodeEnding = false;  // 添加这个字段

    #endregion

    #region === RL Training Interface ===

    [Header("=== RL Training Settings ===")]
    public bool rlTrainingMode = false;
    public float rewardUpdateInterval = 0.5f;

    // 奖励权重（可在Inspector调整）
    [Header("=== Reward Weights ===")]
    public float weightTaskComplete = 10f;
    public float weightCraneIdle = -0.1f;
    public float weightTruckWait = -0.05f;
    public float weightConflict = -1f;
    public float weightTimeStep = -0.01f;

    // 当前状态向量（供外部读取）
    private float[] currentState;
    public float[] CurrentState => currentState;

    // 上一步的即时奖励
    private float lastStepReward = 0f;
    public float LastStepReward => lastStepReward;

    // Episode是否结束
    public bool IsEpisodeDone
    {
        get
        {
            // Episode还没开始（没有任务被分配）
            if (completedTasks == 0 && firstTaskStartTime < 0)
                return false;

            return completedTasks >= targetTaskCount ||
                   episodeElapsedTime >= maxEpisodeTime;
        }
    }

    #endregion

    #region === Unity Lifecycle ===

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        currentState = new float[GetStateSize()];
        ResetEpisode();
    }

    void Update()
    {
        


        if (episodeStartTime > 0)
        {
            episodeElapsedTime = Time.timeSinceLevelLoad - episodeStartTime;

            // 更新空驶/载货距离
            UpdateDistanceTracking();

            // RL模式下定期计算奖励
            if (rlTrainingMode && Time.timeSinceLevelLoad - lastRewardTime >= rewardUpdateInterval)
            {
                lastStepReward = CalculateStepReward();
                accumulatedReward += lastStepReward;
                lastRewardTime = Time.timeSinceLevelLoad;

                // 更新状态向量
                UpdateStateVector();
            }
        }
        else
        {
            // 备用
            episodeElapsedTime = Time.timeSinceLevelLoad;
        }

        // ★★★ 检查episode是否结束 ★★★
        bool done = IsEpisodeDone;

        // 每5秒输出一次状态（调试用，确认Update在运行）
        if (Time.frameCount % 300 == 0)
        {
            Debug.Log($"[KPI] Status: tasks={completedTasks}/{targetTaskCount}, done={done}, autoReset={autoResetOnComplete}, ending={episodeEnding}");
        }

        if (done && autoResetOnComplete && !episodeEnding)
        {
            Debug.LogWarning($"[KPI] ★★★ IsEpisodeDone=true, calling EndEpisodeAndLog ★★★");
            EndEpisodeAndLog();
        }
    }
    void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }
    void Start()
    {
        // 场景重载后检测残留状态并重置
        if (episodeStartTime > 0 || firstTaskStartTime > 0 || completedTasks > 0)
        {
            Debug.LogWarning("[KPI] Stale state detected, forcing reset!");
            ResetEpisode();
        }
    }
    #endregion

    #region === Public API: 事件记录 ===

    /// <summary>
    /// 任务被分配给卡车时调用
    /// </summary>
    public void OnTaskAssigned(int jobID, int truckID, int craneID)
    {
        // ★ 分开设置，确保 episodeStartTime 一定被设置 ★
        if (episodeStartTime < 0)
        {
            episodeStartTime = Time.timeSinceLevelLoad;
        }

        if (firstTaskStartTime < 0)
        {
            firstTaskStartTime = Time.timeSinceLevelLoad;
        }

        taskAssignTimes[jobID] = Time.timeSinceLevelLoad;
        truckWaitStartA[truckID] = Time.timeSinceLevelLoad;

    }
    /// <summary>
    /// 卡车到达A起重机（取货点）开始等待
    /// </summary>
    public void OnTruckArrivedAtA(int truckID, int craneID)
    {
        //truckWaitStartA[truckID] = Time.timeSinceLevelLoad;
        Debug.Log($"[KPI] Truck {truckID} arrived at A-Crane {craneID}, waiting...");
    }

    /// <summary>
    /// A起重机开始装载（卡车等待结束）
    /// </summary>
    public void OnLoadingStarted(int truckID, int craneID)
    {
        if (truckWaitStartA.TryGetValue(truckID, out float startTime))
        {
            float waitTime = Time.timeSinceLevelLoad - startTime;
            truckWaitTimesA.Add(waitTime);
            truckWaitStartA.Remove(truckID);
            Debug.Log($"[KPI] Truck {truckID} waited {waitTime:F2}s at A-Crane {craneID}");
        }

        // 起重机开始忙碌
        SetCraneBusy(craneID, true);
    }

    /// <summary>
    /// 装载完成，卡车出发去B
    /// </summary>
    public void OnLoadingComplete(int truckID, int craneID, int jobID)
    {
        // 起重机恢复空闲
        SetCraneBusy(craneID, false);

        // 标记卡车载货状态
        truckIsLoaded[truckID] = true;

        Debug.Log($"[KPI] Loading complete: Truck {truckID} from A-Crane {craneID}");
        truckWaitStartB[truckID] = Time.timeSinceLevelLoad;

    }

    /// <summary>
    /// 卡车到达B起重机（卸货点）开始等待
    /// </summary>
    public void OnTruckArrivedAtB(int truckID, int craneID)
    {
        truckWaitStartB[truckID] = Time.timeSinceLevelLoad;
        Debug.Log($"[KPI] Truck {truckID} arrived at B-Crane {craneID}, waiting...");
    }

    /// <summary>
    /// B起重机开始卸载
    /// </summary>
    public void OnUnloadingStarted(int truckID, int craneID)
    {
        if (truckWaitStartB.TryGetValue(truckID, out float startTime))
        {
            float waitTime = Time.timeSinceLevelLoad - startTime;
            truckWaitTimesB.Add(waitTime);
            truckWaitStartB.Remove(truckID);
            Debug.Log($"[KPI] Truck {truckID} waited {waitTime:F2}s at B-Crane {craneID}");
        }

        SetCraneBusy(craneID, true);
    }

    /// <summary>
    /// 卸载完成，一个完整任务周期结束
    /// </summary>
    public void OnUnloadingComplete(int truckID, int craneID, int jobID)
    {
        SetCraneBusy(craneID, false);

        // 标记卡车空载
        truckIsLoaded[truckID] = false;

        // 记录任务周转时间
        if (taskAssignTimes.TryGetValue(jobID, out float assignTime))
        {
            float cycleTime = Time.timeSinceLevelLoad - assignTime;
            taskCycleTimes.Add(cycleTime);
            taskAssignTimes.Remove(jobID);
        }

        completedTasks++;
        lastTaskCompleteTime = Time.timeSinceLevelLoad;

        Debug.Log($"[KPI] Task complete! Total: {completedTasks}/{targetTaskCount}");

        // 给予完成奖励
        if (rlTrainingMode)
        {
            lastStepReward += weightTaskComplete;
        }
    }

    /// <summary>
    /// 记录冲突事件
    /// </summary>
    public void OnConflictEvent(int truck1, int truck2)
    {
        totalConflictEvents++;
        Debug.Log($"[KPI] Conflict between Truck {truck1} and Truck {truck2}. Total: {totalConflictEvents}");
    }

    /// <summary>
    /// 记录重规划事件
    /// </summary>
    public void OnReplanEvent(int truckID)
    {
        totalReplanEvents++;
    }

    /// <summary>
    /// 注册起重机
    /// </summary>
    public void RegisterCrane(int craneID)
    {
        if (!craneTotalBusyTime.ContainsKey(craneID))
        {
            craneTotalBusyTime[craneID] = 0f;
            craneIsBusy[craneID] = false;
        }
    }

    /// <summary>
    /// 注册卡车
    /// </summary>
    public void RegisterTruck(int truckID, Vector3 position)
    {
        if (!truckEmptyDistance.ContainsKey(truckID))
        {
            truckEmptyDistance[truckID] = 0f;
            truckLoadedDistance[truckID] = 0f;
            truckLastPosition[truckID] = position;
            truckIsLoaded[truckID] = false;
        }
    }

    #endregion

    #region === State Vector for RL ===

    /// <summary>
    /// 获取状态向量的维度
    /// </summary>
    public int GetStateSize()
    {
        // 状态向量设计（约25维）：
        // [0-4]   全局: #idleTrucks, #busyACranes, #busyBCranes, queueLenA, queueLenB
        // [5-8]   距离: min/mean dist to A, min/mean dist to B
        // [9-12]  等待: avgWaitA, avgWaitB, maxWaitA, maxWaitB
        // [13-16] 利用率: utilA1, utilA2, utilB1, utilB2 (假设各2台)
        // [17-20] 任务: pendingTasks, completedTasks, avgCycleTime, lastCycleTime
        // [21-24] 冲突: recentConflicts, timeSinceLastConflict, truckDensity, episodeProgress
        return 25;
    }

    /// <summary>
    /// 更新状态向量（供DDQN读取）
    /// </summary>
    private void UpdateStateVector()
    {
        if (CentralDispatcher.Instance == null) return;

        var dispatcher = CentralDispatcher.Instance;

        // 这里需要从CentralDispatcher获取数据
        // 由于原代码的字段是private，我们需要添加公开接口
        // 暂时用占位符，您需要在CentralDispatcher中添加对应的getter

        int idx = 0;

        // [0-4] 全局资源状态
        currentState[idx++] = GetIdleTruckCount();
        currentState[idx++] = GetBusyACraneCount();
        currentState[idx++] = GetBusyBCraneCount();
        currentState[idx++] = GetQueueLengthA();
        currentState[idx++] = GetQueueLengthB();

        // [5-8] 距离统计
        var (minDistA, meanDistA) = GetDistanceStatsToA();
        var (minDistB, meanDistB) = GetDistanceStatsToB();
        currentState[idx++] = Normalize(minDistA, 0, 200);
        currentState[idx++] = Normalize(meanDistA, 0, 200);
        currentState[idx++] = Normalize(minDistB, 0, 200);
        currentState[idx++] = Normalize(meanDistB, 0, 200);

        // [9-12] 等待时间统计
        currentState[idx++] = Normalize(GetAverageWaitTimeA(), 0, 60);
        currentState[idx++] = Normalize(GetAverageWaitTimeB(), 0, 60);
        currentState[idx++] = Normalize(GetCurrentMaxWaitA(), 0, 60);
        currentState[idx++] = Normalize(GetCurrentMaxWaitB(), 0, 60);

        // [13-16] 起重机利用率
        var utils = GetCraneUtilizations();
        for (int i = 0; i < 4 && i < utils.Length; i++)
        {
            currentState[idx++] = utils[i];
        }
        while (idx < 17) currentState[idx++] = 0f; // 填充

        // [17-20] 任务统计
        currentState[idx++] = Normalize(taskAssignTimes.Count, 0, 20); // pending
        currentState[idx++] = Normalize(completedTasks, 0, targetTaskCount);
        currentState[idx++] = Normalize(GetAverageCycleTime(), 0, 120);
        currentState[idx++] = Normalize(GetLastCycleTime(), 0, 120);

        // [21-24] 冲突和进度
        currentState[idx++] = Normalize(totalConflictEvents, 0, 50);
        currentState[idx++] = Normalize(Time.timeSinceLevelLoad - lastRewardTime, 0, 30);
        currentState[idx++] = GetTruckDensity();
        currentState[idx++] = Normalize(episodeElapsedTime, 0, maxEpisodeTime);
    }

    private float Normalize(float value, float min, float max)
    {
        return Mathf.Clamp01((value - min) / (max - min + 0.001f));
    }

    #endregion

    #region === Reward Calculation ===

    /// <summary>
    /// 计算单步奖励
    /// </summary>
    private float CalculateStepReward()
    {
        float reward = 0f;

        // 1. 时间惩罚（鼓励快速完成）
        reward += weightTimeStep;

        // 2. 起重机空闲惩罚
        int idleCranes = GetIdleACraneCount() + GetIdleBCraneCount();
        reward += weightCraneIdle * idleCranes;

        // 3. 卡车等待惩罚
        int waitingTrucks = truckWaitStartA.Count + truckWaitStartB.Count;
        reward += weightTruckWait * waitingTrucks;

        // 4. 冲突惩罚已在OnConflictEvent中添加

        return reward;
    }

    #endregion

    #region === KPI Output ===

    /// <summary>
    /// 重置Episode
    /// </summary>
    public void ResetEpisode()
    {
        episodeEnding = false;  // 重置标志

        completedTasks = 0;
        episodeStartTime = -1f;
        episodeElapsedTime = 0f;
        firstTaskStartTime = -1f;
        lastTaskCompleteTime = -1f;

        taskCycleTimes.Clear();
        taskAssignTimes.Clear();
        truckWaitStartA.Clear();
        truckWaitStartB.Clear();
        truckWaitTimesA.Clear();
        truckWaitTimesB.Clear();

        foreach (var key in craneTotalBusyTime.Keys)
        {
            craneTotalBusyTime[key] = 0f;
            craneIsBusy[key] = false;
        }

        foreach (var key in truckEmptyDistance.Keys)
        {
            truckEmptyDistance[key] = 0f;
            truckLoadedDistance[key] = 0f;
        }

        totalConflictEvents = 0;
        totalReplanEvents = 0;
        accumulatedReward = 0f;
        lastStepReward = 0f;
        lastRewardTime = Time.timeSinceLevelLoad;

        Debug.Log("[KPI] Episode reset");
    }

    /// <summary>
    /// 结束Episode并输出所有KPI到CSV
    /// </summary>
    private void EndEpisodeAndLog()
    {
        // ★ 使用 LogWarning 确保日志一定显示 ★
        Debug.LogWarning($"[KPI] ★★★ EndEpisodeAndLog called! episodeEnding={episodeEnding} ★★★");

        if (episodeEnding)
        {
            Debug.LogWarning("[KPI] Already ending, skipping");
            return;
        }
        episodeEnding = true;

        // 1. 获取并保存数据
        var summary = GetEpisodeSummary();
        WriteKPIToCsv(summary);

        Debug.LogWarning($"[KPI] Episode ended: Completed={summary.completedTasks}, " +
                  $"Makespan={summary.makespan:F1}s, Throughput={summary.throughput:F2}/min");

        // 2. 通知 RLAgent Episode 结束
        if (RLDispatchAgent.Instance != null)
        {
            Debug.LogWarning("[KPI] Notifying RLAgent...");
            RLDispatchAgent.Instance.NotifyEpisodeEnd(accumulatedReward);
        }

        // ★★★ 3. 通知 EvaluationManager ★★★
        if (EvaluationManager.Instance != null)
        {
            Debug.LogWarning("[KPI] Notifying EvaluationManager...");
            EvaluationManager.Instance.OnEpisodeComplete(summary);
        }
        else
        {
            Debug.LogWarning("[KPI] EvaluationManager.Instance is NULL!");
        }

        // 4. 重载场景或简单重置
        Debug.LogWarning($"[KPI] reloadSceneOnEpisodeEnd={reloadSceneOnEpisodeEnd}");

        if (reloadSceneOnEpisodeEnd)
        {
            Debug.LogWarning($"[KPI] Starting scene reload in {reloadDelay}s...");
            StartCoroutine(ReloadSceneAfterDelay(reloadDelay));
        }
        else
        {
            Debug.LogWarning("[KPI] Calling ResetEpisode...");
            ResetEpisode();
        }
    }
    // ★★★ 新增这个方法 ★★★
    private IEnumerator ReloadSceneAfterDelay(float delay)
    {
        Debug.Log($"[KPI] Reloading scene in {delay}s...");
        yield return new WaitForSeconds(delay);

        // ★★★ 强制垃圾回收 ★★★
        System.GC.Collect();
        Resources.UnloadUnusedAssets();

        string currentScene = SceneManager.GetActiveScene().name;
        SceneManager.LoadScene(currentScene);
    }

    /// <summary>
    /// 获取当前Episode的完整KPI汇总
    /// </summary>
    public EpisodeSummary GetEpisodeSummary()
    {
        Debug.Log($"[KPI DEBUG] firstTaskStartTime={firstTaskStartTime}, lastTaskCompleteTime={lastTaskCompleteTime}, episodeElapsedTime={episodeElapsedTime}");

        var summary = new EpisodeSummary();

        // 基本信息
        summary.timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        summary.completedTasks = completedTasks;
        summary.totalTime = episodeElapsedTime;

        // 1. Makespan
        if (firstTaskStartTime > 0 && lastTaskCompleteTime > 0)
        {
            summary.makespan = lastTaskCompleteTime - firstTaskStartTime;
        }
        else if (taskCycleTimes.Count > 0)
        {
            summary.makespan = Sum(taskCycleTimes);  // Fallback
        }

        // 2. Throughput (tasks per minute)
        summary.throughput = (summary.makespan > 0) ?
            (completedTasks / summary.makespan * 60f) : 0f;

        // 3. 平均任务周转时间
        summary.avgCycleTime = (taskCycleTimes.Count > 0) ?
            Average(taskCycleTimes) : 0f;

        // 4. 卡车等待时间
        summary.avgWaitTimeA = (truckWaitTimesA.Count > 0) ?
            Average(truckWaitTimesA) : 0f;
        summary.avgWaitTimeB = (truckWaitTimesB.Count > 0) ?
            Average(truckWaitTimesB) : 0f;
        summary.totalWaitTimeA = Sum(truckWaitTimesA);
        summary.totalWaitTimeB = Sum(truckWaitTimesB);

        // 5. 起重机利用率
        summary.craneUtilizations = new Dictionary<int, float>();
        foreach (var kvp in craneTotalBusyTime)
        {
            float util = (episodeElapsedTime > 0) ?
                (kvp.Value / episodeElapsedTime) : 0f;
            summary.craneUtilizations[kvp.Key] = util;
        }
        summary.avgCraneUtilization = (summary.craneUtilizations.Count > 0) ?
            AverageDict(summary.craneUtilizations) : 0f;

        // 6. 空驶率
        float totalEmpty = 0f, totalLoaded = 0f;
        foreach (var kvp in truckEmptyDistance)
            totalEmpty += kvp.Value;
        foreach (var kvp in truckLoadedDistance)
            totalLoaded += kvp.Value;
        summary.emptyRatio = (totalEmpty + totalLoaded > 0) ?
            (totalEmpty / (totalEmpty + totalLoaded)) : 0f;
        summary.totalEmptyDistance = totalEmpty;
        summary.totalLoadedDistance = totalLoaded;

        // 7. 冲突统计
        summary.conflictEvents = totalConflictEvents;
        summary.replanEvents = totalReplanEvents;

        // 8. RL相关
        summary.totalReward = accumulatedReward;

        return summary;
    }

    /// <summary>
    /// 写入CSV文件
    /// </summary>
    private void WriteKPIToCsv(EpisodeSummary summary)
    {
        string dir = Path.Combine(Application.persistentDataPath, "KPILogs");
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        string filePath = Path.Combine(dir, "episode_summary.csv");
        bool exists = File.Exists(filePath);

        using (var sw = new StreamWriter(filePath, true))
        {
            if (!exists)
            {
                // 写入表头
                sw.WriteLine("timestamp,completedTasks,totalTime,makespan,throughput," +
                            "avgCycleTime,avgWaitTimeA,avgWaitTimeB,totalWaitTimeA,totalWaitTimeB," +
                            "avgCraneUtilization,emptyRatio,totalEmptyDist,totalLoadedDist," +
                            "conflictEvents,replanEvents,totalReward");
            }

            string line = string.Format(
                "{0},{1},{2:F2},{3:F2},{4:F3},{5:F2},{6:F2},{7:F2},{8:F2},{9:F2}," +
                "{10:F3},{11:F3},{12:F1},{13:F1},{14},{15},{16:F2}",
                summary.timestamp,
                summary.completedTasks,
                summary.totalTime,
                summary.makespan,
                summary.throughput,
                summary.avgCycleTime,
                summary.avgWaitTimeA,
                summary.avgWaitTimeB,
                summary.totalWaitTimeA,
                summary.totalWaitTimeB,
                summary.avgCraneUtilization,
                summary.emptyRatio,
                summary.totalEmptyDistance,
                summary.totalLoadedDistance,
                summary.conflictEvents,
                summary.replanEvents,
                summary.totalReward
            );
            sw.WriteLine(line);
        }

        Debug.Log($"[KPI] Wrote episode summary to {filePath}");
    }

    #endregion

    #region === Helper Methods ===

    private void SetCraneBusy(int craneID, bool busy)
    {
        if (!craneIsBusy.ContainsKey(craneID))
        {
            RegisterCrane(craneID);
        }

        if (busy && !craneIsBusy[craneID])
        {
            // 开始忙碌
            craneBusyStartTime[craneID] = Time.timeSinceLevelLoad;
            craneIsBusy[craneID] = true;
        }
        else if (!busy && craneIsBusy[craneID])
        {
            // 结束忙碌
            if (craneBusyStartTime.TryGetValue(craneID, out float startTime))
            {
                craneTotalBusyTime[craneID] += Time.timeSinceLevelLoad - startTime;
            }
            craneIsBusy[craneID] = false;
        }
    }

    private void UpdateDistanceTracking()
    {
        // 需要从CentralDispatcher获取所有truck的位置
        // 这里提供框架，具体实现需要配合CentralDispatcher

        if (CentralDispatcher.Instance == null) return;

        // 遍历所有注册的卡车更新距离
        foreach (var truckID in new List<int>(truckLastPosition.Keys))
        {
            // 需要CentralDispatcher提供GetTruckPosition接口
            // Vector3 currentPos = CentralDispatcher.Instance.GetTruckPosition(truckID);
            // 
            // if (truckLastPosition.TryGetValue(truckID, out Vector3 lastPos))
            // {
            //     float dist = Vector3.Distance(currentPos, lastPos);
            //     if (truckIsLoaded.TryGetValue(truckID, out bool loaded) && loaded)
            //         truckLoadedDistance[truckID] += dist;
            //     else
            //         truckEmptyDistance[truckID] += dist;
            // }
            // truckLastPosition[truckID] = currentPos;
        }
    }

    // === 以下方法需要从CentralDispatcher获取数据 ===
    // === 您需要在CentralDispatcher中添加对应的public getter ===

    private int GetIdleTruckCount()
    {
        // return CentralDispatcher.Instance?.GetIdleTruckCount() ?? 0;
        return 0; // 占位符
    }

    private int GetBusyACraneCount()
    {
        int count = 0;
        foreach (var kvp in craneIsBusy)
        {
            // 需要判断是否是A类起重机
            if (kvp.Value) count++;
        }
        return count / 2; // 假设一半是A类
    }

    private int GetBusyBCraneCount()
    {
        return GetBusyACraneCount(); // 简化，实际需要区分
    }

    private int GetIdleACraneCount()
    {
        // return CentralDispatcher.Instance?.GetIdleACraneCount() ?? 0;
        return 0;
    }

    private int GetIdleBCraneCount()
    {
        // return CentralDispatcher.Instance?.GetIdleBCraneCount() ?? 0;
        return 0;
    }

    private int GetQueueLengthA()
    {
        // return CentralDispatcher.Instance?.GetJobQueueLength() ?? 0;
        return 0;
    }

    private int GetQueueLengthB()
    {
        // return CentralDispatcher.Instance?.GetPendingDropoffCount() ?? 0;
        return 0;
    }

    private (float min, float mean) GetDistanceStatsToA()
    {
        // 计算所有idle truck到最近A起重机的距离
        return (50f, 80f); // 占位符
    }

    private (float min, float mean) GetDistanceStatsToB()
    {
        return (50f, 80f); // 占位符
    }

    private float GetAverageWaitTimeA()
    {
        return (truckWaitTimesA.Count > 0) ? Average(truckWaitTimesA) : 0f;
    }

    private float GetAverageWaitTimeB()
    {
        return (truckWaitTimesB.Count > 0) ? Average(truckWaitTimesB) : 0f;
    }

    private float GetCurrentMaxWaitA()
    {
        float maxWait = 0f;
        foreach (var kvp in truckWaitStartA)
        {
            float wait = Time.timeSinceLevelLoad - kvp.Value;
            if (wait > maxWait) maxWait = wait;
        }
        return maxWait;
    }

    private float GetCurrentMaxWaitB()
    {
        float maxWait = 0f;
        foreach (var kvp in truckWaitStartB)
        {
            float wait = Time.timeSinceLevelLoad - kvp.Value;
            if (wait > maxWait) maxWait = wait;
        }
        return maxWait;
    }

    private float[] GetCraneUtilizations()
    {
        List<float> utils = new List<float>();
        foreach (var kvp in craneTotalBusyTime)
        {
            float util = (episodeElapsedTime > 0) ?
                (kvp.Value / episodeElapsedTime) : 0f;
            utils.Add(Mathf.Clamp01(util));
        }
        return utils.ToArray();
    }

    private float GetAverageCycleTime()
    {
        return (taskCycleTimes.Count > 0) ? Average(taskCycleTimes) : 0f;
    }

    private float GetLastCycleTime()
    {
        return (taskCycleTimes.Count > 0) ?
            taskCycleTimes[taskCycleTimes.Count - 1] : 0f;
    }

    private float GetTruckDensity()
    {
        // 简化：返回0-1的密度估计
        return 0.5f; // 占位符
    }

    private float Average(List<float> list)
    {
        if (list.Count == 0) return 0f;
        float sum = 0f;
        foreach (var v in list) sum += v;
        return sum / list.Count;
    }

    private float Sum(List<float> list)
    {
        float sum = 0f;
        foreach (var v in list) sum += v;
        return sum;
    }

    private float AverageDict(Dictionary<int, float> dict)
    {
        if (dict.Count == 0) return 0f;
        float sum = 0f;
        foreach (var v in dict.Values) sum += v;
        return sum / dict.Count;
    }

    #endregion
}

/// <summary>
/// Episode汇总数据结构
/// </summary>
[System.Serializable]
public class EpisodeSummary
{
    public string timestamp;
    public int completedTasks;
    public float totalTime;
    public float makespan;
    public float throughput;
    public float avgCycleTime;
    public float avgWaitTimeA;
    public float avgWaitTimeB;
    public float totalWaitTimeA;
    public float totalWaitTimeB;
    public Dictionary<int, float> craneUtilizations;
    public float avgCraneUtilization;
    public float emptyRatio;
    public float totalEmptyDistance;
    public float totalLoadedDistance;
    public int conflictEvents;
    public int replanEvents;
    public float totalReward;
}
