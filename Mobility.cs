using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

internal enum LiftSource { None, Wings, Boots, FlyingMount, HoverMount }
internal readonly record struct Reserve(int Score,bool Support,bool BrakeRoom,bool Headroom,
    bool Dash,bool Hook,bool FastFall,int Jumps,float Flight,float StoppingDistance);

// A reserve describes the exits that remain at a point on a route. It never
// cancels a collision cost or makes a command available before its cooldown.
internal static class Mobility {
    public static float Hover(float vy,float acceleration,int direction) {
        float rate=Math.Max(.05f,acceleration);
        return vy+Math.Clamp(8*direction-vy,-rate,rate);
    }

    public static float Stop(float speed,float acceleration,float brake) {
        float rate=Math.Max(.04f,acceleration+brake);
        return Math.Min(640,speed*speed/(2*rate));
    }

    // Use a small downward sweep: a big TileCollision query can skip tiles.
    static bool Landing(ITerrain map,in Motion m,Vector2 p,float width,int depth) {
        float feet=p.Y+m.HalfHeight;
        if(!map.Support(p.X,feet,depth)) return false;
        for(int i=0;i<depth;i+=12) {
            var delta=map.Clip(p,new Vector2(0,12));
            p+=delta;
            if(map.Lava(p)) return false;
            if(delta.Y>=11.99f) continue;
            feet=p.Y+m.HalfHeight;
            return map.Clear(p.X,feet) && map.Support(p.X-width,feet,8) && map.Support(p.X+width,feet,8);
        }
        return false;
    }

    static bool Lane(ITerrain map,Vector2 p,int side,float distance) {
        for(int d=12;d<=distance;d+=12) {
            var offset=new Vector2(12*side,0);
            if(Math.Abs(map.Clip(p,offset).X)<11.9f) return false;
            p+=offset;
            if(map.Lava(p)) return false;
        }
        return true;
    }

    static bool CanLatch(ITerrain map,in Motion m,Vector2 pos) {
        if(m.HookSpeed<=0) return false;
        for(int i=-1;i<=1;i++) {
            var aim=i==0?-Vector2.UnitY:new Vector2(.5f*i,-.8660254f);
            if(!map.HookPoint(pos,aim,out var a)) continue;
            float dist=Vector2.Distance(a,pos);
            if(a.Y>pos.Y-40 || dist<64 || dist>m.HookReach || dist>15*m.HookSpeed) continue;
            if(map.Open(Vector2.Lerp(pos,a,.5f))) return true;
        }
        return false;
    }

    public static Reserve Inspect(ITerrain map,in Motion m,Vector2 p,Vector2 v,bool grounded,
            float flight,int jumps,int tick,bool spentDash,bool usedGear) {
        float width=m.HalfWidth>0?m.HalfWidth:10;
        float stop=Stop(v.X,m.TurnBrake,0);
        int side=Math.Sign(v.X);
        bool brake=stop<12 || stop<=120 && Lane(map,p,side,stop+11);
        bool head=map.Open(p-new Vector2(0,32)) && map.Clip(p,new Vector2(0,-16)).Y < -15;
        bool floor=grounded && !map.Lava(p) && map.Support(p.X,p.Y+m.HalfHeight,8);
        // Check the ground under the braking point instead of crediting a
        // platform we will overshoot before we can reverse.
        float drift=side*Math.Min(stop,Math.Abs(v.X)*16);
        bool support=floor;
        if(!floor)
            support=Landing(map,m,p+new Vector2(drift,0),width,144);
        if(floor && Math.Abs(drift)>width &&
            !map.Support(p.X+drift,p.Y+m.HalfHeight,20)) brake=false;
        bool dash=!spentDash && !m.Dashing && (m.DashSpeed>0 || m.DashAfterCooldown) && m.DashReadyIn<=tick &&
            (Lane(map,p,-1,48) || Lane(map,p,1,48));
        bool hook=!usedGear && !floor && CanLatch(map,m,p);
        bool fast=!usedGear && !floor && support && m.SlimeReady && v.Y>=0;
        float usable=head?Math.Max(0,flight/m.Burn):0;
        int available=head?jumps:0;
        float propulsion=Math.Min(48,usable*1.15f)+Math.Min(32,available*19);
        if(m.Lift==LiftSource.HoverMount && m.WingCapacity==0 && head && flight>0) propulsion=Math.Max(44,propulsion);
        float handling=Math.Clamp(24*m.Acceleration+15*m.Brake,0,9);
        float score=(floor?55:support?34:0)+propulsion+(dash?22:0)+(hook?16:0)+(fast?6:0)
            +(brake?handling:-12);
        if(!support && v.Y>4 && usable<10) score-=6;
        return new(Math.Clamp((int)MathF.Round(score),0,100),support,brake,head,dash,hook,fast,
            available,usable,stop);
    }

    public static float Cost(Reserve r,bool spentDash,bool spentJump,float consumed) {
        // Spending the final resource over a pit is expensive. Preserve choice
        // between a cheap sidestep and a dash even on a broad platform.
        float cost=0;
        if(!r.Support) {
            float shortfall=Math.Max(0,36-r.Score);
            cost+=shortfall*shortfall*.82f;
            if(spentDash && r.Score<25) cost+=410;
            if(spentJump && r.Jumps==0 && r.Flight<12) cost+=120;
        }
        if(!r.BrakeRoom) cost+=r.Support?65:190;
        if(consumed>0 && !r.Support) cost+=Math.Min(36,consumed)*(r.Flight<14?4:1);
        return cost;
    }
}
