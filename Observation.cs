using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

public partial class Pilot {
    Loadout mobilityProfile=new();
    int accessoryKey;
    ulong movementTick,ignoreUntil;
    Vector2 intended;
    bool observed;
    float hookReach=232;

    static int ItemKey(Item item)=>item==null?0:HashCode.Combine(item.type,item.prefix);
    int GearKey() {
        // Include functional mod slots collected by GlobalItem.UpdateAccessory.
        var key=new HashCode();
        for(int i=0;i<10;i++) key.Add(ItemKey(Player.armor[i]));
        key.Add(accessoryKey);
        key.Add(ItemKey(Player.miscEquips[3]));
        key.Add(ItemKey(Player.miscEquips[4]));
        key.Add(Player.mount.Active?Player.mount.Type:-1);
        key.Add(Player.dashType);
        key.Add(Player.wingsLogic);
        key.Add(Player.wingTimeMax);
        key.Add(Player.rocketBoots);
        key.Add(MathF.Round(Player.moveSpeed*100));
        key.Add(Player.slow);
        key.Add(Player.chilled);
        key.Add(Player.slowFall);
        key.Add(Player.gravDir);
        return key.ToHashCode();
    }

    public override void PreUpdateMovement() {
        if(Main.netMode!=NetmodeID.SinglePlayer || Player.whoAmI!=Main.myPlayer) return;
        intended=Player.velocity;
        movementTick=Main.GameUpdateCount;
        observed=true;
    }

    void LearnMovement() {
        if(Main.netMode!=NetmodeID.SinglePlayer || Player.whoAmI!=Main.myPlayer) return;
        ulong now=Main.GameUpdateCount;
        var model=mobilityProfile.Select(GearKey());
        bool blocked=!observed || movementTick!=now || now<ignoreUntil ||
            !Main.hasFocus || Player.dead || Player.CCed || Player.wet || Player.gravDir!=1 ||
            Player.tongued || Player.pulley || Player.mount.Active || Player.grappling[0]>=0 ||
            hookTicks>0 || Math.Abs(intended.X-Player.velocity.X)>.1f ||
            intended.Y<0 && Player.velocity.Y-intended.Y>.1f;
        observed=false;
        bool grounded=Player.velocity.Y==0 && (intended.Y>0 || Support(Player.Bottom.X,Player.Bottom.Y,4));
        model.Observe(new(now,Player.Center,Player.velocity,
            (Player.controlRight?1:0)-(Player.controlLeft?1:0),Player.controlJump,grounded,
            Player.dashDelay,Player.wingTime,Player.wingsLogic>0,speed,blocked,
            Player.slowFall || Player.controlDown || Player.controlUp));
    }

    void ApplyLearning(ref Motion m) {
        hookReach=232;
        if(m.Mounted || Player.wet || Player.gravDir!=1 || Player.pulley || Player.grappling[0]>=0) return;
        var model=mobilityProfile.Select(GearKey());
        var profile=model.Snapshot(m.WingCapacity);
        profile.Apply(ref m);
        if(m.Dashing) m.DashAge=model.DashAge;
        hookReach=m.HookReach;
    }

    int hookSlot=-1,hookIdentity;
    ulong hookStart,hookSampleTick;
    Vector2 hookStartPos,hookLast;
    float hookMeasured,hookFar;
    Learning hookModel;
    internal void ObserveHook(Projectile p) {
        if(p.type!=Player.miscEquips[4].shoot || Player.dead || Player.wet || Player.mount.Active) return;
        ulong now=Main.GameUpdateCount;
        if(p.whoAmI!=hookSlot || p.identity!=hookIdentity || now>hookSampleTick+1) {
            hookSlot=-1;
            if(p.ai[0]!=0) return;
            hookSlot=p.whoAmI;
            hookIdentity=p.identity;
            hookStart=hookSampleTick=now;
            hookStartPos=Player.Center;
            hookLast=p.Center;
            hookFar=hookMeasured=0;
            hookModel=mobilityProfile.Model;
        }
        if(p.ai[0]==0) {
            hookFar=Math.Max(hookFar,Vector2.Distance(Player.Center,p.Center));
            if(now>hookSampleTick) {
                float step=Vector2.Distance(hookLast,p.Center);
                if(step>1) hookMeasured=step;
                hookLast=p.Center;
                hookSampleTick=now;
            }
            return;
        }
        // Only a free return can provide a range sample. A nearby wall just
        // establishes a lower bound, not the maximum reach of the grapple.
        if(hookModel==mobilityProfile.Model && now>=hookStart+2 && now>=ignoreUntil && hookMeasured>0) {
            bool free=p.ai[0]==1 && Vector2.DistanceSquared(hookStartPos,Player.Center)<48*48;
            hookModel.Hook(hookMeasured,free?hookFar:0);
        }
        hookSlot=-1;
    }
}
