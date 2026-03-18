using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AGXUnity;
using AGXUnity.Collide;
using MyGame;               // <-- 如果 CraneClass 在 MyPort 下


/// <summary>
/// Attach this to each container prefab. Assigns and exposes a unique ID (editable in inspector).
/// On Awake it registers itself with the centralized ContainerManager.
/// </summary>
public class ContainerIdentifier : MonoBehaviour
{
    [Tooltip("Unique container ID. Ensure no duplicates.")]
    public int containerID;

    [Header("=== A-Class Crane Constraints ===")]
    public List<Constraint> aCraneConstraints = new List<Constraint>();
    [Tooltip("对应的 A类起重机 ID")]
    public int craneID;

    [Header("=== B-Class Crane Constraints ===")]
    [Tooltip("针对每台 B 类起重机各自的约束组")]
    public List<BConstraintGroup> bCraneConstraints = new List<BConstraintGroup>();

    [System.Serializable]
    public class BConstraintGroup
    {

        [Tooltip("该起重机抓放时要用到的约束 Transform 列表")]
        public List<Constraint> constraints = new List<Constraint>();
    }

    [Header("=== Reference Points ===")]
    [Tooltip("抓取/放置时对齐用的左右标记点")]
    public Transform leftRef;
    public Transform rightRef;

    private void Awake()
    {
        ContainerManager.Instance.RegisterContainer(this);
        CentralDispatcher.Instance.QueueTask(containerID, craneID);

        Debug.Log($"[ContainerIdentifier] Awake: containerID={containerID}, position={transform.position}");

    }
}
/// <summary>
/// Singleton that keeps track of all live containers in the scene.
/// Provides lookup by ID and nearest-container queries.
/// </summary>
public class ContainerManager : MonoBehaviour
{
    private static ContainerManager _instance;
    public static ContainerManager Instance
    {
        get
        {
            if (_instance == null)
            {
                var go = new GameObject("ContainerManager");
                _instance = go.AddComponent<ContainerManager>();
            }
            return _instance;
        }
    }

    // maps ID → ContainerIdentifier
    private Dictionary<int, ContainerIdentifier> _containers = new Dictionary<int, ContainerIdentifier>();

    /// <summary>
    /// Register a container on Awake. Will overwrite duplicates with a warning.
    /// </summary>
    public void RegisterContainer(ContainerIdentifier ci)
    {
        if (_containers.ContainsKey(ci.containerID))
        {
            Debug.LogWarning($"Container ID {ci.containerID} already registered. Overwriting.");
        }
        _containers[ci.containerID] = ci;
    }

    /// <summary>
    /// Fetch a container by its assigned ID.
    /// </summary>
    public Transform GetContainerByID(int id)
    {
        if (_containers.TryGetValue(id, out var ci))
            return ci.transform;
        Debug.LogError($"No container found with ID {id}");
        return null;
    }

    /// <summary>
    /// Find the container nearest to a world position.
    /// </summary>
    public Transform GetNearestContainer(Vector3 position)
    {
        float bestDist = float.MaxValue;
        ContainerIdentifier best = null;
        foreach (var ci in _containers.Values)
        {
            float d = Vector3.SqrMagnitude(ci.transform.position - position);
            if (d < bestDist)
            {
                bestDist = d;
                best = ci;
            }
        }
        return best?.transform;
    }
}

// === Usage in CraneAutoOperationManager ===
// Replace your GameObject.FindGameObjectsWithTag(...) logic with either:
// 1) Specific ID:
//     targetContainer = ContainerManager.Instance.GetContainerByID(42);
// 2) Nearest:
//     targetContainer = ContainerManager.Instance.GetNearestContainer(transform.position);
// This ensures each container is uniquely addressable and the crane knows exactly which one to grab.

