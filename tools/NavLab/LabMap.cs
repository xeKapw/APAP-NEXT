using System.Text.Json;
using System.Security.Cryptography;
using Apap.Core;
using Apap.Games.AzurPromilia;
using OpenCvSharp;
using Microsoft.Data.Sqlite;

namespace Apap.NavLab;

internal sealed class LabMap
{
    public readonly string Id;
    public readonly AtlasInfo Atlas;
    public readonly NavMeshPack Mesh;
    public readonly string PackPath;
    public readonly LayerGrid? Grid;
    public readonly Structures Objects;
    public readonly Surfaces? Source;
    public readonly Lazy<byte[]> Image;
    private readonly string home;
    private readonly byte[] relief,states;
    private readonly List<double[]> walls=[],anchors=[],roads=[];
    public readonly List<Landmark> Teleports=[];
    public readonly TeleportNode[] Nodes;
    internal record Landmark(string Label,double X,double Z,double Height);
    private readonly GroundPlanner planner;
    private readonly int cols,rows;
    private readonly double xmin,zmin;
    private readonly int width,height;
    private readonly string cache;

    public LabMap(string root,string id)
    {
        Id=id;
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        int sid=NavMeshPack.SceneIdFor(id)!.Value;
        string mid=id.Replace('-','_');
        home=new[]{"APAP-NEXT-FarmIntegration","APAP-NEXT","APAP-NEXT-FarmLab"}.Select(d=>Path.Combine(local,d)).First(d=>
            File.Exists(Path.Combine(d,"maps",Id,"active.json"))&&File.Exists(Path.Combine(d,"nav_packs",$"nav_{sid}.apnav")));
        string mapDir=Path.Combine(home,"maps",Id);
        var active=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(mapDir,"active.json"))).RootElement;
        Atlas=active.GetProperty("data").Deserialize<AtlasInfo>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        string image=Path.Combine(mapDir,Path.GetFileName(active.GetProperty("image").GetString()!));
        Image=new(()=>{
            using var full=Cv2.ImRead(image);
            using var half=new Mat();
            Cv2.Resize(full,half,new Size(4096,4096),interpolation:InterpolationFlags.Area);
            return half.ToBytes(".jpg",new ImageEncodingParam(ImwriteFlags.JpegQuality,91));
        });
        string pack=Path.Combine(home,"nav_packs");
        string v92=Path.GetFullPath(Path.Combine(root,"../v92/assets/map"));
        string data=Path.GetFullPath(Path.Combine(root,"../data/assets/map/nav_exp"));
        string npz=Path.Combine(data,$"nav_mesh_{sid}.npz");
        string apnv=PackPath=Path.Combine(pack,$"nav_{sid}.apnav");
        string apgr=Path.Combine(pack,$"nav_graph_{sid}.apgr");
        Mesh=NavMeshPack.TryLoadForMap(home,Id)??throw new InvalidDataException(Id);
        Objects=new(apnv,Mesh);
        List<(WorldPoint A,WorldPoint B)> edges=[],sketch=[];
        Mesh.AddGroundLines(Atlas,edges,sketch);
        double[] Project((WorldPoint A,WorldPoint B) line)=>[East(line.A.X),North(line.A.Y),East(line.B.X),North(line.B.Y)];
        walls.AddRange(edges.Select(Project));roads.AddRange(sketch.Select(Project));
        planner=new(Atlas,new Apap.Games.AzurPromilia.Route("lab","lab",Id,Atlas.Version,1,[]),Mesh);
        var ground=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"content/games/azur-promilia/kibo/v1",$"relief-{Id}.json"))).RootElement;
        relief=ground.GetProperty("decimeters").GetBytesFromBase64();
        cols=ground.GetProperty("cols").GetInt32();rows=ground.GetProperty("rows").GetInt32();
        if(ground.GetProperty("mapId").GetString()!=Id || ground.GetProperty("width").GetInt32()!=Atlas.Width ||
            ground.GetProperty("height").GetInt32()!=Atlas.Height || relief.Length!=cols*rows*2)
            throw new InvalidDataException("Atlas and relief mismatch");
        Nodes=ground.GetProperty("teleports").Deserialize<KiboSite[]>(JsonFile.Options)!
            .Where(s=>s.Teleportable).Select(s=>TeleportNode.Project(s,Atlas.MetersPerPixel)).ToArray();
        foreach(var site in Nodes)
        {
            if(site.Landing is {} p && site.LandingAltitude is {} height)
                Teleports.Add(new(site.Label,East(p.X),North(p.Y),height));
        }
        var bitmap=Path.Combine(pack,"nav2d_"+mid);
        if(!File.Exists(bitmap+".json") || !File.Exists(bitmap+".png"))
            bitmap=Path.Combine(v92,"nav_2d","nav2d_"+mid);
        var meta=JsonDocument.Parse(File.ReadAllBytes(bitmap+".json")).RootElement;
        xmin=meta.GetProperty("xmin").GetDouble();zmin=meta.GetProperty("zmin").GetDouble();
        using var mat=Cv2.ImRead(bitmap+".png",ImreadModes.Grayscale);
        width=mat.Width;height=mat.Height;
        if(width!=meta.GetProperty("gw").GetInt32()||height!=meta.GetProperty("gh").GetInt32()||
            meta.GetProperty("cell_m").GetDouble()!=1||meta.GetProperty("map_id").GetString()!=mid||
            meta.GetProperty("scale").GetDouble()!=Mesh.Scale||meta.GetProperty("ox").GetDouble()!=Mesh.OriginX||
            meta.GetProperty("oz").GetDouble()!=Mesh.OriginZ)throw new InvalidDataException(mid);
        states=new byte[width*height];
        System.Runtime.InteropServices.Marshal.Copy(mat.Data,states,0,states.Length);
        var pins=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(v92,$"z_cal_pins_{mid}.json"))).RootElement;
        foreach(var p in pins.GetProperty("points").EnumerateArray())
        {
            double x=Mesh.OriginX+p[0].GetDouble()/Mesh.Scale,z=Mesh.OriginZ+p[1].GetDouble()/Mesh.Scale;
            if(Atlas.Contains(World(x,z)))anchors.Add([x,z,p[2].GetDouble()]);
        }
        cache=Path.Combine(root,".work","navlab",Id);
        if(File.Exists(npz))
        {
            Source=new(npz);
            using var key=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(string path in new[]{npz,apnv,apgr,Path.Combine(mapDir,"active.json")})
                if(File.Exists(path))key.AppendData(File.ReadAllBytes(path));
            cache=Path.Combine(cache,"v1-"+Convert.ToHexString(key.GetHashAndReset())[..16]);
            var baker=new LayerBaker(Source,cache,(a,b)=>planner.Clear(World(a.X,a.Z),World(b.X,b.Z)),Objects.Blocked);
            Grid=new(baker.Load);
        }
    }

    public WorldPoint World(double x,double z)=>new((Atlas.Width*.5+(x-Mesh.OriginX)*Mesh.Scale)*Atlas.MetersPerPixel,
        (Atlas.Height*.5-(z-Mesh.OriginZ)*Mesh.Scale)*Atlas.MetersPerPixel);
    double East(double x)=>Mesh.OriginX+(x/Atlas.MetersPerPixel-Atlas.Width*.5)/Mesh.Scale;
    double North(double y)=>Mesh.OriginZ+(Atlas.Height*.5-y/Atlas.MetersPerPixel)/Mesh.Scale;
    public byte State(Cell p)
    {
        int x=(int)(p.X-xmin),z=(int)(p.Z-zmin);
        return (uint)x<width&&(uint)z<height?states[z*width+x]:(byte)255;
    }

    public double? Relief(WorldPoint p)
    {
        if(!Atlas.Contains(p))return null;
        double x=p.X/(Atlas.Width*Atlas.MetersPerPixel)*(cols-1),y=p.Y/(Atlas.Height*Atlas.MetersPerPixel)*(rows-1);
        int i=Math.Min(cols-2,(int)x),j=Math.Min(rows-2,(int)y);
        double Row(int k)
        {
            int offset=(k*cols+i)*2;
            return BitConverter.ToInt16(relief,offset)*(1-x+i)+BitConverter.ToInt16(relief,offset+2)*(x-i);
        }
        return Math.Round((Row(j)*(1-y+j)+Row(j+1)*(y-j))/10,1);
    }

    public object Meta()=>new {Id,scale=Mesh.Scale,ox=Mesh.OriginX,oz=Mesh.OriginZ,Atlas.MetersPerPixel,Atlas.Width,Atlas.Height,
        layered=Grid!=null,walls,roads,anchors,Teleports,trees=Objects.Trees,spacing=Math.Round(Atlas.Width/(cols-1d)/Mesh.Scale,2)};
    public object Inspect(double x,double z)
    {
        var p=World(x,z);
        var cell=new Cell((int)Math.Round(x),(int)Math.Round(z));
        return new {p.X,p.Y,ground=Relief(p),state=State(cell),apnv=Mesh.TryGroundHeight(Atlas,p,out float g)?Math.Round(g,2):(double?)null,
            top=Mesh.TryObstacleHeight(Atlas,p,out float h)?Math.Round(h,2):(double?)null,
            surfaces=Source?.At(x,z).Select(s=>new{height=Math.Round(s.Height,2),kind=s.Tag}),
            layers=Grid?.At(cell).Select((l,i)=>new{l.Height,l.Kind,l.Links,
                estimate=Grid.Interpolate(x,z,i) is {} h ? (double?)Math.Round(h,2):null,
                neighbors=Cell.Steps.Select((step,k)=>l.Target(k)<0 ? null :
                    (double?)Grid.At(cell+step)[l.Target(k)].Height)}),
            anchors=anchors.Select(a=>new{pin=a,distance=Math.Sqrt(Math.Pow(x-a[0],2)+Math.Pow(z-a[1],2))})
                .OrderBy(a=>a.distance).Take(3).Select(a=>new{a.distance,a.pin,
                    flat=Landing(new((int)Math.Round(a.pin[0]),(int)Math.Round(a.pin[1]))) is {} pad &&
                        Math.Abs(pad.Height-a.pin[2])<=1})};
    }

    internal FlightTerrain.Pad? Landing(Cell center) =>
        Grid == null ? null : new FlightTerrain(Atlas,Mesh,Grid).Landing(center);
    public List<FlightTerrain.Pad> Candidates(double x,double z) =>
        Grid == null ? [] : new FlightTerrain(Atlas,Mesh,Grid).Candidates(x,z);
    public byte[] Region(int x,int z,int w,int h,int step)
    {
        using var stream=new MemoryStream(w*h*13);
        using var writer=new BinaryWriter(stream);
        for(int j=z;j<z+h*step;j+=step)
        for(int i=x;i<x+w*step;i+=step)
        {
            var cell=new Cell(i,j);
            var p=World(i,j);
            var layers=Atlas.Contains(p)?Grid?.At(cell)??[]:[];
            writer.Write(State(cell));
            writer.Write(Relief(p) is {} r?(short)Math.Round(r*10):short.MinValue);
            writer.Write(Mesh.TryGroundHeight(Atlas,p,out float g)?(short)Math.Round(g*10):short.MinValue);
            writer.Write((byte)layers.Length);
            foreach(var l in layers){writer.Write(l.Dm);writer.Write(l.Kind);writer.Write(l.Links);}
        }
        return stream.ToArray();
    }

    public object Section(Cell a,Cell b)
    {
        int count=Math.Max(1,(int)Math.Ceiling(a.Distance(b)));
        var samples=Enumerable.Range(0,count+1).Select(i=>{
            double t=(double)i/count;
            var c=new Cell((int)Math.Round(a.X+(b.X-a.X)*t),(int)Math.Round(a.Z+(b.Z-a.Z)*t));
            var p=World(c.X,c.Z);
            return new {d=t*a.Distance(b),ground=Relief(p),apnv=Mesh.TryGroundHeight(Atlas,p,out var g)?(double?)g:null,
                levels=Grid?.At(c).Select(l=>l.Height)};
        });
        return new { samples,cut=Objects.Cut(a,b) };
    }

    public object Track()
    {
        foreach(string dir in new[]{home,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"APAP-NEXT")}.Distinct())
        {
            string path=Path.Combine(dir,"records","runs.sqlite3");
            if(!File.Exists(path))continue;
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                SELECT r.id,r.plugin,s.x,s.y FROM runs r JOIN samples s ON r.id=s.run
                WHERE r.id=(SELECT max(id) FROM runs WHERE map_id=$map AND EXISTS(SELECT 1 FROM samples WHERE run=runs.id))
                ORDER BY s.id LIMIT 30000
                """;
            cmd.Parameters.AddWithValue("$map",Id);
            using var reader=cmd.ExecuteReader();
            var points=new List<double[]>();
            long id=0;string plugin="";
            while(reader.Read())
            {
                id=reader.GetInt64(0);plugin=reader.GetString(1);
                points.Add([East(reader.GetDouble(2)),North(reader.GetDouble(3))]);
            }
            if(points.Count!=0)return new{id=id.ToString(),plugin,points};
        }
        return new{points=Array.Empty<double[]>()};
    }

    public int TileTotal {get;private set;}
    public void Install()
    {
        if(Path.GetFileName(home)!="APAP-NEXT-FarmLab" || Grid==null)throw new InvalidOperationException("FarmLab only");
        BakeAll();
        string path=Path.Combine(home,"nav_packs",$"nav_{Mesh.SceneId}.aplayers");
        using var bytes=new MemoryStream();
        using var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true);
        writer.Write(LayerGrid.Magic);writer.Write(Mesh.SceneId);writer.Write(Mesh.SourceHash);
        writer.Write(Atlas.Width);writer.Write(Atlas.Height);writer.Write(Atlas.MetersPerPixel);
        writer.Write(TileTotal);
        var origin=new Cell((int)East(0),(int)North(Atlas.Height*Atlas.MetersPerPixel)).Tile;
        var last=new Cell((int)East(Atlas.Width*Atlas.MetersPerPixel),(int)North(0)).Tile;
        var histogram=new int[16];
        for(int z=origin.Z;z<=last.Z;z++)
        for(int x=origin.X;x<=last.X;x++)
        {
            byte[] block=File.ReadAllBytes(Path.Combine(cache,$"{x}_{z}.bin"));
            foreach(var cell in LayerGrid.Decode(new(x,z),new MemoryStream(block)))
                histogram[cell.Length]++;
            writer.Write(x);writer.Write(z);writer.Write(block.Length);writer.Write(block);
        }
        writer.Write(SHA256.HashData(bytes.GetBuffer().AsSpan(0,(int)bytes.Length)));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllBytes(temp,bytes.ToArray());
        if(!LayerGrid.OpenVerified(temp,Mesh.SceneId,Mesh.SourceHash).Matches(Atlas))throw new InvalidDataException();
        File.Move(temp,path,true);
        Console.WriteLine($"Cells by surface count: {string.Join(',',histogram)}");
        Console.WriteLine(path);
    }
    public int Generated {get;private set;}
    public void BakeAll()
    {
        if(Grid==null)throw new InvalidOperationException("No source for this map");
        var a=new Cell((int)East(0),(int)North(Atlas.Height*Atlas.MetersPerPixel)).Tile;
        var b=new Cell((int)East(Atlas.Width*Atlas.MetersPerPixel),(int)North(0)).Tile;
        TileTotal=(b.X-a.X+1)*(b.Z-a.Z+1);
        Generated=0;
        for(int z=a.Z;z<=b.Z;z++)
        {
            for(int x=a.X;x<=b.X;x++)
            {
                Grid.At(new Cell(x*Cell.TileSize,z*Cell.TileSize));
                Generated++;
            }
            Console.WriteLine($"Tiles: {Grid.TileCount}");
        }
        Console.WriteLine(cache);
    }
}
