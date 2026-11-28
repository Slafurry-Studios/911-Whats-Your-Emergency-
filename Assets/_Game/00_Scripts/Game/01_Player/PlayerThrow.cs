using System.Linq;
using UnityEngine;
using Slafurry.Systems.InputHub;

/// <summary>
/// Throwing. The hotbar drag (HotbarDragThrow) drives it: while dragging a slot it shows an aim
/// line from the player to the cursor; on release the item flies from the player toward that
/// point and lands there (unless it hits a wall or the kidnapper first).
/// Auto aim: released near the kidnapper (or roughly toward him) with a clear line, the throw
/// locks onto him, leads his movement and aims a little past him so it still has speed when
/// it arrives. The aim line turns red while locked.
/// </summary>
public class PlayerThrow : MonoBehaviour
{
    [Header("Throw")]
    [Tooltip("Furthest an item can be thrown (world units).")]
    [SerializeField] private float _maxRange = 12f;
    [SerializeField] private float _minRange = 1.5f;
    [Tooltip("Spawn distance in front of the player.")]
    [SerializeField] private float _aimDistance = 0.8f;

    [Header("Aim Line")]
    [SerializeField] private Color _aimLineColor = new Color(1f, 0.85f, 0.3f, 0.8f);
    [SerializeField] private float _aimLineWidth = 0.06f;
    [SerializeField] private Material _aimLineMaterial; // optional; falls back to Sprites/Default
    [SerializeField] private Color _aimMarkerColor = new Color(1f, 1f, 1f, 0.55f);

    [Header("Auto Aim")]
    [SerializeField] private bool _autoAim = true;
    [Tooltip("Lock on when the release point is this close to the kidnapper (world units).")]
    [SerializeField] private float _assistRadius = 3.5f;
    [Tooltip("...or when it is within this angle of him, seen from the player.")]
    [SerializeField] private float _assistAngle = 25f;
    [Tooltip("Aim at least this far past him so the item is still flying fast when it reaches him.")]
    [SerializeField] private float _overshoot = 2.5f;
    [Tooltip("...and this fraction of the distance for far throws (arrives sooner, less to lead).")]
    [SerializeField] private float _overshootPerUnit = 0.4f;
    [SerializeField] private Color _lockColor = new Color(1f, 0.3f, 0.25f, 0.9f);

    private const float MarkerWorldSize = 1.0864f; // one level tile

    private PlayerInventory _inventory;
    private LineRenderer _aimLine;
    private SpriteRenderer _aimMarker;
    private bool _aiming;
    private KidnapperBrain _kidnapper;
    private KidnapperActions _kidnapperActions;
    private Collider2D _kidnapperBody; // the trigger a thrown item has to touch
    private int _wallMask;

    /// <summary>True while an aim is shown (a hotbar slot is being dragged).</summary>
    public bool IsAiming => _aiming;

    public bool CanThrow =>
        Controls.IsInputEnabled &&
        !GameOutcome.IsFinished &&
        (PlayerHide.Instance == null || !PlayerHide.Instance.IsHidden);

    private Collider2D _body;
    private float _lastOvershoot;

    private float Overshoot(float distance) => Mathf.Max(_overshoot, distance * _overshootPerUnit);

    private Vector2 KidnapperCenter => _kidnapperBody != null
        ? (Vector2)_kidnapperBody.bounds.center
        : (Vector2)_kidnapper.transform.position;

    // Throws start at her feet (the body collider), like interaction: against a top wall the
    // sprite centre is inside the wall and an item spawned there would stop dead.
    private Vector2 Origin
    {
        get
        {
            if (_body == null) _body = GetComponent<Collider2D>();
            return _body != null ? (Vector2)_body.bounds.center : (Vector2)transform.position;
        }
    }

    private void Awake()
    {
        _inventory = GetComponent<PlayerInventory>();
        _wallMask = LayerMask.GetMask("Collider");
    }

    /// <summary>Where the throw really goes for a release at target: locked onto the kidnapper
    /// (true) or simply toward the release point, clamped to range (false).</summary>
    private bool ResolveLanding(Vector2 target, out Vector2 landing)
    {
        Vector2 from = Origin;
        landing = ClampTarget(from, target);
        if (_kidnapper == null)
        {
            _kidnapper = FindObjectOfType<KidnapperBrain>();
            _kidnapperActions = _kidnapper != null ? _kidnapper.GetComponent<KidnapperActions>() : null;
            if (_kidnapper != null)
            {
                var cols = _kidnapper.GetComponentsInChildren<Collider2D>();
                _kidnapperBody = cols.FirstOrDefault(c => c.isTrigger) ?? cols.FirstOrDefault();
            }
        }
        if (!_autoAim || _kidnapper == null || !_kidnapper.isActiveAndEnabled) return false;
        Vector2 velocity = _kidnapperActions != null ? _kidnapperActions.Velocity : Vector2.zero;

        Vector2 kid = KidnapperCenter;
        float dist = Vector2.Distance(from, kid);
        if (dist < 0.5f || dist > _maxRange) return false;

        bool near = Vector2.Distance(target, kid) <= _assistRadius;
        bool toward = Vector2.Angle(target - from, kid - from) <= _assistAngle;
        if (!near && !toward) return false;
        if (Physics2D.Linecast(from, kid, _wallMask).collider != null) return false; // wall in the way

        // Lead him: item flies with linear drag toward a point L away, so it covers d after
        // t = -ln(1 - d/L) / Drag. Two passes are plenty.
        Vector2 aim = kid;
        for (int i = 0; i < 2; i++)
        {
            float d = Vector2.Distance(from, aim) - _aimDistance;
            float L = d + Overshoot(d);
            float t = d > 0f ? -Mathf.Log(1f - d / L) / ThrownItem.Drag : 0f;
            aim = kid + velocity * t;
        }
        Vector2 dir = (aim - from).normalized;
        _lastOvershoot = Overshoot(Vector2.Distance(from, aim));
        landing = aim + dir * _lastOvershoot;
        return true;
    }

    public bool CanThrowSlot(int slot)
    {
        if (!CanThrow || _inventory == null) return false;
        if (slot < 0 || slot >= _inventory.OtherItems.Count) return false;
        var item = _inventory.OtherItems[slot];
        return item != null && item.IsThrowable;
    }

    // ------------------------------------------------------------------ aim preview
    /// <summary>Show the aim from the player toward target (clamped to range).</summary>
    public void ShowAim(Vector2 target, Sprite icon)
    {
        if (_aimLine == null) CreateAimVisuals();
        _aiming = true;

        Vector2 from = Origin;
        bool locked = ResolveLanding(target, out Vector2 landing);
        Vector2 dir = (landing - from).normalized;
        if (locked) landing -= dir * _lastOvershoot; // show the line ending on him, not past him

        Color c = locked ? _lockColor : _aimLineColor;
        _aimLine.startColor = c;
        _aimLine.endColor = new Color(c.r, c.g, c.b, locked ? 0.7f : 0.2f);
        _aimMarker.color = locked ? _lockColor : _aimMarkerColor;

        _aimLine.gameObject.SetActive(true);
        _aimLine.SetPosition(0, from + dir * _aimDistance);
        _aimLine.SetPosition(1, landing);

        _aimMarker.gameObject.SetActive(icon != null);
        _aimMarker.sprite = icon;
        _aimMarker.transform.position = landing;
        if (icon != null) // about one level tile, like items on the floor
            _aimMarker.transform.localScale = Vector3.one * (MarkerWorldSize / Mathf.Max(0.01f, icon.bounds.size.x));
    }

    public void HideAim()
    {
        _aiming = false;
        if (_aimLine != null) _aimLine.gameObject.SetActive(false);
        if (_aimMarker != null) _aimMarker.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------ throw
    /// <summary>Throw the item in slot from the player toward target. Returns false if it can't.</summary>
    public bool ThrowSlot(int slot, Vector2 target)
    {
        HideAim();
        if (!CanThrowSlot(slot)) return false;

        var item = _inventory.OtherItems[slot];
        if (PlayerStamina.Instance != null && !PlayerStamina.Instance.TryDrain(item.ThrowEnergy))
        {
            Debug.Log($"[PlayerThrow] Not enough stamina to throw {item.ItemName} (need {item.ThrowEnergy}).");
            return false;
        }

        Vector2 from = Origin;
        bool locked = ResolveLanding(target, out Vector2 landing);
        Vector2 dir = (landing - from).normalized;
        if (dir.sqrMagnitude < 0.0001f) dir = Vector2.right;

        // Locked on at point-blank range: start the item close to her so it doesn't appear
        // already inside him (an item spawned inside his body never registers the hit).
        float spawnDistance = _aimDistance;
        if (locked)
        {
            float kidDistance = Vector2.Distance(from, KidnapperCenter);
            spawnDistance = Mathf.Clamp(kidDistance - 0.9f, 0.1f, _aimDistance);
        }
        Vector2 spawn = from + dir * spawnDistance;
        float travel = Mathf.Max(0.1f, Vector2.Distance(spawn, landing));
        float speed = travel * ThrownItem.Drag; // linear drag → stops ~speed/drag later

        // The exact object picked into this slot (keeps its sprite); else any collected one.
        var worldItem = _inventory.GetSlotWorldItem(slot);
        if (worldItem == null || worldItem.gameObject.activeSelf) worldItem = InteractItem.FindCollected(item);

        if (worldItem != null) ThrownItem.Throw(worldItem, spawn, dir, speed, gameObject);
        else ThrownItem.Spawn(item, spawn, dir, speed);

        _inventory.RemoveSlot(slot);
        return true;
    }

    private Vector2 ClampTarget(Vector2 from, Vector2 target)
    {
        Vector2 to = target - from;
        float d = to.magnitude;
        if (d < 0.0001f) return from + Vector2.right * _minRange;
        return from + to / d * Mathf.Clamp(d, _minRange, _maxRange);
    }

    private void CreateAimVisuals()
    {
        var lineGo = new GameObject("AimLine");
        _aimLine = lineGo.AddComponent<LineRenderer>();
        _aimLine.positionCount = 2;
        _aimLine.useWorldSpace = true;
        _aimLine.startWidth = _aimLineWidth;
        _aimLine.endWidth = _aimLineWidth * 0.5f;
        _aimLine.startColor = _aimLineColor;
        _aimLine.endColor = new Color(_aimLineColor.r, _aimLineColor.g, _aimLineColor.b, 0.2f);
        _aimLine.sortingOrder = 99;
        _aimLine.material = _aimLineMaterial != null
            ? _aimLineMaterial
            : new Material(Shader.Find("Sprites/Default"));

        var markerGo = new GameObject("AimMarker");
        _aimMarker = markerGo.AddComponent<SpriteRenderer>();
        _aimMarker.color = _aimMarkerColor;
        _aimMarker.sortingOrder = 100;

        HideAim();
    }

    private void OnDisable() => HideAim();

    private void OnDestroy()
    {
        if (_aimLine != null) Destroy(_aimLine.gameObject);
        if (_aimMarker != null) Destroy(_aimMarker.gameObject);
    }
}
