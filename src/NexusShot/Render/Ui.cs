using NexusShot.Core;

namespace NexusShot.Render;

public enum Weight { Regular = 400, Medium = 500, Semibold = 600, Bold = 700 }

/// <summary>Which family a run of text is set in: running text, headings, or numbers and keycaps.</summary>
public enum Face { Text, Display, Mono }

public enum TextAlign { Left, Center, Right }

/// <summary>The cursor a control asks for; the window maps it to a system cursor.</summary>
public enum PointerCursor { Arrow, Hand, Text }

public enum ButtonStyle { Ghost, Primary, Tinted, Outline, Secondary, Danger, Destructive }

/// <summary>Where a tooltip sits relative to its anchor: below for bars, to the right for a rail.</summary>
public enum TipSide { Below, Right }

/// <summary>What a text field reported this frame.</summary>
public readonly record struct FieldResult(bool Changed, string Text, int Step);

/// <summary>
/// An immediate-mode UI context: widgets are function calls, not objects, and every control in the
/// app is drawn by one of them - so a button looks and behaves the same in every window.
///
/// The only retained state is what genuinely persists between frames, keyed by a caller-supplied id:
/// what the pointer is over and dragging, which field has the keyboard, and the value each animation
/// is moving from. Nothing here shadows the model a widget displays.
/// </summary>
public sealed partial class Ui(D2DResources resources)
{
    public D2DResources Resources => resources;

    public Theme Theme { get; set; } = Theme.Dark;

    /// <summary>The display scale: 1 design unit is <see cref="Scale"/> physical pixels. Set once per
    /// frame by the window.</summary>
    public double Scale { get; set; } = 1;

    private double S(double units) => units * Scale;

    /// <summary>Set once per frame, before any widget is called.</summary>
    public Point Pointer { get; private set; }

    /// <summary>Whether the button is held, as its own messages last said.</summary>
    public bool PointerDown { get; private set; }

    /// <summary>True on the frame after the button went down. Popups use it to dismiss on an outside
    /// click, which they must do before any widget under them gets the event.</summary>
    public bool PointerPressed { get; private set; }
    private bool _pointerReleased;
    private Point? _queuedPress;
    private Point? _queuedRelease;

    /// <summary>The window's button messages, recorded with where they happened. Several can arrive
    /// between two paints, the pointer moving on after each, so a frame reads these rather than the
    /// button's state at paint time.</summary>
    public void NotePress(Point at)
    {
        _queuedPress = at;
        PointerDown = true;
    }

    /// <inheritdoc cref="NotePress"/>
    public void NoteRelease(Point at)
    {
        _queuedRelease = at;
        PointerDown = false;
    }

    /// <summary>Drops the press without a click, for a window that lost the mouse mid-press: no
    /// release is coming, and the widget it began on must not fire.</summary>
    public void CancelPress()
    {
        Active = 0;
        _queuedPress = null;
        _queuedRelease = null;
        PointerDown = false;
    }

    /// <summary>Where the pointer went down, for drags measured from their start.</summary>
    public Point PressPoint { get; private set; }

    /// <summary>Where the pointer was let go: a click lands only if this is over the widget.</summary>
    private Point _releasePoint;

    /// <summary>True once any widget reported a click this frame. The frame handling a click has
    /// already drawn the pre-click state, so its window must schedule one more paint.</summary>
    public bool ClickedThisFrame { get; private set; }

    /// <summary>True while something is mid-motion or waiting to appear. The window keeps painting
    /// while it is set, and stops the moment everything has settled.</summary>
    public bool Animating { get; private set; }

    /// <summary>Milliseconds, sampled once per frame so every animation in it agrees on the time. Not
    /// TickCount64, which moves every 15.6 ms: at 120 Hz every other frame would repeat the last.</summary>
    public long Now { get; private set; }

    public int Hot { get; private set; }
    public int Active { get; private set; }

    /// <summary>True when any widget wants the pointer, so the canvas ignores it.</summary>
    public bool WantsPointer => Hot != 0 || Active != 0;

    private IComObject<ID2D1RenderTarget> _target = null!;
    private D2D_SIZE_F? _area;

    /// <summary>Sends the rest of the frame's drawing to another target. A window drawn as
    /// composition layers fills its surfaces one after another inside one frame, so hover, clicks
    /// and animation stay a single frame's worth.</summary>
    public void Retarget(IComObject<ID2D1RenderTarget> target) => _target = target;

    /// <summary>The current target as a device context, for uploading a bitmap mid-frame.</summary>
    public IComObject<ID2D1DeviceContext>? DeviceContext() => _target.AsDeviceContext();

    /// <param name="area">The window's size, for a target that is not the window - a composition
    /// surface reports the size of the atlas it lives in.</param>
    public void BeginFrame(IComObject<ID2D1RenderTarget> target, Point pointer, D2D_SIZE_F? area = null)
    {
        _target = target;
        _area = area;
        PointerPressed = _queuedPress.HasValue;
        PressPoint = _queuedPress ?? PressPoint;
        _pointerReleased = _queuedRelease.HasValue;
        _releasePoint = _queuedRelease ?? _releasePoint;
        _queuedPress = null;
        _queuedRelease = null;
        Pointer = pointer;
        Hot = 0;
        ClickedThisFrame = false;
        Animating = false;
        Blinking = false;
        Now = (long)System.Diagnostics.Stopwatch.GetElapsedTime(0).TotalMilliseconds;
        _tip = null;
        _clips.Clear();
        _cursors.Clear();

        // A press outside the focused field takes the keyboard back, as it would from a text box.
        if (PointerPressed && _focus != 0 && !_focusBounds.Contains(PressPoint)) Blur();
    }

    /// <summary>Ends the frame: the tooltip paints last, over everything, and any clip a caller left
    /// open is unwound - an unbalanced stack faults the device with D2DERR_WRONG_STATE.</summary>
    public void EndFrame()
    {
        while (_clips.Count > 0) PopClip();
        while (_layerMasks.Count > 0) PopLayer();

        if (Hot != _lastHot)
        {
            _lastHot = Hot;
            _hotSince = Now;
        }
        DrawTip();

        if (_pointerReleased) Active = 0;

        // A field that was not drawn this frame cannot report, so its keys lapse rather than wait.
        _step = 0;
        if (_blurPending) Blur();
    }

    // ============================  INTERACTION  ============================

    /// <summary>
    /// The interaction core every widget shares: track hot/active and report a click. A click is
    /// press-then-release on the same widget - pressing and dragging off must not fire.
    /// </summary>
    public bool Interact(int id, Rect bounds, PointerCursor cursor = PointerCursor.Hand)
    {
        if (Inert) return false;
        AddCursor(bounds, cursor);
        var inside = bounds.Contains(Pointer) && Visible(Pointer);
        if (inside && Active == 0) Hot = id;
        if (PointerPressed && bounds.Contains(PressPoint) && Visible(PressPoint)) Active = id;

        var clicked = Active == id && _pointerReleased && bounds.Contains(_releasePoint) && Visible(_releasePoint);
        if (clicked) ClickedThisFrame = true;
        return clicked;
    }

    /// <summary>
    /// A stable widget id from a name. FNV-1a, written out rather than string.GetHashCode, which is
    /// randomised per process. Zero is reserved for "no widget", so a name hashing to it is nudged.
    /// </summary>
    public static int Id(string name)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var character in name) hash = (hash ^ character) * 16777619u;
            var id = (int)hash;
            return id == 0 ? 1 : id;
        }
    }

    /// <summary>A child id under <paramref name="owner"/>, for widgets that repeat over runtime data.
    /// Mixed rather than added: `owner + index` walks into the next owner's ids.</summary>
    public static int Id(int owner, int index)
    {
        unchecked
        {
            var hash = ((2166136261u ^ (uint)owner) * 16777619u ^ (uint)index) * 16777619u;
            var id = (int)hash;
            return id == 0 ? 1 : id;
        }
    }

    /// <summary>While set, widgets draw but ignore the pointer - for content under a modal sheet.</summary>
    public bool Inert { get; set; }

    public bool IsHot(int id) => Hot == id;
    public bool IsActive(int id) => Active == id;

    /// <summary>Where the last frame drew live controls, and the cursor each wants: the hand over
    /// anything clickable, the text cursor over a field. Windows asks for a cursor between frames and
    /// only the Ui knows where its controls are, so the window reads it here. Clipped to what shows,
    /// and later entries sit on top of earlier ones, as they are drawn.</summary>
    private readonly List<(Rect Bounds, PointerCursor Cursor)> _cursors = [];

    public PointerCursor CursorAt(Point point)
    {
        for (var i = _cursors.Count - 1; i >= 0; i--)
            if (_cursors[i].Bounds.Contains(point)) return _cursors[i].Cursor;
        return PointerCursor.Arrow;
    }

    private void AddCursor(Rect bounds, PointerCursor cursor)
    {
        foreach (var clip in _clips) bounds = bounds.Intersect(clip);
        if (!bounds.IsEmpty) _cursors.Add((bounds, cursor));
    }

    // ============================  MOTION  ============================

    private readonly record struct Motion(double From, double To, long Start, double Duration);
    private readonly Dictionary<int, Motion> _motions = [];

    /// <summary>
    /// Eases a value toward <paramref name="target"/> and returns where it is this frame. The first
    /// request lands immediately - nothing animates in from a value it never had - and a new target
    /// mid-flight starts from wherever the value currently is, so a quick double change never jumps.
    /// </summary>
    public double Animate(int id, double target, double duration = Metrics.Motion)
    {
        if (!_motions.TryGetValue(id, out var motion))
        {
            _motions[id] = new Motion(target, target, Now, 0);
            return target;
        }

        if (motion.To != target)
        {
            motion = new Motion(Evaluate(motion), target, Now, duration);
            _motions[id] = motion;
        }

        if (Now < motion.Start + motion.Duration) Animating = true;
        return Evaluate(motion);
    }

    /// <summary>The ease-out every motion shares: fast off the mark, settling gently.</summary>
    private double Evaluate(Motion motion)
    {
        if (motion.Duration <= 0) return motion.To;
        var t = Math.Clamp((Now - motion.Start) / motion.Duration, 0, 1);
        var eased = 1 - Math.Pow(1 - t, 3.2);
        return motion.From + (motion.To - motion.From) * eased;
    }

    /// <summary>Asks for another frame, for a caller animating something of its own.</summary>
    public void KeepAnimating() => Animating = true;
}
