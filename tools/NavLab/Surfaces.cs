using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Apap.NavLab;



internal readonly record struct Sample(float Height, int Face, byte Tag);

internal sealed class Surfaces
{
    private readonly Vector3[] vertices;
    private readonly int[] indices, starts, links;
    private readonly byte[] tags;
    private readonly Dictionary<Cell, List<int>> bins = [];

    internal static T[] ReadArray<T>(ZipArchive zip,string name,string dtype) where T:unmanaged
    {
        var entry = zip.GetEntry(name+".npy") ?? throw new InvalidDataException(name);
        if (entry.Length is < 10 or > 256_000_000) throw new InvalidDataException(name);
        using var input = new BinaryReader(entry.Open());
        if (input.ReadByte()!=147 || Encoding.ASCII.GetString(input.ReadBytes(5))!="NUMPY") throw new InvalidDataException(name);
        var major = input.ReadByte();
        input.ReadByte();
        int length = major==1 ? input.ReadUInt16() : input.ReadInt32();
        if (length is < 1 or > 65536) throw new InvalidDataException(name);
        var header = Encoding.ASCII.GetString(input.ReadBytes(length));
        if (!header.Contains("'"+dtype+"'") || !header.Contains("'fortran_order': False")) throw new InvalidDataException(name);
        int bytes = checked((int)entry.Length - (major==1 ? 10 : 12) - length);
        var values = new T[bytes / Marshal.SizeOf<T>()];
        var data = MemoryMarshal.AsBytes(values.AsSpan());
        if (data.Length != bytes) throw new InvalidDataException(name);
        input.BaseStream.ReadExactly(data);
        return values;
    }

    public Surfaces(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        vertices=ReadArray<Vector3>(zip,"vertices","<f4");
        indices=ReadArray<int>(zip,"triangles","<u4");
        tags=ReadArray<byte>(zip,"tags","|u1");
        starts=ReadArray<int>(zip,"link_starts","<u4");
        links=ReadArray<int>(zip,"links","<u4");
        if (tags.Length*3!=indices.Length || starts.Length!=tags.Length+1 || starts[^1]!=links.Length ||
            indices.Any(i=>(uint)i>=vertices.Length) || links.Any(i=>(uint)i>=tags.Length))
            throw new InvalidDataException("Mesh topology");
        for(int f=0; f<tags.Length; f++)
        {
            if (starts[f]>starts[f+1] || starts[f]<0) throw new InvalidDataException("Mesh adjacency");
            var (a,b,c)=Triangle(f);
            var lo=Vector3.Min(a,Vector3.Min(b,c));
            var hi=Vector3.Max(a,Vector3.Max(b,c));
            var min=new Cell((int)Math.Floor(lo.X),(int)Math.Floor(lo.Z)).Tile;
            var max=new Cell((int)Math.Ceiling(hi.X),(int)Math.Ceiling(hi.Z)).Tile;
            for(int z=min.Z;z<=max.Z;z++)
            for(int x=min.X;x<=max.X;x++)
            {
                var tile=new Cell(x,z);
                if (!bins.TryGetValue(tile,out var list)) bins[tile]=list=[];
                list.Add(f);
            }
        }
    }

    private (Vector3 A,Vector3 B,Vector3 C) Triangle(int f) =>
        (vertices[indices[3*f]],vertices[indices[3*f+1]],vertices[indices[3*f+2]]);

    private static double Area(Vector3 a,Vector3 b,double x,double z) =>
        ((double)b.X-a.X)*(z-a.Z)-((double)b.Z-a.Z)*(x-a.X);

    public List<Sample> At(double x,double z)
    {
        var result=new List<Sample>();
        var tile=new Cell((int)Math.Floor(x),(int)Math.Floor(z)).Tile;
        if (!bins.TryGetValue(tile,out var faces)) return result;
        foreach(int f in faces)
            if (Height(f,x,z) is { } h) Add(result,new(h,f,tags[f]));
        return result;
    }

    private float? Height(int f,double x,double z)
    {
        var (a,b,c)=Triangle(f);
        double area=Area(a,b,c.X,c.Z);
        if(Math.Abs(area)<1e-8)return null;
        double u=Area(b,c,x,z)/area, v=Area(c,a,x,z)/area, w=1-u-v;
        if(Math.Min(u,Math.Min(v,w)) < -1e-6)return null;
        return (float)(u*a.Y+v*b.Y+w*c.Y);
    }

    private static void Add(List<Sample> list,Sample s)
    {
        int i=0;
        for(;i<list.Count;i++)
        {
            if(Math.Abs(list[i].Height-s.Height)<.05)
            {
                if(s.Tag==4 || list[i].Tag==1)list[i]=s;
                return;
            }
            if(list[i].Height>s.Height)break;
        }
        list.Insert(i,s);
    }

    // One-cell halo makes cross-tile links identical to links inside the tile.
    public List<Sample>?[] Raster(Cell tile)
    {
        const int size=Cell.TileSize+2;
        int x0=tile.X*Cell.TileSize-1,z0=tile.Z*Cell.TileSize-1;
        var samples=new List<Sample>?[size*size];
        for(int tz=tile.Z-1;tz<=tile.Z+1;tz++)
        for(int tx=tile.X-1;tx<=tile.X+1;tx++)
        {
            if(!bins.TryGetValue(new(tx,tz),out var faces))continue;
            foreach(int f in faces)
            {
                var (a,b,c)=Triangle(f);
                var lo=Vector3.Min(a,Vector3.Min(b,c));
                var hi=Vector3.Max(a,Vector3.Max(b,c));
                int left=Math.Max(x0,Math.Max(tx*Cell.TileSize,(int)Math.Ceiling(lo.X)));
                int right=Math.Min(x0+size-1,Math.Min((tx+1)*Cell.TileSize-1,(int)Math.Floor(hi.X)));
                int bottom=Math.Max(z0,Math.Max(tz*Cell.TileSize,(int)Math.Ceiling(lo.Z)));
                int top=Math.Min(z0+size-1,Math.Min((tz+1)*Cell.TileSize-1,(int)Math.Floor(hi.Z)));
                for(int z=bottom;z<=top;z++)
                for(int x=left;x<=right;x++)
                    if(Height(f,x,z) is {} h)Add(samples[(z-z0)*size+x-x0]??=[],new(h,f,tags[f]));
            }
        }
        return samples;
    }

    // Walk only adjacent faces whose projected intervals touch along this exact metre.
    // A distant stair connecting two floors cannot authorise a local jump.
    public bool Connected(int from,int to,Cell p,Cell q)
    {
        if(from==to)return true;
        Span<int> visited=stackalloc int[64];
        Span<double> ends=stackalloc double[64];
        visited[0]=from;
        if(!Interval(from,p,q,out _,out ends[0])) return false;
        int count=1;
        for(int i=0;i<count;i++)
        {
            int face=visited[i];
            for(int k=starts[face];k<starts[face+1];k++)
            {
                int f=links[k];
                if(tags[f] is not (0 or 4) || visited[..count].Contains(f))continue;
                if(!Interval(f,p,q,out double entry,out double end) || entry>ends[i]+.0001)continue;
                if(f==to)return end>=.9999;
                if(count==visited.Length)return false;
                visited[count]=f;
                ends[count++]=end;
            }
        }
        return false;
    }

    private bool Interval(int face,Cell p,Cell q,out double lo,out double hi)
    {
        var (a,b,c)=Triangle(face);
        double sign=Math.Sign(Area(a,b,c.X,c.Z));
        lo=0;hi=1;
        if(sign==0)return false;
        for(int k=0;k<3;k++)
        {
            double u=sign*Area(a,b,p.X,p.Z),v=sign*Area(a,b,q.X,q.Z);
            if(u<-.00001 && v<-.00001)return false;
            if(u<-.00001)lo=Math.Max(lo,u/(u-v));
            if(v<-.00001)hi=Math.Min(hi,u/(u-v));
            if(lo>hi+.00001)return false;
            (a,b,c)=(b,c,a);
        }
        return true;
    }
}
