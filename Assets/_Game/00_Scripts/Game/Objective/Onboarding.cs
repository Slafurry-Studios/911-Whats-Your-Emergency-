using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using Slafurry.Systems.Pause;
using Slafurry.UI.HUD;

/// <summary>
/// First-round tutorial, played as one linear scene in the room she wakes up locked in:
/// 1 move → 2 pick up an item → 3 the old phone → 4 call 911 → 5 he comes: hide (scripted visit,
/// he looks around and leaves the door open) → 6 the charger is next door, plug it in →
/// 7 he comes back through that door: throw something at him. Then the house is open and the game runs normally.
///
/// While it runs the police bar and battery drain are frozen and the kidnapper only moves by
/// script. The tutorial panel is the only text it uses. Done once (saved); Enter skips it.
/// </summary>
public class Onboarding : MonoBehaviour
{
    private const string DoneKey = "911_TutorialDone";
    private const int Pages = 7;

    // The captive room in the gameplay level (bottom-left room) and what's in/around it.
    private const string TopDoorName = "Door_04";        // to the room above: he comes and goes here
    private const string SideDoorName = "Door_09";       // to the corridor (kept shut until the end)
    private const string PhoneSpotName = "Spawn_12";     // inside the room
    private const string CableSpotName = "Spawn_10";     // the room above, behind the top door
    private const string HideSpotName = "HideArea_06";   // the room's curtain
    private const string OutletName = "ChargingOutlet_04";
    private static readonly Vector2 PlayerStart = new(-22.5f, -18.5f);
    private static readonly Vector2 VisitFrom = new(-22.8f, -6.5f);    // room above, out of view
    private static readonly Vector2 VisitWait = new(-22.8f, -9.6f);    // just outside the top door
    private static readonly Vector2 VisitLook = new(-21f, -17.5f);     // middle of the room

    [SerializeField] private float _moveDistance = 4f;
    [SerializeField] private float _visitSpeed = 3.5f;
    [SerializeField] private float _slowMoScale = 0.3f;
    [SerializeField] private float _slowMoSeconds = 1.4f;
    [SerializeField] private float _lowBatteryPercent = 15f;

    private KidnapperBrain _kidnapper;
    private KidnapperActions _kidActions;
    private KidnapperSensor _kidSensor;
    private Vector2 _kidHome;
    private bool _kidMoved;
    private Transform _player;
    private Door _topDoor, _sideDoor;
    private HideArea _hideSpot;
    private ChargingOutlet _outlet;
    private Transform _phoneItem, _cableItem;
    private ItemData _cable;
    private bool _running, _spotted, _hit, _itemPicked;
    private Coroutine _main;
    private readonly List<Component> _pulsing = new();

    public static bool IsDone => PlayerPrefs.GetInt(DoneKey, 0) == 1;

    /// <summary>True while the tutorial is running (other systems may stay quiet).</summary>
    public static bool IsRunning { get; private set; }

    /// <summary>Forget that the tutorial was completed (e.g. from a menu option).</summary>
    public static void Reset() => PlayerPrefs.DeleteKey(DoneKey);

    private IEnumerator Start()
    {
        if (IsDone) yield break;

        KidnapperBrain.HoldAsleep = true;
        PoliceArrival.Hold = true;
        PhoneBattery.HoldDrain = true;
        IsRunning = true;
        _running = true;

        // Wait for the scene's singletons.
        while (PlayerInteract.Instance == null || PlayerInventory.Instance == null || PlayerHide.Instance == null)
            yield return null;
        yield return null; // let the level's own Start (spawn points, pathfinder) run first

        SetUpScene();
        _main = StartCoroutine(Run());
    }

    // ------------------------------------------------------------------ setup
    private void SetUpScene()
    {
        _player = PlayerInteract.Instance.transform;
        _kidnapper = FindObjectOfType<KidnapperBrain>();
        if (_kidnapper != null)
        {
            _kidActions = _kidnapper.GetComponent<KidnapperActions>();
            _kidSensor = _kidnapper.GetComponent<KidnapperSensor>();
            _kidHome = _kidnapper.transform.position;
            _kidnapper.OnSpottedPlayer += OnSpotted;
            _kidnapper.OnHitByItem += OnKidnapperHit;
        }
        PlayerInventory.Instance.OnItemAdded += OnItemAdded;

        foreach (var item in FindObjectsOfType<InteractItem>())
        {
            if (item.Item == null || !item.Item.IsEssential) continue;
            if (item.name.Contains("Phone")) _phoneItem = item.transform;
            else if (item.name.Contains("Cable") || item.name.Contains("Charg")) { _cableItem = item.transform; _cable = item.Item; }
        }

        _topDoor = Find<Door>(TopDoorName);
        _sideDoor = Find<Door>(SideDoorName);
        _hideSpot = Find<HideArea>(HideSpotName);
        _outlet = Find<ChargingOutlet>(OutletName);

        // Shut her in.
        foreach (var d in new[] { _topDoor, _sideDoor })
        {
            if (d == null) continue;
            d.ForceClose();
            d.Locked = true;
        }

        // Fixed spots for the phone (in the room) and the charger (next door) this time.
        var phoneSpot = GameObject.Find(PhoneSpotName);
        var cableSpot = GameObject.Find(CableSpotName);
        if (_phoneItem != null && phoneSpot != null) _phoneItem.position = phoneSpot.transform.position;
        if (_cableItem != null && cableSpot != null) _cableItem.position = cableSpot.transform.position;

        Teleport(_player, PlayerStart);
        WarpCamera();
    }

    private static T Find<T>(string name) where T : Component
    {
        var go = GameObject.Find(name);
        return go != null ? go.GetComponent<T>() : null;
    }

    private static void Teleport(Transform t, Vector2 to)
    {
        if (t == null) return;
        var rb = t.GetComponent<Rigidbody2D>();
        if (rb != null) rb.position = to;
        t.position = new Vector3(to.x, to.y, t.position.z);
    }

    // The camera would otherwise glide across the house to the new start.
    private void WarpCamera()
    {
        foreach (var cam in FindObjectsOfType<CinemachineVirtualCameraBase>())
            cam.PreviousStateIsValid = false;
    }

    // ------------------------------------------------------------------ the tutorial
    private IEnumerator Run()
    {
        // 1 — move
        Show(1, "Move", "You're locked in. Walk with [W][A][S][D].", "[Shift] sprint  ·  [Enter] skip tutorial");
        Vector2 last = _player.position;
        float walked = 0f;
        while (walked < _moveDistance)
        {
            walked += Vector2.Distance(_player.position, last);
            last = _player.position;
            yield return null;
        }

        // 2 — an item
        Show(2, "Items", "Pick up something you can throw.", "Walk to a glowing item, press [E]");
        foreach (var item in NearestItems(2)) Pulse(item);
        yield return new WaitUntil(() => _itemPicked);
        ClearPulses();

        // 3 — the phone
        if (!HasPhone)
        {
            Show(3, "Phone", "An old phone! Cracked, but it turns on.", "Walk to it, press [E]");
            if (_phoneItem != null) Pulse(_phoneItem);
            yield return new WaitUntil(() => HasPhone);
            ClearPulses();
        }

        // 4 — call 911
        Show(4, "Call 911", "Open the phone with [Tab] and press Call.", "It's your only way home");
        yield return new WaitUntil(() => CallStarted);
        var policeHud = FindObjectOfType<Slafurry.UI.HUD.Phone.PoliceArrivalHUD>();
        if (policeHud != null) Pulse(policeHud);
        Show(4, "Call 911", "Help is coming. This bar shows how close.", "Survive until it's full");
        yield return new WaitForSeconds(4f);
        ClearPulses();

        // 5 — he comes: hide
        yield return Visit();

        // 6 — battery: the charger is next door
        if (_topDoor != null) _topDoor.Locked = false;
        if (PhoneBattery.Instance != null && PhoneBattery.Instance.Percent > _lowBatteryPercent)
            PhoneBattery.Instance.SetPercent(_lowBatteryPercent);
        if (!HasCable)
        {
            Show(6, "Battery", "He left the door open. Find the charger.", "Battery's dying. It's in the next room");
            if (_cableItem != null) Pulse(_cableItem);
            yield return new WaitUntil(() => HasCable);
            ClearPulses();
        }
        Show(6, "Battery", "Plug it into the outlet in your room.", "A dead phone makes the police slower");
        if (_outlet != null) Pulse(_outlet);
        yield return new WaitUntil(() => IsCharging);
        ClearPulses();
        ObjectiveHUD.ClearTutorial(); // the charging screen has its own hints
        yield return new WaitUntil(() => !IsCharging);

        // 7 — he comes back: fight back
        yield return Return();
        Finish("Got him! Now survive until help arrives.");
    }

    // Step 5: he walks in through the top door, looks around and leaves it open.
    private IEnumerator Visit()
    {
        Show(5, "Hide", "Footsteps! Hide behind the curtain!", "Stand next to it, press [E]");
        if (_hideSpot != null) Pulse(_hideSpot);

        if (_kidActions == null)
        {
            yield return new WaitUntil(() => PlayerHide.Instance.IsHidden);
            ClearPulses();
            yield break;
        }

        PlaceKidnapper(VisitFrom);
        // Walk up to the door (heard, not seen) and wait there until she's hidden.
        while (!(Arrive(VisitWait) && PlayerHide.Instance.IsHidden)) yield return null;
        ClearPulses();

        PlayerHide.StayHidden = true;
        Show(5, "Hide", "Stay still. He can't see you in there.", "Wait for him to leave");

        float until = Time.time + 12f;
        while (!Arrive(VisitLook, 1f) && Time.time < until) yield return null; // forces the door open
        foreach (var look in new[] { Vector2.left, Vector2.right, Vector2.down })
        {
            _kidActions.FaceTowards(_kidActions.Position + look);
            yield return new WaitForSeconds(1f);
        }

        until = Time.time + 12f;
        while (_kidActions.Position.y < VisitWait.y + 0.3f && Time.time < until)
        {
            _kidActions.MoveTo(VisitFrom, _visitSpeed);
            yield return null;
        }
        SendKidnapperHome();

        PlayerHide.StayHidden = false;
        Show(5, "Hide", "He's gone. Hiding works, if he didn't see you.", "[E] come out");
        yield return new WaitUntil(() => !PlayerHide.Instance.IsHidden);
    }

    // Step 7: he comes back through the top door; once he sees her (or reaches her) he is fully awake.
    private IEnumerator Return()
    {
        if (_kidnapper == null) yield break;

        var hotbar = GameObject.Find("=== Item Hotbar ===");
        if (hotbar != null) Pulse(hotbar.transform);
        PlaceKidnapper(VisitWait);

        bool awake = false;
        while (!_hit)
        {
            bool hasItem = PlayerInventory.Instance.OtherItems.Any(i => i != null && i.IsThrowable);
            Show(7, "Fight back",
                _spotted ? "He's seen you! Throw something at him!" : "He's back, and faster than you. Fight back!",
                hasItem ? "Drag an item from the hotbar toward him" : "Grab a rock, ball or pot first [E]");

            if (!awake)
            {
                // Walk in toward her until he sees her (or a while has passed), then let the AI take over.
                _kidActions.MoveTo(_player.position, _visitSpeed);
                bool close = Vector2.Distance(_kidActions.Position, _player.position) < 2.5f;
                if ((_kidSensor != null && _kidSensor.SeesPlayer) || close)
                {
                    // Right next to her but something blocks his view (she's by the outlet): he still knows.
                    if (_kidSensor != null && !_kidSensor.SeesPlayer) _kidSensor.RevealPlayer();
                    awake = true;
                    KidnapperBrain.HoldAsleep = false;
                    _kidnapper.WakeUp();
                }
            }
            yield return null;
        }
        ClearPulses();
    }

    private void PlaceKidnapper(Vector2 at)
    {
        _kidActions.Stop();
        Teleport(_kidnapper.transform, at);
        _kidMoved = true;
    }

    private void SendKidnapperHome()
    {
        if (_kidActions == null) return;
        _kidActions.Stop();
        Teleport(_kidnapper.transform, _kidHome);
        _kidMoved = false;
    }

    private bool Arrive(Vector2 at, float distance = 0.4f) => _kidActions.MoveTo(at, _visitSpeed, distance);

    // ------------------------------------------------------------------ input / finish
    private void Update()
    {
        if (!_running) return;
        if (Keyboard.current != null && Keyboard.current.enterKey.wasPressedThisFrame)
        {
            ObjectiveHUD.Toast("Tutorial skipped.");
            Finish();
        }
    }

    private void Finish(string message = null)
    {
        if (!_running) return;
        _running = false;
        if (_main != null) StopCoroutine(_main);
        ClearPulses();

        // Skipped before he came back: put him where he belongs and start the usual countdown.
        if (_kidnapper != null && !_kidnapper.IsAwake)
        {
            if (_kidMoved) SendKidnapperHome();
            _kidnapper.RestartWakeTimer();
        }
        foreach (var d in new[] { _topDoor, _sideDoor }) if (d != null) d.Locked = false;
        Release();

        PlayerPrefs.SetInt(DoneKey, 1);
        PlayerPrefs.Save();
        ObjectiveHUD.ClearTutorial();
        if (message != null) ObjectiveHUD.Toast(message);
    }

    private static void Release()
    {
        KidnapperBrain.HoldAsleep = false;
        PoliceArrival.Hold = false;
        PhoneBattery.HoldDrain = false;
        PlayerHide.StayHidden = false;
        IsRunning = false;
    }

    // ------------------------------------------------------------------ helpers
    private bool HasPhone => PhonePresence.Instance != null && PhonePresence.Instance.HasPhone;
    private bool HasCable => _cable != null && PlayerInventory.Instance.HasItem(_cable);
    private bool CallStarted => PoliceArrival.Instance != null && PoliceArrival.Instance.CallStarted;
    private bool IsCharging => PhoneCharging.Instance != null && PhoneCharging.Instance.IsCharging;

    private static void Show(int page, string title, string text, string hint) =>
        ObjectiveHUD.SetTutorial($"Tutorial {page}/{Pages} · {title}", text, hint);

    private void OnItemAdded(ItemData item)
    {
        if (item != null && item.IsThrowable) _itemPicked = true;
    }

    private void OnKidnapperHit(Vector2 at) => _hit = true;

    private void OnSpotted()
    {
        if (!_running || _spotted) return;
        _spotted = true;
        StartCoroutine(SlowMo());
    }

    private IEnumerator SlowMo()
    {
        if (PauseSystem.Instance != null && PauseSystem.Instance.IsPaused) yield break;
        Time.timeScale = _slowMoScale;
        yield return new WaitForSecondsRealtime(_slowMoSeconds);
        if (PauseSystem.Instance == null || !PauseSystem.Instance.IsPaused) Time.timeScale = 1f;
    }

    private IEnumerable<InteractItem> NearestItems(int count) =>
        FindObjectsOfType<InteractItem>()
            .Where(i => i.CanInteract && i.Item != null && i.Item.IsThrowable)
            .OrderBy(i => Vector2.Distance(i.transform.position, _player.position))
            .Take(count);

    private void Pulse(Component c)
    {
        TutorialPulse.On(c);
        _pulsing.Add(c);
    }

    private void ClearPulses()
    {
        foreach (var c in _pulsing) TutorialPulse.Off(c);
        _pulsing.Clear();
    }

    private void OnDestroy()
    {
        if (_running) Release();
        ClearPulses();
        if (PlayerInventory.Instance != null) PlayerInventory.Instance.OnItemAdded -= OnItemAdded;
        if (_kidnapper != null)
        {
            _kidnapper.OnSpottedPlayer -= OnSpotted;
            _kidnapper.OnHitByItem -= OnKidnapperHit;
        }
    }
}
