using UnityEngine;

public enum TowerDefenceGhostType
{
    White,
    Blue,
    Red,
    Black,
    Boss
}

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody2D), typeof(CircleCollider2D))]
public class TowerDefenceGhost : MonoBehaviour
{
    private TowerDefenceManager manager;
    private Rigidbody2D body;
    private Vector3[] route;
    private int waypointIndex;
    private float currentHealth;
    private float maximumHealth;
    private SpriteRenderer ghostVisualRenderer;
    private float moveSpeed;
    private float pathProgress;
    private bool finished;

    public TowerDefenceGhostType Type { get; private set; }
    public float CurrentHealth => Mathf.Max(0f, currentHealth);
    public float PathProgress => pathProgress;
    public bool IsAlive => !finished && currentHealth > 0f;

    public void Initialize(
        TowerDefenceManager owner,
        TowerDefenceGhostType type,
        Vector3[] selectedRoute,
        Sprite sprite,
        float health,
        float speed,
        float sizeMultiplier)
    {
        manager = owner;
        Type = type;
        route = selectedRoute;
        currentHealth = Mathf.Max(1f, health);
        maximumHealth = currentHealth;
        moveSpeed = Mathf.Max(0.05f, speed);
        waypointIndex = 1;
        pathProgress = 0f;
        finished = false;

        transform.position = route != null && route.Length > 0
            ? route[0]
            : Vector3.zero;

        body = GetComponent<Rigidbody2D>();
        body.bodyType = RigidbodyType2D.Kinematic;
        body.gravityScale = 0f;
        body.freezeRotation = true;
        body.simulated = true;
        // Synchronize the physics body with the spawn point immediately.
        // Otherwise the first physics tick can read the Rigidbody's old origin
        // while the Transform already shows the route's actual start.
        if (route != null && route.Length > 0)
            body.position = route[0];

        CircleCollider2D collider = GetComponent<CircleCollider2D>();
        collider.isTrigger = true;
        collider.radius = 0.34f * Mathf.Max(0.75f, sizeMultiplier);
        transform.localScale = Vector3.one;

        // Visual is a child so the root collider stays at the correct size.
        Transform visual = transform.Find("Ghost Visual");
        if (visual == null)
        {
            GameObject visualObject = new GameObject("Ghost Visual");
            visualObject.transform.SetParent(transform, false);
            visual = visualObject.transform;
        }

        SpriteRenderer renderer = visual.GetComponent<SpriteRenderer>();
        if (renderer == null)
            renderer = visual.gameObject.AddComponent<SpriteRenderer>();

        renderer.sprite = sprite;
        ghostVisualRenderer = renderer;
        renderer.color = GetTint(type);
        renderer.sortingLayerName = "Default";
        renderer.sortingOrder = 18;

        float sourceHeight = sprite != null
            ? Mathf.Max(0.001f, sprite.bounds.size.y)
            : 1f;
        float targetHeight = 0.72f * sizeMultiplier;
        visual.localScale = sprite != null
            ? Vector3.one * (targetHeight / sourceHeight)
            : Vector3.one * targetHeight;
    }

    private void FixedUpdate()
    {
        if (finished || route == null || route.Length == 0 || manager == null)
            return;

        float movementBudget = moveSpeed * Time.fixedDeltaTime;

        // Consume all waypoints reached during this physics step. Setting the
        // kinematic Rigidbody2D position directly avoids MovePosition getting
        // stuck when the scene's transform/physics sync is late.
        while (movementBudget > 0f && waypointIndex < route.Length)
        {
            Vector2 previous = body != null
                ? body.position
                : (Vector2)transform.position;
            Vector2 target = route[waypointIndex];
            float distance = Vector2.Distance(previous, target);

            if (distance <= 0.025f)
            {
                SetMovementPosition(target);
                waypointIndex++;
                continue;
            }

            Vector2 next = Vector2.MoveTowards(previous, target, movementBudget);
            float travelled = Vector2.Distance(previous, next);
            SetMovementPosition(next);
            pathProgress += travelled;
            movementBudget -= travelled;

            if (Vector2.Distance(next, target) <= 0.025f)
            {
                SetMovementPosition(target);
                waypointIndex++;
            }
            else
            {
                break;
            }
        }

        if (waypointIndex >= route.Length)
            ReachGrandpa();
    }

    private void SetMovementPosition(Vector2 position)
    {
        if (body != null)
            body.position = position;
        else
            transform.position = new Vector3(position.x, position.y, transform.position.z);
    }

    public void TakeDamage(float amount)
    {
        if (finished || amount <= 0f)
            return;

        if (manager != null)
            manager.PlayGhostHitSound();
        currentHealth = Mathf.Max(0f, currentHealth - amount);
        if (currentHealth <= 0f)
            Die();
    }

    private void Die()
    {
        if (finished)
            return;

        finished = true;
        if (manager != null)
            manager.OnGhostDefeated(this, transform.position);
        Destroy(gameObject);
    }

    private void ReachGrandpa()
    {
        if (finished)
            return;

        finished = true;
        if (manager != null)
            manager.OnGhostReachedGrandpa(this, CurrentHealth);
        Destroy(gameObject);
    }

    private void OnGUI()
    {
        if (!IsAlive || Camera.main == null || maximumHealth <= 0f)
            return;

        bool isBoss = Type == TowerDefenceGhostType.Boss;
        float worldTop = ghostVisualRenderer != null
            ? ghostVisualRenderer.bounds.max.y + (isBoss ? 0.18f : 0.12f)
            : transform.position.y + (isBoss ? 1.7f : 0.6f);
        Vector3 screen = Camera.main.WorldToScreenPoint(
            new Vector3(transform.position.x, worldTop, transform.position.z));
        if (screen.z < 0f)
            return;

        float barWidth = isBoss ? 150f : 66f;
        float barHeight = isBoss ? 11f : 7f;
        float x = screen.x - barWidth * 0.5f;
        float top = Screen.height - screen.y;

        GUI.color = new Color(0.04f, 0.04f, 0.06f, 0.9f);
        GUI.DrawTexture(new Rect(x - 2f, top - 2f, barWidth + 4f, barHeight + 4f),
            Texture2D.whiteTexture);

        float healthRatio = Mathf.Clamp01(currentHealth / maximumHealth);
        Color healthColor = isBoss
            ? new Color(1f, 0.78f, 0.14f, 1f)
            : healthRatio > 0.55f
                ? new Color(0.25f, 0.88f, 0.32f, 1f)
                : healthRatio > 0.25f
                    ? new Color(1f, 0.76f, 0.2f, 1f)
                    : new Color(1f, 0.24f, 0.2f, 1f);

        GUI.color = new Color(0.16f, 0.16f, 0.18f, 1f);
        GUI.DrawTexture(new Rect(x, top, barWidth, barHeight), Texture2D.whiteTexture);
        GUI.color = healthColor;
        GUI.DrawTexture(new Rect(x, top, barWidth * healthRatio, barHeight),
            Texture2D.whiteTexture);
        GUI.color = Color.white;

        GUIStyle hpStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = isBoss ? 14 : 12,
            fontStyle = FontStyle.Bold
        };
        hpStyle.normal.textColor = Color.white;
        string label = isBoss ? "БОСС " : "";
        label += Mathf.CeilToInt(currentHealth) + " / " +
            Mathf.CeilToInt(maximumHealth);
        GUI.Label(new Rect(x - 12f, top - (isBoss ? 22f : 19f), barWidth + 24f, 19f),
            label, hpStyle);
    }

    private static Color GetTint(TowerDefenceGhostType type)
    {
        switch (type)
        {
            case TowerDefenceGhostType.Blue:
                return new Color(0.48f, 0.72f, 1f, 1f);
            case TowerDefenceGhostType.Red:
                return new Color(1f, 0.36f, 0.36f, 1f);
            case TowerDefenceGhostType.Black:
                return new Color(0.12f, 0.12f, 0.16f, 1f);
            case TowerDefenceGhostType.Boss:
                return new Color(1f, 0.82f, 0.12f, 1f);
            default:
                return Color.white;
        }
    }
}
