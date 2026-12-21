using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

internal enum FlightPath { Linear, Accelerating, Gravity, Homing, Rotation, Wave }

// Per-slot velocities are in pixels per game tick. Infer the change over a
// full tick, even when the projectile AI runs several times per update.
internal struct MotionTrace {
    uint last;
    int key,count,linear,spin,harmonic;
    Vector2 center,velocity,delta,older;
    float turn,cosine;
    public ShotMotion Read(uint tick,int identity,Vector2 position,Vector2 v,float pursuit) {
        if(count==0 || tick!=last+1 || key!=identity || Vector2.DistanceSquared(position,center+velocity)>64*64) {
            this=new MotionTrace {last=tick,key=identity,count=1,center=position,velocity=v};
            return default;
        }
        Vector2 change=v-velocity;
        float angle=MathF.Atan2(velocity.X*v.Y-velocity.Y*v.X,Vector2.Dot(velocity,v));
        bool rotates=Math.Abs(angle) is >.003f and <.55f &&
            Math.Abs(velocity.Length()-v.Length())<.3f && v.LengthSquared()>1;
        spin=rotates && Math.Abs(angle-turn)<.007f ? spin+1 : 0;
        linear=change.LengthSquared() is >.0004f and <36 &&
            Vector2.DistanceSquared(delta,change)<.01f*change.LengthSquared() ? linear+1:0;
        // Successive differences of a sinusoidal velocity follow a second-
        // order recurrence. Require oscillation along a single transverse axis.
        float norm=delta.LengthSquared();
        float c=norm>.00001f ? Vector2.Dot(older+change,delta)/(2*norm) : cosine;
        bool wave=count>=3 && c is >-.85f and <.992f &&
            (change+older-2*c*delta).LengthSquared()<.003f &&
            Math.Abs(change.X*delta.Y-change.Y*delta.X)<.025f &&
            (change.LengthSquared()+norm)>.005f;
        if(wave && Math.Abs(c-cosine)<.018f) harmonic++;
        else harmonic=0;
        cosine=c;
        ShotMotion model=default;
        if(harmonic>=4) {
            // Solve for the constant drift component, then extrapolate
            // only the bounded residual. A one-time bend cannot start a wave.
            Vector2 drift=velocity+(change-delta)/(2*(1-c));
            float amplitude=(v-drift).Length();
            if(drift.LengthSquared()>1 && amplitude<48)
                model=new() {Path=FlightPath.Wave,Drift=drift,Previous=velocity,Factor=c};
        }
        if(model.Path==FlightPath.Linear) {
            if(linear>=2) {
                model.Path=Math.Abs(change.X)<.01f && change.Y>.02f ? FlightPath.Gravity:FlightPath.Accelerating;
                model.Drift=(change+delta)*.5f;
            } else if(pursuit>0) model.Path=FlightPath.Homing;
            else if(spin>=2) model=new(){Path=FlightPath.Rotation,Factor=angle};
        }
        older=delta; delta=change; turn=angle; center=position; velocity=v;
        count=Math.Min(60,count+1); last=tick;
        return model;
    }
}

// Learn splits from real parentage. Only a second distinct child establishes
// a fan. Use damage dimensions read by the scanner, not the child sprite.
internal sealed class SplitTracker {
    internal readonly record struct Parent(int Type,int Slot,int Identity,uint Born,uint Split,Vector2 Velocity);
    readonly record struct Fragment(float Angle,float Speed,Vector2 Box,int Life,int Updates);
    sealed class Fan {
        public Parent Source;
        public int Count;
        public readonly Fragment[] Parts=new Fragment[8];
    }
    readonly Fan[] patterns=new Fan[16];
    int next;
    public void Observe(Parent parent,in Hazard child) {
        if(parent.Type<=0 || parent.Split-parent.Born is <2 or >180 || child.Speed.LengthSquared()<1) return;
        Fan fan=null;
        foreach(var f in patterns)
            if(f!=null && f.Source.Type==parent.Type) { fan=f; break; }
        if(fan==null) fan=patterns[next++%patterns.Length]??=new();
        if(fan.Source!=parent) { fan.Source=parent; fan.Count=0; }
        float offset=Angle(child.Speed)-Angle(parent.Velocity);
        for(int i=0;i<fan.Count;i++)
            if(Math.Abs(MathHelper.WrapAngle(fan.Parts[i].Angle-offset))<.02f) return;
        if(fan.Count<fan.Parts.Length)
            fan.Parts[fan.Count++]=new(offset,child.Speed.Length(),child.HalfBox,child.Last,child.Updates);
    }
    static float Angle(Vector2 v)=>MathF.Atan2(v.Y,v.X);

    public void Predict(int type,uint tick,uint born,in Hazard shot,System.Collections.Generic.List<Hazard> hazards) {
        foreach(var fan in patterns) {
            if(fan==null || fan.Count<2 || fan.Source.Type!=type || tick-fan.Source.Split>600) continue;
            int wait=(int)(fan.Source.Split-fan.Source.Born)-(int)(tick-born);
            if(wait<0 || wait>30 || wait>shot.Last) return;
            var v=shot.Speed;
            var model=shot.Model;
            Vector2 pos=shot.Center;
            for(int t=1;t<=wait;t++) {
                if(model.Integrates) pos+=model.Advance(ref v,shot.Updates);
                else { if(t<=10) v+=shot.Accel*((11-t)/10f); pos+=v; }
            }
            for(int i=0;i<fan.Count;i++) {
                var part=fan.Parts[i];
                var (sin,cos)=MathF.SinCos(Angle(v)+part.Angle);
                hazards.Add(new(pos,new Vector2(cos,sin)*part.Speed,part.Box,Wait:wait,
                    Last:wait+Math.Min(30,part.Life),Projected:true,Confidence:.46f,Updates:part.Updates));
            }
            return;
        }
    }
}
