// SimpleNN.cs
using UnityEngine;

namespace MyGame.ML
{
    public class SimpleNN
    {
        public int inputDim, hiddenSize, outputDim;
        public float[,] W1;
        public float[] b1;
        public float[,] W2;
        public float[] b2;
        public float learningRate;

        public SimpleNN(int inputDim, int hiddenSize, int outputDim, float learningRate)
        {
            this.inputDim = inputDim;
            this.hiddenSize = hiddenSize;
            this.outputDim = outputDim;
            this.learningRate = learningRate;
            W1 = new float[hiddenSize, inputDim];
            b1 = new float[hiddenSize];
            W2 = new float[outputDim, hiddenSize];
            b2 = new float[outputDim];
            InitWeights();
        }

        private void InitWeights()
        {
            System.Random rand = new System.Random();
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    W1[i, j] = (float)(rand.NextDouble() * 0.1 - 0.05);
                b1[i] = 0f;
            }
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    W2[i, j] = (float)(rand.NextDouble() * 0.1 - 0.05);
                b2[i] = 0f;
            }
        }

        public float[] Forward(float[] x)
        {
            float[] hidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < inputDim; j++)
                    sum += W1[i, j] * x[j];
                sum += b1[i];
                hidden[i] = Mathf.Max(0, sum);
            }
            float[] output = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                float sum = 0f;
                for (int j = 0; j < hiddenSize; j++)
                    sum += W2[i, j] * hidden[j];
                sum += b2[i];
                output[i] = sum;
            }
            return output;
        }

        public void Train(float[] x, float[] target)
        {
            // 前向传播到隐藏层
            float[] z1 = new float[hiddenSize];
            float[] hidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < inputDim; j++)
                    sum += W1[i, j] * x[j];
                sum += b1[i];
                z1[i] = sum;
                hidden[i] = Mathf.Max(0, sum);
            }
            // 前向传播到输出层
            float[] output = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                float sum = 0f;
                for (int j = 0; j < hiddenSize; j++)
                    sum += W2[i, j] * hidden[j];
                sum += b2[i];
                output[i] = sum;
            }
            // 计算输出层梯度
            float[] dOut = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
                dOut[i] = 2f * (output[i] - target[i]);
            // 反向传播到第二层权重
            float[,] dW2 = new float[outputDim, hiddenSize];
            float[] db2 = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    dW2[i, j] = dOut[i] * hidden[j];
                db2[i] = dOut[i];
            }
            // 反向传播到第一层
            float[] dHidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < outputDim; j++)
                    sum += W2[j, i] * dOut[j];
                dHidden[i] = (z1[i] > 0) ? sum : 0f;
            }
            float[,] dW1 = new float[hiddenSize, inputDim];
            float[] db1_ = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    dW1[i, j] = dHidden[i] * x[j];
                db1_[i] = dHidden[i];
            }
            // 更新权重
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    W2[i, j] -= learningRate * dW2[i, j];
                b2[i] -= learningRate * db2[i];
            }
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    W1[i, j] -= learningRate * dW1[i, j];
                b1[i] -= learningRate * db1_[i];
            }
        }
    }
}
