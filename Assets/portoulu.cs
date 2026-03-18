#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif
using UnityEngine;
using System.Collections.Generic;
using LibTessDotNet;  // Make sure LibTessDotNet is imported

public class LibTessExtrudedPortGenerator : MonoBehaviour
{
    [Header("Materials")]
    public Material waterMaterial;   // If null, we'll create a default blue
    public Material landMaterial;    // If null, we'll create a default green

    [Header("Water Settings")]
    public float waterPlaneSize = 2000f; // set to 0 if no plane needed

    [Header("Land Extrusion")]
    [Tooltip("Vertical offset for the top face (e.g. 2m above y=0).")]
    public float topY = 2f;
    [Tooltip("Thickness of the extrusion (e.g. 1m). The bottom face will be topY - thickness.")]
    public float thickness = 1f;

    [Header("Projection Reference")]
    public float referenceLatitude = 65.0000f;
    public float referenceLongitude = 25.4200f;

    // Hard-coded polygons in user order
    // Polygon A (13 points)
    private Vector2[] polygonA = new Vector2[]
    {
        new Vector2(64.99680f, 25.38134f),
        new Vector2(64.99167f, 25.41572f),
        new Vector2(64.98664f, 25.43400f),
        new Vector2(65.00061f, 25.45111f),
        new Vector2(65.00761f, 25.43306f),
        new Vector2(65.00214f, 25.42011f),
        new Vector2(65.00150f, 25.42078f),
        new Vector2(65.00047f, 25.42048f),
        new Vector2(65.00008f, 25.41706f),
        new Vector2(64.99767f, 25.41898f),
        new Vector2(64.99689f, 25.41625f),
        new Vector2(64.99930f, 25.41156f),
        new Vector2(65.00278f, 25.38486f)
    };

    // Polygon B (11 points)
    private Vector2[] polygonB = new Vector2[]
    {
        new Vector2(65.00661f, 25.40028f),
        new Vector2(65.00553f, 25.40186f),
        new Vector2(65.00397f, 25.39652f),
        new Vector2(65.00308f, 25.40006f),
        new Vector2(65.00417f, 25.40514f),
        new Vector2(65.00306f, 25.41019f),
        new Vector2(65.00444f, 25.41706f),
        new Vector2(65.01258f, 25.42881f),
        new Vector2(65.01736f, 25.40753f),
        new Vector2(65.00839f, 25.39680f),
        new Vector2(65.00636f, 25.39261f)
    };

    private GameObject waterObj;
    private List<GameObject> extrudedShapes = new List<GameObject>();

    [ContextMenu("Generate Extruded Port")]
    public void GeneratePort()
    {
        ClearObjects();

        // Optionally create water plane
        if (waterPlaneSize > 0f)
        {
            waterObj = CreateWaterPlane("OceanPlane");
        }

        // Extrude polygon A
        Debug.Log("[LibTessExtrude] Extruding Polygon A with " + polygonA.Length + " points...");
        var shapeA = CreateExtrudedPolygon(polygonA, "ExtrudedA");
        if (shapeA != null) extrudedShapes.Add(shapeA);

        // Extrude polygon B
        Debug.Log("[LibTessExtrude] Extruding Polygon B with " + polygonB.Length + " points...");
        var shapeB = CreateExtrudedPolygon(polygonB, "ExtrudedB");
        if (shapeB != null) extrudedShapes.Add(shapeB);

#if UNITY_EDITOR
        EditorUtility.SetDirty(this);
        EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        Debug.Log("[LibTessExtrude] Done. If shapes are weird, check for self-intersections or ordering.");
    }

    private void ClearObjects()
    {
        if (waterObj) SafeDestroy(waterObj);
        waterObj = null;
        foreach (var obj in extrudedShapes)
        {
            if (obj) SafeDestroy(obj);
        }
        extrudedShapes.Clear();
    }

    private void SafeDestroy(GameObject go)
    {
        if (Application.isPlaying) Destroy(go);
        else DestroyImmediate(go);
    }

    private GameObject CreateWaterPlane(string name)
    {
        GameObject plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
        plane.name = name;
        float scale = waterPlaneSize / 10f;
        plane.transform.localScale = new Vector3(scale, 1f, scale);
        plane.transform.position = Vector3.zero;

        if (!waterMaterial)
        {
            waterMaterial = new Material(Shader.Find("Standard"))
            {
                name = "DefaultWaterMaterial",
                color = Color.blue
            };
        }
        plane.GetComponent<Renderer>().material = waterMaterial;
        return plane;
    }

    /// <summary>
    /// Creates an extruded polygon shape (with top & bottom faces + side walls).
    /// We use LibTessDotNet to tessellate the top face. 
    /// Then we replicate it for the bottom face, reversed. 
    /// Then connect the boundary in user order with quads to form side walls.
    /// </summary>
    private GameObject CreateExtrudedPolygon(Vector2[] latLonPoints, string objName)
    {
        if (latLonPoints == null || latLonPoints.Length < 3)
        {
            Debug.LogWarning($"[LibTessExtrude] {objName} has fewer than 3 points.");
            return null;
        }

        // 1) Tessellate the top face using LibTessDotNet
        ContourVertex[] contour = new ContourVertex[latLonPoints.Length];
        for (int i = 0; i < latLonPoints.Length; i++)
        {
            contour[i] = new ContourVertex()
            {
                Position = new Vec3(latLonPoints[i].x, latLonPoints[i].y, 0)
            };
        }

        Tess tess = new Tess();
        tess.AddContour(contour, ContourOrientation.Original);
        tess.Tessellate(WindingRule.EvenOdd, ElementType.Polygons, 3);

        if (tess.ElementCount == 0)
        {
            Debug.LogWarning($"[LibTessExtrude] {objName} tess failed. Possibly invalid polygon?");
            return null;
        }

        // Build top face vertices
        Vector3[] topVerts = new Vector3[tess.Vertices.Length];
        for (int i = 0; i < topVerts.Length; i++)
        {
            float lat = tess.Vertices[i].Position.X;
            float lon = tess.Vertices[i].Position.Y;
            topVerts[i] = GPSToUnity(lat, lon, topY); // top face at Y=topY
        }

        // Triangles for the top face
        List<int> topIndices = new List<int>();
        for (int i = 0; i < tess.ElementCount; i++)
        {
            int idx0 = tess.Elements[i * 3 + 0];
            int idx1 = tess.Elements[i * 3 + 1];
            int idx2 = tess.Elements[i * 3 + 2];
            if (idx0 == Tess.Undef || idx1 == Tess.Undef || idx2 == Tess.Undef) break;

            topIndices.Add(idx0);
            topIndices.Add(idx1);
            topIndices.Add(idx2);
        }

        // 2) Create bottom face (duplicate top, offset in Y by -thickness, invert winding)
        // We'll offset by (topY - thickness) so the bottom is lower
        Vector3[] bottomVerts = new Vector3[topVerts.Length];
        for (int i = 0; i < topVerts.Length; i++)
        {
            Vector3 v = topVerts[i];
            bottomVerts[i] = new Vector3(v.x, topY - thickness, v.z);
        }

        // Reverse triangle order for the bottom face
        List<int> bottomIndices = new List<int>();
        for (int i = 0; i < topIndices.Count; i += 3)
        {
            // invert winding
            bottomIndices.Add(topIndices[i + 2]);
            bottomIndices.Add(topIndices[i + 1]);
            bottomIndices.Add(topIndices[i + 0]);
        }

        // 3) Create side quads around the boundary in user order
        // We assume latLonPoints is the outer boundary. We'll create a side quad for each edge i->i+1, plus last->0
        // We'll do 2 vertices for top ring, 2 for bottom ring, forming a quad.
        // We'll find the 2D positions in user order, then do the same GPSToUnity for top and bottom
        List<Vector3> sideVerts = new List<Vector3>();
        List<int> sideIndices = new List<int>();

        // We'll store them in pairs: for each edge, we add 4 side vertices => 2 top, 2 bottom => form 2 triangles
        // We'll keep a running index for side vertices
        int sideStartIndex = topVerts.Length + bottomVerts.Length; // after top + bottom
        for (int i = 0; i < latLonPoints.Length; i++)
        {
            int j = (i + 1) % latLonPoints.Length; // next index (closing the loop)
            Vector3 topA = GPSToUnity(latLonPoints[i].x, latLonPoints[i].y, topY);
            Vector3 topB = GPSToUnity(latLonPoints[j].x, latLonPoints[j].y, topY);
            Vector3 botA = GPSToUnity(latLonPoints[i].x, latLonPoints[i].y, topY - thickness);
            Vector3 botB = GPSToUnity(latLonPoints[j].x, latLonPoints[j].y, topY - thickness);

            // Add these 4 side vertices
            int indexA = sideVerts.Count; // topA
            sideVerts.Add(topA);
            int indexB = sideVerts.Count; // topB
            sideVerts.Add(topB);
            int indexC = sideVerts.Count; // botB
            sideVerts.Add(botB);
            int indexD = sideVerts.Count; // botA
            sideVerts.Add(botA);

            // We want 2 triangles: (A,B,C) + (A,C,D)
            // i.e. side: topA -> topB -> botB -> botA
            sideIndices.Add(indexA);
            sideIndices.Add(indexB);
            sideIndices.Add(indexC);

            sideIndices.Add(indexA);
            sideIndices.Add(indexC);
            sideIndices.Add(indexD);
        }

        // 4) Combine all into one big mesh
        // topVerts + bottomVerts + sideVerts => one vertex array
        // topIndices + bottomIndices + sideIndices => one index array
        int totalVertCount = topVerts.Length + bottomVerts.Length + sideVerts.Count;
        Vector3[] finalVerts = new Vector3[totalVertCount];

        // Copy top
        for (int i = 0; i < topVerts.Length; i++)
        {
            finalVerts[i] = topVerts[i];
        }
        // Copy bottom
        int bottomOffset = topVerts.Length;
        for (int i = 0; i < bottomVerts.Length; i++)
        {
            finalVerts[bottomOffset + i] = bottomVerts[i];
        }
        // Copy sides
        int sideOffset = topVerts.Length + bottomVerts.Length;
        for (int i = 0; i < sideVerts.Count; i++)
        {
            finalVerts[sideOffset + i] = sideVerts[i];
        }

        // Adjust sideIndices to match final array
        List<int> finalIndices = new List<int>();
        // topIndices
        finalIndices.AddRange(topIndices); // these refer to topVerts only
        // bottomIndices => shift by bottomOffset
        for (int i = 0; i < bottomIndices.Count; i++)
        {
            finalIndices.Add(bottomIndices[i] + bottomOffset);
        }
        // sideIndices => shift by sideOffset
        for (int i = 0; i < sideIndices.Count; i++)
        {
            finalIndices.Add(sideIndices[i] + sideOffset);
        }

        // Create Unity mesh
        UnityEngine.Mesh mesh = new UnityEngine.Mesh();
        mesh.name = objName + "_ExtrudedMesh";
        mesh.vertices = finalVerts;
        mesh.triangles = finalIndices.ToArray();
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        // Create GameObject
        GameObject extrudedObj = new GameObject(objName);
        MeshFilter mf = extrudedObj.AddComponent<MeshFilter>();
        MeshRenderer mr = extrudedObj.AddComponent<MeshRenderer>();
        mf.mesh = mesh;

        if (!landMaterial)
        {
            landMaterial = new Material(Shader.Find("Standard"))
            {
                name = "DefaultLandMaterial",
                color = Color.green
            };
        }
        mr.material = landMaterial;

        Debug.Log($"[LibTessExtrude] Created {objName} extruded polygon. " +
                  $"Top mesh = {topIndices.Count / 3} triangles, bottom = {bottomIndices.Count / 3}, side = {sideIndices.Count / 3} => total = {finalIndices.Count / 3}.");

        return extrudedObj;
    }

    /// <summary>
    /// Equirectangular lat/lon => x,z at given Y
    /// </summary>
    private Vector3 GPSToUnity(float lat, float lon, float yPos)
    {
        float earthRadius = 6371000f;
        float dLat = (lat - referenceLatitude) * Mathf.Deg2Rad;
        float dLon = (lon - referenceLongitude) * Mathf.Deg2Rad;
        float x = dLon * earthRadius * Mathf.Cos(referenceLatitude * Mathf.Deg2Rad);
        float z = dLat * earthRadius;
        return new Vector3(x, yPos, z);
    }
}
