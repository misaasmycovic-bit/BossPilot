using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

internal enum Style { None, Blade, Thrust, Swing, Whip, Yoyo, Flail, Throw, Shot, Magic, Minion, Sentry }

// The item hitbox varies throughout an animation. Keep the rectangles separate:
// combining their bounds would turn the empty corners of a swing into valid hits.
internal sealed class BladeArc {
    readonly Rectangle[] boxes = new Rectangle[48];
    readonly ulong[] phases = new ulong[48];
    int count, next;
    internal readonly record struct Sample(int X,int Y,int W,int H,ulong Mask);
    internal Sample[] Snapshot() {
        var data=new Sample[count];
        for(int i=0;i<count;i++) {
            var r=boxes[i];
            data[i]=new(r.X,r.Y,r.Width,r.Height,phases[i]);
        }
        return data;
    }
    internal static BladeArc Restore(Sample[] data) {
        var arc=new BladeArc();
        foreach(var s in data) {
            int i=arc.count++;
            arc.boxes[i]=new(s.X,s.Y,s.W,s.H);
            arc.phases[i]=s.Mask;
            arc.Reach=Math.Max(arc.Reach,s.X+s.W);
        }
        return arc;
    }
    static ulong Phase(int frame,int duration) {
        if (duration<=0) return ulong.MaxValue;
        // Store the full interval, since two attack speeds need not share frame boundaries.
        int start=Math.Clamp(48*frame/duration,0,47);
        int end=Math.Clamp((48*(frame+1)+duration-1)/duration,start+1,48);
        return (1UL<<end)-(1UL<<start);
    }
    public int Reach { get; private set; }
    public void Record(Rectangle rect, Vector2 player, int direction, int frame=0, int duration=0) {
        if (rect.Width < 1 || rect.Height < 1) return;
        rect.Offset(-(int)player.X,-(int)player.Y);
        if (direction < 0) rect.X = -rect.Right;
        if (rect.Right < 12 || rect.Right > 640) return;
        ulong phase=Phase(frame,duration);
        for (int i=0;i<count;i++) if (boxes[i]==rect) {
            phases[i]|=phase;
            return;
        }
        phases[next]=phase;
        boxes[next]=rect;
        next=(next+1)%boxes.Length;
        count=Math.Min(count+1,boxes.Length);
        Reach=Math.Max(Reach,rect.Right);
    }

    public bool Covers(Vector2 target, Vector2 half,int frame=0,int duration=0) {
        ulong mask=Phase(frame,duration);
        float x=Math.Abs(target.X);
        for (int i=0;i<count;i++) {
            if ((phases[i]&mask)==0) continue;
            var r=boxes[i];
            if (x+half.X>r.Left && x-half.X<r.Right &&
                target.Y+half.Y>r.Top && target.Y-half.Y<r.Bottom) return true;
        }
        return false;
    }
}

internal readonly record struct Weapon(Style Kind, float Reach, float Preferred, int Windup,
        float Speed=0, bool Sight=true, [property: System.Text.Json.Serialization.JsonIgnore] BladeArc Arc=null, int Duration=0) {
    public bool Close => Kind is Style.Blade or Style.Thrust or Style.Swing;
    public bool Summons => Kind is Style.Minion or Style.Sentry;
    public bool Limited => Close || (Kind is Style.Magic or Style.Shot && Reach<660) || Kind is Style.Yoyo or Style.Whip or Style.Flail or Style.Throw;

    public static Weapon Sword(float width,float height,float scale,int animation,BladeArc arc=null) {
        float estimate=12+MathF.Sqrt(width*width+height*height)*scale;
        float reach=arc?.Reach >= 22 ? arc.Reach : Math.Clamp(estimate,30,360);
        return new(Style.Blade,reach,Math.Max(21,reach*.82f),
            Math.Clamp(animation/2,3,20),Arc:arc?.Reach>=22 ? arc : null,Duration:animation);
    }

    public static Weapon LimitedRange(Style kind,float reach,int animation,bool sight=true) {
        reach=Math.Clamp(reach,28,1600);
        return new(kind,reach,Math.Max(21,reach*(kind==Style.Whip ? .72f : .8f)),
            Math.Clamp(kind==Style.Whip ? animation*2/3 : animation/2,3,22),Sight:sight);
    }

    public static Weapon Projectile(Style kind,float speed,int lifetime,int updates,bool sight) {
        // Terraria decrements timeLeft on each extra update.
        float range=speed>0 && lifetime>0 ? Math.Clamp(speed*lifetime,44,3000) : 1600;
        float perTick=speed*Math.Max(1,updates);
        float preferred=Math.Clamp(300+perTick*12,320,680);
        return new(kind,range,Math.Min(range*.72f,preferred),3,perTick,sight);
    }
}

internal readonly record struct Attack(Weapon Tool, Vector2 Center, Vector2 Velocity, Vector2 Half,
    int Npc, bool Visible=true, int Family=-1) {
    public bool Active => Tool.Kind!=Style.None;
    public Vector2 At(int t) => Center+Velocity*Math.Min(24,t);
    public static float Edge(Vector2 relative,Vector2 half) {
        float dx=Math.Max(0,Math.Abs(relative.X)-half.X);
        float dy=Math.Max(0,Math.Abs(relative.Y)-half.Y);
        return MathF.Sqrt(dx*dx+dy*dy);
    }
    public bool Reaches(Vector2 offset) {
        if (Tool.Kind==Style.Blade && Tool.Arc!=null) return Tool.Arc.Covers(offset,Half);
        return Edge(offset,Half)<=Tool.Reach;
    }

    // t=1 is the first ItemCheck of a newly started swing.
    public bool StrikeAt(Vector2 offset,int t) {
        if (Tool.Kind==Style.Blade && Tool.Arc!=null)
            return t<=Tool.Duration && Tool.Arc.Covers(offset,Half,t-1,Tool.Duration);
        if (t>Tool.Windup || Tool.Close && t<Math.Max(1,Tool.Windup/2)) return false;
        return Reaches(offset);
    }

    // Aim inside the visible face, compensating for both target and player motion.
    public Vector2 AimOffset(Vector2 offset) {
        Vector2 inset=Half*.65f;
        Vector2 aim=Vector2.Clamp(Vector2.Zero,offset-inset,offset+inset);
        return aim.LengthSquared()>1 ? aim : offset;
    }

    public float PositionCost(Vector2 offset) {
        float gap=Edge(offset,Half);
        float miss=Math.Abs(gap-Tool.Preferred);
        float cost=miss*(Tool.Close ? .16f : Tool.Limited ? .085f : .036f);
        if (Tool.Kind==Style.Blade) {
            // Side-on swings can reach the edge without standing in the boss's lane.
            cost+=.1f*Math.Max(0,Math.Abs(offset.Y)-Half.Y-8);
            cost+=.2f*Math.Max(0,Half.X+Tool.Preferred*.65f-Math.Abs(offset.X));
            if (Tool.Arc!=null && gap<Tool.Reach+30 && !Reaches(offset)) cost+=10;
        }
        if (Tool.Limited && gap>Tool.Reach)
            cost+=Math.Min(12,(gap-Tool.Reach)*.22f);
        if (!Tool.Limited && Math.Abs(offset.Y)<420)
            cost+=.12f*Math.Max(0,Math.Min(250,Tool.Preferred*.6f)-Math.Abs(offset.X));
        return cost;
    }
}

// Follower NPCs can be repositioned directly by their AI while reporting zero velocity.
internal struct BodyMotion {
    int type;
    Vector2 center;
    ulong tick;
    bool valid;
    public Vector2 Read(ulong now,int kind,Vector2 position,Vector2 reported,bool follower) {
        Vector2 delta=position-center;
        bool use=follower && valid && kind==type && tick+1==now &&
            delta.LengthSquared()<=96*96 && Vector2.DistanceSquared(reported,delta)>.25f;
        valid=true;
        type=kind;
        center=position;
        tick=now;
        return use ? delta : reported;
    }
}
