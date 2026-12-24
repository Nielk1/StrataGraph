namespace StrataGraph.Documents;

public enum BrushMode { Paint, Raise, Lower, Smooth, Sample, Select, Workflow }

/// <summary>Interpolated, constant-strength stroke. A sample is affected once per stroke.</summary>
public sealed class BrushStroke : IDisposable
{
    private readonly Edit _edit;
    private readonly Field _field;
    private readonly BrushMode _mode;
    private readonly int _radius;
    private readonly object _value;
    private readonly Area? _clip;
    private readonly HashSet<int> _visited = [];
    private readonly Array? _before;
    private (int X,int Y)? _last;
    public BrushStroke(FieldDocument doc, Field field, BrushMode mode, int radius, object value, Area? clip = null)
    {
        if (!field.Editable || !doc.Fields.Contains(field) || radius is < 0 or > 1024 || mode > BrushMode.Smooth)
            throw new InvalidOperationException("Choose an editable field and valid brush.");
        if (mode != BrushMode.Paint && !field.Numeric) throw new InvalidOperationException("Choose Paint for discrete fields.");
        (_field,_mode,_radius,_value,_clip) = (field,mode,radius,value,clip);
        _before = mode == BrushMode.Smooth ? field.Snapshot() : null;
        _edit = doc.Begin(mode.ToString());
    }
    public void Move(int x, int y)
    {
        if (!_field.Contains(x,y)) return;
        var (a,b) = _last ?? (x,y);
        int n = Math.Max(1,Math.Max(Math.Abs(a-x),Math.Abs(b-y)));
        for (int i = 1; i <= n; i++)
            Dab(a+(int)Math.Round((x-a)*(double)i/n), b+(int)Math.Round((y-b)*(double)i/n));
        _last = (x,y);
    }
    private void Dab(int cx,int cy)
    {
        var r = Area.Around(cx,cy,_radius,_field);
        for (int y = r.Y; y < r.Y+r.Height; y++)
            for (int x = r.X; x < r.X+r.Width; x++)
            {
                if ((x-cx)*(x-cx)+(y-cy)*(y-cy) > _radius*_radius || (_clip is { } mask && !mask.Contains(x,y))
                    || !_visited.Add(y*_field.Width+x)) continue;
                object result = _value;
                if (_mode == BrushMode.Smooth)
                {
                    double sum = 0;
                    int count = 0;
                    for (int j = y-1; j <= y+1; j++)
                        for (int i = x-1; i <= x+1; i++)
                            if (_field.Contains(i,j)) { sum += Samples.Number(_before!.GetValue(j,i)!); count++; }
                    result = Samples.ConvertNumber(_field.ElementType, sum/count);
                }
                else if (_mode != BrushMode.Paint)
                {
                    double delta = Math.Abs(Samples.Number(_value)) * (_mode == BrushMode.Raise ? 1 : -1);
                    result = Samples.ConvertNumber(_field.ElementType,_field.Number(x,y)+delta);
                }
                _edit.Set(_field,x,y,result);
            }
    }
    public void Commit() => _edit.Commit();
    public void Dispose() => _edit.Dispose();
}
