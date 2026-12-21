using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

public partial class Pilot {
    static Channel Category(int slot)=>slot switch {
        ImmunityCooldownID.General=>Channel.General,
        ImmunityCooldownID.TileContactDamage=>Channel.Tile,
        ImmunityCooldownID.Bosses=>Channel.Boss,
        ImmunityCooldownID.DD2OgreKnockback=>Channel.Ogre,
        ImmunityCooldownID.WrongBugNet=>Channel.Net,
        ImmunityCooldownID.Lava=>Channel.Lava,
        _=>Channel.Unknown
    };

    static Vitals ReadVitals(Player p) {
        int Timer(int i)=>p.hurtCooldowns!=null && (uint)i<p.hurtCooldowns.Length?Math.Max(0,p.hurtCooldowns[i]):0;
        var timers=new Immunity(p.immune?Math.Max(0,p.immuneTime):0,Timer(0),Timer(1),Timer(2),Timer(3),Timer(4));
        // Current stats already include armor debuffs and endurance buffs.
        float efficiency=p.DefenseEffectiveness.Value;
        return new(p.statLife,(int)p.statDefense*efficiency,p.endurance,
            p.beetleDefense?p.beetleOrbs:0,p.solarShields,Math.Max(0,-p.lifeRegen)/120f,timers);
    }

    Harm ProjectileHarm(Projectile p) {
        if(p.damage<=0 || !p.hostile) return default;
        // Terraria 1.4.4 Projectile.Damage uses this exceptional vanilla set,
        // then defers to the declared slot on ModProjectile.
        int slot=p.ModProjectile?.CooldownSlot ?? (p.type is ProjectileID.PhantasmalEye or
            ProjectileID.PhantasmalSphere or ProjectileID.PhantasmalDeathray or ProjectileID.PhantasmalBolt or
            ProjectileID.HallowBossSplitShotCore or ProjectileID.HallowBossLastingRainbow or
            ProjectileID.HallowBossRainbowStreak or ProjectileID.HallowBossDeathAurora or
            ProjectileID.FairyQueenLance or ProjectileID.FairyQueenSunDance or ProjectileID.FairyQueenHymn
            ?ImmunityCooldownID.Bosses:ImmunityCooldownID.General);
        int burn=p.type switch {
            ProjectileID.CursedFlameHostile when !Player.buffImmune[BuffID.CursedInferno]=>24,
            ProjectileID.Fireball when !Player.buffImmune[BuffID.OnFire]=>8,
            _=>0
        };
        return new(2*p.damage,Category(slot),burn,p.whoAmI+1);
    }
}
