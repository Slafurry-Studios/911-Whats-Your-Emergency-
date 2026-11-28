using UnityEngine;
using Slafurry.Core.Interface;

public class Door : BaseTrigger, IInteractable
{
    [Header("Door")]
    [SerializeField] private bool _startOpen = false;
    [SerializeField] private Sprite _openSprite;
    [SerializeField] private Sprite _closedSprite;
    [SerializeField] private Collider2D _physicsCollider;
    [SerializeField] private string _promptOpen = "Close Door";
    [SerializeField] private string _promptClosed = "Open Door";

    private SpriteRenderer _renderer;
    private bool _isOpen;

    public string InteractionPrompt => Locked && !_isOpen ? "Locked" : _isOpen ? _promptOpen : _promptClosed;

    /// <summary>Set by scripts (the tutorial): the player can't open it. The kidnapper still can (ForceOpen).</summary>
    public bool Locked { get; set; }

    public bool IsOpen => _isOpen;

    public bool CanInteract => CanTrigger();

    private void Awake()
    {
        _renderer = GetComponent<SpriteRenderer>();
        _isOpen = _startOpen;
        ApplyState();
    }

    public void Interact()
    {
        if (!CanTrigger()) return;
        if (Locked && !_isOpen)
        {
            Slafurry.UI.HUD.ObjectiveHUD.Toast("It's locked.");
            return;
        }

        _isOpen = !_isOpen;
        ApplyState();
        AddTriggerCount();
    }

    /// <summary>Opens the door regardless of the trigger limit (the kidnapper forcing it).</summary>
    public void ForceOpen()
    {
        if (_isOpen) return;
        _isOpen = true;
        ApplyState();
    }

    /// <summary>Closes the door from a script (the tutorial shutting the player in).</summary>
    public void ForceClose()
    {
        if (!_isOpen) return;
        _isOpen = false;
        ApplyState();
    }

    private void ApplyState()
    {
        if (_renderer != null)
            _renderer.sprite = _isOpen ? _openSprite : _closedSprite;

        if (_physicsCollider != null)
            _physicsCollider.enabled = !_isOpen;
    }
}
