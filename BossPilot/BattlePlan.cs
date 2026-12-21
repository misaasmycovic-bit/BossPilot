using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Unknown is deliberately the default for old BPRs and unclassified attacks.
internal enum Channel { Unknown, General, Tile, Boss, Ogre, Net, Lava }
internal readonly record struct Harm(int Damage,Channel Group=Channel.Unknown,int Debuff=0,int Source=0);
internal readonly record struct Immunity(int General,int Tile,int Boss,int Ogre,int Net,int Lava) {
    public int Remaining(Channel group)=>group switch {
        Channel.General=>General, Channel.Tile=>Tile, Channel.Boss=>Boss, Channel.Ogre=>Ogre,
        Channel.Net=>Net, Channel.Lava=>Lava, _=>0
    };
    // Reserve the boundary tick: player and projectile updates are staggered.
    public bool Covers(Channel group,int tick)=>tick>=1 && Remaining(group)>tick;
}

internal readonly record struct Vitals(int Life,float Armor,float Reduction,int Beetles,int Solar,
    float Drain,Immunity Timers) {
    public float Estimate(Harm hit,int spent) {
        // DamageVar, custom debuffs and mod-specific shield hooks are unknown.
        float raw=hit.Damage>0?hit.Damage:Math.Max(80,Life*.75f);
        float damage=Math.Max(1,raw-Armor)*(1-Math.Clamp(Reduction,0,.95f));
        if(Beetles>spent) damage*=1-.15f*Math.Min(3,Beetles-spent);
        if(Solar>spent) damage*=.8f;
        return Math.Max(1,damage)+hit.Debuff;
    }
}

// Score exposure only after a real intersection. Never create a future
// immunity window from a simulated hit. Continuous overlap costs less than
// being hit by a fresh source, but remaining inside it is never free.
internal struct Injury {
    public float Loss;
    public bool Lethal;
    public int Contacts;
    // The same two or three threats often overlap on consecutive ticks.
    (int source,int tick) latest,second,third;
    static bool Recent((int source,int tick) entry,int id,int now) =>
        entry.tick>0 && entry.source==id && now-entry.tick<10;
    public float Add(in Vitals state,Harm harm,int tick) {
        if(state.Life<=0) return 0;
        int id=harm.Source;
        bool repeated=id!=0 && (Recent(latest,id,tick) || Recent(second,id,tick) || Recent(third,id,tick));
        float hit=state.Estimate(harm,Contacts);
        if(!repeated) {
            third=second;
            second=latest;
            latest=(id,tick);
            Contacts++;
        } else hit*=.08f;
        Loss+=hit;
        float total=Loss+state.Drain*Navigation.Horizon;
        float penalty=3000000*Math.Min(hit/state.Life,3);
        if(!Lethal && total>=state.Life) {
            Lethal=true;
            penalty+=45000000;
        }
        return penalty;
    }
}

internal readonly record struct Spacing(float Preferred,float Reaction,float Incoming,float Room) {
    public static Spacing Measure(ITerrain terrain,in Motion m,List<Hazard> hazards) {
        var a=m.Attack;
        if(!a.Active) return default;
        float rate=Math.Min(50,a.Velocity.Length());
        foreach(var h in hazards) {
            if(h.LandingOnly || h.Last<=h.Wait) continue;
            Vector2 delta=h.Center-m.Center;
            float closing=-Vector2.Dot(delta,h.Speed)/Math.Max(1,delta.Length());
            if(closing<=0 || delta.Length()>1200+closing*30) continue;
            rate=Math.Max(rate,Math.Min(70,closing)*h.Reliability);
        }
        if(m.Rays!=null) foreach(var ray in m.Rays)
            if(ray.LastTick>0 && ray.ArmedAt<=30) rate=Math.Max(rate,Math.Min(60,
                ray.Drift.Length()+Math.Abs(ray.Spin)*Vector2.Distance(m.Center,ray.Origin)));
        float reverse=Math.Abs(m.Velocity.X)/Math.Max(.1f,m.TurnBrake);
        float reaction=5+Math.Min(10,reverse*.42f)+Math.Min(6,a.Tool.Windup*.4f);
        if(m.DashSpeed<=0 || m.DashReadyIn>0) reaction+=3;
        if(!m.Grounded && m.AirJumps==0 && m.WingTime<=0) reaction+=3;
        if(m.Arena.Active && m.Center.Y-m.Arena.Top<100) reaction+=2;
        // Probe back from the player rather than treating the screen as a wall.
        int side=a.Center.X>m.Center.X?-1:1;
        float room=0;
        for(int i=1;i<=16;i++) {
            if(!terrain.Open(m.Center+new Vector2(side*i*16,0))) break;
            room=i*16;
        }
        float edge=Attack.Edge(a.Center-m.Center,a.Half);
        float reach=a.Tool.Reach;
        if(reach<=0) return new(a.Tool.Preferred,reaction,rate,room);
        float limit=Math.Min(reach*.94f,Math.Max(24,edge+Math.Max(0,room-48)));
        if(m.ViewSize.X>0) limit=Math.Min(limit,Math.Max(60,m.ViewSize.X*.44f-a.Half.X));
        float target=a.Tool.Preferred;
        if(rate>0) {
            float needed=rate*reaction;
            target+=Math.Min(reach*.12f,needed*.28f);
            if(!a.Tool.Close) target=Math.Max(target,needed);
        }
        // Don't voluntarily retreat out of range with a short weapon.
        return new(Math.Max(0,Math.Min(target,limit)),reaction,rate,room);
    }
}

// Countersteer only until the measured reversal rate brings us near rest.
// The candidate still has to pass the full terrain and hazard forecast.
internal readonly record struct Recovery(int Side,int BrakeTicks,int LiftAfter,bool Obstacle) {
    public static Recovery Read(ITerrain terrain,in Motion m) {
        float speed=Math.Abs(m.Velocity.X);
        if(speed<1 || m.Dashing || m.TurnBrake<=0) return default;
        int side=Math.Sign(m.Velocity.X);
        int stop=Math.Clamp((int)MathF.Round(speed/m.TurnBrake),1,Navigation.Horizon-1);
        float distance=Mobility.Stop(speed,m.TurnBrake,0);
        int lift=stop;
        bool obstacle=false;
        float width=Math.Max(10,m.HalfWidth);
        for(float d=0;d<=distance+16;d+=16) {
            Vector2 p=m.Center+new Vector2(side*(width+d),0);
            if(terrain.Open(p) && !terrain.Lava(p) &&
                (!m.Grounded || terrain.Support(p.X,p.Y+m.HalfHeight,16))) continue;
            // Allow the body to clear a lip before reaching the obstacle.
            lift=Math.Clamp((int)((d-width)/speed)-3,0,stop);
            obstacle=true;
            break;
        }
        return new(-side,stop,lift,obstacle);
    }
}
