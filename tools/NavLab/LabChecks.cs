using Apap.Core;
using Route=Apap.Games.AzurPromilia.Route;

namespace Apap.NavLab;

internal static class LabChecks
{
    public static void Run(LabMap m,LabMap f)
    {
        static void Require(bool value,string message)
        {
            if(!value)throw new InvalidDataException(message);
        }

        var grid=m.Grid??throw new InvalidDataException("Missing source for sprout-valley");
        Require(m.Teleports.Count==12 && f.Teleports.Count==13,"Same-map TP coverage");
        var tpOrigin=m.Nodes.Single(n=>n.Id=="tp:1000016");
        Require(tpOrigin.Landing is {} destination && tpOrigin.Pin.DistanceTo(destination) is >12 and <12.3 &&
            destination.DistanceTo(new(630.8344,636.6837))<.6 && tpOrigin.LandingAltitude==104.935,"TP pin and ground landing");
        var cell=new Cell(-302,97);
        var levels=grid.At(cell);
        Require(levels is [{Dm:1655},{Dm:1982}],"Mushroom floors");
        var pos=m.World(cell.X,cell.Z);
        Require(Math.Abs(pos.X-737)<.01&&Math.Abs(pos.Y-909)<.01,"NEXT coordinates");
        Require(m.Mesh.TryGroundHeight(m.Atlas,pos,out var old)&&old>197&&m.State(cell)==4,"Old single level");
        Require(grid.Interpolate(-301.911,97.161,0) is >165 and <166,"Sub-cell lower level");
        Require(grid.Interpolate(-301.911,97.161,7)==null,"No invented levels");
        Require(grid.Find(new(cell,0),new(cell,1)).Status=="gap","Jump between floors");
        Require(grid.Find(new(cell,-1),new(cell,0)).Status=="blocked","Invalid endpoint");
        Require(grid.Find(new(cell,0),new(cell+Cell.Steps[0],0)).Direct,"Clear authored segment");
        Require(!grid.Find(new(new(-320,98),0),new(new(-311,116),0)).Direct,"Lower obstruction");
        Require(grid.At(new(-574,534)).Length==11,"Multi-floor stack");
        if(m.Mesh.Layers is {} installed)
        {
            Require(installed.Matches(m.Atlas) && installed.At(cell).SequenceEqual(levels),"Pack alignment");
            var terrain=new FlightTerrain(m.Atlas,m.Mesh,installed);
            Require(terrain.CellAt(pos)==cell && terrain.Floor(pos)==165.5 && terrain.Landing(cell)==null,
                "A stacked cell has a lower bound but is not a landing pad");
            Require(!terrain.Approach(pos,pos,240),"Do not auto-descend in a stack");
            Require(!terrain.CanAdjust(pos,170,210),"No automatic lift through a roof");
            Require(terrain.Origin(pos,null)==null && terrain.Origin(pos,165.6)==165.6 &&
                terrain.Origin(pos,183)==null,"Only a corroborated origin can choose a floor");
            var candidate=terrain.Candidates(cell.X,cell.Z,12,6).First();
            var pad=terrain.World(candidate.X,candidate.Z);
            var offset=terrain.World(-434.8,351.7);
            var pins=terrain.PinCandidates(offset,null).Take(2).ToArray();
            Require(pins.Length==2 && pins[0].Point==offset && pins[0].InPlace && !pins[1].InPlace &&
                pins[1].Point.DistanceTo(offset)>=5.99,"Prioritize exact player position, then nearby pad");
            Require(!terrain.PinCandidates(pos,205).First().InPlace,"Prefer nearby clear ground at the mushroom edge");
            Require(!terrain.PinCandidates(new(913.25,353.55),null).Any(x=>x.InPlace),
                "Single surface with a tall obstruction is not a reliable flag height");
            Require(terrain.Landing(terrain.CellAt(pad))==candidate && terrain.Approach(pad,pad,candidate.Height+10)
                && !terrain.Approach(pad,pad,candidate.Height+1),"Trusted pad and vertical clearance");
            Require(!terrain.Walk(pos,pad) && terrain.Walk(pad,m.World(candidate.X+1,candidate.Z)),
                "Short ground rejoin cannot start on an unknown layer");
            Require(terrain.CanAdjust(pad,candidate.Height,candidate.Height+20) &&
                !terrain.CanAdjust(pad,candidate.Height+20,candidate.Height+1),"Hover lift and descent floor");
            var farm=new Route("lab","lab",m.Id,m.Atlas.Version,1,[],Purpose:RoutePurpose.Mixed);
            var planner=new GroundPlanner(m.Atlas,farm,m.Mesh);
            var live=planner.Layers??throw new InvalidDataException("Pack inactive");
            var a=m.World(-320,98);var b=m.World(-311,116);
            live.Target(true,167);
            Require(live.Find(a,b,3,null,default,true,goalHeight:163).Length>2 && !live.CanAim(a,b),"Underpass shortcut");
            live.Target(true,196);
            Require(live.Find(a,b,3,null,default,true,goalHeight:197).Length==2 && live.CanAim(a,b),"Upper path");
            live.Target(true,165);
            Require(live.Find(pos,pos,3,null,default,true,goalHeight:198).Length==0,"Runtime level jump");
            Require(!planner.Reaches(new(pos.X,pos.Y,Height:198),pos,null,3),"Wrong level arrival");
            live.Target(true,null);
            var end=m.World(-283,103);
            Require(live.Find(pos,end,3,null,default,true).Length==2 && live.CurrentHeight<166,"Ambiguous landing");
            var obstacle=Geometry.Lerp(pos,end,.5);
            var detour=live.Find(pos,end,3,[obstacle],default,true);
            Require(detour.Length>2 && detour.Zip(detour.Skip(1),(p,q)=>Geometry.Distance(obstacle,p,q)).Min()>=1.4,"Temporary obstruction");
            WorldPoint[] fence=[new(obstacle.X-1,obstacle.Y-2),new(obstacle.X+1,obstacle.Y-2),
                new(obstacle.X+1,obstacle.Y+2),new(obstacle.X-1,obstacle.Y+2)];
            var fenced=new GroundPlanner(m.Atlas,farm with {Fences=[fence]},m.Mesh);
            var around=fenced.Find(pos,end);
            Require(around.Length>2 && around.Zip(around.Skip(1),fenced.Clear).All(x=>x),"Hard fence bypass");
            Require(fenced.Find(pos,obstacle).Length==0,"Inside fence");
            live.Target(true,165);
            live.Observe(m.World(-313,108));
            live.Observe(m.World(-317,108));
            Require(live.CurrentHeight<180,"Roof adopted at pillar");
            Require(new GroundPlanner(m.Atlas,farm with {Flight=true},m.Mesh).Layers==null,"Flight isolation");
            Require(new GroundPlanner(m.Atlas,farm with {Purpose=RoutePurpose.Patrol},m.Mesh).Layers==null,"Patrol isolation");
        }

        void Path(Cell a,Cell b,int floor,double lo,double hi)
        {
            var result=grid.Find(new(a,floor),new(b,floor));
            Require(result.Status=="ok" && result.Path.Length>1,"Path missing");
            Cell prev=a;
            int level=floor;
            foreach(var q in result.Path)
            {
                var current=new Cell((int)q[0],(int)q[1]);
                if(prev!=current)
                {
                    int step=Array.FindIndex(Cell.Steps,d=>prev+d==current);
                    Require(step>=0,"Skipped cell");
                    level=grid.At(prev)[level].Target(step);
                    Require(level>=0,"Missing edge");
                }
                var l=grid.At(current)[level];
                Require(q[2]==l.Height && q[2]>=lo && q[2]<=hi && l.Kind>=3,"Invalid path height");
                Require(!m.Objects.Blocked(current,(float)q[2]),"Trunk");
                prev=current;
            }
            Require(prev==b && level==floor,"Wrong endpoint");
            Console.WriteLine($"Path {a} -> {b}, floor {floor}: {result.Length} m, {result.Visited} expanded");
        }
        Path(new(-320,98),new(-311,116),0,160,171);
        Path(new(-320,98),new(-311,116),1,190,204);
        Path(cell,new(-283,103),0,165,166);
        Require(m.Objects.Cut(new(-340,108),new(-280,108)).Count>0,"Missing model cross-section");
        Require(f.State(new(241,812))==3,"Felis city");
        if(f.Grid is {} felis)
        {
            Require(f.State(new(431,1221))==1 && felis.At(new(431,1221)) is [{Kind:1,Links:0}],
                "Felis northern lake must be represented as water");
            foreach(var tp in f.Teleports)
            {
                var c=new Cell((int)Math.Round(tp.X),(int)Math.Round(tp.Z));
                Require(f.Mesh.TryGroundHeight(f.Atlas,f.World(tp.X,tp.Z),out _) &&
                    felis.At(c).Any(l=>l.Kind>=3 && l.Links!=0 && Math.Abs(l.Height-tp.Height)<.6),
                    $"Missing Felis TP floor {tp.Label}");
                if(f.Mesh.Layers is {} installedFelis)
                    Require(installedFelis.At(c).SequenceEqual(felis.At(c)),"Felis installed layers");
            }
            Require(f.Mesh.TryGroundHeight(f.Atlas,f.World(677,1097),out var altar) && Math.Abs(altar-289)<1,
                "Northern heights clamped to the old raster edge");
            var planner=new GroundPlanner(f.Atlas,new Route("lab","lab",f.Id,f.Atlas.Version,1,[],Purpose:RoutePurpose.Mixed),f.Mesh);
            Require(!f.Mesh.InvalidLayers && (f.Mesh.Layers==null||planner.Layers!=null),"Felis pack mismatch");
            void Cross(Cell a,Cell b)
            {
                var plan=felis.Find(new(a,0),new(b,0));
                Require(plan.Status=="ok",$"Felis {a} -> {b}");
                if(planner.Layers is {} live)
                    Require(live.Find(f.World(a.X,a.Z),f.World(b.X,b.Z),2,null,default,false).Length>=2,
                        "Felis farm ground crossing");
                Console.WriteLine($"Felis {a} -> {b}: {plan.Length} m");
            }
            Cross(new(223,826),new(259,826));
            Cross(new(409,1202),new(445,1202));
            Cross(new(663,1080),new(663,1116));
            Cross(new(1080,1021),new(1116,1021));
            Cross(new(1237,1559),new(1273,1559));
            Cross(new(499,1220),new(499,1256));
        }
        Require(m.Landing(cell)==null,"Stacked landing");
        var candidates=m.Candidates(cell.X,cell.Z);
        Require(candidates.Count>0 && candidates.All(c=>cell.Distance(new(c.X,c.Z))<=35 && c.Spread<=.6),"Flat candidate");
        Require(Altitude.Estimate(165,30,50,1,true) is {Height:205,Low:<205,High:>205},"Above pin");
        Require(Altitude.Estimate(165,30,50,1,false) is {Height:125,Low:<125,High:>125},"Below pin");
        Require(Altitude.Estimate(165,31,30,1,true).Status=="invalid","Impossible range");
        Require(Altitude.Estimate(165,30,31,1,true).Status=="unstable","Poor angle");
        var (launch,hover)=LaunchTiming.Timings(900,2);
        Require(launch==2 && Math.Abs(hover-launch-.7)<.001,"Hover correction");
        Compare(m,grid);
        foreach(var tp in m.Teleports)
        {
            var p=m.World(tp.X,tp.Z);
            var layers=m.Source!.At(tp.X,tp.Z);
            Console.WriteLine($"{tp.Label} landing {tp.Height:F1}, relief {m.Relief(p):F1}, surfaces {string.Join('/',layers.Select(l=>l.Height.ToString("F1")))}");
        }
        Console.WriteLine("NavLab checks passed.");
    }

    public static void CheckRoute(LabMap map,Route route)
    {
        route=TeleportNode.Resolve(route.Checked(map.Atlas),map.Nodes);
        var planner=new GroundPlanner(map.Atlas,route,map.Mesh);
        var live=planner.Layers??throw new InvalidDataException("No matching layered ground pack");
        var plan=planner.Plan(route);
        Console.WriteLine($"Legs {plan.Legs.Length}, gaps {plan.Legs.Count(l=>l.Gap)}, length {plan.Distance:F2}");
        int count=0;
        WorldPoint? previous=null;
        void Leg(WorldPoint point,double radius,double? height)
        {
            if(previous is {} from)
            {
                live.Target(false,null);
                var path=live.Find(from,point,radius,null,default,true,goalHeight:height);
                Console.WriteLine($"Leg {++count}  {live.CurrentHeight:F1} -> {live.EndHeight:F1}  points {path.Length}, length {Geometry.Length(path):F2}");
                if(path.Length<2)throw new InvalidDataException("Gap");
                foreach(var p in path.Skip(1))
                {
                    if(!planner.Clear(previous.Value,p) || !live.CanAim(previous.Value,p))throw new InvalidDataException("Shortcut");
                    live.Observe(p);
                    previous=p;
                }
            }
            else
            {
                live.Target(true,height);
                live.Observe(point);
            }
            previous=point;
        }
        foreach(var p in route.Points)
        {
            Leg(p.Position,p.Radius,p.Height);
            if(p.Station is {Laps:>0,Sweep.Length:>0} site)
                foreach(var target in (site with {Laps=1}).Circuit(p.Position))
                    Leg(target,target==p.Position?p.Radius:3,target==p.Position?p.Height:null);
        }
        if(route.Loop)Leg(route.Points[0].Position,route.Points[0].Radius,route.Points[0].Height);
        if(plan.Legs.Any(l=>l.Gap)||plan.Legs.Length!=count)throw new InvalidDataException("Preview mismatch");
    }

    private static void Compare(LabMap m,LayerGrid grid)
    {
        // Compare the same single-surface points, off the integer sampling lattice.
        List<double> legacy=[],nearest=[],interpolated=[];
        int single=0,multi=0;
        for(int i=-960;i<960;i+=17)
        for(int j=-960;j<960;j+=17)
        {
            double x=i+.37,z=j-.29;
            var src=m.Source!.At(x,z);
            if(src.Count>1)multi++;
            if(src is not [{Tag:0 or 4} surface])continue;
            single++;
            if(grid.At(new(i,j)) is not [var only] || grid.Interpolate(x,z,0) is not {} fine ||
               m.Relief(m.World(x,z)) is not {} coarse)continue;
            legacy.Add(Math.Abs(coarse-surface.Height));
            nearest.Add(Math.Abs(only.Height-surface.Height));
            interpolated.Add(Math.Abs(fine-surface.Height));
        }
        if(interpolated.Count<100)throw new InvalidDataException("Too few samples");
        Console.WriteLine($"Single walkable {single}, multi {multi}, paired {interpolated.Count}");
        void Report(string label,List<double> list)
        {
            list.Sort();
            Console.WriteLine($"{label}: median {list[list.Count/2]:F3}, p90 {list[list.Count*9/10]:F3}, max {list[^1]:F3} m");
        }
        Report("Relief",legacy);Report("Nearest",nearest);Report("Connected",interpolated);
    }
}
