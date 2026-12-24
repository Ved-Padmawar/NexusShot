using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>The immediate-mode controls: each draws itself and answers what the user did to it.</summary>
public sealed partial class Ui
{
    /// <summary>
    /// An icon button: a square with an icon that reads idle, hovered, pressed, on (an armed mode, in
    /// the accent) or soft (a quieter selected state). Every square button in the app is this one.
    /// </summary>
    /// <summary><paramref name="tint"/> is an icon colour that holds through hover and press - a
    /// favourite's gold - so only the background answers the pointer.</summary>
    public bool IconButton(
        int id, Rect bounds, Icon icon, string? tooltip = null, string? keycap = null,
        bool on = false, bool soft = false, bool enabled = true, double iconSize = 18,
        TipSide side = TipSide.Below, bool destructive = false, Rgba? tint = null)
    {
        var clicked = enabled && Interact(id, bounds);
        var hot = enabled && (IsHot(id) || IsActive(id));

        var fill = on ? Theme.Accent
            : soft ? Theme.AccentSoft
            : destructive && hot ? Theme.Danger.WithAlpha(40)
            : IsActive(id) && enabled ? Theme.SurfacePressed
            : hot ? Theme.SurfaceHover
            : default;
        if (fill.A > 0) FillRounded(bounds, (float)S(Metrics.RadiusSm), fill);

        var color = tint ?? (on ? Theme.TextOnAccent
            : soft ? Theme.AccentText
            : destructive && hot ? Theme.Danger
            : hot ? Theme.TextPrimary
            : Theme.TextSecondary);
        if (!enabled) color = color.WithAlpha((byte)(color.A * 0.35));
        Icon(icon, bounds, color, S(iconSize));

        if (tooltip is not null && enabled) Tip(id, bounds, tooltip, keycap, side);
        return clicked;
    }

    /// <summary>The resting fill of a button over a capture: dark in both themes, because the pixels
    /// beneath have no theme.</summary>
    public static readonly Rgba OverlayRest = new(20, 20, 24, 230);
    public static readonly Rgba OverlayBorder = new(255, 255, 255, 38);

    /// <summary>
    /// A button over captured pixels - the quick-access card's actions and the library tiles'. A faint
    /// wash disappears against a bright capture, so hover takes the accent; a destructive action
    /// (close, delete) turns red instead. Every such button in the app is this one.
    /// </summary>
    /// <summary>As <see cref="IconButton"/>, <paramref name="tint"/> keeps the icon's colour through
    /// hover.</summary>
    public bool OverlayButton(int id, Rect bounds, Icon icon, double iconSize, string? tooltip = null,
        bool on = false, bool destructive = false, bool round = false, Rgba? tint = null)
    {
        var clicked = Interact(id, bounds);
        var hot = IsHot(id) || IsActive(id);

        var fill = destructive && hot ? IsActive(id) ? Theme.Danger.Mix(Rgba.Black, 0.15) : Theme.Danger
            : IsActive(id) ? Theme.AccentPressed
            : hot || on ? Theme.Accent
            : OverlayRest;
        var ink = tint ?? (destructive && hot ? Rgba.White : hot || on ? Theme.TextOnAccent : Rgba.White);

        if (round)
        {
            var radius = (float)(bounds.Width / 2);
            FillCircle(bounds.Center, radius, fill);
            StrokeCircle(bounds.Center, radius - 0.5f, OverlayBorder);
        }
        else
        {
            var radius = (float)S(Metrics.RadiusSm);
            FillRounded(bounds, radius, fill);
            StrokeRounded(bounds, radius, OverlayBorder);
        }
        Icon(icon, bounds, ink, iconSize);

        if (tooltip is not null) Tip(id, bounds, tooltip);
        return clicked;
    }

    /// <summary>The width a button needs for its content, so buttons hug their labels.</summary>
    public double ButtonWidth(string label, Icon? icon = null, string? keycap = null, bool small = false)
    {
        var font = S(small ? Metrics.FontSm : Metrics.FontMd);
        var gap = S(8);
        var width = MeasureText(label, font, Weight.Semibold);
        if (icon is not null) width += S(small ? 15 : 16) + gap;
        if (keycap is not null) width += KeycapWidth(keycap) + gap;
        return Math.Ceiling(width + S(small ? 20 : 24));
    }

    /// <summary>A text button: ghost (transparent until hovered), primary (accent), tinted (an accent
    /// wash that deepens on hover - a solid accent shows no hover on the lighter presets), outline, secondary
    /// (a raised surface, for a button that must read on a busy backdrop), danger (ghost that turns red
    /// on approach), or destructive (outline at rest, tinted red on approach - for the action that
    /// deletes). An optional leading icon and trailing keycap.</summary>
    public bool Button(
        int id, Rect bounds, string label, ButtonStyle style = ButtonStyle.Ghost,
        Icon? icon = null, string? keycap = null, bool small = false, bool enabled = true,
        string? tooltip = null)
    {
        var clicked = enabled && Interact(id, bounds);
        var hot = enabled && IsHot(id);
        var pressed = enabled && IsActive(id);

        Rgba fill, text, border = default;
        switch (style)
        {
            case ButtonStyle.Primary:
                fill = pressed ? Theme.AccentPressed : hot ? Theme.AccentHover : Theme.Accent;
                text = Theme.TextOnAccent;
                break;
            case ButtonStyle.Tinted:
                fill = Theme.Accent.WithAlpha(Theme.IsDark
                    ? (byte)(pressed ? 64 : hot ? 46 : 26)
                    : (byte)(pressed ? 86 : hot ? 66 : 41));
                border = Theme.Accent.WithAlpha(128);
                text = Theme.AccentText;
                break;
            case ButtonStyle.Outline:
                fill = pressed ? Theme.SurfacePressed : hot ? Theme.SurfaceHover : default;
                border = hot || pressed ? Theme.StrokeStrong : Theme.StrokeDefault;
                text = Theme.TextPrimary;
                break;
            case ButtonStyle.Danger:
                fill = hot || pressed ? Theme.Danger.WithAlpha(40) : default;
                text = hot || pressed ? Theme.Danger : Theme.TextPrimary;
                break;
            case ButtonStyle.Secondary:
                fill = pressed ? Theme.SurfacePressed : hot ? Theme.SurfaceHover : Theme.SurfaceRaised;
                border = hot || pressed ? Theme.StrokeStrong : Theme.StrokeDefault;
                text = Theme.TextPrimary;
                break;
            case ButtonStyle.Destructive:
                fill = pressed ? Theme.Danger.WithAlpha(64) : hot ? Theme.Danger.WithAlpha(40) : default;
                border = hot || pressed ? Theme.Danger.WithAlpha(110) : Theme.StrokeDefault;
                text = hot || pressed ? Theme.Danger : Theme.TextPrimary;
                break;
            default:
                fill = pressed ? Theme.SurfacePressed : hot ? Theme.SurfaceHover : default;
                text = Theme.TextPrimary;
                break;
        }
        if (!enabled)
        {
            text = text.WithAlpha((byte)(text.A * 0.4));
            fill = fill.WithAlpha((byte)(fill.A * 0.4));
        }

        var radius = (float)S(Metrics.RadiusSm);
        if (fill.A > 0) FillRounded(bounds, radius, fill);
        if (border.A > 0) StrokeRounded(bounds, radius, border);

        var font = S(small ? Metrics.FontSm : Metrics.FontMd);
        var iconSize = S(small ? 15 : 16);
        var gap = S(8);

        // The content as one centred cluster, measured, so a wide button keeps it centred.
        var labelWidth = MeasureText(label, font, Weight.Semibold);
        var content = labelWidth
            + (icon is null ? 0 : iconSize + gap)
            + (keycap is null ? 0 : KeycapWidth(keycap) + gap);
        var x = bounds.X + (bounds.Width - content) / 2;

        if (icon is not null)
        {
            Icon(icon, new Rect(x, bounds.Y, iconSize, bounds.Height), text, iconSize);
            x += iconSize + gap;
        }

        Text(label, new Rect(x, bounds.Y, labelWidth + 1, bounds.Height), text, font, Weight.Semibold);
        x += labelWidth + gap;

        if (keycap is not null)
            Keycap(keycap, new Point(x, bounds.Center.Y), onAccent: style == ButtonStyle.Primary);

        if (tooltip is not null && enabled) Tip(id, bounds, tooltip, null, TipSide.Below);
        return clicked;
    }

    /// <summary>A confirmation pill centred on <paramref name="centerX"/> above <paramref name="bottom"/>:
    /// a raised surface of the theme with the accent's tick, rising into place as
    /// <paramref name="shown"/> reaches 1.</summary>
    public void Toast(string message, double centerX, double bottom, double shown)
    {
        Rgba Faded(Rgba color) => color.WithAlpha((byte)(color.A * shown));
        var font = S(Metrics.FontMd);
        var width = MeasureText(message, font, Weight.Semibold) + S(10 + 22 + 10 + 14);
        var pill = new Rect(centerX - width / 2, bottom - S(38) + S(10) * (1 - shown), width, S(38));
        var radius = (float)(pill.Height / 2);

        Shadow(pill, radius, S(20), S(8), Faded(Theme.Shadow));
        FillRounded(pill, radius, Faded(Theme.SurfaceRaised));
        StrokeRounded(pill, radius, Faded(Theme.StrokeStrong));
        var dot = new Point(pill.X + S(21), pill.Center.Y);
        FillCircle(dot, (float)S(11), Faded(Theme.Accent));
        Icon(Icons.Tick, new Rect(dot.X - S(8), dot.Y - S(8), S(16), S(16)), Faded(Theme.TextOnAccent), S(15));
        Text(message, new Rect(pill.X + S(42), pill.Y, width - S(52), pill.Height), Faded(Theme.TextPrimary),
            font, Weight.Semibold);
    }

    /// <summary>A determinate progress bar: the track, and the accent filled to <paramref name="fraction"/>.</summary>
    public void Progress(Rect bounds, double fraction)
    {
        var radius = (float)(bounds.Height / 2);
        FillRounded(bounds, radius, Theme.SurfaceHover);
        if (fraction <= 0) return;
        FillRounded(bounds with { Width = Math.Max(bounds.Height, bounds.Width * Math.Min(1, fraction)) }, radius, Theme.Accent);
    }

    public double KeycapWidth(string text) => Math.Ceiling(MeasureText(text, S(10.5), face: Face.Mono) + S(10));

    /// <summary>A keyboard shortcut, set in the mono face in a hairline box, vertically centred on
    /// <paramref name="leftCentre"/>'s Y. On an accent fill it takes the ink's tones.</summary>
    public void Keycap(string text, Point leftCentre, bool onAccent = false)
    {
        var box = new Rect(leftCentre.X, leftCentre.Y - S(9), KeycapWidth(text), S(18));
        var color = onAccent ? Theme.TextOnAccent.WithAlpha(178) : Theme.TextTertiary;
        var border = onAccent ? Theme.TextOnAccent.WithAlpha(64) : Theme.StrokeDefault;
        StrokeRounded(box, (float)S(Metrics.RadiusXs), border);
        Text(text, box, color, S(10.5), face: Face.Mono, align: TextAlign.Center);
    }

    /// <summary>The floating container every piece of on-canvas chrome sits in: a raised surface, a
    /// soft shadow and a hairline.</summary>
    public void Pill(Rect bounds, double radius = Metrics.RadiusLg)
    {
        var r = (float)S(radius);
        FloatShadow(bounds, r);
        FillRounded(bounds, r, Theme.SurfaceRaised);
        StrokeRounded(bounds, r, Theme.StrokeDefault);
    }

    /// <summary>A hairline between groups: vertical in a horizontal bar, horizontal in a rail.</summary>
    public void Separator(Point centre, bool vertical = true)
    {
        var length = S(18);
        FillRect(vertical
            ? new Rect(centre.X, centre.Y - length / 2, 1, length)
            : new Rect(centre.X - length / 2, centre.Y, length, 1), Theme.StrokeDefault);
    }

    /// <summary>The width of a segmented control's options: each sized to its label.</summary>
    public double SegmentedWidth(IReadOnlyList<string> options) =>
        options.Sum(option => MeasureText(option, S(Metrics.FontSm), Weight.Semibold) + S(24)) + S(6);

    /// <summary>
    /// A segmented control. The selection is a raised thumb that slides between options rather than
    /// each option lighting up in place, so a change reads as movement. Returns the clicked option.
    /// </summary>
    public int? Segmented(int id, Rect bounds, IReadOnlyList<string> options, int selected)
    {
        var radius = (float)S(Metrics.RadiusMd);
        FillRounded(bounds, radius, Theme.SurfacePane);
        StrokeRounded(bounds, radius, Theme.StrokeSubtle);

        var inner = bounds.Deflate(S(3));
        var widths = new double[options.Count];
        var natural = 0.0;
        for (var i = 0; i < options.Count; i++)
            natural += widths[i] = MeasureText(options[i], S(Metrics.FontSm), Weight.Semibold) + S(24);

        // Options share any width the caller gave beyond their natural size.
        var extra = Math.Max(0, (inner.Width - natural) / options.Count);

        int? clicked = null;
        var x = inner.X;
        double thumbX = 0, thumbWidth = 0;
        var slots = new Rect[options.Count];
        for (var i = 0; i < options.Count; i++)
        {
            var slot = new Rect(x, inner.Y, widths[i] + extra, inner.Height);
            slots[i] = slot;
            if (Interact(Id(id, i), slot) && i != selected) clicked = i;
            if (i == selected) (thumbX, thumbWidth) = (slot.X, slot.Width);
            x = slot.Right;
        }

        var left = Animate(Id(id, -1), thumbX);
        var width = Animate(Id(id, -2), thumbWidth);
        var thumb = new Rect(left, inner.Y, width, inner.Height);
        if (!Theme.IsDark) Shadow(thumb, (float)S(Metrics.RadiusSm), S(2), S(1), Theme.Shadow);
        FillRounded(thumb, (float)S(Metrics.RadiusSm), Theme.IsDark ? Theme.SurfacePressed : Theme.SurfaceRaised);

        for (var i = 0; i < options.Count; i++)
        {
            var color = i == selected || IsHot(Id(id, i)) ? Theme.TextPrimary : Theme.TextSecondary;
            Text(options[i], slots[i], color, S(Metrics.FontSm), Weight.Semibold, TextAlign.Center);
        }
        return clicked;
    }

    /// <summary>An on/off switch. On uses the accent tokens the theme adapts per mode, so every accent
    /// shows in both themes.</summary>
    public bool Toggle(int id, Rect bounds, bool on)
    {
        var track = new Rect(bounds.Right - S(36), bounds.Center.Y - S(10), S(36), S(20));
        var clicked = Interact(id, track);

        var t = Animate(id, on ? 1 : 0);
        if (on)
        {
            FillRounded(track, (float)S(10), Theme.AccentSoft);
            StrokeRounded(track, (float)S(10), Theme.AccentLine);
        }
        else FillRounded(track, (float)S(10), IsHot(id) ? Theme.StrokeStrong : Theme.SurfacePressed);

        var knob = new Point(track.X + S(10) + S(16) * t, track.Center.Y);
        FillCircle(knob, (float)S(on ? 6 : 7), on ? Theme.AccentText : Theme.TextSecondary);
        return clicked;
    }

    /// <summary>A horizontal slider: a thin track, the accent fill, and a white knob. Returns true while
    /// dragged, with the new value; a press on the track jumps there.</summary>
    public bool Slider(int id, Rect bounds, double min, double max, ref double value)
    {
        Interact(id, bounds);

        var track = new Rect(bounds.X, bounds.Center.Y - S(2), bounds.Width, S(4));
        FillRounded(track, (float)S(2), Theme.SurfacePressed);

        var range = Math.Max(0.0001, max - min);
        var t = Math.Clamp((value - min) / range, 0, 1);
        if (t > 0) FillRounded(new Rect(track.X, track.Y, track.Width * t, track.Height), (float)S(2), Theme.Accent);

        var knob = new Point(bounds.X + bounds.Width * t, bounds.Center.Y);
        var radius = (float)S(IsActive(id) ? 8 : 7);
        FillCircle(knob with { Y = knob.Y + S(1) }, radius + 1, Rgba.Black.WithAlpha(70));
        FillCircle(knob, radius, Rgba.White);

        if (!IsActive(id)) return false;

        var dragged = Math.Clamp((Pointer.X - bounds.X) / Math.Max(1, bounds.Width), 0, 1);
        var updated = min + dragged * range;
        if (Math.Abs(updated - value) < 0.0001) return false;
        value = updated;
        return true;
    }

    /// <summary>A colour dot. Selected draws a ring outside it, clear of the dot by a gap of the
    /// surface colour, so a white swatch still shows its selection.</summary>
    public bool Swatch(int id, Rect bounds, Rgba color, bool selected, Rgba surface)
    {
        var clicked = Interact(id, bounds);
        var center = bounds.Center;
        var radius = (float)(Math.Min(bounds.Width, bounds.Height) / 2 * Animate(id, IsHot(id) ? 1.15 : 1, Metrics.MotionFast));

        if (selected)
        {
            FillCircle(center, radius + (float)S(3.5), Theme.TextPrimary);
            FillCircle(center, radius + (float)S(2), surface);
        }
        FillCircle(center, radius, color);
        StrokeCircle(center, radius - 0.5f, color.A < 255 || Palette.IsLight(color)
            ? Rgba.Black.WithAlpha(50) : Rgba.White.WithAlpha(36));
        return clicked;
    }

    /// <summary>A number with minus and plus either side. Returns -1, 0 or +1.</summary>
    public int Stepper(int id, Rect bounds, string text)
    {
        var radius = (float)S(Metrics.RadiusSm);
        FillRounded(bounds, radius, Theme.SurfacePane);
        StrokeRounded(bounds, radius, Theme.StrokeDefault);

        // The two halves are icon buttons like any other, so they hover like any other.
        var minus = new Rect(bounds.X + S(2), bounds.Y + S(2), S(28), bounds.Height - S(4));
        var plus = new Rect(bounds.Right - S(30), bounds.Y + S(2), S(28), bounds.Height - S(4));
        var step = 0;
        if (IconButton(Id(id, 0), minus, Icons.Minus, iconSize: 15)) step = -1;
        if (IconButton(Id(id, 1), plus, Icons.Plus, iconSize: 15)) step = 1;
        Text(text, new Rect(minus.Right, bounds.Y, plus.X - minus.Right, bounds.Height),
            Theme.TextPrimary, S(Metrics.FontMd), Weight.Semibold, TextAlign.Center);
        return step;
    }

    /// <summary>A thin scroll indicator down the right edge of <paramref name="viewport"/>. Nothing is
    /// drawn when the content fits. Indicator only: the wheel scrolls.</summary>
    public void Scrollbar(Rect viewport, double content, double scroll)
    {
        var overflow = content - viewport.Height;
        if (overflow <= 0.5 || viewport.Height <= 0) return;

        var width = S(4);
        var length = Math.Max(Math.Min(S(24), viewport.Height), viewport.Height * (viewport.Height / content));
        var travel = viewport.Height - length;
        var progress = Math.Clamp(scroll / overflow, 0, 1);

        FillRounded(new Rect(viewport.Right - width - S(3), viewport.Y + travel * progress, width, length),
            (float)(width / 2), Theme.StrokeStrong);
    }
}
