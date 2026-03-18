using UnityEngine;
using System.Collections.Generic;
using MyGame; // or whatever namespace you used
using System;
using System.Text;


public class TruckCommunicationManager : MonoBehaviour
{
    public static TruckCommunicationManager Instance;

    // 存储所有注册的卡车
    public List<AutoDriveWithReverseAndSlowDown> trucks = new List<AutoDriveWithReverseAndSlowDown>();

    // 全局学习样本列表（仅在群体学习启用时使用）
    private List<AutoDriveWithReverseAndSlowDown.LearningData> globalLearningSamples
        = new List<AutoDriveWithReverseAndSlowDown.LearningData>();

    // 全局避障参数，用于群体学习后更新给各车辆
    [Header("=== Global Learning Params ===")]
    public float globalAvoidWeight = 0.7f;
    public float globalExtraTurnFactor = 15f;
    // =========================
    // === Communication KPIs ===
    // =========================
    [Header("=== Communication / Scalability KPIs ===")]
    [Tooltip("Debounce window (s) to avoid counting the same pair-conflict every frame.")]
    public float conflictDebounceSec = 0.5f;

    [Tooltip("Optional: run a lightweight central 'pair-scan' to measure coordination runtime (does not change behavior).")]
    public bool enableCoordRuntimeProbe = true;

    [Tooltip("Coordination probe period (s). 0.1 = 10 Hz")]
    public float coordinationPeriod = 0.1f;

    [Tooltip("Rolling window size for coordination runtime stats")]
    public int runtimeWindowSize = 200;

    // --- KPI counters (episode-level) ---
    public long kpiInterTruckConflictEvents = 0;   // 去抖后的“车-车冲突事件”次数（pair-based）
    public long kpiUniqueConflictPairs = 0;        // 有过冲突的不同车辆对数量
    public long kpiDeadlockBreakEvents = 0;        // deadlock break 触发次数

    public int kpiTasksTotal = 0;                  // 任务总数（这里按“每辆车一个任务/一次任务”计）
    public int kpiTasksCompleted = 0;              // 完成任务数

    public float kpiTaskCompletionRate
        => (kpiTasksTotal > 0) ? (float)kpiTasksCompleted / kpiTasksTotal : 0f;

    // Central probe runtime (ms)
    public float kpiCoordMeanMs = 0f;
    public float kpiCoordP95Ms = 0f;

    // 作为复杂度 proxy：probe 扫描了多少对（累积）
    public long kpiPairChecks = 0;

    // --- internal states ---
    private float _simStartTime = 0f;
    private float _nextCoordTime = 0f;

    private readonly Queue<float> _runtimeMsWindow = new Queue<float>();

    private readonly Dictionary<ulong, float> _pairLastConflictTime = new Dictionary<ulong, float>();
    private readonly HashSet<ulong> _conflictPairsEver = new HashSet<ulong>();

    private readonly Dictionary<ulong, float> _pairLastDeadlockBreakTime = new Dictionary<ulong, float>();

    private readonly HashSet<int> _taskRegistered = new HashSet<int>();
    private readonly HashSet<int> _taskCompleted = new HashSet<int>();

    void Awake()
    {
        Debug.unityLogger.logEnabled = false;

        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

        if (Instance == null)
        {
            Instance = this;
            _simStartTime = Time.time;

        }
        else
        {
            Destroy(gameObject);
        }
    }

    /// <summary>
    /// 注册卡车到管理器
    /// </summary>
    /// <param name="truck"></param>
    public void RegisterTruck(AutoDriveWithReverseAndSlowDown truck)
    {
        if (truck == null) return;

        if (!trucks.Contains(truck))
            trucks.Add(truck);

        // KPI: treat "one mission per truck (per episode)" as one task
        int id = truck.GetInstanceID();
        if (_taskRegistered.Add(id))
            kpiTasksTotal++;
    }

    /// <summary>
    /// 向全局管理器添加一条学习样本（用于群体学习）
    /// </summary>
    public void AddLearningSample(AutoDriveWithReverseAndSlowDown.LearningData sample)
    {
        globalLearningSamples.Add(sample);
    }

    /// <summary>
    /// 返回当前全局样本数
    /// </summary>
    public int GetLearningSampleCount()
    {
        return globalLearningSamples.Count;
    }

    /// <summary>
    /// 统一训练全局模型，并更新 globalAvoidWeight / globalExtraTurnFactor
    /// </summary>
    public void TrainGlobalModel()
    {
        if (globalLearningSamples.Count == 0)
            return;

        // 简单示例：取所有 sample.target 的平均值
        float sum0 = 0f, sum1 = 0f;
        foreach (var sample in globalLearningSamples)
        {
            // sample.target[0] => deltaAvoid
            // sample.target[1] => deltaExtra
            sum0 += sample.target[0];
            sum1 += sample.target[1];
        }
        float avg0 = sum0 / globalLearningSamples.Count;
        float avg1 = sum1 / globalLearningSamples.Count;

        // 叠加到全局参数
        globalAvoidWeight += avg0;
        globalExtraTurnFactor += avg1;

        // 简单做一个范围限制
        globalAvoidWeight = Mathf.Clamp(globalAvoidWeight, 0.2f, 1f);
        globalExtraTurnFactor = Mathf.Clamp(globalExtraTurnFactor, 5f, 20f);

        Debug.Log($"[TruckCommunicationManager] Trained Global Model => " +
                  $"globalAvoidWeight={globalAvoidWeight:F2}, globalExtraTurnFactor={globalExtraTurnFactor:F2}");

        // 清空全局样本
        globalLearningSamples.Clear();
    }


    public List<List<Vector2>> BuildReservedPaths(AutoDriveWithReverseAndSlowDown requester)
    {
        var result = new List<List<Vector2>>();

        foreach (var t in trucks)
        {
            if (t == null || t == requester)
                continue;

            var path = t.CurrentPlannedPath;   // TODO: use your actual property name
            if (path != null && path.Count > 0)
            {
                Debug.Log($"[ReservedPaths] {requester.carName} sees {t.carName} path with {path.Count} points.");

                // Make a shallow copy to be safe
                result.Add(new List<Vector2>(path));
            }
        }

        return result;
    }
    // ---------- KPI reporting APIs (called by trucks) ----------

    public void ReportInterTruckConflict(AutoDriveWithReverseAndSlowDown a, AutoDriveWithReverseAndSlowDown b)
    {
        if (a == null || b == null) return;

        ulong key = MakePairKey(a.GetInstanceID(), b.GetInstanceID());
        float now = Time.time;

        if (_pairLastConflictTime.TryGetValue(key, out float last) && (now - last) < conflictDebounceSec)
            return;

        _pairLastConflictTime[key] = now;
        kpiInterTruckConflictEvents++;

        if (_conflictPairsEver.Add(key))
            kpiUniqueConflictPairs++;
    }

    public void ReportDeadlockBreak(AutoDriveWithReverseAndSlowDown a, AutoDriveWithReverseAndSlowDown b)
    {
        if (a == null || b == null) return;

        ulong key = MakePairKey(a.GetInstanceID(), b.GetInstanceID());
        float now = Time.time;

        // debounce a bit to avoid repeated firing
        if (_pairLastDeadlockBreakTime.TryGetValue(key, out float last) && (now - last) < 1.0f)
            return;

        _pairLastDeadlockBreakTime[key] = now;
        kpiDeadlockBreakEvents++;
    }

    public void ReportTaskCompleted(AutoDriveWithReverseAndSlowDown truck)
    {
        if (truck == null) return;

        int id = truck.GetInstanceID();
        if (_taskCompleted.Add(id))
            kpiTasksCompleted++;
    }

    // ---------- Optional: central runtime probe (does NOT change behavior) ----------
    void Update()
    {
        if (!enableCoordRuntimeProbe) return;
        if (Time.time < _nextCoordTime) return;

        _nextCoordTime = Time.time + coordinationPeriod;

        float t0 = Time.realtimeSinceStartup;

        long pairChecks = 0;
        for (int i = 0; i < trucks.Count; i++)
        {
            var ti = trucks[i];
            if (ti == null) continue;

            Vector3 pi3 = ti.runkoBody.transform.position;
            Vector2 pi = new Vector2(pi3.x, pi3.z);

            for (int j = i + 1; j < trucks.Count; j++)
            {
                var tj = trucks[j];
                if (tj == null) continue;

                pairChecks++;

                // lightweight check only (no behavior change)
                Vector3 pj3 = tj.runkoBody.transform.position;
                Vector2 pj = new Vector2(pj3.x, pj3.z);
                float d = Vector2.Distance(pi, pj);
                // (Optionally you can keep d for debug, but do not trigger anything here.)
            }
        }

        float t1 = Time.realtimeSinceStartup;
        float ms = (t1 - t0) * 1000f;

        kpiPairChecks += pairChecks;
        PushRuntime(ms);
        UpdateRuntimeStats();
    }

    private void PushRuntime(float ms)
    {
        _runtimeMsWindow.Enqueue(ms);
        while (_runtimeMsWindow.Count > runtimeWindowSize)
            _runtimeMsWindow.Dequeue();
    }

    private void UpdateRuntimeStats()
    {
        if (_runtimeMsWindow.Count == 0) return;

        float[] arr = _runtimeMsWindow.ToArray();
        Array.Sort(arr);

        float sum = 0f;
        for (int i = 0; i < arr.Length; i++) sum += arr[i];

        kpiCoordMeanMs = sum / arr.Length;
        int p95Idx = Mathf.Clamp(Mathf.FloorToInt(0.95f * (arr.Length - 1)), 0, arr.Length - 1);
        kpiCoordP95Ms = arr[p95Idx];
    }

    // ---------- Output helpers ----------
    public string BuildKPIReportString()
    {
        float simSec = Mathf.Max(0.001f, Time.time - _simStartTime);
        float simMin = simSec / 60f;

        float conflictPerMin = (simMin > 0f) ? (float)(kpiInterTruckConflictEvents / simMin) : 0f;

        var sb = new StringBuilder();
        sb.AppendLine("=== TruckCommunicationManager KPIs ===");
        sb.AppendLine($"Sim time: {simSec:F1}s");
        sb.AppendLine($"Inter-truck conflict events (pair-based, debounced): {kpiInterTruckConflictEvents}  (~{conflictPerMin:F2}/min)");
        sb.AppendLine($"Unique conflict pairs: {kpiUniqueConflictPairs}");
        sb.AppendLine($"Deadlock-break events: {kpiDeadlockBreakEvents}");
        sb.AppendLine($"Task completion: {kpiTasksCompleted}/{kpiTasksTotal}  (rate={kpiTaskCompletionRate:F2})");
        sb.AppendLine($"Coordination runtime probe (ms): mean={kpiCoordMeanMs:F3}, p95={kpiCoordP95Ms:F3}, pairChecksTotal={kpiPairChecks}");
        return sb.ToString();
    }

    [ContextMenu("Print KPIs")]
    public void PrintKPIs()
    {
        Debug.Log(BuildKPIReportString());
    }

    void OnApplicationQuit()
    {
        Debug.Log(BuildKPIReportString());
    }

    private static ulong MakePairKey(int idA, int idB)
    {
        uint a = (uint)Mathf.Abs(idA);
        uint b = (uint)Mathf.Abs(idB);
        uint lo = Math.Min(a, b);
        uint hi = Math.Max(a, b);
        return ((ulong)hi << 32) | (ulong)lo;
    }

}


