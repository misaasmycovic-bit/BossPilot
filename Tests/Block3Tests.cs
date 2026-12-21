using System;
using System.Collections.Generic;
using System.IO;
using BossPilot;
using Microsoft.Xna.Framework;

internal static class Block3Tests {
    public static void Run(Motion player,Action<bool,string> check) {
        var terrain=new Terrain();
        var nav=new Navigation();
        var gun=Weapon.Projectile(Style.Shot,11,180,1,true);
        var aim=new Attack(gun,new(300,-21),default,new(20),1);
        var armed=player with {Attack=aim};
        List<Hazard> volley=new(){new(new(460,-21),new(-25,0),new(18))};
        var quiet=Spacing.Measure(terrain,armed,new());
        var hot=Spacing.Measure(terrain,armed,volley);
        var slow=Spacing.Measure(terrain,armed with {Velocity=new(5,0),DashReadyIn=8},volley);
        check(hot.Preferred>quiet.Preferred && hot.Incoming==25,"closing speed changes ranged spacing");
        check(slow.Reaction>hot.Reaction && slow.Preferred>hot.Preferred,"turn time and dash readiness affect response");
        check(Spacing.Measure(new Terrain{Wall=-44},armed,volley).Preferred<=280,"retreat respects wall");
        check(Spacing.Measure(terrain,armed with {ViewSize=new(560,360)},volley).Preferred<250,"spacing respects visible arena");
        var sword=Weapon.Sword(42,28,1,24);
        check(Spacing.Measure(terrain,armed with {Attack=aim with {Tool=sword}},volley).Preferred<sword.Reach,
            "melee target stays reachable");
        nav.Choose(terrain,armed,aim.Center,default,volley);
        check(nav.Range==hot,"current attack uses measured spacing");

        var timers=new Immunity(5,0,0,0,0,0);
        var state=new Vitals(100,10,0,0,0,0,timers);
        var air=player with {Center=new(0,-320),Grounded=false,HasFloor=false,NoBoss=true,
            Gravity=0,DashSpeed=0,Acceleration=2,Health=state};
        var hit=new Harm(120,Channel.General,Source:1);
        var cloud=new Hazard(air.Center,default,new(900),Last:4,Hit:hit);
        Move Avoid(Hazard h)=>nav.Choose(terrain,air,default,default,new(){h});
        Avoid(cloud);
        check(nav.UsedImmunity && nav.CollisionFree && !nav.SafeToStart && nav.Expected.Contacts==0,
            "confirmed general timer permits crossing without a new attack");
        Avoid(cloud with {Last=5});
        check(nav.Expected.Lethal && !nav.CollisionFree,"expiry tick counts as a hit");
        Avoid(cloud with {Hit=hit with {Group=Channel.Boss}});
        check(nav.Expected.Lethal && !nav.UsedImmunity,"general timer cannot cover boss slot");
        Avoid(cloud with {Hit=default});
        check(!nav.CollisionFree && !nav.UsedImmunity,"unclassified source never inherits general immunity");
        Avoid(cloud with {Projected=true});
        check(nav.Expected.Contacts==0 && !nav.UsedImmunity,"prediction is neither damage nor a protected crossing");
        var escape=Avoid(cloud with {HalfBox=new(9,200),Last=30});
        check(escape.Direction!=0 && nav.CollisionFree && nav.UsedImmunity,"leave a live area before protection ends");
        check(Branch.Contact(air,new(){cloud},air.Center,false)=="-","branch ignores a confirmed protected impact");
        var zones=new ShapeMap();
        var shape=new TestZone(new(-120,-360,240,80));
        zones.Add(shape,default,3,hit);
        var beam=new FireRay(new(-300,-320),Vector2.UnitX,default,0,3,Hit:hit);
        var frame=new ReplayFrame{State=air with {Rays=new(){beam},Zones=zones},Threats=new(){cloud}};
        frame.Run(nav,terrain);
        check(nav.CollisionFree && nav.UsedImmunity,"ray and custom shape retain their damage groups");
        using var buffer=new MemoryStream();
        new ReplayFile{Frames=new(){frame}}.Save(buffer);
        buffer.Position=0;
        var replay=ReplayFile.Load(buffer).Frames[0];
        check(replay.UsedImmunity && replay.State.Health==state && replay.Areas[0].Hit==hit &&
            replay.Run(nav)==frame.Decision && nav.CollisionFree && nav.UsedImmunity,"BPR round trip with protection");
        zones.Add(shape,default,1,hit with {Group=Channel.Boss});
        nav.Choose(terrain,air with {Zones=zones},default,default,new());
        check(nav.Expected.Lethal,"a protected shape cannot mask an overlapping boss shape");
        nav.Choose(terrain,air with {Rays=new(){beam with {Hit=new(200,Channel.Boss)}}},default,default,new());
        check(nav.Expected.Lethal,"boss beam bypasses general timer");
        var overlap=new ShapeMap();
        for(int id=1;id<=2;id++) overlap.Add(shape,default,1,new(65,Channel.Boss,Source:id));
        nav.Choose(terrain,air with {Zones=overlap},default,default,new());
        check(nav.Expected.Contacts==2 && nav.Expected.Lethal,"two simultaneous unprotected areas can be lethal");
        var plain=state with {Timers=default};
        check(plain.Estimate(hit,0)==110 && (plain with {Reduction=.5f}).Estimate(hit,0)==55,
            "effective defense precedes damage reduction");
        var shields=plain with {Beetles=3,Solar=1};
        check(shields.Estimate(hit,0)<shields.Estimate(hit,1) && shields.Estimate(hit,3)==110,
            "limited shields deplete across hits");
        var injury=new Injury();
        injury.Add(plain,new(60,Source:1),2);
        injury.Add(plain,new(60,Source:1),3);
        check(injury.Contacts==1 && !injury.Lethal && injury.Loss>50,"continuous exposure remains costly");
        injury.Add(plain,new(60,Source:2),4);
        check(injury.Contacts==2 && injury.Lethal,"different source can finish player immediately");
        injury=default;
        injury.Add(plain with {Drain=.2f},new(92,Debuff:8),1);
        check(injury.Lethal,"active drain and expected debuff combine");
        Hazard Lane(int side,int damage)=>new(air.Center+new Vector2(500*side,0),default,new(500,500),
            Wait:5,Last:6,Hit:new(damage,Source:side));
        foreach(int side in new[]{-1,1}) {
            var move=nav.Choose(terrain,air,default,default,new(){Lane(side,200),Lane(-side,30)});
            check(!nav.CollisionFree && !nav.Expected.Lethal && nav.Expected.Loss==20 && move.Direction==-side,
                "choose survivable impact on side "+(-side));
        }
        var recovering=air with {Velocity=new(0,6),Center=new(0,-39),WingCapacity=120,WingTime=2,
            Gravity=.4f,Health=state with {Timers=timers with {General=12}}};
        nav.Choose(terrain,recovering,default,default,new(){cloud with {Last=8}});
        check(nav.UsedImmunity && nav.CollisionFree && nav.Landing.HasValue && nav.EndReserve.Flight>2,
            "use confirmed protection for a landing that restores flight");
        var braking=player with {Velocity=new(5,0),Acceleration=.8f};
        var stop=Recovery.Read(new Terrain{Edge=18},braking);
        check(stop.Side==-1 && stop.BrakeTicks==5 && stop.Obstacle && stop.LiftAfter<5,
            "countersteer and lift before a gap");
        check(Recovery.Read(terrain,braking with {Dashing=true})==default,"no ordinary braking during dash");

        var dive=air with {Velocity=new(0,4),Gravity=.4f,SlimeReady=true,WingTime=90,WingCapacity=100,Lift=LiftSource.Wings};
        List<Hazard> gates=new(){
            new(new(0,-744),default,new(900,500),Wait:9,Last:10),
            new(new(0,325),default,new(900,500),Wait:24,Last:25)};
        var plans=new List<Plan>();
        var rescue=nav.Choose(terrain,dive,default,default,gates,plans);
        check(nav.CollisionFree && rescue.Emergency.Kind==Rescue.Slime && !rescue.Jump &&
            plans[^1].Delay>rescue.Emergency.Duration && plans[^1].Hold>0,"short mount dive then release and pull up");
        plans.Clear();
        var bounce=nav.Choose(terrain,dive with {WingTime=0,WingCapacity=0,ExtraJump=true,JumpsLeft=1},
            default,default,gates,plans);
        check(nav.CollisionFree && bounce.Emergency.Kind==Rescue.Slime && plans[^1].Delay>0,
            "spend a real air jump after dismount");
        nav.Choose(terrain,dive with {WingTime=0,WingCapacity=0},default,default,gates);
        check(!nav.CollisionFree,"no imaginary flight after mount release");
        var latch=air with {Gravity=.4f,HookSpeed=14,DashSpeed=15,DashReadyIn=17};
        terrain.Hook=true;
        plans.Clear();
        var sweep=new Hazard(new(0,145),default,new(900,500),Wait:15,Last:16);
        var column=new Hazard(new(0,-320),default,new(68,800),Wait:24,Last:25);
        var grab=nav.Choose(terrain,latch,default,default,new(){sweep,column},plans);
        check(grab.Emergency.Kind==Rescue.Hook && plans[^1].DashAfter==17 && !grab.Dash && nav.CollisionFree,
            "hook pull followed by dash after cooldown");
        nav.Choose(terrain,latch with {HookSpeed=0},default,default,new(){sweep,column});
        check(!nav.CollisionFree,"no hook route without equipment");
    }
}
