using System.Drawing.Drawing2D;

namespace TiezhuToolbox;

/// <summary>绘制滚动条并转发操作，滚动位置仍由宿主控件管理。</summary>
internal sealed class E7ScrollBar : Control
{
    private readonly bool _horizontal;
    private int _position;
    private int _maximum;
    private int _pageSize = 1;
    private int _smallChange = 1;
    private int _dragOffset;
    private bool _hovered;
    private bool _dragging;

    internal E7ScrollBar(Orientation orientation, string accessibleName)
    {
        _horizontal = orientation == Orientation.Horizontal;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Visible = false;
        AccessibleRole = AccessibleRole.ScrollBar;
        AccessibleName = accessibleName;
    }

    internal event Action<int>? ScrollRequested;

    internal int Position => _position;
    internal int MaximumPosition => _maximum;

    internal void SetViewport(Rectangle bounds, int position, int maximum, int pageSize, int smallChange = 1)
    {
        var show = maximum > 0 && bounds.Width > 0 && bounds.Height > 0;
        if (Bounds != bounds) Bounds = bounds;
        if (_position != position || _maximum != maximum || _pageSize != pageSize)
        {
            _position = position;
            _maximum = maximum;
            _pageSize = Math.Max(1, pageSize);
            Invalidate();
        }
        _smallChange = smallChange;
        Visible = show;
    }

    private int TrackLength => _horizontal ? Width : Height;
    private int ThumbLength => Math.Min(TrackLength, Math.Max(16 * DeviceDpi / 96,
        (int)Math.Round(TrackLength * (_pageSize / ((double)_maximum + _pageSize)))));
    private int ThumbTravel => TrackLength - ThumbLength;
    private int ThumbStart => _maximum == 0 ? 0 : (int)Math.Round(ThumbTravel * (_position / (double)_maximum));

    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(E7Theme.Raised);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_maximum <= 0 || TrackLength <= 0) return;
        var crossSize = _horizontal ? Height : Width;
        var thickness = Math.Max(1, Math.Min(crossSize, (_hovered || _dragging ? 8 : 6) * DeviceDpi / 96));
        var inset = (crossSize - thickness) / 2;
        var bounds = _horizontal
            ? new Rectangle(ThumbStart, inset, ThumbLength, thickness)
            : new Rectangle(inset, ThumbStart, thickness, ThumbLength);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = E7Theme.RoundedRect(bounds, Math.Max(1, thickness / 2));
        using var brush = new SolidBrush(_hovered || _dragging ? E7Theme.Muted : E7Theme.InputBorder);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maximum <= 0) return;
        var offset = _horizontal ? e.X : e.Y;
        var start = ThumbStart;
        if (offset < start || offset >= start + ThumbLength)
        {
            RequestPosition(_position + Math.Sign(offset - start) * _pageSize);
            return;
        }
        _dragOffset = offset - start;
        _dragging = true;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || ThumbTravel <= 0) return;
        var start = Math.Clamp((_horizontal ? e.X : e.Y) - _dragOffset, 0, ThumbTravel);
        RequestPosition((int)Math.Round(_maximum * (start / (double)ThumbTravel)));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragging) Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        _dragging = false;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var lines = SystemInformation.MouseWheelScrollLines;
        var step = lines < 0 ? _pageSize : _smallChange * lines;
        RequestPosition(_position - step * Math.Sign(e.Delta));
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        base.OnMouseWheel(e);
    }

    private void RequestPosition(int value)
    {
        var position = Math.Clamp(value, 0, _maximum);
        if (position != _position) ScrollRequested?.Invoke(position);
    }
}
