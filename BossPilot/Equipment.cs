using System;
using Terraria;
using Terraria.ModLoader;
using Terraria.ID;

namespace BossPilot;

public partial class Pilot {
    // Read the effects Terraria has already applied, including modded slots.
    static void ReadMobility(Player p,ref Motion m,bool locked) {
        bool mounted=p.mount.Active;
        m.Mounted=mounted;
        if(mounted && !p.mount.Cart) {
            if(p.mount.RunSpeed>0) m.Speed=p.mount.RunSpeed;
            if(p.mount.Acceleration>0) m.Acceleration=p.mount.Acceleration;
            m.JumpLength=Math.Max(0,p.mount.JumpHeight(p,p.velocity.X));
            m.JumpSpeed=Math.Max(0,p.mount.JumpSpeed(p,p.velocity.X));
            m.FallProtected=p.noFallDmg || p.mount.FallDamage==0;
        }
        if(locked || p.gravDir!=1 || p.pulley || p.grappling[0]>=0 || p.tongued) return;
        if(!p.blockExtraJumps && (!mounted || !p.mount.BlockExtraJumps)) {
            foreach(var jump in ExtraJumpLoader.OrderedJumps) {
                ref var state=ref p.GetJumpState(jump);
                if(!state.Enabled) continue;
                m.JumpCapacity++;
                if(!state.Available || !jump.CanStart(p) || !PlayerLoader.CanStartExtraJump(jump,p)) continue;
                if(m.JumpsLeft++==0) {
                    float duration=jump.GetDurationMultiplier(p);
                    PlayerLoader.ModifyExtraJumpDurationMultiplier(jump,p,ref duration);
                    if(float.IsFinite(duration)) m.NextJump=Math.Clamp((int)(m.JumpLength*duration),1,120);
                }
            }
            m.ExtraJump=!m.Grounded && m.JumpsLeft>0;
        }
        if(mounted) {
            if(p.mount.CanHover() || p.mount.CanFly()) {
                m.Lift=p.mount.CanHover()?LiftSource.HoverMount:LiftSource.FlyingMount;
                m.WingTime=Math.Max(0,p.mount.FlyTime);
                // Hover mounts that ignore fatigue in tModLoader 2026.10.3.1
                // have no meaningful remaining-flight countdown.
                if(m.Lift==LiftSource.HoverMount && p.mount.Type is MountID.UFO or MountID.Drill
                    or MountID.CuteFishron or MountID.WitchBroom or MountID.PirateShip or MountID.LavaShark)
                    m.WingTime=Navigation.DescentHorizon;
                else if(p.mount.CanFly()) m.WingCapacity=Math.Max(0,Mount.mounts[p.mount.Type].flightTimeMax);
            }
        } else if(p.wingsLogic>0) {
            m.Lift=LiftSource.Wings;
            m.WingCapacity=Math.Max(0,p.wingTimeMax);
            m.WingTime=Math.Max(0,p.wingTime);
        } else if(p.rocketBoots>0) {
            // Wing accessories already incorporate the boot bonus. Count it once.
            m.Lift=LiftSource.Boots;
            m.WingCapacity=Math.Max(0,p.rocketTimeMax);
            m.WingTime=Math.Max(0,p.rocketTime);
        }
    }
}
