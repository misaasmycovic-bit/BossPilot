using System;
using BossPilot;
using Microsoft.Xna.Framework;

internal static class LearningTests {
    sealed class Walk {
        public readonly Learning Model=new();
        public ulong Tick;
        public Vector2 Position;
        public void Step(float x=0,float y=0,int dir=0,int dash=0,bool blocked=false,
                bool ground=true,bool jump=false,float flight=0) {
            var v=new Vector2(x,y);
            Position+=v;
            Model.Observe(new(++Tick,Position,v,dir,jump,ground,dash,flight,true,6,blocked));
        }
        public void Dash(int sign=1,bool interrupted=false) {
            Step();
            for(int i=0;i<8;i++) Step(sign*(20-i),dash:-1,blocked:interrupted && i==5);
            for(int i=12;i>0;i--) Step(dash:i);
            Step();
        }
    }
    public static Tuning Run(Action<bool,string> check,Motion plain,ITerrain map) {
        var walk=new Walk();
        var model=walk.Model;
        var raw=plain;
        model.Snapshot(80).Apply(ref raw);
        check(raw.Speed==plain.Speed && raw.DashSpeed==plain.DashSpeed && raw.Ascend(0)==-.55f,
            "untrained equipment keeps defaults");
        walk.Step();
        for(int i=1;i<=4;i++) walk.Step(i*.15f,dir:1);
        check(model.Snapshot(80).Acceleration==0,"sparse samples do not change acceleration");
        for(int i=5;i<=12;i++) walk.Step(i*.15f,dir:1);
        walk.Step(3.5f,dir:1);
        for(int i=0;i<9;i++) walk.Step(7,dir:1);
        for(int i=1;i<=8;i++) walk.Step(7-i*.3f);
        for(int i=1;i<=8;i++) walk.Step(4.6f-i*.5f,dir:-1);
        var stats=model.Snapshot(80);
        check(Math.Abs(stats.Acceleration-.15f)<.0001f && stats.Speed==7,"plateau and robust acceleration");
        check(Math.Abs(stats.Brake-.3f)<.0001f && Math.Abs(stats.Reverse-.5f)<.0001f,"coasting and active braking separated");
        stats.Apply(ref raw);
        check(Math.Abs(Mobility.Stop(6,raw.TurnBrake,0)-36)<.001f,"learned stopping distance");
        for(int i=0;i<=10;i++) walk.Step(i*.08f,dir:1,ground:false);
        var air=plain with {Grounded=false};
        model.Snapshot(80).Apply(ref air);
        check(Math.Abs(air.Acceleration-.08f)<.001f && Math.Abs(raw.Acceleration-.15f)<.001f,
            "air and ground control learned independently");
        for(int i=0;i<10;i++) walk.Step(24,blocked:true);
        check(model.Snapshot(80).Speed==7,"interrupted movement cannot raise top speed");
        for(int i=0;i<=12;i++) walk.Step(y:i*.35f,ground:false);
        for(int i=0;i<9;i++) walk.Step(y:12,ground:false);
        for(int i=0;i<=12;i++) walk.Step(y:9-i*1.5f,ground:false,jump:true,flight:80-2*i);
        for(int i=0;i<10;i++) walk.Step(y:-9,ground:false,jump:true,flight:54-2*i);
        for(int i=0;i<=9;i++) walk.Step(y:-.8f*i,ground:false,jump:true,flight:34-2*i);
        stats=model.Snapshot(80);
        check(stats.Fall==12 && Math.Abs(stats.Gravity-.35f)<.001f,"gravity and terminal velocity");
        check(stats.Climb==9 && stats.PullUp==1.5f && Math.Abs(stats.Lift-.8f)<.001f,"wing lift and recovery from descent");
        check(stats.Burn==2 && stats.FlightTicks==40,"flight budget converted to ticks");
        var flyer=plain with {Grounded=false,Center=new(0,-100),WingTime=38,WingCapacity=80,Lift=LiftSource.Wings};
        stats.Apply(ref flyer);
        var next=Branch.Advance(flyer,new(0,true,false),map,false,false);
        check(next.WingTime==36 && Math.Abs(next.Velocity.Y+.8f)<.001f,"replay uses measured lift and consumption");
        walk.Dash(interrupted:true);
        check(model.Snapshot(80).Cycles==0,"interrupted dash discarded");
        walk.Dash();
        check(!model.Snapshot(80).HasDash,"one dash cannot override equipment");
        walk.Dash(-1);
        stats=model.Snapshot(80);
        check(stats.HasDash && stats.DashStart==20 && stats.DashTicks==8 && stats.DashDistance==132,
            "both dash directions yield the same distance");
        check(stats.Recharge==20,"measure activation through first ready tick");
        var dashState=plain;
        stats.Apply(ref dashState);
        for(int i=0;i<8;i++) dashState=Branch.Advance(dashState,new(1,false,i==0),map,false,false);
        check(Math.Abs(dashState.Center.X-132)<.01f && dashState.DashReadyIn==12,"dash forecast covers measured travel and cooldown");
        var locked=plain with {DashSpeed=0,DashReadyIn=8,HookSpeed=0};
        model.Hook(18,0);
        model.Hook(18,0);
        check(model.Snapshot(80).HookRange==0,"nearby hook latches cannot shorten maximum range");
        model.Hook(18,336);
        model.Hook(18,336);
        stats=model.Snapshot(80);
        stats.Apply(ref locked);
        check(locked.DashSpeed==0 && locked.HookSpeed==0 && locked.DashReadyIn==8,"learning cannot enable unavailable gear");
        var hook=plain with {HookSpeed=10};
        stats.Apply(ref hook);
        check(hook.HookSpeed==18 && hook.HookReach==328,"observed hook range with safety margin");
        var change=new Loadout();
        change.Select(10).Hook(14,300);
        change.Select(10).Hook(14,300);
        check(change.Select(10).Snapshot(0).HookSpeed==14 && change.Select(11).Snapshot(0).HookSpeed==0,
            "loadout change invalidates old measurements");
        var contaminated=new Walk();
        for(int i=0;i<10;i++) {
            contaminated.Position.X+=200;
            contaminated.Step(9,dir:1);
        }
        check(contaminated.Model.Snapshot(80).Speed==0,"teleports ignored");
        contaminated.Step();
        contaminated.Step(18,dash:-1);
        contaminated.Tick+=4;
        contaminated.Step(18,dash:-1);
        contaminated.Step();
        check(contaminated.Model.Snapshot(80).Cycles==0,"tick gaps cancel unfinished dashes");
        return stats;
    }
}
