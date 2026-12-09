using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace AssetLibrarian.App.Services;

/// <summary>Something showing a 3D preview that the mouse can turn, move and zoom.</summary>
public interface IModelPreviewTarget
{
    bool CanInteract { get; }
    void RotateModel(double dx, double dy);
    void PanModel(double dx, double dy);
    void ZoomModel(double delta);
    void ResetView();
}

/// <summary>Where the preview camera is: turned, moved and zoomed by the mouse.</summary>
public sealed class ModelCamera
{
    public float Yaw = 35, Pitch = 20, Zoom = 1, PanX, PanY;
    public void Rotate(double dx, double dy) { Yaw -= (float)dx * 0.5f; Pitch = Math.Clamp(Pitch + (float)dy * 0.5f, -89, 89); }
    /// <summary>Moves the model by screen pixels (scaled to the rendered image size).</summary>
    public void Pan(double dx, double dy) { PanX += (float)dx; PanY += (float)dy; }
    public void ZoomBy(double delta) => Zoom = Math.Clamp(Zoom * (delta > 0 ? 1.15f : 1 / 1.15f), 0.2f, 12f);
    public void Reset() { Yaw = 35; Pitch = 20; Zoom = 1; PanX = PanY = 0; }
}

/// <summary>
/// Mouse controls for a preview image: left-drag turns, right- or middle-drag (or Shift + left-drag) moves,
/// the wheel zooms, double-click puts it back. Set <c>PreviewInput.Enabled="True"</c> on an Image whose
/// DataContext is an <see cref="IModelPreviewTarget"/>.
/// </summary>
public static class PreviewInput
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Enabled", typeof(PreviewInput));
    public static bool GetEnabled(Control c) => c.GetValue(EnabledProperty);
    public static void SetEnabled(Control c, bool v) => c.SetValue(EnabledProperty, v);

    private sealed class State { public Point? Last; public bool Pan; }
    private static readonly AttachedProperty<State?> StateProperty =
        AvaloniaProperty.RegisterAttached<Control, State?>("State", typeof(PreviewInput));

    static PreviewInput()
    {
        EnabledProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (e.NewValue is not true || c.GetValue(StateProperty) != null) return;
            c.SetValue(StateProperty, new State());
            c.PointerPressed += OnPressed;
            c.PointerMoved += OnMoved;
            c.PointerReleased += OnReleased;
            c.PointerCaptureLost += (_, _) => { if (c.GetValue(StateProperty) is { } s) s.Last = null; };
            c.PointerWheelChanged += OnWheel;
            c.DoubleTapped += (_, _) => { if (Target(c) is { } t) t.ResetView(); };
        });
    }

    private static IModelPreviewTarget? Target(Control c) =>
        c.GetValue(EnabledProperty) && c.DataContext is IModelPreviewTarget { CanInteract: true } t ? t : null;

    /// <summary>Screen pixels to rendered-image pixels (the image may be shown bigger or smaller than it's drawn).</summary>
    private static double Scale(Control c) =>
        c is Image { Source: { } src } img && img.Bounds.Width > 0 ? Math.Max(src.Size.Width / img.Bounds.Width, src.Size.Height / Math.Max(1, img.Bounds.Height)) : 1;

    private static void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control c || Target(c) == null || c.GetValue(StateProperty) is not { } s) return;
        var props = e.GetCurrentPoint(c).Properties;
        s.Pan = props.IsRightButtonPressed || props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        s.Last = e.GetPosition(c);
        e.Pointer.Capture(c);
        e.Handled = true;
    }

    private static void OnMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control c || c.GetValue(StateProperty) is not { Last: { } last } s || Target(c) is not { } t) return;
        var p = e.GetPosition(c);
        if (s.Pan) { var k = Scale(c); t.PanModel((p.X - last.X) * k, (p.Y - last.Y) * k); }
        else t.RotateModel(p.X - last.X, p.Y - last.Y);
        s.Last = p;
    }

    private static void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control c || c.GetValue(StateProperty) is not { } s) return;
        s.Last = null;
        e.Pointer.Capture(null);
    }

    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not Control c || Target(c) is not { } t) return;
        t.ZoomModel(e.Delta.Y);
        e.Handled = true;
    }
}
