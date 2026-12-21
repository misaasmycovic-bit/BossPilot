using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

// One track per NPC. Only the resulting soft corridor goes into the replay.
// An unfamiliar AI counter is not a timer: use a change after a stable phase
// only to corroborate motion, never as an attack on its own.
internal struct Windup {
    uint last;
    int kind,slowing,turning,accelerating,stableX,stableY,transition,age,misses,quiet;
    Vector2 position,velocity,phase;
    bool valid;

    public Hazard? Observe(uint tick,int type,int slot,Vector2 center,Vector2 speed,
            Vector2 ai,Vector2 player,Vector2 movement,Vector2 box) {
        if(!valid || last+1!=tick || kind!=type || Vector2.DistanceSquared(center,position+velocity)>48*48) {
            this=new Windup {valid=true,last=tick,kind=type,position=center,velocity=speed,phase=ai};
            return null;
        }
        Vector2 to=player-center;
        float distance=to.Length(),before=velocity.Length(),now=speed.Length();
        Vector2 aim=to/Math.Max(1,distance);
        float heading=Vector2.Dot(speed,aim)/Math.Max(1,now);
        float old=Vector2.Dot(velocity,aim)/Math.Max(1,before);
        slowing=before-now>.32f ? Math.Min(8,slowing+1) : 0;
        turning=before>2 && now>2 && heading-old>.025f ? Math.Min(6,turning+1) : 0;
        accelerating=now-before>.45f && heading>.58f ? Math.Min(6,accelerating+1) : 0;
        // An independent timer often advances every tick in the other slot.
        if(ai.X!=phase.X && stableX>=3 || ai.Y!=phase.Y && stableY>=3) transition=8;
        stableX=ai.X==phase.X ? Math.Min(10,stableX+1) : 0;
        stableY=ai.Y==phase.Y ? Math.Min(10,stableY+1) : 0;
        transition=Math.Max(0,transition-1);
        position=center; velocity=speed; last=tick; phase=ai;
        if(quiet>0) { quiet--; return null; }

        // A sustained fast approach is now covered by the measured body.
        if(now>=15 && heading>.78f) {
            if(age>0) misses=Math.Max(0,misses-1);
            age=0;
            return null;
        }
        if(age>0 && (++age>24 || heading<-.55f && now>8 || distance>1500)) {
            misses=Math.Min(3,misses+1);
            age=0;
            quiet=18;
            return null;
        }
        if(age==0) {
            if(distance<64 || distance>1300 ||
                !(slowing>=3 || turning>=3 || accelerating>=2 ||
                  transition>0 && (slowing>=2 || turning>=2))) return null;
            age=1;
        }
        float evidence=.28f+.06f*slowing+.07f*turning+.11f*accelerating+
            (transition>0?.17f:0)+.1f*Math.Max(0,heading);
        float confidence=Math.Min(.9f,evidence)*(1-age/32f)/(1+.65f*misses);
        if(confidence<.09f) return null;
        int wait=accelerating>=2 ? 1 : Math.Max(2,13-age);
        var projected=AttackPreview.Aim(center,speed,player,movement,wait,
            Math.Clamp(now+16,22,36),.35f,box,0);
        return projected with {Boss=true,Npc=slot,Confidence=confidence};
    }
}
