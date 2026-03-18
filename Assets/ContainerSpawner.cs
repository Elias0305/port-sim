using UnityEngine;
using System.Collections;
using System.Collections.Generic;

using MyGame;

/// <summary>
/// 定时或按需在多个 spawnPoint 刷新 Container Prefab，
/// 并自动给新容器编号与注册。
/// </summary>
public class ContainerSpawner : MonoBehaviour
{
    [Tooltip("待刷新的 Container Prefab，需挂上 ContainerIdentifier")]
    public GameObject containerPrefab;

    [Tooltip("可刷新的固定容器点（与 A 类起重机一一对应）")]
    public Transform[] spawnPoints;
    public int craneID;
    [Tooltip("秒级刷新间隔；若设为 0，可改为手动调用 SpawnOne()")]
    public float spawnInterval = 5f;


    [Tooltip("（可选）用场景中的这个箱子作为模板克隆，完全继承尺寸/组件")]
    public Transform templateContainer;   // 拖入场景里那只“正确尺寸”的箱子
    public bool useTemplateClone = true;  // 打开则优先用模板

    // === 新增：按起重机ID记录“最新生成的箱子” ===
    public static readonly Dictionary<int, Transform> LastSpawnedByCrane = new Dictionary<int, Transform>();

    /// 取某台 A 起重机最近一次生成的箱子（Transform，可能为 null）
    public static Transform GetLastSpawnedFor(int aCraneID)
        => LastSpawnedByCrane.TryGetValue(aCraneID, out var t) ? t : null;

    /// （可选）通知外部：某 A 起重机刚刷出一个箱子 (craneID, transform, containerID)
    public static event System.Action<int, Transform, int> OnSpawned;

    private static int sGlobalNextID = 1;
    private void Start()
    {
        if (spawnInterval > 0f)
            StartCoroutine(LoopSpawn());
    }

    private IEnumerator LoopSpawn()
    {
        while (true)
        {
            yield return new WaitForSeconds(spawnInterval);
            SpawnOne();
        }
    }

    /// <summary>
    /// 立即在一个 spawnPoint 上生成新的 Container
    /// </summary>
    public void SpawnOne()
    {
        // 0) 基本校验
        if (containerPrefab == null) { Debug.LogError("[Spawner] containerPrefab is NULL"); return; }
        if (spawnPoints == null || spawnPoints.Length == 0) { Debug.LogError("[Spawner] spawnPoints EMPTY"); return; }

        // 1) 选点位
        var pt = spawnPoints[(sGlobalNextID - 1) % spawnPoints.Length];
        Debug.Log($"[Spawner] Spawn at {pt.position} rot={pt.rotation.eulerAngles}");

        // 2) 实例化（强制激活 + 重置比例）
        var go = Instantiate(containerPrefab, pt.position, pt.rotation);
        if (!go.activeSelf) go.SetActive(true);            // 关键：模板若是 inactive，这里强制激活
        go.transform.localScale = Vector3.one;             // 防止出现 10/10/10
        go.transform.SetParent(null, true);
        // 3) 确保有编号组件
        var ci = go.GetComponent<ContainerIdentifier>();
        if (ci == null) ci = go.AddComponent<ContainerIdentifier>();
        ci.containerID = sGlobalNextID++;

        LastSpawnedByCrane[craneID] = go.transform;
        OnSpawned?.Invoke(craneID, go.transform, ci.containerID);

        // 4) 入队给中控
        CentralDispatcher.Instance.QueueTask(ci.containerID, craneID);
        Debug.Log($"[Spawner] Queued Container {ci.containerID} -> A-crane {craneID} (at {go.transform.position})");
    }
}
