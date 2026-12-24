using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>The one tooltip, drawn over everything at the end of the frame.</summary>
public sealed partial class Ui
{
    private (int Id, Rect Anchor, string Text, string? Keycap, TipSide Side)? _tip;
    private int _lastHot;
    private long _hotSince;

    /// <summary>The delay before a tooltip appears: long enough that sweeping across a bar does not
    /// strobe labels, short enough that a deliberate hover is answered.</summary>
    private const long TipDelay = 420;

    /// <summary>Asks for a tooltip on <paramref name="id"/>'s anchor. Shown after a delay, while the
    /// widget stays hot and nothing is pressed, and drawn at the end of the frame over everything.</summary>
    public void Tip(int id, Rect anchor, string text, string? keycap = null, TipSide side = TipSide.Below)
    {
        if (IsHot(id) && Active == 0) _tip = (id, anchor, text, keycap, side);
    }

    private void DrawTip()
    {
        if (_tip is not { } tip || tip.Id != Hot || PointerDown) return;

        var waited = Now - _hotSince;
        if (waited < TipDelay)
        {
            Animating = true;
            return;
        }
        var fade = Math.Clamp((waited - TipDelay) / Metrics.MotionFast, 0, 1);
        if (fade < 1) Animating = true;

        var font = S(Metrics.FontSm);
        var height = S(26);
        var textWidth = MeasureText(tip.Text, font, Weight.Semibold);
        var width = textWidth + S(16) + (tip.Keycap is null ? 0 : KeycapWidth(tip.Keycap) + S(8));

        var size = _area ?? _target.Object.GetSize();
        var margin = S(6);
        double x, y;
        if (tip.Side == TipSide.Right)
        {
            x = tip.Anchor.Right + S(10);
            y = tip.Anchor.Center.Y - height / 2;
        }
        else
        {
            x = tip.Anchor.Center.X - width / 2;
            y = tip.Anchor.Bottom + S(8);
            if (y + height > size.height - margin) y = tip.Anchor.Y - height - S(8);
        }
        x = Math.Clamp(x, margin, Math.Max(margin, size.width - width - margin));
        y += S(3) * (1 - fade);

        // Themed, with the strong stroke separating it from a surface of the same tone.
        var box = new Rect(x, y, width, height);
        Rgba Faded(Rgba color) => color.WithAlpha((byte)(color.A * fade));
        var radius = (float)S(Metrics.RadiusSm);
        Shadow(box, radius, S(10), S(4), Faded(Theme.Shadow));
        FillRounded(box, radius, Faded(Theme.SurfaceRaised));
        StrokeRounded(box, radius, Faded(Theme.StrokeStrong));
        Text(tip.Text, new Rect(x + S(8), y, textWidth + 1, height), Faded(Theme.TextPrimary), font, Weight.Semibold);

        if (tip.Keycap is null) return;
        var cap = new Rect(x + S(16) + textWidth, y + height / 2 - S(9), KeycapWidth(tip.Keycap), S(18));
        StrokeRounded(cap, (float)S(Metrics.RadiusXs), Faded(Theme.StrokeDefault));
        Text(tip.Keycap, cap, Faded(Theme.TextSecondary), S(10.5), face: Face.Mono, align: TextAlign.Center);
    }
}
