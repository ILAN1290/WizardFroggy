using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Tilemaps;
using Unity.VisualScripting;
public class PlayerController : MonoBehaviour
{
    [Header("Movement Settings")]
    public float moveSpeed = 5f;
    private Vector2 movement;
    private Vector2 externalVelocity;
    private Vector2 pendingExternalForce;
    private Vector2 windVelocity;
    private Vector2 pendingWindForce;
    private Vector2 lookDirection = new Vector2(0, 1);  
    public Vector2 FacingDirection => lookDirection == Vector2.zero ? Vector2.up : lookDirection.normalized;
    private Rigidbody2D rb;
    private BoxCollider2D movementCollider;
    private BoxCollider2D pickupCollider;
    private float speedPotionMultiplier = 1f;
    private Coroutine speedPotionRoutine;
    private PlayerRunData runData;
    private Vector2 lastAnimatorDirection = new Vector2(float.NaN, float.NaN);
    private float lastAnimatorSpeed = -1f;

    /// <summary>
    /// Thin collider at the bottom of the sprite, used for movement and
    /// world-object occlusion. The original Player collider remains for hits.
    /// </summary>
    public Collider2D MovementCollider => movementCollider;
    public Collider2D HurtboxCollider => GetComponent<Collider2D>();


    [Header("Invincibility Settings")]
    [SerializeField] private float speedMultiplier = 2.1f;
    [HideInInspector] public bool isInvincible = false;
    public bool canBeInvincible;

    [Header("Projectile Settings")]
    [SerializeField] private float projectileCooldown = 0.3f;
    private float projectileForce = 1000f;
    public GameObject projectilePrefab;
    public bool canShoot;
    Vector2 projectileDirection = new Vector2(0, 1);
    private float cooldownTimer;

    private enum AttackSpell { BasicBolt, Meteor, Flame }
    [Header("Выбор заклинания")]
    [SerializeField] private Sprite spellSlotBackgroundSprite;
    [SerializeField] private Sprite spellNormalFrame;
    [SerializeField] private Sprite spellSelectedFrame;
    [SerializeField] private Sprite meteorSpellIcon;
    [SerializeField] private Sprite flameSpellIcon;
    [SerializeField] private Sprite meteorProjectileSprite;
    [SerializeField] private Sprite flameEffectSprite;
    [SerializeField] private TileBase flameFloorTile;
    [SerializeField, Min(1.1f)] private float meteorManaCostMultiplier = 2.3f;
    [SerializeField, Range(0.1f, 1f)] private float meteorDamageMultiplier = 0.78f;
    [SerializeField, Min(1f)] private float meteorFallHeight = 6f;
    [SerializeField, Min(0.1f)] private float meteorFallDuration = 0.55f;
    [SerializeField, Min(0.1f)] private float meteorImpactRadius = 0.85f;
    [SerializeField, Min(0.1f)] private float meteorFireDuration = 0.8f;
    [SerializeField, Min(1)] private int flameLengthTiles = 3;
    [SerializeField, Min(1)] private int flameMaxWidthTiles = 5;
    [SerializeField, Min(0f)] private float flameDamagePerSecond = 16f;
    [SerializeField, Min(0f)] private float flameManaPerSecond = 24f;
    [SerializeField, Min(0.05f)] private float flameDamageInterval = 0.14f;

    private AttackSpell selectedSpell = AttackSpell.BasicBolt;
    private AttackSpell hoveredSpell = AttackSpell.BasicBolt;
    private Vector2 spellSelectorAnchorScreenPosition;
    private bool spellSelectorWasOpen;
    private GameObject flameTilemapRoot;
    private Tilemap flameTilemap;
    private float nextFlameDamageTime;
    private float nextFlameSparkTime;


    [Header("Parry")]
    [SerializeField] private Vector3 shieldScale = new Vector3(2f, 2f, 2f); // ������ ����
    public bool canParry;
    [HideInInspector] public Parry parry;

    //Mana
    [Header("Mana")]
    [SerializeField] private PlayerMana mana;
    [SerializeField] private float spendingManaByInvincibilityBySecond = 10f;
    [SerializeField] private float spendingManaByParry = 10f;

    [Header("Sound")]
    [SerializeField] private AudioClip ballLightningSound;
    [SerializeField] private AudioClip chargeSound;
    [SerializeField] private AudioClip meteorExplosionSound;
    [SerializeField] private AudioClip flameSound;
    private AudioSource audioSource;
    private AudioSource flameAudioSource;


    //Animations
    [HideInInspector] public Animator animator;

    //ABC
    [HideInInspector] public bool hasABC;

    //Health
    private PlayerHealth playerHealth;
    private SpriteRenderer playerSpriteRenderer;

    [Header("TEST")]
    [SerializeField] private bool TEST_hp;
    [SerializeField] private bool TEST_dmg;
    [SerializeField] private bool TEST_mana;


    void Start()
    {
        rb = GetComponent<Rigidbody2D>();
        if (rb != null)
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;
        runData = PlayerRunData.EnsureInstance();
        parry = GetComponentInChildren<Parry>();
        animator = GetComponent<Animator>();
        cooldownTimer = projectileCooldown;
        audioSource = GetComponent<AudioSource>(); 
        playerHealth = GetComponent<PlayerHealth>();
        playerSpriteRenderer = GetComponent<SpriteRenderer>();
        InitializeMovementHitbox();
        StartCoroutine(ApplyTestSettings());
    }

    private IEnumerator ApplyTestSettings()
    {
        // Wait one frame so PlayerHealth and PlayerMana finish their own Start methods.
        yield return null;

        if (TEST_hp && playerHealth != null)
            playerHealth.ApplyTestHealth();
        if (TEST_mana && mana != null)
            mana.ApplyTestMana();
    }

    private void InitializeMovementHitbox()
    {
        // The original Player-tagged collider remains enabled for projectiles,
        // attacks and doorway triggers, but no longer blocks physical movement.
        Collider2D hitReactionCollider = GetComponent<Collider2D>();
        if (hitReactionCollider != null)
            hitReactionCollider.isTrigger = true;

        SpriteRenderer spriteRenderer = GetComponent<SpriteRenderer>();
        if (spriteRenderer == null)
        {
            SpriteRenderer[] childRenderers = GetComponentsInChildren<SpriteRenderer>(true);
            float largestArea = 0f;
            for (int i = 0; i < childRenderers.Length; i++)
            {
                SpriteRenderer candidate = childRenderers[i];
                if (candidate == null || candidate.sprite == null || !candidate.enabled)
                    continue;

                float area = candidate.bounds.size.x * candidate.bounds.size.y;
                if (area > largestArea)
                {
                    largestArea = area;
                    spriteRenderer = candidate;
                }
            }
        }

        if (spriteRenderer == null || spriteRenderer.sprite == null)
            return;

        Bounds spriteBounds = spriteRenderer.bounds;
        Camera camera = Camera.main;
        float pixelsPerWorldUnitY = camera != null && camera.orthographic
            ? (camera.pixelHeight > 0 ? camera.pixelHeight : Mathf.Max(1, Screen.height)) /
                Mathf.Max(0.01f, camera.orthographicSize * 2f)
            : Mathf.Max(1, Screen.height) / 12f;

        const float movementHitboxHeightPixels = 9f;
        const float movementHitboxWidthRatio = 0.66f;
        const float movementHitboxDownOffsetPixels = 2.1f;

        // Small lower-body hurtbox: only visible, close contacts can hurt the frog.
        BoxCollider2D hurtbox = hitReactionCollider as BoxCollider2D;
        if (hurtbox != null)
        {
            Vector3 hurtScale = transform.lossyScale;
            hurtbox.size = new Vector2(
                spriteBounds.size.x * 0.43f / Mathf.Max(0.001f, Mathf.Abs(hurtScale.x)),
                spriteBounds.size.y * 0.14f / Mathf.Max(0.001f, Mathf.Abs(hurtScale.y)));
            Vector3 hurtCentre = new Vector3(
                spriteBounds.center.x,
                spriteBounds.min.y + spriteBounds.size.y * 0.18f,
                transform.position.z);
            hurtbox.offset = transform.InverseTransformPoint(hurtCentre);
            hurtbox.isTrigger = true;
        }
        float movementHitboxHeight = movementHitboxHeightPixels /
            Mathf.Max(1f, pixelsPerWorldUnitY);
        float movementHitboxWidth = spriteBounds.size.x * movementHitboxWidthRatio;

        Vector3 worldCentre = new Vector3(
            spriteBounds.center.x,
            spriteBounds.min.y + movementHitboxHeight * 0.5f -
                movementHitboxDownOffsetPixels / Mathf.Max(1f, pixelsPerWorldUnitY),
            transform.position.z);
        Vector3 localCentre = transform.InverseTransformPoint(worldCentre);
        Vector3 parentScale = transform.lossyScale;

        GameObject movementHitboxObject = new GameObject("Movement Hitbox • 9px");
        movementHitboxObject.layer = gameObject.layer;
        movementHitboxObject.transform.SetParent(transform, false);
        movementHitboxObject.transform.localPosition = localCentre;
        movementHitboxObject.transform.localRotation = Quaternion.identity;

        movementCollider = movementHitboxObject.AddComponent<BoxCollider2D>();
        movementCollider.size = new Vector2(
            movementHitboxWidth / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
            movementHitboxHeight / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)));
        movementCollider.isTrigger = false;

        // A separate trigger covers the entire visible frog sprite for floor loot.
        GameObject pickupHitboxObject = new GameObject("Pickup Hitbox • Full Sprite");
        pickupHitboxObject.layer = gameObject.layer;
        pickupHitboxObject.transform.SetParent(transform, false);
        pickupHitboxObject.transform.localPosition =
            transform.InverseTransformPoint(spriteBounds.center);
        pickupHitboxObject.transform.localRotation = Quaternion.identity;

        pickupCollider = pickupHitboxObject.AddComponent<BoxCollider2D>();
        pickupCollider.size = new Vector2(
            spriteBounds.size.x / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
            spriteBounds.size.y / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)));
        pickupCollider.isTrigger = true;
    }

    private void Shoot()
    {
        InputManager input = InputManager.instance;
        if (input == null || !canShoot || isInvincible || mana == null)
        {
            StopFlame();
            return;
        }

        if (input.SpellSelectorHeld)
        {
            StopFlame();
            return;
        }

        if (selectedSpell == AttackSpell.Flame)
        {
            if (input.ShootHeld)
                UseFlame();
            else
                StopFlame();
            return;
        }

        StopFlame();
        if (!input.ShootInput)
            return;

        if (runData == null)
            runData = PlayerRunData.EnsureInstance();

        float cost = runData.ProjectileManaCost *
            (selectedSpell == AttackSpell.Meteor ? meteorManaCostMultiplier : 1f);
        if (mana.CurrentMana >= cost)
            Launch(selectedSpell);
    }

    public void ApplySpeedPotion(float multiplier, float duration)
    {
        if (speedPotionRoutine != null)
            StopCoroutine(speedPotionRoutine);

        speedPotionRoutine = StartCoroutine(
            SpeedPotionRoutine(multiplier, duration));
    }

    private IEnumerator SpeedPotionRoutine(float multiplier, float duration)
    {
        speedPotionMultiplier = Mathf.Max(1f, multiplier);
        yield return new WaitForSeconds(Mathf.Max(0.01f, duration));
        speedPotionMultiplier = 1f;
        speedPotionRoutine = null;
    }

    private void OnDisable()
    {
        StopFlame();
        if (speedPotionRoutine != null)
        {
            StopCoroutine(speedPotionRoutine);
            speedPotionRoutine = null;
        }
        speedPotionMultiplier = 1f;
    }

    // Adds physics forces without letting the movement controller erase them
    // on the next FixedUpdate (used by wind, knockback and boss abilities).
    public void AddExternalForce(Vector2 force)
    {
        pendingExternalForce += force * Time.deltaTime;
    }

    // Wind is bounded so it pushes strongly without taking permanent control from input.
    public void AddWindForce(Vector2 force)
    {
        pendingWindForce += force * Time.deltaTime;
    }

    // Boss wind is a temporary external force. Clear both accumulated and pending
    // values when the attack ends so the player does not keep drifting afterwards.
    public void ClearWindForce()
    {
        windVelocity = Vector2.zero;
        pendingWindForce = Vector2.zero;
    }

    private void Parry()
    {
        if (InputManager.instance.ParryInput && !isInvincible && canParry && mana.CurrentMana >= spendingManaByParry)
        {
            parry.Activate(shieldScale, spendingManaByParry);
        }
    }
    private void Move()
    {
        movement = InputManager.instance.PlayerMovement;
        if(!Mathf.Approximately(movement.x, 0.0f) || !Mathf.Approximately(movement.y, 0.0f))
        {
            lookDirection = movement; 
        }

        if (animator == null) return;

        float movementSpeed = movement.magnitude;
        if (lookDirection != lastAnimatorDirection)
        {
            animator.SetFloat("MoveX", lookDirection.x);
            animator.SetFloat("MoveY", lookDirection.y);
            lastAnimatorDirection = lookDirection;
        }

        if (!Mathf.Approximately(movementSpeed, lastAnimatorSpeed))
        {
            animator.SetFloat("Speed", movementSpeed);
            lastAnimatorSpeed = movementSpeed;
        }

    }
    private bool HasNearbyInteractable()
    {
        Collider2D[] nearby = Physics2D.OverlapCircleAll(transform.position, 2.6f);
        for (int i = 0; i < nearby.Length; i++)
        {
            Collider2D hit = nearby[i];
            if (hit == null) continue;
            if (hit.GetComponentInParent<RoguelikeMerchant>() != null ||
                hit.GetComponentInParent<Book>() != null)
                return true;
        }
        return false;
    }

    private void Invincibility()
    {
        if (InputManager.instance != null &&
            InputManager.instance.InteractionInput && HasNearbyInteractable())
        {
            if (isInvincible)
            {
                if (audioSource != null)
                {
                    audioSource.clip = null;
                    audioSource.loop = false;
                    audioSource.volume = 1f;
                    audioSource.Stop();
                }
                isInvincible = false;
                if (mana != null) mana.isSpending = false;
                if (animator != null) animator.SetBool("Is Invincible", false);
            }
            return;
        }

        if(canBeInvincible)
        {
            if (InputManager.instance.InvincibilityInput && mana.CurrentMana >= 1f)
            {
                
                audioSource.clip = ballLightningSound;
                audioSource.volume = 0.3f;
                audioSource.loop = true;
                audioSource.Play();
                isInvincible = true;
                mana.isSpending = true;
                animator.SetBool("Is Invincible", true);
            }
            if (InputManager.instance.InvincibilityRelease || InputManager.PlayerInput.currentActionMap.name != "Player" || mana.CurrentMana <= 1f)
            {
                audioSource.clip = null;
                audioSource.loop = false;
                audioSource.volume = 1f;
                audioSource.Stop();
                isInvincible = false;
                mana.isSpending = false;
                animator.SetBool("Is Invincible", false);

            }
        }
        
    }
    void Update()
    {
        HandleSpellSelector();
        Move();
        Shoot();
        Invincibility();
        Parry();


        if (cooldownTimer != projectileCooldown)
        {
            cooldownTimer = Mathf.Clamp(cooldownTimer + Time.deltaTime, 0, projectileCooldown);
        }       
    }


    void FixedUpdate()
    {
        externalVelocity += pendingExternalForce / Mathf.Max(0.01f, rb.mass);
        pendingExternalForce = Vector2.zero;

        // External impulses decay naturally, but remain additive to player input.
        externalVelocity *= Mathf.Exp(-1.5f * Time.fixedDeltaTime);
        externalVelocity = Vector2.ClampMagnitude(externalVelocity, 6f);

        windVelocity += pendingWindForce / Mathf.Max(0.01f, rb.mass);
        pendingWindForce = Vector2.zero;
        windVelocity *= Mathf.Exp(-3.5f * Time.fixedDeltaTime);
        windVelocity = Vector2.ClampMagnitude(windVelocity, Mathf.Max(0f, moveSpeed * 0.75f));

        Vector2 controlledVelocity = movement.normalized *
            moveSpeed * speedPotionMultiplier;
        if (isInvincible)
        {
            controlledVelocity *= speedMultiplier;
            mana.SpendMana(spendingManaByInvincibilityBySecond * Time.fixedDeltaTime);
        }

        if (rb != null)
            rb.linearVelocity = controlledVelocity + externalVelocity + windVelocity;
    }
    private void Launch(AttackSpell spell)
    {
        float manaCost = runData.ProjectileManaCost *
            (spell == AttackSpell.Meteor ? meteorManaCostMultiplier : 1f);
        if (cooldownTimer < projectileCooldown || mana.CurrentMana < manaCost)
            return;

        if (AudioManager.instance != null)
            AudioManager.instance.PlaySoundFXClip(chargeSound, transform, 0.1f);

        cooldownTimer = 0f;
        mana.SpendMana(manaCost);

        PlayerEffects effects = GetComponent<PlayerEffects>();
        float damageMultiplier = effects != null ? effects.DamageMultiplier : 1f;
        float spellDamage = runData.StaffDamage * damageMultiplier;

        if (spell == AttackSpell.Meteor)
        {
            // This is a falling world-space meteor, not a reskinned magic bolt.
            // It uses the same meteor sprite, falling arc, shadow and impact
            // sequence as the boss, scaled down to roughly half size.
            StartCoroutine(SpawnPlayerMeteor(
                GetMouseAimPoint(),
                TEST_dmg ? 10000f : spellDamage * meteorDamageMultiplier));
            return;
        }

        Vector3 spawnPosition = playerSpriteRenderer != null
            ? playerSpriteRenderer.bounds.center
            : rb != null ? (Vector3)rb.worldCenterOfMass : transform.position;
        Transform projectileParent = RoguelikeSession.ProjectileRoot;
        GameObject projectileObject = projectileParent != null
            ? Instantiate(projectilePrefab, spawnPosition, Quaternion.identity, projectileParent)
            : Instantiate(projectilePrefab, spawnPosition, Quaternion.identity);
        Projectile projectile = projectileObject.GetComponent<Projectile>();
        if (projectile == null)
        {
            Destroy(projectileObject);
            return;
        }

        projectile.SetDamage(TEST_dmg ? 10000f : spellDamage);
        projectile.Launch(GetMouseAimDirection(spawnPosition), projectileForce);
    }

    private Vector2 GetMouseAimPoint()
    {
        if (Mouse.current == null || Camera.main == null)
            return (Vector2)transform.position + FacingDirection * 3f;

        Vector3 world = Camera.main.ScreenToWorldPoint(Mouse.current.position.ReadValue());
        return world;
    }

    private Vector2 GetMouseAimDirection(Vector3 origin)
    {
        Vector2 direction = GetMouseAimPoint() - (Vector2)origin;
        return direction.sqrMagnitude > 0.0001f ? direction.normalized : FacingDirection;
    }

    private IEnumerator SpawnPlayerMeteor(Vector2 ground, float damage)
    {
        Sprite rockSprite = meteorProjectileSprite != null
            ? meteorProjectileSprite : meteorSpellIcon;
        if (rockSprite == null)
        {
            Debug.LogWarning("Player meteor: assign the boss Meteor 1 sprite in the Inspector.");
            yield break;
        }

        GameObject root = new GameObject("Frog Meteor Strike");
        root.transform.position = Vector3.zero;

        // Boss-style ground shadow telegraph.
        SpriteRenderer shadow = CreateSpellFxSprite(
            root.transform, BossFx.GetShadowSprite(), ground, meteorImpactRadius * 2f, 2,
            new Color(0.04f, 0.02f, 0f, 0.12f));
        Vector3 shadowFullScale = shadow.transform.localScale;
        shadow.transform.localScale = shadowFullScale * 0.28f;

        Vector2 from = ground + BossFx.Rotate(Vector2.up, 22f) * meteorFallHeight;
        SpriteRenderer glow = CreateSpellFxSprite(
            root.transform, BossFx.GetDotSprite(), from, 1.0f, 19,
            new Color(1f, 0.48f, 0.12f, 0.52f));
        SpriteRenderer rock = CreateSpellFxSprite(
            root.transform, rockSprite, from, 0.65f, 20, Color.white);
        rock.transform.localScale *= 0.55f;

        const float telegraphDuration = 0.42f;
        float telegraphElapsed = 0f;
        while (telegraphElapsed < telegraphDuration)
        {
            telegraphElapsed += Time.deltaTime;
            float k = Mathf.Clamp01(telegraphElapsed / telegraphDuration);
            shadow.transform.localScale = Vector3.Lerp(
                shadowFullScale * 0.28f, shadowFullScale, k);
            Color shadowColor = shadow.color;
            shadowColor.a = Mathf.Lerp(0.12f, 0.58f, k);
            shadow.color = shadowColor;
            yield return null;
        }

        // Meteor enters from above-left, rotates while falling and grows to its
        // final size. Boss uses a 1.3-unit rock; the player's is 0.65 units.
        float fallElapsed = 0f;
        float spinDirection = Random.value < 0.5f ? 1f : -1f;
        Vector2 fallDirection = (ground - from).normalized;
        float nextTrailSpark = 0f;

        while (fallElapsed < meteorFallDuration)
        {
            float dt = Time.deltaTime;
            fallElapsed += dt;
            float k = Mathf.Clamp01(fallElapsed / Mathf.Max(0.01f, meteorFallDuration));
            Vector2 position = Vector2.Lerp(from, ground, k * k);

            rock.transform.position = position;
            rock.transform.Rotate(0f, 0f, 400f * spinDirection * dt);
            rock.transform.localScale = Vector3.one *
                (0.65f / Mathf.Max(0.01f, Mathf.Max(rockSprite.bounds.size.x,
                    rockSprite.bounds.size.y))) * Mathf.Lerp(0.55f, 1f, k);

            glow.transform.position = position;
            glow.transform.localScale = Vector3.one * Mathf.Lerp(0.18f, 0.95f, k);
            Color glowColor = glow.color;
            glowColor.a = 0.42f + 0.12f * Mathf.Sin(Time.time * 30f);
            glow.color = glowColor;

            if (fallElapsed >= nextTrailSpark)
            {
                nextTrailSpark = fallElapsed + 0.055f;
                SpawnMeteorSpark(root.transform,
                    position - fallDirection * Random.Range(0.08f, 0.24f) +
                    Random.insideUnitCircle * 0.08f,
                    -fallDirection * Random.Range(0.45f, 1.3f) +
                    Random.insideUnitCircle * 0.35f,
                    Random.Range(0.07f, 0.12f), Random.Range(0.18f, 0.32f));
            }

            yield return null;
        }

        rock.enabled = false;
        glow.enabled = false;
        shadow.enabled = false;

        if (meteorExplosionSound != null && AudioManager.instance != null)
            AudioManager.instance.PlaySoundFXClip(meteorExplosionSound, rock.transform, 0.7f);

        // Impact: small blast radius and a brief patch of the very same animated
        // floor-fire tile used by FireAttacks in the boss scene.
        ApplyMeteorDamage(ground, damage);

        LineRenderer impactRing = BossFx.CreateLine(
            new Color(1f, 0.72f, 0.28f, 0.9f), 0.09f, true, 21);
        impactRing.transform.SetParent(root.transform, false);

        GameObject poolGridRoot;
        Tilemap poolMap = CreateSpellTilemap(
            "Meteor Animated Fire Pool",
            ground - Vector2.one * 0.5f,
            Quaternion.identity,
            root.transform,
            2,
            out poolGridRoot);
        if (poolMap != null && poolGridRoot != null && flameFloorTile != null)
            PaintMeteorFirePool(poolMap, ground, 1.15f);

        for (int i = 0; i < 12; i++)
        {
            Vector2 velocity = Random.insideUnitCircle.normalized * Random.Range(0.8f, 2.0f);
            SpawnMeteorSpark(root.transform,
                ground + Random.insideUnitCircle * 0.18f,
                velocity, Random.Range(0.08f, 0.14f),
                Random.Range(0.22f, 0.42f));
        }

        float impactElapsed = 0f;
        const float ringDuration = 0.22f;
        while (impactElapsed < ringDuration)
        {
            impactElapsed += Time.deltaTime;
            float k = Mathf.Clamp01(impactElapsed / ringDuration);
            BossFx.SetCircle(impactRing, ground,
                meteorImpactRadius * Mathf.Lerp(0.25f, 1.45f, k), 32);
            BossFx.SetAlpha(impactRing, 0.9f * (1f - k));
            yield return null;
        }
        Destroy(impactRing.gameObject);

        float linger = Mathf.Max(0.1f, meteorFireDuration);
        float lingerElapsed = 0f;
        while (lingerElapsed < linger)
        {
            lingerElapsed += Time.deltaTime;
            if (poolMap != null)
            {
                Color fireColor = Color.white;
                fireColor.a = 1f - Mathf.Clamp01(lingerElapsed / linger);
                poolMap.color = fireColor;
            }
            yield return null;
        }

        Destroy(root);
    }

    private SpriteRenderer CreateSpellFxSprite(
        Transform parent, Sprite sprite, Vector2 worldPosition,
        float worldSize, int sortingOrder, Color color)
    {
        GameObject go = new GameObject("Meteor FX");
        go.transform.SetParent(parent, false);
        go.transform.position = worldPosition;

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.sharedMaterial = BossFx.SpriteMaterial;
        renderer.sortingLayerName = "Default";
        renderer.sortingOrder = sortingOrder;
        renderer.color = color;

        if (sprite != null)
        {
            float sourceSize = Mathf.Max(0.01f,
                Mathf.Max(sprite.bounds.size.x, sprite.bounds.size.y));
            go.transform.localScale = Vector3.one * (worldSize / sourceSize);
        }
        return renderer;
    }

    private void SpawnMeteorSpark(
        Transform parent, Vector2 position, Vector2 velocity,
        float worldSize, float duration)
    {
        SpriteRenderer sparkRenderer = CreateSpellFxSprite(
            parent, BossFx.GetDotSprite(), position, worldSize, 21,
            new Color(1f, 0.48f, 0.12f, 0.95f));
        SpellSparkParticle particle = sparkRenderer.gameObject.AddComponent<SpellSparkParticle>();
        particle.Initialize(velocity, duration);
    }

    private void ApplyMeteorDamage(Vector2 centre, float damage)
    {
        Collider2D[] hits = Physics2D.OverlapCircleAll(centre, meteorImpactRadius);
        HashSet<GhostEnemy> ghosts = new HashSet<GhostEnemy>();
        HashSet<Boss> bosses = new HashSet<Boss>();

        for (int i = 0; i < hits.Length; i++)
        {
            if (hits[i] == null) continue;
            GhostEnemy ghost = hits[i].GetComponentInParent<GhostEnemy>();
            if (ghost != null) ghosts.Add(ghost);
            Boss boss = hits[i].GetComponentInParent<Boss>();
            if (boss != null) bosses.Add(boss);
        }

        foreach (GhostEnemy ghost in ghosts)
            if (ghost != null) ghost.TakeDamage(damage);
        foreach (Boss boss in bosses)
            if (boss != null) boss.TakeDamage(damage);
    }

    private Tilemap CreateSpellTilemap(
        string objectName, Vector2 gridWorldPosition, Quaternion rotation,
        Transform parent, int sortingOrder, out GameObject gridRoot)
    {
        gridRoot = new GameObject(objectName + " Grid");
        if (parent != null)
            gridRoot.transform.SetParent(parent, false);
        gridRoot.transform.position = gridWorldPosition;
        gridRoot.transform.rotation = rotation;

        Grid grid = gridRoot.AddComponent<Grid>();
        grid.cellSize = Vector3.one;

        GameObject tilemapObject = new GameObject(objectName);
        tilemapObject.transform.SetParent(gridRoot.transform, false);
        Tilemap map = tilemapObject.AddComponent<Tilemap>();
        TilemapRenderer tilemapRenderer = tilemapObject.AddComponent<TilemapRenderer>();
        tilemapRenderer.sortingLayerName = "Default";
        tilemapRenderer.sortingOrder = sortingOrder;
        return map;
    }

    private void PaintMeteorFirePool(Tilemap map, Vector2 centre, float radius)
    {
        if (map == null || flameFloorTile == null) return;

        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                Vector2 cellCentre = centre + new Vector2(x, y);
                if ((cellCentre - centre).sqrMagnitude <= radius * radius)
                    map.SetTile(new Vector3Int(x, y, 0), flameFloorTile);
            }
        }
    }

        private void HandleSpellSelector()
    {
        InputManager input = InputManager.instance;
        if (input == null)
            return;

        if (input.SpellSelectorHeld)
        {
            // Capture the cursor position only once, on the frame Q is pressed.
            // The three spell slots remain anchored here while the mouse moves
            // freely between them to choose a spell.
            if (!spellSelectorWasOpen)
            {
                spellSelectorAnchorScreenPosition = Mouse.current != null
                    ? Mouse.current.position.ReadValue()
                    : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                spellSelectorWasOpen = true;
            }

            hoveredSpell = GetHoveredSpell();
        }
        else
        {
            if (input.SpellSelectorReleased)
            {
                // Recheck the pointer on the release frame, then apply selection.
                hoveredSpell = GetHoveredSpell();
                selectedSpell = hoveredSpell;
            }

            spellSelectorWasOpen = false;
        }
    }

    private Rect GetSpellSlotRect(int index, bool enlarged)
    {
        float size = enlarged ? 105f : 87f;
        float x = spellSelectorAnchorScreenPosition.x;
        float y = Screen.height - spellSelectorAnchorScreenPosition.y;

        Vector2 centre;
        if (index == 0)
            centre = new Vector2(x - 114f, y - 37.5f);
        else if (index == 1)
            centre = new Vector2(x + 27f, y - 112.5f);
        else
            centre = new Vector2(x + 27f, y + 37.5f);

        return new Rect(centre.x - size * 0.5f,
            centre.y - size * 0.5f, size, size);
    }

        private AttackSpell GetHoveredSpell()
    {
        Vector2 mouse = Mouse.current != null
            ? Mouse.current.position.ReadValue()
            : spellSelectorAnchorScreenPosition;
        Vector2 guiMouse = new Vector2(mouse.x, Screen.height - mouse.y);
        for (int i = 0; i < 3; i++)
        {
            if (GetSpellSlotRect(i, false).Contains(guiMouse))
                return (AttackSpell)i;
        }

        return selectedSpell;
    }

    private Sprite GetSpellIcon(AttackSpell spell)
    {
        if (spell == AttackSpell.Meteor)
            return meteorSpellIcon != null ? meteorSpellIcon : meteorProjectileSprite;
        if (spell == AttackSpell.Flame)
            return flameSpellIcon != null ? flameSpellIcon : flameEffectSprite;
        if (projectilePrefab != null)
        {
            SpriteRenderer iconRenderer = projectilePrefab.GetComponentInChildren<SpriteRenderer>(true);
            if (iconRenderer != null) return iconRenderer.sprite;
        }
        return null;
    }

    private static void DrawSpriteInRect(Sprite sprite, Rect rect)
    {
        if (sprite == null || sprite.texture == null) return;
        Rect source = sprite.textureRect;
        Rect uv = new Rect(source.x / sprite.texture.width,
            source.y / sprite.texture.height,
            source.width / sprite.texture.width,
            source.height / sprite.texture.height);
        GUI.DrawTextureWithTexCoords(rect, sprite.texture, uv, true);
    }

    private void OnGUI()
    {
        if (InputManager.instance == null || !InputManager.instance.SpellSelectorHeld)
            return;

        for (int i = 0; i < 3; i++)
        {
            AttackSpell spell = (AttackSpell)i;
            bool hovered = spell == hoveredSpell;
            Rect slot = GetSpellSlotRect(i, hovered);
            if (spellSlotBackgroundSprite != null)
                DrawSpriteInRect(spellSlotBackgroundSprite, slot);
            else
            {
                GUI.color = new Color(0.25f, 0.15f, 0.085f, 1f);
                GUI.DrawTexture(slot, Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            Sprite frame = spell == selectedSpell ? spellSelectedFrame : spellNormalFrame;
            if (frame != null)
                DrawSpriteInRect(frame, slot);

            float padding = hovered ? 19.5f : 16.5f;
            DrawSpriteInRect(GetSpellIcon(spell),
                new Rect(slot.x + padding, slot.y + padding,
                    slot.width - padding * 2f, slot.height - padding * 2f));
        }
    }

    private void UseFlame()
    {
        if (runData == null) runData = PlayerRunData.EnsureInstance();
        float dt = Time.deltaTime;
        if (dt <= 0f || mana.CurrentMana <= flameManaPerSecond * dt)
        {
            StopFlame();
            return;
        }

        mana.SpendMana(flameManaPerSecond * dt);
        StartFlameSound();

        Vector2 direction = GetMouseAimDirection(transform.position);
        if (direction.sqrMagnitude < 0.0001f)
            direction = FacingDirection;
        direction.Normalize();

        Vector2 origin = playerSpriteRenderer != null
            ? (Vector2)playerSpriteRenderer.bounds.center
            : (Vector2)transform.position;
        Vector2 perpendicular = new Vector2(-direction.y, direction.x);
        EnsureFlameTilemap(origin, direction);

        if (flameTilemap != null)
        {
            float flicker = 0.90f + 0.10f * Mathf.Sin(Time.time * 18f);
            flameTilemap.color = new Color(1f, flicker, flicker * 0.88f, 1f);
        }

        if (Time.time >= nextFlameDamageTime)
        {
            nextFlameDamageTime = Time.time + flameDamageInterval;
            float queryRadius = flameLengthTiles + flameMaxWidthTiles * 0.5f;
            Collider2D[] hits = Physics2D.OverlapCircleAll(
                origin + direction * (flameLengthTiles * 0.5f), queryRadius);
            HashSet<GhostEnemy> ghosts = new HashSet<GhostEnemy>();
            HashSet<Boss> bosses = new HashSet<Boss>();

            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D hit = hits[i];
                if (hit == null) continue;

                GhostEnemy ghost = hit.GetComponentInParent<GhostEnemy>();
                if (ghost != null && IsInsideIgniArea(
                    ghost.transform.position, origin, direction, perpendicular))
                    ghosts.Add(ghost);

                Boss boss = hit.GetComponentInParent<Boss>();
                if (boss != null && IsInsideIgniArea(
                    boss.transform.position, origin, direction, perpendicular))
                    bosses.Add(boss);
            }

            PlayerEffects effects = GetComponent<PlayerEffects>();
            float effectsMultiplier = effects != null ? effects.DamageMultiplier : 1f;
            float staffUpgradeMultiplier = runData.StaffDamage / 7.5f;
            float tickDamage = flameDamagePerSecond * staffUpgradeMultiplier *
                effectsMultiplier * flameDamageInterval;

            foreach (GhostEnemy ghost in ghosts)
                if (ghost != null) ghost.TakeDamage(tickDamage);
            foreach (Boss boss in bosses)
                if (boss != null) boss.TakeDamage(tickDamage);
        }

        if (Time.time >= nextFlameSparkTime)
        {
            nextFlameSparkTime = Time.time + 0.075f;
            EmitFlameSparks(
                origin + direction * (flameLengthTiles - 0.15f),
                direction, perpendicular);
        }
    }

    private bool IsInsideIgniArea(
        Vector2 target, Vector2 origin, Vector2 direction, Vector2 perpendicular)
    {
        Vector2 relative = target - origin;
        float forward = Vector2.Dot(relative, direction);
        float lateral = Mathf.Abs(Vector2.Dot(relative, perpendicular));
        if (forward < 0.15f || forward > flameLengthTiles + 0.35f)
            return false;

        float depth = Mathf.Clamp01(forward / Mathf.Max(1f, flameLengthTiles));
        float halfWidth = Mathf.Lerp(
            0.55f, flameMaxWidthTiles * 0.5f, depth);
        return lateral <= halfWidth;
    }

    private void EnsureFlameTilemap(Vector2 origin, Vector2 direction)
    {
        if (flameFloorTile == null)
            return;

        float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
        Vector2 perpendicular = new Vector2(-direction.y, direction.x);
        Vector2 gridPosition = origin - perpendicular * 0.5f;

        if (flameTilemapRoot == null || flameTilemap == null)
        {
            flameTilemap = CreateSpellTilemap(
                "Igni Animated Fire Fan",
                gridPosition,
                Quaternion.Euler(0f, 0f, angle),
                null,
                3,
                out flameTilemapRoot);

            // Three tile rows: one tile close to the frog, then three, then five.
            // The fan is animated by the same Tile asset used in the boss floor attack.
            int length = Mathf.Max(1, flameLengthTiles);
            int maxWidth = Mathf.Max(1, flameMaxWidthTiles);
            for (int depth = 0; depth < length; depth++)
            {
                float t = length <= 1 ? 1f : depth / (float)(length - 1);
                int halfWidth = Mathf.RoundToInt((maxWidth - 1) * 0.5f * t);
                for (int side = -halfWidth; side <= halfWidth; side++)
                    flameTilemap.SetTile(new Vector3Int(depth, side, 0), flameFloorTile);
            }
        }
        else
        {
            flameTilemapRoot.transform.position = gridPosition;
            flameTilemapRoot.transform.rotation = Quaternion.Euler(0f, 0f, angle);
        }
    }

    private void EmitFlameSparks(
        Vector2 centre, Vector2 direction, Vector2 perpendicular)
    {
        if (flameEffectSprite == null) return;

        for (int i = 0; i < 3; i++)
        {
            GameObject spark = new GameObject("Igni Ember");
            spark.transform.position = centre +
                perpendicular * Random.Range(-flameMaxWidthTiles * 0.45f,
                    flameMaxWidthTiles * 0.45f) +
                Random.insideUnitCircle * 0.18f;
            spark.transform.localScale = Vector3.one * Random.Range(0.045f, 0.085f);

            SpriteRenderer renderer = spark.AddComponent<SpriteRenderer>();
            renderer.sprite = flameEffectSprite;
            renderer.sortingLayerName = "Default";
            renderer.sortingOrder = 5;

            SpellSparkParticle particle = spark.AddComponent<SpellSparkParticle>();
            Vector2 velocity = direction * Random.Range(0.35f, 0.95f) +
                perpendicular * Random.Range(-0.9f, 0.9f) +
                Random.insideUnitCircle * 0.3f;
            particle.Initialize(velocity, Random.Range(0.2f, 0.38f));
        }
    }

    private void StartFlameSound()
    {
        if (flameSound == null || flameAudioSource != null || AudioManager.instance == null)
            return;

        flameAudioSource = AudioManager.instance.StartLoopSound(flameSound, transform, 0.45f);
    }

    private void StopFlameSound()
    {
        if (flameAudioSource == null)
            return;

        if (AudioManager.instance != null)
            AudioManager.instance.StopLoopSound(flameAudioSource);
        else
        {
            flameAudioSource.Stop();
            Destroy(flameAudioSource.gameObject);
        }
        flameAudioSource = null;
    }

    private void StopFlame()
    {
        StopFlameSound();
        if (flameTilemapRoot != null)
            Destroy(flameTilemapRoot);
        flameTilemapRoot = null;
        flameTilemap = null;
    }
}

public class SpellSparkParticle : MonoBehaviour
{
    private Vector2 velocity;
    private float lifetime;
    private float elapsed;
    private SpriteRenderer spriteRenderer;
    private Color initialColor;

    public void Initialize(Vector2 sparkVelocity, float duration)
    {
        velocity = sparkVelocity;
        lifetime = Mathf.Max(0.05f, duration);
        spriteRenderer = GetComponent<SpriteRenderer>();
        if (spriteRenderer != null) initialColor = spriteRenderer.color;
    }

    private void Update()
    {
        elapsed += Time.deltaTime;
        transform.position += (Vector3)(velocity * Time.deltaTime);
        velocity *= Mathf.Exp(-3f * Time.deltaTime);
        if (spriteRenderer != null)
        {
            Color color = initialColor;
            color.a = Mathf.Lerp(initialColor.a, 0f, elapsed / lifetime);
            spriteRenderer.color = color;
        }
        if (elapsed >= lifetime) Destroy(gameObject);
    }
}
