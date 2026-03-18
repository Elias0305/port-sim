using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using AGXUnity;
using AGXUnity.Collide;
using MyGame;
// WhoMovedMe.cs£¨µ÷ÊÔÓÃ£©¡ª¡ª¹Òµ½ container Prefab
public class WhoMovedMe : MonoBehaviour
{
    Vector3 lastP; Quaternion lastR;
    void LateUpdate()
    {
        if (transform.position != lastP || transform.rotation != lastR)
            Debug.Log($"[WhoMovedMe] moved at frame {Time.frameCount}\n{System.Environment.StackTrace}");
        lastP = transform.position; lastR = transform.rotation;
    }
}

