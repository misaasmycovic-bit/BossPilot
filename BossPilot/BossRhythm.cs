using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Observations belong to one uninterrupted NPC lifetime. A cycle begins
// with a charge or the first emission of a burst, not each projectile in it.
internal sealed class BossRhythm {
    struct Cycle {
        public uint Start,Last;
        public int Type,Count,Length,Repeats;
        public float Period,Spacing,Speed,Preparation;
        public Vector2 Box;
        public void Launch(uint tick,int type,float speed,Vector2 box,int prep,bool volley) {
            int gap=(int)(tick-Last);
            if(Count>0 && gap==0) return; // one fan
            if(Count>0 && (type!=Type || Math.Abs(speed-Speed)>Speed*.32f)) this=default;
            if(Count>0 && volley && gap<=12) {
                if(Spacing>0 && Math.Abs(Spacing-gap)>Math.Max(2,Spacing*.4f)) this=default;
                else {
                    Spacing=Spacing==0?gap:Spacing*.7f+gap*.3f;
                    Count++;
                    Last=tick;
                    if(Repeats>=2 && Count>Length) Repeats=0;
                    return;
                }
            }
            int interval=(int)(tick-Start);
            if(Count>0 && (interval>360 || interval<12 ||
               Period>0 && Math.Abs(interval-Period)>Math.Max(5,Period*.22f) ||
               Repeats>0 && Length!=Count)) this=default;
            if(Count>0) {
                Period=Repeats==0?interval:.6f*Period+.4f*interval;
                Length=Count;
                Repeats=Math.Min(6,Repeats+1);
            }
            Speed=Count==0?speed:Speed*.5f+speed*.5f;
            if(prep is >0 and <=45) Preparation=Preparation==0?prep:.6f*Preparation+.4f*prep;
            Type=type; Start=Last=tick; Count=1; Box=box;
        }
        public int Due(uint tick,int prep) {
            if(Repeats==0) return -1;
            int until=(int)MathF.Round(Period)-(int)(tick-Start);
            if(until < -5) { this=default; return -1; }
            if(prep>=0 && Preparation>0 && Math.Abs(until+prep-Preparation)<10)
                until=(int)MathF.Round((until+Preparation-prep)*.5f);
            return until is >=1 and <=30 ? until-1:-1;
        }
    }
    Cycle shots,charges;
    uint last,cue;
    int type,stable;
    float phase;
    bool valid,winding,charging,invulnerable;
    Vector2 center,velocity;
    public bool NearMuzzle(Vector2 birth,Vector2 size) {
        var delta=birth-center;
        return Math.Abs(delta.X)<size.X*.5f+48 && Math.Abs(delta.Y)<size.Y*.5f+48;
    }
    int Prep=>winding?(int)(last-cue):-1;

    public bool Begin(uint tick,int id,float state,bool immune,Vector2 pos,Vector2 speed,
                      Vector2 player,Vector2 box,bool signal) {
        bool reset=!valid || tick!=last+1 || type!=id || immune!=invulnerable ||
            (state!=phase && stable>=8) || Vector2.DistanceSquared(pos,center+velocity)>64*64;
        if(reset) {
            shots=charges=default;
            charging=winding=false;
            stable=0;
        }
        stable=state==phase?Math.Min(60,stable+1):0;
        last=tick; valid=true; type=id; phase=state; invulnerable=immune;
        center=pos; velocity=speed;
        if(signal && !winding) { cue=tick; winding=true; }
        if(Prep>45) winding=false;
        float rate=speed.Length();
        if(!charging && rate>=15 && Vector2.Dot(player-pos,speed)>.72f*rate*Vector2.Distance(player,pos)) {
            charges.Launch(tick,id,rate,box,Prep,false);
            charging=true;
            winding=false;
        }
        if(rate<10) charging=false;
        return reset;
    }

    public void Fired(uint tick,int id,in Hazard shot,Vector2 player) {
        if(!valid || tick!=last) return;
        float rate=shot.Speed.Length();
        Vector2 aim=player-shot.Center;
        // Only learn an aimed burst when it actually points at this player.
        if(rate<3 || Vector2.Dot(aim,shot.Speed)<.8f*rate*aim.Length()) {
            shots=default;
            return;
        }
        shots.Launch(tick,id,rate,shot.HalfBox,Prep,true);
        winding=false;
    }

    public void Predict(int slot,Vector2 player,Vector2 movement,List<Hazard> threats) {
        int body=charges.Due(last,Prep),first=shots.Due(last,Prep);
        if(!charging && body>=0) {
            bool supplied=false;
            for(int i=threats.Count-1;i>=0;i--) {
                Hazard h=threats[i];
                if(h.Npc!=slot || !h.Body || !h.Projected) continue;
                // A specific AI preview takes precedence over statistics.
                if(h.Confidence==0) supplied=true;
                else threats.RemoveAt(i);
            }
            if(!supplied) threats.Add(AttackPreview.Aim(center,velocity,player,movement,body,
                charges.Speed,.35f,charges.Box,0) with {Boss=true,Npc=slot,Confidence=Confidence(charges)});
        }
        if(first<0) return;
        for(int i=0;i<Math.Min(shots.Length,6);i++) {
            int wait=first+(int)MathF.Round(i*shots.Spacing);
            if(wait>36) break;
            bool supplied=false;
            foreach(var h in threats)
                if(h.Projected && !h.Body && h.Npc==slot && Math.Abs(h.Wait-wait)<=1) { supplied=true; break; }
            if(!supplied) threats.Add(AttackPreview.Aim(center,velocity,player,movement,wait,
                shots.Speed,.25f,shots.Box,0) with {Npc=slot,Confidence=Confidence(shots)/(1+.16f*i)});
        }
    }
    float Confidence(Cycle c)=>Math.Min(.88f,.24f+.14f*c.Repeats+(winding?.15f:0));
}
