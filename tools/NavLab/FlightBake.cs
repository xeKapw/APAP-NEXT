using System.IO.Compression;
using System.Numerics;

namespace Apap.NavLab;

internal static class FlightBake
{
    internal static float[] Raster(NavMeshPack map, string file)
    {
        using var zip = ZipFile.OpenRead(file);
        T[] Read<T>(string name, string type = "<f4") where T : unmanaged => Surfaces.ReadArray<T>(zip, name, type);
        var kinds = Read<byte>("kind", "|u1");
        var matrices = Read<float>("matrix");
        var centers = Read<Vector3>("center");
        var sizes = Read<Vector3>("size");
        var radii = Read<float>("radius");
        var heights = Read<float>("height");
        var axes = Read<byte>("direction", "|u1");
        var meshes = Read<int>("mesh", "<i4");
        var starts = Read<int>("mesh_vertex_starts", "<i4");
        var faces = Read<int>("mesh_triangle_starts", "<i4");
        var vertices = Read<Vector3>("mesh_vertices");
        var indices = Read<int>("mesh_triangles", "<i4");
        int n = map.GridWidth;
        float step = map.CellMeters;
        var result = new float[n*n];
        Array.Fill(result, float.NaN);
        void Box(Vector3 lo, Vector3 hi)
        {
            int left = Math.Max(0, (int)Math.Ceiling((lo.X-map.XMin)/step-.5));
            int right = Math.Min(n-1, (int)Math.Floor((hi.X-map.XMin)/step+.5));
            int bottom = Math.Max(0, (int)Math.Ceiling((lo.Z-map.ZMin)/step-.5));
            int top = Math.Min(n-1, (int)Math.Floor((hi.Z-map.ZMin)/step+.5));
            for (int z=bottom; z<=top; z++)
            for (int x=left; x<=right; x++)
            {
                ref float h = ref result[z*n+x];
                if (!float.IsFinite(h) || hi.Y > h) h = hi.Y;
            }
        }
        // Bound each small triangle separately so a large mesh does not fill its entire footprint.
        void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            float ab=Vector3.DistanceSquared(a,b), bc=Vector3.DistanceSquared(b,c), ca=Vector3.DistanceSquared(c,a);
            if (Math.Max(ab, Math.Max(bc,ca)) <= step*step)
            {
                Box(Vector3.Min(a,Vector3.Min(b,c)),Vector3.Max(a,Vector3.Max(b,c)));
                return;
            }
            if (bc>ab && bc>=ca) (a,b,c)=(b,c,a);
            else if (ca>ab) (a,b,c)=(c,a,b);
            var mid=(a+b)/2;
            Triangle(a,mid,c);
            Triangle(mid,b,c);
        }
        var transformed = new Vector3[vertices.Length];
        for(int i=0; i<kinds.Length; i++)
        {
            Vector3 Transform(Vector3 v, bool extent=false)
            {
                Vector3 p=default;
                for(int k=0;k<3;k++)
                {
                    int j=i*12+k*4;
                    Vector3 row=new(matrices[j],matrices[j+1],matrices[j+2]);
                    p[k]=extent ? Vector3.Dot(v,Vector3.Abs(row)) : Vector3.Dot(v,row)+matrices[j+3];
                }
                if (!float.IsFinite(p.X+p.Y+p.Z)) throw new InvalidDataException(file);
                return p;
            }
            if (kinds[i]==2)
            {
                int m=meshes[i];
                if (m<0) continue;
                int start=starts[m];
                for(int j=start;j<starts[m+1];j++) transformed[j]=Transform(vertices[j]);
                for(int j=3*faces[m];j<3*faces[m+1];j+=3)
                    Triangle(transformed[start+indices[j]],transformed[start+indices[j+1]],transformed[start+indices[j+2]]);
                continue;
            }
            var half=Vector3.Abs(sizes[i])/2;
            if(kinds[i]==3)
            {
                half=new(radii[i]);
                half[axes[i]]=Math.Max(radii[i], heights[i]/2);
            }
            else if(kinds[i]!=0) continue;
            var center=Transform(centers[i]);
            var r=Transform(half,true);
            Box(center-r,center+r);
        }
        Console.WriteLine($"{map.MapId} collider cells={result.Count(float.IsFinite)} max={result.Where(float.IsFinite).Max()}");
        return result;
    }
}
