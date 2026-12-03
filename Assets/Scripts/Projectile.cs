using UnityEngine;

public enum ProjectileType
{
    PlayerProjectile,
    EnemyProjectile
}

public class Projectile : MonoBehaviour
{
    private Rigidbody2D rigidbody2d;
    public ProjectileType projType;
    [SerializeField] private float damage = 7f;
    [SerializeField] private AudioClip stubbingSound;

    [Header("Уничтожение")]
    [SerializeField] private bool destroyOffScreen = true;
    [SerializeField] private float screenMargin = 0.15f;
    [SerializeField] private float spawnGrace = 1.5f;
    [SerializeField] private float maxLife = 12f;

    private Camera cam;
    private float life;
    private bool enteredScreen;
    private bool passThroughUpperWall;
    private SpriteRenderer visualRenderer;
    private BoxCollider2D attackHitbox;
    private BoxCollider2D wallCollisionHitbox;
    private Vector3 originalVisualScale = Vector3.one;

    private void Awake()
    {
        rigidbody2d = GetComponent<Rigidbody2D>();
        cam = Camera.main;
        if (projType == ProjectileType.PlayerProjectile)
        {
            visualRenderer = GetComponentInChildren<SpriteRenderer>(true);
            if (visualRenderer != null)
                originalVisualScale = visualRenderer.transform.localScale;
            BuildPlayerHitboxes();
            if (rigidbody2d != null)
                rigidbody2d.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
        }
    }

    public void SetDamage(float value)
    {
        damage = Mathf.Max(0f, value);
    }

    public void SetVisual(Sprite sprite, float scaleMultiplier)
    {
        if (visualRenderer == null)
            visualRenderer = GetComponentInChildren<SpriteRenderer>(true);
        if (visualRenderer == null || sprite == null)
            return;

        visualRenderer.sprite = sprite;
        visualRenderer.transform.localScale = originalVisualScale *
            Mathf.Clamp(scaleMultiplier, 0.01f, 2f);
        ResizePlayerHitboxes();
    }

    private void BuildPlayerHitboxes()
    {
        // Disable the prefab's old collider(s), then create two independent sensors:
        // the full visual-sized attack box and the tiny wall-contact box.
        Collider2D[] oldColliders = GetComponentsInChildren<Collider2D>(true);
        for (int i = 0; i < oldColliders.Length; i++)
            if (oldColliders[i] != null)
                oldColliders[i].enabled = false;

        Transform attackTransform = transform.Find("Attack Hitbox");
        if (attackTransform == null)
        {
            GameObject attackObject = new GameObject("Attack Hitbox");
            attackObject.layer = gameObject.layer;
            attackTransform = attackObject.transform;
            attackTransform.SetParent(transform, false);
        }
        attackHitbox = attackTransform.GetComponent<BoxCollider2D>();
        if (attackHitbox == null)
            attackHitbox = attackTransform.gameObject.AddComponent<BoxCollider2D>();
        attackHitbox.isTrigger = true;

        ProjectileHitboxForwarder attackForwarder =
            attackTransform.GetComponent<ProjectileHitboxForwarder>();
        if (attackForwarder == null)
            attackForwarder = attackTransform.gameObject.AddComponent<ProjectileHitboxForwarder>();
        attackForwarder.Initialize(this, false);

        Transform collisionTransform = transform.Find("Wall Collision Hitbox • 2px");
        if (collisionTransform == null)
        {
            GameObject collisionObject = new GameObject("Wall Collision Hitbox • 2px");
            collisionObject.layer = gameObject.layer;
            collisionTransform = collisionObject.transform;
            collisionTransform.SetParent(transform, false);
        }
        wallCollisionHitbox = collisionTransform.GetComponent<BoxCollider2D>();
        if (wallCollisionHitbox == null)
            wallCollisionHitbox = collisionTransform.gameObject.AddComponent<BoxCollider2D>();
        wallCollisionHitbox.isTrigger = true;

        ProjectileHitboxForwarder wallForwarder =
            collisionTransform.GetComponent<ProjectileHitboxForwarder>();
        if (wallForwarder == null)
            wallForwarder = collisionTransform.gameObject.AddComponent<ProjectileHitboxForwarder>();
        wallForwarder.Initialize(this, true);

        ResizePlayerHitboxes();
    }

    private void ResizePlayerHitboxes()
    {
        if (attackHitbox == null || wallCollisionHitbox == null)
            return;

        Bounds bounds = visualRenderer != null
            ? visualRenderer.bounds
            : new Bounds(transform.position, new Vector3(0.2f, 0.2f, 0.1f));
        Vector3 localCentre = transform.InverseTransformPoint(bounds.center);
        Vector3 parentScale = transform.lossyScale;

        attackHitbox.transform.localPosition = localCentre;
        attackHitbox.transform.localRotation = Quaternion.identity;
        attackHitbox.size = new Vector2(
            bounds.size.x / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
            bounds.size.y / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)));

        wallCollisionHitbox.transform.localPosition = localCentre;
        wallCollisionHitbox.transform.localRotation = Quaternion.identity;

        float pixelsPerUnit = 100f;
        if (cam == null) cam = Camera.main;
        if (cam != null && cam.orthographic)
            pixelsPerUnit = Mathf.Max(1f, cam.pixelHeight) /
                Mathf.Max(0.01f, cam.orthographicSize * 2f);
        float twoPixelsWorld = 2f / pixelsPerUnit;
        wallCollisionHitbox.size = new Vector2(
            twoPixelsWorld / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
            twoPixelsWorld / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)));
    }

    public void Launch(Vector2 direction, float force)
    {
        if (projType == ProjectileType.PlayerProjectile)
        {
            destroyOffScreen = false;
            maxLife = 0f;
        }

        Vector2 shotDirection = direction.sqrMagnitude > 0.0001f
            ? direction.normalized : Vector2.up;
        passThroughUpperWall = projType == ProjectileType.PlayerProjectile &&
            shotDirection.y <= 0.05f;
        if (rigidbody2d != null)
            rigidbody2d.AddForce(shotDirection * force);
    }

    private void Update()
    {
        life += Time.deltaTime;
        if (maxLife > 0f && life > maxLife)
        {
            Destroy(gameObject);
            return;
        }

        if (!destroyOffScreen)
            return;
        if (cam == null) cam = Camera.main;
        if (cam == null) return;

        Vector3 vp = cam.WorldToViewportPoint(transform.position);
        bool inside = vp.z > 0f
            && vp.x > -screenMargin && vp.x < 1f + screenMargin
            && vp.y > -screenMargin && vp.y < 1f + screenMargin;
        if (inside) enteredScreen = true;
        else if (enteredScreen || life > spawnGrace) Destroy(gameObject);
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        // Enemy projectiles still use their original full-size prefab collider.
        if (projType != ProjectileType.EnemyProjectile || other == null)
            return;
        if (!other.CompareTag("Player"))
            return;

        if (AudioManager.instance != null)
            AudioManager.instance.PlaySoundFXClip(stubbingSound, transform, 0.5f);
        PlayerHealth playerHealth = other.GetComponentInParent<PlayerHealth>();
        if (playerHealth != null)
            playerHealth.TakeDamage(damage);
        Destroy(gameObject);
    }

    public void HandleHitboxCollision(Collider2D other, bool wallSensor)
    {
        if (other == null || projType != ProjectileType.PlayerProjectile)
            return;
        if (other.CompareTag("Parry"))
            return;

        if (wallSensor)
        {
            if (other.CompareTag("Wall") && !other.isTrigger)
            {
                if (passThroughUpperWall && other.name.StartsWith("Верхняя стена"))
                    return;
                Destroy(gameObject);
            }
            return;
        }

        GhostEnemy ghost = other.GetComponentInParent<GhostEnemy>();
        Boss boss = other.GetComponentInParent<Boss>();
        if (other.CompareTag("Enemy") || ghost != null || boss != null)
        {
            if (ghost != null)
                ghost.TakeDamage(damage);
            else if (boss != null)
                boss.TakeDamage(damage);
            Destroy(gameObject);
        }
    }

    public void Reflect(Vector2 reflectDirection, float force)
    {
        float angle = Mathf.Atan2(reflectDirection.y, reflectDirection.x) *
            Mathf.Rad2Deg - 90f;
        transform.eulerAngles = new Vector3(0f, 0f, angle);
        if (rigidbody2d == null) rigidbody2d = GetComponent<Rigidbody2D>();
        if (rigidbody2d == null) return;
        rigidbody2d.linearVelocity = Vector2.zero;
        rigidbody2d.AddForce(reflectDirection.normalized * force);
    }
}

public class ProjectileHitboxForwarder : MonoBehaviour
{
    private Projectile owner;
    private bool wallSensor;

    public void Initialize(Projectile projectile, bool isWallSensor)
    {
        owner = projectile;
        wallSensor = isWallSensor;
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (owner != null)
            owner.HandleHitboxCollision(other, wallSensor);
    }
}
