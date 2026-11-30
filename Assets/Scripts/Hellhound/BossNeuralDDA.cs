using System;
using System.IO;
using UnityEngine;

/// <summary>
/// Небольшая полносвязная нейросеть для адаптивного поведения босса.
/// Обучение идёт прямо во время игры методом REINFORCE (policy gradient):
/// после каждой волны сеть получает оценку результата и корректирует веса.
/// </summary>
[Serializable]
public sealed class BossNeuralDDA
{
    public const int InputCount = 17;
    public const int GroupCount = 5;

    private const int HiddenCount = 16;
    private const int OutputCount = 18;
    private const int ModelVersion = 1;

    private static readonly int[] GroupOffsets = { 0, 4, 8, 12, 15 };
    private static readonly int[] GroupSizes = { 4, 4, 4, 3, 3 };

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

    /// <summary>
    /// Результат одного решения сети. Индексы действий:
    /// для каждой головы 0 = не атаковать, 1..3 = вариант атаки;
    /// группа 3 выбирает паузу, группа 4 — длительность волны.
    /// </summary>
    public sealed class Decision
    {
        public float[] Inputs;
        public float Temperature = 1f;
        public int[] Actions;
        public bool[] TrainGroups;
        public float[][] Probabilities;
    }

    private ModelData data;
    private readonly System.Random random;

    public int UpdateCount { get { return data != null ? data.updates : 0; } }
    public float RewardBaseline { get { return data != null ? data.rewardBaseline : 0f; } }

    public BossNeuralDDA(int seed)
    {
        random = new System.Random(seed);
        InitializeWeights();
    }

    public static BossNeuralDDA LoadOrCreate(string path, int seed, out bool loaded)
    {
        BossNeuralDDA model = new BossNeuralDDA(seed);
        loaded = false;

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return model;

        try
        {
            ModelData loadedData = JsonUtility.FromJson<ModelData>(File.ReadAllText(path));
            if (IsValid(loadedData))
            {
                model.data = loadedData;
                loaded = true;
            }
            else
            {
                Debug.LogWarning("BossNeuralDDA: файл модели имеет неподдерживаемый формат. Создана новая модель.");
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("BossNeuralDDA: не удалось загрузить модель. Создана новая. " + exception.Message);
        }

        return model;
    }

    public Decision Decide(float[] input, float temperature)
    {
        float[] safeInput = new float[InputCount];
        if (input != null)
        {
            int count = Mathf.Min(input.Length, InputCount);
            for (int i = 0; i < count; i++)
                safeInput[i] = Mathf.Clamp01(input[i]);
        }

        float[] hidden;
        float[] logits;
        Forward(safeInput, out hidden, out logits);

        float[][] probabilities = new float[GroupCount][];
        int[] actions = new int[GroupCount];
        bool[] trainGroups = new bool[GroupCount];
        float safeTemperature = Mathf.Clamp(temperature, 0.25f, 3f);

        for (int group = 0; group < GroupCount; group++)
        {
            int offset = GroupOffsets[group];
            int size = GroupSizes[group];
            probabilities[group] = Softmax(logits, offset, size, safeTemperature);
            actions[group] = Sample(probabilities[group]);
            trainGroups[group] = true;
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

    /// <summary>
    /// Обновляет веса по награде за завершённую волну.
    /// Положительная награда усиливает вероятность выбранных действий,
    /// отрицательная — уменьшает. Baseline снижает шум градиента.
    /// </summary>
    public void Train(Decision decision, float reward, float learningRate, float baselineSmoothing)
    {
        if (data == null || decision == null || decision.Inputs == null ||
            decision.Actions == null || decision.TrainGroups == null)
            return;

        float safeReward = Mathf.Clamp(reward, -1f, 1f);
        float advantage = safeReward - data.rewardBaseline;
        data.rewardBaseline = Mathf.Lerp(
            data.rewardBaseline,
            safeReward,
            Mathf.Clamp(baselineSmoothing, 0.01f, 0.5f));

        advantage = Mathf.Clamp(advantage, -1f, 1f);

        int trainedGroupCount = 0;
        for (int group = 0; group < GroupCount; group++)
        {
            if (decision.TrainGroups[group] &&
                decision.Actions[group] >= 0 &&
                decision.Actions[group] < GroupSizes[group])
                trainedGroupCount++;
        }

        if (trainedGroupCount == 0)
            return;

        float[] hidden;
        float[] logits;
        Forward(decision.Inputs, out hidden, out logits);

        float[] outputGradient = new float[OutputCount];
        float policyTemperature = Mathf.Clamp(decision.Temperature, 0.25f, 3f);
        // Производная softmax(logits / temperature) содержит множитель 1 / temperature.
        float gradientScale = advantage / trainedGroupCount / policyTemperature;

        for (int group = 0; group < GroupCount; group++)
        {
            if (!decision.TrainGroups[group])
                continue;

            int offset = GroupOffsets[group];
            int size = GroupSizes[group];
            int chosenAction = decision.Actions[group];

            if (chosenAction < 0 || chosenAction >= size)
                continue;

            float[] probabilities = Softmax(
                logits, offset, size, policyTemperature);
            for (int action = 0; action < size; action++)
            {
                float target = action == chosenAction ? 1f : 0f;
                outputGradient[offset + action] =
                    gradientScale * (target - probabilities[action]);
            }
        }

        // Сначала считаем градиент скрытого слоя на старых весах выходного слоя.
        float[] hiddenGradient = new float[HiddenCount];
        for (int hiddenIndex = 0; hiddenIndex < HiddenCount; hiddenIndex++)
        {
            float sum = 0f;
            for (int outputIndex = 0; outputIndex < OutputCount; outputIndex++)
            {
                sum += outputGradient[outputIndex] *
                    data.outputWeights[outputIndex * HiddenCount + hiddenIndex];
            }

            hiddenGradient[hiddenIndex] =
                sum * (1f - hidden[hiddenIndex] * hidden[hiddenIndex]);
        }

        float rate = Mathf.Clamp(learningRate, 0.00001f, 0.05f);

        for (int outputIndex = 0; outputIndex < OutputCount; outputIndex++)
        {
            float gradient = Mathf.Clamp(outputGradient[outputIndex], -1f, 1f);
            data.outputBias[outputIndex] += rate * gradient;

            for (int hiddenIndex = 0; hiddenIndex < HiddenCount; hiddenIndex++)
            {
                int weightIndex = outputIndex * HiddenCount + hiddenIndex;
                data.outputWeights[weightIndex] +=
                    rate * gradient * hidden[hiddenIndex];
            }
        }

        for (int hiddenIndex = 0; hiddenIndex < HiddenCount; hiddenIndex++)
        {
            float gradient = Mathf.Clamp(hiddenGradient[hiddenIndex], -1f, 1f);
            data.hiddenBias[hiddenIndex] += rate * gradient;

            for (int inputIndex = 0; inputIndex < InputCount; inputIndex++)
            {
                int weightIndex = hiddenIndex * InputCount + inputIndex;
                data.inputWeights[weightIndex] +=
                    rate * gradient * decision.Inputs[inputIndex];
            }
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
            Debug.LogWarning("BossNeuralDDA: не удалось сохранить модель. " + exception.Message);
        }
    }

    private void InitializeWeights()
    {
        data = new ModelData
        {
            inputWeights = new float[HiddenCount * InputCount],
            hiddenBias = new float[HiddenCount],
            outputWeights = new float[OutputCount * HiddenCount],
            outputBias = new float[OutputCount],
            rewardBaseline = 0f,
            updates = 0
        };

        // Небольшие случайные веса не позволяют нейронам начинать с одинаковых значений.
        for (int i = 0; i < data.inputWeights.Length; i++)
            data.inputWeights[i] = NextRange(-0.08f, 0.08f);

        for (int i = 0; i < data.outputWeights.Length; i++)
            data.outputWeights[i] = NextRange(-0.06f, 0.06f);

        // Нейтральная стартовая политика: сеть чаще пробует базовые атаки,
        // но сохраняет вероятность альтернатив и отказа от отдельной головы.
        for (int head = 0; head < 3; head++)
        {
            int offset = GroupOffsets[head];
            data.outputBias[offset] = 0.00f;
            data.outputBias[offset + 1] = 0.35f;
            data.outputBias[offset + 2] = 0.05f;
            data.outputBias[offset + 3] = -0.10f;
        }

        // Сначала предпочтительны средние значения паузы и длины волны.
        data.outputBias[12] = 0.00f;
        data.outputBias[13] = 0.20f;
        data.outputBias[14] = 0.00f;
        data.outputBias[15] = 0.00f;
        data.outputBias[16] = 0.20f;
        data.outputBias[17] = 0.00f;
    }

    private void Forward(float[] input, out float[] hidden, out float[] logits)
    {
        hidden = new float[HiddenCount];
        logits = new float[OutputCount];

        for (int hiddenIndex = 0; hiddenIndex < HiddenCount; hiddenIndex++)
        {
            float sum = data.hiddenBias[hiddenIndex];
            for (int inputIndex = 0; inputIndex < InputCount; inputIndex++)
            {
                sum += input[inputIndex] *
                    data.inputWeights[hiddenIndex * InputCount + inputIndex];
            }

            hidden[hiddenIndex] = (float)Math.Tanh(sum);
        }

        for (int outputIndex = 0; outputIndex < OutputCount; outputIndex++)
        {
            float sum = data.outputBias[outputIndex];
            for (int hiddenIndex = 0; hiddenIndex < HiddenCount; hiddenIndex++)
            {
                sum += hidden[hiddenIndex] *
                    data.outputWeights[outputIndex * HiddenCount + hiddenIndex];
            }

            logits[outputIndex] = sum;
        }
    }

    private float[] Softmax(float[] logits, int offset, int size, float temperature)
    {
        float maxValue = float.MinValue;
        for (int i = 0; i < size; i++)
            maxValue = Mathf.Max(maxValue, logits[offset + i] / temperature);

        float[] probabilities = new float[size];
        float total = 0f;

        for (int i = 0; i < size; i++)
        {
            float value = Mathf.Exp(Mathf.Clamp(
                logits[offset + i] / temperature - maxValue, -30f, 30f));
            probabilities[i] = value;
            total += value;
        }

        if (total <= 0.000001f)
        {
            float uniform = 1f / size;
            for (int i = 0; i < size; i++)
                probabilities[i] = uniform;
            return probabilities;
        }

        for (int i = 0; i < size; i++)
            probabilities[i] /= total;

        return probabilities;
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

    private static bool IsValid(ModelData candidate)
    {
        return candidate != null &&
            candidate.version == ModelVersion &&
            candidate.inputWeights != null &&
            candidate.inputWeights.Length == HiddenCount * InputCount &&
            candidate.hiddenBias != null &&
            candidate.hiddenBias.Length == HiddenCount &&
            candidate.outputWeights != null &&
            candidate.outputWeights.Length == OutputCount * HiddenCount &&
            candidate.outputBias != null &&
            candidate.outputBias.Length == OutputCount;
    }
}