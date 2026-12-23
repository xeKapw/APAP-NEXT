global using Apap.Games.AzurPromilia;
using System.Diagnostics;
using System.Net;
using Apap.NavLab;

var root=Directory.GetCurrentDirectory();
while(!File.Exists(Path.Combine(root,"APAP-NEXT.slnx")))
    root=Directory.GetParent(root)?.FullName??throw new DirectoryNotFoundException("APAP-NEXT");
if (args.FirstOrDefault() is "--export-runtime" or "--check-runtime")
{
    RuntimeGrid.Run(root,args);
    return;
}
var maps=new Dictionary<string,Lazy<LabMap>>();
foreach(string id in new[]{"sprout-valley","felis"})maps[id]=new(()=>new(root,id));
int export=Array.IndexOf(args,"--export-felis");
if(export>=0)
{
    if(export+1>=args.Length)throw new ArgumentException("--export-felis <colliders/101.npz>");
    TerrainBake.Export(maps["felis"].Value,args[export+1],Path.Combine(root,".work","navlab","export","felis"));
    return;
}
if(args.Contains("--bake") || args.Contains("--install"))
{
    int option=Array.IndexOf(args,"--map");
    var id=option<0?"sprout-valley":args.ElementAtOrDefault(option+1);
    if(id==null || !maps.TryGetValue(id,out var map))
        throw new ArgumentException("--map sprout-valley | felis");
    if(args.Contains("--install"))map.Value.Install();
    else map.Value.BakeAll();
    return;
}
if(args.Contains("--install-flag"))
{
    var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"APAP-NEXT-FarmLab");
    var path=Path.Combine(home,"models","navigation","custom_pin_flag_rgba.png");
    var source=Path.GetFullPath(Path.Combine(root,"../v92/assets/map/custom_pin_flag_rgba.png"));
    using var icon=OpenCvSharp.Cv2.ImRead(source,OpenCvSharp.ImreadModes.Unchanged);
    if(icon.Empty()||icon.Channels()!=4)throw new InvalidDataException(source);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.Copy(source,path,true);
    Console.WriteLine($"{icon.Width}x{icon.Height} {path}");
    return;
}
if(args.Contains("--check")){LabChecks.Run(maps["sprout-valley"].Value,maps["felis"].Value);return;}
if(Array.IndexOf(args,"--route") is int routeArg && routeArg>=0)
{
    var route=Apap.Core.JsonFile.Read<Apap.Games.AzurPromilia.Route>(args[routeArg+1]);
    LabChecks.CheckRoute(maps[route.MapId].Value,route);
    return;
}

var builder=WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
var app=builder.Build();
var key=Guid.NewGuid().ToString("N");
string prefix="/"+key;
app.Use(async(ctx,next)=>{
    var req=ctx.Request;
    if(req.Host.Host!="127.0.0.1" || !req.Path.StartsWithSegments(prefix) ||
        req.Headers["Sec-Fetch-Site"]=="cross-site"){ctx.Response.StatusCode=404;return;}
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; frame-ancestors 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data:";
    ctx.Response.Headers.CacheControl="no-store";
    await next();
});
var group=app.MapGroup(prefix);
foreach(var (name,relative,type) in new (string,string,string)[]{
    ("","tools/NavLab/page.html","text/html; charset=utf-8"),
    ("lab.css","tools/NavLab/lab.css","text/css"),
    ("lab.js","tools/NavLab/lab.js","text/javascript"),
    ("draw.js","tools/NavLab/draw.js","text/javascript"),
    ("labels.json","web/src/navlab.zh-CN.json","application/json"),
    ("mark.svg","web/public/mark.svg","image/svg+xml")})
    group.MapGet("/"+name,()=>Results.File(Path.Combine(root,relative),type));

foreach(var (id,lazy) in maps)
{
    var api=group.MapGroup("/"+id);
    Task? bake=null;
    api.MapPost("/bake",(HttpRequest req)=>{
        if(req.Headers["X-NavLab"]!="local" || lazy.Value.Grid==null)return Results.BadRequest();
        lock(lazy)
            if(bake==null||bake.IsFaulted)bake=Task.Run(lazy.Value.BakeAll);
        return Results.Ok();
    });
    api.MapGet("/cache",()=>new{count=lazy.Value.Grid?.TileCount??0,total=lazy.Value.TileTotal,
        generated=lazy.Value.Generated,failed=bake?.IsFaulted??false,running=bake!=null&&!bake.IsCompleted});
    api.MapGet("/measure",(double h,double d,double r,double error,bool above)=>
        Results.Ok(Altitude.Estimate(h,d,r,error,above)));
    api.MapGet("/meta",()=>lazy.Value.Meta());
    api.MapGet("/image",()=>Results.Bytes(lazy.Value.Image.Value,"image/jpeg"));
    api.MapGet("/track",()=>lazy.Value.Track());
    api.MapGet("/inspect",(double x,double z)=>Valid(x,z)?Results.Ok(lazy.Value.Inspect(x,z)):Results.BadRequest());
    api.MapGet("/pads",(double x,double z)=>Valid(x,z)?Results.Ok(lazy.Value.Candidates(x,z)):Results.BadRequest());
    api.MapGet("/launch",(int speed,double seconds)=>speed is >=300 and <=2500 && seconds is >=0 and <=15
        ?Results.Ok(LaunchTiming.Launch(speed,seconds)):Results.BadRequest());
    api.MapGet("/region",(int x,int z,int w,int h,int step)=>Valid(x,z)&&w is >0 and <=360 && h is >0 and <=360 && step is >=1 and <=32
        ?Results.Bytes(lazy.Value.Region(x,z,w,h,step)):Results.BadRequest());
    api.MapGet("/section",(int x,int z,int u,int v)=>Valid(x,z)&&Valid(u,v)&&new Cell(x,z).Distance(new(u,v))<=500
        ? Results.Ok(lazy.Value.Section(new(x,z),new(u,v))):Results.BadRequest());
    api.MapGet("/path",(int x,int z,int u,int v,int a,int b,CancellationToken token)=>
        Valid(x,z)&&Valid(u,v)&&lazy.Value.Grid is {} grid?
        Results.Ok(grid.Find(new(new(x,z),a),new(new(u,v),b),token)):Results.BadRequest());
}
await app.StartAsync();
string url=app.Urls.Single()+prefix+"/";
Console.WriteLine(url);
if(!args.Contains("--no-open")) Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
await app.WaitForShutdownAsync();
static bool Valid(double x,double z)=>Math.Abs(x)<=2100&&Math.Abs(z)<=2100;
