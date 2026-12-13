using System.IO;

using System.Text.Json;
using System.Windows.Media.Media3D;

namespace Tunnelito.Orbit;

public static class CountryBorders
{
    sealed record Country(string Name,List<(int Offset,int Length)> Features);
    static readonly Lazy<Dictionary<string,Country>> countries=new(Load);
    static readonly Dictionary<string,MeshGeometry3D> meshes=new(StringComparer.OrdinalIgnoreCase);
    static readonly Queue<string> order=new();
    public static string? Name(string code)=>countries.Value.GetValueOrDefault(code)?.Name;
    public static MeshGeometry3D? Mesh(string code)
    {
        if(!countries.Value.TryGetValue(code,out var country))return null;
        lock(meshes)
        {
            if(meshes.TryGetValue(code,out var cached))return cached;
            var mesh=Build(ReadRings(country));
            if(order.Count>=4)meshes.Remove(order.Dequeue());
            order.Enqueue(code);
            return meshes[code]=mesh;
        }
    }
    static Stream OpenMap()
    {
        var assembly=typeof(CountryBorders).Assembly;
        return assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n=>n.EndsWith("countries.geojson")))!;
    }
    static Dictionary<string,Country> Load()
    {
        using var stream=OpenMap();
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var reader=new Utf8JsonReader(bytes);
        var result=new Dictionary<string,Country>(StringComparer.OrdinalIgnoreCase);
        while(reader.Read())
        {
            if(reader.TokenType!=JsonTokenType.StartObject || reader.CurrentDepth!=2)continue;
            int start=checked((int)reader.TokenStartIndex);
            string? code=null, name=null;
            while(reader.Read() && reader.TokenType!=JsonTokenType.EndObject)
            {
                bool properties=reader.ValueTextEquals("properties"u8);
                reader.Read();
                if(!properties){reader.Skip();continue;}
                using var props=JsonDocument.ParseValue(ref reader);
                code=props.RootElement.GetProperty("code").GetString();
                name=props.RootElement.GetProperty("name").GetString();
            }
            if(code==null || name==null)throw new JsonException("Missing country metadata");
            if(!result.TryGetValue(code,out var entry))result[code]=entry=new Country(name,[]);
            entry.Features.Add((start,checked((int)reader.BytesConsumed)-start));
        }
        return result;
    }
    static List<Point3D[]> ReadRings(Country country)
    {
        using var stream=OpenMap();
        var rings=new List<Point3D[]>();
        foreach(var (offset,length) in country.Features)
        {
            stream.Position=offset;
            var bytes=new byte[length];
            stream.ReadExactly(bytes);
            using var document=JsonDocument.Parse(bytes);
            var feature=document.RootElement;
            void Polygon(JsonElement polygon)
            {
                foreach(var ring in polygon.EnumerateArray())
                {
                    var points=ring.EnumerateArray().Select(p=>Sphere(p[1].GetDouble(),p[0].GetDouble())).Distinct().ToArray();
                    if(points.Length<3)continue;
                    var dense=new List<Point3D>();
                    for(int i=0;i<points.Length;i++)
                    {
                        var a=(Vector3D)points[i];var b=(Vector3D)points[(i+1)%points.Length];
                        int steps=Math.Max(1,(int)Math.Ceiling(Math.Acos(Math.Clamp(Vector3D.DotProduct(a,b),-1,1))/.015));
                        for(int j=0;j<steps;j++){var v=a+(b-a)*((double)j/steps);v.Normalize();dense.Add((Point3D)v);}
                    }
                    rings.Add(dense.ToArray());
                }
            }
            var geometry=feature.GetProperty("geometry");var coordinates=geometry.GetProperty("coordinates");
            if(geometry.GetProperty("type").GetString()=="Polygon")Polygon(coordinates);else foreach(var polygon in coordinates.EnumerateArray())Polygon(polygon);
        }
        return rings;
    }
    static Point3D Sphere(double latitude,double longitude)
    {
        double lat=latitude*Math.PI/180,lon=longitude*Math.PI/180;return new(Math.Cos(lat)*Math.Sin(lon),Math.Sin(lat),Math.Cos(lat)*Math.Cos(lon));
    }
    static MeshGeometry3D Build(List<Point3D[]> rings)
    {
        var mesh=new MeshGeometry3D();
        foreach(var ring in rings)
        {
            int first=mesh.Positions.Count;
            for(int i=0;i<ring.Length;i++)
            {
                var center=(Vector3D)ring[i];var tangent=ring[(i+1)%ring.Length]-ring[(i+ring.Length-1)%ring.Length];
                var side=Vector3D.CrossProduct(center,tangent);if(side.LengthSquared<1e-18)side=Vector3D.CrossProduct(center,new Vector3D(0,1,0));if(side.LengthSquared<1e-18)side=new Vector3D(1,0,0);side.Normalize();
                mesh.Positions.Add((Point3D)(center*1.006+side*.003));mesh.Positions.Add((Point3D)(center*1.006-side*.003));
            }
            for(int i=0;i<ring.Length;i++)
            {
                int a=first+2*i,b=first+2*((i+1)%ring.Length);foreach(int index in new[]{a,b,a+1,a+1,b,b+1})mesh.TriangleIndices.Add(index);
            }
        }
        mesh.Freeze();return mesh;
    }
}
