using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenCvSharp;

namespace Apap.NavLab;

// Rebuild the raster sections only. Preserve local preview geometry and tree instances.
// APNV uses square grids. Cover the atlas, aligning all three grids to the same scene metres.
internal static class TerrainBake
{
    public static void Export(LabMap map,string colliders,string output)
    {
        var mesh=map.Mesh;
        if(Path.GetFileNameWithoutExtension(colliders)!=mesh.SceneId.ToString())
            throw new ArgumentException("Collider scene mismatch",nameof(colliders));
        var source=map.Source??throw new InvalidDataException("Missing source");
        int radius=4*(int)Math.Ceiling(Math.Max(map.Atlas.Width,map.Atlas.Height)/(8*mesh.Scale));
        int x0=checked((int)mesh.OriginX-radius),z0=checked((int)mesh.OriginZ-radius);
        int n=2*radius+1,w=radius+1,f=radius/2+1;
        var elevation=new float[n*n];
        var state=new byte[n*n];
        Array.Fill(elevation,float.NaN);
        var start=new Cell(x0,z0).Tile;
        var end=new Cell(x0+n-1,z0+n-1).Tile;
        const int size=Cell.TileSize;
        for(int tz=start.Z;tz<=end.Z;tz++)
        for(int tx=start.X;tx<=end.X;tx++)
        {
            var tile=source.Raster(new(tx,tz));
            for(int z=0;z<size;z++)
            for(int x=0;x<size;x++)
            {
                int col=tx*size+x-x0,row=tz*size+z-z0;
                if((uint)row>=n || (uint)col>=n || tile[(z+1)*(size+2)+x+1] is not {Count:>0} list)continue;
                var top=list[^1];
                int i=row*n+col;
                elevation[i]=top.Height;
                state[i]=top.Tag switch {0=>3,4=>4,1=>1,_=>0};
            }
        }
        var tags=new byte[w*w];
        var ground=new float[w*w];
        for(int z=0;z<w;z++)
        for(int x=0;x<w;x++)
        {
            int i=2*(z*n+x);
            tags[z*w+x]=state[i] switch {3=>0,4=>4,1=>1,_=>255};
            ground[z*w+x]=elevation[i];
        }
        var obstacle=Obstacles(colliders,w,x0,z0,ground);
        // This legacy preview is indexed [x,z]. Never use relief to fill holes in navigation.
        var fine=new float[f*f];
        for(int x=0;x<f;x++)
        for(int z=0;z<f;z++)
        {
            float h=elevation[4*(z*n+x)];
            fine[x*f+z]=float.IsFinite(h)?h:(float)(map.Relief(map.World(x0+4*x,z0+4*z))??0);
        }
        Directory.CreateDirectory(output);
        var file=Path.Combine(output,Path.GetFileName(map.PackPath));
        WritePack(map.PackPath,file,x0,z0,w,f,tags,ground,obstacle,fine);
        var check=NavMeshPack.LoadFromFiles(map.Id,file);
        if(map.Teleports.Any(tp=>!check.TryGroundHeight(map.Atlas,map.World(tp.X,tp.Z),out _)))
            throw new InvalidDataException("Missing TP coverage");
        // Same cliff thresholds as the 1m reference. Layers retain the original adjacency.
        int[] offsets=[1,-1,n,-n];
        for(int z=1;z<n-1;z++)
        for(int x=1;x<n-1;x++)
        {
            int i=z*n+x;
            if(state[i]!=3)continue;
            foreach(int d in offsets)
            {
                float dh=Math.Abs(elevation[i]-elevation[i+d]);
                if(dh>=3.2f){state[i]=0;break;}
                if(dh>=2)state[i]=2;
            }
        }
        string bitmap=Path.Combine(output,"nav2d_"+map.Id.Replace('-','_'));
        using var mat=Mat.FromPixelData(n,n,MatType.CV_8UC1,state);
        if(!Cv2.ImWrite(bitmap+".png",mat))throw new IOException(bitmap);
        File.WriteAllText(bitmap+".json",JsonSerializer.Serialize(new {
            map_id=map.Id.Replace('-','_'),gw=n,gh=n,cell_m=1,xmin=x0,zmin=z0,
            scale=mesh.Scale,ox=mesh.OriginX,oz=mesh.OriginZ
        }));
        Console.WriteLine($"{file} {w}x{w}, ({x0},{z0})..({x0+n-1},{z0+n-1}), {ground.Count(float.IsFinite)} ground, {obstacle.Count(float.IsFinite)} obstacles");
    }

    private static void WritePack(string previous,string path,int x0,int z0,int w,int f,
        byte[] tags,float[] ground,float[] obstacles,float[] fine)
    {
        using var input=File.OpenRead(previous);
        using var reader=new BinaryReader(input);
        var header=reader.ReadBytes(16);
        using var payload=new MemoryStream();
        using(var inflater=new ZLibStream(input,CompressionMode.Decompress))inflater.CopyTo(payload);
        var data=payload.ToArray();
        int old=BitConverter.ToUInt16(data,0),oldFine=BitConverter.ToUInt16(data,4);
        int geometry=78+5*old*old+2*oldFine*oldFine;
        using var result=File.Create(path);
        using var writer=new BinaryWriter(result);
        writer.Write(header);
        using(var zlib=new ZLibStream(result,CompressionLevel.Optimal,true))
        using(var b=new BinaryWriter(zlib))
        {
            b.Write(checked((ushort)w));b.Write((ushort)2000);
            b.Write(checked((ushort)f));b.Write((ushort)4000);
            b.Write((float)x0);b.Write((float)z0);b.Write((ushort)0);
            b.Write((float)x0);b.Write((float)z0);b.Write(data,26,4);
            ushort[] Quantize(float[] a)
            {
                float min=a.Where(float.IsFinite).Min(),max=a.Where(float.IsFinite).Max();
                float step=Math.Max(.02f,(max-min)/65534);
                b.Write(min);b.Write(step);
                return Array.ConvertAll(a,h=>float.IsFinite(h)?
                    (ushort)Math.Clamp(Math.Round((h-min)/step),0,65534):ushort.MaxValue);
            }
            var g=Quantize(ground);var o=Quantize(obstacles);var preview=Quantize(fine);
            b.Write(data,54,24);
            b.Write(tags);
            b.Write(MemoryMarshal.AsBytes(g.AsSpan()));
            b.Write(MemoryMarshal.AsBytes(o.AsSpan()));
            b.Write(MemoryMarshal.AsBytes(preview.AsSpan()));
            b.Write(data.AsSpan(geometry));
        }
        result.Position=8;
        writer.Write(78+5*w*w+2*f*f+data.Length-geometry);
        writer.Write(checked((int)result.Length-16));
    }

    // Reproject the existing box, mesh and capsule bounds. No world-gate boxes are imported.
    private static float[] Obstacles(string path,int w,int x0,int z0,float[] ground)
    {
        using var zip=ZipFile.OpenRead(path);
        var kind=Surfaces.ReadArray<byte>(zip,"kind","|u1");
        var matrix=Surfaces.ReadArray<float>(zip,"matrix","<f4");
        var center=Surfaces.ReadArray<Vector3>(zip,"center","<f4");
        var size=Surfaces.ReadArray<Vector3>(zip,"size","<f4");
        var radius=Surfaces.ReadArray<float>(zip,"radius","<f4");
        var height=Surfaces.ReadArray<float>(zip,"height","<f4");
        var axis=Surfaces.ReadArray<byte>(zip,"direction","|u1");
        var mesh=Surfaces.ReadArray<int>(zip,"mesh","<i4");
        var starts=Surfaces.ReadArray<int>(zip,"mesh_vertex_starts","<i4");
        var vertices=Surfaces.ReadArray<Vector3>(zip,"mesh_vertices","<f4");
        var bounds=new (Vector3 Center,Vector3 Half)[starts.Length-1];
        for(int i=0;i<bounds.Length;i++)
        {
            if(starts[i]>=starts[i+1])continue;
            var min=vertices[starts[i]];var max=min;
            for(int j=starts[i]+1;j<starts[i+1];j++)
            {
                min=Vector3.Min(min,vertices[j]);max=Vector3.Max(max,vertices[j]);
            }
            bounds[i]=((min+max)/2,(max-min)/2);
        }
        var tops=new float[w*w];
        Array.Fill(tops,float.NaN);
        for(int i=0;i<kind.Length;i++)
        {
            var c=center[i];Vector3 half;
            if(kind[i]==0)half=Vector3.Abs(size[i])/2;
            else if(kind[i]==2 && (uint)mesh[i]<bounds.Length)(c,half)=bounds[mesh[i]];
            else if(kind[i]==3)
            {
                half=new(radius[i]);
                half[axis[i]]=Math.Max(radius[i],height[i]/2);
            }
            else continue;
            Vector3 world=default,r=default;
            for(int k=0;k<3;k++)
            {
                int j=i*12+k*4;
                Vector3 row=new(matrix[j],matrix[j+1],matrix[j+2]);
                world[k]=Vector3.Dot(c,row)+matrix[j+3];
                r[k]=Vector3.Dot(half,Vector3.Abs(row));
            }
            if(2*r.Y is <1.5f or >55 || Math.Max(r.X,r.Z)>60)continue;
            var lo=world-r;var hi=world+r;
            int left=Math.Max(0,(int)Math.Floor((lo.X-x0)/2)),right=Math.Min(w-1,(int)Math.Floor((hi.X-x0)/2));
            int low=Math.Max(0,(int)Math.Floor((lo.Z-z0)/2)),high=Math.Min(w-1,(int)Math.Floor((hi.Z-z0)/2));
            for(int z=low;z<=high;z++)
            for(int x=left;x<=right;x++)
            {
                int j=z*w+x;
                if(!float.IsFinite(ground[j]) || lo.Y>ground[j]+22 || hi.Y>ground[j]+35)continue;
                if(!float.IsFinite(tops[j])||tops[j]<hi.Y)tops[j]=hi.Y;
            }
        }
        return tops;
    }
}
