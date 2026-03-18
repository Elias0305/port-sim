using UnityEngine;
using MyGame; // or whatever namespace you used

public class TruckCargoVisual : MonoBehaviour
{
    [SerializeField] private GameObject cargoRoot;

    public void SetVisible(bool on)
    {
        if (cargoRoot != null) cargoRoot.SetActive(on);
    }
}
