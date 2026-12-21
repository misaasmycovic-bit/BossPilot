using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Extra half-width/height relative to the *measured* damage box. Never advance
// a live projectile's AI to query future frames.
internal readonly record struct Expansion(Vector2 Rate, int FlameAge=0, int Updates=0) {
    internal static int Padding(int age) => age<=60 ? 8+age*24/60 : Math.Max(0,32*(70-age)/10);
    public Vector2 Extra(int ticks) {
        if (Updates>0) {
            // Include the peak if the projectile starts fading within this tick.
            int start=FlameAge+(ticks-1)*Updates;
            int peak=Math.Clamp(60,start,start+Updates);
            return new Vector2(Padding(peak)-Padding(FlameAge));
        }
        return Vector2.Min(new Vector2(40),Rate*Math.Min(ticks,12));
    }
}

internal struct Footprint {
    bool valid;
    uint frame;
    int key;
    Vector2 half,rate;
    public Expansion Read(uint tick,int id,Vector2 size) {
        bool same=valid && key==id && tick==unchecked(frame+1);
        Vector2 delta=same ? size-half : default;
        // Accept asymmetric growth and smooth integer rounding. A shrinking
        // projectile keeps its current width until the next measurement.
        rate=Vector2.Clamp(Vector2.Max(delta,rate*(same ? .6f : 0)),Vector2.Zero,new Vector2(12));
        if (delta.X<0) rate.X=0;
        if (delta.Y<0) rate.Y=0;
        frame=tick; key=id; half=size; valid=true;
        return new(rate);
    }
}

// Short-lived tracks of successive emissions. A fan of simultaneous shots
// forms separate tracks. Only repeated, time-separated shots can establish a stream.
internal sealed class StreamTracker {
    sealed class Track {
        public int type,source,count;
        public uint frame;
        public float interval,spin,aimOffset;
        public int aimed;
        public Vector2 origin,drift,growth;
        public Hazard shot;
    }
    const int Capacity=32, MaxGap=9, Horizon=18;
    readonly Track[] tracks=new Track[Capacity];
    int used;
    uint now;
    public void Clear()=>used=0;
    public void Forget(int source) {
        for(int i=used-1;i>=0;i--) {
            if(tracks[i].source!=source) continue;
            used--;
            (tracks[i],tracks[used])=(tracks[used],tracks[i]);
        }
    }
    public void Begin(uint tick) {
        if (tick!=unchecked(now+1)) Clear();
        now=tick;
        for(int i=used-1;i>=0;i--) {
            if (unchecked(now-tracks[i].frame)<=MaxGap+1) continue;
            used--;
            (tracks[i],tracks[used])=(tracks[used],tracks[i]);
        }
    }

    static float Angle(Vector2 a,Vector2 b) =>
        MathF.Atan2(a.X*b.Y-a.Y*b.X,Vector2.Dot(a,b));

    public void Observe(int type,int source,Vector2 origin,Hazard shot,Vector2? target=null) {
        Vector2 v=shot.Speed;
        float speed=v.Length();
        if (speed<3 || !float.IsFinite(speed) || shot.Last<2) return;
        Track match=null;
        float best=float.MaxValue,rotation=0;
        foreach (var s in tracks.AsSpan(0,used)) {
            int dt=(int)unchecked(now-s.frame);
            if (s.source!=source || dt<1 || dt>MaxGap ||
                s.count>=2 && Math.Abs(s.interval-dt)>Math.Max(1,s.interval*.4f)) continue;
            // Some emitters alternate multiple projectile types. Only join
            // different types with a known common NPC and matching geometry.
            if (s.type!=type && (source<0 || s.shot.Updates!=shot.Updates ||
                Vector2.DistanceSquared(s.shot.HalfBox,shot.HalfBox)>4 ||
                Math.Abs(s.shot.Last-shot.Last)>3)) continue;
            float distance=Vector2.Distance(origin,s.origin+s.drift*dt);
            if (distance>32+32*dt || Vector2.Distance(origin,s.origin)>48*dt) continue;
            Vector2 prev=s.shot.Speed;
            if (Math.Abs(prev.Length()-speed)>speed*.28f) continue;
            float angle=Angle(prev,v);
            if (Math.Abs(angle)>.19f*dt+.12f || Math.Abs(angle)>.9f) continue;
            float cost=distance+Math.Abs(angle-s.spin*dt)*125;
            if (cost>=best) continue;
            best=cost; match=s; rotation=angle/dt;
        }
        if (match==null) {
            if (used==Capacity) return;
            match=tracks[used++]??=new Track();
            match.count=match.aimed=0;
            match.source=source;
            match.spin=match.interval=0;
            match.drift=match.growth=default;
        } else {
            float dt=unchecked(now-match.frame);
            float blend=match.count==1 ? 1 : .6f;
            match.drift=Vector2.Lerp(match.drift,(origin-match.origin)/dt,blend);
            match.interval+=(dt-match.interval)*blend;
            match.spin=Math.Clamp(match.spin+(rotation-match.spin)*blend,-.16f,.16f);
        }
        Vector2 aim=target.GetValueOrDefault()-origin;
        float offset=Angle(aim,v);
        if (target.HasValue && aim.LengthSquared()>32*32 && Math.Abs(offset)<.32f) {
            match.aimed=Math.Abs(offset-match.aimOffset)<.10f ? match.aimed+1 : 1;
            match.aimOffset=offset;
        } else match.aimed=0;
        match.count++;
        match.type=type;
        match.origin=origin; match.shot=shot; match.frame=now;
    }

    // Teach the forecast how siblings of the same type have expanded since
    // spawn. Newborn shots alone have no history to estimate their growth.
    public void Learn(int type,int source,Vector2 rate) {
        if (rate==Vector2.Zero) return;
        foreach (var s in tracks.AsSpan(0,used))
            if (s.type==type && s.source==source)
                s.growth=Vector2.Max(s.growth,rate);
    }

    static bool HasPreview(List<Hazard> threats,int source,int delay) {
        foreach(var h in threats)
            if(h.Projected && !h.Body && h.Npc==source && Math.Abs(h.Wait-delay)<=1) return true;
        return false;
    }

    public void Predict(List<Hazard> threats,Vector2? player=null,Vector2 velocity=default) {
        int emitted=0;
        foreach (var s in tracks.AsSpan(0,used)) {
            int age=(int)unchecked(now-s.frame);
            // A second shot from the same NPC aimed at the player is already
            // reason to avoid dashing into the next round. Wait for the third
            // before extrapolating the entire burst.
            bool pair=s.count==2 && s.source>=0 && s.aimed==2 && s.interval<=4;
            if ((!pair && s.count<3) || age>s.interval+1) continue;
            // A shot observed in SetControls has normally moved for one tick.
            // If the next one is due now the first predicted step starts now.
            for (int n=1;n<=(pair ? 1 : 6) && emitted<36;n++) {
                int dt=(int)MathF.Round(s.interval*n);
                int delay=dt-age-1;
                if (delay<0) continue;
                if (delay>=Horizon) break;
                // A phase-specific preview already describes this launch.
                if(s.source>=0 && HasPreview(threats,s.source,delay)) continue;
                float angle=Math.Clamp(s.spin*dt,-1.25f,1.25f);
                Vector2 v=s.shot.Speed;
                Vector2 muzzle=s.origin+s.drift*dt;
                if (s.aimed>=3 && player.HasValue) {
                    // Estimate aim at launch only. Already emitted shots do
                    // not follow this new direction.
                    Vector2 toward=player.Value+velocity*Math.Min(10,delay+1)-muzzle;
                    if (toward.LengthSquared()>32*32) {
                        float aimed=Math.Clamp(Angle(v,toward)+s.aimOffset,-1.25f,1.25f);
                        angle+=.65f*(aimed-angle);
                    }
                }
                var (sin,cos)=MathF.SinCos(angle);
                Vector2 heading=new(v.X*cos-v.Y*sin,v.X*sin+v.Y*cos);
                // Allow for jitter and a moving muzzle. These are soft costs,
                // never a substitute for collision checks on existing shots.
                threats.Add(s.shot with {
                    Center=muzzle, Speed=heading,
                    HalfBox=s.shot.HalfBox+new Vector2(4+dt*.7f),
                    Wait=delay, Last=Math.Min(36,delay+1+s.shot.Last),
                    Growth=s.shot.Growth.Updates>0 ? s.shot.Growth : new Expansion(s.growth),
                    Projected=true,Passable=false,Turn=0,Accel=default,
                    Confidence=pair ? .42f : Math.Min(1,.48f+.11f*s.count)/(1+.18f*(n-1))
                });
                emitted++;
            }
        }
    }
}
