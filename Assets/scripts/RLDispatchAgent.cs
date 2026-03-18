using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

/// <summary>
/// RLDispatchAgent - DDQN训练的Unity侧Agent
/// 通过TCP Socket与Python训练脚本通信
/// </summary>
public class RLDispatchAgent : MonoBehaviour
{
    public static RLDispatchAgent Instance { get; private set; }
    
    #region === Settings ===
    
    [Header("=== Connection Settings ===")]
    public string pythonHost = "127.0.0.1";
    public int pythonPort = 5555;
    public bool autoConnect = true;
    public float reconnectInterval = 5f;
    
    [Header("=== Training Mode ===")]
    public bool trainingEnabled = true;
    public bool useHeuristicFallback = true;  // 连接失败时使用启发式
    
    [Header("=== Debug ===")]
    public bool logCommunication = false;
    
    #endregion
    
    #region === State ===
    
    private TcpClient client;
    private NetworkStream stream;
    private Thread receiveThread;
    private bool isConnected = false;
    private readonly object lockObj = new object();
    
    // 待发送的状态
    private float[] pendingState;
    private float pendingReward;
    private bool pendingDone;
    private bool stateReady = false;
    
    // 接收到的动作
    private int receivedAction = -1;
    private bool actionReady = false;
    
    // 当前使用的规则
    [SerializeField] private DispatchRules.RuleType currentRule = DispatchRules.RuleType.ShortestDistance;
    public DispatchRules.RuleType CurrentRule => currentRule;
    
    // 统计
    [Header("=== Statistics ===")]
    [SerializeField] private int totalDecisions = 0;
    [SerializeField] private int[] ruleUsageCount = new int[DispatchRules.NUM_RULES];
    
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
    }
    
    void Start()
    {
        if (autoConnect && trainingEnabled)
        {
            StartCoroutine(ConnectRoutine());
        }
    }
    
    void OnDestroy()
    {
        Disconnect();
    }
    
    void OnApplicationQuit()
    {
        Disconnect();
    }
    
    #endregion
    
    #region === Public API ===
    
    /// <summary>
    /// 请求下一个调度动作（阻塞直到收到响应或超时）
    /// </summary>
    /// <param name="state">当前状态向量</param>
    /// <param name="reward">上一步的奖励</param>
    /// <param name="done">Episode是否结束</param>
    /// <param name="timeoutMs">超时毫秒数</param>
    /// <returns>选择的规则类型</returns>
    public DispatchRules.RuleType GetAction(float[] state, float reward, bool done, int timeoutMs = 1000)
    {
        if (!trainingEnabled || !isConnected)
        {
            // 未连接时使用启发式
            if (useHeuristicFallback)
            {
                return GetHeuristicAction(state);
            }
            return DispatchRules.RuleType.ShortestDistance;
        }
        
        // 发送状态，等待动作
        lock (lockObj)
        {
            pendingState = state;
            pendingReward = reward;
            pendingDone = done;
            stateReady = true;
            actionReady = false;
        }
        
        // 发送数据
        SendStateToServer();
        
        // 等待响应
        int waited = 0;
        while (!actionReady && waited < timeoutMs)
        {
            Thread.Sleep(10);
            waited += 10;
        }
        
        DispatchRules.RuleType action;
        lock (lockObj)
        {
            if (actionReady && receivedAction >= 0 && receivedAction < DispatchRules.NUM_RULES)
            {
                action = (DispatchRules.RuleType)receivedAction;
            }
            else
            {
                // 超时，使用启发式
                action = useHeuristicFallback ? GetHeuristicAction(state) : DispatchRules.RuleType.ShortestDistance;
                if (logCommunication)
                    Debug.LogWarning($"[RLAgent] Timeout waiting for action, using {action}");
            }
        }
        
        // 更新统计
        currentRule = action;
        totalDecisions++;
        ruleUsageCount[(int)action]++;
        
        if (logCommunication)
            Debug.Log($"[RLAgent] Decision #{totalDecisions}: {DispatchRules.GetRuleName(action)}");
        
        return action;
    }
    
    /// <summary>
    /// 异步获取动作（非阻塞）
    /// </summary>
    public void RequestActionAsync(float[] state, float reward, bool done, Action<DispatchRules.RuleType> callback)
    {
        StartCoroutine(RequestActionCoroutine(state, reward, done, callback));
    }
    
    private IEnumerator RequestActionCoroutine(float[] state, float reward, bool done, Action<DispatchRules.RuleType> callback)
    {
        if (!trainingEnabled || !isConnected)
        {
            callback?.Invoke(useHeuristicFallback ? GetHeuristicAction(state) : DispatchRules.RuleType.ShortestDistance);
            yield break;
        }
        
        lock (lockObj)
        {
            pendingState = state;
            pendingReward = reward;
            pendingDone = done;
            stateReady = true;
            actionReady = false;
        }
        
        SendStateToServer();
        
        float timeout = 1f;
        float elapsed = 0f;
        
        while (!actionReady && elapsed < timeout)
        {
            yield return null;
            elapsed += Time.deltaTime;
        }
        
        DispatchRules.RuleType action;
        lock (lockObj)
        {
            if (actionReady && receivedAction >= 0 && receivedAction < DispatchRules.NUM_RULES)
            {
                action = (DispatchRules.RuleType)receivedAction;
            }
            else
            {
                action = useHeuristicFallback ? GetHeuristicAction(state) : DispatchRules.RuleType.ShortestDistance;
            }
        }
        
        currentRule = action;
        totalDecisions++;
        ruleUsageCount[(int)action]++;
        
        callback?.Invoke(action);
    }
    
    /// <summary>
    /// 通知Episode结束
    /// </summary>
    public void NotifyEpisodeEnd(float finalReward)
    {
        if (isConnected)
        {
            // 发送终止信号
            lock (lockObj)
            {
                pendingState = KPIManager.Instance?.CurrentState ?? new float[25];
                pendingReward = finalReward;
                pendingDone = true;
                stateReady = true;
            }
            SendStateToServer();
        }
        
        // 重置统计（可选）
        // totalDecisions = 0;
        // Array.Clear(ruleUsageCount, 0, ruleUsageCount.Length);
    }
    
    /// <summary>
    /// 获取规则使用统计
    /// </summary>
    public Dictionary<string, int> GetRuleUsageStats()
    {
        var stats = new Dictionary<string, int>();
        for (int i = 0; i < DispatchRules.NUM_RULES; i++)
        {
            stats[DispatchRules.GetRuleName(i)] = ruleUsageCount[i];
        }
        return stats;
    }
    
    #endregion
    
    #region === Network Communication ===
    
    private IEnumerator ConnectRoutine()
    {
        while (true)
        {
            if (!isConnected)
            {
                Connect();
            }
            yield return new WaitForSeconds(reconnectInterval);
        }
    }
    
    private void Connect()
    {
        try
        {
            client = new TcpClient();
            client.Connect(pythonHost, pythonPort);
            stream = client.GetStream();
            isConnected = true;
            
            // 启动接收线程
            receiveThread = new Thread(ReceiveLoop);
            receiveThread.IsBackground = true;
            receiveThread.Start();
            
            Debug.Log($"[RLAgent] Connected to Python server at {pythonHost}:{pythonPort}");
        }
        catch (Exception e)
        {
            isConnected = false;
            if (logCommunication)
                Debug.LogWarning($"[RLAgent] Connection failed: {e.Message}");
        }
    }
    
    private void Disconnect()
    {
        isConnected = false;
        
        try
        {
            receiveThread?.Abort();
            stream?.Close();
            client?.Close();
        }
        catch { }
        
        Debug.Log("[RLAgent] Disconnected from Python server");
    }
    
    private void SendStateToServer()
    {
        if (!isConnected || stream == null) return;
        
        try
        {
            float[] state;
            float reward;
            bool done;
            
            lock (lockObj)
            {
                if (!stateReady) return;
                state = pendingState;
                reward = pendingReward;
                done = pendingDone;
                stateReady = false;
            }
            
            // 构建JSON消息
            // 格式: {"state": [...], "reward": 0.0, "done": false}
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"state\":[");
            for (int i = 0; i < state.Length; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(state[i].ToString("F4"));
            }
            sb.Append("],\"reward\":");
            sb.Append(reward.ToString("F4"));
            sb.Append(",\"done\":");
            sb.Append(done ? "true" : "false");
            sb.Append("}\n");
            
            byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
            stream.Write(data, 0, data.Length);
            
            if (logCommunication)
                Debug.Log($"[RLAgent] Sent: reward={reward:F2}, done={done}");
        }
        catch (Exception e)
        {
            Debug.LogError($"[RLAgent] Send error: {e.Message}");
            isConnected = false;
        }
    }
    
    private void ReceiveLoop()
    {
        byte[] buffer = new byte[1024];
        StringBuilder messageBuilder = new StringBuilder();
        
        while (isConnected)
        {
            try
            {
                int bytesRead = stream.Read(buffer, 0, buffer.Length);
                if (bytesRead == 0)
                {
                    isConnected = false;
                    break;
                }
                
                string received = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                messageBuilder.Append(received);
                
                // 检查是否有完整的消息（以换行符结尾）
                string fullMessage = messageBuilder.ToString();
                int newlineIndex;
                while ((newlineIndex = fullMessage.IndexOf('\n')) >= 0)
                {
                    string message = fullMessage.Substring(0, newlineIndex);
                    fullMessage = fullMessage.Substring(newlineIndex + 1);
                    messageBuilder.Clear();
                    messageBuilder.Append(fullMessage);
                    
                    // 解析动作
                    // 格式: {"action": 0}
                    ProcessMessage(message);
                }
            }
            catch (Exception e)
            {
                if (isConnected)
                {
                    Debug.LogError($"[RLAgent] Receive error: {e.Message}");
                    isConnected = false;
                }
                break;
            }
        }
    }
    
    private void ProcessMessage(string message)
    {
        try
        {
            // 简单JSON解析（避免依赖外部库）
            // 期望格式: {"action": 0}
            int actionIndex = message.IndexOf("\"action\"");
            if (actionIndex >= 0)
            {
                int colonIndex = message.IndexOf(':', actionIndex);
                int endIndex = message.IndexOf('}', colonIndex);
                if (colonIndex >= 0 && endIndex >= 0)
                {
                    string actionStr = message.Substring(colonIndex + 1, endIndex - colonIndex - 1).Trim();
                    if (int.TryParse(actionStr, out int action))
                    {
                        lock (lockObj)
                        {
                            receivedAction = action;
                            actionReady = true;
                        }
                        
                        if (logCommunication)
                            Debug.Log($"[RLAgent] Received action: {action} ({DispatchRules.GetRuleName(action)})");
                    }
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[RLAgent] Parse error: {e.Message}, message: {message}");
        }
    }
    
    #endregion
    
    #region === Heuristic Fallback ===
    
    /// <summary>
    /// 基于状态的启发式规则选择（当无法连接Python时使用）
    /// </summary>
    private DispatchRules.RuleType GetHeuristicAction(float[] state)
    {
        if (state == null || state.Length < 5)
            return DispatchRules.RuleType.ShortestDistance;
        
        // 简单启发式：
        // - 如果很多卡车空闲（state[0] > 0.5）且等待时间长（state[9] > 0.5），用MostUrgent
        // - 如果起重机空闲多（state[1]+state[2] 小），用ShortestDistance快速响应
        // - 否则用ManualHeuristic
        
        float idleTruckRatio = state[0];
        float avgWaitA = state.Length > 9 ? state[9] : 0f;
        float avgWaitB = state.Length > 10 ? state[10] : 0f;
        
        if (idleTruckRatio > 0.6f && (avgWaitA > 0.5f || avgWaitB > 0.5f))
        {
            return DispatchRules.RuleType.MostUrgent;
        }
        else if (idleTruckRatio < 0.3f)
        {
            return DispatchRules.RuleType.ShortestDistance;
        }
        else
        {
            return DispatchRules.RuleType.ManualHeuristic;
        }
    }
    
    #endregion
}
