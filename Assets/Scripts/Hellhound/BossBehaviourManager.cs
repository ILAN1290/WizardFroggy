using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Events;

// Управляет боем с Цербером. Адаптивные решения принимает нейросеть BossNeuralDDA.
public class BossBehaviourManager : MonoBehaviour
{
    [System.Serializable]
    public class Phase
    {
        public string name = "Фаза";
        public float hpFrom = 0f;
        [Range(1, 3)] public int headsAtOnce = 2;
        [Min(0.2f)] public float pauseBetweenWaves = 1.5f;
        [Min(1f)] public float waveTimeout = 26f;
    }

    private sealed class PlayerCombatProfile
    {
        public float healthRatio = 1f;
        public float movementRatio;
        public float movementSpeed;
        public float shootingIntensity;
        public float parryUsage;
        public float parryAccuracy = 0.25f;
        public float invincibilityRatio;
        public float damageRatio;
        public float damageToBoss;
        public float skill = 0.45f;
        public string style = "Сбалансированный";
    }

    private sealed class HeadCandidate
    {
        public int headIndex;
        public float confidence;
    }

    [SerializeField] private Boss boss;
    [SerializeField] private List<Phase> phases = new List<Phase>();
    [SerializeField] private bool autoStart;

    [Header("Анимации ярости")]
    [SerializeField] private Animator additionalEffectsAnimator;
    [SerializeField] private bool driveRageAnimation = true;

    [Header("Нейросетевая DDA")]
    [SerializeField] private bool neuralDDAEnabled = true;
    [SerializeField] private bool onlineTrainingEnabled = true;
    [SerializeField, Range(0.25f, 3f)] private float neuralTemperature = 1.15f;
    [SerializeField, Range(0.0001f, 0.05f)] private float learningRate = 0.003f;
    [SerializeField, Range(0.01f, 0.5f)] private float rewardBaselineSmoothing = 0.08f;
    [SerializeField] private int randomSeed = 130;
    [SerializeField] private bool logAdaptiveDecisions = true;
    [SerializeField] private bool writeExperimentCsv = true;

    [Header("Сбор статистики игрока")]
    [SerializeField, Range(0.01f, 0.5f)] private float targetPlayerDamagePerWave = 0.12f;
    [SerializeField, Range(0.01f, 0.5f)] private float targetBossDamagePerWave = 0.12f;

    public UnityEvent onWaveStart;
    public UnityEvent onWaveEnd;

    private Coroutine loop;
    private readonly int[] lastAttack = new int[3] { -1, -1, -1 };
    private readonly Phase fallback = new Phase();
    private PlayerCombatProfile lastProfile = new PlayerCombatProfile();

    private BossNeuralDDA neuralModel;
    private string modelPath;
    private string metricsPath;
    private int completedWaves;
    private float lastReward;

    // Состояние активной волны нужно, чтобы сохранить опыт даже при прерывании боя.
    private bool activeWave;
    private BossNeuralDDA.Decision activeDecision;
    private List<BossAttack> activeHeads;
    private List<int> activeAttacks;

    // Параметры, собираемые только во время атакующей волны.
    private bool isCollectingPlayerData;
    private float sampleDuration;
    private float movingDuration;
    private float invincibilityDuration;
    private float totalDistance;
    private float damageTaken;
    private float previousBossHealth;
    private int shotsPressed;
    private int parryAttempts;
    private float previousPlayerHealth;
    private Vector2 previousPlayerPosition;
    private int parryCountAtWaveStart;
    private Parry trackedParry;
    private PlayerEffects trackedEffects;

    public int NeuralUpdateCount
    {
        get { return neuralModel != null ? neuralModel.UpdateCount : 0; }
    }

    private void Reset()
    {
        phases = new List<Phase>
        {
            new Phase { name = "Обычная", hpFrom = 70f, headsAtOnce = 2, pauseBetweenWaves = 1.8f, waveTimeout = 26f },
            new Phase { name = "Средняя", hpFrom = 40f, headsAtOnce = 2, pauseBetweenWaves = 1.4f, waveTimeout = 26f },
            new Phase { name = "Злая", hpFrom = 15f, headsAtOnce = 2, pauseBetweenWaves = 1.1f, waveTimeout = 26f },
            new Phase { name = "Ярость", hpFrom = 0f, headsAtOnce = 3, pauseBetweenWaves = 0.8f, waveTimeout = 26f }
        };
    }

    private void Awake()
    {
        modelPath = Path.Combine(Application.persistentDataPath, "BossDDA", "neural-model.json");
        metricsPath = Path.Combine(Application.persistentDataPath, "BossDDA", "wave-metrics.csv");

        bool loaded;
        neuralModel = BossNeuralDDA.LoadOrCreate(modelPath, randomSeed, out loaded);
        if (logAdaptiveDecisions)
            Debug.Log("Boss Neural DDA: каталог данных — " + Path.Combine(Application.persistentDataPath, "BossDDA"));
        if (logAdaptiveDecisions)
        {
            Debug.Log(loaded
                ? "Boss Neural DDA: загружена сохранённая модель. Обновлений обучения: " + neuralModel.UpdateCount
                : "Boss Neural DDA: создана новая модель. Начинаем обучение.");
        }
    }

    private void Start()
    {
        if (boss == null) boss = Boss.Instance;
        if (boss != null) boss.CachePlayer();
        if (autoStart) StartBattle();
    }

    private void Update()
    {
        if (boss == null) return;

        // Снятая в Play Mode галка останавливает соответствующую голову сразу.
        if (!boss.mopsAttacksEnabled && boss.mops != null && boss.mops.isRunning) boss.mops.Stop();
        if (!boss.chihAttacksEnabled && boss.chih != null && boss.chih.isRunning) boss.chih.Stop();
        if (!boss.bulAttacksEnabled && boss.bul != null && boss.bul.isRunning) boss.bul.Stop();

        if (driveRageAnimation) RageAnimation();
        if (isCollectingPlayerData) SamplePlayerCombat();
    }

    public void RageAnimation()
    {
        if (additionalEffectsAnimator == null || boss == null) return;

        if (boss.mops != null && boss.mops.isRunning && !additionalEffectsAnimator.GetBool("Mops Wind"))
            additionalEffectsAnimator.SetBool("Mops Wind", true);
        if (boss.chih != null && boss.chih.isRunning && !additionalEffectsAnimator.GetBool("Chih Fire"))
            additionalEffectsAnimator.SetBool("Chih Fire", true);
        if (boss.bul != null && boss.bul.isRunning && !additionalEffectsAnimator.GetBool("Bul Attack"))
            additionalEffectsAnimator.SetBool("Bul Attack", true);
    }

    [ContextMenu("Нейросеть — запустить бой")]
    public void StartBattle()
    {
        if (loop != null) return;
        if (boss == null) boss = Boss.Instance;
        if (boss == null)
        {
            Debug.LogWarning("BossBehaviourManager: не назначен Boss");
            return;
        }

        boss.CachePlayer();
        loop = StartCoroutine(BattleLoop());
    }

    [ContextMenu("Нейросеть — остановить бой")]
    public void StopBattle()
    {
        if (boss == null) boss = Boss.Instance;
        if (boss != null)
        {
            if (boss.mops != null) boss.mops.Stop();
            if (boss.chih != null) boss.chih.Stop();
            if (boss.bul != null) boss.bul.Stop();
        }

        // GameManager останавливает бой и при смерти игрока.
        // Фиксируем такую волну с низкой наградой, а не теряем обучающий пример.
        if (activeWave)
            CompleteActiveWave();

        StopAllCoroutines();
        loop = null;
        isCollectingPlayerData = false;
        SaveNeuralModel();
    }

    [ContextMenu("Нейросеть — сбросить обучение")]
    public void ResetNeuralModel()
    {
        neuralModel = new BossNeuralDDA(randomSeed);
        SaveNeuralModel();
        Debug.Log("Boss Neural DDA: модель сброшена. Следующий бой начнёт обучение с нуля.");
    }

    private IEnumerator BattleLoop()
    {
        while (boss != null && boss.CurrentHealth > 0f)
        {
            Phase phase = CurrentPhase();
            PlayerCombatProfile profile = CurrentPlayerProfile();
            BossNeuralDDA.Decision decision = null;
            List<BossAttack> heads = new List<BossAttack>();
            List<int> selectedAttacks = new List<int>();
            float effectiveTimeout;
            float effectivePauseMultiplier = 1f;

            if (neuralDDAEnabled && neuralModel != null)
            {
                float[] inputs = BuildNeuralInput(profile, phase);
                decision = neuralModel.Decide(inputs, neuralTemperature);
                PickNeuralActions(phase, decision, heads, selectedAttacks);
                effectiveTimeout = GetNeuralWaveTimeout(phase, decision);
                effectivePauseMultiplier = GetNeuralPauseMultiplier(decision);
            }
            else
            {
                // Режим без нейросети нужен для проверки сцены и фиксированной сложности.
                PickFixedActions(phase, heads, selectedAttacks);
                effectiveTimeout = Mathf.Max(1f, phase.waveTimeout);
            }

            if (heads.Count == 0)
            {
                yield return new WaitForSeconds(0.5f);
                continue;
            }

            BeginPlayerSample();
            activeWave = true;
            activeDecision = decision;
            activeHeads = new List<BossAttack>(heads);
            activeAttacks = new List<int>(selectedAttacks);

            for (int i = 0; i < heads.Count; i++)
            {
                heads[i].Cast(selectedAttacks[i]);
                lastAttack[HeadIndex(heads[i])] = selectedAttacks[i];
            }

            if (logAdaptiveDecisions)
                Debug.Log(BuildDecisionLog(heads, selectedAttacks, profile, phase, decision));

            onWaveStart?.Invoke();
            yield return new WaitForSeconds(1f);

            float elapsed = 0f;
            while (elapsed < effectiveTimeout && AnyRunning(heads))
            {
                elapsed += Time.deltaTime;
                yield return null;
            }

            for (int i = 0; i < heads.Count; i++)
                if (heads[i] != null && heads[i].isRunning)
                    heads[i].Stop();

            CompleteActiveWave();

            float pause = Mathf.Max(0.2f, phase.pauseBetweenWaves * effectivePauseMultiplier);
            yield return new WaitForSeconds(pause);
        }

        isCollectingPlayerData = false;
        loop = null;
        SaveNeuralModel();
    }

    private Phase CurrentPhase()
    {
        float hp = boss != null && boss.MaxHealth > 0f
            ? 100f * boss.CurrentHealth / boss.MaxHealth : 0f;
        Phase best = null;

        for (int i = 0; i < phases.Count; i++)
        {
            Phase phase = phases[i];
            if (phase == null) continue;
            if (hp >= phase.hpFrom && (best == null || phase.hpFrom > best.hpFrom))
                best = phase;
        }

        return best ?? fallback;
    }

    private int CurrentPhaseIndex(Phase phase)
    {
        if (phases == null || phases.Count <= 1) return 0;
        int found = phases.IndexOf(phase);
        return found < 0 ? 0 : found;
    }

    private PlayerCombatProfile CurrentPlayerProfile()
    {
        if (lastProfile == null)
            lastProfile = new PlayerCombatProfile();

        if (boss != null && boss.PlayerHp != null && boss.PlayerHp.MaxHealth > 0f)
            lastProfile.healthRatio = Mathf.Clamp01(
                boss.PlayerHp.CurrentHealth / boss.PlayerHp.MaxHealth);

        return lastProfile;
    }

    private float[] BuildNeuralInput(PlayerCombatProfile profile, Phase phase)
    {
        float bossHealthRatio = GetBossHealthRatio();
        float maxBossDamage = boss != null ? Mathf.Max(1f, boss.MaxHealth * targetBossDamagePerWave) : 1f;
        float phaseProgress = phases != null && phases.Count > 1
            ? CurrentPhaseIndex(phase) / (float)(phases.Count - 1)
            : 0f;

        // Порядок признаков закреплён: менять его нужно одновременно с InputCount в BossNeuralDDA.
        return new[]
        {
            Mathf.Clamp01(profile.healthRatio),                         // 0: текущее HP игрока
            bossHealthRatio,                                           // 1: текущее HP босса
            Mathf.Clamp01(profile.movementRatio),                       // 2: доля времени в движении
            Mathf.Clamp01(profile.movementSpeed / 2.4f),                 // 3: скорость движения
            Mathf.Clamp01(profile.shootingIntensity),                   // 4: интенсивность стрельбы
            Mathf.Clamp01(profile.parryUsage),                          // 5: частота парирования
            Mathf.Clamp01(profile.parryAccuracy),                       // 6: успешность парирования
            Mathf.Clamp01(profile.invincibilityRatio),                  // 7: использование неуязвимости
            Mathf.Clamp01(profile.damageRatio),                         // 8: доля потерянного HP
            Mathf.Clamp01(profile.skill),                                // 9: оценка навыка из статистики
            Mathf.Clamp01((lastReward + 1f) * 0.5f),                    // 10: предыдущая награда
            Mathf.Clamp01(profile.damageToBoss / maxBossDamage),        // 11: прогресс урона боссу
            phaseProgress,                                              // 12: фаза босса
            (lastAttack[0] + 1) / 3f,                                   // 13: последняя атака Мопса
            (lastAttack[1] + 1) / 3f,                                   // 14: последняя атака Чиха
            (lastAttack[2] + 1) / 3f,                                   // 15: последняя атака Була
            Mathf.Clamp01(completedWaves / 40f)                         // 16: нормализованный номер волны
        };
    }

    private void CompleteActiveWave()
    {
        if (!activeWave)
            return;

        if (isCollectingPlayerData)
            EndPlayerSample();

        if (activeDecision != null)
        {
            lastReward = CalculateWaveReward(lastProfile);
            if (onlineTrainingEnabled && neuralModel != null)
                neuralModel.Train(activeDecision, lastReward, learningRate, rewardBaselineSmoothing);

            SaveNeuralModel();
            if (writeExperimentCsv && activeHeads != null && activeAttacks != null)
                AppendExperimentMetrics(activeHeads, activeAttacks, lastProfile, activeDecision, lastReward);

            if (logAdaptiveDecisions && neuralModel != null)
            {
                Debug.Log(
                    "Boss Neural DDA: reward=" + lastReward.ToString("0.000", CultureInfo.InvariantCulture) +
                    "; обновлений сети=" + neuralModel.UpdateCount +
                    "; baseline=" + neuralModel.RewardBaseline.ToString("0.000", CultureInfo.InvariantCulture));
            }
        }

        completedWaves++;
        activeWave = false;
        activeDecision = null;
        activeHeads = null;
        activeAttacks = null;
        onWaveEnd?.Invoke();
    }

    private void PickNeuralActions(
        Phase phase,
        BossNeuralDDA.Decision decision,
        List<BossAttack> selectedHeads,
        List<int> selectedAttacks)
    {
        BossAttack[] available = { boss.mops, boss.chih, boss.bul };
        bool[] enabled = { boss.mopsAttacksEnabled, boss.chihAttacksEnabled, boss.bulAttacksEnabled };
        List<HeadCandidate> candidates = new List<HeadCandidate>();

        for (int head = 0; head < 3; head++)
        {
            if (available[head] == null || !enabled[head])
            {
                decision.TrainGroups[head] = false;
                decision.Actions[head] = 0;
                continue;
            }

            int action = decision.Actions[head];
            if (action > 0)
            {
                float confidence = decision.Probabilities[head][action] -
                    decision.Probabilities[head][0];
                candidates.Add(new HeadCandidate { headIndex = head, confidence = confidence });
            }
        }

        // Лимит голов — жёсткое правило игрового баланса. Сеть не может его нарушить.
        int maxHeads = Mathf.Clamp(phase.headsAtOnce, 1, 3);
        candidates.Sort((a, b) => b.confidence.CompareTo(a.confidence));

        for (int i = maxHeads; i < candidates.Count; i++)
        {
            int rejectedHead = candidates[i].headIndex;
            decision.TrainGroups[rejectedHead] = false;
            decision.Actions[rejectedHead] = 0;
        }

        int chosenCount = Mathf.Min(maxHeads, candidates.Count);
        for (int i = 0; i < chosenCount; i++)
        {
            int head = candidates[i].headIndex;
            selectedHeads.Add(available[head]);
            selectedAttacks.Add(decision.Actions[head] - 1);
        }

        // Не допускаем пустую волну: если сеть пока выбрала все головы выключенными,
        // запускаем наиболее вероятную доступную атаку. Это защитное действие не обучается.
        if (selectedHeads.Count == 0)
        {
            int bestHead = -1;
            float bestAttackProbability = -1f;
            int bestAction = 1;

            for (int head = 0; head < 3; head++)
            {
                if (available[head] == null || !enabled[head]) continue;

                for (int action = 1; action <= 3; action++)
                {
                    float probability = decision.Probabilities[head][action];
                    if (probability <= bestAttackProbability) continue;

                    bestAttackProbability = probability;
                    bestHead = head;
                    bestAction = action;
                }
            }

            if (bestHead >= 0)
            {
                decision.TrainGroups[bestHead] = false;
                decision.Actions[bestHead] = bestAction;
                selectedHeads.Add(available[bestHead]);
                selectedAttacks.Add(bestAction - 1);
            }
        }
    }

    private void PickFixedActions(
        Phase phase,
        List<BossAttack> selectedHeads,
        List<int> selectedAttacks)
    {
        BossAttack[] available = { boss.mops, boss.chih, boss.bul };
        bool[] enabled = { boss.mopsAttacksEnabled, boss.chihAttacksEnabled, boss.bulAttacksEnabled };
        int maxHeads = Mathf.Clamp(phase.headsAtOnce, 1, 3);

        for (int head = 0; head < 3 && selectedHeads.Count < maxHeads; head++)
        {
            if (available[head] == null || !enabled[head]) continue;

            selectedHeads.Add(available[head]);
            selectedAttacks.Add((completedWaves + head) % BossAttack.AttackCount);
        }
    }

    private float GetNeuralPauseMultiplier(BossNeuralDDA.Decision decision)
    {
        if (decision == null || decision.Actions == null || decision.Actions.Length < 4)
            return 1f;

        switch (decision.Actions[3])
        {
            case 0: return 0.80f;
            case 2: return 1.25f;
            default: return 1f;
        }
    }

    private float GetNeuralWaveTimeout(Phase phase, BossNeuralDDA.Decision decision)
    {
        float multiplier = 1f;
        if (decision != null && decision.Actions != null && decision.Actions.Length > 4)
        {
            switch (decision.Actions[4])
            {
                case 0: multiplier = 0.80f; break;
                case 2: multiplier = 1.20f; break;
            }
        }

        return Mathf.Clamp(phase.waveTimeout * multiplier, 5f, 60f);
    }

    private float CalculateWaveReward(PlayerCombatProfile profile)
    {
        float maxPlayerHealth = boss != null && boss.PlayerHp != null
            ? Mathf.Max(1f, boss.PlayerHp.MaxHealth)
            : 100f;

        float duration = Mathf.Max(1f, sampleDuration);
        float targetDamage = maxPlayerHealth * targetPlayerDamagePerWave * (duration / 20f);
        targetDamage = Mathf.Clamp(targetDamage, maxPlayerHealth * 0.04f, maxPlayerHealth * 0.30f);

        // Близкий к целевому урон означает подходящую сложность.
        // Слишком лёгкая и слишком тяжёлая волны получают меньшую оценку.
        float pressureError = Mathf.Abs(damageTaken - targetDamage) /
            Mathf.Max(targetDamage, maxPlayerHealth * 0.05f);
        float pressureQuality = Mathf.Clamp(1f - 2f * pressureError, -1f, 1f);

        float expectedBossDamage = Mathf.Max(
            1f,
            boss != null ? boss.MaxHealth * targetBossDamagePerWave * (duration / 20f) : 1f);
        float bossProgress = Mathf.Clamp01(
            profile.damageToBoss / expectedBossDamage);

        // Выживание остаётся важным: нейросети невыгодно постоянно убивать игрока.
        float survival = Mathf.Clamp(profile.healthRatio * 2f - 1f, -1f, 1f);

        return Mathf.Clamp(
            pressureQuality * 0.55f + bossProgress * 0.25f + survival * 0.20f,
            -1f,
            1f);
    }

    private void BeginPlayerSample()
    {
        if (boss == null) return;
        boss.CachePlayer();

        sampleDuration = 0f;
        movingDuration = 0f;
        invincibilityDuration = 0f;
        totalDistance = 0f;
        damageTaken = 0f;
        shotsPressed = 0;
        parryAttempts = 0;

        previousPlayerHealth = boss.PlayerHp != null ? boss.PlayerHp.CurrentHealth : 0f;
        previousBossHealth = boss.CurrentHealth;
        previousPlayerPosition = boss.PlayerRb != null
            ? boss.PlayerRb.position
            : boss.Player != null ? (Vector2)boss.Player.position : Vector2.zero;

        trackedParry = boss.Player != null
            ? boss.Player.GetComponentInChildren<Parry>(true)
            : null;
        trackedEffects = boss.Player != null
            ? boss.Player.GetComponent<PlayerEffects>()
            : null;
        parryCountAtWaveStart = trackedParry != null
            ? trackedParry.SuccessfulParryCount
            : 0;

        isCollectingPlayerData = true;
    }

    private void SamplePlayerCombat()
    {
        if (boss == null || boss.Player == null) return;

        float deltaTime = Time.deltaTime;
        if (deltaTime <= 0f) return;

        sampleDuration += deltaTime;

        InputManager input = InputManager.instance;
        if (input != null)
        {
            if (input.PlayerMovement.sqrMagnitude > 0.04f)
                movingDuration += deltaTime;
            if (input.ShootInput)
                shotsPressed++;
            if (input.ParryInput)
                parryAttempts++;
        }

        if (trackedEffects != null && trackedEffects.IsInvincible)
            invincibilityDuration += deltaTime;

        Vector2 currentPosition = boss.PlayerRb != null
            ? boss.PlayerRb.position
            : (Vector2)boss.Player.position;
        totalDistance += Vector2.Distance(previousPlayerPosition, currentPosition);
        previousPlayerPosition = currentPosition;

        if (boss.PlayerHp != null)
        {
            float currentHealth = boss.PlayerHp.CurrentHealth;
            if (currentHealth < previousPlayerHealth)
                damageTaken += previousPlayerHealth - currentHealth;
            previousPlayerHealth = currentHealth;
        }
    }

    private void EndPlayerSample()
    {
        isCollectingPlayerData = false;

        float duration = Mathf.Max(0.1f, sampleDuration);
        float movementRatio = Mathf.Clamp01(movingDuration / duration);
        float movementSpeed = totalDistance / duration;
        float shootingIntensity = Mathf.Clamp01(shotsPressed / Mathf.Max(1f, duration * 0.55f));
        float invincibilityRatio = Mathf.Clamp01(invincibilityDuration / duration);
        float healthRatio = 1f;

        if (boss != null && boss.PlayerHp != null && boss.PlayerHp.MaxHealth > 0f)
            healthRatio = Mathf.Clamp01(boss.PlayerHp.CurrentHealth / boss.PlayerHp.MaxHealth);

        int successfulParries = trackedParry != null
            ? Mathf.Max(0, trackedParry.SuccessfulParryCount - parryCountAtWaveStart)
            : 0;
        float parryUsage = Mathf.Clamp01(parryAttempts / Mathf.Max(1f, duration * 0.22f));
        float parryAccuracy = parryAttempts > 0
            ? Mathf.Clamp01(successfulParries / (float)parryAttempts)
            : 0.25f;

        float maxHealth = boss != null && boss.PlayerHp != null
            ? Mathf.Max(1f, boss.PlayerHp.MaxHealth)
            : 100f;
        float damageRatio = Mathf.Clamp01(damageTaken / maxHealth);
        float damageDealtToBoss = boss != null
            ? Mathf.Max(0f, previousBossHealth - boss.CurrentHealth)
            : 0f;

        float expectedBossDamage = boss != null
            ? Mathf.Max(1f, boss.MaxHealth * targetBossDamagePerWave * (duration / 20f))
            : 1f;
        float damageOutputSkill = Mathf.Clamp01(damageDealtToBoss / expectedBossDamage);
        float survival = 1f - Mathf.Clamp01(damageTaken / Mathf.Max(1f, maxHealth * 0.40f));
        float mobilitySkill = Mathf.Clamp01(
            movementRatio * 0.72f + Mathf.Clamp01(movementSpeed / 2.4f) * 0.28f);
        float defenseSkill = parryAttempts > 0
            ? Mathf.Clamp01(parryAccuracy * 0.70f + parryUsage * 0.30f)
            : 0.30f;
        float offenseSkill = Mathf.Clamp01(
            shootingIntensity * 0.35f + damageOutputSkill * 0.65f);

        float skill = Mathf.Clamp01(
            mobilitySkill * 0.27f +
            defenseSkill * 0.25f +
            survival * 0.30f +
            offenseSkill * 0.18f);

        string style;
        if (parryUsage >= 0.16f && (parryAccuracy >= 0.30f || invincibilityRatio >= 0.14f))
            style = "Парирование / защита";
        else if (movementRatio >= 0.48f && movementSpeed >= 0.75f)
            style = "Постоянное движение";
        else if (movementRatio <= 0.25f && shootingIntensity >= 0.20f)
            style = "Агрессивная стойка";
        else if (shootingIntensity >= 0.48f)
            style = "Агрессивный";
        else if (invincibilityRatio >= 0.14f)
            style = "Оборонительный";
        else
            style = "Сбалансированный";

        lastProfile = new PlayerCombatProfile
        {
            healthRatio = healthRatio,
            movementRatio = movementRatio,
            movementSpeed = movementSpeed,
            shootingIntensity = shootingIntensity,
            parryUsage = parryUsage,
            parryAccuracy = parryAccuracy,
            invincibilityRatio = invincibilityRatio,
            damageRatio = damageRatio,
            damageToBoss = damageDealtToBoss,
            skill = skill,
            style = style
        };

        if (logAdaptiveDecisions)
        {
            Debug.Log(
                "Boss DDA: стиль игрока — " + style +
                "; HP — " + healthRatio.ToString("P0", CultureInfo.InvariantCulture) +
                "; навык — " + skill.ToString("P0", CultureInfo.InvariantCulture) +
                "; движение — " + movementRatio.ToString("P0", CultureInfo.InvariantCulture) +
                "; успешность парирования — " + parryAccuracy.ToString("P0", CultureInfo.InvariantCulture) +
                "; получено урона — " + damageTaken.ToString("0.0", CultureInfo.InvariantCulture) +
                "; нанесено боссу — " + damageDealtToBoss.ToString("0.0", CultureInfo.InvariantCulture));
        }
    }

    private void AppendExperimentMetrics(
        List<BossAttack> heads,
        List<int> selectedAttacks,
        PlayerCombatProfile profile,
        BossNeuralDDA.Decision decision,
        float reward)
    {
        try
        {
            string directory = Path.GetDirectoryName(metricsPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            bool writeHeader = !File.Exists(metricsPath) || new FileInfo(metricsPath).Length == 0;
            using (StreamWriter writer = new StreamWriter(metricsPath, true))
            {
                if (writeHeader)
                {
                    writer.WriteLine(
                        "wave,mode,player_hp,movement,shooting,parry_accuracy,player_damage,boss_damage," +
                        "wave_seconds,reward,nn_updates,mops_action,chih_action,bul_action,pause_choice,timeout_choice");
                }

                int[] actions = { -1, -1, -1 };
                for (int i = 0; i < heads.Count; i++)
                    actions[HeadIndex(heads[i])] = selectedAttacks[i];

                writer.WriteLine(string.Join(",",
                    (completedWaves + 1).ToString(CultureInfo.InvariantCulture),
                    "neural",
                    profile.healthRatio.ToString("0.000", CultureInfo.InvariantCulture),
                    profile.movementRatio.ToString("0.000", CultureInfo.InvariantCulture),
                    profile.shootingIntensity.ToString("0.000", CultureInfo.InvariantCulture),
                    profile.parryAccuracy.ToString("0.000", CultureInfo.InvariantCulture),
                    damageTaken.ToString("0.000", CultureInfo.InvariantCulture),
                    profile.damageToBoss.ToString("0.000", CultureInfo.InvariantCulture),
                    sampleDuration.ToString("0.000", CultureInfo.InvariantCulture),
                    reward.ToString("0.000", CultureInfo.InvariantCulture),
                    neuralModel != null ? neuralModel.UpdateCount.ToString(CultureInfo.InvariantCulture) : "0",
                    actions[0].ToString(CultureInfo.InvariantCulture),
                    actions[1].ToString(CultureInfo.InvariantCulture),
                    actions[2].ToString(CultureInfo.InvariantCulture),
                    decision.Actions[3].ToString(CultureInfo.InvariantCulture),
                    decision.Actions[4].ToString(CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("Boss Neural DDA: не удалось записать CSV статистику. " + exception.Message);
        }
    }

    private void SaveNeuralModel()
    {
        if (neuralModel != null && !string.IsNullOrEmpty(modelPath))
            neuralModel.Save(modelPath);
    }

    private float GetBossHealthRatio()
    {
        if (boss == null || boss.MaxHealth <= 0f) return 1f;
        return Mathf.Clamp01(boss.CurrentHealth / boss.MaxHealth);
    }

    private string BuildDecisionLog(
        List<BossAttack> heads,
        List<int> selectedAttacks,
        PlayerCombatProfile profile,
        Phase phase,
        BossNeuralDDA.Decision decision)
    {
        List<string> comboParts = new List<string>();
        for (int i = 0; i < heads.Count; i++)
        {
            int head = HeadIndex(heads[i]);
            string headName = head == 0 ? "Мопс" : head == 1 ? "Чих" : "Бул";
            comboParts.Add(headName + " — " + GetAttackName(head, selectedAttacks[i]));
        }

        string mode = decision != null ? "нейросеть" : "фиксированный режим";
        return "Boss DDA (" + mode + "): фаза «" + phase.name + "», стиль «" +
            profile.style + "», навык " + profile.skill.ToString("P0", CultureInfo.InvariantCulture) +
            "; комбинация: " + string.Join(" + ", comboParts) + ".";
    }

    private string GetAttackName(int head, int attack)
    {
        if (head == 0)
        {
            string[] names = { "Порывы", "Торнадо", "Ударная волна" };
            return names[Mathf.Clamp(attack, 0, names.Length - 1)];
        }

        if (head == 1)
        {
            string[] names = { "Полы огня", "Метеоры", "Огненный луч" };
            return names[Mathf.Clamp(attack, 0, names.Length - 1)];
        }

        string[] portalNames = { "Одиночный портал", "Веерный залп", "Спираль" };
        return portalNames[Mathf.Clamp(attack, 0, portalNames.Length - 1)];
    }

    private int HeadIndex(BossAttack attack)
    {
        if (attack == boss.mops) return 0;
        if (attack == boss.chih) return 1;
        return 2;
    }

    private bool AnyRunning(List<BossAttack> heads)
    {
        for (int i = 0; i < heads.Count; i++)
            if (heads[i] != null && heads[i].isRunning)
                return true;
        return false;
    }

    private void OnApplicationQuit()
    {
        SaveNeuralModel();
    }

    private void OnDisable()
    {
        SaveNeuralModel();
    }
}