using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Coordinates are in pixels, velocities in pixels per game tick.
internal interface ITerrain {
    Vector2 Clip(Vector2 center, Vector2 velocity, bool through = false);
    bool TryDrop(Vector2 center, out float landing);
    bool Open(Vector2 center);
    bool Sight(Vector2 from,Vector2 to);
    bool Clear(float x, float feet);
    bool Support(float x, float feet, int depth);
    bool HookPoint(Vector2 from,Vector2 aim,out Vector2 anchor) { anchor=default; return false; }
    bool Lava(Vector2 center) => false;
}

internal struct Motion {
    public Route? Previous;
    public Tuning Learned;
    public int DashAge;
    public int Recharge => Learned?.HasDash==true && Learned.Recharge>0 ? Learned.Recharge : 60;
    public float HookReach=>Learned?.HookRange>0?Math.Clamp(Learned.HookRange-8,48,480):232;
    public float TurnBrake {
        get {
            float rate=Learned==null?0:Grounded?Learned.Reverse:Learned.AirReverse;
            return rate>0?rate:Acceleration+Brake;
        }
    }
    public float Burn=>Learned?.Burn>0?Learned.Burn:1;
    public float Ascend(float vy) {
        float limit=Learned?.Climb>0?Learned.Climb:8;
        float rate=vy>0?(Learned?.PullUp>0?Learned.PullUp:1.2f):(Learned?.Lift>0?Learned.Lift:.55f);
        return Math.Max(-limit,vy-rate);
    }
    public LiftSource Lift;
    public bool Mounted,DashAfterCooldown;
    public bool Hover=>Mounted && Lift==LiftSource.HoverMount && WingTime>0;
    public int JumpCapacity,JumpsLeft,NextJump;
    public int AirJumps=>Math.Max(JumpsLeft,ExtraJump?1:0);
    public int AirHold=>NextJump>0?NextJump:Math.Max(4,JumpLength/2);
    public Attack Attack;
    public Vitals Health;
    public WallRun Wall;
    public Arena Arena;
    public List<FireRay> Rays;
    [System.Text.Json.Serialization.JsonIgnore] public ShapeMap Zones;
    [System.Text.Json.Serialization.JsonIgnore] public WormTrail Worm;
    public float HalfWidth, HookSpeed, WingCapacity;
    public bool PlanLanding => !Grounded && WingCapacity>0 && WingTime<=Math.Min(48*Burn,WingCapacity*.55f);
    public const int PassTicks=6;
    public int Passing, PassDirection, DashReadyIn;
    public bool Shield, SlimeReady;
    public int Ride;
    public Escape Escape;
    public Vector2 Center, Velocity, Floor, TeleportOrigin, ViewSize;
    public int TeleportTicks;
    public float HalfHeight, Gravity, MaxFall, Speed, Acceleration, Brake, JumpSpeed, WingTime, DashSpeed;
    public int Hold, JumpLength, LastDirection;
    public bool Grounded, ExtraJump, HasFloor, Dashing, NoBoss, FallProtected;
    public int EscapeDepth => FallProtected ? 704 : 320;
}

internal readonly record struct Plan(Move Move,int Hold,int Delay,int Turn,int DashAfter,bool Brake,float Risk,int Impact,Chain Sequence=default);
internal readonly record struct Move(int Direction, bool Jump, bool Dash, bool Drop = false, float Landing = 0, Maneuver Emergency=default,bool Descend=false);
internal readonly record struct Hazard(Vector2 Center, Vector2 Speed, Vector2 HalfBox,
    bool Boss = false, bool Slime = false, bool King = false, Vector2 Accel = default,
    bool Contact = false, float Turn = 0, int Npc = -1, int Family = -1, int Wait=0, int Last=int.MaxValue,bool Passable=false,bool LandingOnly=false,
    Expansion Growth=default,int Updates=1,bool Projected=false,ShotMotion Model=default,float Confidence=0,Harm Hit=default) {
    // Older BPR files have no confidence field.
    public float Reliability => !Projected || Confidence<=0 ? 1 : Math.Min(1,Confidence);
    public bool Body => Boss || Slime || Contact;
    public Hazard Expanded(int tick,Vector2 playerHalf) {
        if (Growth==default) return this;
        var size=HalfBox+Growth.Extra(tick-Wait);
        return this with {HalfBox=size,Passable=Passable && size.X<=48+playerHalf.X && size.Y<=48+playerHalf.Y};
    }
}

// Discard stale samples, teleports and abrupt changes of state. Use only
// acceleration that persists across consecutive game updates.
internal struct Trajectory {
    ulong frame;
    int identity;
    Vector2 pos, vel, change;
    bool valid;
    float lastTurn;
    int lockTicks;
    public float Turn { get; private set; }
    public Vector2 Observe(ulong tick,int id,Vector2 center,Vector2 speed,Vector2? target=null) {
        bool continuous = valid && tick == frame+1 && id == identity &&
                          Vector2.DistanceSquared(pos+vel,center) <= 144;
        Vector2 delta = speed - vel;
        Vector2 result = Vector2.Zero;
        if (continuous && delta.LengthSquared() <= 1.44f && Vector2.Dot(delta,change) > 0 &&
            Vector2.DistanceSquared(delta,change) < .09f) result = (delta+change)*.5f;
        // Repeated rotation in the direction of the player is evidence of
        // pursuit. A ricochet, stale slot or teleport invalidates the lock.
        float rotation = 0;
        bool falling = Math.Abs(delta.X)<.0001f && Math.Abs(change.X)<.0001f &&
            delta.Y > .01f && Math.Abs(delta.Y-change.Y)<.0001f;
        if (continuous && target.HasValue && !falling && vel.LengthSquared() > 1 && speed.LengthSquared() > 1) {
            Vector2 toward = target.Value - pos;
            float cross = vel.X*speed.Y - vel.Y*speed.X;
            float aim = vel.X*toward.Y - vel.Y*toward.X;
            float angle = MathF.Atan2(cross,Vector2.Dot(vel,speed));
            if (Math.Abs(angle) > .002f && Math.Abs(angle) < .32f && cross*aim > 0 &&
                Math.Abs(vel.Length()-speed.Length()) < .65f)
                rotation = angle;
            if (Math.Abs(angle) > .32f || cross*aim < 0 && Math.Abs(angle) > .02f) lockTicks = 0;
        } else lockTicks = 0;
        if (rotation*lastTurn > 0) {
            Turn = Math.Min(.22f,(Math.Abs(rotation)+Math.Abs(lastTurn))*.55f);
            lockTicks = 8;
        } else if (lockTicks > 0) lockTicks--;
        else Turn = 0;
        lastTurn = rotation;
        change = continuous ? delta : Vector2.Zero;
        pos = center;
        vel = speed;
        frame = tick;
        identity = id;
        valid = true;
        return result;
    }
}

internal sealed class Navigation {
    internal const int Emergency=18, Horizon=60, PositionHorizon=180;
    readonly RiskMap map=new();
    readonly BeamSearch beam=new();
    public Confinement Surroundings {get;private set;}
    public int ExpandedNodes {get;private set;}
    public Chain ChosenChain {get;private set;}
    // At 60 updates per second, collision checks dominate the first 0.3 s.
    // Beyond one second only positioning and landing estimates remain.
    internal static float Weight(int t) => t<=Emergency ? 1.1f-.01f*t :
        t<=Horizon ? .92f-.72f*(t-Emergency)/(Horizon-Emergency) :
        .2f*(PositionHorizon+12-t)/(PositionHorizon+12-Horizon);
    internal const int DescentHorizon=112;
    int forecastTicks;
    Vector2? touchdown;
    public Vector2? Landing { get; private set; }
    const float HitCost = 10000000;
    static float ImpactCost(int t) => (t<=Emergency?2:1)*HitCost+230000*Weight(t);
    static readonly int[] brakeTimes = { 3, 10, 20, 32 };
    static readonly int[] delays = { 5, 11, 18, 25, 32 };
    // Reuse buffers. Predict each enemy once, including the short ballistic arc of slimes.
    readonly List<Hazard>[] paths = new List<Hazard>[DescentHorizon + 1];

    readonly List<RayFrame>[] beams=new List<RayFrame>[DescentHorizon+1];
    public Navigation() {
        for(int t=1;t<=DescentHorizon;t++) beams[t]=new();
        for (int t = 1; t <= DescentHorizon; t++) paths[t] = new();
        for (int t = 1; t < pursuit.Length; t++) pursuit[t] = new();
    }

    readonly List<Hazard> seekers = new();
    readonly List<Hazard>[] pursuit = new List<Hazard>[Emergency+1];
    Hazard[] simulated = Array.Empty<Hazard>();
    Vector2 radius;
    Attack attack;
    Vitals health;
    Injury injury;
    bool protectedExit;
    public Injury Expected { get; private set; }
    public Spacing Range { get; private set; }
    public bool UsedImmunity { get; private set; }
    float FirstImpact(int tick,ref bool firstHit) {
        if(!firstHit) return 0;
        firstHit=false;
        return health.Life>0 ? HitCost+230000*Weight(tick) : ImpactCost(tick);
    }
    float Impact(int tick,Harm harm,ref bool firstHit) =>
        FirstImpact(tick,ref firstHit)+injury.Add(health,harm,tick);
    float Protected(int t) {
        protectedExit=danger=true;
        // Crossing to safety is allowed, lingering and attacking are not rewarded.
        return 90*Weight(t);
    }
    public bool SafeToStart { get; private set; }
    public bool CollisionFree { get; private set; }
    public bool InReach { get; private set; }
    public Vector2 StrikeAim { get; private set; }
    Vector2 strike;
    int timing;
    bool danger, window, evading, urgentMotion;
    int impact,closestTick,exposed;
    float clearance;
    void Margin(float distance,int tick) {
        if (tick>34) distance+=(tick-34)*2;
        if (distance>=clearance) return;
        clearance=distance;
        closestTick=tick;
    }
    static readonly int[] landingSides={-1,1};
    static readonly int[] angles={-90,-60,-120,-30,-150,0,180,30,150,60,120,90};
    static Vector2 Half(Motion m)=>new(m.HalfWidth>0 ? m.HalfWidth : 10,m.HalfHeight);

    internal static Hazard Pursue(Hazard h, Vector2 target) {
        Vector2 to = target - h.Center, v = h.Speed;
        float cross = v.X*to.Y - v.Y*to.X, dot = Vector2.Dot(v,to);
        if (to.LengthSquared() > .01f) {
            float turn = Math.Clamp(MathF.Atan2(cross,dot),-h.Turn,h.Turn);
            float c = MathF.Cos(turn), s = MathF.Sin(turn);
            v = new Vector2(c*v.X - s*v.Y,s*v.X + c*v.Y);
        }
        return h with { Center=h.Center+v, Speed=v };
    }

    void Forecast(Motion m, List<Hazard> hazards) {
        for (int t=1;t<=forecastTicks;t++) {
            paths[t].Clear();
            beams[t].Clear();
            if (m.Rays!=null) foreach(var ray in m.Rays)
                if (t<=ray.LastTick && t>=ray.ArmedAt-28) beams[t].Add(ray.Frame(t));
        }
        for (int t=1;t<pursuit.Length;t++) pursuit[t].Clear();
        seekers.Clear();
        // Smooth local density in world pixels. Scale the neighborhood to the
        // visible arena but never exclude a fast incoming off-screen threat.
        radius = new(Math.Clamp(m.ViewSize.X*.18f,250,450),Math.Clamp(m.ViewSize.Y*.24f,180,320));
        foreach (Hazard h in hazards) {
            if (h.LandingOnly && !m.PlanLanding) continue;
            Vector2 pos = h.Center, speed = h.Speed;
            if (h.Turn > 0) seekers.Add(h);
            Hazard predicted = h;
            bool follows=h.Body && m.Worm!=null && m.Worm.Follows(h.Npc);
            ShotMotion model=h.Model;
            Vector2 instant=speed,previous=pos;
            for (int t = 1; t <= PositionHorizon; t++) {
                if (t<=h.Wait) continue;
                if (t>h.Last) break;
                if (h.Turn > 0) {
                    // Shared estimate for the map. Direct checks follow each candidate.
                    predicted = Pursue(predicted,m.Center+m.Velocity*Math.Min(12,t-1));
                    if(t%RiskMap.Interval==0 || t==h.Last) {
                        map.Add(t,predicted.Expanded(t,Half(m)),previous);
                        previous=predicted.Center;
                    }
                    if (t < pursuit.Length) {
                        pursuit[t].Add(predicted.Expanded(t,Half(m)));
                    }
                    // Some attacks stop homing abruptly. Also check the
                    // tangent for the first part of the maneuver.
                    if (t > 22) continue;
                }
                if (follows) speed=m.Worm.Step(h.Npc,t);
                else if (model.Integrates) speed=model.Advance(ref instant,h.Updates);
                else if (!h.Slime && h.Turn == 0 && t <= 10) speed += h.Accel * ((11-t)/10f);
                // The player's floor need not be the slime's floor. Keep
                // descending across platforms, and retain a possible landing
                // in the player's lane below as a second prediction.
                if (h.Slime && h.Speed.Y != 0) speed.Y = Math.Min(14,speed.Y+.3f);
                pos += speed;
                bool sample=h.Turn==0 && (t%RiskMap.Interval==0 || t==h.Last);
                if(t>forecastTicks && !sample) continue;
                Hazard frame=h.Expanded(t,Half(m)) with {Center=pos,Speed=speed};
                if (follows) frame=frame with {HalfBox=frame.HalfBox+new Vector2(Math.Min(14,2+t*.6f))};
                else if (h.Body && speed.LengthSquared()>900)
                    frame=frame with {HalfBox=frame.HalfBox+new Vector2(Math.Min(34,t*1.6f))};
                if(sample) {
                    map.Add(t,frame,previous);
                    previous=pos;
                }
                if(t>forecastTicks) continue;
                if (Math.Abs(pos.X - m.Center.X) > radius.X + frame.HalfBox.X + Math.Abs(speed.X) +
                    t * Math.Max(m.DashSpeed,Math.Max(18,Math.Abs(m.Velocity.X)))) continue;
                if (h.Slime && m.HasFloor && speed.Y > 0) {
                    float ground = m.Floor.Y - (h.HalfBox.Y - m.HalfHeight);
                    if (h.Center.Y <= ground && pos.Y > ground)
                        paths[t].Add(h with { Center = new(pos.X,ground), Speed = new(speed.X,0) });
                }
                float verticalReach = Math.Max(Math.Abs(m.Velocity.Y), Math.Max(m.MaxFall,Math.Max(m.JumpSpeed,10)));
                if (Math.Abs(pos.Y - m.Center.Y) > Math.Max(340,radius.Y) + frame.HalfBox.Y + Math.Abs(speed.Y) +
                    t * verticalReach) continue;
                paths[t].Add(frame);
            }
        }
        if (simulated.Length < seekers.Count) Array.Resize(ref simulated,seekers.Count*2);
    }

    // Solve |target + velocity*t - muzzle| = speed*t. Limit extrapolation
    // because a boss can change direction before a distant shot arrives.
    internal static Vector2 Intercept(Vector2 muzzle,Vector2 target,Vector2 velocity,float speed) {
        if (speed <= 1) return target;
        Vector2 r = target - muzzle;
        float a = speed*speed - velocity.LengthSquared();
        float dot = Vector2.Dot(r,velocity);
        float d = dot*dot + a*r.LengthSquared();
        if (d < 0) return target;
        float denom = MathF.Sqrt(d) - dot;
        if (denom <= .001f) return target;
        return target + velocity * Math.Min(36f,r.LengthSquared()/denom);
    }

    // The relative segment runs from end-step to end. Test simultaneous overlap
    // on both axes so a fast shot cannot skip the player between samples.
    internal static bool Crosses(Vector2 end, Vector2 step, Vector2 box) {
        float enter = 0, leave = 1;
        return Axis(end.X,step.X,box.X,ref enter,ref leave) &&
               Axis(end.Y,step.Y,box.Y,ref enter,ref leave);
    }

    static bool Axis(float end, float step, float half, ref float enter, ref float leave) {
        if (Math.Abs(step) < .0001f) return Math.Abs(end) <= half;
        float a = (end - half) / step, b = (end + half) / step;
        enter = Math.Max(enter,Math.Min(a,b));
        leave = Math.Min(leave,Math.Max(a,b));
        return enter <= leave;
    }

    public Reserve CurrentReserve { get; private set; }
    public Reserve EndReserve { get; private set; }
    public int LowestReserve { get; private set; }
    Reserve after;
    int lowest;
    public Route? NextRoute { get; private set; }
    public bool KeptRoute { get; private set; }
    public bool SavedInput { get; private set; }
    public float ChosenRisk { get; private set; }
    public Move Choose(ITerrain terrain, Motion m, Vector2 boss, Vector2 bossSpeed,
                       List<Hazard> hazards,List<Plan> improvements=null) {
        NextRoute=null;
        KeptRoute=SavedInput=false;
        Plan selected=default;
        bool selectedDanger=false;
        health=m.Health;
        Expected=default;
        UsedImmunity=false;
        Range=Spacing.Measure(terrain,m,hazards);
        attack=m.Attack with { Tool=m.Attack.Tool with { Preferred=Range.Preferred } };
        SafeToStart=InReach=false;
        forecastTicks=m.PlanLanding ? DescentHorizon : Horizon;
        Landing=null;
        map.Begin(terrain,m);
        Forecast(m,hazards);
        ExpandedNodes=0;
        Surroundings=Confinement.Scan(terrain,m,hazards,paths[12],paths[24]);
        CurrentReserve=Mobility.Inspect(terrain,m,m.Center,m.Velocity,m.Grounded,m.WingTime,m.AirJumps,0,false,false);
        EndReserve=CurrentReserve;
        LowestReserve=CurrentReserve.Score;
        float best = float.MaxValue;
        Move choice = default;
        int firstImpact=int.MaxValue,nearestTick=0,bestExposure=int.MaxValue;
        float safest=100;
        bool jump = m.Grounded || m.Hold > 0 || m.ExtraJump || m.WingTime > 0;
        // Save a dash for a real threat, including contact with a charging NPC.
        bool urgent = false;
        evading=false;
        for (int t=1;t<=Emergency;t++) {
            if (m.DashSpeed>0 && !urgent)
                urgent=Threatened(m,t,paths[t]) || Threatened(m,t,pursuit[t]);
            if (!evading)
                evading=Interception(paths[t],t) || Interception(pursuit[t],t);
        }

        // A charge can start on any heading and come from a secondary boss or segment.
        bool charge=false;
        for (int t=1;t<=26 && !charge;t++) {
            foreach (var h in paths[t]) {
                if (h.Projected || h.LandingOnly || !h.Body || h.Speed.LengthSquared()<81) continue;
                Vector2 relative=m.Velocity-h.Speed;
                if (!Crosses(m.Center+m.Velocity*t-h.Center,relative,h.HalfBox+new Vector2(16))) continue;
                charge=true;
                evading=true;
                urgent|=m.DashSpeed>0;
                break;
            }
        }
        if (m.Wall.Active && m.DashSpeed>0 && m.Wall.Lead(m.Center.X,0)<m.Wall.Minimum+150 &&
            m.Wall.Sign*m.Velocity.X<m.Wall.Speed+1) urgent=true;
        if (m.Rays!=null) foreach (var ray in m.Rays) {
            for (int t=Math.Max(1,ray.ArmedAt);t<=Math.Min(ray.LastTick,24);t++) {
                if (ray.Clearance(m.Center+m.Velocity*t,m.Velocity,Half(m),t)>56) continue;
                evading=true;
                urgent |= m.DashSpeed>0;
                break;
            }
        }

        if (m.Zones!=null) for (int t=1;t<=Emergency;t++) {
            if (m.Zones.Check(m.Center+m.Velocity*t,m.Velocity,Half(m),t)==0) continue;
            evading=true;
            urgent |= m.DashSpeed>0;
            break;
        }

        bool Interception(List<Hazard> incoming,int t) {
            foreach (var h in incoming) {
                if (h.Projected || h.LandingOnly) continue;
                Vector2 offset=m.Center+m.Velocity*t-h.Center;
                if (Crosses(offset,m.Velocity-h.Speed,h.HalfBox+new Vector2(h.Body?6:10)))
                    return true;
            }
            return false;
        }

        static bool Threatened(Motion m, int t, List<Hazard> threats) {
            foreach (Hazard h in threats) {
                if (h.Projected || h.LandingOnly || m.Health.Timers.Covers(h.Hit.Group,t)) continue;
                Vector2 relative = m.Velocity - h.Speed;
                if (Crosses(m.Center + m.Velocity*t - h.Center,relative,h.HalfBox + new Vector2(h.Body ? 42 : 24))
                    || (h.King && Math.Abs(m.Center.X - h.Center.X) < h.HalfBox.X + 120 &&
                        Math.Abs(m.Center.Y - h.Center.Y) < h.HalfBox.Y + 300)) {
                    return true;
                }
            }
            return false;
        }

        urgentMotion=urgent;
        // Only the first input is executed. Re-plan the rest from the actual
        // velocity and jump availability next tick.
        void Consider(int direction,int hold,bool dash,int delay=0,int turn=0,float? drop=null,int dashAfter=0,bool brake=false,Maneuver special=default,bool recover=false,float tolerance=0,bool continuation=false,Chain sequence=default) {
            if (dash && (m.DashSpeed<=0 || dashAfter<m.DashReadyIn)) return;
            after=CurrentReserve;
            lowest=100;
            injury=default;
            protectedExit=danger=false;
            impact=int.MaxValue;
            exposed=closestTick=0;
            clearance=100;
            window=attack.Active && !attack.Tool.Close && attack.Reaches(attack.Center-m.Center);
            strike=default;
            touchdown=null;
            timing=int.MaxValue;
            // In the final comparison a small improvement may be worth less
            // than a reversal. The alternative still runs the entire forecast.
            float limit=tolerance>0?Math.Min(HitCost,best+tolerance):best;
            bool prefix=sequence.Depth is >0 and <BeamSearch.Depth;
            if(prefix) limit=Math.Min(limit,HitCost);
            float risk=Evaluate(terrain,m,boss,bossSpeed,direction,hold,dash,delay,turn,limit,drop,dashAfter,brake,special,tolerance>0,sequence,prefix);
            if(prefix) {
                if(risk<limit) beam.Keep(sequence,risk);
                return;
            }
            if(risk>=limit) return;
            // Do not exchange an already safe route for a multi-input plan
            // on a marginal positioning gain, especially near a narrow gap.
            if(sequence.Depth>0 && best<HitCost && (risk+90>=best || clearance<Math.Min(20,safest))) return;
            if(tolerance>0) {
                if(danger || impact!=int.MaxValue || exposed!=0 || clearance<Math.Min(48,safest) ||
                    clearance<20 || (InReach && !window) || (Landing.HasValue && !touchdown.HasValue) ||
                    (EndReserve.Support && !after.Support) || (EndReserve.BrakeRoom && !after.BrakeRoom) ||
                    lowest+6<LowestReserve || after.Score+6<EndReserve.Score) return;
                KeptRoute=continuation;
                SavedInput=choice.Dash || choice.Jump && hold<=0;
            }
            if(recover && (!touchdown.HasValue || impact!=int.MaxValue || risk>=HitCost ||
                !after.Support || !after.BrakeRoom)) return;
            if (special.Kind!=Rescue.None) {
                // When already inside a beam, favor a faster exit. Otherwise a
                // proactive maneuver must improve the actual safety margin.
                if (impact!=int.MaxValue && !(firstImpact==1 && exposed<bestExposure) &&
                    !(health.Life>0 && injury.Loss<Expected.Loss && (!injury.Lethal || Expected.Lethal))) return;
                if (special.ResetFlight) {
                    if (impact!=int.MaxValue || clearance<30 || !touchdown.HasValue) return;
                } else if (firstImpact==int.MaxValue && (clearance<safest+7 || best-risk<60)) return;
            }
            UsedImmunity=protectedExit;
            Expected=injury;
            safest=clearance;
            nearestTick=closestTick;
            bestExposure=exposed;
            firstImpact=impact;
            best = risk;
            EndReserve=after;
            LowestReserve=lowest;
            SafeToStart=special.Kind==Rescue.None && !evading && !danger && !dash && !drop.HasValue && risk<HitCost && (!m.Escape.Active || m.Escape.Leaving);
            InReach=window;
            StrikeAim=strike;
            Landing=touchdown;
            choice = new Move(direction,hold > 0 && delay == 0,dash && dashAfter==0,drop.HasValue,drop ?? 0,special,hold<0);
            selectedDanger=danger;
            selected=new(choice,hold,delay,turn,dash?dashAfter:-1,brake,risk,impact,sequence);
            improvements?.Add(selected);
        }
        for (int mode = 0; mode <= (urgent ? 1 : 0); mode++) {
            for (int x = -1; x <= 1; x++) {
                bool dash = mode == 1;
                if (dash && x == 0) continue;
                Consider(x,0,dash);
                if (jump) {
                    Consider(x,5,dash);
                    Consider(x,Horizon,dash);
                }
            }
            // Gravity or terrain can force contact even if extrapolating
            // the current velocity missed it. Always try an immediate escape.
            if(mode==0 && m.DashSpeed>0 && firstImpact<=Emergency)
                urgent=urgentMotion=evading=true;
        }

        // Negative hold is active descent on a hovering mount. It must
        // not trigger a platform drop, a jump, or an automatic dismount.
        if(m.Hover && !m.Grounded)
            for(int side=-1;side<=1;side++) {
                Consider(side,-8,false);
                Consider(side,-Horizon,false);
            }

        // With no attack in sight, still compare a short lift and an early
        // reversal before the last recovery route closes.
        if(!evading && !urgent && !m.Grounded && (!CurrentReserve.BrakeRoom || CurrentReserve.Score<40) &&
            (m.WingCapacity>0 || m.ExtraJump || m.HookSpeed>0 || m.Mounted)) {
            for(int side=-1;side<=1;side++) {
                if(jump) {
                    Consider(side,3,false);
                    Consider(side,10,false);
                }
                if(side!=0) Consider(side,0,false,turn:8,brake:true);
            }
        }

        if (urgent && m.DashReadyIn>0) {
            // Prepare the lane during the last ticks of cooldown. A future
            // dash is never sent until the actual cooldown is zero.
            for (int side=-1;side<=1;side+=2) {
                Consider(side,0,true,dashAfter:m.DashReadyIn);
                if (jump) Consider(side,12,true,dashAfter:m.DashReadyIn);
            }
        }
        // Delay an otherwise premature dash to cover the impact and the
        // trailing edge of a short volley within the six protected ticks.
        if (urgent && m.Shield && (choice.Dash || firstImpact<=16 || safest<20)) {
            for(int wait=1;wait<=9;wait+=2)
                for(int side=-1;side<=1;side+=2) {
                    Consider(side,0,true,dashAfter:wait);
                    if (jump) Consider(side,12,true,dashAfter:wait);
                }
        }
        if (charge && (firstImpact!=int.MaxValue || safest<42)) {
            for (int side=-1;side<=1;side+=2) {
                for (int wait=2;wait<=14;wait+=4) {
                    if (jump) Consider(side,9,false,wait);
                    if (!urgent) continue;
                    Consider(side,0,true,dashAfter:wait);
                    if (jump) Consider(side,16,true,dashAfter:wait);
                }
            }
        }
        if (jump && (evading || m.Rays?.Count>0 || best>=HitCost)) {
            // Intermediate flight lengths allow a player to fit between two streams.
            for (int side=-1;side<=1;side++) {
                Consider(side,12,false);
                Consider(side,20,false);
                Consider(side,30,false);
                Consider(side,12,false,6);
                if (urgent && side!=0) Consider(side,15,true);
            }
        }
        if (m.Grounded && terrain.TryDrop(m.Center,out float landing))
            for (int x=-1;x<=1;x++) Consider(x,0,false,drop:landing);

        // Brake before contact, then change lanes. Short steps also let a
        // sword stop near its tip instead of running past the target.
        if (attack.Active || m.Escape.Active || best>1500) {
            for (int side=-1;side<=1;side+=2) {
                foreach (int stop in brakeTimes) {
                    Consider(side,0,false,turn:stop,brake:true);
                    if (jump) Consider(side,8,false,turn:stop,brake:true);
                    if (best>1500) Consider(side,0,false,turn:stop);
                }
            }
        }
        if(!m.Escape.Active && (m.PlanLanding || !CurrentReserve.BrakeRoom || urgent || m.Hover || UsedImmunity)) {
            var stop=Recovery.Read(terrain,m);
            if(stop.Side!=0) {
                Consider(stop.Side,0,false,turn:stop.BrakeTicks,brake:true);
                if(jump) {
                    Consider(stop.Side,9,false,stop.LiftAfter,stop.BrakeTicks,brake:true);
                    if(stop.Obstacle) Consider(stop.Side,Horizon,false,stop.LiftAfter,stop.BrakeTicks,brake:true);
                }
                if(m.Hover) Consider(stop.Side,-stop.BrakeTicks,false,turn:stop.BrakeTicks,brake:true);
                if(urgent && stop.BrakeTicks<=18 && !stop.Obstacle)
                    Consider(stop.Side,jump?9:0,true,stop.BrakeTicks,stop.BrakeTicks,dashAfter:stop.BrakeTicks);
            }
        }
        // Revalidate the shifted chain from measured motion. Never replay
        // equipment commands or a dash from a previous tick.
        if(m.Previous is Route saved && saved.Sequence is {Depth:BeamSearch.Depth,DashAt:-1,Elapsed:>0 and <=24} tail &&
            !m.Dashing && !m.Hover && m.Ride==0 && !m.Escape.Active &&
            (!tail.Up(tail.Current) || jump))
            Consider(tail.Side(tail.Current),tail.Up(tail.Current)?Horizon:0,false,sequence:tail);

        // A small beam explores linked controls before the expensive timing
        // refinements. Keep the best ordinary plan as a fully scored fallback.
        if(!m.Hover && m.Ride==0 && (firstImpact!=int.MaxValue ||
            Surroundings.Kind!=Trap.None || (evading && hazards.Count>=3 && safest<8))) {
            beam.Start();
            for(int leg=0;leg<BeamSearch.Depth && beam.Count>0;leg++) {
                int start=Chain.Start(leg);
                for(int node=0;node<beam.Count;node++) {
                    var prefixPath=beam[node];
                    bool canDash=urgent && !m.Dashing && m.DashSpeed>0 && prefixPath.DashAt<0 && start>=m.DashReadyIn;
                    for(int side=-1;side<=1;side++)
                    for(int up=0;up<=(jump || leg>0?1:0);up++)
                    for(int burst=0;burst<=(canDash && side!=0?1:0);burst++) {
                        var path=prefixPath.Append(side,up==1,burst==1);
                        ExpandedNodes++;
                        Consider(path.Side(0),path.Up(0)?Horizon:0,path.DashAt>=0,
                            dashAfter:Math.Max(0,path.DashAt),sequence:path);
                    }
                }
                beam.Advance();
            }
        }
        // Search compound moves only near danger. Waiting below a high shot
        // before jumping is useful even when a dash has already started.
        if (best > 900) {
            foreach (int delay in delays) {
                for (int x = -1; x <= 1; x++) {
                    Consider(x,Horizon,false,delay);
                    if (urgent && x != 0) Consider(x,Horizon,true,delay);
                }
                if (best < 900) break;
            }
        }
        if (best >= HitCost) {
            // Tight gaps: refine takeoff timing and consider changing direction.
            for (int x=-1; x<=1; x++) {
                for (int delay=1; delay<=32; delay+=2) {
                    Consider(x,4,false,delay);
                    Consider(x,9,false,delay);
                    Consider(x,Horizon,false,delay);
                    if (urgent && x!=0) Consider(x,Horizon,true,delay);
                }
                if (x==0) continue;
                for(int turn=6; turn<=24; turn+=9) {
                    Consider(x,0,false,0,turn);
                    if (jump) Consider(x,Horizon,false,0,turn);
                    Consider(x,Horizon,false,turn,turn);
                }
            }
        }
        if (best>=HitCost) {
            // Small jumps paired with an early reversal can thread a volley
            // that neither a continuous run nor a long jump can clear.
            for (int side=-1;side<=1;side+=2)
                for (int at=3;at<=24;at+=3) {
                    Consider(side,6,false,0,at);
                    Consider(side,9,false,at,at);
                    Consider(side,5,false,at,at+6);
                    if (urgent) Consider(side,7,true,at);
                }
        }
        // If the entire burst cannot be cleared with one immediate action,
        // try to pass the first shot and dash through a later gap.
        if (best >= HitCost && m.DashSpeed > 0) {
            for (int wait=4; wait<=28 && best>=HitCost; wait+=4)
                for (int side=-1;side<=1;side+=2) {
                    Consider(side,0,true,dashAfter:wait);
                    if (jump) {
                        Consider(side,Horizon,true,dashAfter:wait);
                        Consider(side,7,true,dashAfter:wait);
                    }
                    Consider(side,Horizon,true,wait,dashAfter:wait);
                }
        }
        if (best>=HitCost && jump) {
            for (int delay=0;delay<=16 && best>=HitCost;delay+=2)
                for (int side=-1;side<=1;side++) {
                    Consider(side,2,false,delay);
                    Consider(side,7,false,delay);
                    Consider(side,12,false,delay);
                    if (side!=0 && urgent) {
                        Consider(side,3,true,delay);
                        Consider(side,10,true,delay);
                    }
                }
        }
        // A dash can put us in the second projectile. Vary its start
        // separately from the takeoff and leave room to brake on landing.
        if (best>=HitCost && m.DashSpeed>0 && firstImpact>3) {
            for (int wait=2;wait<Math.Min(24,firstImpact) && best>=HitCost;wait+=3)
                for (int side=-1;side<=1;side+=2) {
                    Consider(side,0,true,dashAfter:wait);
                    if (!jump) continue;
                    Consider(side,4,true,dashAfter:wait);
                    Consider(side,11,true,dashAfter:wait);
                    Consider(side,7,true,wait,dashAfter:wait);
                    Consider(side,Horizon,true,wait/2,dashAfter:wait);
                }
        }
        // Include equipment in close calls even when conventional moves
        // narrowly survive. Do not spend it for DPS, traversal or idle motion.
        if (firstImpact<=34 || safest<26 && nearestTick>0 && nearestTick<=34) {
            int deadline=firstImpact<=34 ? firstImpact : nearestTick;
            if (deadline<=1 && firstImpact==1) deadline=18;
            // Release gear before the next input. Reserve a tick for dismount
            // or detachment. Only currently observed charges may finance a plan.
            void Rejoin(Maneuver gear,int side) {
                int free=gear.Arrival+gear.Duration+1;
                if(free>=Horizon-4) return;
                int brakeAt=side!=0 ? free+5 : 0;
                bool lift=m.AirJumps>0 || m.WingTime>0;
                if(lift) {
                    Consider(side,8,false,free,brakeAt,brake:true,special:gear);
                    if(m.WingTime>8) Consider(side,20,false,free,special:gear);
                }
                if(side!=0 && m.DashSpeed>0 && free>=m.DashReadyIn) {
                    Consider(side,0,true,dashAfter:free,special:gear);
                    if(lift) Consider(side,8,true,free,dashAfter:free,special:gear);
                }
            }
            if (m.SlimeReady && !m.Grounded && m.Velocity.Y>=0)
                for (int side=-1;side<=1;side++) {
                    var ride=new Maneuver(Rescue.Slime,Duration:Math.Min(26,deadline+3));
                    Consider(side,0,false,special:ride);
                    Rejoin(ride,side);
                    Rejoin(ride with {Duration=Math.Max(3,ride.Duration/2)},side);
                }
            if (m.HookSpeed>0) foreach (int angle in angles) {
                float a=angle*MathHelper.Pi/180;
                if (!terrain.HookPoint(m.Center,new(MathF.Cos(a),MathF.Sin(a)),out var anchor)) continue;
                float dist=Vector2.Distance(anchor,m.Center);
                int arrival=(int)Math.Ceiling(dist/m.HookSpeed)+1;
                if (arrival>=deadline || dist<52 || dist>m.HookReach+16) continue;
                int duration=Math.Min(12,Math.Max(3,(int)((dist-24)/11)));
                var hook=new Maneuver(Rescue.Hook,anchor,arrival,duration);
                Consider(0,0,false,special:hook);
                for(int side=-1;side<=1;side++) Rejoin(hook,side);
            }
        }
        // Compare a short, upward latch with the entire unassisted descent.
        // Do not assume a successful refill or spend the newly available flight in the forecast.
        if (m.PlanLanding && m.Lift!=LiftSource.Boots && m.HookSpeed>0 && m.WingTime<=Math.Min(26*m.Burn,m.WingCapacity*.33f) &&
            !m.Dashing && !m.Escape.Active && choice.Emergency.Kind==Rescue.None &&
            (!Landing.HasValue || Landing.Value.Y-m.Center.Y>140 || firstImpact!=int.MaxValue)) {
            foreach (int angle in angles) {
                if (angle>=0) continue;
                float a=angle*MathHelper.Pi/180;
                if (!terrain.HookPoint(m.Center,new(MathF.Cos(a),MathF.Sin(a)),out var anchor)) continue;
                float dist=Vector2.Distance(anchor,m.Center);
                int arrival=(int)Math.Ceiling(dist/m.HookSpeed)+1;
                if (dist<64 || dist>m.HookReach || arrival>16 || anchor.Y>m.Center.Y-40) continue;
                Consider(0,0,false,special:new(Rescue.Hook,anchor,arrival,2,true));
            }
        }
        // Only spend an otherwise idle dash when the ordinary descent has
        // no landing and the simulated dash actually reaches a stable surface.
        if(m.PlanLanding && m.DashSpeed>0 && m.DashReadyIn==0 && !m.Dashing &&
            !Landing.HasValue && !urgent && !evading && !m.Escape.Active &&
            choice.Emergency.Kind==Rescue.None) {
            for(int side=-1;side<=1;side+=2)
                Consider(side,0,true,recover:true);
        }
        // First solve the encounter without inertia. Reconsider only ordinary
        // movement, and never let a previous decision postpone an urgent dodge.
        ChosenChain=selected.Sequence;
        bool calm=ChosenChain.Depth==0 && Surroundings.Kind==Trap.None && best<HitCost && firstImpact==int.MaxValue && !selectedDanger &&
            !evading && !charge && !m.Dashing && !m.PlanLanding && !m.Escape.Active &&
            !m.Wall.Active && m.Ride==0 && m.TeleportTicks==0 &&
            (selected.DashAfter<=0) && !choice.Drop && choice.Emergency.Kind==Rescue.None;
        if(calm && m.Previous is Route prior && prior.Valid(m)) {
            float budget=prior.SwitchCost(m,choice);
            // A new jump, descent or future takeoff must earn its place in
            // the new solution. Only continue inputs that are already held.
            if(budget>0 && (!urgent || choice.Dash) &&
                (prior.Hold<=0 || choice.Jump) && (prior.Hold>=0 || choice.Descend) &&
                prior.Delay==0 && (prior.Side==0 || terrain.Open(m.Center+new Vector2(prior.Side*4,0)))) {
                Consider(prior.Side,prior.Hold,false,turn:prior.Turn,brake:prior.Brake,
                    tolerance:budget,continuation:true);
            }
            // If a turn is useful, try making it without a fresh jump or
            // early dash. Compare against the original winner only once.
            if(!KeptRoute && (choice.Dash || choice.Jump && m.Hold==0 && prior.Hold<=0) &&
                (!urgent || choice.Dash))
                Consider(choice.Direction,0,false,turn:selected.Turn,brake:selected.Brake,
                    tolerance:choice.Dash?160:m.Grounded?65:42);
        }
        if(calm && !selectedDanger && !urgent && best<HitCost)
            NextRoute=Route.Remaining(selected,KeptRoute?m.Previous.Value.Left-1:8);
        if(ChosenChain.Depth>0 && ChosenChain.DashAt<0 && ChosenChain.Elapsed<24 &&
            firstImpact==int.MaxValue && !m.Escape.Active && !m.Dashing) {
            var remaining=ChosenChain with {Elapsed=ChosenChain.Elapsed+1};
            NextRoute=new(remaining.Side(remaining.Current),0,0,0,false,1,remaining);
        }
        ChosenRisk=best;
        CollisionFree=best<HitCost;
        if (!CollisionFree) Landing=null;
        return choice;
    }

    float Evaluate(ITerrain terrain, Motion m, Vector2 boss, Vector2 bossSpeed,
                   int x, int hold, bool dash, int delay, int turn, float best, float? drop, int dashAfter,bool brake,Maneuver special,bool review,Chain sequence,bool prefix) {
        Vector2 pos = m.Center, v = m.Velocity;
        bool onGround=m.Grounded;
        bool slime=special.Kind==Rescue.Slime,hook=special.Kind==Rescue.Hook;
        bool specialMove=hook || slime;
        bool safeLanding=false;
        bool pulling=false;
        if (slime && !terrain.Open(pos-new Vector2(0,20))) return float.MaxValue;
        int jumps=m.AirJumps;
        bool extra = !onGround && m.Hold <= 0 && m.ExtraJump && hold > 0 && delay==0;
        if(extra) jumps--;
        bool spentJump=extra;
        int lift = onGround ? m.JumpLength : extra ? m.AirHold : m.Hold;
        float wings = m.WingTime;
        float restoredFlight=0;
        float cost = (x == m.LastDirection ? 0 : 5) + (dash ? (m.Shield ? 410 : 145) : 0) +
            (hold > 0 ? (extra ? 38 : 9) : 0);

        bool firstHit = true, recovering = m.HasFloor && pos.Y + m.HalfHeight > m.Floor.Y + 48;
        if (specialMove) cost+=hook?270:195;
        if (m.PlanLanding && !special.ResetFlight && m.WingTime<=Math.Min(26*m.Burn,m.WingCapacity*.33f) &&
            !terrain.Support(pos.X,pos.Y+m.HalfHeight,120)) cost+=1800;
        float level = drop ?? m.Floor.Y;
        if (drop.HasValue) cost += 210;
        bool touchedDown = false;
        seekers.CopyTo(simulated);
        bool overGap = false;

        int dashSide=Math.Sign(m.Velocity.X);
        int end=prefix?Chain.Start(sequence.Depth):forecastTicks;
        int leg=sequence.Current+1;
        int dashEnd=dashAfter+(m.Learned?.HasDash==true?m.Learned.DashTicks:12);
        for (int t = 1; t <= end; t++) {
            if(leg<sequence.Depth && t+sequence.Elapsed==Chain.Start(leg)+1) {
                int side=sequence.Side(leg);
                if(side!=x) cost+=5;
                x=side;
                bool up=sequence.Up(leg++);
                if(!up) { lift=0; hold=0; }
                else if(hold==0) {
                    delay=t-1;
                    hold=Horizon;
                    cost+=9;
                }
            }
            if (turn > 0 && t == turn+1) x = brake ? 0 : -x;
            if (delay > 0 && t == delay+1) {
                if (onGround) lift = m.JumpLength;
                else if (jumps>0) {
                    lift=m.AirHold;
                    jumps--;
                    spentJump=true;
                }
                else if (wings > 0) lift = 0;
                else return float.MaxValue;
            }
            bool runningDash = dash && t > dashAfter;
            if(runningDash && t==dashAfter+1) dashSide=x;
            int age=runningDash?t-dashAfter:m.DashAge+t;
            bool known=(runningDash || m.Dashing && m.DashAge>0) && m.Learned?.HasDash==true;
            if(known && age<=m.Learned.DashTicks)
                v.X=dashSide*m.Learned.DashStep(age);
            else if (runningDash && t == dashAfter+1) v.X = x*m.DashSpeed;
            else if (!known && (runningDash || m.Dashing) && Math.Abs(v.X) > m.Speed) {
                v.X *= Math.Abs(v.X) > 12 ? .985f : .94f;
            } else {
                float rate = x == 0 ? m.Brake : x*v.X<0?m.TurnBrake:m.Acceleration;
                v.X += Math.Clamp(x * m.Speed - v.X,-rate,rate);
            }
            int held = t - delay;
            if(m.Hover && !onGround && wings>0) {
                int vertical=held>0 && held<=Math.Abs(hold)?-Math.Sign(hold):0;
                v.Y=Mobility.Hover(v.Y,m.Acceleration,vertical);
                if(m.WingCapacity>0) wings--;
            }
            else if (held > 0 && held <= hold && held <= lift) v.Y = -m.JumpSpeed;
            else if (held > 0 && held <= hold && wings > 0) {
                v.Y=m.Ascend(v.Y);
                wings=Math.Max(0,wings-m.Burn);
            } else v.Y = Math.Min(m.MaxFall,v.Y + m.Gravity);

            if (hook && t>special.Arrival && t<=special.Arrival+special.Duration) {
                Vector2 towards=special.Anchor-pos;
                if (towards.LengthSquared()>28*28) {
                    pulling=true;
                    towards.Normalize();
                    v=towards*11;
                } else v=Vector2.Zero;
            }
            bool fastFall=(slime && t<=special.Duration || t<m.Ride && (held<=0 || hold==0))
                && !safeLanding && !onGround;
            if (fastFall) v.Y*=2;
            bool passing = drop.HasValue && pos.Y < m.Center.Y + 5;
            Vector2 step = terrain.Clip(pos,v,passing || m.Hover && hold<0 && held<=-hold);
            if(review && (terrain.Lava(pos+step) || (t<=8 && Math.Abs(step.X-v.X)>.05f))) return float.MaxValue;
            if (Math.Abs(step.X - v.X) > .05f) {
                if (runningDash && t <= dashAfter+10) return float.MaxValue;
                cost += m.Escape.Active ? 50 : 5;
            }
            if (step.Y > v.Y + .01f) { lift = 0; cost += 12; }
            bool landed = v.Y > 0 && step.Y < v.Y - .001f;
            onGround=landed;
            pos += step;
            v = step;
            if (landed) {
                v.Y=0;
                if((m.WingCapacity>0 || m.JumpCapacity>0) &&
                   !terrain.Lava(pos) && terrain.Clear(pos.X,pos.Y+m.HalfHeight)) {
                    // Keep newly restored flight in reserve until the next
                    // live tick confirms the landing.
                    restoredFlight=Math.Max(0,m.WingCapacity-wings);
                    jumps=m.JumpCapacity;
                }
            }
            else if (fastFall) v.Y*=.5f;
            if(runningDash && t==dashEnd) {
                // The charge is more valuable if its endpoint is boxed in,
                // especially without lift. This is always below a real hit.
                var exit=Mobility.Inspect(terrain,m,pos,v,landed,wings,jumps,t,t-dashAfter<m.Recharge,false);
                float price=(!exit.BrakeRoom?430:0)+(!exit.Headroom?230:0)+Math.Max(0,45-exit.Score)*9;
                if(!m.PlanLanding && !m.Wall.Active) price+=Math.Min(1000,m.Recharge*12);
                cost+=price*Weight(t);
            }
            if(Surroundings.Kind!=Trap.None) cost+=Surroundings.Cost(pos-m.Center,t);
            if (m.Arena.Active) cost+=m.Arena.Pressure(pos.Y,v.Y);
            if (m.Wall.Active) {
                float lead=m.Wall.Lead(pos.X,t);
                cost+=m.Wall.Cost(pos.X,v.X,t);
                if (lead<Math.Min(84,m.Wall.Minimum)) {
                    cost+=Impact(t,default,ref firstHit)+9000;
                }
            }
            if (specialMove || m.Wall.Active || m.PlanLanding) {
                if (terrain.Lava(pos)) {
                    if (specialMove) return float.MaxValue;
                    cost+=Impact(t,new(80,Channel.Lava,Source:int.MinValue),ref firstHit)+5000;
                }
                if (specialMove && landed && !safeLanding) {
                    if (!m.FallProtected && pos.Y-m.Center.Y>320) return float.MaxValue;
                    if (!terrain.Clear(pos.X,pos.Y+m.HalfHeight)) return float.MaxValue;
                    safeLanding=true;
                }
            }
            float feet = pos.Y + m.HalfHeight;
            if (m.PlanLanding && landed && !touchdown.HasValue) {
                if (special.ResetFlight && (cost>=HitCost || !terrain.Clear(pos.X,feet))) return float.MaxValue;
                touchdown=pos;
                end=Math.Min(end,Math.Max(Horizon,t+10));
                // Require room for the entire footprint, with a margin for braking.
                foreach (int side in landingSides) {
                    float at=pos.X+side*(Half(m).X+12);
                    if (!terrain.Support(at,feet,12) || !terrain.Clear(at,feet)) {
                        if (special.ResetFlight) return float.MaxValue;
                        cost+=24000;
                    }
                }
                if (special.ResetFlight && t<=special.Arrival+special.Duration) return float.MaxValue;
            }
            if (drop.HasValue && landed && !touchedDown) {
                if (Math.Abs(feet-level) > 8) return float.MaxValue;
                for (int side=-1;side<=1;side++) {
                    float xLanding = pos.X + 32*side;
                    if (!terrain.Support(xLanding,level,8) || !terrain.Clear(xLanding,level)) return float.MaxValue;
                }
                touchedDown = true;
            }
            if (landed && (t % 7 == 0 || step.Y > .1f || t == Horizon)) {
                if (!terrain.Clear(pos.X,feet)) cost += 8000;
                // Allow braking and reversal in either direction after landing.
                for (int side=-1;side<=1;side+=2) {
                    float ahead = pos.X + side*(48 + Math.Max(0,side*v.X)*8);
                    if (!terrain.Support(ahead,feet,24) || !terrain.Clear(ahead,feet))
                        cost += side*v.X > 0 ? 95 : 40;
                }
            }
            if (drop.HasValue && t == Horizon && !touchedDown) return float.MaxValue;
            if (m.Escape.Active) cost+=m.Escape.Cost(pos);
            if (t%12==0 && !terrain.Open(pos-new Vector2(0,72))) cost+=95;
            if (m.HasFloor) {
                if (landed && Math.Abs(feet - level) <= 48) level = feet;
                if (t % 3 == 0 || landed) {
                    overGap = !terrain.Support(pos.X,level,48);
                    if (runningDash && overGap && t <= dashAfter+18 && !m.PlanLanding && !(m.Wall.Active && m.WingTime>18*m.Burn)) return float.MaxValue;
                }
                // The edge of a branch is also a gap in the old floor. Permit
                // leaving it when a reachable landing is below the exit.
                if (overGap && m.Escape.Active && terrain.Support(pos.X,feet,m.EscapeDepth)) {
                    overGap=false;
                    level=feet;
                    recovering=false;
                }
                if (overGap) cost += feet > level - 18 ? 60 : 4;
                if (feet > level + 48) cost += 100 + (feet - level) * .5f;
                if (recovering) cost += Math.Abs(pos.X - m.Floor.X) * .18f +
                    Math.Max(0,feet - m.Floor.Y) * .25f;
                if (t == Horizon && overGap) cost += 1600;
            }

            float weight = Weight(t);
            // Include the extra height of a newly mounted player.
            Vector2 upright=slime && fastFall ? new Vector2(0,12) : default;
            if (m.Zones!=null) {
                int zone=m.Zones.Check(pos-upright,step,Half(m)+upright,t,upright.Y>0,health,ref injury,out float harm);
                if(zone<0) cost+=Protected(t);
                if (zone>0) {
                    Margin(zone==2 ? 0 : 12,t);
                    if (t<=Emergency) danger=true;
                    if (zone==2 && t<=Horizon) {
                        cost+=FirstImpact(t,ref firstHit)+harm;
                        cost+=4600*weight;
                        exposed++;
                    } else cost+=170*weight;
                }
            }
            if (m.Rays!=null) foreach (var ray in beams[t]) {
                float gap=ray.Clearance(pos-upright,step,Half(m)+upright);
                if (gap>110) continue;
                int until=ray.Until;
                if (until<=0 && ray.Tracking==0 && health.Timers.Covers(ray.Hit.Group,t)) {
                    if(gap<=0) cost+=Protected(t);
                    continue;
                }
                if (until<=0 && ray.Tracking==0) Margin(gap,t);
                if (t<=Horizon && until<=0 && ray.Tracking==0 && gap<=0) {
                    exposed++;
                    cost+=Impact(t,ray.Hit,ref firstHit);
                    cost+=4000*weight;
                }
                float near=Math.Clamp((104-gap)/104f,0,1);
                float pressure=ray.Tracking>0 ? .1f : until<=0 ? 1 : .55f*(1-until/29f);
                cost+=weight*pressure*near*near*630;
                if (t<=Emergency && until<=5 && gap<38) danger=true;
            }
            float density = 0;
            bool sample = t % 16 == 0;
            // The original dash direction survives a reversal of the input, but
            // the shield cannot protect a rebound or an emergency mount.
            bool passingShot=(!specialMove || t>special.Arrival+special.Duration+1) && ((m.Dashing && t<=m.Passing && step.X*m.PassDirection>=8) ||
                (runningDash && m.Shield && t<=dashAfter+Motion.PassTicks && step.X*dashSide>=8));
            foreach (Hazard entry in paths[t]) {
                Hazard h=entry;
                if (passingShot && h.Passable && !h.Body) {
                    if (Crosses(pos-h.Center,step-h.Speed,h.HalfBox)) cost+=240;
                    continue;
                }
                if (m.PlanLanding && h.Body && !h.Projected && (landed || step.Y>0)) {
                    Vector2 sep=pos-h.Center;
                    float dx=Math.Abs(sep.X)-h.HalfBox.X;
                    float dy=-sep.Y-h.HalfBox.Y;
                    // Reserve a lateral escape lane BEFORE the feet reach the boss.
                    if (dx<54 && dy>=-h.HalfBox.Y && dy<200) {
                        if (special.ResetFlight && dx<28 && dy<72) return float.MaxValue;
                        cost+=Math.Min(110,54-dx)*Math.Clamp((200-dy)/120,0,1)*8;
                    }
                }
                if (h.LandingOnly) {
                    if (landed && Crosses(pos-h.Center,step-h.Speed,h.HalfBox+new Vector2(24))) {
                        if (special.ResetFlight) return float.MaxValue;
                        cost+=50000;
                    }
                    continue;
                }
                if (upright.Y>0) h=h with {Center=h.Center+upright,HalfBox=h.HalfBox+upright};
                if (h.Turn == 0) cost += Risk(h,pos,step,t,weight,sample,ref density,ref firstHit);
                else {
                    // A possible loss of lock is less certain than a direct
                    // hit. Do not count the same projectile twice for density.
                    bool spare = false;
                    cost += 2*Risk(h,pos,step,t,weight,false,ref density,ref spare,true);
                }
            }
            for (int i=0;i<seekers.Count;i++) {
                if (t<=seekers[i].Wait || t>seekers[i].Last) continue;
                simulated[i] = Pursue(simulated[i],pos-step);
                Hazard shot=simulated[i].Expanded(t,Half(m));
                if (passingShot && shot.Passable && !shot.Body) {
                    if (Crosses(pos-shot.Center,step-shot.Speed,shot.HalfBox)) cost+=240;
                    continue;
                }
                if (upright.Y>0) shot=shot with {Center=shot.Center+upright,HalfBox=shot.HalfBox+upright};
                cost += Risk(shot,pos,step,t,weight,sample,ref density,ref firstHit);
            }
            if (!firstHit && impact==int.MaxValue) impact=t;
            if (sample) cost += weight*650*density/(4+density);
            // Check the actual endpoint as well as the lanes exposed while
            // recovering. The same map scores walking, takeoff and flight.
            if(cost<best && t%RiskMap.Interval==0) {
                bool rise=landed || lift>0 || jumps>0 || wings>0;
                bool cooling=runningDash ? age<m.Recharge : t<m.DashReadyIn;
                float local=map.At(pos,t,rise,!landed);
                cost+=weight*local*(cooling?270:65);
            }
            if(!prefix && cost<best && t==end) {
                bool rise=landed || lift>0 || jumps>0 || wings+restoredFlight>0;
                for(int future=(t/RiskMap.Interval+1)*RiskMap.Interval;future<=PositionHorizon;future+=RiskMap.Interval) {
                    bool waiting=dash ? future-dashAfter<m.Recharge : future<m.DashReadyIn;
                    cost+=Weight(future)*map.At(pos,future,rise,!landed)*(waiting?360:145);
                }
            }
            if (t <= m.TeleportTicks) {
                // Keep moving away from the spot where the wind-up began.
                // This is a soft preference. Visible hazards still take priority.
                float escape = Math.Abs(pos.X - m.TeleportOrigin.X);
                cost += .48f * Math.Max(0,280 - escape);
            }
            // Sample the early exit and the end of the route. If the route
            // touches down, count its recharge only after geometric validation.
            if(cost<best && (t==end && !prefix || t==16 || t==40 && m.PlanLanding)) {
                float left=Math.Max(0,wings+restoredFlight);
                bool cooling=runningDash && age<m.Recharge;
                after=Mobility.Inspect(terrain,m,pos,v,landed,left,jumps,t,cooling,specialMove);
                lowest=Math.Min(lowest,after.Score);
                float spent=Math.Max(0,m.WingTime-left);
                float penalty=Mobility.Cost(after,cooling,spentJump,spent);
                // A jump from the ground with no refillable equipment is a
                // normal ballistic arc, not a loss of a flight resource.
                if(m.WingCapacity<=0 && m.JumpCapacity==0 && !m.ExtraJump && !m.Mounted &&
                    !runningDash && !m.PlanLanding && after.BrakeRoom) penalty=0;
                if(protectedExit) penalty*=1.2f;
                else if(evading || urgentMotion) penalty=Math.Min(18,penalty*.025f);
                cost+=penalty*(t==end?1:.45f);
            }
            if (t>Horizon) {
                if (cost>=best) break;
                continue;
            }
            if (m.Wall.Active && !attack.Active) {
                // Maintain a lead even when no eye is currently vulnerable.
            } else if (m.NoBoss) {
                cost += .035f * Vector2.Distance(m.Center,pos);
            } else if (attack.Active) {
                Vector2 target=attack.At(t), relative=target-pos;
                cost+=(protectedExit ? 0 : evading ? .08f : m.Wall.Active ? .5f : 1f)*attack.PositionCost(relative);
                if (attack.Tool.Close) {
                    int error=Math.Abs(t-attack.Tool.Windup);
                    if (error<timing && t<=Math.Min(36,Math.Max(attack.Tool.Windup,attack.Tool.Duration)) &&
                        attack.StrikeAt(relative,t)) {
                        strike=attack.AimOffset(relative);
                        timing=error;
                        window=true;
                    }
                } else if (t<=attack.Tool.Windup && attack.Reaches(relative)) window=true;
                if (!evading && attack.Tool.Sight && (t==24 || t==48) && !terrain.Sight(pos,target))
                    cost+=attack.Visible ? 150 : 380;
                if (relative.Y < -70 && relative.Y > -460 && Math.Abs(relative.X)<210 && !attack.Tool.Close)
                    cost+=6*Math.Max(0,Math.Min(m.Speed,4)-Math.Abs(v.X));
            } else {
                Vector2 offset = pos - (boss + bossSpeed * Math.Min(20,t));
                cost += .035f * Math.Abs(offset.Length() - 510);
                if (Math.Abs(offset.X) < 250 && Math.Abs(offset.Y) < 420)
                    cost += (250 - Math.Abs(offset.X)) * .15f;
                // Keep lateral momentum while a boss hovers overhead. Stopping
                // under a diving Eye can make even a perfect reaction too late.
                if (offset.Y > 70 && offset.Y < 460 && Math.Abs(offset.X) < 210)
                    cost += 6 * Math.Max(0,Math.Min(m.Speed,4) - Math.Abs(v.X));
            }
            if (cost >= best) break; // All remaining costs are non-negative.
        }
        if(prefix) return cost;
        if ((m.SlimeReady || m.HookSpeed>0) && clearance<26) {
            float deficit=26-Math.Max(0,clearance);
            cost+=2*deficit*deficit;
        }
        if (m.PlanLanding && !touchdown.HasValue) {
            if(dash && !m.Wall.Active && m.HasFloor && overGap && !urgentMotion) return float.MaxValue;
            cost+=65000;
        }
        if (hook && !pulling || specialMove && !safeLanding &&
            !terrain.Support(pos.X,pos.Y+m.HalfHeight,m.EscapeDepth)) return float.MaxValue;
        return cost;
    }

    float Risk(Hazard h, Vector2 pos, Vector2 step,int t, float weight, bool sample,
               ref float density, ref bool firstHit,bool alternative=false) {
        float cost = 0;
        Vector2 delta = pos - h.Center;
        float dx = Math.Abs(delta.X) - h.HalfBox.X;
        float dy = Math.Abs(delta.Y) - h.HalfBox.Y;
        float gap = Math.Max(dx,dy);
        Vector2 rel = step - h.Speed;
        bool hit=gap<=0 || (gap<=Math.Max(Math.Abs(rel.X),Math.Abs(rel.Y)) &&
            Crosses(delta,rel,h.HalfBox));
        // Terraria moves the player first, tests contact with the NPC's old
        // position, then runs each projectile sub-update against the new player.
        if (!hit && h.Body) {
            Vector2 before=delta+h.Speed;
            hit=Math.Abs(before.X)<=h.HalfBox.X && Math.Abs(before.Y)<=h.HalfBox.Y;
        }
        if (!hit && h.Updates>1 && gap<=Math.Max(Math.Abs(h.Speed.X),Math.Abs(h.Speed.Y)))
            hit=Crosses(delta,-h.Speed*((h.Updates-1f)/h.Updates),h.HalfBox);
        if (h.Projected) {
            // A predicted emission may never occur. Prefer another route, but
            // never treat it as certain damage or ignore a real projectile.
            float near=Math.Clamp((44-gap)/44f,0,1);
            return h.Reliability*weight*(hit ? 3400 : near*near*285);
        }
        if(t>Horizon) return weight*(hit?3500:Math.Max(0,48-gap)*4);
        if(health.Timers.Covers(h.Hit.Group,t)) return hit ? Protected(t) : 0;
        if (hit) {
            exposed++;
            if(!alternative) cost+=Impact(t,h.Hit,ref firstHit);
            cost += (h.Boss ? 3500 : 2500) * weight;
        }
        if (gap>=185 && !h.King && (h.Body || !sample)) return cost;
        // Preserve a small reaction margin against attacks that can move more
        // than a hitbox per tick. Crossing a body or shot is still costlier.
        float margin=h.Body ? 8 : h.Turn>0 ? 10 : 5;
        if (gap>0 && gap<margin) cost+=180*weight*(margin-gap)/margin;
        float buffer = h.King ? 185 : h.Boss ? 132 : h.Body ? 70 : h.Turn > 0 ? 65 : 48;
        // A coherent line of slow worm segments has one reachable flank.
        // A separate coil diving across that flank retains its full buffer.
        bool adjacent=attack.Family>=0 && h.Family==attack.Family &&
            Vector2.DistanceSquared(h.Speed,attack.Velocity)<16 &&
            Vector2.DistanceSquared(h.Center,attack.At(t))<150*150;
        bool engaging=attack.Active && h.Npc>=0 && (h.Npc==attack.Npc || adjacent) &&
            (attack.Tool.Limited || attack.Tool.Preferred<190);
        float closing=h.Body ? -Vector2.Dot(delta,rel)/Math.Max(1,delta.Length()) : 0;
        if (!engaging || closing>2 || gap<9) Margin(gap,t);
        if (engaging) {
            // Only soften the buffer on the intended flank. No
            // contact boxes are removed, even for a stationary melee target.
            float approach=Math.Clamp(attack.Tool.Preferred*.55f-5,9,buffer);
            buffer=Math.Min(buffer,approach+Math.Max(0,closing-1)*3.5f);
        }
        if (h.Body && closing>2 && t<=24) {
            // A fast approach needs room to brake even for a sword target.
            float reserve=Math.Clamp(12+closing*3.2f,20,92);
            float shortfall=Math.Clamp((reserve-gap)/reserve,0,1);
            cost+=weight*shortfall*shortfall*580;
            if (gap<reserve && t<=14) danger=true;
        }
        if (attack.Active && t<=Math.Max(10,attack.Tool.Windup) &&
            gap<(engaging ? 7 : h.Body ? 30 : 16)) danger=true;
        if (gap < buffer) {
            float proximity = (buffer - Math.Max(0,gap)) / buffer;
            cost += weight * proximity * proximity * (h.Boss ? 420 : 200);
        }
        // Reserve room to sidestep a fresh jump or a dive. Penalize
        // staying underneath and above the boss even before a new takeoff.
        if (h.King && (!engaging || h.Speed.LengthSquared()>4) && dy < 350 && dx < 155)
            cost += (155-dx)*Math.Clamp((350-dy)/185,0,1)*2.8f*weight;
        else if (h.Slime && delta.Y < 0 && dy < 76 && dx < 22)
            cost += (22-dx)*weight;
        if (sample && !h.Body) {
            float u = Math.Max(0,dx)/radius.X, v = Math.Max(0,dy)/radius.Y;
            float proximity = Math.Max(0,1-u*u-v*v);
            density += proximity*proximity;
        }
        return cost;
    }
}
