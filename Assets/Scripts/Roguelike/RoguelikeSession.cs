using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

[System.Serializable]
public class RoguelikeMerchantTextures
{
    public Texture2D panelBackground;
    public Texture2D vendorPanelBackground;
    public Sprite merchantPortrait;
    public Texture2D closeButton;
    public Texture2D itemSlotBackground;
    public Texture2D itemSlotSelectedBackground;
    public Texture2D itemSlotSoldBackground;
    public Texture2D itemDescriptionBackground;
    public Texture2D itemBuyButton;
    public Sprite currencyIcon;
    public Texture2D upgradeRowBackground;
    public Texture2D upgradePlusButton;
    public Texture2D upgradeMinusButton;
    public Texture2D upgradeLevelFilled;
    public Texture2D upgradeLevelEmpty;
}

/// <summary>
/// Controls the lobby, selected floor, current room and transitions between generated rooms.
/// Room graph generation and room decoration live in their own files.
/// </summary>
public class RoguelikeSession : MonoBehaviour
{
    public static RoguelikeSession Instance { get; private set; }

    [Header("Lobby")]
    [SerializeField] private string lobbyEnvironmentName = "Library Environment";
    [SerializeField] private Vector2 lobbyPlayerPosition = new Vector2(0f, -3f);

    [Header("Параметры запуска рогалика")]
    [Tooltip("Этаж, с которого начинается запуск сцены. Настройка инспектора обходит проверку открытых этажей.")]
    [SerializeField, Range(1, 3)] private int startingFloor = 1;
    [Tooltip("Показывать миникарту во время прохождения.")]
    [SerializeField] private bool showMiniMap = true;

    [Header("Звуки рогалика")]
    [Tooltip("Этот звук также используется при поднятии грибочков.")]
    [SerializeField] private AudioClip itemPickupSound;
    [Tooltip("Фоновая музыка/эмбиент. Проигрывается по кругу, пока игрок находится в рогалике.")]
    [SerializeField] private AudioClip ambientSound;
    [Tooltip("Атака призрака вблизи.")]
    [SerializeField] private AudioClip ghostMeleeAttackSound;
    [Tooltip("Дальняя атака призрака.")]
    [SerializeField] private AudioClip ghostRangedAttackSound;
    [Tooltip("Случайные звуки призраков. Каждый призрак выбирает один из них примерно раз в 10 секунд.")]
    [SerializeField] private AudioClip[] ghostVoiceSounds = new AudioClip[0];
    [Tooltip("Звук горения, когда игрок впервые заходит на огненные клетки атаки минибосса.")]
    [SerializeField] private AudioClip groundFireStepSound;
    [Tooltip("Звук удара минибосса по полу.")]
    [SerializeField] private AudioClip miniBossGroundSlamSound;
    [Tooltip("Звук открытия сундука.")]
    [SerializeField] private AudioClip chestOpenSound;
    [Tooltip("Звук закрытия двери при переходе в другую комнату.")]
    [SerializeField] private AudioClip doorCloseSound;
    [Tooltip("Звук открытия двери после зачистки комнаты.")]
    [SerializeField] private AudioClip doorOpenSound;
    [Tooltip("Звук перехода на следующий этаж.")]
    [SerializeField] private AudioClip floorTransitionSound;
    [SerializeField, Range(0f, 1f)] private float ambientVolume = 0.35f;
    [SerializeField, Range(0f, 1f)] private float soundEffectsVolume = 0.85f;

    [Header("Звуки торговца")]
    [SerializeField] private AudioClip merchantOpenSound;
    [SerializeField] private AudioClip merchantCloseSound;
    [SerializeField] private AudioClip merchantButtonSound;
    [SerializeField] private AudioClip merchantUpgradeSound;
    [SerializeField] private AudioClip merchantPurchaseSound;
    [SerializeField] private AudioClip merchantSoldOutSound;

    [Header("Предметы рогалика")]
    [Tooltip("Предметы из Assets/Prefabs/Item. Используются для выпадения, сундуков и ассортимента торговца.")]
    [SerializeField] private Item[] availableItems = new Item[0];

    [Header("Merchant UI Textures")]
    [SerializeField] private RoguelikeMerchantTextures merchantTextures =
        new RoguelikeMerchantTextures();

    [Header("Нейросетевая DDA рогалика")]
    [SerializeField] private bool neuralDDAEnabled = true;
    [SerializeField] private bool onlineTrainingEnabled = true;
    [SerializeField, Range(0.25f, 3f)] private float neuralTemperature = 1.15f;
    [SerializeField, Range(0.0001f, 0.05f)] private float neuralLearningRate = 0.0025f;
    [SerializeField, Range(0.01f, 0.5f)] private float rewardBaselineSmoothing = 0.08f;
    [SerializeField] private int neuralRandomSeed = 130;
    [SerializeField, Range(0.02f, 0.4f)] private float targetPlayerDamagePerRoom = 0.12f;
    [SerializeField] private bool logNeuralDda = true;
    [SerializeField] private bool writeNeuralMetricsCsv = true;

    public RoguelikeMerchantTextures MerchantTextures => merchantTextures;

    private PlayerController playerController;
    private PlayerHealth playerHealth;
    private PlayerMana playerMana;
    private Rigidbody2D playerBody;
    private GameObject lobbyEnvironment;
    private GameObject dungeonRoot;
    private Transform roomContentRoot;
    private Transform environmentRoot;
    private Transform enemiesRoot;
    private Transform pickupsRoot;
    private Transform projectilesRoot;
    private Transform effectsRoot;
    private RoomGenerator roomGenerator;
    private RoguelikeFloorData currentFloor;
    private RoguelikeRoomData currentRoom;
    private int currentRoomIndex;
    private int enemiesRemaining;
    private bool inLobby = true;
    private bool shopOpen;
    private bool deathScreenShown;
    private readonly Dictionary<int, Item[]> merchantOffersByFloorSeed =
        new Dictionary<int, Item[]>();
    private RoguelikeMerchant activeMerchant;
    private readonly List<WorldPlaceholder> worldPlaceholders = new List<WorldPlaceholder>();
    private GUIStyle minimapMarkerStyle;
    private GUIStyle mushroomCountStyle;
    private Item[] lootItems;
    private AudioSource ambientAudioSource;
    private AudioSource soundEffectsAudioSource;

    private AdaptiveDdaPolicy neuralDdaPolicy;
    private string neuralModelPath;
    private string neuralMetricsPath;
    private RoguelikeDifficultyProfile currentRoomDifficultyProfile;
    private bool hasCurrentRoomDifficultyProfile;
    private AdaptiveDdaPolicy.Decision activeRoomDecision;
    private float activeRoomStartedAt;
    private float activeRoomStartHealth;
    private float activeRoomDamageTaken;
    private float previousRoomSampleHealth;
    private int activeRoomSpawnedEnemies;
    private int lastRoomEnemyCount;
    private bool activeRoomTracked;
    private int completedCombatRooms;
    private float lastRoomReward;
    private float lastRoomDuration;
    private float lastRoomDamageRatio;
    private int nextChestBonusItems;

    private static readonly float[] FrameSourceX = new float[4];
    private static readonly float[] FrameSourceY = new float[4];
    private static readonly float[] FrameDestinationX = new float[4];
    private static readonly float[] FrameDestinationY = new float[4];

    private sealed class WorldPlaceholder
    {
        public Transform Target;
        public string Label;
    }
    private string hint = "Выберите один из трёх этажей";
    private float hintUntil;

    public bool InLobby => inLobby;
    public bool IsCurrentRoomCleared => currentRoom != null && currentRoom.IsCleared;
    public int CurrentFloor => currentFloor == null ? 0 : currentFloor.FloorNumber;
    public int EnemiesRemaining => enemiesRemaining;

    public RoguelikeDifficultyProfile GetCurrentDifficultyProfile()
    {
        if (hasCurrentRoomDifficultyProfile)
            return currentRoomDifficultyProfile;

        PlayerRunData runData = PlayerRunData.EnsureInstance();
        float maximumHealth = Mathf.Max(1f, runData.MaximumHealth);
        float currentHealth = playerHealth != null
            ? playerHealth.CurrentHealth
            : runData.LoadHealth(maximumHealth);
        float maximumMana = playerMana != null ? playerMana.MaxMana : 100f;
        float currentMana = playerMana != null
            ? playerMana.CurrentMana
            : runData.LoadMana(maximumMana);

        // Algorithmic mode is retained as a control condition for the study.
        if (!neuralDDAEnabled || neuralDdaPolicy == null ||
            currentRoom == null || currentRoom.IsCleared || currentRoom.IsStartRoom ||
            (currentRoom.Type != RoguelikeRoomType.Combat &&
             currentRoom.Type != RoguelikeRoomType.Stairs))
        {
            RoguelikeDifficultyProfile fallbackProfile = RoguelikeDifficultyDirector.Evaluate(
                currentHealth, maximumHealth, currentMana, maximumMana, runData);

            // The previous combat decision also controls the next chest's bonus item.
            if (neuralDDAEnabled && currentRoom != null &&
                currentRoom.Type == RoguelikeRoomType.Chest)
            {
                currentRoomDifficultyProfile = new RoguelikeDifficultyProfile(
                    fallbackProfile.EnemyCountMultiplier,
                    fallbackProfile.EnemyHealthMultiplier,
                    fallbackProfile.EnemyDamageMultiplier,
                    fallbackProfile.TrapCountMultiplier,
                    fallbackProfile.ItemDropChance,
                    fallbackProfile.MushroomDropMultiplier,
                    fallbackProfile.HealthRatio,
                    fallbackProfile.ManaRatio,
                    fallbackProfile.Challenge,
                    nextChestBonusItems);
            }
            else
            {
                currentRoomDifficultyProfile = fallbackProfile;
            }

            hasCurrentRoomDifficultyProfile = true;
            return currentRoomDifficultyProfile;
        }

        float healthRatio = Mathf.Clamp01(currentHealth / maximumHealth);
        float manaRatio = Mathf.Clamp01(currentMana / Mathf.Max(1f, maximumMana));
        float damagePower = Mathf.InverseLerp(7.5f, 32.5f, runData.StaffDamage);
        float vitalityPower = Mathf.InverseLerp(100f, 300f, runData.MaximumHealth);
        float defencePower = Mathf.InverseLerp(0f, 0.4f, runData.DamageReduction);
        float manaPower = Mathf.InverseLerp(15f, 40f, runData.ManaRegeneration);
        float buildPower = Mathf.Clamp01(
            damagePower * 0.50f + vitalityPower * 0.18f +
            defencePower * 0.20f + manaPower * 0.12f);
        float resourcePower = healthRatio * 0.70f + manaRatio * 0.30f;
        float challenge = Mathf.Clamp01(buildPower * 0.45f + resourcePower * 0.55f);

        float[] inputs =
        {
            healthRatio,
            manaRatio,
            damagePower,
            vitalityPower,
            defencePower,
            manaPower,
            Mathf.Clamp01((CurrentFloor - 1) / 2f),
            currentRoom.Type == RoguelikeRoomType.Stairs ? 1f : 0f,
            Mathf.Clamp01((lastRoomReward + 1f) * 0.5f),
            lastRoomDamageRatio,
            Mathf.Clamp01(lastRoomDuration / 90f),
            Mathf.Clamp01(completedCombatRooms / 30f),
            Mathf.Clamp01(lastRoomEnemyCount / 10f),
            Mathf.Clamp01(runData.Mushrooms / 150f),
            Mathf.Clamp01(runData.StaffDamage / 32.5f)
        };

        // Six three-choice groups + a binary chest-reward decision.
        AdaptiveDdaPolicy.Decision decision = neuralDdaPolicy.Decide(
            inputs, neuralTemperature);
        activeRoomDecision = decision;

        float enemyCount = SelectMultiplier(decision.Actions[0], 0.80f, 1f, 1.22f);
        float enemyHealth = SelectMultiplier(decision.Actions[1], 0.80f, 0.90f, 1.05f);
        float enemyDamage = SelectMultiplier(decision.Actions[2], 0.65f, 0.80f, 0.90f);
        float trapCount = SelectMultiplier(decision.Actions[3], 0.75f, 1f, 1.22f);
        float itemDropChance = SelectMultiplier(decision.Actions[4], 0.30f, 0.45f, 0.60f);
        float mushroomDrop = SelectMultiplier(decision.Actions[5], 0.95f, 1.15f, 1.35f);
        int bonusChestItems = decision.Actions[6] == 1 ? 1 : 0;
        nextChestBonusItems = bonusChestItems;

        currentRoomDifficultyProfile = new RoguelikeDifficultyProfile(
            enemyCount,
            enemyHealth,
            enemyDamage,
            trapCount,
            itemDropChance,
            mushroomDrop,
            healthRatio,
            manaRatio,
            challenge,
            bonusChestItems);
        hasCurrentRoomDifficultyProfile = true;

        if (logNeuralDda)
        {
            Debug.Log(
                "Roguelike Neural DDA: этаж " + CurrentFloor +
                ", комната " + currentRoom.Index +
                ", враги x" + enemyCount.ToString("0.00", CultureInfo.InvariantCulture) +
                ", HP врагов x" + enemyHealth.ToString("0.00", CultureInfo.InvariantCulture) +
                ", урон x" + enemyDamage.ToString("0.00", CultureInfo.InvariantCulture) +
                ", ловушки x" + trapCount.ToString("0.00", CultureInfo.InvariantCulture) +
                ", шанс предмета " + itemDropChance.ToString("P0", CultureInfo.InvariantCulture) +
                ", updates=" + neuralDdaPolicy.UpdateCount);
        }

        return currentRoomDifficultyProfile;
    }

    private static float SelectMultiplier(int action, float easy, float normal, float hard)
    {
        switch (Mathf.Clamp(action, 0, 2))
        {
            case 0: return easy;
            case 2: return hard;
            default: return normal;
        }
    }

    public static Transform ProjectileRoot =>
        Instance != null && !Instance.inLobby ? Instance.projectilesRoot : null;
    public RoguelikeRoomType CurrentRoomType =>
        currentRoom == null ? RoguelikeRoomType.Combat : currentRoom.Type;

    private void Awake()
    {
        Time.timeScale = 1f;
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }

        Instance = this;
        PlayerRunData.EnsureInstance();

        neuralModelPath = Path.Combine(Application.persistentDataPath,
            "RoguelikeDDA", "neural-model.json");
        neuralMetricsPath = Path.Combine(Application.persistentDataPath,
            "RoguelikeDDA", "room-metrics.csv");
        bool loaded;
        neuralDdaPolicy = AdaptiveDdaPolicy.LoadOrCreate(
            neuralModelPath, 15, new[] { 3, 3, 3, 3, 3, 3, 2 },
            neuralRandomSeed, out loaded);
        if (logNeuralDda)
        {
            Debug.Log("Roguelike Neural DDA: каталог данных — " +
                Path.Combine(Application.persistentDataPath, "RoguelikeDDA"));
            Debug.Log(loaded
                ? "Roguelike Neural DDA: сохранённая модель загружена. Обновлений: " + neuralDdaPolicy.UpdateCount
                : "Roguelike Neural DDA: создана новая модель.");
        }
    }

    private IEnumerator Start()
    {
        playerController = GetComponent<PlayerController>();
        playerHealth = GetComponent<PlayerHealth>();
        playerMana = GetComponent<PlayerMana>();
        playerBody = GetComponent<Rigidbody2D>();

        if (playerController != null)
        {
            playerController.canShoot = true;
            playerController.canParry = true;
            playerController.canBeInvincible = true;
        }

        if (InputManager.PlayerInput != null)
            InputManager.PlayerInput.SwitchCurrentActionMap("Player");

        lobbyEnvironment = GameObject.Find(lobbyEnvironmentName);
        if (lobbyEnvironment != null)
            lobbyEnvironment.SetActive(false);

        dungeonRoot = new GameObject("Generated Roguelike Room");
        roomContentRoot = new GameObject("Current Room").transform;
        roomContentRoot.SetParent(dungeonRoot.transform, false);
        CreateRoomFolders();
        dungeonRoot.SetActive(false);
        roomGenerator = GetComponent<RoomGenerator>();
        if (roomGenerator == null)
            roomGenerator = gameObject.AddComponent<RoomGenerator>();

        if (Camera.main != null)
        {
            Camera.main.orthographic = true;
            Camera.main.orthographicSize = 6f;
            Camera.main.transform.position = new Vector3(0f, 0f, -10f);
        }

        EnablePlayerBars();
        InitializeAudioSources();
        transform.position = Vector2.zero;

        // Let PlayerHealth and PlayerMana finish loading persistent values
        // before the first adaptive encounter is calculated.
        yield return null;

        // Запуск сразу на этаже, выбранном в Inspector.
        StartFloorInternal(Mathf.Clamp(startingFloor, 1, 3), true);
    }

    private void Update()
    {
        if (!activeRoomTracked || playerHealth == null)
            return;

        float currentHealth = playerHealth.CurrentHealth;
        if (currentHealth < previousRoomSampleHealth)
            activeRoomDamageTaken += previousRoomSampleHealth - currentHealth;

        previousRoomSampleHealth = currentHealth;
    }

    private void CreateRoomFolders()
    {
        environmentRoot = CreateRoomFolder("Environment");
        enemiesRoot = CreateRoomFolder("Enemies");
        pickupsRoot = CreateRoomFolder("Pickups");
        projectilesRoot = CreateRoomFolder("Projectiles");
        effectsRoot = CreateRoomFolder("Effects");
    }

    private Transform CreateRoomFolder(string folderName)
    {
        GameObject folder = new GameObject(folderName);
        folder.transform.SetParent(roomContentRoot, false);
        return folder.transform;
    }

    private static void ClearChildren(Transform parent)
    {
        if (parent == null) return;
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            GameObject child = parent.GetChild(i).gameObject;
            child.SetActive(false);
            Destroy(child);
        }
    }

    private void ClearRoomFolders()
    {
        ClearChildren(environmentRoot);
        ClearChildren(enemiesRoot);
        ClearChildren(pickupsRoot);
        ClearChildren(projectilesRoot);
        ClearChildren(effectsRoot);
    }

    private void EnablePlayerBars()
    {
        HealthBar[] healthBars = Resources.FindObjectsOfTypeAll<HealthBar>();
        foreach (HealthBar bar in healthBars)
            if (bar != null && bar.gameObject.scene.IsValid()) bar.gameObject.SetActive(true);

        ManaBar[] manaBars = Resources.FindObjectsOfTypeAll<ManaBar>();
        foreach (ManaBar bar in manaBars)
            if (bar != null && bar.gameObject.scene.IsValid()) bar.gameObject.SetActive(true);
    }

    public void StartFloor(int floorNumber)
    {
        StartFloorInternal(floorNumber, false);
    }

    private void StartFloorInternal(int floorNumber, bool ignoreUnlockRequirement)
    {
        if (!inLobby) return;

        floorNumber = Mathf.Clamp(floorNumber, 1, 3);
        PlayerRunData runData = PlayerRunData.EnsureInstance();
        if (!ignoreUnlockRequirement &&
            !runData.CanStartFloor(floorNumber) && floorNumber != 1)
        {
            ShowHint(runData.RoguelikeCompleted
                ? "Все три этажа уже пройдены."
                : "Сначала завершите предыдущий этаж.");
            return;
        }

        currentFloor = RoguelikeGenerator.GenerateFloor(floorNumber);
        // A newly generated floor gets a fresh merchant assortment. Re-entering
        // rooms on this floor reuses the cached array with already-sold items removed.
        merchantOffersByFloorSeed.Remove(currentFloor.Seed);
        InitializeMerchantOffersForCurrentFloor();
        currentRoomIndex = currentFloor.StartRoomIndex;
        inLobby = false;
        shopOpen = false;

        if (lobbyEnvironment != null) lobbyEnvironment.SetActive(false);
        dungeonRoot.SetActive(true);
        StartRoguelikeAmbient();
        ShowHint("Этаж " + floorNumber + ". Исследуйте комнаты и найдите выход.");
        GenerateCurrentRoom(Vector2.zero);
    }

    private void GenerateCurrentRoom(Vector2 spawnPosition)
    {
        if (currentFloor == null || roomGenerator == null) return;

        currentRoom = currentFloor.GetRoom(currentRoomIndex);
        if (currentRoom == null) return;
        currentRoom.IsVisited = true;

        worldPlaceholders.Clear();
        ClearRoomFolders();

        enemiesRemaining = 0;
        activeMerchant = null;
        shopOpen = false;
        hasCurrentRoomDifficultyProfile = false;
        currentRoomDifficultyProfile = default(RoguelikeDifficultyProfile);
        activeRoomDecision = null;
        activeRoomSpawnedEnemies = 0;
        activeRoomTracked = false;

        RoguelikeDifficultyProfile difficulty = GetCurrentDifficultyProfile();
        int spawnedEnemies = roomGenerator.GenerateRoom(
            environmentRoot, enemiesRoot, effectsRoot, projectilesRoot,
            currentRoom, currentFloor.FloorNumber, currentFloor.Seed, this, difficulty);

        Debug.Log(
            "Roguelike DDA: HP " + Mathf.RoundToInt(difficulty.HealthRatio * 100f) +
            "%, мана " + Mathf.RoundToInt(difficulty.ManaRatio * 100f) +
            "%, враги x" + difficulty.EnemyCountMultiplier.ToString("0.00") +
            ", здоровье врагов x" + difficulty.EnemyHealthMultiplier.ToString("0.00") +
            ", шанс предмета " + Mathf.RoundToInt(difficulty.ItemDropChance * 100f) + "%.");
        enemiesRemaining = spawnedEnemies;

        if (spawnedEnemies > 0 &&
            (currentRoom.Type == RoguelikeRoomType.Combat ||
             currentRoom.Type == RoguelikeRoomType.Stairs))
        {
            activeRoomTracked = true;
            activeRoomStartedAt = Time.time;
            activeRoomStartHealth = playerHealth != null
                ? playerHealth.CurrentHealth : maximumHealthForRoom();
            activeRoomDamageTaken = 0f;
            previousRoomSampleHealth = activeRoomStartHealth;
            activeRoomSpawnedEnemies = spawnedEnemies;
            if (logNeuralDda)
                Debug.Log("Roguelike DDA: начата регистрация комнаты, врагов: " + spawnedEnemies);
        }

        if (currentRoom.Type == RoguelikeRoomType.Combat && spawnedEnemies == 0)
        {
            currentRoom.IsCleared = true;
            CompleteActiveRoom(true);
        }
        if (currentRoom.Type == RoguelikeRoomType.Merchant)
            currentRoom.IsCleared = true;

        transform.position = spawnPosition;
        if (playerBody != null) playerBody.linearVelocity = Vector2.zero;

        ShowHint(GetRoomLabel(currentRoom.Type) +
            (currentRoom.IsCleared ? " • пройдено" : " • зачистите комнату"));
    }

    public void TryMoveByDirection(int dx, int dy, Vector2 spawnPosition)
    {
        if (currentFloor == null || currentRoom == null) return;
        if (!currentRoom.IsCleared)
        {
            ShowHint("Сначала зачистите комнату!");
            return;
        }

        int destination = currentFloor.FindNeighbour(currentRoomIndex, dx, dy);
        if (destination < 0) return;
        TryEnterRoom(destination, spawnPosition);
    }

    public void MarkCurrentRoomCleared()
    {
        if (currentRoom == null || currentRoom.IsCleared) return;

        currentRoom.IsCleared = true;
        PlayRoguelikeSound(doorOpenSound);
    }

    public void TryEnterRoom(int destinationIndex, Vector2 spawnPosition)
    {
        if (inLobby || currentFloor == null) return;
        if (currentRoom != null && !currentRoom.IsCleared)
        {
            ShowHint("Сначала завершите комнату!");
            return;
        }

        RoguelikeRoomData destination = currentFloor.GetRoom(destinationIndex);
        if (destination == null) return;
        PlayRoguelikeSound(doorCloseSound);
        currentRoomIndex = destinationIndex;
        GenerateCurrentRoom(spawnPosition);
    }

    public void SetEnemyCount(int count)
    {
        enemiesRemaining = Mathf.Max(0, count);
    }

    public void TriggerMiniBossGroundSlam(Vector2 position, float damage)
    {
        if (roomGenerator == null) return;

        PlayRoguelikeSound(miniBossGroundSlamSound);
        roomGenerator.StartGroundSlamWave(
            position, effectsRoot, transform, damage, PlayGroundFireSound);
    }

    public void PlayGhostAttackSound(bool isMelee)
    {
        PlayRoguelikeSound(isMelee
            ? ghostMeleeAttackSound
            : ghostRangedAttackSound);
    }

    public void PlayGhostVoiceSound()
    {
        if (ghostVoiceSounds == null || ghostVoiceSounds.Length == 0) return;

        int firstIndex = Random.Range(0, ghostVoiceSounds.Length);
        for (int i = 0; i < ghostVoiceSounds.Length; i++)
        {
            AudioClip clip = ghostVoiceSounds[(firstIndex + i) % ghostVoiceSounds.Length];
            if (clip == null) continue;

            PlayRoguelikeSound(clip, 0.65f);
            return;
        }
    }

    private void PlayGroundFireSound()
    {
        PlayRoguelikeSound(groundFireStepSound, 0.8f);
    }

    private void InitializeAudioSources()
    {
        if (ambientAudioSource != null && soundEffectsAudioSource != null) return;

        GameObject audioRoot = new GameObject("Roguelike Audio Sources");
        audioRoot.transform.SetParent(transform, false);

        ambientAudioSource = audioRoot.AddComponent<AudioSource>();
        ambientAudioSource.playOnAwake = false;
        ambientAudioSource.loop = true;
        ambientAudioSource.spatialBlend = 0f;
        ambientAudioSource.volume = ambientVolume;

        soundEffectsAudioSource = audioRoot.AddComponent<AudioSource>();
        soundEffectsAudioSource.playOnAwake = false;
        soundEffectsAudioSource.loop = false;
        soundEffectsAudioSource.spatialBlend = 0f;
    }

    private void StartRoguelikeAmbient()
    {
        if (ambientSound == null) return;
        if (ambientAudioSource == null) InitializeAudioSources();

        if (ambientAudioSource.clip != ambientSound)
        {
            ambientAudioSource.Stop();
            ambientAudioSource.clip = ambientSound;
        }

        ambientAudioSource.volume = ambientVolume;
        if (!ambientAudioSource.isPlaying)
            ambientAudioSource.Play();
    }

    private void StopRoguelikeAmbient()
    {
        if (ambientAudioSource != null)
            ambientAudioSource.Stop();
    }

    private void PlayRoguelikeSound(AudioClip clip, float volumeMultiplier = 1f)
    {
        if (clip == null) return;
        if (soundEffectsAudioSource == null) InitializeAudioSources();

        soundEffectsAudioSource.PlayOneShot(
            clip, Mathf.Clamp01(soundEffectsVolume * volumeMultiplier));
    }

    public Item[] GetAvailableItems()
    {
        return GetLootItems();
    }

    private Item[] GetLootItems()
    {
        if (lootItems != null)
            return lootItems;

        List<Item> validItems = new List<Item>();
        if (availableItems != null)
        {
            for (int i = 0; i < availableItems.Length; i++)
            {
                Item item = availableItems[i];
                if (item == null)
                {
                    Debug.LogWarning("RoguelikeSession: один из предметов в списке Available Items не назначен.");
                    continue;
                }

                if (!validItems.Contains(item))
                    validItems.Add(item);
            }
        }

        lootItems = validItems.ToArray();
        if (lootItems.Length == 0)
            Debug.LogError("RoguelikeSession: список предметов пуст. Назначьте Item assets из Assets/Prefabs/Item/ в Inspector.");

        return lootItems;
    }

    public void OnEnemyDefeated(Vector2 position, bool isMiniBoss = false)
    {
        enemiesRemaining = Mathf.Max(0, enemiesRemaining - 1);
        PlayerRunData.EnsureInstance();
        RoguelikeDifficultyProfile difficulty = GetCurrentDifficultyProfile();

        if (isMiniBoss)
        {
            SpawnChestLoot(position);
            ShowHint("Минибосс повержен! Заберите добычу.");
        }
        else
        {
            SpawnMushroomPickup(position, Random.Range(1, 4));

            Item[] loot = GetLootItems();
            if (loot.Length > 0 && Random.value < difficulty.ItemDropChance)
            {
                Item item = ChooseAdaptiveLootItem(difficulty);
                if (item != null)
                    SpawnItemPickup(item, 1, position + Random.insideUnitCircle * 0.55f);
            }
        }

        if (enemiesRemaining == 0 && currentRoom != null)
        {
            // Hostile bolts are owned by the room, not by the ghost that fired them.
            // Remove them immediately when the last enemy dies so they cannot
            // keep hitting the player after the room has been cleared.
            ClearChildren(projectilesRoot);
            ClearChildren(effectsRoot);
            MarkCurrentRoomCleared();
            CompleteActiveRoom(true);
            ShowHint(currentRoom.IsExit
                ? "Последняя комната зачищена. Выход открыт!"
                : "Комната зачищена. Выходы открыты!");
        }
    }

    private float maximumHealthForRoom()
    {
        return playerHealth != null ? playerHealth.MaxHealth :
            PlayerRunData.EnsureInstance().MaximumHealth;
    }

    private void CompleteActiveRoom(bool cleared)
    {
        if (!activeRoomTracked)
            return;

        float duration = Mathf.Max(1f, Time.time - activeRoomStartedAt);
        float currentHealth = playerHealth != null ? playerHealth.CurrentHealth : 0f;
        float maxHealth = Mathf.Max(1f, playerHealth != null
            ? playerHealth.MaxHealth : PlayerRunData.EnsureInstance().MaximumHealth);
        float healthRatio = Mathf.Clamp01(currentHealth / maxHealth);
        float damage = Mathf.Max(activeRoomDamageTaken, activeRoomStartHealth - currentHealth);
        float damageRatio = Mathf.Clamp01(damage / maxHealth);
        float targetDamage = maxHealth * targetPlayerDamagePerRoom;
        float pressure = Mathf.Clamp(
            1f - 2f * Mathf.Abs(damage - targetDamage) / Mathf.Max(targetDamage, maxHealth * 0.05f),
            -1f, 1f);
        float completion = cleared ? 1f : -1f;
        float survival = Mathf.Clamp(2f * healthRatio - 1f, -1f, 1f);
        lastRoomReward = Mathf.Clamp(
            pressure * 0.55f + completion * 0.25f + survival * 0.20f,
            -1f, 1f);
        lastRoomDuration = duration;
        lastRoomDamageRatio = damageRatio;

        if (activeRoomDecision != null && onlineTrainingEnabled && neuralDdaPolicy != null)
            neuralDdaPolicy.Train(activeRoomDecision, lastRoomReward,
                neuralLearningRate, rewardBaselineSmoothing);

        if (writeNeuralMetricsCsv)
            AppendRoguelikeMetrics(cleared, duration, damage, healthRatio, lastRoomReward);

        lastRoomEnemyCount = activeRoomSpawnedEnemies;
        if (cleared)
            completedCombatRooms++;

        if (logNeuralDda)
        {
            Debug.Log("Roguelike Neural DDA: комната " +
                (cleared ? "пройдена" : "прервана смертью") +
                ", reward=" + lastRoomReward.ToString("0.000", CultureInfo.InvariantCulture) +
                ", damage=" + damage.ToString("0.0", CultureInfo.InvariantCulture) +
                ", updates=" + (neuralDdaPolicy != null ? neuralDdaPolicy.UpdateCount : 0));
        }

        if (activeRoomDecision != null)
            SaveNeuralDda();
        activeRoomDecision = null;
        activeRoomSpawnedEnemies = 0;
        activeRoomTracked = false;
    }

    private void AppendRoguelikeMetrics(
        bool cleared, float duration, float damage, float healthRatio, float reward)
    {
        try
        {
            string directory = Path.GetDirectoryName(neuralMetricsPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            bool header = !File.Exists(neuralMetricsPath) ||
                new FileInfo(neuralMetricsPath).Length == 0;
            using (StreamWriter writer = new StreamWriter(neuralMetricsPath, true))
            {
                if (header)
                    writer.WriteLine("floor,room,room_type,mode,cleared,duration,damage,health_ratio,reward,nn_updates");

                writer.WriteLine(string.Join(",",
                    CurrentFloor.ToString(CultureInfo.InvariantCulture),
                    currentRoom != null ? currentRoom.Index.ToString(CultureInfo.InvariantCulture) : "-1",
                    currentRoom != null ? currentRoom.Type.ToString() : "Unknown",
                    neuralDDAEnabled ? "neural" : "algorithmic",
                    cleared ? "1" : "0",
                    duration.ToString("0.000", CultureInfo.InvariantCulture),
                    damage.ToString("0.000", CultureInfo.InvariantCulture),
                    healthRatio.ToString("0.000", CultureInfo.InvariantCulture),
                    reward.ToString("0.000", CultureInfo.InvariantCulture),
                    neuralDdaPolicy != null ? neuralDdaPolicy.UpdateCount.ToString(CultureInfo.InvariantCulture) : "0"));
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("Roguelike Neural DDA: не удалось записать CSV. " + exception.Message);
        }
    }

    [ContextMenu("Нейросеть — сбросить обучение")]
    public void ResetNeuralDda()
    {
        neuralDdaPolicy = new AdaptiveDdaPolicy(
            15, new[] { 3, 3, 3, 3, 3, 3, 2 }, neuralRandomSeed);
        activeRoomDecision = null;
        lastRoomReward = 0f;
        lastRoomDuration = 0f;
        lastRoomDamageRatio = 0f;
        lastRoomEnemyCount = 0;
        completedCombatRooms = 0;
        nextChestBonusItems = 0;
        SaveNeuralDda();
        Debug.Log("Roguelike Neural DDA: модель сброшена. Обучение начнётся заново.");
    }

    private void SaveNeuralDda()
    {
        if (neuralDdaPolicy != null && !string.IsNullOrEmpty(neuralModelPath))
            neuralDdaPolicy.Save(neuralModelPath);
    }

    public void OpenChest(Vector2 position)
    {
        PlayRoguelikeSound(chestOpenSound);
        SpawnChestLoot(position);
        MarkCurrentRoomCleared();
        ShowHint("Сундук открыт! Заберите добычу.");
    }

    private void SpawnChestLoot(Vector2 position)
    {
        RoguelikeDifficultyProfile difficulty = GetCurrentDifficultyProfile();
        Item[] loot = GetLootItems();
        if (loot.Length > 0)
        {
            int drops = Mathf.Clamp(
                Random.Range(1, 4) + difficulty.BonusChestItems, 1, 4);
            for (int i = 0; i < drops; i++)
            {
                Item item = ChooseAdaptiveLootItem(difficulty);
                if (item != null)
                    SpawnItemPickup(item, 1,
                        position + Random.insideUnitCircle * 1.25f);
            }
        }

        SpawnMushroomPickup(position + new Vector2(0.6f, 0f), Random.Range(6, 13));
    }

    private Item ChooseAdaptiveLootItem(RoguelikeDifficultyProfile difficulty)
    {
        Item[] loot = GetLootItems();
        if (loot == null || loot.Length == 0)
            return null;

        float[] weights = new float[loot.Length];
        float totalWeight = 0f;

        for (int i = 0; i < loot.Length; i++)
        {
            Item item = loot[i];
            float weight = 1f;

            // Prefer a healing potion when health is low, and a mana potion
            // when the player is running short on mana.
            if (item is HealingPotion)
                weight = Mathf.Lerp(0.65f, 3.0f, 1f - difficulty.HealthRatio);
            else if (item is ManaPotion)
                weight = Mathf.Lerp(0.65f, 2.6f, 1f - difficulty.ManaRatio);
            else if (item is StrengthPotion)
                weight = Mathf.Lerp(0.9f, 1.4f, difficulty.Challenge);

            weights[i] = Mathf.Max(0.05f, weight);
            totalWeight += weights[i];
        }

        float roll = Random.value * totalWeight;
        for (int i = 0; i < loot.Length; i++)
        {
            roll -= weights[i];
            if (roll <= 0f)
                return loot[i];
        }

        return loot[loot.Length - 1];
    }

    private void SpawnMushroomPickup(Vector2 position, int amount)
    {
        // All sources (regular enemies, chests and miniboss rewards) now yield 6x mushrooms.
        RoguelikeDifficultyProfile difficulty = GetCurrentDifficultyProfile();
        amount = Mathf.Max(0, Mathf.RoundToInt(
            amount * 6f * difficulty.MushroomDropMultiplier));
        GameObject pickup = new GameObject("Грибочки x" + amount);
        if (pickupsRoot != null) pickup.transform.SetParent(pickupsRoot, true);

        // Separate visual so the loot can bob without moving its pickup trigger.
        GameObject visual = new GameObject("Визуал грибочков");
        visual.transform.SetParent(pickup.transform, false);
        SpriteRenderer renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = roomGenerator != null && roomGenerator.MushroomSprite != null
            ? roomGenerator.MushroomSprite : RoomGenerator.CircleSprite;
        renderer.color = new Color(0.88f, 0.42f, 0.74f);
        renderer.sortingOrder = -5;

        float pickupRadius = 0.25f;
        // Keep the pickup at exactly 50x50 screen pixels, independent of sprite PPU.
        if (renderer.sprite != null)
        {
            Camera camera = Camera.main;
            if (camera != null && camera.orthographic)
            {
                float pixelsPerWorldUnitY = camera.pixelHeight /
                    Mathf.Max(0.01f, camera.orthographicSize * 2f);
                float pixelsPerWorldUnitX = camera.pixelWidth /
                    Mathf.Max(0.01f, camera.orthographicSize * 2f * camera.aspect);
                float worldWidth = 50f / Mathf.Max(1f, pixelsPerWorldUnitX);
                float worldHeight = 50f / Mathf.Max(1f, pixelsPerWorldUnitY);
                Vector2 sourceSize = renderer.sprite.bounds.size;
                visual.transform.localScale = new Vector3(
                    worldWidth / Mathf.Max(0.001f, sourceSize.x),
                    worldHeight / Mathf.Max(0.001f, sourceSize.y), 1f);
                pickupRadius = Mathf.Max(worldWidth, worldHeight) * 0.5f;
            }
        }

        position = FindAccessiblePickupPosition(position, pickupRadius);
        pickup.transform.position = position;
        if (roomGenerator != null)
            roomGenerator.ApplyPlaceholder(visual, roomGenerator.MushroomSprite, "ГРИБОЧКИ", this);

        CircleCollider2D collider = pickup.AddComponent<CircleCollider2D>();
        collider.isTrigger = true;
        collider.radius = pickupRadius;
        pickup.AddComponent<RoguelikePickup>().SetupCurrency(amount, itemPickupSound);
    }

    private void SpawnItemPickup(Item item, int count, Vector2 position)
    {
        if (item == null) return;

        Sprite itemSprite = item.icon != null ? item.icon :
            roomGenerator != null && roomGenerator.ItemSprite != null
                ? roomGenerator.ItemSprite : RoomGenerator.CircleSprite;
        if (itemSprite == null)
        {
            Debug.LogError("RoguelikeSession: у предмета \"" + item.itemName + "\" отсутствует иконка и резервный спрайт.");
            return;
        }

        Camera camera = Camera.main;
        float pixelsPerUnit = camera != null && camera.orthographic && camera.pixelHeight > 0
            ? camera.pixelHeight / Mathf.Max(0.01f, camera.orthographicSize * 2f)
            : 120f;
        float worldSize = 70f / Mathf.Max(1f, pixelsPerUnit);
        float pickupRadius = worldSize * 0.48f;
        position = FindAccessiblePickupPosition(position, pickupRadius);

        GameObject pickup = new GameObject("Предмет: " + item.itemName);
        pickup.transform.position = position;
        if (pickupsRoot != null) pickup.transform.SetParent(pickupsRoot, true);

        GameObject visual = new GameObject("Иконка предмета 70x70");
        visual.transform.SetParent(pickup.transform, false);
        SpriteRenderer renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = itemSprite;
        renderer.color = Color.white;
        // Item icons render beneath all interior furniture.
        renderer.sortingOrder = -5;

        Vector2 spriteSize = itemSprite.bounds.size;
        visual.transform.localScale = new Vector3(
            worldSize / Mathf.Max(0.001f, spriteSize.x),
            worldSize / Mathf.Max(0.001f, spriteSize.y), 1f);

        CircleCollider2D collider = pickup.AddComponent<CircleCollider2D>();
        collider.isTrigger = true;
        collider.radius = pickupRadius;

        pickup.AddComponent<RoguelikePickup>().SetupItem(item, count, itemPickupSound);
    }

    private static Vector2 FindAccessiblePickupPosition(Vector2 preferredPosition,
        float pickupRadius)
    {
        Physics2D.SyncTransforms();
        if (IsPickupPositionFree(preferredPosition, pickupRadius))
            return preferredPosition;

        const int directions = 20;
        const int rings = 12;
        float step = Mathf.Max(0.18f, pickupRadius * 1.4f);

        for (int ring = 1; ring <= rings; ring++)
        {
            float distance = pickupRadius + 0.12f + ring * step;
            for (int direction = 0; direction < directions; direction++)
            {
                float angle = direction * (Mathf.PI * 2f / directions);
                Vector2 candidate = preferredPosition + new Vector2(
                    Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
                if (IsPickupPositionFree(candidate, pickupRadius))
                    return candidate;
            }
        }

        // Keep a deterministic fallback rather than discarding the drop.
        return preferredPosition;
    }

    private static bool IsPickupPositionFree(Vector2 position, float pickupRadius)
    {
        Collider2D[] overlaps = Physics2D.OverlapCircleAll(
            position, pickupRadius + 0.06f);

        for (int i = 0; i < overlaps.Length; i++)
        {
            Collider2D obstacle = overlaps[i];
            if (obstacle == null || !obstacle.enabled || obstacle.isTrigger)
                continue;

            // Generated invisible wall colliders and the solid shelf sections
            // use the Wall tag. Never place loot inside those blocking shapes.
            if (obstacle.CompareTag("Wall"))
                return false;
        }

        return true;
    }

    public bool IsShopOpen => shopOpen;

    private void InitializeMerchantOffersForCurrentFloor()
    {
        if (currentFloor == null) return;

        Item[] available = GetAvailableItems();
        List<Item> shuffled = new List<Item>();
        if (available != null)
        {
            for (int i = 0; i < available.Length; i++)
                if (available[i] != null)
                    shuffled.Add(available[i]);
        }

        for (int i = shuffled.Count - 1; i > 0; i--)
        {
            int swapIndex = Random.Range(0, i + 1);
            Item temporary = shuffled[i];
            shuffled[i] = shuffled[swapIndex];
            shuffled[swapIndex] = temporary;
        }

        Item[] offers = new Item[3];
        for (int i = 0; i < offers.Length && i < shuffled.Count; i++)
            offers[i] = shuffled[i];

        merchantOffersByFloorSeed[currentFloor.Seed] = offers;
    }

    public Item[] GetCachedMerchantOffersForCurrentFloor()
    {
        if (currentFloor == null) return null;
        return merchantOffersByFloorSeed.TryGetValue(currentFloor.Seed, out Item[] offers)
            ? offers
            : null;
    }

    public void CacheMerchantOffersForCurrentFloor(Item[] offers)
    {
        if (currentFloor == null || offers == null) return;
        merchantOffersByFloorSeed[currentFloor.Seed] = offers;
    }

    public void OpenShop(RoguelikeMerchant merchant)
    {
        if (merchant == null || deathScreenShown) return;
        if (shopOpen && activeMerchant == merchant) return;

        activeMerchant = merchant;
        shopOpen = true;
        PlayRoguelikeSound(merchantOpenSound);
        if (playerBody != null)
            playerBody.linearVelocity = Vector2.zero;
        if (playerController != null)
            playerController.enabled = false;
        ShowHint("Торговец: выберите предмет или настройте три характеристики.");
    }

    public void CloseShop()
    {
        if (!shopOpen) return;

        shopOpen = false;
        activeMerchant = null;
        PlayRoguelikeSound(merchantCloseSound);
        if (!deathScreenShown && playerController != null)
            playerController.enabled = true;
    }

    public void PlayMerchantButtonSound()
    {
        PlayRoguelikeSound(merchantButtonSound, 0.75f);
    }

    public void PlayMerchantUpgradeSound()
    {
        PlayRoguelikeSound(merchantUpgradeSound);
    }

    public void PlayMerchantPurchaseSound()
    {
        PlayRoguelikeSound(merchantPurchaseSound);
    }

    public void PlayMerchantSoldOutSound()
    {
        PlayRoguelikeSound(merchantSoldOutSound);
    }

    public void ShowHint(string message)
    {
        hint = message;
        hintUntil = Time.time + 3.5f;
    }

    public void CompleteCurrentFloor()
    {
        if (inLobby || currentFloor == null || currentRoom == null ||
            !currentRoom.IsExit || !currentRoom.IsCleared)
        {
            ShowHint("Сначала зачистите последнюю комнату этажа.");
            return;
        }

        int completedFloor = currentFloor.FloorNumber;
        PlayerRunData runData = PlayerRunData.EnsureInstance();
        runData.CompleteFloor(completedFloor);
        PlayRoguelikeSound(floorTransitionSound);

        if (completedFloor < 3)
        {
            currentFloor = RoguelikeGenerator.GenerateFloor(completedFloor + 1);
            merchantOffersByFloorSeed.Remove(currentFloor.Seed);
            InitializeMerchantOffersForCurrentFloor();
            currentRoomIndex = currentFloor.StartRoomIndex;
            inLobby = false;
            shopOpen = false;
            activeMerchant = null;
            if (lobbyEnvironment != null) lobbyEnvironment.SetActive(false);
            if (dungeonRoot != null) dungeonRoot.SetActive(true);
            ShowHint("Этаж " + (completedFloor + 1) + " открыт. Путь продолжается!");
            GenerateCurrentRoom(Vector2.zero);
            return;
        }

        if (SaveGameSystem.Instance != null)
        {
            SaveGameSystem.Instance.ShowRoguelikeTransition();
        }
        else if (Application.CanStreamedLevelBeLoaded("TowerDefence"))
        {
            SceneManager.LoadScene("TowerDefence");
        }
        else
        {
            ReturnToLobby();
            ShowHint("Сцена TowerDefence не добавлена в Build Settings.");
        }
    }

    public void RegisterWorldPlaceholder(Transform target, string label)
    {
        if (target == null || string.IsNullOrWhiteSpace(label)) return;

        for (int i = 0; i < worldPlaceholders.Count; i++)
        {
            if (worldPlaceholders[i].Target == target)
            {
                worldPlaceholders[i].Label = label;
                return;
            }
        }

        worldPlaceholders.Add(new WorldPlaceholder { Target = target, Label = label });
    }

    public void ReturnToLobby()
    {
        worldPlaceholders.Clear();
        shopOpen = false;
        activeMerchant = null;
        inLobby = true;
        StopRoguelikeAmbient();
        currentFloor = null;
        currentRoom = null;
        enemiesRemaining = 0;

        if (dungeonRoot != null)
        {
            ClearRoomFolders();
            dungeonRoot.SetActive(false);
        }

        if (lobbyEnvironment != null) lobbyEnvironment.SetActive(true);
        transform.position = lobbyPlayerPosition;
        if (playerBody != null) playerBody.linearVelocity = Vector2.zero;

        if (playerHealth != null)
            playerHealth.Healing(playerHealth.MaxHealth);
        if (playerMana != null)
            playerMana.RestoreMana(playerMana.MaxMana);

        if (PlayerRunData.Instance != null)
        {
            PlayerRunData.Instance.SaveHealth(playerHealth != null ? playerHealth.CurrentHealth : 100f);
            PlayerRunData.Instance.SaveMana(playerMana != null ? playerMana.CurrentMana : 100f);
        }

        ShowHint("Вы снова в библиотеке. Можно выбрать другой этаж.");
    }

    public bool HandlePlayerDeath()
    {
        if (deathScreenShown) return true;
        if (inLobby) return false;

        deathScreenShown = true;
        PlayerRunData.EnsureInstance().ResetRunLoot();
        CompleteActiveRoom(false);
        shopOpen = false;
        activeMerchant = null;

        if (playerBody != null)
            playerBody.linearVelocity = Vector2.zero;
        if (playerController != null)
            playerController.enabled = false;

        // Store a clean retry state before the scene unloads the player objects.
        if (playerMana != null)
            playerMana.RestoreMana(playerMana.MaxMana);
        if (PlayerRunData.Instance != null)
        {
            PlayerRunData.Instance.SaveHealth(
                playerHealth != null ? playerHealth.MaxHealth : PlayerRunData.Instance.MaximumHealth);
            PlayerRunData.Instance.SaveMana(playerMana != null ? playerMana.CurrentMana : 100f);
            PlayerPrefs.Save();
        }

        // Roguelike.unity already contains the configured DeathMenu canvas object.
        if (playerHealth != null)
            playerHealth.ShowDeathScreen();
        else
        {
            GameObject deathMenu = GameObject.Find("DeathMenu");
            if (deathMenu != null)
                deathMenu.SetActive(true);
        }

        Time.timeScale = 0f;
        return true;
    }

    private void OnApplicationQuit()
    {
        SaveNeuralDda();
    }

    private void OnDisable()
    {
        SaveNeuralDda();
    }

    private string GetRoomLabel(RoguelikeRoomType type)
    {
        switch (type)
        {
            case RoguelikeRoomType.Combat: return "Комната с призраками";
            case RoguelikeRoomType.Chest: return "Комната с сундуком";
            case RoguelikeRoomType.Merchant: return "Лавка торговца";
            default: return "Комната";
        }
    }

    private static Vector2 GetMiniMapRoomCentre(RoguelikeRoomData room,
        int floorHeight, float left, float top, float pitchX, float pitchY)
    {
        return new Vector2(left + room.X * pitchX,
            top + (floorHeight - 1 - room.Y) * pitchY);
    }

    private void DrawMiniMap()
    {
        if (currentFloor == null || currentRoom == null) return;

        float size = Mathf.Min(240f, Screen.width - 100f, Screen.height - 120f);
        size = Mathf.Max(150f, size);
        Rect frame = new Rect(Screen.width - size - 140f, 50f, size, size);
        if (roomGenerator != null && roomGenerator.MinimapFrameSprite != null)
            DrawSpriteFrame(roomGenerator.MinimapFrameSprite, frame);
        else
        {
            Color old = GUI.color;
            GUI.color = new Color(0.24f, 0.12f, 0.075f, 1f);
            GUI.DrawTexture(frame, Texture2D.whiteTexture);
            GUI.color = old;
            GUI.Box(frame, GUIContent.none);
        }

        Rect map = new Rect(frame.x + 12f, frame.y + 12f,
            frame.width - 24f, frame.height - 24f);
        DrawMiniMapRect(map, new Color(0.16f, 0.075f, 0.045f, 1f));

        float left = map.x + 22f;
        float top = map.y + 22f;
        float pitchX = currentFloor.Width > 1 ? (map.width - 44f) / (currentFloor.Width - 1) : 0f;
        float pitchY = currentFloor.Height > 1 ? (map.height - 44f) / (currentFloor.Height - 1) : 0f;
        const float roomWidth = 24f;
        const float roomHeight = 24f;
        const float corridorThickness = 4f;

        // Corridors are visible once their source room has been explored.
        for (int i = 0; i < currentFloor.Rooms.Count; i++)
        {
            RoguelikeRoomData room = currentFloor.Rooms[i];
            if (room == null || !room.IsVisited) continue;
            Vector2 from = GetMiniMapRoomCentre(room, currentFloor.Height, left, top, pitchX, pitchY);
            for (int n = 0; n < room.Neighbours.Count; n++)
            {
                RoguelikeRoomData neighbour = currentFloor.GetRoom(room.Neighbours[n]);
                if (neighbour == null || (neighbour.IsVisited && room.Index > neighbour.Index)) continue;
                Vector2 to = GetMiniMapRoomCentre(neighbour, currentFloor.Height, left, top, pitchX, pitchY);
                if (!neighbour.IsVisited)
                {
                    Vector2 direction = new Vector2(neighbour.X - room.X,
                        -(neighbour.Y - room.Y)).normalized;
                    to = from + direction * (direction.x != 0f ? pitchX * 0.42f : pitchY * 0.42f);
                }
                Rect corridor = Mathf.Abs(to.x - from.x) >= Mathf.Abs(to.y - from.y)
                    ? new Rect(Mathf.Min(from.x, to.x), from.y - corridorThickness * 0.5f,
                        Mathf.Abs(to.x - from.x), corridorThickness)
                    : new Rect(from.x - corridorThickness * 0.5f, Mathf.Min(from.y, to.y),
                        corridorThickness, Mathf.Abs(to.y - from.y));
                DrawMiniMapRect(corridor, new Color(0.48f, 0.48f, 0.48f, 1f));
            }
        }

        for (int i = 0; i < currentFloor.Rooms.Count; i++)
        {
            RoguelikeRoomData room = currentFloor.Rooms[i];
            if (room == null) continue;
            // Special-room icons are only revealed after the player enters the room.
            if (!room.IsVisited) continue;

            Vector2 centre = GetMiniMapRoomCentre(room, currentFloor.Height, left, top, pitchX, pitchY);
            Rect roomRect = new Rect(centre.x - roomWidth * 0.5f,
                centre.y - roomHeight * 0.5f, roomWidth, roomHeight);
            Color roomColour = room.Index == currentRoomIndex
                ? new Color(0.9f, 0.9f, 0.82f, 1f)
                : room.IsCleared ? new Color(0.46f, 0.46f, 0.46f, 1f)
                : new Color(0.27f, 0.27f, 0.27f, 1f);
            DrawMiniMapRect(roomRect, roomColour);

            string marker = room.Type == RoguelikeRoomType.Chest ? "C"
                : room.Type == RoguelikeRoomType.Merchant ? "$"
                : room.Type == RoguelikeRoomType.Stairs ? "↓" : "";
            if (room.Index == currentRoomIndex && marker.Length == 0) marker = "●";
            if (!string.IsNullOrEmpty(marker))
            {
                Color old = GUI.color;
                GUI.color = room.Type == RoguelikeRoomType.Chest ? new Color(1f, 0.82f, 0.3f)
                    : room.Type == RoguelikeRoomType.Merchant ? new Color(0.75f, 0.9f, 1f)
                    : room.Type == RoguelikeRoomType.Stairs ? new Color(1f, 0.42f, 0.35f)
                    : Color.black;
                if (minimapMarkerStyle == null)
                {
                    minimapMarkerStyle = new GUIStyle(GUI.skin.label);
                    minimapMarkerStyle.alignment = TextAnchor.MiddleCenter;
                    minimapMarkerStyle.fontSize = 16;
                    minimapMarkerStyle.fontStyle = FontStyle.Bold;
                }
                GUI.Label(roomRect, marker, minimapMarkerStyle);
                GUI.color = old;
            }
        }

    }

    private void DrawMushroomCounter()
    {
        float size = Mathf.Min(240f, Screen.width - 100f, Screen.height - 120f);
        size = Mathf.Max(150f, size);
        Rect frame = new Rect(Screen.width - size - 140f, 50f, size, size);

        // Счётчик грибов остаётся видимым, даже когда миникарта скрыта.
        Rect mushroomRect = new Rect(frame.x + 2f, frame.yMax + 5f, 75f, 75f);
        if (roomGenerator != null)
            DrawSpriteFit(roomGenerator.MushroomSprite, mushroomRect);

        if (mushroomCountStyle == null)
        {
            mushroomCountStyle = new GUIStyle(GUI.skin.label);
            mushroomCountStyle.alignment = TextAnchor.MiddleLeft;
            mushroomCountStyle.fontSize = 45;
            mushroomCountStyle.fontStyle = FontStyle.Bold;
            mushroomCountStyle.normal.textColor = Color.white;
        }

        Rect countRect = new Rect(mushroomRect.xMax + 4f, mushroomRect.y + 15f,
            150f, 55f);
        GUI.Label(countRect, PlayerRunData.EnsureInstance().Mushrooms.ToString(),
            mushroomCountStyle);
    }

    private static void DrawMiniMapRect(Rect rect, Color colour)
    {
        if (rect.width <= 0f || rect.height <= 0f) return;
        Color old = GUI.color;
        GUI.color = colour;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = old;
    }

    private static void DrawSpriteFrame(Sprite sprite, Rect destination)
    {
        if (sprite == null || sprite.texture == null)
        {
            GUI.Box(destination, GUIContent.none);
            return;
        }

        Texture2D texture = sprite.texture;
        Rect source = sprite.textureRect;
        float sourceBorderX = Mathf.Min(28f, source.width * 0.18f);
        float sourceBorderY = Mathf.Min(26f, source.height * 0.28f);
        float destinationBorderX = Mathf.Min(12f, destination.width * 0.12f);
        float destinationBorderY = Mathf.Min(12f, destination.height * 0.12f);

        FrameSourceX[0] = source.x;
        FrameSourceX[1] = source.x + sourceBorderX;
        FrameSourceX[2] = source.xMax - sourceBorderX;
        FrameSourceX[3] = source.xMax;
        FrameSourceY[0] = source.y;
        FrameSourceY[1] = source.y + sourceBorderY;
        FrameSourceY[2] = source.yMax - sourceBorderY;
        FrameSourceY[3] = source.yMax;
        FrameDestinationX[0] = destination.x;
        FrameDestinationX[1] = destination.x + destinationBorderX;
        FrameDestinationX[2] = destination.xMax - destinationBorderX;
        FrameDestinationX[3] = destination.xMax;
        FrameDestinationY[0] = destination.y;
        FrameDestinationY[1] = destination.y + destinationBorderY;
        FrameDestinationY[2] = destination.yMax - destinationBorderY;
        FrameDestinationY[3] = destination.yMax;

        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 3; column++)
            {
                Rect target = Rect.MinMaxRect(FrameDestinationX[column], FrameDestinationY[row],
                    FrameDestinationX[column + 1], FrameDestinationY[row + 1]);
                Rect uv = new Rect(FrameSourceX[column] / texture.width,
                    FrameSourceY[row] / texture.height,
                    (FrameSourceX[column + 1] - FrameSourceX[column]) / texture.width,
                    (FrameSourceY[row + 1] - FrameSourceY[row]) / texture.height);
                GUI.DrawTextureWithTexCoords(target, texture, uv, true);
            }
        }
    }

    private static void DrawSpriteFit(Sprite sprite, Rect destination)
    {
        if (sprite == null || sprite.texture == null) return;

        Texture2D texture = sprite.texture;
        Rect source = sprite.textureRect;
        float sourceAspect = source.width / Mathf.Max(1f, source.height);
        float destinationAspect = destination.width / Mathf.Max(1f, destination.height);
        Rect target = destination;

        if (sourceAspect > destinationAspect)
        {
            float fittedHeight = destination.width / sourceAspect;
            target.y += (destination.height - fittedHeight) * 0.5f;
            target.height = fittedHeight;
        }
        else
        {
            float fittedWidth = destination.height * sourceAspect;
            target.x += (destination.width - fittedWidth) * 0.5f;
            target.width = fittedWidth;
        }

        Rect uv = new Rect(
            source.x / texture.width,
            source.y / texture.height,
            source.width / texture.width,
            source.height / texture.height);
        GUI.DrawTextureWithTexCoords(target, texture, uv, true);
    }

    private void OnGUI()
    {
        if (inLobby || deathScreenShown) return;

        // The map is static GUI output; skip its layout work for input events.
        if (Event.current.type == EventType.Repaint)
        {
            if (showMiniMap)
                DrawMiniMap();

            DrawMushroomCounter();
        }

        if (shopOpen && activeMerchant != null)
            activeMerchant.DrawShopGUI(this);
    }
}