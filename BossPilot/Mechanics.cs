using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Count only observed transitions. If the pilot starts mid-charge the
// remaining windup is unknown and guessing it can waste a dash.
internal struct PhaseClock {
    uint last;
    int kind,state,elapsed;
    public int Read(uint now,int type,int phase) {
        if (type!=kind || unchecked(last+1)!=now) elapsed=-1;
        else if (state!=phase) elapsed=0;
        else if (elapsed>=0) elapsed=Math.Min(10000,elapsed+1);
        kind=type; state=phase; last=now;
        return elapsed;
    }
}

internal static class AttackPreview {
    // A mod can resize the damage box at detonation. Use a soft buffer near
    // fuse expiry without running Kill/PrepareBombToBlow on a live projectile.
    public static Hazard? Blast(Vector2 center,Vector2 step,Vector2 half,int left,int updates) {
        int wait=(left-3)/updates;
        if(left<=3 || wait>=Navigation.PositionHorizon) return null;
        return new(center+step*wait,default,half+new Vector2(64),Wait:wait,
            Last:wait+3,Projected:true,Confidence:.55f/(1+wait/60f));
    }

    public static Hazard Aim(Vector2 source,Vector2 drift,Vector2 target,Vector2 speed,int wait,
            float rate,float lead,Vector2 half,float muzzle,float aimRate=0) {
        Vector2 from=source+drift*Math.Min(5,wait);
        Vector2 to=target+speed*Math.Min(8,wait+1)-from;
        to+=speed*(lead*to.Length()/(aimRate>0?aimRate:rate));
        Vector2 direction=to.LengthSquared()>.01f ? Vector2.Normalize(to) : Vector2.UnitY;
        return new(from+direction*muzzle,direction*rate,half,Wait:wait,
            Last:Math.Min(52,wait+36),Projected:true);
    }
}

// The Overhaul fireball changes from drag to acceleration after substep 60.
// Keep the instantaneous velocity separate from displacement for the tick.
internal struct ShotMotion {
    public FlightPath Path;
    public Vector2 Drift,Previous;
    public float Factor;
    public bool Integrates=>Fireball || BoltLimit>0 ||
        Path is FlightPath.Gravity or FlightPath.Accelerating or FlightPath.Wave or FlightPath.Rotation;
    public int Age;
    public float BoltLimit;
    public bool Fireball;
    public Vector2 Advance(ref Vector2 v,int updates) {
        if(Path is FlightPath.Gravity or FlightPath.Accelerating) {
            if(Age++>=(Path==FlightPath.Gravity?40:14)) return v;
            Vector2 step=v+Drift*((updates+1f)/(2*updates));
            v+=Drift;
            return step;
        }
        if(Path==FlightPath.Rotation) {
            var (sin,cos)=MathF.SinCos(Factor/updates);
            Vector2 movement=default;
            for(int i=0;i<updates;i++) {
                v=new(v.X*cos-v.Y*sin,v.X*sin+v.Y*cos);
                movement+=v/updates;
            }
            return movement;
        }
        if(Path==FlightPath.Wave) {
            Vector2 next=Drift+2*Factor*(v-Drift)-(Previous-Drift);
            Previous=v;
            v=next;
            return next;
        }
        if (!Fireball) {
            if (v.LengthSquared()<BoltLimit*BoltLimit) v*=1.012f;
            return v;
        }
        Vector2 total=default;
        for(int i=0;i<updates;i++,Age++) {
            if (Age==0) v*=.5f;
            v*=Age<=60?.99f:Age<360?1.025f:1;
            total+=v/updates;
        }
        return total;
    }
}

// Simulate the head and then each constrained link once per scan. Fall back
// to measured motion for detached, stale or invalid links.
internal sealed class WormTrail {
    const int Steps=Navigation.PositionHorizon;
    struct Joint {
        public int Parent;
        public Vector2 Position,Speed;
        public byte State;
    }
    readonly Joint[] joints;
    readonly Vector2[,] trail;
    public WormTrail(int count) {
        joints=new Joint[count]; trail=new Vector2[count,Steps+1];
    }
    public void Reset()=>Array.Clear(joints);
    public void Add(int id,int parent,Vector2 position,Vector2 velocity) {
        if ((uint)id>=(uint)joints.Length) return;
        joints[id]=new Joint {Parent=parent,Position=position,Speed=velocity,State=1};
    }
    internal readonly record struct Link(int Id,int Parent,Vector2 Position,Vector2 Speed);
    internal void Snapshot(System.Collections.Generic.List<Link> data) {
        for(int i=0;i<joints.Length;i++) {
            var j=joints[i];
            if(j.State!=0) data.Add(new(i,j.Parent,j.Position,j.Speed));
        }
    }
    bool Build(int id) {
        if ((uint)id>=(uint)joints.Length) return false;
        ref Joint link=ref joints[id];
        if (link.State!=1) return link.State==3;
        link.State=2;
        int parent=link.Parent;
        Vector2 pos=link.Position;
        trail[id,0]=pos;
        if (parent==-1) {
            for(int t=1;t<=Steps;t++) trail[id,t]=pos+link.Speed*t;
        } else {
            if (!Build(parent)) return false;
            float gap=Vector2.Distance(pos,trail[parent,0]);
            if (gap<12 || gap>110) return false;
            for(int t=1;t<=Steps;t++) {
                Vector2 next=trail[parent,t],delta=next-pos;
                float d=delta.Length();
                if (d>.01f) pos=next-delta*(gap/d);
                trail[id,t]=pos;
            }
        }
        link.State=3;
        return true;
    }
    public bool Follows(int id) => (uint)id<(uint)joints.Length && joints[id].Parent>=0 && Build(id);
    public Vector2 Step(int id,int t) {
        t=Math.Min(Steps,t);
        return trail[id,t]-trail[id,t-1];
    }
}
