using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace BossPilot;

public partial class Pilot {
    readonly List<FireRay> rays=new();
    Arena arena;
    bool wallArena;
    int gearCooldown,rideTicks,hookTicks,hookWait,hookPull,rideType=-1;
    bool hookAim,refilling;

    bool ReadRay(Projectile p) {
        if (p.ModProjectile==null) return false;
        string name=p.ModProjectile.Name;
        bool warning=name=="FireBeamTelegraph";
        if (!warning && name!="FireBeamWoF") return false;
        int index=(int)p.ai[1];
        if (index<0 || index>=Main.maxNPCs) return false;
        NPC owner=Main.npc[index];
        if (!owner.active || owner.type is not (NPCID.WallofFlesh or NPCID.WallofFleshEye) ||
            p.velocity.LengthSquared()<.0001f) return false;
        // Infernum attaches both projectiles to the eye/mouth (ai[1]).
        // A telegraph does no damage. Its timeLeft gives the actual firing time.
        Vector2 drift=owner.velocity;
        if (owner.type==NPCID.WallofFleshEye) {
            float limit=warning ? 5 : 1.5f;
            if (drift.Length()>limit) drift*=limit/drift.Length();
        }
        rays.Add(FireRay.FromEye(owner.Center,drift,p.velocity,p.timeLeft,warning,(int)p.ai[0],p.width));
        return true;
    }

    void ConfigureFight(ref Motion m,NPC enemy) {
        bool wall=enemy?.type==NPCID.WallofFlesh;
        if (enemy!=null && (!arena.Active || wall!=wallArena)) {
            wallArena=wall;
            arena=Arena.Start(m.Center.Y,(float)Main.worldSurface*.35f*16,
                (Main.maxTilesY-300)*16,wall);
        }
        m.Arena=arena;
        m.HalfWidth=Player.width*.5f;
        if (zones.Any) m.Zones=zones;
        if (rays.Count>0) m.Rays=rays;
        // Infernum turns off body contact while the central column is active.
        // Pursuing the mouth of that beam would draw melee players back into it.
        if (queenColumn && attack.Tool.Close) m.Attack=default;
        if (wall) {
            int sign=Math.Sign(enemy.velocity.X);
            if (sign==0) sign=enemy.direction==0 ? 1 : enemy.direction;
            float speed=Math.Abs(enemy.velocity.X);
            float eye=attack.Active ? sign*(attack.Center.X-enemy.Center.X) : 0;
            float goal=attack.Active ? eye+attack.Half.X+attack.Tool.Preferred : 840;
            bool close=attack.Active && attack.Tool.Limited;
            float minimum=close ? Math.Max(64,enemy.width*.5f+14) : 380;
            goal=close ? Math.Clamp(goal,minimum+8,900) : Math.Clamp(goal,750,990);
            m.Wall=new(enemy.Center.X,sign,speed,goal,minimum);
            // Avoid backtracking towards the mouth to get out from under a roof.
            if (m.Escape.Side==-sign) m.Escape=default;
        }

        m.Ride=rideTicks;
        if (gearCooldown>0) gearCooldown--;
        if (gearCooldown!=0 || rideTicks>0 || hookTicks>0 || Player.mount.Active ||
            Player.grappling[0]>=0 || Player.gravDir!=1 || Player.tongued || Player.noItems ||
            Player.pulley || Player.controlHook || Player.controlMount || Player.channel) return;
        Item ride=Player.miscEquips[3];
        // Vanilla Slimy Saddle and Gelatinous Pillion. Never replace a user mount.
        m.SlimeReady=!Player.wet && Player.wetSlime==0 && !ride.IsAir &&
            ride.mountType is MountID.Slime or MountID.QueenSlime;
        Item hook=Player.miscEquips[4];
        if (!hook.IsAir && hook.shoot>0 && Main.projHook[hook.shoot] && hook.shootSpeed>0) {
            foreach (var p in Main.ActiveProjectiles)
                if (p.owner==Player.whoAmI && Main.projHook[p.type]) return;
            m.HookSpeed=hook.shootSpeed;
        }
    }

    bool ITerrain.Lava(Vector2 pos) => Collision.LavaCollision(pos-Player.Size*.5f,Player.width,Player.height);

    bool ITerrain.HookPoint(Vector2 from,Vector2 aim,out Vector2 anchor) {
        anchor=default;
        for (int distance=12;distance<=hookReach;distance+=6) {
            Vector2 probe=from+aim*distance;
            int x=(int)(probe.X/16),y=(int)(probe.Y/16);
            if (!WorldGen.InWorld(x,y,4)) return false;
            Tile tile=Main.tile[x,y];
            if (tile.LiquidAmount>0 && tile.LiquidType==LiquidID.Lava) return false;
            if (!tile.HasUnactuatedTile || !Main.tileSolid[tile.TileType]) continue;
            if (distance<48 || Main.tileSolidTop[tile.TileType] && tile.TileFrameY!=0) return false;
            anchor=new(x*16+8,y*16+8);
            return true;
        }
        return false;
    }

    void ReleaseRide() {
        if (rideTicks>0 && Player.mount.Active && Player.mount.Type==rideType)
            Player.mount.Dismount(Player);
        rideTicks=0;
        rideType=-1;
    }
    void ReleaseHook() {
        if (hookTicks>0 && Player.grappling[0]>=0)
            Player.controlJump=Player.releaseJump=true;
        hookTicks=0;
        refilling=false;
    }
    void ResetSurvival() {
        ReleaseRide();
        ReleaseHook();
        arena=default;
        rays.Clear();
        gearCooldown=0;
    }
    void UseRescue(Move move,bool grounded) {
        if (rideTicks>0) {
            if (!Player.mount.Active || Player.mount.Type!=rideType || grounded ||
                rideTicks==1 || Player.wet || move.Jump || move.Drop) ReleaseRide();
            else rideTicks--;
        }
        if (hookTicks>0) {
            if (Player.grappling[0]>=0) {
                hookPull++;
                Player.controlJump=false;
                if (hookPull>=hookWait || hookTicks<=1 ||
                    refilling && (Player.wingTime>=Player.wingTimeMax || !nav.CollisionFree))
                    ReleaseHook();
            } else if (hookPull>0 || hookTicks<=1) hookTicks=0;
            if (hookTicks>0) hookTicks--;
        }
        var action=move.Emergency;
        if (action.Kind==Rescue.None) return;
        gearCooldown=32;
        Player.controlJump=false;
        Player.controlUseItem=false;
        if (action.Kind==Rescue.Slime) {
            int type=Player.miscEquips[3].mountType;
            if (!Player.mount.Active) Player.QuickMount();
            if (Player.mount.Active && Player.mount.Type==type) {
                rideType=type;
                rideTicks=action.Duration;
            }
        } else {
            Vector2 cursor=action.Anchor-Main.screenPosition;
            Main.mouseX=(int)cursor.X;
            Main.mouseY=(int)cursor.Y;
            Player.controlHook=Player.releaseHook=true;
            hookAim=true;
            refilling=action.ResetFlight;
            hookPull=0;
            hookWait=action.Duration;
            hookTicks=action.Arrival+action.Duration+6;
        }
        Mod.Logger.Info($"Pilot dodge {action.Kind}, duration={action.Duration}, refill={action.ResetFlight}");
    }
}
