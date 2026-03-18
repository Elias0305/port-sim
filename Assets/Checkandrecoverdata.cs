using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using System;

/// <summary>
/// 数据检查和恢复工具
/// 用于检查昨晚的数据是否保存，以及提供更好的数据保存机制
/// </summary>
public class CheckAndRecoverData : MonoBehaviour
{
    [Header("=== 数据路径检查 ===")]
    [Tooltip("点击后会在Console显示数据保存路径")]
    public bool checkDataPath = false;

    void Start()
    {
        CheckExistingData();
    }

    void Update()
    {
        if (checkDataPath)
        {
            checkDataPath = false;
            CheckExistingData();
        }
    }

    /// <summary>
    /// 检查现有数据
    /// </summary>
    public void CheckExistingData()
    {
        string dir = Path.Combine(Application.persistentDataPath, "KPILogs");
        string filePath = Path.Combine(dir, "episode_summary.csv");

        Debug.Log("========================================");
        Debug.Log("数据路径检查结果:");
        Debug.Log($"数据目录: {dir}");
        Debug.Log($"CSV文件路径: {filePath}");

        if (Directory.Exists(dir))
        {
            Debug.Log("✓ 数据目录存在");

            if (File.Exists(filePath))
            {
                FileInfo fileInfo = new FileInfo(filePath);
                Debug.Log($"✓ CSV文件存在");
                Debug.Log($"  文件大小: {fileInfo.Length} bytes");
                Debug.Log($"  最后修改时间: {fileInfo.LastWriteTime}");

                // 读取并显示前几行
                try
                {
                    string[] lines = File.ReadAllLines(filePath);
                    Debug.Log($"  总行数: {lines.Length} (包括表头)");
                    Debug.Log($"  已保存的Episode数: {lines.Length - 1}");

                    if (lines.Length > 0)
                    {
                        Debug.Log($"  表头: {lines[0]}");
                        if (lines.Length > 1)
                        {
                            Debug.Log($"  最后一条记录: {lines[lines.Length - 1]}");
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogError($"读取CSV文件时出错: {e.Message}");
                }
            }
            else
            {
                Debug.LogWarning("✗ CSV文件不存在 - 可能还没有完成任何Episode");
            }

            // 检查是否有备份文件
            CheckBackupFiles(dir);
        }
        else
        {
            Debug.LogWarning("✗ 数据目录不存在 - 还没有保存过任何数据");
        }
        Debug.Log("========================================");
    }

    /// <summary>
    /// 检查备份文件
    /// </summary>
    private void CheckBackupFiles(string dir)
    {
        string[] csvFiles = Directory.GetFiles(dir, "*.csv");
        if (csvFiles.Length > 1)
        {
            Debug.Log($"发现 {csvFiles.Length} 个CSV文件:");
            foreach (string file in csvFiles)
            {
                FileInfo fi = new FileInfo(file);
                Debug.Log($"  - {fi.Name} (修改时间: {fi.LastWriteTime})");
            }
        }
    }
}