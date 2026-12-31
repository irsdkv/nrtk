using Godot;

namespace Nrtk;

internal sealed class DeploymentGlyphLayout
{
    private static Vector2 MapPixel(Terrain terrain,Vector2 size,Point p) =>
        new((float)(p.X*size.X/terrain.Width),(float)(p.Y*size.Y/terrain.Height));

    private Scenario? glyphPlan;
    private Vector2 glyphMapSize;
    private readonly Dictionary<string,Vector2> glyphHomes = [];
    private static readonly Vector2[] GlyphShifts =
    [
        Vector2.Zero, new(26,0),new(-26,0),new(0,26),new(0,-26),
        new(26,26),new(-26,26),new(26,-26),new(-26,-26),
        new(36,0),new(-36,0),new(0,36),new(0,-36)
    ];

    public Dictionary<string,Vector2> Positions(Scenario plan,Terrain terrain,Vector2 size,
        Placement[] vehicles,string? selection)
    {
        static Rect2 Box(Vector2 center) => new(center-Vector2.One*12.5f,Vector2.One*25);
        var bounds=new Rect2(Vector2.Zero,size);
        Vector2 Place(Placement vehicle,Vector2 preferred,List<Rect2> occupied)
        {
            Vector2 anchor=MapPixel(terrain,size,vehicle.Start.Position);
            bool dry=terrain.SurfaceAt(vehicle.Start.Position) is not (SurfaceKind.Water or SurfaceKind.Gap);
            var candidates=GlyphShifts.Select(shift=>anchor+shift).Where(center=>
            {
                if(!bounds.Encloses(Box(center)))return false;
                var point=new Point(center.X*terrain.Width/size.X,center.Y*terrain.Height/size.Y);
                return !dry || terrain.SurfaceAt(point) is not (SurfaceKind.Water or SurfaceKind.Gap);
            }).ToArray();
            if(candidates.Length==0)return anchor;
            // Prefer the established home, then the least overlap. There is no
            // random motion or displacement of the model's actual coordinates.
            return candidates.OrderBy(center=>occupied.Sum(rect=>
                { var overlap=rect.Intersection(Box(center)).Size;return overlap.X*overlap.Y; }))
                .ThenBy(center=>center.DistanceSquaredTo(preferred)).First();
        }

        var ordered=vehicles.OrderBy(v=>v.Vehicle,StringComparer.Ordinal).ToArray();
        if(!ReferenceEquals(glyphPlan,plan)||glyphMapSize!=size)
        {
            glyphPlan=plan;glyphMapSize=size;glyphHomes.Clear();
            List<Rect2> occupied=[];
            foreach(var vehicle in ordered)
            {
                var at=Place(vehicle,MapPixel(terrain,size,vehicle.Start.Position),occupied);
                glyphHomes[vehicle.Vehicle]=at;occupied.Add(Box(at));
            }
        }
        var result=new Dictionary<string,Vector2>(glyphHomes);
        var selectedVehicle=vehicles.FirstOrDefault(v=>v.Vehicle==selection);
        if(selectedVehicle==null)return result;
        Vector2 selectedAt=MapPixel(terrain,size,selectedVehicle.Start.Position);
        result[selectedVehicle.Vehicle]=selectedAt;
        var selectedBox=Box(selectedAt);
        List<Rect2> reserved=[selectedBox];
        List<Placement> displaced=[];
        foreach(var vehicle in ordered.Where(v=>v!=selectedVehicle))
        {
            if(Box(result[vehicle.Vehicle]).Intersects(selectedBox))displaced.Add(vehicle);
            else reserved.Add(Box(result[vehicle.Vehicle]));
        }
        foreach(var vehicle in displaced)
        {
            var at=Place(vehicle,glyphHomes[vehicle.Vehicle],reserved);
            result[vehicle.Vehicle]=at;reserved.Add(Box(at));
        }
        return result;
    }
}

public partial class Workshop
{
    private readonly DeploymentGlyphLayout deploymentGlyphLayout = new();

    private Dictionary<string,Vector2> DeploymentGlyphPositions(Terrain terrain,Vector2 size,
        Placement[] vehicles,string? selection) =>
        deploymentGlyphLayout.Positions(scenario,terrain,size,vehicles,selection);
}
