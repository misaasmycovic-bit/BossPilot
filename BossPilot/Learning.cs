using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Samples describe completed physics steps, including manual controls. No test
// movements or equipment changes are requested by the learner.
internal readonly record struct Observation(ulong Tick,Vector2 Center,Vector2 Velocity,
    int Direction,bool Jump,bool Grounded,int DashDelay,float Flight,bool Wings,
    float RunLimit,bool Blocked=false,bool Gliding=false);

internal sealed record Tuning {
    public float Speed,Acceleration,Brake,Reverse,Gravity,Fall,Climb,Lift,PullUp,Burn;
    public float AirAcceleration,AirBrake,AirReverse;
    public float DashStart,DashDistance,HookSpeed,HookRange;
    public int DashTicks,Recharge,Cycles,RunSamples,FlightSamples,HookShots,FlightTicks;
    public bool HasDash=>DashTicks>0 && DashDistance>0 && DashStart>0;
    public float DashStep(int age) {
        // Fit a linear speed profile with the observed starting speed and integral.
        if(DashTicks<2) return DashStart;
        float mean=DashDistance/DashTicks;
        return DashStart+2*(mean-DashStart)*Math.Clamp((age-1f)/(DashTicks-1),0,1);
    }
    public void Apply(ref Motion m) {
        m.Learned=this;
        if(Speed>0 && m.Grounded) m.Speed=Bound(Speed,m.Speed);
        float rate=m.Grounded?Acceleration:AirAcceleration;
        float drag=m.Grounded?Brake:AirBrake;
        if(rate>0) m.Acceleration=Bound(rate,m.Acceleration);
        if(drag>0) m.Brake=Bound(drag,m.Brake);
        if(Gravity>0) m.Gravity=Bound(Gravity,m.Gravity);
        if(Fall>0) m.MaxFall=Bound(Fall,m.MaxFall);
        if(m.DashSpeed>0 && HasDash) m.DashSpeed=DashStart;
        if(m.HookSpeed>0 && HookSpeed>0) m.HookSpeed=HookSpeed;
    }
    static float Bound(float value,float reference)=>reference>0?
        Math.Clamp(value,reference*.4f,reference*2.5f):value;
}

internal sealed class Learning {
    // A rolling median tolerates a bad step. No learned value is used until a
    // majority of the current window agrees with it.
    sealed class Samples {
        readonly float[] values=new float[9];
        int index,count;
        public int Total { get; private set; }
        public float Value { get; private set; }
        public void Add(float x,int need=5) {
            if(!float.IsFinite(x) || x<=0) return;
            values[index]=x;
            index=(index+1)%values.Length;
            count=Math.Min(count+1,values.Length);
            Total++;
            if(count<need) return;
            Span<float> sorted=stackalloc float[9];
            values.AsSpan(0,count).CopyTo(sorted);
            sorted=sorted[..count];
            sorted.Sort();
            float mid=(sorted[(count-1)/2]+sorted[count/2])*.5f;
            int agree=0;
            foreach(float v in sorted)
                if(Math.Abs(v-mid)<=Math.Max(.005f,mid*.16f)) agree++;
            Value=agree>=Math.Max(need,count/2+1)?mid:0;
        }
    }
    readonly Samples run=new(),accel=new(),brake=new(),reverse=new(),gravity=new(),fall=new();
    readonly Samples airAccel=new(),airBrake=new(),airReverse=new();
    readonly Samples climb=new(),lift=new(),pullUp=new(),burn=new(),hookSpeed=new(),hookRange=new();
    readonly Samples dashStart=new(),distance=new(),duration=new(),recharge=new();
    Observation last;
    bool valid,tracking,waiting;
    int ticks,sign;
    ulong start;
    float travel,initial;
    public int DashAge=>tracking?ticks:0;
    public float WingDrain=>burn.Value>0?burn.Value:1;
    public void Interrupt() {
        valid=tracking=waiting=false;
        ticks=0;
    }
    public void Hook(float speed,float range) {
        if(speed is >=2 and <=100) hookSpeed.Add(speed,2);
        if(range is >=60 and <=1200) hookRange.Add(range,2);
    }

    public void Observe(Observation now) {
        if(now.Blocked || !float.IsFinite(now.Center.X+now.Center.Y+now.Velocity.X+now.Velocity.Y)) {
            Interrupt();
            return;
        }
        var prev=last;
        bool continuous=valid && now.Tick==prev.Tick+1;
        last=now;
        valid=true;
        if(!continuous) { tracking=waiting=false; return; }
        Vector2 step=now.Center-prev.Center;
        if(step.LengthSquared()>80*80 || Math.Abs(step.X-now.Velocity.X)>.6f ||
            Math.Abs(step.Y-now.Velocity.Y)>2) { Interrupt(); return; }

        float vx=now.Velocity.X,vy=now.Velocity.Y,old=prev.Velocity.X;
        if(now.DashDelay<0) {
            if(prev.DashDelay>=0) {
                tracking=!waiting && Math.Abs(vx) is >=6 and <=64;
                waiting=false;
                ticks=0;
                start=now.Tick;
                initial=Math.Abs(vx);
                sign=Math.Sign(vx);
                travel=0;
            }
            if(tracking) {
                float forward=step.X*sign;
                if(forward<1 || forward>initial*1.35f || ++ticks>90) tracking=false;
                else travel+=forward;
            }
            return;
        }
        if(tracking) {
            tracking=false;
            waiting=ticks>=2 && travel>=12 && travel/ticks>=initial*.52f;
        }
        if(waiting) {
            ulong interval=now.Tick-start;
            if(interval>600) waiting=false;
            else if(now.DashDelay==0) {
                dashStart.Add(initial,2);
                distance.Add(travel,2);
                duration.Add(ticks,2);
                recharge.Add(interval,2);
                waiting=false;
            }
        }
        if(prev.DashDelay<0) return;
        float dx=vx-old;
        int dir=now.Direction;
        if(now.Grounded==prev.Grounded && now.RunLimit>0 && !now.Gliding && !prev.Gliding) {
            bool ground=now.Grounded;
            if(dir!=0 && dir==prev.Direction && old*dir>0) {
                if(ground && Math.Abs(dx)<.004f && vx*dir>=now.RunLimit*.65f && vx*dir<=now.RunLimit*1.8f)
                    run.Add(Math.Abs(vx));
                if(dx*dir is >.01f and <2.5f && Math.Abs(vx)<now.RunLimit*.9f)
                    (ground?accel:airAccel).Add(dx*dir);
            }
            if(Math.Abs(old)>.45f && vx*old>0 && Math.Abs(vx)<Math.Abs(old)) {
                float slowing=Math.Abs(dx);
                if(slowing is >.01f and <3) {
                    if(dir==0) (ground?brake:airBrake).Add(slowing);
                    else if(dir*old<0) (ground?reverse:airReverse).Add(slowing);
                }
            }
        }
        if(now.Grounded || prev.Grounded || now.Gliding || prev.Gliding) return;
        float dy=vy-prev.Velocity.Y;
        if(!now.Jump && !prev.Jump && vy>0 && prev.Velocity.Y>0) {
            if(dy is >.02f and <2) gravity.Add(dy);
            if(Math.Abs(dy)<.005f && vy>=4) fall.Add(vy);
        }
        float used=prev.Flight-now.Flight;
        if(now.Wings && prev.Wings && now.Jump && used is >.05f and <=5) {
            burn.Add(used);
            if(Math.Abs(dy)<.01f && vy< -2) climb.Add(-vy);
            if(-dy is >.025f and <4) {
                if(prev.Velocity.Y>0) pullUp.Add(-dy);
                else lift.Add(-dy);
            }
        }
    }

    public Tuning Snapshot(float capacity) {
        int n=(int)MathF.Round(duration.Value);
        bool complete=n>=2 && dashStart.Value>0 && distance.Value/n>=dashStart.Value*.52f &&
            distance.Value/n<=dashStart.Value*1.3f && recharge.Value>=n;
        return new() {
            Speed=run.Value,Acceleration=accel.Value,Brake=brake.Value,Reverse=reverse.Value,
            AirAcceleration=airAccel.Value,AirBrake=airBrake.Value,AirReverse=airReverse.Value,
            Gravity=gravity.Value,Fall=fall.Value,Climb=climb.Value,Lift=lift.Value,PullUp=pullUp.Value,
            Burn=burn.Value,FlightTicks=burn.Value>0?(int)MathF.Floor(capacity/burn.Value):0,
            DashStart=complete?dashStart.Value:0,DashTicks=complete?n:0,
            DashDistance=complete?distance.Value:0,Recharge=complete?(int)MathF.Round(recharge.Value):0,
            HookSpeed=hookSpeed.Value,HookRange=hookRange.Value,HookShots=hookSpeed.Total,
            Cycles=duration.Total,RunSamples=accel.Total+run.Total+brake.Total+reverse.Total+airAccel.Total+airBrake.Total+airReverse.Total,
            FlightSamples=burn.Total
        };
    }
}

// A change of loadout invalidates both the estimates and any unfinished dash.
internal sealed class Loadout {
    int key;
    public Learning Model { get; private set; }=new();
    public Learning Select(int signature) {
        if(key!=signature) { key=signature; Model=new(); }
        return Model;
    }
}
