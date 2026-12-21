using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Remaining ordinary inputs only. A dash, drop, hook or mount must always
// win a fresh search. No timer can force a command through the safety checks.
internal readonly record struct Route(int Side,int Hold,int Delay,int Turn,bool Brake,int Left,Chain Sequence=default) {
    public static Route? Remaining(Plan plan,int left) {
        var move=plan.Move;
        if(left<=0 || move.Dash || move.Drop || move.Emergency.Kind!=Rescue.None ||
            plan.DashAfter>=0 || plan.Impact!=int.MaxValue) return null;
        int side=move.Direction;
        if(plan.Turn==1) side=plan.Brake?0:-side;
        int hold=plan.Hold;
        if(plan.Delay==0) hold-=Math.Sign(hold);
        return new Route(side,hold,Math.Max(0,plan.Delay-1),Math.Max(0,plan.Turn-1),plan.Brake,left);
    }

    public bool Valid(in Motion m) {
        if(Sequence.Depth>0 || Left<=0 || Left>8 || Math.Abs((long)Side)>1 || m.Escape.Active || m.PlanLanding ||
            m.Dashing || m.Ride>0 || m.Wall.Active || m.TeleportTicks>0) return false;
        if(Hold<0 && (!m.Hover || m.Grounded)) return false;
        // Never retrigger a jump or spend another charge merely to finish a hold.
        if(Hold>0 && Delay==0 && (m.Grounded || m.Hold==0 && (m.ExtraJump || m.WingTime<=0))) return false;
        return true;
    }

    public float SwitchCost(in Motion m,Move next) {
        float cost=0;
        if(Side!=next.Direction) {
            cost=Side*next.Direction<0?78:36;
            if(next.Direction*m.Velocity.X<0)
                cost+=Math.Min(74,Math.Abs(m.Velocity.X)/Math.Max(.05f,m.TurnBrake)*4);
        }
        if(next.Jump && (Hold<=0 || Delay>0))
            cost+=m.Grounded?80:m.ExtraJump?115:48;
        if(next.Descend && Hold>=0) cost+=30;
        if(next.Dash) cost+=180;
        // Fade the preference rather than repeatedly renewing a stale plan.
        return cost*(.45f+.55f*Left/8);
    }
}

internal sealed class RouteMemory {
    Route? next;
    ulong tick;
    int boss,gear;
    bool grounded;
    Vector2 position;
    public void Clear()=>next=null;
    public Route? Read(ulong now,int target,int equipment,in Motion m) {
        if(!next.HasValue || now!=tick+1 || target!=boss || equipment!=gear ||
            m.Grounded && !grounded || Vector2.DistanceSquared(m.Center,position)>80*80) return null;
        return next;
    }
    public void Remember(ulong now,int target,int equipment,in Motion m,Route? route) {
        next=route;
        tick=now;
        boss=target;
        gear=equipment;
        grounded=m.Grounded;
        position=m.Center;
    }
}
