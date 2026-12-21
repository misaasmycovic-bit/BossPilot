using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

// Bind a swing to the item that created it, even if the mod changes the
// projectile type inside Shoot. No projectile state or damage is changed.
public sealed class WeaponObserver : GlobalProjectile {
    public override void OnSpawn(Projectile projectile,IEntitySource source) {
        if (Main.netMode==NetmodeID.SinglePlayer && source is EntitySource_ItemUse use &&
            use.Entity is Player p && p.whoAmI==Main.myPlayer && projectile.owner==p.whoAmI)
            p.GetModPlayer<Pilot>().TrackWeapon(projectile,use.Item);
    }
}

// Player.heldProj is cleared early in Player.Update. Observe after projectile
// AI so modded held attacks are still associated with their owner.
public sealed class SwingObserver : ModSystem {
    public override void PostUpdateProjectiles() {
        if (Main.netMode==NetmodeID.SinglePlayer && Main.LocalPlayer.active)
            Main.LocalPlayer.GetModPlayer<Pilot>().ObserveAttacks();
    }
}

public partial class Pilot {
    readonly record struct WeaponKey(int Type,int Prefix,int Scale);
    sealed class Study {
        internal readonly BladeArc Arc=new();
        internal bool Local,Travels;
        internal float Reach,Speed;
    }
    readonly record struct Sample(int Slot,int Identity,int Type,ulong Time,Study Study);
    readonly Dictionary<WeaponKey,Study> learned=new();
    readonly List<Sample> samples=new();
    readonly List<Vector2> whipPoints=new();
    int preferred,autoSlot,lockedNpc,face,staffWait,oldTarget,lastFocus;
    int selected=-1;
    Weapon tool;
    Attack attack;
    Vector2 aimPoint;

    void BeginCombat() {
        preferred=Player.selectedItem;
        selected=autoSlot=lockedNpc=lastFocus=-1;
        oldTarget=Player.MinionAttackTargetNPC;
        face=staffWait=0;
        samples.Clear();
        escapePlanner.Reset();
        attack=default;
    }

    void EndCombat() {
        if (lastFocus>=0 && Player.MinionAttackTargetNPC==lastFocus)
            Player.MinionAttackTargetNPC=oldTarget>=0 && oldTarget<Main.maxNPCs &&
                Main.npc[oldTarget].active ? oldTarget : -1;
        face=0;
        samples.Clear();
    }

    Study History(Item item) {
        WeaponKey key=new(item.type,item.prefix,(int)MathF.Round(Player.GetAdjustedItemScale(item)*100));
        if (!learned.TryGetValue(key,out Study info)) learned[key]=info=new();
        return info;
    }

    public override void MeleeEffects(Item item,Rectangle hitbox) {
        if (active && fighting && !item.noMelee && item.damage>0)
            History(item).Arc.Record(hitbox,Player.Center,Player.direction,
                Player.itemAnimationMax-Player.itemAnimation,Player.itemAnimationMax);
    }

    static bool TrueMelee(Item item) =>
        item.DamageType.GetType().Name.Contains("TrueMelee",StringComparison.OrdinalIgnoreCase);

    internal void TrackWeapon(Projectile p,Item item) {
        if (!active || !fighting || item.damage<=0 || samples.Count>=12 || p.minion || p.sentry ||
            p.aiStyle is ProjAIStyleID.Yoyo or ProjAIStyleID.Boomerang or ProjAIStyleID.Flail) return;
        if (item.CountsAsClass(DamageClass.Melee) || TrueMelee(item) || ProjectileID.Sets.IsAWhip[p.type])
            samples.Add(new(p.whoAmI,p.identity,p.type,Main.GameUpdateCount,History(item)));
    }

    // Query the game's collision routine along several rays. A held blade may
    // have a tiny projectile sprite and an entirely different damaging arc.
    float SwingRadius(Projectile p) {
        Vector2 ray=p.Center-Player.Center;
        if (ray.LengthSquared()<4) ray=p.velocity;
        float baseAngle=MathF.Atan2(ray.Y,ray.X);
        float far=0;
        for (int i=0;i<8;i++) {
            float a=baseAngle+i*MathHelper.PiOver4;
            Vector2 unit=new(MathF.Cos(a),MathF.Sin(a));
            for (int d=18;d<=416;d+=16) {
                if (d<=far) continue;
                Vector2 v=Player.Center+unit*d;
                if (p.Colliding(p.Hitbox,new Rectangle((int)v.X-8,(int)v.Y-8,16,16))) far=d;
            }
        }
        return far;
    }

    internal void ObserveAttacks() {
        if (!active || !fighting || samples.Count==0) return;
        bool probed=false;
        for (int i=samples.Count-1;i>=0;i--) {
            var s=samples[i];
            Projectile p=Main.projectile[s.Slot];
            int age=(int)(Main.GameUpdateCount-s.Time);
            if (age>45 || !p.active || p.identity!=s.Identity || p.type!=s.Type || p.owner!=Player.whoAmI) {
                samples.RemoveAt(i);
                continue;
            }
            if (!p.friendly || p.damage<=0) continue;
            Study info=s.Study;
            if (ProjectileID.Sets.IsAWhip[p.type]) {
                if (p.type!=Player.HeldItem.shoot) continue;
                whipPoints.Clear();
                Projectile.FillWhipControlPoints(p,whipPoints);
                foreach (Vector2 tip in whipPoints)
                    info.Reach=Math.Max(info.Reach,Vector2.Distance(Player.Center,tip));
                continue;
            }
            float distance=Vector2.Distance(p.Center,Player.Center);
            bool held=Player.heldProj==p.whoAmI || p.aiStyle is ProjAIStyleID.Spear
                or ProjAIStyleID.ShortSword or ProjAIStyleID.NightsEdge;
            if (!held && distance>Math.Max(205,info.Reach+40) && age>=3) {
                info.Travels=true;
                info.Speed=Math.Max(info.Speed,p.velocity.Length()*p.MaxUpdates);
                samples.RemoveAt(i);
                continue;
            }
            if (held || age>=6 && distance<100 && p.velocity.LengthSquared()<6) info.Local=true;
            if (info.Local && !probed && distance<=360) {
                probed=true;
                info.Reach=Math.Max(info.Reach,SwingRadius(p));
            }
        }
    }

    public override void OnHitNPCWithProj(Projectile proj,NPC target,NPC.HitInfo hit,int damageDone) {
        if (!active || !fighting) return;
        foreach (var s in samples) if (s.Slot==proj.whoAmI && s.Identity==proj.identity &&
                s.Study.Local && !s.Study.Travels) {
            float gap=Attack.Edge(Player.Center-target.Center,target.Size*.5f);
            if (gap<=420) s.Study.Reach=Math.Max(s.Study.Reach,gap);
        }
    }

    static Projectile Template(int type) => type>0 && ContentSamples.ProjectilesByType.TryGetValue(type,out var p) ? p : null;

    Weapon Describe(Item item) {
        int type=item.shoot;
        float speed=item.shootSpeed;
        if (item.useAmmo>0 && !Player.PickAmmo(item,out type,out speed,out _,out _,out _,dontConsume:true))
            return default;
        Projectile p=Template(type);
        int style=p?.aiStyle ?? -1;
        int animation=Math.Max(1,CombinedHooks.TotalAnimationTime(item.useAnimation,Player,item));
        bool sight=p?.tileCollide ?? true;
        if (p?.minion==true || p?.sentry==true || item.sentry)
            return new(p?.minion==true ? Style.Minion : Style.Sentry,1600,460,6,Sight:false);
        Study info=History(item);
        if (p!=null && ProjectileID.Sets.IsAWhip[type]) {
            float estimate=1.25f*item.useAnimation*speed*Player.whipRangeMultiplier;
            return Weapon.LimitedRange(Style.Whip,info.Reach>75 ? info.Reach : Math.Max(96,estimate),animation);
        }
        if (style==ProjAIStyleID.Yoyo && ProjectileID.Sets.YoyosMaximumRange[type]>0)
            return Weapon.LimitedRange(Style.Yoyo,ProjectileID.Sets.YoyosMaximumRange[type],animation);
        if (style==ProjAIStyleID.Flail)
            return Weapon.LimitedRange(Style.Flail,Math.Clamp(20*speed,112,320),animation);
        if (style==ProjAIStyleID.Boomerang)
            return Weapon.LimitedRange(Style.Throw,Math.Clamp(speed*28,135,560),animation,sight);

        bool melee=item.CountsAsClass(DamageClass.Melee) || TrueMelee(item);
        if (melee) {
            Weapon blade=Weapon.Sword(item.width,item.height,Player.GetAdjustedItemScale(item),animation,info.Arc);
            if (type<=0 && !item.noMelee && !info.Local && !info.Travels) return blade;
            if (style is ProjAIStyleID.Spear or ProjAIStyleID.ShortSword) {
                float reach=style==ProjAIStyleID.ShortSword ? 45 : Math.Max(86,blade.Reach*1.35f);
                return Weapon.LimitedRange(Style.Thrust,info.Reach>=28 ? info.Reach : reach,animation);
            }
            if (!info.Travels && (TrueMelee(item) || info.Local || type<=0 ||
                style is ProjAIStyleID.NightsEdge or ProjAIStyleID.HeldProjectile ||
                item.noMelee && speed<=2)) {
                float estimate=Math.Max(65,Math.Max(blade.Reach,p?.width*.6f ?? 0));
                return Weapon.LimitedRange(Style.Swing,info.Reach>=30 ? info.Reach : estimate,animation);
            }
            if (info.Travels && info.Speed>0)
                return Weapon.Projectile(Style.Shot,info.Speed,0,1,sight);
        }
        return Weapon.Projectile(item.CountsAsClass(DamageClass.Magic) ? Style.Magic : Style.Shot,
            speed,p?.timeLeft ?? 0,p?.MaxUpdates ?? 1,sight);
    }

    bool Eligible(Item item,int index) {
        if (item.IsAir || item.damage<=0 || item.useStyle==0 || item.pick+item.axe+item.hammer>0 ||
            item.createTile>=0 || item.createWall>=0 || item.ammo>0 ||
            item.mana>0 && Player.statMana<Player.GetManaCost(item) ||
            item.useAmmo>0 && !Player.HasAmmo(item)) return false;
        if (item.consumable && (index!=preferred || item.shoot<=0 || item.buffType>0 ||
            ProjectileID.Sets.Explosive[item.shoot] || Template(item.shoot)?.aiStyle==ProjAIStyleID.Explosive)) return false;
        return true;
    }

    void SelectWeapon() {
        tool=default;
        selected=-1;
        if (staffWait>0) staffWait--;
        if (Player.selectedItem>=10 || !Main.mouseItem.IsAir) return;
        if (Player.selectedItem!=autoSlot) preferred=Player.selectedItem;
        float best=0;
        int summon=-1;
        for (int i=0;i<3;i++) {
            Item w=Player.inventory[i];
            if (!Eligible(w,i)) continue;
            Projectile p=Template(w.shoot);
            if (p?.minion==true || p?.sentry==true || w.sentry) {
                if (staffWait>0 || p==null) continue;
                bool free=p.minion ? Player.slotsMinions+(p.minionSlots>0?p.minionSlots:1)<=Player.maxMinions+.001f
                    : Player.ownedProjectileCounts[w.shoot]==0 && CountTurrets()<Player.maxTurrets;
                if (free && (summon<0 || i==preferred)) summon=i;
                continue;
            }
            float score=Player.GetWeaponDamage(w)/(float)Math.Max(1,w.useTime);
            if (i==preferred) score=float.MaxValue;
            if (score>best) { selected=i; best=score; }
        }
        if (summon>=0 && (selected<0 || !Player.HeldItem.channel || !Player.channel)) selected=summon;
        if (selected<0) return;
        if (Player.itemAnimation==0 && Player.itemTime==0 && !Player.channel) {
            Player.selectedItem=selected;
            autoSlot=selected;
        }
        if (Player.selectedItem!=selected) { selected=-1; return; }
        tool=Describe(Player.HeldItem);
    }

    int CountTurrets() {
        int count=0;
        foreach (var p in Main.ActiveProjectiles) if (p.owner==Player.whoAmI && p.sentry) count++;
        return count;
    }

    bool ContinuousAttack() => selected>=0 && Player.selectedItem==selected &&
        tool.Kind!=Style.None && !tool.Summons && Player.CanAutoReuseItem(Player.HeldItem);

    void Fight(NPC enemy,Vector2 velocity,NPC boss) {
        Player.controlUseItem=false;
        bool continuous=ContinuousAttack();
        if (enemy==null) {
            if (!continuous) return;
            enemy=boss;
            velocity=boss.velocity;
            aimPoint=boss.Center;
        }
        if (Player.slotsMinions>0 || tool.Summons || tool.Kind==Style.Whip)
            Player.MinionAttackTargetNPC=lastFocus=enemy.whoAmI;
        if (selected<0 || tool.Kind==Style.None) return;
        Item w=Player.HeldItem;
        Vector2 origin=Player.Center;
        Vector2 aim=tool.Limited && tool.Speed<=0 ? aimPoint+velocity*Math.Min(6,tool.Windup) :
            Navigation.Intercept(origin,aimPoint,velocity,tool.Speed);
        if (tool.Close && nav.InReach && attack.Visible) {
            Vector2 predicted=origin+nav.StrikeAim;
            if (!tool.Sight || Collision.CanHitLine(origin,1,1,predicted,1,1)) aim=predicted;
            else aim=aimPoint;
        }
        if (tool.Summons) aim=origin+new Vector2(0,tool.Kind==Style.Sentry ? 0 : -20);
        Vector2 cursor=aim-Main.screenPosition;
        Main.mouseX=(int)cursor.X;
        Main.mouseY=(int)(Player.gravDir<0 ? Main.screenHeight-cursor.Y : cursor.Y);
        // Hold attack through dodges and gaps between reachable targets.
        if (continuous) {
            if (tool.Close) face=Math.Sign(aim.X-origin.X);
            Player.controlUseItem=true;
            if (Player.ItemAnimationEndingOrEnded && !Player.channel) Player.releaseUseItem=true;
            return;
        }
        bool ongoing=w.channel && Player.channel;
        bool can=(!tool.Sight || attack.Visible) && (nav.InReach || tool.Summons);
        if (tool.Close || tool.Summons || tool.Kind==Style.Flail ||
            w.channel && tool.Kind!=Style.Yoyo) can &= nav.SafeToStart;
        if (tool.Close && Player.itemAnimation>0) face=Math.Sign(aim.X-origin.X);
        if (ongoing && tool.Kind!=Style.Flail && !tool.Close) can=tool.Kind==Style.Yoyo || nav.SafeToStart;
        if (ongoing && tool.Kind==Style.Flail && Player.itemAnimation>0) can=false;
        if (!can) return;
        if (tool.Close) face=Math.Sign(aim.X-origin.X);
        QueueAttack(w);
    }

    void QueueAttack(Item w) {
        // ItemCheck decrements animation BEFORE testing the next press.
        // Queue on the last frame, leaving reuseDelay and all use limits to Terraria.
        bool repeat=tool.Close || w.CountsAsClass(DamageClass.Melee) || TrueMelee(w);
        bool press=Player.itemAnimation==0 || repeat && Player.ItemAnimationEndingOrEnded && !w.channel;
        Player.controlUseItem=w.channel || press;
        if (press) {
            Player.releaseUseItem=true;
            if (tool.Summons) staffWait=45;
        }
    }

    bool restoreDirection,moveLeft,moveRight;
    public override bool PreItemCheck() {
        // A backswing must not force movement toward the boss.
        if (active && fighting && face!=0 && Player.selectedItem==selected) {
            Player.ChangeDir(face);
            // ItemCheck_StartActualUse can face the walking direction again.
            // Movement has already run. Hide only the conflicting input during ItemCheck.
            if (Player.controlUseItem && Player.ItemAnimationEndingOrEnded &&
                (Player.HeldItem.useTurnOnAnimationStart || Player.grappling[0]>=0)) {
                moveLeft=Player.controlLeft;
                moveRight=Player.controlRight;
                restoreDirection=true;
                Player.controlLeft=Player.controlRight=false;
            }
        }
        return true;
    }

    public override void PostItemCheck() {
        if (!restoreDirection) return;
        Player.controlLeft=moveLeft;
        Player.controlRight=moveRight;
        restoreDirection=false;
    }
}
