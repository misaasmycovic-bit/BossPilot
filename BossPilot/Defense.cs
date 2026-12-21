using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

// World coordinates in pixels. The direction locks before the damaging
// phase, but the line origin remains attached to a moving NPC.
internal readonly record struct FireRay(Vector2 Origin,Vector2 Direction,Vector2 Drift,
    int ArmedAt,int LastTick,int Tracking=0,float Radius=13,float Length=2320,
    float Spin=0,float Growth=0,float Limit=10000,int SpinStart=0,int SpinEnd=int.MaxValue,
    float Muzzle=0,Vector2? EndSpeed=null,Harm Hit=default) {
    public static FireRay Crystal(Vector2 origin,float orbit,float aim,int time) {
        Vector2 Unit(float angle)=>new(MathF.Cos(angle),MathF.Sin(angle));
        float finish=orbit;
        for (int i=time;i<54;i++) {
            float decay=1-i/54f;
            finish+=.09f*decay*decay;
        }
        Vector2 start=origin+(Unit(finish)-Unit(orbit))*300;
        int delay=Math.Max(0,64-time);
        return new(start,Unit(aim),default,delay+1,delay+21,Math.Max(0,40-time),10,2600);
    }
    public static FireRay FromEye(Vector2 eye,Vector2 velocity,Vector2 heading,
        int remaining,bool warning,int age,float width) {
        heading.Normalize();
        int start=warning ? remaining+7 : Math.Max(0,8-age);
        return new(eye+heading*30,heading,velocity,start,warning ? remaining+120 : remaining,
            warning ? Math.Max(0,remaining-32) : 0,Math.Max(13,width*.4f+1));
    }

    // Snapshot localAI[0] points at the next projectile AI step. The sweep
    // does not start until expansion finishes and stops on collapse.
    public static FireRay Sweep(Vector2 host,Vector2 drift,float angle,float spin,int age,
            int expand,int sustain,int collapse,int firstDamage,float muzzle,float length,float radius) {
        int phase=age-1-expand;
        float theta=angle+spin*Math.Clamp(phase,0,sustain);
        return new(host,new(MathF.Cos(theta),MathF.Sin(theta)),drift,Math.Max(1,firstDamage+1-age),
            expand+sustain+collapse-age-1,Radius:radius,Length:length,Spin:spin,
            SpinStart:Math.Max(0,-phase),SpinEnd:Math.Max(0,sustain-phase),Muzzle:muzzle);
    }

    public static FireRay Link(Vector2 a,Vector2 va,Vector2 b,Vector2 vb,int age,int duration) {
        var span=b-a;
        return new(a,span.LengthSquared()>.01f?Vector2.Normalize(span):Vector2.UnitX,va,
            Math.Max(1,33-age),duration-5-age,Radius:24,Length:span.Length(),EndSpeed:vb);
    }

    (Vector2 start,Vector2 dir,float length) At(int t) {
        Vector2 anchor=Origin+Drift*t,dir=Direction;
        if (EndSpeed.HasValue) {
            Vector2 link=Direction*Length+(EndSpeed.Value-Drift)*t;
            float len=link.Length();
            return (anchor,len>.01f?link/len:dir,len);
        }
        if (Spin!=0) {
            var (sin,cos)=MathF.SinCos(Spin*Math.Max(0,Math.Min(SpinEnd,t)-SpinStart));
            dir=new(dir.X*cos-dir.Y*sin,dir.Y*cos+dir.X*sin);
        }
        return (anchor+dir*Muzzle,dir,Math.Min(Limit,Length+Growth*t));
    }

    public RayFrame Frame(int t) {
        var now=At(t);
        var prev=At(t-1);
        return new(now.start,now.dir,now.length,prev.start,prev.dir,prev.length,Radius,ArmedAt-t,Tracking,Hit);
    }
    public float Clearance(Vector2 player,Vector2 step,Vector2 half,int t) =>
        Frame(t).Clearance(player,step,half);
}

// Prepared once per tick for all possible movement inputs. Compare the
// player's signed distance to the line in both coordinate frames.
internal readonly record struct RayFrame(Vector2 Origin,Vector2 Dir,float Length,
    Vector2 Old,Vector2 Before,float OldLength,float Radius,int Until,int Tracking,Harm Hit=default) {
    public float Clearance(Vector2 player,Vector2 step,Vector2 half) {
        Vector2 r=player-Origin,prev=player-step-Old;
        float a=Vector2.Dot(r,Dir),b=Vector2.Dot(prev,Before);
        float endGap=Math.Max(-Math.Max(a,b),Math.Min(a-Length,b-OldLength))
            -Radius-Math.Abs(Dir.X)*half.X-Math.Abs(Dir.Y)*half.Y;
        float u=Dir.X*r.Y-Dir.Y*r.X,v=Before.X*prev.Y-Before.Y*prev.X;
        float cross=u*v<=0 ? 0 : Math.Min(Math.Abs(u),Math.Abs(v));
        return Math.Max(endGap,cross-Radius-Math.Abs(Dir.Y)*half.X-Math.Abs(Dir.X)*half.Y);
    }
}

internal readonly record struct WallRun(float X,int Sign,float Speed,float Preferred,float Minimum) {
    public bool Active=>Sign!=0;
    public float Lead(float x,int t)=>(x-X)*Sign-Speed*t;
    public float Cost(float x,float vx,int t) {
        float lead=Lead(x,t);
        float cost=.17f*Math.Abs(lead-Preferred);
        cost+=1.6f*Math.Max(0,Math.Min(Preferred,Minimum+75)-lead);
        cost+=.42f*Math.Max(0,lead-1080);
        if (lead<Preferred) cost+=4*Math.Max(0,Speed-Sign*vx);
        if (lead<Minimum+140) cost+=18*Math.Max(0,-Sign*vx);
        return cost;
    }
}

internal readonly record struct Arena(float Top,float Base,bool Active=true) {
    public static Arena Start(float y,float space,float hell,bool wall) {
        float top=Math.Max(space+112,y-(wall ? 384 : 608));
        if (wall) top=Math.Max(top,hell+176);
        return new(top,y);
    }
    public float Pressure(float y,float vy) {
        if (!Active) return 0;
        float high=Top-y;
        float brake=Math.Max(0,high+80+Math.Max(0,-vy)*9);
        return .48f*brake + 2.8f*Math.Max(0,high) + .055f*Math.Max(0,Base-y-272);
    }
}

internal enum Rescue { None,Slime,Hook }
internal readonly record struct Maneuver(Rescue Kind,Vector2 Anchor=default,int Arrival=0,int Duration=0,bool ResetFlight=false);

internal struct BeamTrace {
    Vector2 previous,heading;
    ulong last;
    int key;
    bool valid;
    public (Vector2 Drift,float Turn) Read(ulong tick,int id,Vector2 origin,Vector2 dir) {
        bool fresh=valid && key==id && last+1==tick;
        Vector2 delta=origin-previous;
        float spin=MathF.Atan2(heading.X*dir.Y-heading.Y*dir.X,Vector2.Dot(heading,dir));
        last=tick; previous=origin; heading=dir; key=id; valid=true;
        if (!fresh || delta.LengthSquared()>48*48) return default;
        return (delta,Math.Abs(spin)<.16f ? spin : 0);
    }
}

internal interface IShape {
    bool Hits(Rectangle rect);
}

// Cache player-sized collision probes on a fine grid for this tick only.
// Query both the real footprint (with rounding allowance) and a safety margin.
internal sealed class ShapeMap {
    readonly record struct Zone(IShape Shape,Vector2 Velocity,int Last,Harm Hit);
    readonly System.Collections.Generic.List<Zone> shapes=new();
    readonly System.Collections.Generic.Dictionary<(int,int,int,bool),int> cells=new();
    internal readonly record struct Area(Vector2 Speed,int Last,Harm Hit=default);
    internal readonly record struct Cell(int Index,int X,int Y,bool Mounted,int Risk);
    internal void Snapshot(ReplayFrame f) {
        foreach(var z in shapes) f.Areas.Add(new(z.Velocity,z.Last,z.Hit));
        foreach(var (k,r) in cells)
            if(r!=0) f.Cells.Add(new(k.Item1,k.Item2,k.Item3,k.Item4,r));
    }
    internal void Restore(ReplayFrame f) {
        foreach(var a in f.Areas) Add(null,a.Speed,a.Last,a.Hit);
        foreach(var c in f.Cells) cells[(c.Index,c.X,c.Y,c.Mounted)]=c.Risk;
    }
    public bool Any=>shapes.Count>0;
    public void Reset() { shapes.Clear(); cells.Clear(); }
    public void Add(IShape shape,Vector2 motion,int last,Harm hit=default)=>shapes.Add(new(shape,motion,last,hit));
    public int Check(Vector2 pos,Vector2 step,Vector2 half,int t,bool mounted=false,Immunity timers=default) {
        Injury unused=default;
        return Check(pos,step,half,t,mounted,new Vitals{Timers=timers},ref unused,out _);
    }
    // Charge each intersecting source once per tick, even if several sweep
    // samples hit it. A covered source cannot mask an overlapping hit.
    public int Check(Vector2 pos,Vector2 step,Vector2 half,int t,bool mounted,in Vitals health,
                     ref Injury injury,out float penalty) {
        penalty=0;
        int worst=0;
        bool covered=false;
        for (int i=0;i<shapes.Count;i++) {
            var z=shapes[i];
            if (t>z.Last) continue;
            Vector2 relative=step-z.Velocity;
            int samples=Math.Clamp((int)Math.Ceiling(relative.Length()/14),1,8);
            for(int k=0;k<samples;k++) {
                Vector2 p=pos-z.Velocity*t-relative*(k/(float)samples);
                int x=(int)MathF.Round(p.X/8)*8,y=(int)MathF.Round(p.Y/8)*8;
                var key=(i,x,y,mounted);
                if (!cells.TryGetValue(key,out int risk)) {
                    if(z.Shape==null) continue;
                    int w=(int)MathF.Ceiling(half.X)+4,h=(int)MathF.Ceiling(half.Y)+4;
                    Rectangle area=new(x-w,y-h,2*w,2*h);
                    if (z.Shape.Hits(area)) risk=2;
                    else {
                        area.Inflate(22,22);
                        risk=z.Shape.Hits(area)?1:0;
                    }
                    cells[key]=risk;
                }
                if (risk==2) {
                    if(health.Timers.Covers(z.Hit.Group,t)) covered=true;
                    else {
                        if(health.Life<=0 || t>Navigation.Horizon) return 2;
                        penalty+=injury.Add(health,z.Hit,t);
                        worst=2;
                    }
                    break;
                }
                worst=Math.Max(worst,risk);
            }
        }
        return covered && worst<2 ? -1 : worst;
    }
}
