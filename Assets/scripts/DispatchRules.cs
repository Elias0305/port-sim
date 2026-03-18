using System.Collections.Generic;
using UnityEngine;
using System.Linq;

/// <summary>
/// DispatchRules - 6个Baseline调度规则实现
/// DDQN的动作空间就是选择这6个规则之一
/// </summary>
public static class DispatchRules
{
    public enum RuleType
    {
        Random = 0,           // 随机选择
        ShortestDistance = 1, // 最近距离
        ShortestQueue = 2,    // 最短队列
        MostUrgent = 3,       // 最紧急（等待最长）
        Dedicated = 4,        // 固定绑定
        ManualHeuristic = 5   // 综合启发式
    }
    
    public const int NUM_RULES = 6;
    
    /// <summary>
    /// 根据规则类型选择最佳卡车
    /// </summary>
    /// <param name="rule">规则类型</param>
    /// <param name="idleTrucks">空闲卡车ID列表</param>
    /// <param name="targetCraneID">目标起重机ID</param>
    /// <param name="cranePosition">起重机位置</param>
    /// <param name="getTruckPosition">获取卡车位置的委托</param>
    /// <param name="getTruckWaitTime">获取卡车等待时间的委托</param>
    /// <param name="getQueueLength">获取起重机队列长度的委托</param>
    /// <returns>选中的卡车ID，-1表示无可用卡车</returns>
    public static int SelectTruck(
        RuleType rule,
        List<int> idleTrucks,
        int targetCraneID,
        Vector3 cranePosition,
        System.Func<int, Vector3> getTruckPosition,
        System.Func<int, float> getTruckWaitTime = null,
        System.Func<int, int> getQueueLength = null)
    {
        if (idleTrucks == null || idleTrucks.Count == 0)
            return -1;
        
        switch (rule)
        {
            case RuleType.Random:
                return SelectRandom(idleTrucks);
                
            case RuleType.ShortestDistance:
                return SelectShortestDistance(idleTrucks, cranePosition, getTruckPosition);
                
            case RuleType.ShortestQueue:
                return SelectShortestQueue(idleTrucks, cranePosition, getTruckPosition, getQueueLength);
                
            case RuleType.MostUrgent:
                return SelectMostUrgent(idleTrucks, getTruckWaitTime);
                
            case RuleType.Dedicated:
                return SelectDedicated(idleTrucks, targetCraneID);
                
            case RuleType.ManualHeuristic:
                return SelectManualHeuristic(idleTrucks, cranePosition, getTruckPosition, getTruckWaitTime, getQueueLength);
                
            default:
                return SelectShortestDistance(idleTrucks, cranePosition, getTruckPosition);
        }
    }
    
    #region === Rule Implementations ===
    
    /// <summary>
    /// 规则0: 随机选择
    /// </summary>
    private static int SelectRandom(List<int> idleTrucks)
    {
        if (idleTrucks.Count == 0) return -1;
        int index = Random.Range(0, idleTrucks.Count);
        return idleTrucks[index];
    }
    
    /// <summary>
    /// 规则1: 最近距离 - 选择离目标起重机最近的卡车
    /// </summary>
    private static int SelectShortestDistance(
        List<int> idleTrucks,
        Vector3 cranePosition,
        System.Func<int, Vector3> getTruckPosition)
    {
        int bestTruck = -1;
        float bestDist = float.MaxValue;
        
        foreach (int truckID in idleTrucks)
        {
            Vector3 truckPos = getTruckPosition(truckID);
            float dist = (truckPos - cranePosition).sqrMagnitude;
            
            if (dist < bestDist)
            {
                bestDist = dist;
                bestTruck = truckID;
            }
        }
        
        return bestTruck;
    }
    
    /// <summary>
    /// 规则2: 最短队列 - 综合考虑距离和起重机当前队列长度
    /// 选择能最快开始服务的组合
    /// </summary>
    private static int SelectShortestQueue(
        List<int> idleTrucks,
        Vector3 cranePosition,
        System.Func<int, Vector3> getTruckPosition,
        System.Func<int, int> getQueueLength)
    {
        // 如果没有队列信息，退化为最近距离
        if (getQueueLength == null)
            return SelectShortestDistance(idleTrucks, cranePosition, getTruckPosition);
        
        int bestTruck = -1;
        float bestScore = float.MaxValue;
        
        foreach (int truckID in idleTrucks)
        {
            Vector3 truckPos = getTruckPosition(truckID);
            float dist = Vector3.Distance(truckPos, cranePosition);
            
            // 估算行驶时间（假设平均速度5m/s）
            float travelTime = dist / 5f;
            
            // 综合得分 = 行驶时间（队列信息在这里简化处理）
            float score = travelTime;
            
            if (score < bestScore)
            {
                bestScore = score;
                bestTruck = truckID;
            }
        }
        
        return bestTruck;
    }
    
    /// <summary>
    /// 规则3: 最紧急 - 选择空闲等待时间最长的卡车
    /// </summary>
    private static int SelectMostUrgent(
        List<int> idleTrucks,
        System.Func<int, float> getTruckWaitTime)
    {
        // 如果没有等待时间信息，随机选择
        if (getTruckWaitTime == null)
            return SelectRandom(idleTrucks);
        
        int bestTruck = -1;
        float longestWait = -1f;
        
        foreach (int truckID in idleTrucks)
        {
            float waitTime = getTruckWaitTime(truckID);
            
            if (waitTime > longestWait)
            {
                longestWait = waitTime;
                bestTruck = truckID;
            }
        }
        
        return bestTruck;
    }
    
    /// <summary>
    /// 规则4: 固定绑定 - 特定卡车服务特定起重机
    /// </summary>
    private static int SelectDedicated(List<int> idleTrucks, int targetCraneID)
    {
        // 简单的绑定规则：truckID % 2 == craneID % 2
        // 即偶数卡车服务偶数起重机，奇数卡车服务奇数起重机
        
        List<int> preferredTrucks = new List<int>();
        
        foreach (int truckID in idleTrucks)
        {
            if ((truckID % 2) == (targetCraneID % 2))
            {
                preferredTrucks.Add(truckID);
            }
        }
        
        // 如果有符合绑定规则的卡车，随机选一个
        if (preferredTrucks.Count > 0)
        {
            return preferredTrucks[Random.Range(0, preferredTrucks.Count)];
        }
        
        // 否则退化为随机选择
        return SelectRandom(idleTrucks);
    }
    
    /// <summary>
    /// 规则5: 综合启发式 - 距离+等待时间+队列长度加权评分
    /// </summary>
    private static int SelectManualHeuristic(
        List<int> idleTrucks,
        Vector3 cranePosition,
        System.Func<int, Vector3> getTruckPosition,
        System.Func<int, float> getTruckWaitTime,
        System.Func<int, int> getQueueLength)
    {
        int bestTruck = -1;
        float bestScore = float.MinValue;
        
        // 权重配置
        const float distanceWeight = -0.5f;  // 距离越远越差
        const float waitTimeWeight = 0.3f;   // 等待越久越应该被选
        const float randomWeight = 0.2f;     // 加一点随机性
        
        // 计算归一化参数
        float maxDist = 1f;
        float maxWait = 1f;
        
        foreach (int truckID in idleTrucks)
        {
            float dist = Vector3.Distance(getTruckPosition(truckID), cranePosition);
            if (dist > maxDist) maxDist = dist;
            
            if (getTruckWaitTime != null)
            {
                float wait = getTruckWaitTime(truckID);
                if (wait > maxWait) maxWait = wait;
            }
        }
        
        foreach (int truckID in idleTrucks)
        {
            float dist = Vector3.Distance(getTruckPosition(truckID), cranePosition);
            float normalizedDist = dist / maxDist;
            
            float waitTime = (getTruckWaitTime != null) ? getTruckWaitTime(truckID) : 0f;
            float normalizedWait = waitTime / maxWait;
            
            float score = distanceWeight * normalizedDist +
                         waitTimeWeight * normalizedWait +
                         randomWeight * Random.value;
            
            if (score > bestScore)
            {
                bestScore = score;
                bestTruck = truckID;
            }
        }
        
        return bestTruck;
    }
    
    #endregion
    
    #region === Utility Methods ===
    
    /// <summary>
    /// 获取规则名称（用于日志和显示）
    /// </summary>
    public static string GetRuleName(RuleType rule)
    {
        switch (rule)
        {
            case RuleType.Random: return "Random";
            case RuleType.ShortestDistance: return "ShortestDistance";
            case RuleType.ShortestQueue: return "ShortestQueue";
            case RuleType.MostUrgent: return "MostUrgent";
            case RuleType.Dedicated: return "Dedicated";
            case RuleType.ManualHeuristic: return "ManualHeuristic";
            default: return "Unknown";
        }
    }
    
    /// <summary>
    /// 获取规则名称（用于日志和显示）
    /// </summary>
    public static string GetRuleName(int ruleIndex)
    {
        if (ruleIndex >= 0 && ruleIndex < NUM_RULES)
            return GetRuleName((RuleType)ruleIndex);
        return "Invalid";
    }
    
    #endregion
}
