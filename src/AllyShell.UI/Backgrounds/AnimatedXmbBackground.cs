using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AllyShell.Core.Theming;

namespace AllyShell.UI.Backgrounds;

public sealed class AnimatedXmbBackground : Grid
{
    private const int Columns=80,Rows=9,LayerCount=3;
    private readonly Stopwatch _clock=Stopwatch.StartNew();
    private readonly Viewport3D _viewport=new();
    private readonly RibbonLayer[] _layers=new RibbonLayer[LayerCount];
    private readonly ParticleLayer _particles=new();
    private TimeSpan _lastFrame;
    private double _timeOffset;
    private BackgroundSettings _settings=new();

    public AnimatedXmbBackground()
    {
        ClipToBounds=true;var scene=new Model3DGroup();scene.Children.Add(new AmbientLight(Color.FromRgb(52,58,72)));scene.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-.25,-.5,-1)));
        for(var i=0;i<LayerCount;i++){_layers[i]=new RibbonLayer(Columns,Rows);scene.Children.Add(_layers[i].Model);}
        _viewport.Camera=new PerspectiveCamera(new Point3D(0,.15,8),new Vector3D(0,0,-8),new Vector3D(0,1,0),52);_viewport.Children.Add(new ModelVisual3D{Content=scene});Children.Add(_viewport);Children.Add(_particles);
        Loaded+=(_,_)=>CompositionTarget.Rendering+=RenderFrame;Unloaded+=(_,_)=>CompositionTarget.Rendering-=RenderFrame;IsVisibleChanged+=(_,_)=>{if(IsVisible){_clock.Restart();_lastFrame=TimeSpan.FromSeconds(_timeOffset);}else if(_clock.IsRunning){_timeOffset+=_clock.Elapsed.TotalSeconds;_clock.Reset();}};
    }
    public BackgroundSettings Settings{get=>_settings;set{_settings=value;ApplyStyle();Render(_timeOffset+_clock.Elapsed.TotalSeconds);}}
    private void RenderFrame(object? sender,EventArgs e){if(!IsVisible||ActualWidth<=0||ActualHeight<=0||_settings.Effect is BackgroundEffect.Static or BackgroundEffect.CustomImage or BackgroundEffect.XmbImage)return;var now=TimeSpan.FromSeconds(_timeOffset+_clock.Elapsed.TotalSeconds);var fps=Math.Clamp(_settings.FpsLimit,15,60);if((now-_lastFrame).TotalSeconds<1d/fps)return;_lastFrame=now;Render(now.TotalSeconds);}
    private void ApplyStyle()
    {
        Background=new SolidColorBrush(Parse(_settings.ThemeColor,Color.FromRgb(9,11,24)));var visible=_settings.Effect switch{BackgroundEffect.ClassicWave=>1,BackgroundEffect.SilkWave=>2,BackgroundEffect.Ribbon=>3,_=>0};var raw=Parse(_settings.WaveColor,Color.FromRgb(136,207,255));var brightness=Math.Clamp(_settings.SurfaceBrightness,.25,1.75);var color=Color.FromRgb((byte)Math.Min(255,raw.R*brightness),(byte)Math.Min(255,raw.G*brightness),(byte)Math.Min(255,raw.B*brightness));
        for(var i=0;i<LayerCount;i++)_layers[i].SetAppearance(color,i<visible?_settings.WaveOpacity*(1-i*.16):0,_settings.Effect==BackgroundEffect.Ribbon?42:18);
        _viewport.Visibility=visible>0?Visibility.Visible:Visibility.Collapsed;_particles.Visibility=(_settings.ShowParticles||_settings.Effect==BackgroundEffect.Particles)?Visibility.Visible:Visibility.Collapsed;
    }
    private void Render(double time){if(_viewport.Visibility==Visibility.Visible)for(var i=0;i<LayerCount;i++)UpdateLayer(_layers[i],i,time);if(_particles.Visibility==Visibility.Visible)_particles.Draw(time,_settings);}
    private void UpdateLayer(RibbonLayer layer,int index,double time)
    {
        var phase=time*_settings.AnimationSpeed*(.24+index*.035)+index*1.37;var profile=_settings.Effect==BackgroundEffect.ClassicWave?.58:_settings.Effect==BackgroundEffect.SilkWave?.86:1d;var amplitude=_settings.WaveHeight/72d*.42*profile;var baseWidth=_settings.WaveThickness/42d*.36*profile;
        for(var row=0;row<Rows;row++)for(var column=0;column<Columns;column++)
        {
            var u=column/(double)(Columns-1);var v=row/(double)(Rows-1)*2-1;var x=(u-.5)*12;var edge=Math.Pow(Math.Max(0,Math.Sin(Math.PI*u)),.35+_settings.EdgeSoftness*1.4);var width=baseWidth*(.08+.92*edge)*(.32+.68*(.5+.5*Math.Sin(x*.43+phase*.71+index)));var twist=Math.Sin(x*.57-phase*.83+index*.7);var center=-.12+index*.08+Math.Sin(x*.48+phase)*amplitude*.34+Math.Sin(x*.19-phase*.37)*amplitude*.2;var y=center+v*width*(.5+.5*Math.Abs(Math.Cos(twist)))+Math.Sin(x*1.08-phase*.61+v*1.7)*amplitude*.12;var z=(Math.Sin(x*.46+phase)*amplitude+v*Math.Sin(twist)*.62+index*.16)*_settings.PerspectiveDepth;layer.Positions[row*Columns+column]=new Point3D(x,y,z);
        }
        for(var row=0;row<Rows;row++)for(var column=0;column<Columns;column++){var left=layer.Positions[row*Columns+Math.Max(0,column-1)];var right=layer.Positions[row*Columns+Math.Min(Columns-1,column+1)];var up=layer.Positions[Math.Max(0,row-1)*Columns+column];var down=layer.Positions[Math.Min(Rows-1,row+1)*Columns+column];var normal=Vector3D.CrossProduct(right-left,down-up);if(normal.LengthSquared>0)normal.Normalize();layer.Normals[row*Columns+column]=normal;}
    }
    private static Color Parse(string value,Color fallback){try{return (Color)ColorConverter.ConvertFromString(value);}catch{return fallback;}}

    private sealed class RibbonLayer
    {
        private readonly SolidColorBrush _brush=new();private readonly SpecularMaterial _specular=new(new SolidColorBrush(Color.FromArgb(120,255,255,255)),36);private readonly MaterialGroup _material=new();
        public Point3DCollection Positions{get;}=new();public Vector3DCollection Normals{get;}=new();public GeometryModel3D Model{get;}
        public RibbonLayer(int columns,int rows){for(var i=0;i<columns*rows;i++){Positions.Add(new());Normals.Add(new Vector3D(0,0,1));}var indices=new Int32Collection();for(var y=0;y<rows-1;y++)for(var x=0;x<columns-1;x++){var a=y*columns+x;var b=a+1;var c=a+columns;var d=c+1;indices.Add(a);indices.Add(c);indices.Add(b);indices.Add(b);indices.Add(c);indices.Add(d);}var mesh=new MeshGeometry3D{Positions=Positions,Normals=Normals,TriangleIndices=indices};_material.Children.Add(new DiffuseMaterial(_brush));_material.Children.Add(_specular);Model=new GeometryModel3D(mesh,_material){BackMaterial=_material};}
        public void SetAppearance(Color color,double opacity,double power){_brush.Color=color;_brush.Opacity=Math.Clamp(opacity,0,.75);_specular.SpecularPower=power;Model.Material=opacity>0?_material:new DiffuseMaterial(Brushes.Transparent);Model.BackMaterial=Model.Material;}
    }

    private sealed class ParticleLayer:FrameworkElement
    {
        private readonly DrawingVisual _visual=new();private readonly Particle[] _data=Create(80);public ParticleLayer(){AddVisualChild(_visual);}protected override int VisualChildrenCount=>1;protected override Visual GetVisualChild(int index)=>_visual;
        public void Draw(double time,BackgroundSettings settings){using var dc=_visual.RenderOpen();var count=Math.Clamp(settings.ParticleDensity,0,_data.Length);var color=Parse(settings.WaveColor,Colors.White);for(var i=0;i<count;i++){var p=_data[i];var life=(time*p.Speed+p.Phase)%1;var fade=Math.Sin(life*Math.PI);var x=((p.X+time*p.Drift)%1)*ActualWidth;var ribbon=.5+Math.Sin(x/Math.Max(1,ActualWidth)*6+time*.24+p.Phase)*.09;var y=(ribbon+(p.Y-.5)*.16)*ActualHeight;var alpha=(byte)Math.Clamp(95*fade*settings.ParticleBrightness,0,180);var brush=new SolidColorBrush(Color.FromArgb(alpha,color.R,color.G,color.B));brush.Freeze();var size=p.Size*(.7+p.Depth);dc.DrawEllipse(brush,null,new Point(x,y),size,size);}}
        private static Particle[] Create(int n){var r=new Random(731);return Enumerable.Range(0,n).Select(_=>new Particle(r.NextDouble(),r.NextDouble(),.025+r.NextDouble()*.04,r.NextDouble(),r.NextDouble()*Math.PI*2,.5+r.NextDouble())).ToArray();}
        private readonly record struct Particle(double X,double Y,double Drift,double Speed,double Phase,double Size,double Depth=1);
    }
}
