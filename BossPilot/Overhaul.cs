using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

// Optional integration. No hard dependency, no writes to other mods' AI.
// CalamityOverhaul 8d2bd38, Content/NPCs/BrutalNPCs.
public partial class Pilot {
    static NPC Host(float slot) {
        int id=(int)slot;
        return (uint)id<Main.maxNPCs && Main.npc[id].active ? Main.npc[id] : null;
    }

    static bool OverhaulLine(string name) => name is "DestroyerMawBeamProj" or "PrimeCrossBeamProj"
        or "PrimeArmHeatRayProj" or "PrimeSkullBeamProj" or "TwinsTetherArc" or "PrimeArcChainProj"
        or "RetinazerDeathRay" or "DestroyerStrikeTelegraph" or "PrimeTelegraphLine";

    bool ReadOverhaul(Projectile p) {
        string name=p.ModProjectile.Name;
        if (!OverhaulLine(name)) return false;
        int age=(int)p.localAI[0];
        NPC host=Host(p.ai[0]);
        float angle=p.ai[1],spin=p.ai[2];
        if (name=="PrimeTelegraphLine") {
            if ((int)p.ai[0]!=0) return false;
            rays.Add(new(p.Center,angle.ToRotationVector2(),default,p.timeLeft,p.timeLeft+8,
                Tracking:1,Radius:34,Length:1900));
            return true;
        }
        if (name=="DestroyerStrikeTelegraph") {
            int mode=(int)spin%4;
            int remaining=age==0 ? Math.Max(1,(int)spin/4) : p.timeLeft;
            Vector2 direction=age==0 ? p.velocity.SafeNormalize(Vector2.UnitY) : p.rotation.ToRotationVector2();
            if (mode==0 && host?.type==NPCID.TheDestroyer && (int)host.ai[2]==5) {
                float arc=1.3f+(host.life<host.lifeMax*.5f?.2f:0)+(asura?.1f:0);
                float rate=arc*2/156*((int)host.ai[3]==0?1:-1);
                rays.Add(FireRay.Sweep(host.Center,default,direction.ToRotation(),rate,-remaining,
                    18,156,16,18,64,4500,46));
            } else {
                rays.Add(new(p.Center,direction,default,remaining,remaining+10,
                    mode!=0 && remaining>16 ? remaining-16 : 0,Radius:52,Length:3000));
            }
            return true;
        }
        if (!p.hostile || p.damage<=0) return false;
        if (name is "TwinsTetherArc" or "PrimeArcChainProj") {
            NPC end=Host(p.ai[1]);
            if (end==null || host==null || host==end || spin<=0) return false;
            rays.Add(FireRay.Link(host.Center,host.velocity,end.Center,end.velocity,age,(int)spin));
            return true;
        }
        if (name=="RetinazerDeathRay") {
            if (host==null || angle<=0) return false;
            Vector2 dir=p.rotation.ToRotationVector2();
            var trace=beamTrace[p.whoAmI].Read(Main.GameUpdateCount,HashCode.Combine(p.type,p.identity),
                host.Center,dir);
            int stop=Math.Max(0,(int)angle-age-16);
            rays.Add(new(host.Center,dir,stop>0 ? host.velocity : default,Math.Max(1,19-age),
                (int)angle-age-1,Radius:26,Length:2800,Spin:trace.Turn,SpinEnd:stop,Muzzle:46));
            return true;
        }
        if (host==null && name!="PrimeCrossBeamProj") return false;
        FireRay beam=name switch {
            "DestroyerMawBeamProj"=>FireRay.Sweep(host.Center,host.velocity,angle,spin,age,18,156,16,18,64,4500,46),
            "PrimeArmHeatRayProj"=>FireRay.Sweep(host.Center,host.velocity,angle,spin,age,10,spin==0?42:70,12,3,70,1900,20),
            "PrimeSkullBeamProj"=>FireRay.Sweep(host.Center,host.velocity,angle,spin,age,16,160,14,16,44,2600,30),
            _=>FireRay.Sweep(p.Center,default,angle,spin,age,10,68,12,3,0,1470,23)
        };
        rays.Add(beam);
        return true;
    }

    bool overhaul,asura;
    PropertyInfo asuraFlag;
    PhaseClock[] phases;
    readonly WormTrail worm=new(Main.maxNPCs);
    void StartOverhaul() {
        phases=new PhaseClock[Main.maxNPCs];
        overhaul=ModLoader.TryGetMod("CalamityOverhaul",out var mod);
        if (overhaul)
            asuraFlag=mod.Code.GetType("CalamityOverhaul.Content.CWRWorld")?.GetProperty("Asura",
                BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    }
    void BeginThreats() {
        worm.Reset();
        if (!overhaul || asuraFlag==null) return;
        try { asura=asuraFlag.GetValue(null) is true; }
        catch { asuraFlag=null; asura=false; }
    }

    void Anticipate(NPC n,Vector2 velocity) {
        if (n.type==NPCID.TheDestroyer)
            worm.Add(n.whoAmI,-1,n.Center,velocity);
        else if (n.type is NPCID.TheDestroyerBody or NPCID.TheDestroyerTail)
            worm.Add(n.whoAmI,(int)n.ai[1],n.Center,velocity);
        if (!overhaul || n.type is not (NPCID.TheDestroyer or NPCID.Spazmatism or NPCID.Retinazer)) return;
        int state=(int)n.ai[n.type==NPCID.TheDestroyer?2:1];
        int elapsed=phases[n.whoAmI].Read(Main.GameUpdateCount,n.type,state);
        if (elapsed<0 || n.dontTakeDamage || Vector2.DistanceSquared(Player.Center,n.Center)>2400*2400) return;
        bool wormHead=n.type==NPCID.TheDestroyer;
        if (n.type==NPCID.Retinazer) {
            AnticipateLaser(n,state,elapsed);
            return;
        }
        if (wormHead ? state!=2 : state is not (1 or 5)) return;
        bool enraged=n.life<n.lifeMax*.5f;
        int duration=wormHead ? (enraged?38:52)-(asura?6:0) : (state==5?42:48)-(asura?6:0);
        float speed=wormHead ? ((enraged?55:42)+(asura?4:0))*1.3f : (state==5?40:32)+(asura?4:0);
        int wait=duration-elapsed-1;
        if (wait<0 || wait>24) return;
        var shot=AttackPreview.Aim(n.Center,n.velocity,Player.Center,Player.velocity,wait,speed,
            wormHead?0:state==5?.6f:.5f,(n.Size+Player.Size)*.5f+new Vector2(14),0);
        threats.Add(shot with {Boss=true,Npc=n.whoAmI});
    }

    void AnticipateLaser(NPC n,int state,int elapsed) {
        int period,offset,interval,count;
        float speed;
        switch (state) {
            case 10: period=asura?52:64; offset=period+5; interval=6; count=3; speed=asura?12:10; break;
            case 13: period=asura?34:42; offset=period+4; interval=5; count=3; speed=asura?17:15; break;
            case 14: period=18; offset=38; interval=0; count=1; speed=16; break;
            case 17:
                int delay=(asura?70:85)-elapsed-1;
                if (delay<0 || delay>18) return;
                int number=asura?9:8;
                Vector2 dir=(n.rotation+MathHelper.PiOver2).ToRotationVector2();
                for(int i=0;i<number;i++) {
                    float rot=MathHelper.ToRadians(asura?60:50)*(i/(number-1f)-.5f);
                    Vector2 v=dir.RotatedBy(rot)*((asura?7:5)*3f);
                    threats.Add(new(n.Center+dir*40,v,Player.Size*.5f+new Vector2(15),
                        Npc:n.whoAmI,Wait:delay,Last:delay+36,Projected:true));
                }
                return;
            default: return;
        }
        for(int i=0;i<count;i++) {
            int due=offset+i*interval;
            if (elapsed>=due) due+=period*(1+(elapsed-due)/period);
            int wait=due-elapsed-1;
            if (wait>14) continue;
            threats.Add(AttackPreview.Aim(n.Center,n.velocity,Player.Center,Player.velocity,wait,
                speed*(Main.getGoodWorld || Main.zenithWorld?3:2),state==13?.5f:.45f,
                Player.Size*.5f+new Vector2(15),38,speed*3) with {Npc=n.whoAmI});
        }
    }
}
