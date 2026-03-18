using System.Collections.Generic;
using UnityEngine;
using MyGame;               // <-- 如果 CraneClass 在 MyPort 下


/// <summary>
/// Attach this to each truck prefab. Assigns and exposes a unique ID (editable in inspector).
/// On Awake it registers itself with the centralized truckManager.
/// </summary>
public class truckIdentifier : MonoBehaviour
{
    [Tooltip("Unique truck ID. Ensure no duplicates.")]
    public int truckID;

    private void Awake()
    {
        truckManager.Instance.Registertruck(this);
    }
}

/// <summary>
/// Singleton that keeps track of all live trucks in the scene.
/// Provides lookup by ID and nearest-truck queries.
/// </summary>
public class truckManager : MonoBehaviour
{
    private static truckManager _instance;
    public static truckManager Instance
    {
        get
        {
            if (_instance == null)
            {
                var go = new GameObject("truckManager");
                _instance = go.AddComponent<truckManager>();
            }
            return _instance;
        }
    }

    // maps ID → truckIdentifier
    private Dictionary<int, truckIdentifier> _trucks = new Dictionary<int, truckIdentifier>();

    /// <summary>
    /// Register a truck on Awake. Will overwrite duplicates with a warning.
    /// </summary>
    public void Registertruck(truckIdentifier ci)
    {
        if (_trucks.ContainsKey(ci.truckID))
        {
            Debug.LogWarning($"truck ID {ci.truckID} already registered. Overwriting.");
        }
        _trucks[ci.truckID] = ci;
    }

    /// <summary>
    /// Fetch a truck by its assigned ID.
    /// </summary>
    public Transform GettruckByID(int id)
    {
        if (_trucks.TryGetValue(id, out var ci))
            return ci.transform;
        Debug.LogError($"No truck found with ID {id}");
        return null;
    }

    /// <summary>
    /// Find the truck nearest to a world position.
    /// </summary>
    public Transform GetNearesttruck(Vector3 position)
    {
        float bestDist = float.MaxValue;
        truckIdentifier best = null;
        foreach (var ci in _trucks.Values)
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
//     targettruck = truckManager.Instance.GettruckByID(42);
// 2) Nearest:
//     targettruck = truckManager.Instance.GetNearesttruck(transform.position);
// This ensures each truck is uniquely addressable and the crane knows exactly which one to grab.

