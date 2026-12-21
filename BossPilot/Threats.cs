using System;
using System.Collections.Generic;
using System.Reflection;
using Terraria.DataStructures;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

public partial class Pilot {
    readonly ShapeMap zones=new();
    readonly Dictionary<Type,bool> baseLaser=new();
    readonly HashSet<int> ignoredShape=new();
    readonly Dictionary<Type,bool> customCollision=new();
    BeamTrace[] beamTrace;
    bool queenColumn,movesNormally;
    int queenIndex;

    void ScanStart(NPC anchor) {
        zones.Reset();
        rays.Clear();
        queenColumn=false;
        queenIndex=anchor?.type==NPCID.QueenSlimeBoss ? anchor.whoAmI : NPC.FindFirstNPC(NPCID.QueenSlimeBoss);
        if (beamTrace==null || beamTrace.Length!=Main.maxProjectiles)
            beamTrace=new BeamTrace[Main.maxProjectiles];
    }

    bool IsBaseLaser(ModProjectile mod) {
        if (mod==null) return false;
        Type type=mod.GetType();
        if (baseLaser.TryGetValue(type,out bool value)) return value;
        for (Type b=type;b!=null;b=b.BaseType)
            if (b.Name=="BaseLaserbeamProjectile") return baseLaser[type]=true;
        return baseLaser[type]=false;
    }

    static float ReadValue(ModProjectile mod,string field,float fallback) {
        var info=mod.GetType().GetProperty(field);
        return info?.GetValue(mod) is float v && float.IsFinite(v) ? v : fallback;
    }

    void Crystal(Projectile p) {
        // Crystal aim is stored on the ModProjectile, not in velocity.
        int time=(int)p.ai[1];
        if (time>64 || time<19) return;
        float a=ReadValue(p.ModProjectile,"AimDirection",
            MathF.Atan2(Player.Center.Y-p.Center.Y,Player.Center.X-p.Center.X));
        rays.Add(FireRay.Crystal(p.Center,p.ai[0],a,time));
    }

    void Column(Projectile p) {
        queenColumn=true;
        Vector2 motion=Vector2.Zero;
        if (queenIndex>=0)
            motion.X=2*Math.Sign(Player.Center.X-Main.npc[queenIndex].Center.X);
        Vector2 direction=p.velocity.LengthSquared()>.001f ? Vector2.Normalize(p.velocity) : Vector2.UnitY;
        for (int side=-1;side<=1;side+=2)
            rays.Add(new FireRay(p.Center,direction*side,motion,0,p.timeLeft,
                Radius:Math.Max(135,p.width*.5f),Length:Math.Max(0,p.ai[1]),Growth:180,Limit:5000));
    }

    void Blade(Projectile p) {
        int delay=Math.Max(0,24-(int)p.localAI[0]);
        float speed=16*ReadValue(p.ModProjectile,"FlySpeedFactor",1);
        Vector2 velocity=p.velocity.LengthSquared()>.01f ? p.velocity :
            new Vector2(MathF.Cos(p.ai[0]),MathF.Sin(p.ai[0]))*speed;
        velocity*=p.MaxUpdates;
        int last=(p.timeLeft+p.MaxUpdates-1)/p.MaxUpdates;
        // Incoming blades dissolve at the column, while outgoing ones pass through it.
        if (queenIndex>=0 && p.localAI[1]==0 && Math.Abs(velocity.X)>1) {
            float travel=(Main.npc[queenIndex].Center.X-p.Center.X)/velocity.X;
            if (travel>0) last=Math.Min(last,delay+(int)Math.Ceiling(travel));
        }
        threats.Add(new(p.Center,velocity,Player.Size*.5f+new Vector2(16,12),Wait:delay,Last:last));
    }

    bool ReadSpecial(Projectile p) {
        if (p.ModProjectile?.Mod.Name=="CalamityOverhaul" && ReadOverhaul(p)) return true;
        if (ReadRay(p)) return true;
        var mod=p.ModProjectile;
        bool infernum=mod?.Mod.Name=="InfernumMode";
        if (infernum && mod.Name=="SpinningLaserCrystal") {
            Crystal(p);
            return p.damage<=0;
        }
        if (!p.hostile || p.damage<=0) return true;
        if (infernum && mod.Name=="HallowBladeLaserbeam") { Column(p); return true; }
        if (infernum && mod.Name=="HallowBlade") { Blade(p); return true; }
        if (IsBaseLaser(mod) && p.velocity.LengthSquared()>1e-9f) {
            bool hallow=infernum && mod.Name=="HallowLaserbeam";
            Vector2 dir=Vector2.Normalize(p.velocity);
            var trace=beamTrace[p.whoAmI].Read(Main.GameUpdateCount,HashCode.Combine(p.identity,p.type),
                p.Center,dir);
            float length=hallow ? 2600 : p.localAI[1];
            if (length<8) length=ReadValue(mod,"MaxLaserLength",0);
            if (length>0) {
                int armed=hallow ? Math.Max(0,2-(int)p.localAI[0]) :
                    ProjectileLoader.CanDamage(p)==false ? 8 : 0;
                float width=Math.Max(9,p.Size.Length()*.5f*Math.Max(.55f,p.scale));
                rays.Add(new(p.Center,dir,trace.Drift,armed,(p.timeLeft+p.MaxUpdates-1)/p.MaxUpdates,
                    Radius:width,Length:length,Spin:trace.Turn));
                return true;
            }
        }
        if((p.aiStyle==ProjAIStyleID.Explosive || ProjectileID.Sets.Explosive[p.type]) &&
            p.width<96 && p.height<96) {
            int updates=Math.Max(1,p.MaxUpdates);
            Vector2 motion=ProjectileLoader.ShouldUpdatePosition(p)?p.velocity*updates:default;
            var blast=AttackPreview.Blast(p.Center,motion,(p.Size+Player.Size)*.5f,p.timeLeft,updates);
            if(blast.HasValue) threats.Add(blast.Value);
        }
        if (ProjectileLoader.CanDamage(p)==false) return true;

        // Ask the engine about damage OUTSIDE the sprite, including vanilla
        // deathrays and custom collision hooks on otherwise ordinary shots.
        damageBox=DamageBox(p);
        movesNormally=ProjectileLoader.ShouldUpdatePosition(p);
        Vector2 v=movesNormally ? p.velocity*p.MaxUpdates : Vector2.Zero;
        if (!ExtendsOutside(p,damageBox,v)) return false;
        zones.Add(new Shape(p,damageBox),v,(p.timeLeft+p.MaxUpdates-1)/p.MaxUpdates,ProjectileHarm(p));
        return true;
    }

    Rectangle damageBox;
    // Terraria 1.4.4 applies vanilla adjustments and every ModProjectile and
    // GlobalProjectile ModifyDamageHitbox hook here. Do not apply them twice.
    static readonly Func<Projectile,Rectangle> engineBox=typeof(Projectile)
        .GetMethod("Damage_GetHitbox",BindingFlags.NonPublic|BindingFlags.Instance,null,Type.EmptyTypes,null)
        ?.CreateDelegate<Func<Projectile,Rectangle>>();
    static Rectangle DamageBox(Projectile p) {
        if (engineBox!=null) return engineBox(p);
        Rectangle box=p.Hitbox;
        ProjectileLoader.ModifyDamageHitbox(p,ref box);
        return box;
    }

    bool Ordinary(Projectile p,Rectangle box,bool moving) =>
        !(p.ModProjectile?.Mod.Name=="CalamityOverhaul" && OverhaulLine(p.ModProjectile.Name)) &&
        moving && p.velocity.LengthSquared()>.001f && !ignoredShape.Contains(p.type) &&
        box.Width is >0 and <=96 && box.Height is >0 and <=96 &&
        p.width<=96 && p.height<=96 && !IsBaseLaser(p.ModProjectile) &&
        p.ModProjectile?.Name is not ("FireBeamTelegraph" or "FireBeamWoF" or "SpinningLaserCrystal"
            or "HallowBladeLaserbeam" or "HallowBlade");

    bool ExtendsOutside(Projectile p,Rectangle box,Vector2 v) {
        var mod=p.ModProjectile;
        var area=new Rectangle((int)Player.Center.X-940,(int)Player.Center.Y-760,1880,1520);
        if (v.LengthSquared()>1)
            area=Rectangle.Union(area,new Rectangle(area.X-(int)(v.X*32),area.Y-(int)(v.Y*32),area.Width,area.Height));
        if (!p.Colliding(box,area)) return false;
        bool reaches=Hits(area.Left,area.Top,box.Left-3,area.Bottom) ||
            Hits(box.Right+3,area.Top,area.Right,area.Bottom) ||
            Hits(area.Left,area.Top,area.Right,box.Top-3) ||
            Hits(area.Left,box.Bottom+3,area.Right,area.Bottom);
        if (!reaches && mod!=null && Math.Max(box.Width,box.Height)>=120) {
            Type type=mod.GetType();
            if (!customCollision.TryGetValue(type,out bool custom)) {
                var method=type.GetMethod(nameof(ModProjectile.Colliding),new[]{typeof(Rectangle),typeof(Rectangle)});
                custom=method!=null && method.DeclaringType!=typeof(ModProjectile);
                customCollision[type]=custom;
            }
            reaches=custom;
        }
        return reaches;
        bool Hits(int x,int y,int right,int bottom) {
            var region=Rectangle.Intersect(area,new Rectangle(x,y,Math.Max(0,right-x),Math.Max(0,bottom-y)));
            return region.Width>0 && region.Height>0 && p.Colliding(box,region);
        }
    }
    sealed class Shape : IShape {
        readonly Projectile p;
        readonly Rectangle box;
        public Shape(Projectile source,Rectangle hitbox) { p=source; box=hitbox; }
        bool failed;
        public bool Hits(Rectangle rect) {
            if (!failed) {
                try { return p.Colliding(box,rect); }
                catch (Exception) { failed=true; }
            }
            return box.Intersects(rect);
        }
    }
    void IgnoreGeometry(Projectile p,Exception e) {
        if (ignoredShape.Add(p.type)) Mod.Logger.Warn($"Pilot fallback to rectangle for {p.type}: {e.Message}");
    }
    bool Scan(Projectile p) {
        damageBox=p.Hitbox;
        movesNormally=true;
        if (ignoredShape.Contains(p.type)) return false;
        try {
            int r=rays.Count,h=threats.Count;
            bool handled=ReadSpecial(p);
            if((rays.Count>r || threats.Count>h) && p.ModProjectile?.Name is not
                ("FireBeamTelegraph" or "PrimeTelegraphLine" or "DestroyerStrikeTelegraph" or "SpinningLaserCrystal")) {
                var hit=ProjectileHarm(p);
                for(;r<rays.Count;r++) rays[r]=rays[r] with {Hit=hit};
                for(;h<threats.Count;h++) if(!threats[h].Projected) threats[h]=threats[h] with {Hit=hit};
            }
            return handled;
        }
        catch (Exception e) {
            IgnoreGeometry(p,e);
            return false;
        }
    }
}

// Capture the actual muzzle even if the projectile moves several times before
// the next scan. In single player a slot and identity can both be reused.
public sealed class ShotObserver : GlobalProjectile {
    public override void PostAI(Projectile projectile) {
        if(Main.netMode==NetmodeID.SinglePlayer && projectile.owner==Main.myPlayer &&
            Main.myPlayer<Main.maxPlayers && Main.projHook[projectile.type])
            Main.LocalPlayer.GetModPlayer<Pilot>().ObserveHook(projectile);
    }
    public override void OnSpawn(Projectile projectile,IEntitySource source) {
        if (Main.netMode!=NetmodeID.SinglePlayer || Main.myPlayer>=Main.maxPlayers ||
            !Main.LocalPlayer.active) return;
        int emitter=source is EntitySource_Parent {Entity:NPC npc} ? npc.whoAmI : -1;
        var pilot=Main.LocalPlayer.GetModPlayer<Pilot>();
        pilot.Spawned(projectile,emitter);
        if(source is EntitySource_Parent {Entity:Projectile parent})
            pilot.LinkSplit(projectile,parent);
    }
}

public partial class Pilot {
    readonly record struct Birth(uint Tick,int Type,int Identity,int Source,Vector2 Center,bool Seen=false,SplitTracker.Parent Parent=default);
    MotionTrace[] motions;
    SplitTracker splits;
    Birth[] births;
    Footprint[] footprints;
    readonly StreamTracker streams=new();

    internal void Spawned(Projectile p,int source) {
        int slot=p.whoAmI;
        if (!active || !fighting || !tracking || (uint)slot>=(uint)shots.Length) return;
        motions[slot]=default;
        footprints[slot]=default;
        shots[slot]=default;
        births[slot]=new(Main.GameUpdateCount,p.type,p.identity,source,p.Center);
    }

    internal void LinkSplit(Projectile child,Projectile parent) {
        if(!active || !fighting || !tracking || child.whoAmI==parent.whoAmI ||
            (uint)child.whoAmI>=births.Length || (uint)parent.whoAmI>=births.Length) return;
        var birth=births[parent.whoAmI];
        if(birth.Type!=parent.type || birth.Identity!=parent.identity) return;
        ref Birth fragment=ref births[child.whoAmI];
        fragment=fragment with {Parent=new(parent.type,parent.whoAmI,parent.identity,
            birth.Tick,Main.GameUpdateCount,parent.velocity)};
    }

    void TrackHazard(Projectile p,Vector2 origin,int lookahead) {
        int slot=p.whoAmI, updates=Math.Max(1,p.MaxUpdates);
        Vector2 v=movesNormally ? p.velocity*updates : Vector2.Zero;
        Rectangle box=damageBox;
        Vector2 size=new(box.Width,box.Height);
        Vector2 center=new Vector2(box.X,box.Y)+size*.5f;
        if (Vector2.Distance(origin,center)>940+v.Length()*lookahead+size.Length()) return;
        int key=HashCode.Combine(p.identity,p.type,p.owner,updates);
        uint tick=Main.GameUpdateCount;
        ref Trajectory track=ref shots[slot];
        Vector2 accel=track.Observe(tick,key,p.Center,v,origin);
        Expansion growth=footprints[slot].Read(tick,key,size*.5f);
        // These two flames have a known 60-update growth phase. Other mods
        // use measured growth and the same generic stream predictor.
        if (p.ModProjectile?.FullName is "CalamityMod/Shadowflamethrower" or "CalamityMod/CursedFire" &&
            p.ai[0] is >=0 and <=70 && p.width==10 && p.height==10 &&
            box.Width==box.Height && box.Width==10+2*Expansion.Padding((int)p.ai[0]))
            growth=new(default,(int)p.ai[0],updates);

        ShotMotion model=motions[slot].Read(tick,key,center,v,track.Turn);
        if (p.ModProjectile?.Mod.Name=="CalamityOverhaul") {
            switch(p.ModProjectile.Name) {
                case "Fireball":
                    model=new ShotMotion { Fireball=true,Age=(int)p.ai[0] };
                    break;
                case "DestroyerBolt" when p.ai[1]==1:
                    model=default;
                    model.BoltLimit=1.6f*(p.localAI[0]>0?p.localAI[0]:p.velocity.Length())*updates;
                    break;
                case "RetinazerLaser":
                    // Allow for rounding and a direction change by the player
                    // between the two or three projectile steps.
                    size+=new Vector2(8);
                    break;
            }
        }
        var shot=new Hazard(center,v,(size+Player.Size)*.5f,Accel:model.Integrates?default:accel,Turn:model.Integrates?0:track.Turn,
            Passable:Ordinary(p,box,movesNormally),Last:(int)Math.Ceiling(p.timeLeft/(double)updates),
            Growth:growth,Updates:updates,Model:model,Hit:ProjectileHarm(p));
        threats.Add(shot);

        ref Birth birth=ref births[slot];
        if (birth.Type!=p.type || birth.Identity!=p.identity || !movesNormally ||
            ignoredShape.Contains(p.type) || IsBaseLaser(p.ModProjectile)) return;
        splits.Predict(p.type,tick,birth.Tick,shot,threats);
        if (!birth.Seen && unchecked(tick-birth.Tick)<=1) {
            splits.Observe(birth.Parent,shot);
            if(birth.Source<0 && birth.Parent==default) {
                // Some mods omit the NPC parent. Attribute only an unambiguous
                // muzzle, never a shot between two overlapping bosses.
                int source=-1;
                foreach(int npc in emitters) {
                    if(!rhythms[npc].NearMuzzle(birth.Center,Main.npc[npc].Size)) continue;
                    if(source>=0) { source=-1; break; }
                    source=npc;
                }
                if(source>=0) birth=birth with {Source=source};
            }
            if((uint)birth.Source<(uint)rhythms.Length)
                rhythms[birth.Source]?.Fired(tick,p.type,shot,origin);
            streams.Observe(p.type,birth.Source,birth.Center+(center-p.Center),shot,origin);
            birth=birth with {Seen=true};
        } else if (birth.Seen && unchecked(tick-birth.Tick)<=18)
            streams.Learn(p.type,birth.Source,growth.Rate);
    }
}
