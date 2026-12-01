using System;
using System.IO;
using UnityEngine;

/// <summary>
/// Reusable lightweight policy-gradient MLP for the roguelike and Tower Defence.
/// Each output group is a categorical decision trained with REINFORCE.
/// </summary>
[Serializable]
public sealed class AdaptiveDdaPolicy
{
    private const int ModelVersion = 1;

    [Serializable]
    private sealed class ModelData
    {
        public int version = ModelVersion;
        public float[] inputWeights;
        public float[] hiddenBias;
        public float[] outputWeights;
        public float[] outputBias;
        public float rewardBaseline;
        public int updates;
    }

    public sealed class Decision
    {
        public float[] Inputs;
        public float Temperature;
        public int[] Actions;
        public bool[] TrainGroups;
        public float[][] Probabilities;
    }

    private readonly int inputCount;
    private readonly int hiddenCount;
    private readonly int[] groupSizes;
    private readonly int outputCount;
    private readonly System.Random random;
    private ModelData data;

    public int UpdateCount => data != null ? data.updates : 0;
    public float RewardBaseline => data != null ? data.rewardBaseline : 0f;

    public AdaptiveDdaPolicy(int inputs, int[] outputsPerGroup, int seed, int hidden = 16)
    {
        inputCount = Mathf.Max(1, inputs);
        hiddenCount = Mathf.Max(4, hidden);
        groupSizes = outputsPerGroup != null ? (int[])outputsPerGroup.Clone() : new int[0];
        outputCount = 0;
        for (int i = 0; i < groupSizes.Length; i++)
            outputCount += Mathf.Max(2, groupSizes[i]);

        random = new System.Random(seed);
        Initialize();
    }

    public static AdaptiveDdaPolicy LoadOrCreate(
        string path, int inputCount, int[] groupSizes, int seed, out bool loaded)
    {
        AdaptiveDdaPolicy policy = new AdaptiveDdaPolicy(inputCount, groupSizes, seed);
        loaded = false;

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return policy;

        try
        {
            ModelData candidate = JsonUtility.FromJson<ModelData>(File.ReadAllText(path));
            if (policy.IsValid(candidate))
            {
                policy.data = candidate;
                loaded = true;
            }
            else
            {
                Debug.LogWarning("Adaptive DDA: формат сохранённой модели не совпадает с текущей архитектурой. Создана новая модель.");
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("Adaptive DDA: загрузка модели не удалась, создана новая модель. " + exception.Message);
        }

        return policy;
    }

    public Decision Decide(float[] input, float temperature)
    {
        float[] safeInput = new float[inputCount];
        if (input != null)
        {
            int count = Mathf.Min(input.Length, inputCount);
            for (int i = 0; i < count; i++)
                safeInput[i] = Mathf.Clamp01(input[i]);
        }

        float[] hidden;
        float[] logits;
        Forward(safeInput, out hidden, out logits);

        float safeTemperature = Mathf.Clamp(temperature, 0.25f, 3f);
        int[] actions = new int[groupSizes.Length];
        bool[] trainGroups = new bool[groupSizes.Length];
        float[][] probabilities = new float[groupSizes.Length][];

        int offset = 0;
        for (int group = 0; group < groupSizes.Length; group++)
        {
            int size = groupSizes[group];
            probabilities[group] = Softmax(logits, offset, size, safeTemperature);
            actions[group] = Sample(probabilities[group]);
            trainGroups[group] = true;
            offset += size;
        }

        return new Decision
        {
            Inputs = safeInput,
            Temperature = safeTemperature,
            Actions = actions,
            TrainGroups = trainGroups,
            Probabilities = probabilities
        };
    }

    public void Train(Decision decision, float reward, float learningRate, float baselineSmoothing)
    {
        if (data == null || decision == null || decision.Inputs == null ||
            decision.Actions == null || decision.TrainGroups == null)
            return;

        int trainedGroups = 0;
        int offset = 0;
        for (int group = 0; group < groupSizes.Length; group++)
        {
            if (group < decision.TrainGroups.Length &&
                group < decision.Actions.Length &&
                decision.TrainGroups[group] &&
                decision.Actions[group] >= 0 &&
                decision.Actions[group] < groupSizes[group])
                trainedGroups++;

            offset += groupSizes[group];
        }

        if (trainedGroups == 0)
            return;

        float safeReward = Mathf.Clamp(reward, -1f, 1f);
        float advantage = Mathf.Clamp(safeReward - data.rewardBaseline, -1f, 1f);
        data.rewardBaseline = Mathf.Lerp(data.rewardBaseline, safeReward,
            Mathf.Clamp(baselineSmoothing, 0.01f, 0.5f));

        float[] hidden;
        float[] logits;
        Forward(decision.Inputs, out hidden, out logits);

        float temperature = Mathf.Clamp(decision.Temperature, 0.25f, 3f);
        float[] outputGradient = new float[outputCount];
        float gradientScale = advantage / trainedGroups / temperature;

        offset = 0;
        for (int group = 0; group < groupSizes.Length; group++)
        {
            if (group < decision.TrainGroups.Length &&
                group < decision.Actions.Length &&
                decision.TrainGroups[group])
            {
                int chosen = decision.Actions[group];
                if (chosen >= 0 && chosen < groupSizes[group])
                {
                    float[] probabilities = Softmax(logits, offset, groupSizes[group], temperature);
                    for (int action = 0; action < groupSizes[group]; action++)
                    {
                        float target = action == chosen ? 1f : 0f;
                        outputGradient[offset + action] =
                            gradientScale * (target - probabilities[action]);
                    }
                }
            }

            offset += groupSizes[group];
        }

        float[] hiddenGradient = new float[hiddenCount];
        for (int h = 0; h < hiddenCount; h++)
        {
            float sum = 0f;
            for (int o = 0; o < outputCount; o++)
                sum += outputGradient[o] * data.outputWeights[o * hiddenCount + h];

            hiddenGradient[h] = sum * (1f - hidden[h] * hidden[h]);
        }

        float rate = Mathf.Clamp(learningRate, 0.00001f, 0.05f);
        for (int o = 0; o < outputCount; o++)
        {
            float gradient = Mathf.Clamp(outputGradient[o], -1f, 1f);
            data.outputBias[o] += rate * gradient;
            for (int h = 0; h < hiddenCount; h++)
                data.outputWeights[o * hiddenCount + h] += rate * gradient * hidden[h];
        }

        for (int h = 0; h < hiddenCount; h++)
        {
            float gradient = Mathf.Clamp(hiddenGradient[h], -1f, 1f);
            data.hiddenBias[h] += rate * gradient;
            for (int i = 0; i < inputCount; i++)
                data.inputWeights[h * inputCount + i] += rate * gradient * decision.Inputs[i];
        }

        data.updates++;
    }

    public void Save(string path)
    {
        if (data == null || string.IsNullOrEmpty(path))
            return;

        try
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonUtility.ToJson(data, true));
        }
        catch (Exception exception)
        {
            Debug.LogWarning("Adaptive DDA: не удалось сохранить модель. " + exception.Message);
        }
    }

    private void Initialize()
    {
        data = new ModelData
        {
            inputWeights = new float[hiddenCount * inputCount],
            hiddenBias = new float[hiddenCount],
            outputWeights = new float[outputCount * hiddenCount],
            outputBias = new float[outputCount],
            rewardBaseline = 0f,
            updates = 0
        };

        for (int i = 0; i < data.inputWeights.Length; i++)
            data.inputWeights[i] = NextRange(-0.08f, 0.08f);
        for (int i = 0; i < data.outputWeights.Length; i++)
            data.outputWeights[i] = NextRange(-0.06f, 0.06f);

        // A neutral central action starts slightly more likely, while still
        // allowing the policy to explore easier and harder alternatives.
        int offset = 0;
        for (int group = 0; group < groupSizes.Length; group++)
        {
            int neutral = groupSizes[group] % 2 == 0 ? 0 : groupSizes[group] / 2;
            data.outputBias[offset + neutral] = 0.22f;
            offset += groupSizes[group];
        }
    }

    private void Forward(float[] input, out float[] hidden, out float[] logits)
    {
        hidden = new float[hiddenCount];
        logits = new float[outputCount];

        for (int h = 0; h < hiddenCount; h++)
        {
            float sum = data.hiddenBias[h];
            for (int i = 0; i < inputCount; i++)
                sum += input[i] * data.inputWeights[h * inputCount + i];
            hidden[h] = (float)Math.Tanh(sum);
        }

        for (int o = 0; o < outputCount; o++)
        {
            float sum = data.outputBias[o];
            for (int h = 0; h < hiddenCount; h++)
                sum += hidden[h] * data.outputWeights[o * hiddenCount + h];
            logits[o] = sum;
        }
    }

    private static float[] Softmax(float[] logits, int offset, int size, float temperature)
    {
        float max = float.MinValue;
        for (int i = 0; i < size; i++)
            max = Mathf.Max(max, logits[offset + i] / temperature);

        float[] result = new float[size];
        float total = 0f;
        for (int i = 0; i < size; i++)
        {
            result[i] = Mathf.Exp(Mathf.Clamp(
                logits[offset + i] / temperature - max, -30f, 30f));
            total += result[i];
        }

        if (total <= 0.000001f)
        {
            for (int i = 0; i < size; i++)
                result[i] = 1f / size;
            return result;
        }

        for (int i = 0; i < size; i++)
            result[i] /= total;
        return result;
    }

    private int Sample(float[] probabilities)
    {
        double value = random.NextDouble();
        float cumulative = 0f;
        for (int i = 0; i < probabilities.Length; i++)
        {
            cumulative += probabilities[i];
            if (value <= cumulative)
                return i;
        }
        return probabilities.Length - 1;
    }

    private float NextRange(float min, float max)
    {
        return min + (float)random.NextDouble() * (max - min);
    }

    private bool IsValid(ModelData candidate)
    {
        return candidate != null &&
            candidate.version == ModelVersion &&
            candidate.inputWeights != null &&
            candidate.inputWeights.Length == hiddenCount * inputCount &&
            candidate.hiddenBias != null &&
            candidate.hiddenBias.Length == hiddenCount &&
            candidate.outputWeights != null &&
            candidate.outputWeights.Length == outputCount * hiddenCount &&
            candidate.outputBias != null &&
            candidate.outputBias.Length == outputCount;
    }
}