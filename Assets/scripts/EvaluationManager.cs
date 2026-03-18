using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.IO;
using System;
using MyGame;
/// <summary>
/// EvaluationManager - 评估模式管理器 (最终修复版)
/// 
/// 关键修复：
/// 1. 不使用DontDestroyOnLoad，每次场景重载都重新创建
/// 2. 使用静态变量保存跨场景状态
/// 3. 使用LogWarning确保日志一定显示
/// </summary>
public class EvaluationManager : MonoBehaviour
{
    public static EvaluationManager Instance { get; private set; }

    #region === 评估设置（Inspector设置）===

    [Header("=== Evaluation Settings ===")]
    public bool evaluationMode = true;
    public int runsPerStrategy = 10;
    public EvaluationStrategy currentStrategy = EvaluationStrategy.ShortestDistance;
    public bool autoSwitchStrategy = false;

    public enum EvaluationStrategy
    {
        DDQN = -1,
        Random = 0,
        ShortestDistance = 1,
        ShortestQueue = 2,
        MostUrgent = 3,
        Dedicated = 4,
        ManualHeuristic = 5
    }

    #endregion

    #region === 静态状态（跨场景保持）===

    // ★★★ 关键：使用静态变量保存状态 ★★★
    private static int s_currentRun = 0;
    private static int s_totalRuns = 0;
    private static bool s_isRunning = false;
    private static string s_logFile = "";
    private static EvaluationStrategy s_strategy;
    private static List<EvaluationResult> s_results = new List<EvaluationResult>();
    private static bool s_started = false;  // 是否已经开始过评估

    #endregion

    #region === Inspector显示 ===

    [Header("=== Status (ReadOnly) ===")]
    [SerializeField] private int _currentRun;
    [SerializeField] private int _totalRuns;
    [SerializeField] private bool _isRunning;

    private string evalDir;

    #endregion

    #region === Unity Lifecycle ===

    void Awake()
    {
        // 简单单例，不用DontDestroyOnLoad
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        evalDir = Path.Combine(Application.persistentDataPath, "Evaluation");
        if (!Directory.Exists(evalDir))
            Directory.CreateDirectory(evalDir);

        // ★ 使用 LogWarning 确保一定显示 ★
        Debug.LogWarning($"[EVAL] Awake: s_started={s_started}, s_currentRun={s_currentRun}, s_totalRuns={s_totalRuns}");
    }

    void Start()
    {
        Debug.LogWarning($"[EVAL] Start: evaluationMode={evaluationMode}, s_started={s_started}");

        if (!evaluationMode)
        {
            Debug.LogWarning("[EVAL] evaluationMode=false, disabled");
            return;
        }

        if (!s_started)
        {
            // 首次启动
            Debug.LogWarning("[EVAL] First start, initializing evaluation...");
            InitializeEvaluation();
        }
        else
        {
            // 场景重载后继续
            Debug.LogWarning($"[EVAL] Scene reloaded, continuing run {s_currentRun + 1}/{s_totalRuns}");
        }

        UpdateDisplay();
        StartCoroutine(ConfigureAfterDelay());
    }

    void Update()
    {
        UpdateDisplay();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void UpdateDisplay()
    {
        _currentRun = s_currentRun;
        _totalRuns = s_totalRuns;
        _isRunning = s_isRunning;
    }

    #endregion

    #region === 核心逻辑 ===

    /// <summary>
    /// 初始化评估（只在首次调用）
    /// </summary>
    private void InitializeEvaluation()
    {
        s_started = true;
        s_isRunning = true;
        s_currentRun = 0;
        s_totalRuns = runsPerStrategy;
        s_strategy = currentStrategy;
        s_results.Clear();

        // 创建日志文件
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        s_logFile = Path.Combine(evalDir, $"eval_{currentStrategy}_{timestamp}.csv");

        WriteHeader();

        Debug.LogWarning($"[EVAL] ★★★ STARTED: {currentStrategy}, {s_totalRuns} runs ★★★");
        Debug.LogWarning($"[EVAL] Log: {s_logFile}");
    }

    /// <summary>
    /// Episode完成时调用 - 由KPIManager调用
    /// </summary>
    public void OnEpisodeComplete(EpisodeSummary summary)
    {
        Debug.LogWarning($"[EVAL] ★★★ OnEpisodeComplete called ★★★");
        Debug.LogWarning($"[EVAL] s_isRunning={s_isRunning}, evaluationMode={evaluationMode}");

        if (!evaluationMode || !s_isRunning)
        {
            Debug.LogWarning("[EVAL] Ignored: not in eval mode or not running");
            return;
        }

        s_currentRun++;

        var result = new EvaluationResult
        {
            runIndex = s_currentRun,
            strategy = s_strategy.ToString(),
            completedTasks = summary.completedTasks,
            makespan = summary.makespan,
            throughput = summary.throughput,
            avgCycleTime = summary.avgCycleTime,
            avgWaitTimeA = summary.avgWaitTimeA,
            avgWaitTimeB = summary.avgWaitTimeB,
            avgCraneUtilization = summary.avgCraneUtilization,
            totalReward = summary.totalReward
        };

        s_results.Add(result);
        WriteResult(result);

        Debug.LogWarning($"[EVAL] ★ Run {s_currentRun}/{s_totalRuns} done: Makespan={summary.makespan:F1}s ★");

        UpdateDisplay();

        // 检查是否完成
        if (s_currentRun >= s_totalRuns)
        {
            Debug.LogWarning("[EVAL] All runs complete!");
            OnAllRunsComplete();
        }
        // 场景重载由KPIManager负责
    }

    /// <summary>
    /// 所有运行完成
    /// </summary>
    private void OnAllRunsComplete()
    {
        s_isRunning = false;
        s_started = false;  // 允许下次重新开始

        // 计算统计
        if (s_results.Count > 0)
        {
            float sum = 0, min = float.MaxValue, max = float.MinValue;
            foreach (var r in s_results)
            {
                sum += r.makespan;
                if (r.makespan < min) min = r.makespan;
                if (r.makespan > max) max = r.makespan;
            }
            float avg = sum / s_results.Count;

            float variance = 0;
            foreach (var r in s_results)
                variance += (r.makespan - avg) * (r.makespan - avg);
            float std = Mathf.Sqrt(variance / s_results.Count);

            Debug.LogWarning("════════════════════════════════════════");
            Debug.LogWarning($"[EVAL] Strategy: {s_strategy}");
            Debug.LogWarning($"[EVAL] Runs: {s_results.Count}");
            Debug.LogWarning($"[EVAL] Makespan: {avg:F2} ± {std:F2} (min={min:F1}, max={max:F1})");
            Debug.LogWarning("════════════════════════════════════════");
        }

        if (autoSwitchStrategy && (int)s_strategy < 5)
        {
            currentStrategy = (EvaluationStrategy)((int)s_strategy + 1);
            Debug.LogWarning($"[EVAL] Auto-switching to {currentStrategy}");
            InitializeEvaluation();
        }
        else
        {
            Debug.LogWarning($"[EVAL] ★★★ COMPLETE! Results: {s_logFile} ★★★");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPaused = true;
#endif
        }
    }

    /// <summary>
    /// 配置调度器
    /// </summary>
    private IEnumerator ConfigureAfterDelay()
    {
        yield return null;
        yield return new WaitForSeconds(0.1f);

        var dispatcher = CentralDispatcher.Instance;
        var kpi = KPIManager.Instance;

        if (dispatcher == null || kpi == null)
        {
            Debug.LogError("[EVAL] CentralDispatcher or KPIManager not found!");
            yield break;
        }

        // 配置调度策略
        if (s_strategy == EvaluationStrategy.DDQN)
        {
            dispatcher.useRLDispatch = true;
            Debug.LogWarning("[EVAL] Using DDQN (useRLDispatch=true)");
        }
        else
        {
            dispatcher.useRLDispatch = false;
            dispatcher.currentRule = (DispatchRules.RuleType)(int)s_strategy;
            Debug.LogWarning($"[EVAL] Using rule: {dispatcher.currentRule}");
        }

        // ★★★ 关键：确保 KPIManager 配置正确 ★★★
        kpi.autoResetOnComplete = true;
        kpi.reloadSceneOnEpisodeEnd = true;

        Debug.LogWarning($"[EVAL] KPI configured: autoReset={kpi.autoResetOnComplete}, reloadScene={kpi.reloadSceneOnEpisodeEnd}");
        Debug.LogWarning($"[EVAL] Ready for run {s_currentRun + 1}/{s_totalRuns}");
    }

    /// <summary>
    /// 手动重置（Inspector右键菜单）
    /// </summary>
    [ContextMenu("Reset Evaluation")]
    public void ResetEvaluation()
    {
        s_currentRun = 0;
        s_totalRuns = 0;
        s_isRunning = false;
        s_started = false;
        s_results.Clear();
        Debug.LogWarning("[EVAL] State reset!");
        UpdateDisplay();
    }

    #endregion

    #region === CSV ===

    private void WriteHeader()
    {
        try
        {
            File.WriteAllText(s_logFile, "run,strategy,tasks,makespan,throughput,cycleTime,waitA,waitB,craneUtil,reward\n");
        }
        catch (Exception e)
        {
            Debug.LogError($"[EVAL] Write header failed: {e.Message}");
        }
    }

    private void WriteResult(EvaluationResult r)
    {
        try
        {
            string line = $"{r.runIndex},{r.strategy},{r.completedTasks},{r.makespan:F2},{r.throughput:F4}," +
                         $"{r.avgCycleTime:F2},{r.avgWaitTimeA:F2},{r.avgWaitTimeB:F2},{r.avgCraneUtilization:F4},{r.totalReward:F2}\n";
            File.AppendAllText(s_logFile, line);
        }
        catch (Exception e)
        {
            Debug.LogError($"[EVAL] Write result failed: {e.Message}");
        }
    }

    #endregion
}

[System.Serializable]
public class EvaluationResult
{
    public int runIndex;
    public string strategy;
    public int completedTasks;
    public float makespan;
    public float throughput;
    public float avgCycleTime;
    public float avgWaitTimeA;
    public float avgWaitTimeB;
    public float avgCraneUtilization;
    public float totalReward;
}