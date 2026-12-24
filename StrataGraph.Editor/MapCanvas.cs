using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StrataGraph.Documents;
using RGB = StrataGraph.Engine.Types.Vector3D<byte>;

namespace StrataGraph.Editor;

internal static class Palette
{
    private static readonly int[] Swatches = [
        0x314357,0x67BEB5,0xDF9B52,0xAC93E1,0x7FA955,0xDC6772,0x6E9FDA,0xE9C36E,
        0xA3735A,0xADD5EA,0xD586B6,0x38684C,0xE7EAD6,0x8D9DAE,0xE39383,0x60CBE1
    ];

    public static int Mix(int a, int b, double t)
    {
        int C(int shift) => (int)(((a>>shift)&255)*(1-t)+((b>>shift)&255)*t);
        return (C(16)<<16) | (C(8)<<8) | C(0);
    }
    public static int Id(int index) => Swatches[index & 15];
    public static (double Min, double Span) Range(Field field)
    {
        if (field.Spec.Format is "u8" or "rgb24") return (0,255);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int y = 0; y < field.Height; y++)
            for (int x = 0; x < field.Width; x++)
            {
                double v = field.Number(x,y);
                if (!double.IsFinite(v)) continue;
                min = Math.Min(min,v);
                max = Math.Max(max,v);
            }
        return max > min ? (min,max-min) : (double.IsFinite(min) ? min : 0,1);
    }
    public static int Pixel(Field field, int x, int y, (double Min,double Span) range)
    {
        object raw = field[x,y];
        if (raw is RGB rgb) return (rgb.X<<16) | (rgb.Y<<8) | rgb.Z;
        if (raw is bool flag) return flag ? 0x59DFC7 : 0x1C2C43;
        double value = Samples.Number(raw);
        if (!double.IsFinite(value)) return 0xFF00FF;
        if (field.ElementType.IsEnum || field.Spec.Format == "u4") return Id((int)value);
        double t = Math.Clamp((value-range.Min)/range.Span,0,1);
        if (field.Spec.Format == "u8") return (int)value * 0x010101;
        return t < .5 ? Mix(0x192B4A,0x338B86,t*2) : Mix(0x338B86,0xFFF0C7,t*2-1);
    }
}

public sealed class MapCanvas : FrameworkElement
{
    private Field? _field;
    private WriteableBitmap? _bitmap;
    private (double Min,double Span) _range;
    private double _zoom = 1;
    private Vector _offset;
    private Point? _pan;
    public bool Lines;
    public Area? Selection;
    public (int X,int Y,int R)? CursorCell;
    private double Scale => _field == null ? 1 : Math.Max(.00001, _zoom * .95 *
        Math.Min(ActualWidth/_field.Width,ActualHeight/_field.Height));
    private Point Origin => new((ActualWidth-_field!.Width*Scale)*.5+_offset.X, (ActualHeight-_field.Height*Scale)*.5+_offset.Y);
    public MapCanvas()
    {
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.NearestNeighbor);
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }
    public void Fit() { _zoom = 1; _offset = default; InvalidateVisual(); }
    public void Display(Field field)
    {
        if (_field?.Width != field.Width || _field.Height != field.Height) Fit();
        _field = field;
        _range = Palette.Range(field);
        _bitmap = new WriteableBitmap(field.Width,field.Height,96,96,PixelFormats.Bgr32,null);
        Update(new Area(0,0,field.Width,field.Height));
    }
    public void Update(Area area)
    {
        if (_bitmap == null || _field == null) return;
        var buffer = new int[area.Width*area.Height];
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
                buffer[y*area.Width+x] = Palette.Pixel(_field,x+area.X,y+area.Y,_range);
        _bitmap.WritePixels(new Int32Rect(area.X,area.Y,area.Width,area.Height),buffer,area.Width*4,0);
        InvalidateVisual();
    }
    public (int X,int Y)? Pick(Point p)
    {
        if (_field == null) return null;
        Vector v = (p-Origin)/Scale;
        int x = (int)Math.Floor(v.X), y = (int)Math.Floor(v.Y);
        return _field.Contains(x,y) ? (x,y) : null;
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_field == null || IsMouseCaptured) return;
        Point p = e.GetPosition(this);
        Vector cell = (p-Origin)/Scale;
        _zoom = Math.Clamp(_zoom*Math.Pow(1.25,e.Delta/120d),.2,4096);
        _offset += p-(Origin+cell*Scale);
        InvalidateVisual();
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) return;
        _pan = e.GetPosition(this);
        CaptureMouse();
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_pan != null) ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _pan = null;
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pan is not { } p) return;
        _offset += e.GetPosition(this)-p;
        _pan = e.GetPosition(this);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if (_bitmap == null || _field == null) return;
        var o = Origin;
        double s = Scale;
        dc.DrawImage(_bitmap,new Rect(o.X,o.Y,s*_field.Width,s*_field.Height));
        if (Lines && s >= 7)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(110,0,0,0)),1);
            int x0 = Math.Max(0,(int)Math.Floor(-o.X/s)), y0 = Math.Max(0,(int)Math.Floor(-o.Y/s));
            for (int y = y0; y < _field.Height && o.Y+y*s < ActualHeight; y++)
                for (int x = x0; x < _field.Width && o.X+x*s < ActualWidth; x++)
                {
                    var r = new Rect(o.X+x*s,o.Y+y*s,s,s);
                    dc.DrawRectangle(null,pen,r);
                    if (s < 29) continue;
                    string label = Samples.Format(_field[x,y]);
                    var text = new FormattedText(label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                        new Typeface("Consolas"),12,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    if (text.Width > s-4) continue;
                    var pos = new Point(r.X+(s-text.Width)*.5,r.Y+(s-text.Height)*.5);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(130,0,0,0)),null,
                        new Rect(pos.X-2,pos.Y,text.Width+4,text.Height));
                    dc.DrawText(text,pos);
                }
        }
        if (Selection is { } a)
            dc.DrawRectangle(null,new Pen(Brushes.Gold,2),new Rect(o.X+a.X*s,o.Y+a.Y*s,s*a.Width,s*a.Height));
        if (CursorCell is { } c)
        {
            var p = new Point(o.X+(c.X+.5)*s,o.Y+(c.Y+.5)*s);
            double r = Math.Max(3,(c.R+.5)*s);
            dc.DrawEllipse(null,new Pen(Brushes.Black,3),p,r,r);
            dc.DrawEllipse(null,new Pen(Brushes.White,1),p,r,r);
        }
    }
}
