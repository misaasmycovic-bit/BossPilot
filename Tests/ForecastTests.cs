using System;
using System.IO;
using BossPilot;
using Microsoft.Xna.Framework;

internal static class ForecastTests {
    public static void Run(Motion m,Action<bool,string> check) {
        var terrain=new Terrain();
        var nav=new Navigation();
        m.NoBoss=true;
        var box=new Vector2(28,42);
        var center=new Vector2(390,-21);
        Hazard? Read(ref Windup sensor,int tick,Vector2 velocity,int state=0,int type=1) =>
            sensor.Observe((uint)tick,type,2,center,velocity,new(state,0),m.Center,default,box);
        Windup slow=new(),phase=new(),turn=new(),launch=new();
        Hazard? warning=null,withPhase=null,bent=null,faster=null;
        for(int t=0;t<=4;t++) {
            warning=Read(ref slow,t,new(t-10,0));
            withPhase=Read(ref phase,t,new(t-10,0),t==4?1:0);
            bent=Read(ref turn,t,new(-2-t,10-t));
            faster=Read(ref launch,t,new(-2-t*2,0));
        }
        check(warning?.Projected==true && warning.Value.Confidence>0 && withPhase?.Confidence>warning.Value.Confidence,
            "deceleration suggests a charge, stable AI change raises confidence");
        check(bent.HasValue && faster?.Wait==1,"turn and directed acceleration anticipate contact");
        check(Read(ref turn,8,new(-5,1))==null && Read(ref launch,5,new(-3,1),type:2)==null,
            "gap and slot reuse reset windup");
        check(Read(ref phase,5,new(-21,0))==null,"measured attack supersedes warning");
        for(int t=5;t<=36;t++) warning=Read(ref slow,t,default);
        check(!warning.HasValue,"false windup expires");
        Windup idle=new();
        for(int t=0;t<12;t++) warning=Read(ref idle,t,default,t/5);
        check(!warning.HasValue,"AI transition alone is insufficient");
        var preview=withPhase.Value;
        var command=nav.Choose(terrain,m,default,default,new(){preview});
        check(!command.Dash && nav.CollisionFree,"projected contact alone cannot spend a dash");
        var f=new ReplayFrame{State=m,Threats=new(){preview}};
        f.Run(nav,terrain);
        using var tape=new MemoryStream();
        new ReplayFile{Frames=new(){f}}.Save(tape);
        tape.Position=0;
        var restored=ReplayFile.Load(tape).Frames[0];
        check(restored.Threats[0]==preview && restored.Run(nav)==command && restored.Risk==f.Risk,
            "confidence survives BPR and reproduces risk");
        var rhythm=new StreamTracker();
        for(uint t=0;t<=6;t++) {
            rhythm.Begin(t);
            if(t%3==0) rhythm.Observe(22,7,center,new(center,new(-20,0),box,Last:20));
        }
        var series=new System.Collections.Generic.List<Hazard>{new(center,new(-20,0),box,Npc:7,Wait:2,Projected:true)};
        rhythm.Predict(series);
        check(series.Count==6 && series[1].Wait==5 && series[1].Confidence>series[^1].Confidence,
            "phase preview replaces one beat, distant beats weaken");
        var blast=AttackPreview.Blast(center,new(-10,0),box,23,2);
        check(blast is {Wait:10,Projected:true,Passable:false} && blast.Value.Center.X==290 &&
            blast.Value.HalfBox.X>box.X && AttackPreview.Blast(center,default,box,190,1)==null,
            "fuse, projectile updates and blast radius");
        check(Navigation.Weight(1)>Navigation.Weight(18) && Navigation.Weight(18)>Navigation.Weight(60)
            && Navigation.Weight(60)>Navigation.Weight(180) && Navigation.Weight(180)>0,
            "three horizons lower confidence over time");
        var map=new RiskMap();
        map.Begin(terrain,m);
        var crossing=new Hazard(m.Center+new Vector2(110,0),default,box);
        map.Add(96,crossing,m.Center-new Vector2(110,0));
        check(map.At(m.Center,84,true,false)==0 && map.At(m.Center,96,true,false)>=1,
            "fast crossing between map samples");
        map.Begin(new Terrain{Wall=-25},m);
        check(map.At(m.Center,12,false,false)>0 && map.At(m.Center,96,true,false)==0,
            "wall closes one lane and old sweeps disappear");
        m.Rays=new(){new(m.Center-new Vector2(0,50),Vector2.UnitY,default,89,91)};
        map.Begin(terrain,m);
        check(map.At(m.Center,96,false,false)>=1 && map.At(m.Center,108,false,false)==0,
            "short beam between distant samples");
        m.Rays=null;
        m.Zones=new();
        m.Zones.Add(new TestZone(new(-202,-35,20,30)),new(2,0),110);
        map.Begin(terrain,m);
        check(map.At(m.Center,96,false,false)>=1,"moving area reaches distant map layer");
        m.Zones=null;
        var flyer=m with {Center=new(0,-200),Grounded=false,WingTime=80,WingCapacity=80,HasFloor=false};
        var fly=nav.Choose(terrain,flyer,default,default,new(){new(new(240,-200),new(-20,0),new(35,26),Last:20)});
        check(fly.Jump && !fly.Dash && nav.CollisionFree,"fly over a low shot while keeping dash");
        var runner=m with {Velocity=new(5,0)};
        var run=nav.Choose(terrain,runner,default,default,new(){new(new(0,-221),new(0,20),new(18,26),Last:15)});
        check(!run.Dash && !run.Jump && nav.CollisionFree,"running clears a falling shot without spending dash");
        var threat=new Hazard(new(0,-121),new(0,20),new(30,28),Last:10);
        var unavoidable=new Hazard(m.Center,default,new(2000,500),Wait:28,Last:30);
        check(nav.Choose(terrain,m,default,default,new(){threat,unavoidable}).Dash && !nav.CollisionFree,
            "escape now even if a later impact is unavoidable");
        var noDash=m with {DashSpeed=0};
        nav.Choose(terrain,noDash,default,default,new(){threat});
        check(!nav.CollisionFree,"dash-only control fails without dash");
        var late=unavoidable with {Wait=60,Last=62};
        nav.Choose(terrain,m,default,default,new(){late});
        check(nav.CollisionFree,"far pressure does not assert a hit");
        var longCooldown=m with {Learned=new(){DashTicks=10,DashDistance=140,DashStart=14,Recharge=108}};
        nav.Choose(terrain,longCooldown,default,default,new(){threat,late});
        float longRisk=nav.ChosenRisk;
        var shortCooldown=longCooldown with {Learned=longCooldown.Learned with {Recharge=30}};
        nav.Choose(terrain,shortCooldown,default,default,new(){threat,late});
        check(longRisk>nav.ChosenRisk && nav.EndReserve.Dash,"learned recovery changes risk and dash reserve");
    }
}
