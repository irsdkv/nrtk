using Godot;

namespace Nrtk;

// A readable map sign, not a miniature of the physical footprint or a status meter.
internal readonly partial record struct MapGlyph(FrameKind? Frame, MapGlyph.Domain Medium,
    MapGlyph.Tool Equipment, bool Suppression = false)
{
    internal enum Domain { Unknown, Ground, Air, Device }
    internal enum Tool { None, Camera, Point, Area, Cargo, Tow, Engineer, Carrier, Drop, Light, Screen, Sensor, Radio, Jammer, Unknown }

    public string Caption => Equipment switch
    {
        Tool.Camera => "Наблюдение", Tool.Point => "Точечное орудие", Tool.Area => "Орудие по площади",
        Tool.Cargo => "Грузовая платформа", Tool.Tow => "Буксир", Tool.Engineer => "Инженерный инструмент",
        Tool.Carrier => "Носитель аппарата", Tool.Drop => "Устройство сброса", Tool.Light => "Осветительное устройство",
        Tool.Screen => "Постановка завесы", Tool.Sensor => Suppression ? "Датчик и подавитель" : "Датчик",
        Tool.Radio => "Узел связи", Tool.Jammer => "Подавитель", Tool.Unknown => "Сборка не определена",
        _ => Medium == Domain.Air ? "Воздушная платформа" : Medium == Domain.Device ? "Устройство" : "Наземная платформа"
    };

    // All glyphs stay north-up. A heading or a weapon bearing belongs to its own
    // measured drawing; the symbolic tool here never claims a firing direction.
    public Rect2 Draw(Control canvas, Vector2 at, float size, Color tint, TeamMarker? side)
    {
        float scale = size / 24;
        canvas.DrawSetTransform(at, 0, Vector2.One * scale);
        void Line(params Vector2[] points)
        {
            canvas.DrawPolyline(points, AtlasUi.White, 3.2f, true);
            canvas.DrawPolyline(points, tint, 2, true);
        }
        void Body(params Vector2[] points)
        {
            var rim = points.Append(points[0]).ToArray();
            canvas.DrawPolyline(rim, AtlasUi.White, 2.8f, true);
            canvas.DrawColoredPolygon(points, tint);
            canvas.DrawPolyline(rim, AtlasUi.Ink, .8f, true);
        }
        void Box(float x, float y, float w, float h) => Body(new(x,y), new(x+w,y), new(x+w,y+h), new(x,y+h));
        void Dot(Vector2 p, float radius)
        {
            canvas.DrawCircle(p, radius + 1.4f, AtlasUi.White, true, -1, true);
            canvas.DrawCircle(p, radius, tint, true, -1, true);
        }

        var frame = Frame;
        if (Medium == Domain.Unknown) Body(new(0,-10),new(10,0),new(0,10),new(-10,0));
        else switch (frame)
        {
            case FrameKind.Copter:
                foreach (var rotor in new Vector2[] { new(-7,-7),new(7,-7),new(7,7),new(-7,7) })
                {
                    Line(Vector2.Zero, rotor);
                    canvas.DrawCircle(rotor, 3.8f, AtlasUi.White, true, -1, true);
                    canvas.DrawCircle(rotor, 2.5f, tint, true, -1, true);
                }
                Box(-3,-4,6,8);
                break;
            case FrameKind.Helicopter:
                Line(new(-10,0),new(7,0));
                Line(new(-8,-3),new(-8,3));
                Body(new(-4,-3),new(4,-4),new(8,0),new(4,4),new(-4,3));
                Line(new(0,-10),new(0,10));
                break;
            case FrameKind.Wing:
            case FrameKind.Vtol:
                Body(new(-8,-2),new(-9,-7),new(-5,-6),new(-2,-2),new(1,-2),new(-3,-11),
                    new(1,-10),new(7,-2),new(11,0),new(7,2),new(1,10),new(-3,11),new(1,2),new(-2,2),
                    new(-5,6),new(-9,7),new(-8,2));
                if (frame == FrameKind.Vtol) { Dot(new(0,-7),2); Dot(new(0,7),2); }
                break;
            case FrameKind.Tripod:
            case FrameKind.Mast:
            case FrameKind.Array:
                Line(new(-8,8),new(-4,5),new(4,5),new(8,8));
                if (frame == FrameKind.Array) Box(-7,-6,14,12);
                else Box(-5,-6,10,12);
                if (frame == FrameKind.Mast) Line(new(-6,-9),new(0,-7),new(6,-9));
                else if (frame == FrameKind.Tripod) Line(new(0,-6),new(0,-10));
                break;
            case FrameKind.Handheld:
                Line(new(-4,-7),new(-4,-10),new(4,-10),new(4,-7));
                Box(-7,-7,14,16);
                break;
            case FrameKind.Trailer:
                Line(new(6,0),new(11,0));
                Dot(new(-3,-7),2); Dot(new(-3,7),2);
                Box(-8,-5,15,10);
                break;
            default:
                if (Medium == Domain.Device)
                {
                    Box(-7,-7,14,14);
                    break;
                }
                if (Medium == Domain.Air)
                {
                    Body(new(-9,0),new(0,-5),new(9,0),new(0,5));
                    Line(new(-7,-7),new(7,-7)); Line(new(-7,7),new(7,7));
                    break;
                }
                if (frame == FrameKind.Legs)
                {
                    Line(new(-9,-8),new(-4,-3),new(4,-3),new(9,-8));
                    Line(new(-9,8),new(-4,3),new(4,3),new(9,8));
                }
                else if (frame == FrameKind.Tracks)
                {
                    Box(-9,-9,18,4); Box(-9,5,18,4);
                    canvas.DrawLine(new(-6,-7),new(6,-7),AtlasUi.White,1,true);
                    canvas.DrawLine(new(-6,7),new(6,7),AtlasUi.White,1,true);
                }
                else if (frame == FrameKind.Wheels)
                {
                    foreach (int x in new[] { -6, 5 })
                    foreach (float y in new[] { -7.5f, 7.5f })
                    {
                        canvas.DrawCircle(new(x,y),3.3f,AtlasUi.White,true,-1,true);
                        canvas.DrawCircle(new(x,y),2.4f,AtlasUi.Ink,true,-1,true);
                        canvas.DrawCircle(new(x,y),1.2f,tint,true,-1,true);
                    }
                }
                Body(new(-8,-5),new(5,-5),new(9,-3),new(9,3),new(5,5),new(-8,5));
                break;
        }

        void Mark(params Vector2[] points) => canvas.DrawPolyline(points, AtlasUi.White, 1.8f, true);
        void Cargo(float x = -4, float y = -3)
        {
            canvas.DrawRect(new Rect2(x,y,8,6),AtlasUi.White,false,1.6f);
            canvas.DrawLine(new(x+4,y),new(x+4,y+6),AtlasUi.White,1.3f,true);
        }
        switch (Equipment)
        {
            case Tool.Camera:
                canvas.DrawRect(new Rect2(-5,-3,7,6),AtlasUi.White);
                canvas.DrawColoredPolygon([new(2,-2),new(6,-4),new(6,4),new(2,2)],AtlasUi.White);
                canvas.DrawCircle(new(-1,0),1.4f,tint,true,-1,true);
                break;
            case Tool.Point:
                canvas.DrawCircle(Vector2.Zero,3.5f,AtlasUi.White,false,1.6f,true);
                Mark(new(-6,0),new(-2,0)); Mark(new(2,0),new(6,0));
                Mark(new(0,-6),new(0,-2)); Mark(new(0,2),new(0,6));
                break;
            case Tool.Area:
                foreach (var p in new Vector2[] {new(-4,2),new(0,-3),new(4,2)}) canvas.DrawCircle(p,2,AtlasUi.White,true,-1,true);
                break;
            case Tool.Cargo: Cargo(); break;
            case Tool.Tow:
                Mark(new(-5,-4),new(0,-4),new(0,3),new(3,5),new(6,3),new(6,0));
                break;
            case Tool.Engineer:
                Mark(new(-5,5),new(3,-3),new(6,-3),new(6,-6));
                Mark(new(3,-3),new(3,-6));
                canvas.DrawCircle(new(-5,5),1.5f,AtlasUi.White,false,1.3f,true);
                break;
            case Tool.Carrier:
                Mark(new(-6,-4),new(-6,4),new(6,4),new(6,-4));
                Mark(new(-3,0),Vector2.Zero,new(3,0)); Mark(Vector2.Zero,new(0,-5));
                break;
            case Tool.Drop:
                Cargo(-4,-6); Mark(new(0,1),new(0,6)); Mark(new(-3,3),new(0,6),new(3,3));
                break;
            case Tool.Light:
                canvas.DrawCircle(Vector2.Zero,2.8f,AtlasUi.White,true,-1,true);
                foreach (var p in new Vector2[] {Vector2.Up,Vector2.Down,Vector2.Left,Vector2.Right})
                    Mark(p*4.5f,p*6.5f);
                break;
            case Tool.Screen:
                Mark(new(-6,3),new(-6,-1),new(-3,-4),new(0,-2),new(3,-4),new(6,-1),new(6,3),new(-6,3));
                break;
            case Tool.Sensor:
                canvas.DrawCircle(Vector2.Zero,2,AtlasUi.White,true,-1,true);
                canvas.DrawArc(Vector2.Zero,5,-Mathf.Pi*.8f,-Mathf.Pi*.2f,12,AtlasUi.White,1.8f,true);
                Mark(new(0,2),new(0,6));
                break;
            case Tool.Radio:
                Mark(new(0,6),new(0,-2));
                canvas.DrawCircle(new(0,-3),1.8f,AtlasUi.White,true,-1,true);
                canvas.DrawArc(new(0,-3),5,-Mathf.Pi*.9f,-Mathf.Pi*.1f,12,AtlasUi.White,1.5f,true);
                break;
            case Tool.Jammer:
                Mark(new(3,-6),new(-3,0),new(3,0),new(-3,6));
                break;
            case Tool.Unknown:
                canvas.DrawString(AtlasUi.Bold,new(-4,5),"?",fontSize:14,modulate:AtlasUi.White);
                break;
        }
        if (Suppression && Equipment != Tool.Jammer)
            Mark(new(7,-1),new(4,3),new(8,3),new(5,7));

        // A small, fixed sign carries the second side channel without turning
        // every equipment silhouette into the same filled circle or hexagon.
        if (side is { } marker)
        {
            TeamSymbols.Draw(canvas,new(-8,0),3.8f,marker,AtlasUi.White);
            TeamSymbols.Draw(canvas,new(-8,0),2.8f,marker,tint);
        }
        canvas.DrawSetTransform(Vector2.Zero);
        return new Rect2(at-Vector2.One*size*.56f,Vector2.One*size*1.12f);
    }

    public static void Selection(Control canvas, Vector2 at, float size, Color color)
    {
        float r=size/2+3, arm=5;
        foreach (int x in new[]{-1,1})
        foreach (int y in new[]{-1,1})
        {
            var corner=at+new Vector2(x*r,y*r);
            Vector2[] path=[corner-new Vector2(x*arm,0),corner,corner-new Vector2(0,y*arm)];
            canvas.DrawPolyline(path,AtlasUi.White,5,true);
            canvas.DrawPolyline(path,color,2.2f,true);
        }
    }
}
