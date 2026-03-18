#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif
using UnityEngine;
using System.Collections.Generic;
using System.IO;

[ExecuteInEditMode]  // Allows script to run in Edit Mode
public class OuluZoneLoader : MonoBehaviour
{
    [Header("JSON File Settings")]
    public string jsonFileName = "ouluzone"; // File must be in Assets/Resources/

    [Header("Materials")]
    public Material landMaterial;
    public Material waterMaterial;

    [Header("Land Settings")]
    public float landHeight = 5f;  // Height above water
    public float extrusionDepth = 2f;  // Extrude depth

    [Header("Scale & Position")]
    public float scaleFactor = 0.0001f;  // Adjust for proper size
    public Vector3 positionOffset = new Vector3(0, 10, 0);  // Raise object

    private GameObject landMeshObject;

    // Allow generation from the Inspector
    [ContextMenu("Generate Oulu Zone")]
    public void GenerateOuluZone()
    {
        LoadAndGenerateOuluZone();
    }

    private void LoadAndGenerateOuluZone()
    {
        TextAsset jsonText = Resources.Load<TextAsset>(jsonFileName);
        if (jsonText == null)
        {
            Debug.LogError("JSON file not found in Resources!");
            return;
        }

        OuluZoneData data = JsonUtility.FromJson<OuluZoneData>(jsonText.text);
        if (data == null || data.pts == null || data.pts.Length < 3)
        {
            Debug.LogError("Invalid JSON structure!");
            return;
        }

        Debug.Log($"Loaded OuluZone with {data.pts.Length} points.");

        // Convert GPS points to Unity world space
        Vector3[] unityPoints = new Vector3[data.pts.Length];
        for (int i = 0; i < data.pts.Length; i++)
        {
            unityPoints[i] = GPSToUnity(data.pts[i].lat, data.pts[i].lon, data.pts[i].elev);
        }

        // Ensure old mesh is deleted before creating a new one
        if (landMeshObject != null)
        {
            DestroyImmediate(landMeshObject);
        }

        // Create land mesh
        landMeshObject = GenerateExtrudedMesh(unityPoints, "OuluZone_Land");

#if UNITY_EDITOR
        EditorUtility.SetDirty(this);
        EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
    }

    private GameObject GenerateExtrudedMesh(Vector3[] boundaryPoints, string objName)
    {
        GameObject land = new GameObject(objName);
        land.transform.position = positionOffset;
        land.transform.localScale = Vector3.one * 1000;

        MeshFilter meshFilter = land.AddComponent<MeshFilter>();
        MeshRenderer meshRenderer = land.AddComponent<MeshRenderer>();

        Mesh mesh = new Mesh();
        List<Vector3> vertices = new List<Vector3>();
        List<int> triangles = new List<int>();

        // Top face (land)
        for (int i = 0; i < boundaryPoints.Length; i++)
        {
            vertices.Add(boundaryPoints[i] + Vector3.up * landHeight);
        }

        // Bottom face (extruded depth)
        for (int i = 0; i < boundaryPoints.Length; i++)
        {
            vertices.Add(boundaryPoints[i] + Vector3.up * (landHeight - extrusionDepth));
        }

        // Top face triangles
        for (int i = 1; i < boundaryPoints.Length - 1; i++)
        {
            triangles.Add(0);
            triangles.Add(i);
            triangles.Add(i + 1);
        }

        // Bottom face triangles (reversed)
        int bottomStartIndex = boundaryPoints.Length;
        for (int i = 1; i < boundaryPoints.Length - 1; i++)
        {
            triangles.Add(bottomStartIndex);
            triangles.Add(bottomStartIndex + i + 1);
            triangles.Add(bottomStartIndex + i);
        }

        // Side walls
        for (int i = 0; i < boundaryPoints.Length; i++)
        {
            int next = (i + 1) % boundaryPoints.Length;
            int topA = i;
            int topB = next;
            int bottomA = bottomStartIndex + i;
            int bottomB = bottomStartIndex + next;

            triangles.Add(topA);
            triangles.Add(bottomA);
            triangles.Add(bottomB);

            triangles.Add(topA);
            triangles.Add(bottomB);
            triangles.Add(topB);
        }

        mesh.vertices = vertices.ToArray();
        mesh.triangles = triangles.ToArray();
        mesh.RecalculateNormals();

        meshFilter.mesh = mesh;
        meshRenderer.material = landMaterial ?? new Material(Shader.Find("Standard")) { color = Color.green };

        Debug.Log($"{objName} mesh generated with {vertices.Count} vertices and {triangles.Count / 3} triangles.");

        return land;
    }

    private Vector3 GPSToUnity(long lat, long lon, long elev)
    {
        float x = (lon - 260000000) * scaleFactor;
        float z = (lat - 651700000) * scaleFactor;
        float y = elev * 0.01f;
        return new Vector3(x, y, z);
    }

    [System.Serializable]
    private class OuluZoneData
    {
        public string name;
        public string short_name;
        public GPSPoint start_finish;
        public GPSPoint[] pts;
    }

    [System.Serializable]
    private class GPSPoint
    {
        public long lat;
        public long lon;
        public long elev;
    }
}
