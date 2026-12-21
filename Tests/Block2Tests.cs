using System;
using System.Collections.Generic;
using System.IO;
using BossPilot;
using Microsoft.Xna.Framework;

internal static class Block2Tests {
    public static void Run(Motion player,Action<bool,string> check) {
        var terrain=new Terrain();
        var air=player with {Center=new(0,-320),Grounded=false,HasFloor=false,NoBoss=true,
            DashSpeed=0,WingTime=110,WingCapacity=110,Lift=LiftSource.Wings};
        var nav=new Navigation();
        var gates=new List<Hazard>();
        void Gate(int t,float y) {
            foreach(int sign in new[]{-1,1})
                gates.Add(new(air.Center+new Vector2(0,y+sign*206),default,new(1500,200),Wait:t-1,Last:t));
        }
        Gate(5,5); Gate(12,-2); Gate(24,-11); Gate(36,-45);
        var frame=new ReplayFrame{State=air,Threats=gates};
        var cmd=frame.Run(nav,terrain);
        var chain=nav.ChosenChain;
        check(nav.CollisionFree && chain.Depth==4 && !cmd.Jump && chain.Up(1) &&
              !chain.Up(2) && chain.Up(3),"four gates require a lift, release and second lift");
        check(nav.ExpandedNodes is >0 and <=130 && !cmd.Dash && nav.NextRoute?.Sequence.Elapsed==1,
            "bounded beam proposes only ordinary continuations");
        var moving=air;
        int collisions=0;
        for(int t=0;t<36;t++) {
            var live=gates.FindAll(h=>h.Last>t);
            for(int i=0;i<live.Count;i++) live[i]=live[i] with {Wait=live[i].Wait-t,Last=live[i].Last-t};
            var input=nav.Choose(terrain,moving,default,default,live);
            var advanced=Branch.Advance(moving,input,terrain,false,false);
            if(Branch.Contact(moving,live,advanced.Center,false)!="-") collisions++;
            advanced.Previous=nav.NextRoute;
            moving=advanced;
        }
        check(collisions==0,"replanning from measured motion clears all four gates");
        var pool=new BeamSearch();
        pool.Start();
        for(int i=0;i<10;i++) pool.Keep(new(i,1,-1),10-i);
        pool.Advance();
        check(pool.Count==BeamSearch.Width && pool[0].Inputs==9,"beam retains the cheapest distinct candidates");
        List<Hazard> ring=new();
        for(int i=0;i<8;i++) {
            var (sin,cos)=MathF.SinCos(i*MathF.PI/4);
            ring.Add(new(air.Center+new Vector2(cos,sin)*100,default,new(42)));
        }
        check(Confinement.Scan(terrain,air,ring,ring,ring).Kind.HasFlag(Trap.Ring),"closed ring detected");
        ring.RemoveAt(0);
        check(!Confinement.Scan(terrain,air,ring,ring,ring).Kind.HasFlag(Trap.Ring),"open sector breaks ring");
        var empty=new List<Hazard>();
        var dead=Confinement.Scan(new Terrain{Wall=-32},player,empty,empty,empty);
        check(dead.Kind.HasFlag(Trap.DeadEnd) && dead.Exit.X>0,"corner leaves an exit away from the wall");
        List<Hazard> Pair(int d,int family=-1)=>new(){
            new(air.Center+new Vector2(d,0),new(-5,0),new(25,42),Boss:true,Npc:1,Family:family),
            new(air.Center-new Vector2(d,0),new(5,0),new(25,42),Boss:true,Npc:2,Family:family)};
        var pinch=Confinement.Scan(terrain,air,Pair(180),Pair(120),Pair(60));
        check(pinch.Kind.HasFlag(Trap.Narrowing|Trap.Pinch) && Math.Abs(pinch.Exit.Y)>.6f,
            "two approaching bosses close the horizontal lane");
        check(!Confinement.Scan(terrain,air,Pair(100,1),Pair(90,1),Pair(80,1)).Kind.HasFlag(Trap.Pinch),
            "segments of one family do not count as two opponents");
        var rhythm=new BossRhythm();
        Vector2 muzzle=air.Center+new Vector2(-300,0);
        Hazard shot=new(muzzle,new(20,0),new(17,25),Last:80);
        void Tick(uint t,float phase=0,bool signal=false) =>
            rhythm.Begin(t,81,phase,false,muzzle,default,air.Center,new(40),signal);
        var predictions=new List<Hazard>();
        for(uint t=0;t<=78;t++) {
            Tick(t,signal:t%32==4);
            if(t%32 is 12 or 16 or 20) rhythm.Fired(t,300,shot,air.Center);
            if(t==34) rhythm.Predict(9,air.Center,default,predictions);
            if(t==68) {
                check(predictions.Count==0,"one burst does not establish a period");
                rhythm.Predict(9,air.Center,default,predictions);
                check(predictions.Count==3 && predictions[0].Wait==7 && predictions[2].Wait==15 &&
                    predictions[0].Speed.X==20 && predictions[2].HalfBox==shot.HalfBox,
                    "unknown boss learns period, windup, projectile speed and burst spacing");
            }
        }
        predictions.Clear();
        Tick(79,1);
        rhythm.Predict(9,air.Center,default,predictions);
        check(predictions.Count==0,"phase change forgets the previous volley");
        for(uint t=80;t<=135;t++) {
            Tick(t,1);
            if(t%20==0) rhythm.Fired(t,300,shot,air.Center);
        }
        rhythm.Predict(9,air.Center,default,predictions);
        check(predictions.Count==1 && predictions[0].Wait==4,"new phase learns a different interval");
        predictions.Clear();
        Tick(136,1);
        rhythm.Fired(136,300,shot with {Speed=new(38,0)},air.Center);
        rhythm.Predict(9,air.Center,default,predictions);
        check(predictions.Count==0,"unexpected speed invalidates the next shot");
        var runner=new BossRhythm();
        for(uint t=0;t<=64;t++) {
            var v=t%28==10?new Vector2(26,0):default;
            runner.Begin(t,80,2,false,muzzle,v,air.Center,new(45),t%28==4);
        }
        runner.Predict(2,air.Center,default,predictions);
        check(predictions.Count==1 && predictions[0].Body && predictions[0].Wait==1 &&
            predictions[0].Speed.X==26,"recurring charge learns launch speed and delay");
        predictions.Clear();
        runner.Begin(66,80,2,false,muzzle,default,air.Center,new(45),false);
        runner.Predict(2,air.Center,default,predictions);
        check(predictions.Count==0,"gap discards a learned charge");

        ShotMotion Sample(Func<int,Vector2> velocity,float pursuit=0) {
            MotionTrace trace=new();
            ShotMotion model=default;
            Vector2 center=default;
            for(int t=0;t<14;t++) {
                var v=velocity(t);
                model=trace.Read((uint)t,1,center,v,pursuit);
                center+=v;
            }
            check(trace.Read(14,2,center,velocity(14),0).Path==FlightPath.Linear,"new identity starts without inherited motion");
            return model;
        }
        var gravity=Sample(t=>new(8,t*.45f));
        Vector2 step=new(8,2);
        check(gravity.Path==FlightPath.Gravity && Math.Abs(gravity.Advance(ref step,3).Y-2.3f)<.001f &&
            Math.Abs(step.Y-2.45f)<.001f,"gravity integrates three substeps once");
        check(Sample(t=>new(5+t*.25f,0)).Path==FlightPath.Accelerating,"horizontal acceleration");
        Vector2 Rot(int t)=>new(8*MathF.Cos(t*.12f),8*MathF.Sin(t*.12f));
        var rotating=Sample(Rot);
        step=Rot(13);
        check(rotating.Path==FlightPath.Rotation && Vector2.Distance(rotating.Advance(ref step,1),Rot(14))<.001f,
            "free rotation predicts signed curvature");
        check(Sample(Rot,.12f).Path==FlightPath.Homing,"turn toward the player remains homing");
        Vector2 Wave(int t)=>new(10,5*MathF.Sin(t*.54f));
        var wave=Sample(Wave);
        step=Wave(13);
        check(wave.Path==FlightPath.Wave && Vector2.Distance(wave.Advance(ref step,1),Wave(14))<.01f,
            "wave preserves drift, period and phase");
        var splits=new SplitTracker();
        SplitTracker.Parent parent=new(42,8,5,10,30,Vector2.UnitX);
        splits.Observe(parent,shot);
        splits.Predict(42,48,32,shot,predictions);
        check(predictions.Count==0,"one child cannot imply a split");
        splits.Observe(parent,shot with {Speed=new(0,18),Updates=3});
        splits.Predict(42,48,32,shot,predictions);
        check(predictions.Count==2 && predictions[1].Wait==4 && predictions[1].Updates==3 &&
            predictions[1].Center==shot.Center+shot.Speed*4 && predictions[1].HalfBox==shot.HalfBox &&
            predictions[1].Projected && !predictions[1].Passable,
            "observed split predicts two soft children with damage boxes");
        var blast=AttackPreview.Blast(muzzle,new(12,0),shot.HalfBox,17,2);
        check(blast?.Wait==7 && blast?.HalfBox.X==81,"blast prediction observes the fuse and extra updates");
        var second=new ReplayFrame {State=air,Threats=new(){shot with {Model=wave},predictions[0]}};
        second.Run(nav,terrain);
        using var data=new MemoryStream();
        new ReplayFile{Frames=new(){frame,second}}.Save(data);
        data.Position=0;
        var frames=ReplayFile.Load(data).Frames;
        check(frames[0].Run(nav)==cmd && nav.ChosenChain==chain &&
            frames[1].Run(nav)==second.Decision && frames[1].Risk==second.Risk &&
            frames[1].Threats[0].Model.Path==FlightPath.Wave,"BPR reproduces beam path and wave prediction");
    }
}
