using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using StrataGraph.Documents;

namespace StrataGraph.Editor;

/// <summary>Only the mesh is decimated. Barycentric hit coordinates map back to the full resolution field.</summary>
public sealed class SurfaceView : Border
{
    private readonly Viewport3D _viewport = new();
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 48, NearPlaneDistance = .01, FarPlaneDistance = 100 };
    private double _yaw = -.52, _pitch = .79, _distance = 2;
    private Point? _orbit;
    private Field? _height;
    private MeshGeometry3D? _mesh;
    internal TerrainMaterial Textures { get; } = new();

    public SurfaceView()
    {
        Child = _viewport;
        Background = Brushes.Transparent;
        _viewport.Camera = _camera;
        Cursor = Cursors.Cross;
        SizeChanged += (_,_) => UpdateCamera();
        UpdateCamera();
    }
    private void UpdateCamera()
    {
        var d = _distance * Math.Max(1,ActualWidth/Math.Max(ActualHeight,1)*.73);
        var eye = new Vector3D(Math.Sin(_yaw)*Math.Cos(_pitch),Math.Sin(_pitch),Math.Cos(_yaw)*Math.Cos(_pitch))*d;
        _camera.Position = (Point3D)eye;
        _camera.LookDirection = -eye;
        _camera.UpDirection = new Vector3D(0,1,0);
    }
    public void Fit() { _yaw = -.52; _pitch = .79; _distance = 2; UpdateCamera(); }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) return;
        _orbit = e.GetPosition(this);
        CaptureMouse();
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_orbit != null) ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _orbit = null;
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_orbit is not { } p) return;
        var diff = e.GetPosition(this)-p;
        _yaw -= diff.X*.009;
        _pitch = Math.Clamp(_pitch+diff.Y*.008,.04,1.55);
        _orbit = e.GetPosition(this);
        UpdateCamera();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _distance = Math.Clamp(_distance*Math.Pow(.86,e.Delta/120d),.18,8);
        UpdateCamera();
    }
    public (int X,int Y)? Pick(Point p, Field active)
    {
        if (_height == null || _mesh == null || VisualTreeHelper.HitTest(_viewport,p) is not RayMeshGeometry3DHitTestResult hit)
            return null;
        var uv = _mesh.TextureCoordinates;
        var pos = (Vector)uv[hit.VertexIndex1]*hit.VertexWeight1 + (Vector)uv[hit.VertexIndex2]*hit.VertexWeight2 +
                  (Vector)uv[hit.VertexIndex3]*hit.VertexWeight3;
        var d = _height.Spec.Domain;
        var sample = active.Spec.Domain.Nearest(d.X+pos.X*(_height.Width-1)*d.Dx,d.Z+pos.Y*(_height.Height-1)*d.Dz);
        return active.Contains(sample.X,sample.Y) ? sample : null;
    }

    public void Display(FieldDocument doc, Field height, Field active, int mode, double relief, Area? selection)
    {
        _height = height;
        _viewport.Children.Clear();
        _mesh = null;
        if (height.Width < 2 || height.Height < 2) return;
        var mesh = new MeshGeometry3D();
        int w = Math.Min(193,height.Width), h = Math.Min(193,height.Height);
        var d = height.Spec.Domain;
        double sizeX = Math.Abs(d.Dx)*(height.Width-1), sizeZ = Math.Abs(d.Dz)*(height.Height-1);
        double scale = Math.Max(sizeX,sizeZ);
        var range = Palette.Range(height);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double u = (double)x/(w-1), v = (double)y/(h-1);
                double value = height.Number((int)Math.Round(u*(height.Width-1)),(int)Math.Round(v*(height.Height-1)));
                double level = double.IsFinite(value) ? (value-range.Min)/range.Span-.5 : 0;
                mesh.Positions.Add(new Point3D((u-.5)*sizeX/scale,level*relief,(v-.5)*sizeZ/scale));
                mesh.TextureCoordinates.Add(new Point(u,v));
                if (x == 0 || y == 0) continue;
                int i = y*w+x;
                mesh.TriangleIndices.Add(i-w-1); mesh.TriangleIndices.Add(i-1); mesh.TriangleIndices.Add(i);
                mesh.TriangleIndices.Add(i-w-1); mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i-w);
            }
        mesh.Freeze();
        _mesh = mesh;
        var paint = mode switch
        {
            1 => height,
            3 => doc.Fields.FirstOrDefault(f => f.Spec.TerSlot == "color") ?? active,
            _ => active
        };
        var paintRange = paint == height ? range : Palette.Range(paint);
        var sampleMaterial = mode == 2 && doc.HasTerrain ? Textures.CreateSampler(doc) : null;
        int tw = Math.Clamp(height.Width,256,768), th = Math.Clamp(height.Height,256,768);
        var pixels = new int[tw*th];
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                double wx = d.X + d.Dx*x*(height.Width-1d)/(tw-1), wz = d.Z + d.Dz*y*(height.Height-1d)/(th-1);
                var p = paint.Spec.Domain.Nearest(wx,wz);
                int color = sampleMaterial?.Invoke(wx,wz) ?? (paint.Contains(p.X,p.Y)
                    ? Palette.Pixel(paint,p.X,p.Y,paintRange) : 0x343A44);
                var a = active.Spec.Domain.Nearest(wx,wz);
                if (selection?.Contains(a.X,a.Y) == true) color = Palette.Mix(color,0xFFCA48,.38);
                pixels[y*tw+x] = color;
            }
        var bitmap = BitmapSource.Create(tw,th,96,96,PixelFormats.Bgr32,null,pixels,tw*4);
        var material = new DiffuseMaterial(new ImageBrush(bitmap) { Stretch = Stretch.Fill });
        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(114,120,132)));
        scene.Children.Add(new DirectionalLight(Color.FromRgb(205,209,214),new Vector3D(1,-2,1)));
        scene.Children.Add(new GeometryModel3D(mesh,material) { BackMaterial = material });
        scene.Freeze();
        _viewport.Children.Add(new ModelVisual3D { Content = scene });
    }
}
