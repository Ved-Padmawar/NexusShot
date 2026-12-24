using NexusShot.Core;
using NexusShot.Platform;
using NexusShot.Render;
using static NexusShot.Platform.WindowConstants;

namespace NexusShot.Views;

/// <summary>
/// A borderless window over everything else, out of the taskbar and Alt+Tab: the pickers, the
/// quick-access card, the restore strip and the countdown. Owns the render target, the drawing resources
/// and their release, so a window only draws.
/// </summary>
public abstract class PopupWindow : D2DRenderWindow
{
    /// <summary>Null until the first frame, and again once the window is destroyed.</summary>
    protected Ui? Ui { get; private set; }

    private D2DResources? _resources;

    /// <summary>Physical pixels per design unit, on the monitor the window is for.</summary>
    protected double Scale { get; set; } = 1;

    protected double S(double units) => units * Scale;

    protected Rect Scaled(Rect design) => new(S(design.X), S(design.Y), S(design.Width), S(design.Height));

    private protected PopupWindow(string title, uint extendedStyle = 0)
        : base(title, (WINDOW_STYLE)WS_POPUP, (WINDOW_EX_STYLE)(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | extendedStyle)) { }

    /// <summary>See <see cref="GraphicsBackend.CreateWindowTarget"/>.</summary>
    protected virtual bool Software => true;
    protected virtual bool Translucent => false;

    protected override void CreateRenderTarget()
    {
        RenderTarget?.Dispose();
        RenderTarget = null;
        RenderTarget = GraphicsBackend.CreateWindowTarget(
            Handle, ClientRect.Size.ToD2D_SIZE_U(), FactoryType, FactoryOptions, Software, Translucent);
    }

    /// <summary>None: with no taskbar entry, the dependency's icon per window would go unseen.</summary>
    protected override DirectN.Extensions.Utilities.Icon? LoadCreationIcon() => null;

    protected sealed override void Render(IComObject<ID2D1HwndRenderTarget> renderTarget)
    {
        using var target = renderTarget.AsRenderTarget();
        target.Object.SetDpi(96, 96);

        _resources ??= new D2DResources(target);
        Ui ??= new Ui(_resources);
        Draw(Ui, target);
    }

    /// <summary>Draws one frame, in physical pixels.</summary>
    protected abstract void Draw(Ui ui, IComObject<ID2D1RenderTarget> target);

    protected Point PointerInClient()
    {
        WindowInterop.GetCursorPos(out var screen);
        WindowInterop.ScreenToClient(Handle, ref screen);
        return new Point(screen.X, screen.Y);
    }

    /// <summary>Releases everything drawn with as the window is destroyed, not when Dispose runs: a
    /// full-screen picker's snapshot is the largest bitmap the app makes. May run twice.</summary>
    protected virtual void ReleaseResources()
    {
        Ui = null;
        _resources?.Dispose();
        _resources = null;
        RenderTarget?.Dispose();
        RenderTarget = null;
    }

    protected override void OnDestroyed(object? sender, EventArgs e)
    {
        ReleaseResources();
        base.OnDestroyed(sender, e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ReleaseResources();
        base.Dispose(disposing);
    }
}
