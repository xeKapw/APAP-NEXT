using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using Apap.Games.AzurPromilia;

namespace Apap.NavLab;

// APNV stores a decimated preview. It is useful for cross-sections, not authoritative collision.
internal sealed class Structures
{
    private readonly Vector3[] vertices;
    private readonly int[] triangles,vs,ts;
    private readonly float[] instances;
    internal readonly List<double[]> Trees=[];
    private readonly Dictionary<Cell,List<double[]>> trunks=[];
    private readonly NavMeshPack pack;
    public Structures(string path,NavMeshPack mesh)
    {
        pack=mesh;
        using var input=File.OpenRead(path);
        input.Position=16;
        using var stream=new ZLibStream(input,CompressionMode.Decompress);
        using var r=new BinaryReader(stream);
        var meta=r.ReadBytes(78);
        int U16(int i)=>BitConverter.ToUInt16(meta,i);
        int Count(int i)=>BitConverter.ToInt32(meta,i);
        T[] Read<T>(int n) where T:unmanaged
        {
            var values=new T[n];
            stream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            return values;
        }
        _=Read<byte>(5*U16(0)*U16(0)+2*U16(4)*U16(4));
        vs=Read<int>(U16(26));ts=Read<int>(U16(28));
        vertices=Read<Vector3>(Count(54));
        triangles=Read<int>(Count(58));
        instances=Read<float>(Count(62)*17);
        for(int i=0;i<Count(66);i++)
        {
            double x=r.ReadSingle()/mesh.Scale+mesh.OriginX,low=r.ReadSingle(),z=r.ReadSingle()/mesh.Scale+mesh.OriginZ;
            double radius=r.ReadSingle()/mesh.Scale,high=r.ReadSingle();
            double[] tree=[x,z,radius,low,high];
            Trees.Add(tree);
            for(int a=(int)Math.Floor(x-radius-.35);a<=x+radius+.35;a++)
            for(int b=(int)Math.Floor(z-radius-.35);b<=z+radius+.35;b++)
            {
                if((a-x)*(a-x)+(b-z)*(b-z)>Math.Pow(radius+.35,2))continue;
                if(!trunks.TryGetValue(new(a,b),out var list))trunks[new(a,b)]=list=[];
                list.Add(tree);
            }
        }
    }

    public bool Blocked(Cell p,float height)
    {
        if(trunks.TryGetValue(p,out var list))
            foreach(var tree in list)
                if(tree[3]<height+1.8 && tree[4]>height+.25)return true;
        return false;
    }

    public List<double[]> Cut(Cell a,Cell b)
    {
        var result=new List<double[]>();
        double length=a.Distance(b);
        if(length==0)return result;
        double dx=(b.X-a.X)/length,dz=(b.Z-a.Z)/length;
        double Along(Vector3 p)=>(p.X-a.X)*dx+(p.Z-a.Z)*dz;
        double Side(Vector3 p)=>(p.X-a.X)*dz-(p.Z-a.Z)*dx;
        for(int o=0;o<instances.Length;o+=17)
        {
            double X(int j)=>instances[o+j]/pack.Scale+pack.OriginX;
            double Z(int j)=>instances[o+j]/pack.Scale+pack.OriginZ;
            if(X(13)>Math.Max(a.X,b.X)||X(15)<Math.Min(a.X,b.X)||Z(14)>Math.Max(a.Z,b.Z)||Z(16)<Math.Min(a.Z,b.Z))continue;
            int m=(int)instances[o];
            if(m<0||m+1>=ts.Length||m+1>=vs.Length)continue;
            Vector3 Transform(int i)
            {
                var p=vertices[vs[m]+triangles[i]];
                float Axis(int j)=>p.X*instances[o+j]+p.Y*instances[o+j+1]+p.Z*instances[o+j+2]+instances[o+j+3];
                return new(Axis(1),Axis(5),Axis(9));
            }
            for(int i=ts[m];i+2<ts[m+1];i+=3)
            {
                Vector3 u=Transform(i),v=Transform(i+1),w=Transform(i+2);
                Vector3? first=null;
                for(int j=0;j<3;j++)
                {
                    double s=Side(u),t=Side(v);
                    if((s<0)!=(t<0))
                    {
                        var hit=Vector3.Lerp(u,v,(float)(s/(s-t)));
                        if(first is {} f)
                        {
                            double x=Along(f),y=Along(hit);
                            if(Math.Max(x,y)>=0&&Math.Min(x,y)<=length)
                                result.Add([Math.Round(x,2),Math.Round(f.Y,2),Math.Round(y,2),Math.Round(hit.Y,2)]);
                        }
                        first=hit;
                    }
                    (u,v,w)=(v,w,u);
                }
            }
        }
        return result;
    }
}
