using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

// Тактический директор босса: выбирает совместимые комбинации голов и атак,
// учитывая стиль игрока, его здоровье и эффективность в бою.
public class BossBehaviourManager : MonoBehaviour
{
    [System.Serializable]
    public class Phase
    {
        public string name = "Фаза";
        public float hpFrom = 0f;
        [Range(0f, 1f)] public float oldAttackChance = 0.5f;
        [Range(1, 3)] public int headsAtOnce = 2;
        public float pauseBetweenWaves = 1.5f;
        public float waveTimeout = 26f;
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

    private enum TacticalPattern
    {
        Balanced,
        PunishStationary,
        CounterKiting,
        AntiParry,
        CounterAggression
    }

    [SerializeField] private Boss boss;
    [SerializeField] private List<Phase> phases = new List<Phase>();
    [SerializeField] private bool autoStart;

    [Header("Анимации ярости")]
    [SerializeField] private Animator additionalEffectsAnimator;
    [SerializeField] private bool driveRageAnimation = true;

    [Header("Адаптивная тактика")]
    [SerializeField] private bool adaptiveTacticsEnabled = true;
    [SerializeField, Range(0f, 1f)] private float highSkillThreshold = 0.68f;
    [SerializeField, Range(0f, 1f)] private float lowPlayerHealthThreshold = 0.30f;
    [SerializeField, Range(0f, 1f)] private float lowBossHealthThreshold = 0.25f;
    [SerializeField, Min(0.1f)] private float lowHealthPauseMultiplier = 1.30f;
    [SerializeField, Range(0.3f, 1.5f)] private float highSkillPauseMultiplier = 0.78f;
    [SerializeField, Range(0.5f, 1.5f)] private float lowHealthHeadCountMultiplier = 0.75f;
    [SerializeField, Range(0.5f, 1.5f)] private float highSkillHeadCountMultiplier = 1.25f;
    [SerializeField] private bool logAdaptiveDecisions = true;

    public UnityEvent onWaveStart;
    public UnityEvent onWaveEnd;

    private Coroutine loop;
    private readonly int[] lastAttack = new int[3] { -1, -1, -1 };
    private int previousMask = -1;
    private readonly Phase fallback = new Phase();
    private PlayerCombatProfile lastProfile = new PlayerCombatProfile();

    // Статистика собирается только во время волн, чтобы меню и паузы
    // не искажали оценку поведения игрока.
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

    private void Reset()
    {
        phases = new List<Phase>
        {
            new Phase { name = "Обычная", hpFrom = 70f, oldAttackChance = 0.6f,  headsAtOnce = 2, pauseBetweenWaves = 1.8f, waveTimeout = 26f },
            new Phase { name = "Средняя", hpFrom = 40f, oldAttackChance = 0.4f,  headsAtOnce = 2, pauseBetweenWaves = 1.4f, waveTimeout = 26f },
            new Phase { name = "Злая",    hpFrom = 15f, oldAttackChance = 0.25f, headsAtOnce = 2, pauseBetweenWaves = 1.1f, waveTimeout = 26f },
            new Phase { name = "Ярость",  hpFrom = 0f,  oldAttackChance = 0.15f, headsAtOnce = 3, pauseBetweenWaves = 0.8f, waveTimeout = 26f }
        };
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

    [ContextMenu("Тест — Запустить бой")]
    public void StartBattle()
    {
        if (loop != null) return;
        if (boss == null) boss = Boss.Instance;
        if (boss == null) { Debug.LogWarning("BossBehaviourManager: не назначен Boss"); return; }
        boss.CachePlayer();
        loop = StartCoroutine(BattleLoop());
    }

    [ContextMenu("Тест — Остановить всё")]
    public void StopBattle()
    {
        StopAllCoroutines();
        loop = null;
        isCollectingPlayerData = false;
        if (boss == null) boss = Boss.Instance;
        if (boss == null) return;
        if (boss.mops != null) boss.mops.Stop();
        if (boss.chih != null) boss.chih.Stop();
        if (boss.bul != null) boss.bul.Stop();
    }

    private IEnumerator BattleLoop()
    {
        while (boss != null && boss.CurrentHealth > 0f)
        {
            Phase phase = CurrentPhase();
            PlayerCombatProfile profile = CurrentPlayerProfile();
            int desiredHeads = GetDesiredHeadCount(phase, profile);
            List<BossAttack> heads = PickHeads(desiredHeads, profile);

            if (heads.Count == 0)
            {
                // Если все головы отключены, ничего не запускаем.
                yield return new WaitForSeconds(0.5f);
                continue;
            }

            BeginPlayerSample();

            int[] selectedAttacks = new int[heads.Count];
            for (int i = 0; i < heads.Count; i++)
            {
                selectedAttacks[i] = PickAttack(heads[i], phase, profile);
                heads[i].Cast(selectedAttacks[i]);
            }

            if (logAdaptiveDecisions)
                Debug.Log(BuildDecisionLog(heads, selectedAttacks, profile, phase));

            onWaveStart?.Invoke();
            yield return new WaitForSeconds(1f);

            float t = 0f;
            float effectiveTimeout = GetEffectiveWaveTimeout(phase, profile);
            while (t < effectiveTimeout && AnyRunning(heads))
            {
                t += Time.deltaTime;
                yield return null;
            }

            for (int i = 0; i < heads.Count; i++)
                if (heads[i].isRunning) heads[i].Stop();

            EndPlayerSample();
            onWaveEnd?.Invoke();

            float pause = GetEffectivePause(phase, lastProfile);
            yield return new WaitForSeconds(pause);
        }

        isCollectingPlayerData = false;
        loop = null;
    }

    private Phase CurrentPhase()
    {
        float hp = boss.MaxHealth > 0f ? 100f * boss.CurrentHealth / boss.MaxHealth : 0f;
        Phase best = null;

        for (int i = 0; i < phases.Count; i++)
        {
            Phase p = phases[i];
            if (p == null) continue;
            if (hp >= p.hpFrom && (best == null || p.hpFrom > best.hpFrom))
                best = p;
        }

        return best ?? fallback;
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

    private int GetDesiredHeadCount(Phase phase, PlayerCombatProfile profile)
    {
        int count = phase.headsAtOnce;
        if (!adaptiveTacticsEnabled) return Mathf.Clamp(count, 1, 3);

        float playerHealth = profile.healthRatio;
        float bossHealth = GetBossHealthRatio();

        // При критически низком HP игрока босс не накладывает все головы друг на друга.
        if (playerHealth <= lowPlayerHealthThreshold)
            count = Mathf.Max(1, count - 1);
        else if (profile.skill >= highSkillThreshold && playerHealth >= 0.55f)
            count = Mathf.CeilToInt(count * highSkillHeadCountMultiplier);

        // На последнем отрезке HP босса он может усилить связки,
        // но только если игрок не находится на грани поражения.
        if (bossHealth <= lowBossHealthThreshold &&
            profile.skill >= 0.55f &&
            playerHealth > lowPlayerHealthThreshold + 0.12f)
            count = Mathf.Min(3, count + 1);

        return Mathf.Clamp(count, 1, GetEnabledHeadCount());
    }

    private int GetEnabledHeadCount()
    {
        int count = 0;
        if (boss.mops != null && boss.mopsAttacksEnabled) count++;
        if (boss.chih != null && boss.chihAttacksEnabled) count++;
        if (boss.bul != null && boss.bulAttacksEnabled) count++;
        return Mathf.Max(1, count);
    }

    private List<BossAttack> PickHeads(int count, PlayerCombatProfile profile)
    {
        List<BossAttack> all = new List<BossAttack>();
        if (boss.mops != null && boss.mopsAttacksEnabled) all.Add(boss.mops);
        if (boss.chih != null && boss.chihAttacksEnabled) all.Add(boss.chih);
        if (boss.bul != null && boss.bulAttacksEnabled) all.Add(boss.bul);

        List<BossAttack> picked = new List<BossAttack>();
        if (all.Count == 0) return picked;

        count = Mathf.Clamp(count, 1, all.Count);
        TacticalPattern pattern = DeterminePattern(profile);

        for (int attempt = 0; attempt < 10; attempt++)
        {
            picked.Clear();
            List<BossAttack> pool = new List<BossAttack>(all);

            for (int i = 0; i < count; i++)
            {
                float[] weights = new float[pool.Count];
                for (int j = 0; j < pool.Count; j++)
                    weights[j] = GetHeadWeight(pool[j], profile, pattern);

                int selected = ChooseWeighted(weights);
                picked.Add(pool[selected]);
                pool.RemoveAt(selected);
            }

            int mask = 0;
            for (int i = 0; i < picked.Count; i++)
                mask |= 1 << HeadIndex(picked[i]);

            if (mask != previousMask || all.Count <= count)
            {
                previousMask = mask;
                break;
            }
        }

        return picked;
    }

    private float GetHeadWeight(BossAttack head, PlayerCombatProfile profile, TacticalPattern pattern)
    {
        float weight = 1f;
        int index = HeadIndex(head);

        switch (pattern)
        {
            case TacticalPattern.PunishStationary:
                if (index == 1 || index == 2) weight = 1.45f;
                else weight = 0.85f;
                break;

            case TacticalPattern.CounterKiting:
                if (index == 0 || index == 1) weight = 1.35f;
                break;

            case TacticalPattern.AntiParry:
                weight = index == 2 ? 0.35f : 1.45f;
                break;

            case TacticalPattern.CounterAggression:
                if (index == 0 || index == 2) weight = 1.25f;
                break;
        }

        if (profile.healthRatio <= lowPlayerHealthThreshold && index == 2)
            weight *= 0.9f;

        return Mathf.Max(0.05f, weight);
    }

    private int PickAttack(BossAttack head, Phase phase, PlayerCombatProfile profile)
    {
        int index = HeadIndex(head);
        float oldChance = Mathf.Clamp01(phase.oldAttackChance);
        float alternateWeight = Mathf.Max(0.05f, (1f - oldChance) * 1.5f);
        float[] weights =
        {
            Mathf.Max(0.05f, oldChance * 3f),
            alternateWeight,
            alternateWeight
        };

        if (adaptiveTacticsEnabled)
        {
            ApplyComboBias(weights, head, DeterminePattern(profile));

            // Чем ближе финал, тем охотнее босс использует сложные варианты атак.
            if (GetBossHealthRatio() <= lowBossHealthThreshold)
                weights[2] *= 1.25f;

            // Босс не повторяет один и тот же приём одной головой две волны подряд.
            if (lastAttack[index] >= 0)
                weights[lastAttack[index]] *= 0.18f;
        }

        int selected = ChooseWeighted(weights);
        lastAttack[index] = selected;
        return selected;
    }

    private void ApplyComboBias(float[] weights, BossAttack head, TacticalPattern pattern)
    {
        int index = HeadIndex(head);

        // Комбинации подобраны так, чтобы атаки разных голов дополняли друг друга.
        // Мопс: 0 порывы, 1 торнадо, 2 ударная волна.
        // Чих: 0 полы огня, 1 метеоры, 2 луч.
        // Бул: 0 одиночный портал, 1 веерный залп, 2 спираль.

        switch (pattern)
        {
            case TacticalPattern.PunishStationary:
                if (index == 0) { weights[0] *= 1.25f; weights[2] *= 1.15f; }
                if (index == 1) { weights[1] *= 2.15f; weights[2] *= 1.55f; }
                if (index == 2) { weights[0] *= 1.85f; weights[1] *= 1.25f; }
                break;

            case TacticalPattern.CounterKiting:
                if (index == 0) { weights[1] *= 1.8f; weights[2] *= 1.75f; }
                if (index == 1) { weights[0] *= 1.9f; weights[2] *= 1.35f; }
                if (index == 2) { weights[1] *= 1.25f; weights[2] *= 1.9f; }
                break;

            case TacticalPattern.AntiParry:
                if (index == 0) { weights[1] *= 1.7f; weights[2] *= 1.75f; }
                if (index == 1) { weights[0] *= 2.2f; weights[1] *= 0.75f; }
                if (index == 2) { weights[0] *= 0.75f; weights[1] *= 0.7f; weights[2] *= 0.8f; }
                break;

            case TacticalPattern.CounterAggression:
                if (index == 0) { weights[0] *= 1.65f; weights[1] *= 1.2f; }
                if (index == 1) { weights[2] *= 1.8f; weights[1] *= 1.35f; }
                if (index == 2) { weights[1] *= 1.8f; weights[2] *= 1.3f; }
                break;
        }
    }

    private TacticalPattern DeterminePattern(PlayerCombatProfile profile)
    {
        if (profile.parryUsage >= 0.16f && profile.parryAccuracy >= 0.30f)
            return TacticalPattern.AntiParry;

        if (profile.movementRatio >= 0.48f && profile.movementSpeed >= 0.75f)
            return TacticalPattern.CounterKiting;

        if (profile.movementRatio <= 0.25f && profile.shootingIntensity >= 0.20f)
            return TacticalPattern.PunishStationary;

        if (profile.shootingIntensity >= 0.48f && profile.skill >= 0.48f)
            return TacticalPattern.CounterAggression;

        return TacticalPattern.Balanced;
    }

    private float GetEffectivePause(Phase phase, PlayerCombatProfile profile)
    {
        if (!adaptiveTacticsEnabled)
            return Mathf.Max(0.2f, phase.pauseBetweenWaves);

        float pause = phase.pauseBetweenWaves;
        pause *= Mathf.Lerp(1.12f, highSkillPauseMultiplier, profile.skill);

        if (profile.healthRatio <= lowPlayerHealthThreshold)
            pause *= lowHealthPauseMultiplier;

        if (GetBossHealthRatio() <= lowBossHealthThreshold && profile.skill >= highSkillThreshold)
            pause *= 0.88f;

        return Mathf.Max(0.2f, pause);
    }

    private float GetEffectiveWaveTimeout(Phase phase, PlayerCombatProfile profile)
    {
        if (!adaptiveTacticsEnabled)
            return Mathf.Max(1f, phase.waveTimeout);

        float timeout = phase.waveTimeout * Mathf.Lerp(1.05f, 0.96f, profile.skill);
        if (profile.healthRatio <= lowPlayerHealthThreshold)
            timeout *= 1.05f;
        return Mathf.Max(1f, timeout);
    }

    private float GetBossHealthRatio()
    {
        if (boss == null || boss.MaxHealth <= 0f) return 1f;
        return Mathf.Clamp01(boss.CurrentHealth / boss.MaxHealth);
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

        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        sampleDuration += dt;

        InputManager input = InputManager.instance;
        if (input != null)
        {
            if (input.PlayerMovement.sqrMagnitude > 0.04f)
                movingDuration += dt;
            if (input.ShootInput)
                shotsPressed++;
            if (input.ParryInput)
                parryAttempts++;
        }

        if (trackedEffects != null && trackedEffects.IsInvincible)
            invincibilityDuration += dt;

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
            ? Mathf.Max(1f, boss.MaxHealth * 0.12f * (duration / 20f))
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
                $"Boss AI: стиль игрока — {style}; HP — {healthRatio:P0}; " +
                $"эффективность — {skill:P0}; движение — {movementRatio:P0}; " +
                $"успешность парирования — {parryAccuracy:P0}; " +
                $"получено урона — {damageTaken:0.0}; нанесено боссу — {damageDealtToBoss:0.0}.");
        }
    }

    private string BuildDecisionLog(
        List<BossAttack> heads,
        int[] selectedAttacks,
        PlayerCombatProfile profile,
        Phase phase)
    {
        List<string> comboParts = new List<string>();
        for (int i = 0; i < heads.Count; i++)
        {
            int head = HeadIndex(heads[i]);
            string headName = head == 0 ? "Мопс" : head == 1 ? "Чих" : "Бул";
            string attackName = GetAttackName(head, selectedAttacks[i]);
            comboParts.Add(headName + " — " + attackName);
        }

        return $"Boss AI: фаза «{phase.name}», стиль «{profile.style}», " +
            $"навык {profile.skill:P0}; комбинация: {string.Join(" + ", comboParts)}.";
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

    private int ChooseWeighted(float[] weights)
    {
        float total = 0f;
        for (int i = 0; i < weights.Length; i++)
            total += Mathf.Max(0f, weights[i]);

        if (total <= 0.0001f)
            return Random.Range(0, Mathf.Max(1, weights.Length));

        float value = Random.value * total;
        for (int i = 0; i < weights.Length; i++)
        {
            value -= Mathf.Max(0f, weights[i]);
            if (value <= 0f) return i;
        }

        return weights.Length - 1;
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
            if (heads[i] != null && heads[i].isRunning) return true;
        return false;
    }
}