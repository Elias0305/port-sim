// OnlineLearningManager.cs
using System.Collections.Generic;
using UnityEngine;
using MyGame.Data;
using MyGame.ML;

namespace MyGame.ML
{
    public class OnlineLearningManager
    {
        private List<LearningData> learningDataList = new List<LearningData>();
        public int sampleThreshold;
        public float mlLearningRate;
        public int hiddenSize;
        private SimpleNN nn;
        public bool enableGroupLearning;

        public OnlineLearningManager(int featureDim, int hiddenSize, int sampleThreshold, float mlLearningRate, bool enableGroupLearning)
        {
            this.sampleThreshold = sampleThreshold;
            this.mlLearningRate = mlLearningRate;
            this.hiddenSize = hiddenSize;
            this.enableGroupLearning = enableGroupLearning;
            if (!enableGroupLearning)
                nn = new SimpleNN(featureDim, hiddenSize, 2, mlLearningRate);
        }

        // 添加一条学习记录，计算特征与目标（示例中仅参考原始实现）
        public void AddLearningRecord(float[] featureVector, float distToGoal, float oldGoalDist, float accumulatedTime, float sensorDistance, float[] sensorAngles, float[] sensorDistFront, float[] sensorDistRear)
        {
            int n = sensorAngles.Length;
            LearningData rec = new LearningData();
            rec.x = featureVector;

            // 计算目标值（这里示例采用左右平均距离差）
            float leftSum = 0f, rightSum = 0f;
            int leftCount = 0, rightCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (sensorAngles[i] < 0)
                {
                    leftSum += sensorDistFront[i] + sensorDistRear[i];
                    leftCount += 2;
                }
                else if (sensorAngles[i] > 0)
                {
                    rightSum += sensorDistFront[i] + sensorDistRear[i];
                    rightCount += 2;
                }
            }
            float avgLeft = (leftCount > 0) ? leftSum / leftCount : sensorDistance;
            float avgRight = (rightCount > 0) ? rightSum / rightCount : sensorDistance;
            float finalDelta = (avgRight - avgLeft);
            rec.target = new float[2];
            rec.target[0] = mlLearningRate * finalDelta * (1f + accumulatedTime * 0.01f);
            rec.target[1] = mlLearningRate * 2f * finalDelta * (1f + accumulatedTime * 0.01f);

            int maxMemorySamples = 100;
            if (learningDataList.Count >= maxMemorySamples)
                learningDataList.RemoveAt(0);
            learningDataList.Add(rec);
        }

        // 判断是否达到训练样本阈值，并训练神经网络
        public void MaybeTrainLearning()
        {
            if (enableGroupLearning)
            {
                // 此处调用 TruckCommunicationManager 进行群体训练（如果存在）
            }
            else
            {
                if (learningDataList.Count >= sampleThreshold)
                {
                    TrainLearningModel();
                    learningDataList.Clear();
                }
            }
        }

        private void TrainLearningModel()
        {
            Debug.Log($"[ML] Training with {learningDataList.Count} samples");
            foreach (var rec in learningDataList)
                nn.Train(rec.x, rec.target);

            float[] avgPred = new float[2];
            for (int i = 0; i < learningDataList.Count; i++)
            {
                float[] pred = nn.Forward(learningDataList[i].x);
                avgPred[0] += pred[0];
                avgPred[1] += pred[1];
            }
            avgPred[0] /= learningDataList.Count;
            avgPred[1] /= learningDataList.Count;
            Debug.Log($"[ML] after train => avgPred[0]={avgPred[0]:F2}, avgPred[1]={avgPred[1]:F2}");
            // 可将更新后的参数保存（例如通过 PlayerPrefs）
            PlayerPrefs.SetFloat("avoidWeight", avgPred[0]);
            PlayerPrefs.SetFloat("extraTurnFactor", avgPred[1]);
            PlayerPrefs.Save();
        }
    }
}
