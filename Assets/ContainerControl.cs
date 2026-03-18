using UnityEngine;
using AGXUnity;

public class ContainerControl : MonoBehaviour
{
    [Tooltip("集装箱与抓手之间的约束（默认在 Inspector 里是开启的）")]
    public Constraint containerConstraint;

    private LockController lockCtrl;

    void Start()
    {
        // 强行在 Start() 里把约束关闭
        if (containerConstraint != null)
        {
            lockCtrl = containerConstraint.GetController<LockController>();
            if (lockCtrl != null)
            {
                lockCtrl.Enable = false;
                Debug.Log("ContainerControl: 在 Start() 中已强制关闭约束！");
            }
        }
    }

    /// <summary>
    /// 简单的方法，用来开关约束
    /// </summary>
    public void SetConstraintEnabled(bool enabled)
    {
        if (lockCtrl != null)
        {
            lockCtrl.Enable = enabled;
            Debug.Log("ContainerControl: 约束已 " + (enabled ? "开启" : "关闭"));
        }
    }
}
