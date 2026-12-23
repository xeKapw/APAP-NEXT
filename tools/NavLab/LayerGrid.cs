using System.IO.Compression;

namespace Apap.NavLab;

internal sealed record Plan(string Status,double Length,int Visited,double[][] Path,bool Direct=false);

internal sealed class LayerBaker(Surfaces source,string directory,Func<Cell,Cell,bool> clear, Func<Cell,float,bool> blocked)
{
    private const int N=Cell.TileSize;
    private static bool Ground(Sample s)=>s.Tag is 0 or 4;
    private Layer[][] Bake(Cell tile)
    {
        var layers=source.Raster(tile);
        var cells=new Layer[N*N][];
        const int stride=N+2;
        for(int i=0;i<layers.Length;i++)
        {
            if(layers[i] is not { } list)continue;
            var p=new Cell(tile.X*N+i%stride-1,tile.Z*N+i/stride-1);
            for(int j=0;j<list.Count;j++)
                if(blocked(p,list[j].Height) || !clear(p,p))
                    list[j]=list[j] with {Tag=255};
        }
        for(int z=0;z<N;z++)
        for(int x=0;x<N;x++)
        {
            int i=(z+1)*stride+x+1;
            var p=new Cell(tile.X*N+x,tile.Z*N+z);
            if(layers[i] is not {Count:>0} list){cells[z*N+x]=[];continue;}
            if(list.Count>15)throw new InvalidDataException("Too many stacked surfaces");
            var cell=cells[z*N+x]=new Layer[list.Count];
            for(int level=0;level<cell.Length;level++)
            {
                var a=list[level];
                uint links=0;
                if(Ground(a))
                for(int k=0;k<Cell.Steps.Length;k++)
                {
                    var d=Cell.Steps[k];
                    if(layers[i+d.Z*stride+d.X] is not {} other)continue;
                    if(k>=4 && (!Side(layers[i+d.X],a) || !Side(layers[i+d.Z*stride],a)))continue;
                    var q=p+d;
                    if(!clear(p,q))continue;
                    double best=1.81;
                    int target=-1;
                    for(int j=0;j<other.Count;j++)
                    {
                        var b=other[j];
                        double dh=Math.Abs(a.Height-b.Height);
                        if(!Ground(b) || dh>=best || !source.Connected(a.Face,b.Face,p,q))continue;
                        best=dh;
                        target=j;
                    }
                    if(target is >=0 and <15)links|=(uint)(target+1)<<(4*k);
                }
                cell[level]=new(checked((short)Math.Round(a.Height*10)),a.Tag switch{0=>3,4=>4,1=>1,_=>0},links);
            }
        }
        return cells;
        static bool Side(List<Sample>? list,Sample a)
        {
            if(list!=null) foreach(var s in list)if(Ground(s) && Math.Abs(s.Height-a.Height)<=1.8)return true;
            return false;
        }
    }

    // Compact local tile: no triangle IDs, geometry, screenshots or user routes.
    internal Layer[][] Load(Cell key)
    {
        string path=Path.Combine(directory,$"{key.X}_{key.Z}.bin");
        if(File.Exists(path))
        {
            try
            {
                return LayerGrid.Decode(key,File.OpenRead(path));
            }
            catch(Exception e) when(e is EndOfStreamException or InvalidDataException) { }
        }
        var result=Bake(key);
        Directory.CreateDirectory(directory);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var w=new BinaryWriter(new ZLibStream(File.Create(temp),CompressionLevel.Fastest)))
        {
            w.Write(0x314C5041);w.Write(key.X);w.Write(key.Z);
            foreach(var layers in result)
            {
                w.Write((byte)layers.Length);
                foreach(var s in layers){w.Write(s.Dm);w.Write(s.Kind);w.Write(s.Links);}
            }
            w.Write(result.Length);
        }
        File.Move(temp,path,true);
        return result;
    }

}

internal static class LabSampling
{
    public static Plan Find(this LayerGrid grid,Node start,Node goal,CancellationToken token=default)
    {
        if(!grid.Walkable(start)||!grid.Walkable(goal))return new("blocked",0,0,[]);
        if(start.Point.Distance(goal.Point)>400)return new("far",0,0,[]);
        var nodes=grid.Search(start,goal.Point,n=>n==goal,(_,_)=>true,token,out int visited);
        if(nodes.Length==0)return new("gap",0,visited,[]);
        double length=start.Point.Distance(goal.Point);
        if(visited>0)length=nodes.Zip(nodes.Skip(1),(a,b)=>a.Point.Distance(b.Point)).Sum();
        return new("ok",Math.Round(length,1),visited,
            nodes.Select(n=>new double[]{n.Point.X,n.Point.Z,grid.At(n.Point)[n.Level].Height}).ToArray(),visited==0);
    }

    // The four corners must resolve to one surface by both routes around the square.
    // A neighbouring cell may have a different number of floors.
    public static double? Interpolate(this LayerGrid grid,double x,double z,int level)
    {
        var p=new Cell((int)Math.Round(x),(int)Math.Round(z));
        int dx=x>=p.X?0:2,dz=z>=p.Z?1:3;
        Layer? Read(Cell cell,int i)
        {
            var layers=grid.At(cell);
            return (uint)i<layers.Length && layers[i].Kind>=3 ? layers[i] : null;
        }
        if(Read(p,level) is not {} a)return null;
        var px=p+Cell.Steps[dx];
        var pz=p+Cell.Steps[dz];
        double u=Math.Abs(x-p.X),v=Math.Abs(z-p.Z);
        if(u==0&&v==0)return a.Height;
        var b=Read(px,a.Target(dx));
        var c=Read(pz,a.Target(dz));
        if(u==0)return a.Height*(1-v)+c?.Height*v;
        if(v==0)return a.Height*(1-u)+b?.Height*u;
        if(b is not {} east || c is not {} north || east.Target(dz)!=north.Target(dx)
            || Read(px+Cell.Steps[dz],east.Target(dz)) is not {} d)return null;
        return (a.Height*(1-u)+east.Height*u)*(1-v)+(north.Height*(1-u)+d.Height*u)*v;
    }
}
