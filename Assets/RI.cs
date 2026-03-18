using UnityEngine;
using AGXUnity.Collide;
using System.Reflection;

public class TireForceLogger : MonoBehaviour
{
    public Shape wheelShape;  // 轮胎 Shape 对象

    void FixedUpdate()
    {
        if (wheelShape == null)
        {
            Debug.LogWarning("🚨 [TireForceLogger] 轮胎 Shape 未赋值！");
            return;
        }

        // 获取 AGX 原生对象
        var shapeCmp = wheelShape.GetInitialized<Shape>();
        if (shapeCmp == null)
        {
            Debug.LogWarning("🚨 [TireForceLogger] Shape 尚未初始化！");
            return;
        }

        // 反射获取 Native
        PropertyInfo nativeProp = shapeCmp.GetType().GetProperty("Native", BindingFlags.Public | BindingFlags.Instance)
                                ?? shapeCmp.GetType().GetProperty("Native", BindingFlags.NonPublic | BindingFlags.Instance);
        if (nativeProp == null)
        {
            Debug.LogError("❌ [TireForceLogger] 无法找到 Native 属性！");
            return;
        }

        object nativeShapeObj = nativeProp.GetValue(shapeCmp, null);
        if (nativeShapeObj == null)
        {
            Debug.LogError("❌ [TireForceLogger] Native 对象为空！");
            return;
        }

        // 调用 getActiveContacts()
        MethodInfo getActiveContactsMethod = nativeShapeObj.GetType().GetMethod("getActiveContacts", BindingFlags.Public | BindingFlags.Instance);
        if (getActiveContactsMethod == null)
        {
            Debug.LogError("❌ [TireForceLogger] 无法找到 getActiveContacts 方法！");
            return;
        }

        object contactsObj = getActiveContactsMethod.Invoke(nativeShapeObj, null);
        if (contactsObj == null)
        {
            Debug.Log("🟡 [TireForceLogger] 轮胎没有接触点！");
            return;
        }

        // 获取接触点数量
        int contactCount = 0;
        PropertyInfo countProp = contactsObj.GetType().GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
        if (countProp != null)
            contactCount = (int)countProp.GetValue(contactsObj, null);
        else
        {
            Debug.LogError("❌ [TireForceLogger] 不能获取 contact count！");
            return;
        }

        Debug.Log($"✅ [TireForceLogger] 轮胎当前接触点数: {contactCount}");

        // 遍历接触点
        foreach (object contact in (System.Collections.IEnumerable)contactsObj)
        {
            double normalForce = 0.0;
            double tangentForce0 = 0.0, tangentForce1 = 0.0;

            MethodInfo getNormalForceMethod = contact.GetType().GetMethod("getNormalForceMagnitude", BindingFlags.Public | BindingFlags.Instance);
            if (getNormalForceMethod != null)
                normalForce = (double)getNormalForceMethod.Invoke(contact, null);

            MethodInfo getTangentForceMethod = contact.GetType().GetMethod("getTangentForceMagnitude", BindingFlags.Public | BindingFlags.Instance);
            if (getTangentForceMethod != null)
            {
                tangentForce0 = (double)getTangentForceMethod.Invoke(contact, new object[] { 0 });
                tangentForce1 = (double)getTangentForceMethod.Invoke(contact, new object[] { 1 });
            }

            Debug.Log($"🟢 [TireForceLogger] 接触点 -> 法向力: {normalForce:F2}, 切向力0: {tangentForce0:F2}, 切向力1: {tangentForce1:F2}");
        }
    }
}
