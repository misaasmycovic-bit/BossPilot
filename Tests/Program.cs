using System;
using System.Collections.Generic;
using BossPilot;
using Microsoft.Xna.Framework;
var nav = new Navigation();
var ground = new Terrain();
Motion player = new() {
 Center = new(0,-21), Velocity = new(0,0), Floor = new(0,0), HalfHeight=21,
 ViewSize=new(2560,1080), Grounded=true, HasFloor=true, Gravity=.4f, MaxFall=10, Speed=6,Acceleration=.08f,
 Brake=.2f, JumpSpeed=5.15f, JumpLength=15, DashSpeed=14.5f, Dashing=false, WingTime=0, LastDirection=0, Hold=0
};
void Check(bool ok, string label) {
 Console.WriteLine((ok ? "PASS " : "FAIL ")+label);
 if (!ok) Environment.ExitCode = 1;
}
if(args.Length==0 || args[0]=="--block3") {
 Block3Tests.Run(player,Check);
 if(args.Length>0) return;
}
if(args.Length==0 || args[0]=="--block2") {
 Block2Tests.Run(player,Check);
 if(args.Length>0) return;
}
if(args.Length>1 && args[0]=="--compare") { LogComparison.Run(args); return; }
if(args.Length==1 && args[0]=="--block1") {
 ForecastTests.Run(player,Check);
 BlockScenarios.Run(player,Check,5);
 return;
}
if(args.Length==0) ForecastTests.Run(player,Check);
if(args.Length==1 && args[0]=="--learning") {
 LearningTests.Run(Check,player,ground);
 return;
}
if(args.Length>0 && args[0]=="--branch") {
 int ticks=60;
 string mode=args.Length>3?args[3]:"auto";
 if(args.Length<2 || args.Length>5 || args.Length>2 && !int.TryParse(args[2],out ticks) || ticks<1 || ticks>180 ||
    mode is not ("auto" or "recorded" or "left" or "right" or "jump")) {
    Console.Error.WriteLine("--branch FILE.bpr [1..180] [auto|recorded|left|right|jump] [report.html]");
    Environment.ExitCode=2; return;
 }
 using var input=System.IO.File.OpenRead(args[1]);
 var result=Branch.Run(ReplayFile.Load(input),ticks,mode);
 result.Print(Console.Out);
 if(args.Length==5) result.Export(args[1],args[4],mode);
 if(result.Stop!=null) Environment.ExitCode=2;
 return;
}
if(args.Length!=0 && args[0]=="--replay") {
 if(args.Length!=2) throw new ArgumentException("--replay FILE.bpr");
 using var input=System.IO.File.OpenRead(args[1]);
 var replay=ReplayFile.Load(input);
 Console.WriteLine(replay.Hit);
 int changed=0, divergent=0;
 foreach(var f in replay.Frames) {
    var original=f.Trace;
    var risk=f.Risk;
    var move=f.Run(nav);
    if(move!=f.Decision) {
        changed++;
        foreach(var plan in f.Improvements) Console.WriteLine($"tick={f.Tick} original candidate={plan}");
    }
    if(original!=f.Trace) divergent++;
    Console.WriteLine($"tick={f.Tick} hp={f.Life} pos={f.State.Center} wing={f.State.WingTime} dashIn={f.State.DashReadyIn} nearby={f.NearbyObjects.Count} hazards={f.Threats.Count} rays={f.State.Rays?.Count??0} zones={f.Areas.Count} old={f.Decision} new={move} risk={risk}->{f.Risk} predictedSafe={f.CollisionFree} terrain={(original==f.Trace?"same":"approximate")}");
 }
 Console.WriteLine($"frames={replay.Frames.Count} changed={changed} approximate={divergent}");
 return;
}
{
 Motion dry=player with {Grounded=false,Center=new(0,-230),WingCapacity=100,WingTime=0,
    FallProtected=true,HalfWidth=10,DashSpeed=0,NoBoss=true,Lift=LiftSource.Wings,HasFloor=false};
 var pit=new RecordedTerrain(TileWindow.Sample(0,dry.Center,(x,y)=>0),dry);
 Reserve Stock(Motion m,ITerrain map,int t=0,bool spent=false)=>Mobility.Inspect(map,m,m.Center,m.Velocity,
    m.Grounded,m.WingTime,m.AirJumps,t,spent,false);
 Reserve none=Stock(dry,pit);
 Check(none.Score<20 && !none.Support,"exhausted flight over a pit is critical");
 var rich=dry with {WingTime=63,DashSpeed=15,ExtraJump=true,JumpsLeft=2,JumpCapacity=2};
 Check(Stock(rich,pit).Score>=80,"spare flight and two jumps over a pit");
 var cooling=dry with {DashAfterCooldown=true,DashReadyIn=33};
 Check(!Stock(cooling,pit,32).Dash && Stock(cooling,pit,33).Dash && cooling.DashSpeed==0,
    "long cooldown counts as future reserve only");
 var late=dry with {DashSpeed=15,DashReadyIn=12};
 Check(!Stock(late,pit,11).Dash && Stock(late,pit,12).Dash && !Stock(late,pit,12,true).Dash,
    "reserve waits for dash cooldown and removes spent dash");
 Check(Mobility.Cost(none,true,false,8)>Mobility.Cost(Stock(rich,pit),false,false,0),
    "spending last dash and flight costs more than preserving both");
 Check(Stock(dry with {ExtraJump=true,JumpsLeft=2},pit).Score>Stock(dry with {ExtraJump=true},pit).Score,
    "count spare air jumps separately");
 var jumpState=Branch.Advance(rich with {NextJump=11},new(1,true,false),pit,false,true);
 Check(jumpState.JumpsLeft==1 && jumpState.Hold==10 && jumpState.WingTime==63,
    "extra jump consumes one charge before wings");
 var lid=new RecordedTerrain(TileWindow.Sample(0,dry.Center,(x,y)=>(byte)(y==-17?1:0)),dry);
 Check(!Stock(rich,lid).Headroom && Stock(rich,lid).Score<Stock(rich,pit).Score,"ceiling limits vertical reserve");
 var anchored=new Terrain {Hook=true,Edge=-1000};
 Check(Stock(dry with {HookSpeed=14},anchored).Hook && !Stock(dry with {HookSpeed=3},anchored).Hook &&
    !Stock(dry with {HookSpeed=14},pit).Hook,"hook needs a reachable anchor");
 var shallow=dry with {Center=new(0,-111),SlimeReady=true};
 Check(Stock(shallow,ground).FastFall && !Stock(shallow,pit).FastFall &&
    !Stock(shallow,new Terrain{Hot=true}).FastFall,"slime requires a lava-free landing");
 Check(Stock(dry with {Mounted=true,Lift=LiftSource.HoverMount,WingTime=112,WingCapacity=0},pit).Score>none.Score,
    "active flying mount contributes vertical recovery");
 Check(Mobility.Stop(8,.1f,.5f)<Mobility.Stop(8,.1f,.15f) && Mobility.Stop(8,.3f,.2f)<Mobility.Stop(8,.1f,.2f),
    "braking distance depends on acceleration and slowdown");
 var ledge=new Terrain {Edge=45};
 Check(!Stock(player with {Velocity=new(7,0)},ledge).BrakeRoom &&
    Stock(player with {Velocity=new(2,0)},ledge).BrakeRoom,"anticipate overshooting the platform");
 var settled=Branch.Advance(shallow with {Center=new(0,-22),Velocity=new(0,3),JumpCapacity=2},
    default,ground,false,true);
 Check(settled.Grounded && settled.WingTime==100 && settled.JumpsLeft==2,"touchdown restores flight and jumps");
 for(int d=-1;d<=1;d+=2) {
    var ledges=new RecordedTerrain(TileWindow.Sample(0,dry.Center,(x,y)=>(byte)(y==0 && d*x>=11?2:0)),dry);
    var outOfReach=dry with {DashSpeed=15};
    var rescue=nav.Choose(ledges,outOfReach,default,default,new());
    Check(rescue.Dash && rescue.Direction==d && nav.Landing.HasValue && nav.EndReserve.Support &&
        nav.EndReserve.Flight==100,"recover to distant platform "+d+" "+rescue+" "+nav.Landing);
    Check(!nav.Choose(ledges,outOfReach with {DashReadyIn=15},default,default,new()).Dash,
        "no recovery dash during cooldown "+d);
    var close=new RecordedTerrain(TileWindow.Sample(0,dry.Center,(x,y)=>(byte)(y==0 && d*x>=1?2:0)),dry);
    var drift=nav.Choose(close,dry,default,default,new());
    Check(drift.Direction==d && !drift.Dash && nav.Landing.HasValue,"steer to nearby recovery without dash "+d);
 }
 Check(!nav.Choose(pit,dry with {DashSpeed=15},default,default,new()).Dash,
    "never spend recovery dash into empty sky");
 var floating=dry with {Mounted=true,Lift=LiftSource.HoverMount,WingTime=112,WingCapacity=0,Acceleration=1.5f};
 var dive=nav.Choose(pit,floating,default,default,new(){new(new(0,-269),new(0,6),new(1000,18))});
 Check(dive.Descend && !dive.Drop && !dive.Jump && nav.CollisionFree,"hover mount dives under an incoming horizontal attack");
 Check(Branch.Advance(floating,dive,pit,false,false).Velocity.Y>0 &&
    Branch.Advance(floating,default,pit,false,false).Velocity.Y==0,"hover mount can descend or hold altitude");
 var lavaShelf=new RecordedTerrain(TileWindow.Sample(0,dry.Center,(x,y)=>
    (byte)(x>=11 && y==0?2:x>=11 && y==-1?4:0)),dry);
 Check(!nav.Choose(lavaShelf,dry with {DashSpeed=15},default,default,new()).Dash,"reject recovery dash into lava");
 var safeFloor=nav.Choose(ground,dry with {DashSpeed=15},default,default,new());
 Check(!safeFloor.Dash && nav.EndReserve.Flight==100,"save dash when a normal landing restores flight");
 var stateForLog=dry with {WingTime=4,JumpCapacity=2};
 var frame=new ReplayFrame{State=stateForLog};
 frame.Run(nav,ground);
 Check(frame.MobilityBefore?.Score<20 && frame.MobilityAfter?.Flight==100 && frame.LowestMobility<=frame.MobilityAfter?.Score,
    "replay reports current and post-landing reserves");
}
if(args.Length==1 && args[0]=="--mobility") return;
var trained=LearningTests.Run(Check,player,ground);
{
 var history=new ReplayHistory();
 var m=player;
 m.HalfWidth=10;
 m.DashSpeed=0;
 m.NoBoss=true;
 static byte Tiles(int x,int y) {
    if(y==0 && Math.Abs(x)<12) return 2;
    if(y==5 || x==20) return 1;
    if(x==14 && y==4) return 4;
    return 0;
 }
 trained.Apply(ref m);
 var world=TileWindow.Sample(0,m.Center,Tiles);
 var grid=new RecordedTerrain(world,m);
 Check(grid.Clip(m.Center,new(0,50)).Y==0 && grid.Clip(m.Center,new(0,120),true).Y==80,"map platform and fast drop");
 Check(grid.Clip(new(0,40),new(0,-90)).Y==-90 && grid.Clip(m.Center,new(450,0)).X==310,"map upward passage and swept wall");
 Check(grid.Lava(new(224,59)) && grid.TryDrop(m.Center,out var land) && land==80,"map lava and landing");
 var flying=m with {Learned=null,Grounded=false,WingTime=2,WingCapacity=60,Center=new(0,-70)};
 flying=Branch.Advance(flying,new(0,true,false),grid,false,false);
 Check(flying.WingTime==1 && flying.Center.Y < -70,"branch flight consumption");
 var dashStep=Branch.Advance(m with {Learned=null,DashSpeed=14,Shield=true},new(1,false,true),grid,false,false);
 Check(dashStep.Center.X==14 && dashStep.Passing==5 && dashStep.DashReadyIn>0,"branch dash and cooldown");
 Check(Branch.Contact(m,new(){new(new(100,-21),new(-190,0),new(16,26))},m.Center,false)=="shot","branch fast projectile");
 Check(Branch.Contact(m,new(){new(m.Center,default,new(16,26),Projected:true)},m.Center,false)=="-","telegraph is not a contact");
 Check(Branch.Contact(m with {Rays=new(){new(new(-80,-21),Vector2.UnitX,default,1,5)}},new(),m.Center,false)=="beam","branch beam");
 // Scripted failure: idle on a platform as a shot comes in from the right.
 for(ulong t=0;t<60;t++) {
    var shot=new Hazard(new(490-8*t,-21),new(-8,0),new(16,27));
    var frame=history.Begin(t,m,default,default,new(){shot},200);
    history.ObserveTiles(frame,Tiles);
    frame.NearbyObjects.Add(new(true,2,10,83,42,shot.Center,shot.Speed,new(12),0,0,0,0));
    frame.Decision=new(0,false,false);
    frame.MobilityBefore=Mobility.Inspect(grid,m,m.Center,m.Velocity,true,0,0,0,false,false);
    frame.MobilityAfter=frame.MobilityBefore;
    frame.LowestMobility=frame.MobilityBefore.Value.Score;
 }
 var file=history.Capture(59,"Учебная запись • неподвижный игрок • урон 42");
 file.Event=new HitEvent(42,m.Center,default,83,2,-1,-1);
 using var tape=new System.IO.MemoryStream();
 file.Save(tape);
 tape.Position=0;
 var roundtrip=ReplayFile.Load(tape);
 Check(roundtrip.Frames[0].State.Learned?.DashDistance==132 && roundtrip.Frames[0].State.Learned?.Recharge==20,"equipment measurements survive replay");
 Check(roundtrip.Maps.Count==5 && roundtrip.Frames[11].Window==roundtrip.Frames[0].Window &&
    roundtrip.Frames[12].Window!=roundtrip.Frames[11].Window && roundtrip.Event?.Damage==42,"shared tile snapshots and damage event");
 var baseline=Branch.Run(roundtrip,30,"recorded");
 var rerun=Branch.Run(roundtrip,30,"auto");
 Check(baseline.Stop==null && baseline.Steps==30 && baseline.Contacts==1 && baseline.OriginalContacts==1,"branch reproduce scripted hit");
 Check(rerun.Stop==null && rerun.Steps==30 && rerun.Contacts==0 && rerun.Changed>0 && rerun.End!=m.Center,"branch avoid scripted hit with navigation");
 var left=Branch.Run(roundtrip,6,"left");
 var right=Branch.Run(roundtrip,6,"right");
 Check(left.End.X < -1.5 && right.End.X > 1.5,"branch carries velocity across ticks");
 roundtrip.Frames[58].Tick=49;
 Check(Branch.Run(roundtrip,10,"auto").Stop=="gap","branch refuses timeline gaps");
 roundtrip.Frames[59].Window=null;
 Check(Branch.Run(roundtrip,1,"auto").Stop=="missing-map","branch refuses missing map");
 if(args.Length==2 && args[0]=="--example") {
    System.IO.File.WriteAllBytes(args[1],tape.ToArray());
    return;
 }
}
{
 var history=new ReplayHistory();
 var m=player;
 trained.Apply(ref m);
 m.Rays=new(){new(new(-120,-90),Vector2.UnitX,default,4,22)};
 m.Zones=new();
 m.Zones.Add(new TestZone(new(-12,-320,24,340)),new(5,0),40);
 var recordedArc=new BladeArc();
 recordedArc.Record(new(0,-24,65,40),default,1);
 m.Attack=new(new(Style.Blade,65,45,4,Arc:recordedArc),new(55,-20),default,new(12,18),2);
 m.Worm=new(5);
 m.Worm.Add(1,-1,new(240,-20),new(-3,0));
 m.Worm.Add(2,1,new(280,-20),default);
 var hazards=new List<Hazard>{new(new(280,-20),new(-3,0),new(25,32),Boss:true,Npc:2)};
 for(ulong i=0;i<185;i++) {
    if(i==6) {
        m.Zones=null;
        m.Attack=default;
    }
    var f=history.Begin(i,m,new(240,-20),new(-3,0),hazards,200);
    history.ObserveTiles(f,(x,y)=>(byte)(y==0?1:0));
    f.Run(nav,ground);
 }
 var file=history.Capture(184,"test damage=42");
 m.Rays.Clear();
 hazards.Clear();
 history.Begin(185,player,default,default,hazards,158);
 using var replayStream=new System.IO.MemoryStream();
 file.Save(replayStream);
 replayStream.Position=0;
 var restored=ReplayFile.Load(replayStream);
 Check(restored.Frames[0].Cells.Count>0 && restored.Frames[0].Arc.Length==1 &&
    restored.Frames[0].MobilityBefore.HasValue && restored.Frames[0].MobilityAfter.HasValue &&
    restored.Frames[0].Improvements.Count>0,"replay special shapes, swing and plans");
 Check(restored.Frames.Count==180 && restored.Frames[0].Tick==5 && restored.Frames[^1].Tick==184,"replay ring");
 Check(restored.Frames.TrueForAll(f=>f.Threats.Count==1 && f.State.Rays.Count==1 && f.Links.Count==2),"replay snapshots");
 Check(restored.Frames.TrueForAll(f=>{
    var trace=f.Trace;
    var risk=f.Risk;
    return f.Run(nav)==f.Decision && f.Trace==trace && f.Risk==risk;
 }),$"replay decisions, terrain and risk ({replayStream.Length} bytes)");
 Check(history.Capture(400,"gap").Frames.Count==0,"replay excludes stale frames");
 if(args.Length==2 && args[0]=="--fixture") {
    System.IO.File.WriteAllBytes(args[1],replayStream.ToArray());
    return;
 }
}
void Run(string label, Motion m, Vector2 anchor, Hazard h, Func<Move,bool> pass, params Hazard[] extra) {
 List<Hazard> hazards = new(){h};
 hazards.AddRange(extra);
 var result = nav.Choose(ground,m,anchor,h.Boss ? h.Speed : Vector2.Zero,hazards);
 Check(pass(result),label+" "+result);
}
Check(Navigation.Crosses(new(60,0),new(120,0),new(12,23)),"fast crossing");
Check(!Navigation.Crosses(new(60,25),new(120,0),new(12,23)),"fast near miss");
Check(!Navigation.Crosses(new(60,0),new(120,120),new(12,23)),"diagonal near miss");
// The same rectangle must correspond to the damaging part of the animation.
var measured=new BladeArc();
measured.Record(new Rectangle(14,-8,44,20),Vector2.Zero,1,8,16);
var swing=new Attack(Weapon.Sword(30,30,1,16,measured),new(52,0),default,new(4),4);
Check(swing.StrikeAt(new(52,0),9) && !swing.StrikeAt(new(52,0),2),"match blade phase");
Check(swing.StrikeAt(new(-52,0),9),"mirror the timed swing");
Check(!swing.StrikeAt(new(67,0),9),"reject out-of-range swing");
var quick=swing with {Tool=Weapon.Sword(30,30,1,8,measured)};
Check(quick.StrikeAt(new(52,0),5),"scale phase after attack speed change");
var uneven=swing with {Tool=Weapon.Sword(30,30,1,13,measured)};
Check(uneven.StrikeAt(new(52,0),7),"scale the active frame at an uneven speed ratio");
var closeShot=swing with {Center=new(52,-21),Velocity=new(8,0)};
nav.Choose(ground,player with {Attack=closeShot},closeShot.Center,closeShot.Velocity,new());
Check(!nav.InReach,"do not swing at a target leaving before contact");
for(int side=-1;side<=1;side+=2) {
    var approach=swing with {Center=new(83*side,-21),Velocity=new(-4*side,0)};
    nav.Choose(ground,player with {Attack=approach},approach.Center,approach.Velocity,new());
    Check(nav.InReach && Math.Sign(nav.StrikeAim.X)==side && Math.Abs(nav.StrikeAim.X)<58,
        "intercept approaching target "+side);
}
var cliff=new FlightMap();
Motion low=player with {Grounded=false,Center=new(0,-670),Velocity=new(0,2),WingCapacity=100,
    WingTime=5,FallProtected=true,HalfWidth=10,DashSpeed=0,NoBoss=true};
var belowBoss=new Hazard(new(0,-56),default,new(70,62),true);
nav.Choose(cliff,low,belowBoss.Center,default,new(){belowBoss with {LandingOnly=true}});
Check(nav.Landing.HasValue && Math.Abs(nav.Landing.Value.X)>80,"allow for temporarily harmless boss on the landing site");
var early=nav.Choose(cliff,low,belowBoss.Center,default,new(){belowBoss});
Check(early.Direction!=0 && nav.Landing.HasValue && Math.Abs(nav.Landing.Value.X)>80,
    "plan landing beyond tick 52 before flight expires "+nav.Landing);
for(int sign=-1;sign<=1;sign+=2) {
    cliff.BadSide=sign;
    Motion state=low;
    bool safe=true;
    for (int t=0;t<110 && !state.Grounded;t++) {
        Move a=nav.Choose(cliff,state,belowBoss.Center,default,new(){belowBoss});
        Advance(ref state,a,cliff);
        if (Navigation.Crosses(state.Center-belowBoss.Center,state.Velocity,belowBoss.HalfBox) ||
            cliff.Lava(state.Center)) { safe=false; break; }
    }
    Check(safe && state.Grounded && sign*state.Center.X<-70,"land away from boss and lava "+sign+" "+state.Center);
}
cliff.BadSide=0;
var recharge=low with {Center=new(0,-305),HookSpeed=14};
var refill=nav.Choose(cliff,recharge,default,default,new());
Check(refill.Emergency.ResetFlight && refill.Emergency.Kind==Rescue.Hook,"use a safe hook before wings expire");
Check(!nav.Choose(cliff,recharge with {WingTime=60},default,default,new()).Emergency.ResetFlight,"save hook with ample flight");
Check(!nav.Choose(cliff,recharge with {Center=new(0,-75)},default,default,new()).Emergency.ResetFlight,"skip refill near floor");
Check(!nav.Choose(cliff,recharge with {HookSpeed=0},default,default,new()).Emergency.ResetFlight,"no reset without equipped hook");
Check(!nav.Choose(cliff,recharge,default,default,new(){new(new(0,-342),default,new(35,25),true)}).Emergency.ResetFlight,
    "reject hook pulling into a boss");
var forced=player with {Grounded=false,Center=new(0,-205),Velocity=default,Shield=true,NoBoss=true};
var curtain=new Hazard(new(43,-205),new(-27,0),new(19,56),Passable:true);
var blind=nav.Choose(ground,forced with {Shield=false},default,default,new(){curtain});
Check(!nav.CollisionFree,"ordinary dash cannot phase through a volley");
foreach(float rate in new[]{14.5f,16.9f,23.3f}) {
    Move go=nav.Choose(ground,forced with {DashSpeed=rate},default,default,new(){curtain});
    Check(go.Dash && nav.CollisionFree,"shield crosses shot at dash speed "+rate);
}
nav.Choose(ground,forced,default,default,new(){curtain with {Boss=true}});
Check(!nav.CollisionFree,"shield never phases through contact damage");
nav.Choose(ground,forced,default,default,new(){curtain with {Passable=false}});
Check(!nav.CollisionFree,"shield never phases through an excluded attack");
nav.Choose(ground,forced with {DashSpeed=0,Passing=1,PassDirection=1,Velocity=new(15,0),Dashing=true},default,default,new(){curtain});
Check(!nav.CollisionFree,"reject crossing that outlasts shield window");
for(int side=-1;side<=1;side+=2) {
    var angled=new Hazard(new(side*350,-310),new(-side*17,14),new(44,48),true);
    Check(Simulate(player,angled,40),"diagonal charge "+side);
}

// Timed shield windows, changing hitboxes and repeated emissions.
var heldShield=forced with {Dashing=true,DashSpeed=0,Velocity=new(14,0),PassDirection=1,Passing=5};
nav.Choose(ground,heldShield,default,default,new(){curtain});
Check(nav.CollisionFree,"pass remains active while braking input opposes the dash");
nav.Choose(ground,heldShield with {PassDirection=-1},default,default,new(){curtain});
Check(!nav.CollisionFree,"never count passage after a rebound");
var timed=nav.Choose(ground,forced with {DashReadyIn=3},default,default,new(){curtain});
Check(!timed.Dash && !nav.CollisionFree,"no imaginary protection during cooldown");
var later=curtain with {Center=new(138,-205)};
var prepare=nav.Choose(ground,forced with {DashReadyIn=3},default,default,new(){later});
Check(!prepare.Dash && nav.CollisionFree,"prepare a crossing after cooldown");
var wingless=forced with {DashSpeed=0,Shield=false};
var lowFlame=new Hazard(new(120,-166),new(-20,0),new(15,26),Updates:3);
nav.Choose(ground,wingless,default,default,new(){lowFlame});
Check(nav.CollisionFree,"narrow shot initially clears route");
nav.Choose(ground,wingless,default,default,new(){lowFlame with {Growth=new(new Vector2(3))}});
Check(!nav.CollisionFree,"recognize expanding hitbox before it reaches the player");
var sizeTrack=new Footprint();
sizeTrack.Read(30,10,new(9,9));
var expansion=sizeTrack.Read(31,10,new(10,12));
Check(expansion.Extra(4)==new Vector2(4,12),"predict separate changes on each axis");
Check(sizeTrack.Read(32,11,new(38)).Extra(3)==default,"forget growth on a reused slot");
Check(sizeTrack.Read(35,11,new(43)).Extra(2)==default,"forget growth after skipped samples");
var mature=new Expansion(default,48,3);
Check(mature.Extra(4)==new Vector2(5) && mature.Extra(7).X<0,"Calamity peak and fade within lifetime");
var widened=curtain with {Growth=new(new Vector2(5)),HalfBox=new(55,60)};
Check(!widened.Expanded(1,new(10,21)).Passable,"do not count shield against expanding large area");
var phaseState=wingless with {Velocity=new(15,0),Dashing=true};
var subshot=new Hazard(new(15,-215),new(0,30),new(4,4),Last:1,Updates:3);
nav.Choose(ground,phaseState,default,default,new(){subshot});
Check(!nav.CollisionFree,"test first projectile substep at updated player position");
nav.Choose(ground,phaseState,default,default,new(){subshot with {Updates=1}});
Check(nav.CollisionFree,"single update does not create a phantom substep");
nav.Choose(ground,phaseState,default,default,new(){new(new(15,-205),new(25,0),new(4,4),Boss:true,Last:1)});
Check(!nav.CollisionFree,"contact tested before NPC advances");
var stream=new StreamTracker();
var future=new List<Hazard>();
for(int sign=-1;sign<=1;sign+=2) {
    stream.Clear();
    for(uint i=0;i<=6;i++) {
        stream.Begin(i);
        if(i%3==0) {
            float angle=sign*.04f*i;
            Vector2 velocity=new Vector2(MathF.Cos(angle),MathF.Sin(angle))*23;
            stream.Observe(7401,2,new(120+i*2,40+i),new(default,velocity,new(13,24),Last:22));
        }
        future.Clear();
        stream.Predict(future);
        if(i<6) Check(future.Count==0,"wait for repeated emissions "+i+" "+sign);
    }
    Check(future.Count==6 && future[0].Wait==2 && future[0].Center==new Vector2(138,49) &&
        Math.Abs(future[0].Speed.Y-sign*23*MathF.Sin(.36f))<.01f,"moving and turning emitter "+sign);
    stream.Learn(7401,2,new(1,3));
    future.Clear();
    stream.Predict(future);
    Check(future[0].Growth.Extra(2)==new Vector2(2,6),"infer growth from earlier shots "+sign);
    for(uint i=7;i<=11;i++) stream.Begin(i);
    future.Clear();
    stream.Predict(future);
    Check(future.Count==0,"stop prediction after a burst ends "+sign);
}
stream.Clear();
for(uint i=0;i<3;i++) {
    stream.Begin(i);
    for(int k=0;k<4;k++) stream.Observe(400,(int)i,new(0,-21),curtain);
}
future.Clear();
stream.Predict(future);
Check(future.Count==0,"do not combine simultaneous fans from different enemies");
for(int side=-1;side<=1;side+=2) {
    stream.Clear();
    for(uint t=0;t<=4;t++) {
        stream.Begin(t);
        if(t%2==0) stream.Observe(7654,7,new(side*190,-21),new(default,new(-side*22,0),new(14,26),Last:20));
    }
    future.Clear();
    stream.Predict(future);
    var step=nav.Choose(ground,player with {NoBoss=true,DashSpeed=0},default,default,future);
    Check(step.Jump && nav.CollisionFree,"leave a predicted stream before the next shot "+side);
    future.Add(new(new(0,-66),default,new(100,21),Last:22));
    step=nav.Choose(ground,player with {NoBoss=true,DashSpeed=0},default,default,future);
    Check(!step.Jump && nav.CollisionFree,"real danger outweighs estimated stream "+side);
}

stream.Clear();
var aimedFlame=new Hazard(default,new(21,0),new(24,35),Last:23,Updates:3);
for(uint t=0;t<=6;t++) {
    stream.Begin(t);
    if(t%3==0) stream.Observe(t%6==0 ? 1181 : 1076,39,new(-220,0),aimedFlame,Vector2.Zero);
    if (t==3) {
        future.Clear();
        stream.Predict(future);
        Check(future.Count==1 && future[0].Projected,"prepare for one more shot after a tightly aimed pair");
    }
}
future.Clear();
stream.Predict(future,Vector2.Zero,new(0,8));
Check(future.Count==6 && future[0].Wait==2 && future[0].Speed.Y>1 && future[0].Speed.X>20,
    "alternating aimed flames follow player movement at launch");
stream.Clear();
for(uint t=0;t<3;t++) {
    stream.Begin(t);
    stream.Observe((int)t,39,default,aimedFlame with {HalfBox=new(24+t*12,35)});
}
future.Clear();
stream.Predict(future);
Check(future.Count==0,"do not merge different attacks with incompatible widths");
stream.Clear();
for(uint t=0;t<3;t++) {
    stream.Begin(t);
    stream.Observe((int)t,-1,default,aimedFlame);
}
future.Clear();
stream.Predict(future);
Check(future.Count==0,"unattributed mixed shots do not create an aimed stream");

// Re-aim after every three ticks, alternate two growing shots, and test all
// three substeps against the actual player position. No forecast from a
// future launch is fed to the pilot. The boss itself stays outside the lane.
int Sweeps(bool predict) {
    int clear=0, ready=0;
    for (int scenario=0;scenario<40;scenario++) {
        int sign=scenario%2==0 ? 1 : -1;
        Motion m=player with {Center=new(0,-240),Grounded=false,NoBoss=true,
            Shield=true,WingTime=80,WingCapacity=80,FallProtected=true,Velocity=new(0,scenario%5-2)};
        var trackStream=new StreamTracker();
        var measured=new List<Hazard>();
        var live=new List<(Vector2 pos,Vector2 speed,int age)>();
        int cooldown=scenario%4<2 ? 0 : 16;
        bool hit=false;
        for (int t=0;t<80 && !hit;t++) {
            measured.Clear();
            trackStream.Begin((uint)t);
            foreach (var (p,v,age) in live) {
                int pad=Expansion.Padding(age);
                var observed=new Hazard(p,v,new(15+pad,26+pad),Last:(72-age)/3,Passable:true,
                    Growth:new(default,age,3),Updates:3);
                measured.Add(observed);
                if (age==3) trackStream.Observe(t%6==1 ? 1181 : 1076,10,p-v,observed,m.Center);
            }
            if (predict) trackStream.Predict(measured,m.Center,m.Velocity);
            m.DashReadyIn=cooldown;
            m.DashSpeed=m.Dashing || cooldown>16 ? 0 : 14.5f;
            Move move=nav.Choose(ground,m,default,default,measured);
            if (move.Dash) {
                m.Passing=Motion.PassTicks;
                m.PassDirection=move.Direction;
                cooldown=30;
            } else if (cooldown>0 && !m.Dashing) cooldown--;
            Advance(ref m,move,ground);
            bool passing=m.Passing>0 && m.Dashing && m.Velocity.X*m.PassDirection>=8;
            m.Passing=passing ? m.Passing-1 : 0;
            if(t%3==0) {
                Vector2 muzzle=new(sign*(220+(scenario/2%5)*35-t*.65f),-360+scenario/10*75+t*.6f);
                Vector2 speed=Vector2.Normalize(m.Center-muzzle)*(18+scenario%7);
                live.Add((muzzle,speed,0));
            }
            for(int j=live.Count-1;j>=0;j--) {
                var (pos,speed,age)=live[j];
                for(int update=0;update<3 && age<70;update++) {
                    pos+=speed/3;
                    age++;
                    int radius=age<=60 ? 13+age*24/60 : 5+32*(70-age)/10;
                    Vector2 diff=pos-m.Center;
                    if (!passing && Math.Abs(diff.X)<10+radius && Math.Abs(diff.Y)<21+radius)
                        hit=true;
                }
                if(age>=70) live.RemoveAt(j);
                else live[j]=(pos,speed,age);
            }
        }
        if(!hit) {
            clear++;
            if (scenario%4<2) ready++;
        }
    }
    if (predict) Check(ready==20,$"Aimed streams by starting dash state: ready {ready}/20, on cooldown {clear-ready}/20");
    return clear;
}
int measuredOnly=Sweeps(false), predictedSweeps=Sweeps(true);
Check(predictedSweeps>=32 && predictedSweeps>=measuredOnly,$"Aimed expanding streams with forecast: {predictedSweeps}/40, measured shots only: {measuredOnly}/40");

var eye = new Hazard(new(0,-190),new(0,15),new(65,76),true);
Run("eye dive",player,eye.Center,eye,r=>r.Dash);
Run("dash unavailable",player with{DashSpeed=0},eye.Center,eye,r=>!r.Dash && r.Direction!=0 && !r.Jump);
Run("fast shot",player,new(500,-21),new(new(0,-180),new(0,24),new(14,25)),r=>r.Dash);
Run("passing shot",player,new(510,-21),new(new(100,-21),new(20,0),new(14,25)),r=>!r.Dash&&!r.Jump);
var king = new Hazard(new(-45,-60),new(0,0),new(121,81),true,true,true);
Run("king jump lane",player with{Grounded=false,Center=new(0,-219),Velocity=new(0,3)},king.Center,king,r=>r.Direction==1&&r.Dash);
Run("ground projectile",player with {DashSpeed=0},new(-500,-21),new(new(200,-16),new(-15,0),new(14,25)),r=>r.Jump);
Run("extra jump above shot",player with {DashSpeed=0,Grounded=false,Center=new(0,-65),Velocity=new(0,3),ExtraJump=true},new(-500,-21),new(new(180,-35),new(-15,0),new(14,25)),r=>r.Jump);
ground.Edge = 50;
Run("dash away from pit",player,eye.Center,eye,r=>r.Dash&&r.Direction==-1);
Run("brake before pit",player with{Velocity=new(4,0)},new(-250,-21),new(new(-250,-21),new(0,0),new(45,45),true),r=>r.Direction<=0&&!r.Dash);
ground.Edge = 9999;
ground.Wall = -62;
Run("dash away from wall",player,eye.Center,eye,r=>r.Dash&&r.Direction==1);
ground.Wall=-9999;
Run("avoid minion",player,eye.Center,eye,r=>r.Dash&&r.Direction==1,new Hazard(new(-95,-21),new(0,0),new(25,32)));
Run("pit recovery",player with{Center=new(90,75),Floor=new(0,0),DashSpeed=0},new(650,-21),new(new(650,-21),new(0,0),new(45,45),true),r=>r.Jump && r.Direction==-1);
var shrinking = new Hazard(new(510,-65),new(0,0),new(115,80),true,true,true);
Run("teleport wind-up",player with{TeleportTicks=75,TeleportOrigin=player.Center,Velocity=new(-3,0)},
    shrinking.Center,shrinking,r=>r.Direction==-1 && !r.Dash);
Run("clear landing on platform",player with {Grounded=false,Center=new(0,-96),Velocity=new(0,5)},
    new(510,-21),new(new(510,-21),new(0,0),new(50,50),true),r=>!r.Jump&&!r.Dash);
// Closed-loop tests. Advance an idealized player and hazard on a flat surface.
// This tests repeated decisions, including the cooldown after a single dash.
bool Simulate(Motion m, Hazard h, int ticks, params Hazard[] extra) {
 var hazards = new List<Hazard>{h};
 var traces = new Trajectory[extra.Length+1];
 var perceived = new List<Hazard>();
 hazards.AddRange(extra);
 for (int t=0;t<ticks;t++) {
   Vector2 anchor=h.Boss ? h.Center : new Vector2(510,-21);
   perceived.Clear();
   for(int j=0;j<hazards.Count;j++) {
     var shot=hazards[j];
     if(shot.Turn>0) {
       Vector2 accel=traces[j].Observe((ulong)t,j,shot.Center,shot.Speed,m.Center);
       shot=shot with {Accel=accel,Turn=traces[j].Turn};
     }
     perceived.Add(shot);
   }
   var action = nav.Choose(ground,m,anchor,h.Boss ? h.Speed : Vector2.Zero,perceived);
   if(action.Dash) {
     m.Velocity.X=action.Direction*m.DashSpeed;
     m.DashSpeed=0;
     m.Dashing=true;
   } else if(m.Dashing && Math.Abs(m.Velocity.X)>m.Speed) {
     m.Velocity.X*=Math.Abs(m.Velocity.X)>12 ? .985f : .94f;
   } else {
     m.Dashing=false;
     float accel=action.Direction==0 ? m.Brake : m.Acceleration+(action.Direction*m.Velocity.X<0 ? m.Brake : 0);
     m.Velocity.X+=Math.Clamp(action.Direction*m.Speed-m.Velocity.X,-accel,accel);
   }
   if(action.Jump && m.Grounded) m.Hold=m.JumpLength;
   if(!action.Jump) m.Hold=0;
   if(m.Hold>0){ m.Velocity.Y=-m.JumpSpeed; m.Hold--; }
   else m.Velocity.Y=Math.Min(m.MaxFall,m.Velocity.Y+m.Gravity);
   Vector2 step=ground.Clip(m.Center,m.Velocity);
   m.Center+=step;
   m.Grounded=m.Center.Y == -21 && m.Center.X<ground.Edge;
   if(m.Grounded) {m.Floor=new(m.Center.X,0);m.Velocity.Y=0;}
   m.LastDirection=action.Direction;
   if(m.Center.Y>0) return false;
   for(int j=0;j<hazards.Count;j++) {
     var hazard=hazards[j];
     if(hazard.King) hazard=hazard with {Speed=new(hazard.Speed.X,Math.Min(14,hazard.Speed.Y+.3f))};
     if(hazard.Turn>0) {
       // Independent reference: steer by the wrapped difference in headings.
       Vector2 d=m.Center-step-hazard.Center;
       float heading=MathF.Atan2(hazard.Speed.Y,hazard.Speed.X);
       float arc=MathHelper.WrapAngle(MathF.Atan2(d.Y,d.X)-heading);
       float angle=heading+Math.Clamp(arc,-hazard.Turn,hazard.Turn);
       hazard=hazard with {Speed=new Vector2(MathF.Cos(angle),MathF.Sin(angle))*hazard.Speed.Length()};
     }
     hazard=hazard with {Center=hazard.Center+hazard.Speed};
     if(Navigation.Crosses(m.Center-hazard.Center,step-hazard.Speed,hazard.HalfBox)) return false;
     hazards[j]=hazard;
   }
   h=hazards[0];
 }
 return true;
}
Check(Simulate(player,eye,45),"45 ticks of eye dive");
Check(Simulate(player,new Hazard(new(0,-205),new(0,27),new(16,25)),35),"35 ticks of fast shot");
ground.Edge=50;
Check(Simulate(player with {Velocity=new(4,0)},new Hazard(new(-250,-21),new(0,0),new(45,45),true),120),"120 ticks near pit");
// A target moving across the line of fire and one coming straight toward us.
Vector2 lead=Navigation.Intercept(Vector2.Zero,new(300,0),new(0,10),20);
Check(Math.Abs(lead.Y-173.205f)<.01f && lead.X==300,"crossing target intercept");
Check(Navigation.Intercept(Vector2.Zero,new(300,0),new(-10,0),20)==new Vector2(200,0),"head-on intercept");
Check(Navigation.Intercept(Vector2.Zero,new(300,0),new(25,0),20)==new Vector2(300,0),"unreachable target fallback");
Check(Navigation.Intercept(Vector2.Zero,new(300,0),new(0,10),0)==new Vector2(300,0),"zero speed fallback");
Move lingering = nav.Choose(ground,player with {NoBoss=true},Vector2.Zero,Vector2.Zero,
    new List<Hazard>{new(new(0,-170),new(0,21),new(15,26))});
Check(lingering.Dash,"avoid lingering shot during phase change");
Trajectory trace = new();
trace.Observe(50,1,new(0,0),new(1,0));
Check(trace.Observe(51,1,new(1.5f,0),new(1.5f,0))==Vector2.Zero,"ignore one change");
Check(trace.Observe(52,1,new(3.5f,0),new(2,0))==new Vector2(.5f,0),"recognize acceleration");
Check(trace.Observe(53,1,new(500,0),new(2.5f,0))==Vector2.Zero,"reset on teleport");
trace.Observe(54,1,new(503,0),new(3,0));
Check(trace.Observe(55,2,new(506.5f,0),new(3.5f,0))==Vector2.Zero,"reset on reused projectile slot");
trace.Observe(56,2,new(510.5f,0),new(4,0));
Check(trace.Observe(58,2,new(515,0),new(4.5f,0))==Vector2.Zero,"reset after skipped update");
// Six sets of 40 scenarios with multiple projectiles, dives and a cliff.
// One dash per attempt when equipped. Stop at first contact, with no grace period.
ground.Edge=9999;
// 0.7: the inferred threat must extend far beyond the small projectile sprite.
var locked=FireRay.FromEye(new(-1700,-21),default,new(4,0),32,true,0,2);
Check(locked.Tracking==0 && locked.ArmedAt==39,"telegraph lock and fire lead");
Check(FireRay.FromEye(default,default,Vector2.UnitX,60,true,0,2).Tracking==28,"aim still follows player");
Check(locked.Clearance(player.Center,default,new(10,21),40)<0,"far end of beam");
Check(locked.Clearance(new(-1810,-21),default,new(10,21),40)>0 &&
    locked.Clearance(new(840,-21),default,new(10,21),40)>0,"beam finite endpoints");
Check(locked.Clearance(new(0,70),new(0,160),new(10,21),40)<0,"crossing beam between ticks");
var activeRay=FireRay.FromEye(new(-450,-100),new(0,1.5f),new(1,0),70,false,50,30);
Check(activeRay.ArmedAt==0 && activeRay.Clearance(player.Center,default,new(10,21),45)<0 &&
    activeRay.Clearance(player.Center,default,new(10,21),1)>0,"eye translates the live laser");
Motion airborne=player with {Ride=0,Grounded=false,Center=new(0,-210),NoBoss=true,DashSpeed=0,
    HalfWidth=10,SlimeReady=true};
var shot7=new Hazard(new(340,-155),new(-20,0),new(14,26));
Move RescueTest(Motion m,Hazard h)=>nav.Choose(ground,m,default,default,new(){h});
Move special=RescueTest(airborne,shot7);
Check(special.Emergency.Kind==Rescue.Slime,"fast fall when trapped "+special.Emergency.Kind);
Check(RescueTest(airborne with {SlimeReady=false},shot7).Emergency.Kind==Rescue.None,"missing mount");
Check(RescueTest(airborne with {ExtraJump=true},shot7).Emergency.Kind==Rescue.None,"save mount when jump works");
ground.Hook=true;
special=RescueTest(airborne with {HookSpeed=14,SlimeReady=false},shot7);
Check(special.Emergency.Kind==Rescue.Hook && special.Emergency.Anchor.Y<-210,"hook above incoming shot "+special.Emergency.Kind);
Check(RescueTest(airborne with {HookSpeed=3,SlimeReady=false},shot7).Emergency.Kind==Rescue.None,"slow hook cannot arrive");
Check(RescueTest(airborne with {HookSpeed=14},shot7 with {Center=new(340,-20)}).Emergency.Kind==Rescue.None,"no gear for near miss");
Check(RescueTest(airborne with {HookSpeed=14},shot7 with {Center=new(680,10)}).Emergency.Kind==Rescue.None,
    "save hook for a distant threat when repositioning is enough");
Check(RescueTest(airborne with {HookSpeed=14,SlimeReady=false},shot7 with {Center=new(340,-193)}).Emergency.Kind==Rescue.Hook,
    "proactive hook for close overhead pass");
ground.Hook=false;
Check(RescueTest(airborne with {HookSpeed=14,SlimeReady=false},shot7).Emergency.Kind==Rescue.None,"no hook without anchor");
ground.Hot=true;
Check(RescueTest(airborne,shot7).Emergency.Kind==Rescue.None,"reject fast fall into lava");
ground.Hot=false;
var sky=Arena.Start(-21,-3000,-5000,false);
var flyer=airborne with {Arena=sky,WingTime=500,NoBoss=false,SlimeReady=false,Velocity=new(0,-6),
    Attack=new(Weapon.Sword(30,30,1,18),new(0,-2100),default,new(40),8)};
float Climb(Motion state) {
    float highest=0;
    for(int i=0;i<230;i++) {
        var action=nav.Choose(ground,state,new(0,-2100),default,new());
        Advance(ref state,action,ground);
        highest=Math.Min(highest,state.Center.Y);
    }
    return highest;
}
float bounded=Climb(flyer),unbounded=Climb(flyer with {Arena=default});
Check(bounded>=sky.Top && unbounded<sky.Top,"flight limit y="+bounded+" without cap y="+unbounded);
Check(Climb(flyer with {Center=new(0,-515),Velocity=new(0,-8)})>=sky.Top,
    "brake a fast climb before the ceiling");
Check(Arena.Start(0,-300,-200,true).Top>=-24,"stay in the Underworld");
for(int side=-1;side<=1;side+=2) {
    var race=player with {Wall=new(-side*260,side,6,810,380),Speed=8};
    var escape=nav.Choose(ground,race,default,default,new());
    Check(escape.Direction==side && escape.Dash,"accelerate away from advancing Wall "+side);
    for (int t=0;t<170;t++) {
        var action=nav.Choose(ground,race,default,default,new());
        Advance(ref race,action,ground);
        race.Wall=race.Wall with {X=race.Wall.X+side*race.Wall.Speed};
    }
    float raceLead=race.Wall.Lead(race.Center.X,0);
    Check(raceLead>=650 && raceLead<=1060,"recover lead "+side+" lead="+raceLead);
}
int beamsPassed=0;
for(int i=0;i<40;i++) {
    int side=i%2==0?1:-1;
    float angle=(i/2-10)*.065f;
    Vector2 dir=new(side*MathF.Cos(angle),MathF.Sin(angle));
    var m=player with {Center=new(0,-140),Velocity=new(side*5,0),Grounded=false,WingTime=300,
        Arena=Arena.Start(-140,-3000,-5000,true),Speed=8,Acceleration=.2f,HalfWidth=10,
        Wall=new(-side*780,side,5,820,380),Rays=new()};
    Vector2 source=m.Center-dir*460,drift=new(side*1.5f,0);
    bool ok=true;
    for(int t=0;t<150;t++) {
        m.Rays.Clear();
        m.Rays.Add(FireRay.FromEye(source,drift,dir,t<32?32-t:152-t,t<32,t-32,t<32?2:30));
        var action=nav.Choose(ground,m,default,default,new());
        Advance(ref m,action,ground);
        source+=drift;
        m.Wall=m.Wall with {X=m.Wall.X+side*5};
        Vector2 delta=m.Center-source;
        float across=Math.Abs(delta.X*dir.Y-delta.Y*dir.X);
        float along=Vector2.Dot(delta,dir);
        if (m.Wall.Lead(m.Center.X,0)<84 || m.Center.Y<m.Arena.Top-5 ||
            (t>=39 && along>=30 && along<=2350 && across<=12+10*Math.Abs(dir.Y)+21*Math.Abs(dir.X))) {
            ok=false;
            Console.WriteLine($"ray contact {i} at {t} y={m.Center.Y},lead={m.Wall.Lead(m.Center.X,0)}");
            break;
        }
    }
    if(ok)beamsPassed++;
}
Check(beamsPassed==40,$"Wall and moving laser: {beamsPassed}/40");
// 0.8. Test the attack geometry separately from the AI which renders it.
var preview=FireRay.Crystal(new(-300,-21),0,0,40);
Check(preview.Tracking==0 && preview.ArmedAt==25 && preview.LastTick==45 &&
    preview.Clearance(player.Center,default,new(10,21),25)<0,"locked crystal prediction");
Check(FireRay.Crystal(default,0,0,28).Tracking==12,"crystal before aim lock");
var spin=new FireRay(new(-440,-21),Vector2.UnitX,default,0,60,Spin:.025f);
Check(spin.Clearance(new(0,219),default,new(10,21),20)<=0 &&
    spin.Clearance(new(0,219),default,new(10,21),1)>0,"sweeping ray");
BeamTrace recorded=new();
recorded.Read(1,10,default,Vector2.UnitX);
var rotation=recorded.Read(2,10,new(2,4),new(.9998f,.02f));
Check(rotation.Drift==new Vector2(2,4) && rotation.Turn>.019f && recorded.Read(3,11,default,Vector2.UnitX)==default,
    "estimate spin and forget reused beam slot");
var zones=new ShapeMap();
zones.Add(new TestZone(new(-12,-320,24,340)),new(5,0),40);
Check(zones.Check(new(100,-72),default,new(10,21),20)==2 &&
    zones.Check(new(100,-72),default,new(10,21),1)==0 &&
    zones.Check(new(200,-72),default,new(10,21),41)==0,"moving nonstandard collision region and expiry");
zones.Reset();
zones.Add(new TestZone(new(-20,-400,40,400)),default,50);
var fromZone=nav.Choose(ground,player with {NoBoss=true,Zones=zones},default,default,new());
Check(fromZone.Dash && fromZone.Direction!=0,"exit occupied damage region without standing still");
var proactive=RescueTest(airborne,shot7 with {Center=new(340,-193)});
Check(proactive.Emergency.Kind==Rescue.Slime,"slime improves a near miss "+proactive.Emergency.Kind);
Check(RescueTest(airborne with {HookSpeed=14},shot7 with {Center=new(1080,10)}).Emergency.Kind==Rescue.None,
    "no gear spent for threat outside planning window");
for(int side=-1;side<=1;side+=2) {
    var field=new List<FireRay>();
    for(int sign=-1;sign<=1;sign+=2)
        field.Add(new(new(0,-640),new(0,sign),default,0,290,Radius:135,Length:0,Growth:180,Limit:5000));
    var start=player with {Center=new(side*52,-21),Rays=field,NoBoss=true};
    var leave=nav.Choose(ground,start,default,default,new());
    Check(leave.Direction==side && leave.Dash,"escape growing central column "+side);
    var crossing=new List<FireRay>();
    for(int k=0;k<4;k++) {
        float a=k*MathHelper.PiOver4+.28f;
        Vector2 d=new(MathF.Cos(a),MathF.Sin(a));
        crossing.Add(new(player.Center-d*360,d,default,22,43,Radius:10,Length:2600));
    }
    var mover=player with {Rays=crossing,WingTime=160,Velocity=new(side*3,0),NoBoss=true};
    bool survived=true;
    for(int t=1;t<=43;t++) {
        var move=nav.Choose(ground,mover,default,default,new());
        Advance(ref mover,move,ground);
        for(int k=0;k<4;k++){
            FireRay r=crossing[k];
            if(t>=22 && r.Clearance(mover.Center,mover.Velocity,new(10,21),1)<=0) survived=false;
            crossing[k]=r with {ArmedAt=r.ArmedAt-1,LastTick=r.LastTick-1};
        }
    }
    Check(survived,"crossing crystal beams from four directions "+side);
    var incomingBody=new Hazard(new(side*270,-21),new(-side*18,0),new(50,59),true,Npc:30);
    var close=player with {Attack=new(Weapon.Sword(60,60,1,18),incomingBody.Center,incomingBody.Speed,new(40,38),30)};
    var action=nav.Choose(ground,close,incomingBody.Center,incomingBody.Speed,new(){incomingBody});
    Check(!nav.SafeToStart && (action.Jump || action.Direction==-side),"retreat before a melee target charges "+side);
}
var delayedBlade=new Hazard(new(760,-21),new(-64,0),new(26,33),Wait:9,Last:60);
var ignoreLate=nav.Choose(ground,player with {NoBoss=true},default,default,new(){delayedBlade with {Last=6}});
Check(!ignoreLate.Dash && !ignoreLate.Jump,"expired blade cannot hit");
int charges8=0;
for (int i=0;i<40;i++) {
    int side=i%2==0 ? -1 : 1;
    int phase=i/2;
    var charge=new Hazard(new(side*(300+phase*9),-21-phase%4*6),new(-side*(10+phase%6),0),new(45,47),true,Npc:30);
    if (Simulate(player,charge,55)) charges8++;
}
Check(charges8==40,$"Head-on contact avoidance: {charges8}/40");
int Trial(int group, bool verbose=false) {
 int clear=0;
 for (int i=0;i<40;i++) {
   int dir = i%2 == 0 ? 1 : -1;
   int timing = i/2;
   Motion state = player with {DashSpeed=group is 0 or 3 or 4 ? 0 : 14.5f, Velocity=new(dir*(timing%5-2),0)};
   Hazard Shot(int ticks, float height, int side, float speed) =>
     new(new(ticks*speed*side, -height), new(-speed*side,0),new(16,27));
   Hazard Drop(int ticks, float x, float speed,bool boss) =>
     new(new(x,-21-speed*ticks),new(0,speed),boss?new(65,76):new(17,29),boss);
   Hazard[] sequence = group switch {
     0 => new[]{ Shot(7+timing%8,69+timing%4*6,dir,16),Shot(16+timing%7,22,-dir,17) },
     1 => new[]{ Drop(12+timing%6,dir*10,18,false),Shot(12+timing%10,25,dir,15), Shot(18+timing%9,75,-dir,16) },
     2 => new[]{ Drop(12+timing%8,dir*(timing%4*20-25),16,true),Drop(20+timing/2,-dir*170,15,false), Shot(18+timing%8,18,-dir,15) },
     3 => new[]{ Shot(9+timing%7,74,dir,16),Shot(21+timing%7,23,-dir,16),Shot(40+timing%6,24,dir,16) },
     4 => new[]{ Shot(12+timing%6,90,dir,18), Shot(20+timing%8,19,dir,14), Drop(29+timing%8,dir*15,18,false) },
     _ => new[]{ Drop(14+timing%5,-20,16,true),Shot(23+timing%8,22,1,16),Shot(32+timing%8,74,-1,16) }
   };
   ground.Edge=group==5 ? 100+timing*8 : 9999;
   bool ok=Simulate(state,sequence[0],60,sequence[1..]);
   if(ok) clear++;
   else if(verbose) Console.WriteLine($"contact group {group} case {i}");
 }
 return clear;
}
ground.Edge=9999;
for(int group=0;group<6;group++) {
 int completed=Trial(group);
 Check(completed==40,$"Sequence {group}: {completed}/40");
}
// Deterministic volleys with unknown solvability. Count successes, not assertions
// that every arbitrary wall of projectiles has a safe route.
int Barrage(int count,Weapon weapon=default) {
 var random=new Random(713);
 int survived=0;
 for(int i=0;i<count;i++) {
   Motion m=player with {Velocity=new(random.Next(-5,6),0),DashSpeed=i%2==0 ? 14.5f : 0};
   var volley = new Hazard[6];
   for(int j=0;j<volley.Length;j++) {
     float time=random.Next(8,54);
     Vector2 crossing=new(random.Next(-45,46),-random.Next(8,113));
     Vector2 speed=j%3==2 ? new(random.Next(-5,6),random.Next(10,23)) :
        new((j%2==0 ? 1 : -1)*random.Next(9,21),random.Next(-4,5));
     volley[j]=new(crossing-time*speed,speed,new(15,26));
   }
   if(weapon.Kind!=Style.None) {
     m.Attack=Focus(weapon,(i%4<2 ? -1 : 1)*350);
     Array.Resize(ref volley,7);
     volley[6]=Body(m.Attack);
   }
   if(Simulate(m,volley[0],65,volley[1..])) survived++;
 }
 return survived;
}
ground.Edge=9999;
int score=Barrage(300);
Check(score>=278,$"Barrage: {score}/300");
// BossPilot 0.5. Mirrored arenas rule out a fixed preferred direction.
Trajectory tracking=new();
Vector2 aim=new(170,130);
tracking.Observe(1,34,new(0,0),new(10,0),aim);
tracking.Observe(2,34,new(10,0),new(9.99f,.4f),aim);
Check(tracking.Turn==0,"no homing lock on one bend");
tracking.Observe(3,34,new(19.99f,.4f),new(9.97f,.8f),aim);
Check(tracking.Turn>.035f && tracking.Turn<.05f,"infer pursuit");
tracking.Observe(4,35,new(29.96f,1.2f),new(9.93f,1.2f),aim);
Check(tracking.Turn==0,"forget pursuit on slot reuse");
tracking.Observe(5,5,new(0,0),new(9,0),aim);
tracking.Observe(6,5,new(9,0),new(9,.3f),aim);
tracking.Observe(7,5,new(18,.3f),new(9,.6f),aim);
Check(tracking.Turn==0,"gravity alone does not imply tracking");
var guided=new Hazard(new(-240,-145),new(11,1),new(14,25),Turn:.035f);
var up=Navigation.Pursue(guided,new(0,-300));
var down=Navigation.Pursue(guided,new(0,0));
Check(up.Speed.Y<guided.Speed.Y && down.Speed.Y>guided.Speed.Y &&
 Math.Abs(up.Speed.Length()-guided.Speed.Length())<.001f,"steer toward alternative player positions");
for (int sign=-1;sign<=1;sign+=2) {
 var below=new Hazard(new(175*sign,265),new(-7*sign,-17),new(220,114),true,true,true);
 Run("king rising through platform",player,below.Center,below,r=>r.Direction==-sign && r.Dash);
 var overhead=below with {Center=new(145*sign,-285),Speed=new(-4*sign,13)};
 Run("king descending",player,overhead.Center,overhead,r=>r.Direction==-sign && r.Dash);
 Check(Simulate(player,below,52),"evade rising king for 52 ticks "+sign);
 Check(Simulate(player,overhead,52),"evade descending king for 52 ticks "+sign);
 var cloud=new List<Hazard>();
 for(int k=0;k<8;k++) cloud.Add(new(new(sign*(245+k*12),-55-8*k),Vector2.Zero,new(14,25)));
 Move route=nav.Choose(ground,player with {NoBoss=true},Vector2.Zero,Vector2.Zero,cloud);
 Check(route.Direction==-sign && !route.Dash,"prefer clear sector "+route);
 Check(Simulate(player,guided with {Center=new(sign*240,-145),Speed=new(-sign*11,1)},54),
    "avoid curving projectile "+sign);
}
int curved=0,contacts=0;
for(int i=0;i<40;i++) {
 int side=i%2==0 ? 1 : -1, phase=i/2;
 var incoming=guided with {Center=new(side*(230+phase*6),-155-phase*2),Speed=new(-side*11,phase%3),Turn=.03f+.002f*(phase%6)};
 if(Simulate(player,incoming,55)) curved++;
 var body=new Hazard(new(side*(160+phase*7),270+phase*4),new(-side*(6+phase%4),-17-phase%3),new(220,114),true,true,true);
 if(Simulate(player,body,52)) contacts++;
}
Check(curved==40,$"Tracking turns: {curved}/40");
Check(contacts==40,$"King Slime crossing: {contacts}/40");
ground.Lower=240;
var wall=new Hazard(new(-290,-65),new(14,0),new(44,95),true);
Run("descend to the safe lower platform",player with {DashSpeed=0},wall.Center,wall,
    r=>r.Drop && r.Landing==240 && !r.Jump);
ground.UnsafeBelow=true;
Run("reject unsafe lower platform",player with {DashSpeed=0},wall.Center,wall,r=>!r.Drop);
ground.UnsafeBelow=false;
ground.Lower=0;
Run("no drop over abyss",player with {DashSpeed=0},wall.Center,wall,r=>!r.Drop);
ground.Wall=-36;
var runway=nav.Choose(ground,player with {NoBoss=true},Vector2.Zero,Vector2.Zero,new());
Check(runway.Direction==1,"prefer unobstructed runway "+runway);
ground.Wall=-9999;
// 0.6. Compare the actual paths chosen for the same target with different weapons.
var shortBlade=Weapon.Sword(23,23,1,20);
var largeBlade=Weapon.Sword(62,62,1.2f,24);
var minishark=Weapon.Projectile(Style.Shot,12,600,1,true);
var whip=Weapon.LimitedRange(Style.Whip,220,30);
var yoyo=Weapon.LimitedRange(Style.Yoyo,305,20);
var magic=Weapon.Projectile(Style.Magic,8,20,3,false);
Check(shortBlade.Preferred<largeBlade.Preferred && largeBlade.Preferred<whip.Preferred &&
    whip.Preferred<yoyo.Preferred && yoyo.Preferred<minishark.Preferred,"weapon distance order");
Check(magic.Reach==160 && magic.Speed==24 && magic.Preferred<160,"projectile updates affect speed, not range");
var arc=new BladeArc();
arc.Record(new Rectangle(-65,-4,52,16),Vector2.Zero,-1);
arc.Record(new Rectangle(2,-65,22,38),Vector2.Zero,1);
Check(arc.Reach==65 && arc.Covers(new(-60,0),new(3)) && arc.Covers(new(9,-57),new(4)) &&
    !arc.Covers(new(58,-58),new(3)),"mirror a swing without filling empty corners");
Check(Weapon.Sword(20,20,1,12,arc).Reach==65,"learned sword hitbox");
Check(Attack.Edge(new(65,0),new(45,65))==20,"range uses the hitbox edge");
var track=new BodyMotion();
track.Read(1,30,new(0,0),default,true);
Check(track.Read(2,30,new(12,4),default,true)==new Vector2(12,4),"track a worm segment with zero reported velocity");
Check(track.Read(3,30,new(412,4),default,true)==default,"reject teleport for body speed");
Check(track.Read(4,31,new(416,4),default,true)==default,"discard stale NPC slot");

Attack Focus(Weapon w,float x,int index=10) => new(w,new(x,-21),default,new(38,33),index,Family:10);
Hazard Body(Attack a) => new(a.Center,a.Velocity,a.Half+new Vector2(10,21),true,Npc:a.Npc,Family:a.Family);
void Advance(ref Motion m,Move action,ITerrain map) {
    if(action.Dash) {
        m.Velocity.X=action.Direction*m.DashSpeed;
        m.DashSpeed=0;
        m.Dashing=true;
    } else if(m.Dashing && Math.Abs(m.Velocity.X)>m.Speed) {
        m.Velocity.X*=Math.Abs(m.Velocity.X)>12 ? .985f : .94f;
    } else {
        m.Dashing=false;
        float rate=action.Direction==0 ? m.Brake : m.Acceleration+(action.Direction*m.Velocity.X<0 ? m.Brake : 0);
        m.Velocity.X+=Math.Clamp(action.Direction*m.Speed-m.Velocity.X,-rate,rate);
    }
    if(action.Jump && m.Grounded) m.Hold=m.JumpLength;
    if(!action.Jump) m.Hold=0;
    if(m.Hold>0){m.Velocity.Y=-m.JumpSpeed;m.Hold--;}
    else if(action.Jump && m.WingTime>0){m.Velocity.Y=Math.Max(-8,m.Velocity.Y-(m.Velocity.Y>0?1.2f:.55f));m.WingTime--;}
    else m.Velocity.Y=Math.Min(m.MaxFall,m.Velocity.Y+m.Gravity);
    Vector2 step=map.Clip(m.Center,m.Velocity);
    m.Grounded=step.Y<m.Velocity.Y && m.Velocity.Y>0;
    m.Velocity=step;
    m.Center+=step;
    if(m.Grounded){m.Floor=new(m.Center.X,m.Center.Y+21);m.Velocity.Y=0;}
    m.LastDirection=action.Direction;
}
float Approach(Weapon w,int sign,bool neighbors=false) {
    Motion m=player with {Attack=Focus(w,sign*355)};
    var hazards=new List<Hazard>{Body(m.Attack)};
    if (neighbors) for(int j=-1;j<=1;j+=2)
        hazards.Add(Body(m.Attack) with {Center=m.Attack.Center+new Vector2(0,j*64),Npc=10+j});
    int windows=0;
    for(int i=0;i<190;i++) {
        Move move=nav.Choose(ground,m,m.Attack.Center,default,hazards);
        if(nav.SafeToStart && nav.InReach && m.Attack.Reaches(m.Attack.Center-m.Center)) windows++;
        Advance(ref m,move,ground);
        foreach(var h in hazards)
            if(Navigation.Crosses(m.Center-h.Center,m.Velocity,h.HalfBox)) return -1;
    }
    float gap=Attack.Edge(m.Center-m.Attack.Center,m.Attack.Half);
    Check(windows>=20 && gap>=17 && gap<=w.Reach && Math.Abs(gap-w.Preferred)<20,
        $"reach {w.Kind} {w.Reach:F0} from {sign}, neighbors={neighbors}, gap {gap:F0}, attack ticks {windows}");
    return gap;
}
for (int sign=-1;sign<=1;sign+=2) {
    float near=Approach(shortBlade,sign);
    float far=Approach(largeBlade,sign);
    float shot=Approach(minishark,sign);
    Check(near>=0 && near<far && far<shot,"no contact on approach "+sign);
    Approach(whip,sign);
    Approach(yoyo,sign);
    Approach(magic,sign);
    Approach(shortBlade,sign,true);
    var attack=Focus(shortBlade,sign*76);
    var duel=player with {Attack=attack};
    var incoming=new Hazard(new(0,-185),new(0,24),new(15,28));
    var avoid=nav.Choose(ground,duel,attack.Center,default,new(){Body(attack),incoming});
    Check(avoid.Dash && avoid.Direction==-sign && !nav.SafeToStart,"abandon sword swing for falling shot "+sign);
    var moving=attack with {Velocity=new(-sign*13,0),Center=new(sign*120,-21)};
    avoid=nav.Choose(ground,duel with {Attack=moving},moving.Center,moving.Velocity,new(){Body(moving)});
    Check(!nav.SafeToStart && (avoid.Jump || avoid.Direction==-sign),"evade charging target "+sign+" "+avoid);
    var blocked=new Tree(sign);
    var route=new EscapePlanner();
    var trapped=player with {Attack=Focus(shortBlade,-sign*170)};
    bool escaped=false;
    for (int i=0;i<110;i++) {
        trapped.Escape=route.Update(blocked,trapped);
        var move=nav.Choose(blocked,trapped,trapped.Attack.Center,default,new());
        Advance(ref trapped,move,blocked);
        if(trapped.Center.X*sign>180) {escaped=true;break;}
    }
    Check(escaped,"leave canopy away from trunk "+sign+" x="+trapped.Center.X);
    route.Reset();
    Escape path=route.Update(blocked,player);
    Check(path.Active && path.Side==sign,"detect roof and trunk "+sign);
    var high=new Tree(sign) {Landing=480};
    Check(!new EscapePlanner().Update(high,player).Active,"reject unprotected fall "+sign);
    Check(new EscapePlanner().Update(high,player with {FallProtected=true}).Side==sign,
        "allow lower landing with wings "+sign);
    var spike=new Hazard(new(sign*45,-160),new(0,14),new(15,25));
    var dodge=nav.Choose(blocked,player with {Escape=path,NoBoss=true},default,default,new(){spike});
    Check(!dodge.Dash,"no blind dash into shot while escaping "+sign);
}
// A vertical moving chain approaching the sword hand, with a crossing shot.
int coils=0,following=0;
for (int i=0;i<40;i++) {
    int sign=i%2==0 ? -1 : 1;
    int phase=i/2;
    var a=Focus(shortBlade,sign*92);
    var m=player with {Attack=a};
    var segment=new Hazard(new(-sign*(210+phase*6),-21),new(sign*(10+phase%5),0),
        new(34,45),true,Npc:12,Family:10);
    var next=segment with {Center=segment.Center-new Vector2(sign*58,0),Npc=13};
    var shot=new Hazard(new(sign*370,-(16+phase%5)),new(-sign*11,0),new(16,27));
    if(Simulate(m,segment,55,next,shot,Body(a))) coils++;
    var tracker=guided with {Center=new(sign*(235+phase*4),-145-phase),Speed=new(-sign*11,phase%3)};
    if(Simulate(m,tracker,55,Body(a))) following++;
}
Check(coils==40,$"Melee against two moving segments and shot: {coils}/40");
Check(following==40,$"Melee and homing: {following}/40");
int swordShots=Barrage(300,shortBlade);
int gunShots=Barrage(300,minishark);
Check(swordShots>=278,$"Blade and barrage: {swordShots}/300");
Check(gunShots>=278,$"Gun and barrage: {gunShots}/300");
class Terrain : ITerrain {
 public bool Hook,Hot;
 public bool HookPoint(Vector2 from,Vector2 direction,out Vector2 anchor) {
    anchor=from+new Vector2(0,-108);
    return Hook && direction.Y<-.99f;
 }
 public bool Lava(Vector2 pos)=>Hot && pos.Y>-62;
 public bool Open(Vector2 center)=>center.X>Wall && center.Y<=-21;
 public bool Sight(Vector2 from,Vector2 to)=>true;
 public float Edge=9999,Wall=-9999;
 public bool Support(float x,float feet,int depth) => x<Edge;
 public bool UnsafeBelow;
 public bool Clear(float x,float feet) => x>Wall && (!UnsafeBelow || feet<100);
 public float Lower;
 public bool TryDrop(Vector2 center,out float landing) {
   landing=Lower;
   return Lower>0 && center.Y==-21;
 }
 public Vector2 Clip(Vector2 center,Vector2 v,bool through=false) {
   if(center.X+v.X<Wall)v.X=Wall-center.X;
   if(Lower>0 && center.Y<=Lower-21 && center.Y+v.Y>Lower-21)v.Y=Lower-21-center.Y;
   if(!through && center.X+v.X<Edge && center.Y<=-21 && center.Y+v.Y>-21)v.Y=-21-center.Y;
   return v;
 }
}
class Tree : ITerrain {
    readonly int side;
    public Tree(int opening) => side=opening;
    public int Landing;
    public bool Support(float x,float feet,int depth) {
        float ground=side*x>=146 ? Landing : 0;
        return feet<=ground && feet+depth>=ground;
    }
    public bool Open(Vector2 c)=>side*c.X>=-19 && (side*c.X>=146 || c.Y>=-48) && c.Y<=-21;
    public bool Clear(float x,float feet)=>Open(new(x,feet-53));
    public bool Sight(Vector2 from,Vector2 to)=>false;
    public bool TryDrop(Vector2 center,out float landing){landing=0;return false;}
    public Vector2 Clip(Vector2 c,Vector2 v,bool through=false) {
        if(side*(c.X+v.X)<-19)v.X=-19*side-c.X;
        if(c.Y+v.Y>-21)v.Y=-21-c.Y;
        if(side*(c.X+v.X)<146 && c.Y+v.Y < -48) v.Y=-48-c.Y;
        return v;
    }
}

class TestZone : IShape {
    readonly Rectangle area;
    public TestZone(Rectangle a)=>area=a;
    public bool Hits(Rectangle r)=>r.Intersects(area);
}

class FlightMap : ITerrain {
    public int BadSide;
    public bool HookPoint(Vector2 from,Vector2 direction,out Vector2 anchor) {
        anchor=from-new Vector2(0,112);
        return direction.Y<-.99f;
    }
    public bool Lava(Vector2 c)=>c.Y>-70 && c.X*BadSide>40;
    public bool Support(float x,float feet,int depth)=>feet<=.1f && feet+depth>=0;
    public bool Clear(float x,float feet)=>!Lava(new(x,feet-21));
    public bool Open(Vector2 c)=>c.Y<=-21 && !Lava(c);
    public bool Sight(Vector2 from,Vector2 to)=>true;
    public bool TryDrop(Vector2 c,out float y){ y=0;return false; }
    public Vector2 Clip(Vector2 c,Vector2 v,bool through=false)=>new(v.X,Math.Min(v.Y,-21-c.Y));
}
