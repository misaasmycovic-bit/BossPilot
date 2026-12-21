using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.GameInput;
using Terraria.Localization;

namespace BossPilot;

public class BossPilot : Mod {
    internal static ModKeybind Toggle;
    public override void Load() => Toggle = KeybindLoader.RegisterKeybind(this,"TogglePilot","F6");
    public override void Unload() => Toggle = null;
}

public partial class Pilot : ModPlayer, ITerrain {
    ReplayHistory history;
    static byte ReplayTile(int x,int y) {
        if(!WorldGen.InWorld(x,y,1)) return 16;
        Tile t=Main.tile[x,y];
        int bits=t.LiquidAmount>0 && t.LiquidType==LiquidID.Lava ? 4 : 0;
        if(t.HasUnactuatedTile) {
            if(Main.tileSolidTop[t.TileType]) {
                if(t.TileFrameY==0) bits|=2;
            } else if(Main.tileSolid[t.TileType]) {
                bits|=1;
                if(t.IsHalfBlock || (int)t.Slope!=0) bits|=8;
            }
        }
        return (byte)bits;
    }
    readonly List<Nearby> nearby=new();
    bool active, fighting;
    internal bool UseMeters => active && fighting && missing==0 && lockedNpc>=0 && Main.npc[lockedNpc].active && !Main.npc[lockedNpc].dontTakeDamage;
    int missing, heal, dash, lastX;
    readonly List<Hazard> threats = new();
    readonly Navigation nav = new();
    readonly RouteMemory route=new();
    Trajectory[] shots, enemies;
    BodyMotion[] bodies;
    Windup[] windups;
    BossRhythm[] rhythms;
    readonly List<int> emitters=new();
    readonly EscapePlanner escapePlanner=new();
    bool tracking;
    int hits, teleportTicks, kingWidth;
    int kingIndex = -1;
    Vector2 teleportOrigin;
    NPC damageBoss;
    void Stop() {
        if (active && fighting) Main.NewText(Language.GetTextValue("Mods.BossPilot.Finish",hits));
        else if (active) Main.NewText("Boss Pilot OFF");
        route.Clear();
        history=null;
        if (active) { EndCombat(); ResetSurvival(); }
        damageBoss=null;
        active = fighting = false;
    }
    public override void OnEnterWorld() {
        route.Clear();
        active=fighting=observed=false;
        hookSlot=-1;
        ignoreUntil=0;
        mobilityProfile=new();
    }
    public override void UpdateDead() => Stop();
    public override void ProcessTriggers(TriggersSet triggers) {
        if (Main.netMode != NetmodeID.SinglePlayer || !BossPilot.Toggle.JustPressed) return;
        if (active) { Stop(); return; }
        ResetSurvival();
        route.Clear();
        history=new();
        BeginCombat();
        active = true;
        damageBoss=null;
        shieldTicks=0;
        hits = teleportTicks = kingWidth = 0;
        kingIndex = -1;
        haveFloor = tracking = dropping = false;
        fighting = false;
        missing = heal = dash = lastX = 0;
        Main.NewText("Boss Pilot ON");
    }

    static bool Boss(NPC n) => n.boss || NPCID.Sets.ShouldBeCountedAsBoss[n.type];
    static bool Part(NPC n) => Boss(n) || n.type is NPCID.WallofFleshEye or NPCID.TheDestroyerBody or NPCID.TheDestroyerTail || (n.realLife >= 0 && n.realLife < Main.maxNPCs &&
        Main.npc[n.realLife].active && Boss(Main.npc[n.realLife]));

    static int Family(NPC n) => n.realLife>=0 ? n.realLife : n.whoAmI;

    // A worm or slime can be only partially above ground. Check points inside
    // the exposed hitbox before rejecting its entire firing lane.
    static bool AimPoint(Vector2 player,NPC enemy,out Vector2 point) {
        Vector2 center=enemy.Center;
        point=center;
        if (Collision.CanHitLine(player,1,1,center,1,1)) return true;
        Vector2 half=enemy.Size*.45f;
        Vector2 near=Vector2.Clamp(player,center-half,center+half);
        if (Collision.CanHitLine(player,1,1,near,1,1)) { point=near; return true; }
        Vector2 top=new(center.X,center.Y-half.Y);
        if (Collision.CanHitLine(player,1,1,top,1,1)) { point=top; return true; }
        return false;
    }

    void InitializeTracking() {
        if (!tracking || shots.Length != Main.maxProjectiles || enemies.Length != Main.maxNPCs) {
            shots = new Trajectory[Main.maxProjectiles];
            motions = new MotionTrace[Main.maxProjectiles];
            splits=new();
            footprints = new Footprint[Main.maxProjectiles];
            births = new Birth[Main.maxProjectiles];
            streams.Clear();
            StartOverhaul();
            enemies = new Trajectory[Main.maxNPCs];
            rhythms = new BossRhythm[Main.maxNPCs];
            windups = new Windup[Main.maxNPCs];
            bodies = new BodyMotion[Main.maxNPCs];
            tracking = true;
        }
    }

    public override void SetControls() {
        if (shieldTicks>0) shieldTicks=ShieldMoving ? shieldTicks-1 : 0;
        face=0;
        hookAim=false;
        attack=default;
        if (!active || Main.netMode != NetmodeID.SinglePlayer || Player.dead ||
            Main.playerInventory || Main.mapFullscreen || Main.drawingPlayerChat ||
            !string.IsNullOrEmpty(Main.npcChatText) || Player.CCed || !Main.hasFocus) {
            route.Clear();
            if (active) { shieldTicks=0; ReleaseRide(); ReleaseHook(); }
            return;
        }
        Vector2 origin = Player.Center;
        NPC anchor = null, target = null;
        Vector2 targetSpeed=default;
        bool visible=false;
        foreach (NPC n in Main.ActiveNPCs) {
            if (!Boss(n)) continue;
            float range=Vector2.Distance(origin,n.Center);
            if (n.type==NPCID.WallofFlesh && range<6000) { anchor=n; break; }
            if (range<6000 && (anchor==null || range<Vector2.Distance(origin,anchor.Center))) anchor=n;
        }
        if (anchor==null && !fighting) return;
        if (anchor!=null) {
            fighting=true;
            damageBoss=anchor;
            SelectWeapon();
        }
        float best = float.MaxValue;
        nearby.Clear();
        threats.Clear();
        bool checkSlot=Player.immune && Player.immuneTime>0 ||
            Player.hurtCooldowns!=null && Array.Exists(Player.hurtCooldowns,t=>t>0);
        InitializeTracking();
        BeginThreats();
        emitters.Clear();
        bool descending=Player.wingsLogic>0 ? Player.wingTime<=48*Math.Max(1,mobilityProfile.Model.WingDrain) :
            Player.rocketBoots>0 && Player.rocketTime<=48;
        int lookahead=Navigation.PositionHorizon;
        foreach (NPC n in Main.ActiveNPCs) {
            float d = Vector2.Distance(origin,n.Center);
            if (n.friendly || d > 6000) continue;
            if(d<=1600) nearby.Add(new(false,n.whoAmI,n.whoAmI,n.type,n.damage,
                n.Center,n.velocity,n.Size,n.ai[0],n.ai[1],n.ai[2],n.ai[3]));
            bool king = n.type == NPCID.KingSlime;
            bool part=Part(n);
            bool follower=n.realLife>=0 && n.realLife!=n.whoAmI || n.type is NPCID.TheDestroyerBody or NPCID.TheDestroyerTail;
            Vector2 velocity=bodies[n.whoAmI].Read(Main.GameUpdateCount,n.type,n.Center,n.velocity,follower || part && n.velocity.LengthSquared()<.04f);
            // Allow for re-expansion during the teleport even if contact damage is
            // temporarily disabled. The real destination can vary with boss AI.
            int prior=threats.Count;
            Anticipate(n,velocity);
            if(part && !follower && !king && d<1600) {
                var hint=windups[n.whoAmI].Observe(Main.GameUpdateCount,n.type,n.whoAmI,n.Center,
                    velocity,new(n.ai[0],n.ai[1]),origin,Player.velocity,(n.Size+Player.Size)*.5f);
                var rhythm=rhythms[n.whoAmI]??=new();
                if(rhythm.Begin(Main.GameUpdateCount,n.type,n.ai[0],n.dontTakeDamage,n.Center,velocity,
                    origin,(n.Size+Player.Size)*.5f,hint.HasValue)) {
                    streams.Forget(n.whoAmI);
                    windups[n.whoAmI]=default;
                } else if(hint.HasValue && threats.Count==prior) threats.Add(hint.Value);
                emitters.Add(n.whoAmI);
            }
            if ((n.damage > 0 || king) && d < 940 + lookahead * velocity.Length() + n.Size.Length()) {
                Rectangle contact=n.Hitbox;
                int cooldown=n.type is >=396 and <=398 or 400 or 401 or 636 ?
                    ImmunityCooldownID.Bosses : ImmunityCooldownID.General;
                bool confirmed=checkSlot &&
                    CombinedHooks.CanNPCHitPlayer(n,Player,ref cooldown);
                float multiplier=1;
                NPC.GetMeleeCollisionData(Player.Hitbox,n.whoAmI,ref cooldown,ref multiplier,ref contact);
                Vector2 bodyCenter=contact.Width>0 && contact.Height>0 ? contact.Center.ToVector2() : n.Center;
                Vector2 size=contact.Width>0 && contact.Height>0 ? contact.Size() : n.Size;
                if (king && n.whoAmI == kingIndex && kingWidth > size.X)
                    size *= kingWidth/Math.Max(1,size.X);
                threats.Add(new Hazard(bodyCenter,velocity,(size+Player.Size)*.5f,
                    part,king || n.aiStyle == NPCAIStyleID.Slime && !n.noGravity,king,
                    enemies[n.whoAmI].Observe(Main.GameUpdateCount,n.type,n.Center,velocity),Contact:true,Npc:n.whoAmI,Family:Family(n),
                    Hit:new((int)Math.Ceiling(n.damage*multiplier),confirmed?Category(cooldown):Channel.Unknown,Source:-1-n.whoAmI)));
            }
            else if (descending && part && n.damage<=0) {
                // A boss can switch contact back on before we touch down.
                threats.Add(new Hazard(n.Center,velocity,(n.Size+Player.Size)*.5f,
                    Boss:true,LandingOnly:true));
            }
            if (d > 3000 || !n.CanBeChasedBy()) continue;
            if (!part && d > 1200) continue;
            // Intercept nearby attackers (e.g. Servants of Cthulhu) instead of
            // always shooting through them at a distant or obstructed boss.
            Vector2 relative = (Player.velocity - velocity) * 22;
            bool charging = !part && n.damage > 0 && d < 330 &&
                Navigation.Crosses(origin - n.Center + relative,relative,
                    (Player.Size + n.Size)*.5f + new Vector2(22));
            float now=Attack.Edge(n.Center-origin,n.Size*.5f);
            float future=Attack.Edge(n.Center-origin-(Player.velocity-velocity)*Math.Min(10,tool.Windup),n.Size*.5f);
            float cost=.58f*now+.42f*future+(part ? 0 : charging ? 60 : 3200);
            if (anchor?.type==NPCID.WallofFlesh && n.type==NPCID.WallofFleshEye) cost-=130;
            if (lockedNpc==n.whoAmI) cost-=tool.Close ? 14 : 50;
            if (cost>=best) continue;
            Vector2 point=n.Center;
            bool line=!tool.Sight || AimPoint(origin,n,out point);
            if (!line) cost+=950;
            if (cost<best) { best=cost; target=n; targetSpeed=velocity; visible=line; aimPoint=point; }
        }
        if (anchor == null) {
            if (++missing > 180) { Stop(); return; }
        } else {
            fighting = true;
            missing = 0;
        }
        ScanStart(anchor);
        streams.Begin(Main.GameUpdateCount);
        foreach (Projectile p in Main.ActiveProjectiles) {
            if(p.hostile && Vector2.DistanceSquared(origin,p.Center)<=1600*1600)
                nearby.Add(new(true,p.whoAmI,p.identity,p.type,p.damage,p.Center,p.velocity,p.Size,
                    p.ai[0],p.ai[1],p.ai[2],0));
            if (Scan(p)) continue;
            if (!p.hostile || p.damage <= 0) continue;
            TrackHazard(p,origin,lookahead);
        }
        foreach(int slot in emitters) rhythms[slot].Predict(slot,origin,Player.velocity,threats);
        streams.Predict(threats,origin,Player.velocity);
        if (anchor == null) {
            // Lingering attacks can outlast the boss or bridge a phase change.
            if (zones.Any || threats.Count!=0 || rays.Count!=0 || rideTicks>0 || hookTicks>0) Steer(null);
            Player.controlUseItem = false;
            return;
        }
        if (--heal <= 0 && Player.potionDelay <= 0 && Player.statLife < Player.statLifeMax2*.55f) {
            Player.QuickHeal();
            heal = 45;
        }
        lockedNpc=target?.whoAmI ?? -1;
        if (target!=null && tool.Kind!=Style.None)
            attack=new(tool,target.Center,targetSpeed,target.Size*.5f,target.whoAmI,visible,Family(target));
        Steer(anchor);
        if (!hookAim) Fight(target,targetSpeed,anchor);
    }

    bool haveFloor, dropping;
    float dropStart, dropTarget;
    Vector2 floor;

    // Probe individual rows so that a platform also counts as a landing.
    static bool Support(float x, float feet, int depth) {
        int col = (int)(x/16);
        for (int row=(int)((feet-5)/16); row*16 <= feet+depth; row++) {
            if (!WorldGen.InWorld(col,row,2)) return false;
            Tile tile = Main.tile[col,row];
            if (tile.HasUnactuatedTile &&
                (Main.tileSolidTop[tile.TileType] ? tile.TileFrameY == 0 : Main.tileSolid[tile.TileType])) return true;
        }
        return false;
    }

    // SetControls runs before equipment bonuses are applied for the current tick.
    // Cache the actual movement stats from the preceding tick.
    float speed, acceleration, brake, jumpSpeed, gravity, maxFall;
    int jumpLength;
    public override void PostUpdateRunSpeeds() {
        if (Player.whoAmI != Main.myPlayer) return;
        speed = Math.Max(Player.maxRunSpeed,Player.accRunSpeed);
        acceleration = Player.runAcceleration;
        brake = Player.runSlowdown;
        jumpSpeed = Terraria.Player.jumpSpeed;
        jumpLength = Terraria.Player.jumpHeight;
        gravity = Player.gravity;
        maxFall = Player.maxFallSpeed;
    }

    Vector2 ITerrain.Clip(Vector2 center, Vector2 velocity, bool through) =>
        Collision.TileCollision(center-Player.Size*.5f,velocity,Player.width,Player.height,through,through);

    bool ITerrain.Open(Vector2 center) =>
        !Collision.SolidCollision(center-Player.Size*.5f,Player.width,Player.height) &&
        !Collision.LavaCollision(center-Player.Size*.5f,Player.width,Player.height);
    bool ITerrain.Sight(Vector2 from,Vector2 to) => Collision.CanHitLine(from,1,1,to,1,1);

    bool ITerrain.Clear(float x, float feet) => Clear(x,feet);
    bool Clear(float x, float feet) {
        // Require headroom and reject lava, including shallow pools.
        Vector2 top = new(x-Player.width*.5f,feet-Player.height-32);
        return !Collision.SolidCollision(top,Player.width,Player.height+32) &&
               !Collision.LavaCollision(top,Player.width,Player.height+32);
    }

    bool ITerrain.TryDrop(Vector2 center, out float landing) {
        landing = 0;
        if (Player.gravDir != 1 || Player.mount.Active || Player.pulley || dropping) return false;
        int col = (int)(center.X/16), row = (int)Math.Round(Player.Bottom.Y/16);
        if (Math.Abs(row*16-Player.Bottom.Y)>1 || !WorldGen.InWorld(col,row,22)) return false;
        Tile tile = Main.tile[col,row];
        if (!tile.HasUnactuatedTile || !Main.tileSolidTop[tile.TileType] || tile.TileFrameY!=0) return false;
        for (int offset=1;offset<=20;offset++) {
            Tile below = Main.tile[col,row+offset];
            if (below.LiquidAmount>0 && below.LiquidType==LiquidID.Lava) return false;
            if (!below.HasUnactuatedTile || !(Main.tileSolidTop[below.TileType] ?
                    below.TileFrameY==0 : Main.tileSolid[below.TileType])) continue;
            landing = (row+offset)*16;
            if (offset < 4) return false;
            for (int i=-3;i<=3;i++) {
                float x = center.X+i*16;
                if (!Support(x,landing,4) || !Clear(x,landing)) return false;
            }
            return true;
        }
        return false;
    }

    bool ITerrain.Support(float x, float y, int depth) => Support(x,y,depth);

    void Steer(NPC enemy) {
        Vector2 feet = Player.Bottom;
        bool grounded = Player.velocity.Y == 0 && (Support(feet.X,feet.Y,10) ||
            Support(feet.X - Player.width*.45f,feet.Y,10) || Support(feet.X + Player.width*.45f,feet.Y,10));
        if (dropping && (feet.Y > dropStart + 2 || feet.Y < dropStart - 2 || !grounded)) {
            if (feet.Y > dropStart) {
                floor = new(feet.X,dropTarget);
                haveFloor = true;
            }
            dropping = false;
        }
        if (haveFloor && Vector2.DistanceSquared(feet,floor) > 1200*1200) haveFloor = false;
        if (grounded && (!haveFloor || feet.Y <= floor.Y + 48 || Math.Abs(feet.X-floor.X) < 8)) {
            floor = feet;
            haveFloor = true;
        }
        if (dash > 0) dash--;
        ReadDash(out float dashSpeed,out bool shield);
        int readyIn=Math.Max(dash,Player.dashDelay);
        bool canDash=Player.dashDelay>=0 && !Player.mount.Active && !Player.pulley &&
            !Player.tongued && Player.grappling[0]<0 && hookTicks==0 && !Player.controlHook;
        if (enemy?.type == NPCID.KingSlime) {
            // Vanilla uses state 5. A rapid size decrease also catches modified AI.
            if (kingIndex != enemy.whoAmI) {
                kingIndex = enemy.whoAmI;
                kingWidth = enemy.width;
            }
            kingWidth = Math.Max(enemy.width,kingWidth - 1);
            if (teleportTicks == 0 && (enemy.ai[1] == 5 || enemy.width < kingWidth * .9f)) {
                teleportOrigin = Player.Center;
                teleportTicks = 75;
            }
        } else { kingIndex = -1; teleportTicks = 0; }
        Motion m = new() {
            Worm=worm,
            ViewSize = new Vector2(Main.screenWidth,Main.screenHeight)/Main.GameViewMatrix.Zoom,
            TeleportOrigin = teleportOrigin, TeleportTicks = teleportTicks,
            Center = Player.Center, Velocity = Player.velocity, HalfHeight = Player.height*.5f,
            NoBoss = enemy == null, Grounded = grounded, Floor = floor, HasFloor = haveFloor,
            Gravity = gravity > 0 ? gravity : .4f, MaxFall = maxFall > 0 ? maxFall : 10,
            Speed = speed > 0 ? speed : 3, Acceleration = acceleration > 0 ? acceleration : .08f,
            Brake = brake > 0 ? brake : .2f, JumpSpeed = jumpSpeed > 0 ? jumpSpeed : 5.15f,
            JumpLength = jumpLength > 0 ? jumpLength : 15, Hold = Math.Max(Player.jump,0),
            FallProtected=Player.noFallDmg || Player.wingsLogic>0,
            DashAfterCooldown=canDash && dashSpeed>0,
            DashSpeed = canDash && readyIn<=24 ? dashSpeed : 0, DashReadyIn=readyIn, Shield=shield, Passing=shieldTicks, PassDirection=shieldDirection,
            Dashing = Player.dashDelay < 0, LastDirection = lastX
        };
        ReadMobility(Player,ref m,hookTicks>0);
        m.Health=ReadVitals(Player);
        m.Attack=attack;
        ApplyLearning(ref m);
        m.Escape=escapePlanner.Update(this,m);
        ConfigureFight(ref m,enemy);
        if(m.HookSpeed>0 && m.Learned?.HookSpeed>0) m.HookSpeed=m.Learned.HookSpeed;
        if (grounded && m.Escape.Active && m.Escape.Leaving && feet.Y>floor.Y+48) {
            floor=m.Floor=feet;
            haveFloor=m.HasFloor=true;
        }
        int targetId=enemy?.whoAmI ?? -1;
        int equipment=GearKey();
        m.Previous=route.Read(Main.GameUpdateCount,targetId,equipment,m);
        var frame=history.Begin(Main.GameUpdateCount,m,enemy?.Center ?? Vector2.Zero,
            enemy?.velocity ?? Vector2.Zero,threats,Player.statLife);
        history.ObserveTiles(frame,ReplayTile);
        frame.EquippedDash=dashSpeed>0 && m.Learned?.HasDash==true?m.Learned.DashStart:dashSpeed;
        frame.EquippedShield=shield;
        frame.NearbyObjects.AddRange(nearby);
        frame.Weapon=Player.HeldItem.type;
        frame.Hook=Player.miscEquips[4].type;
        frame.HookCooldown=gearCooldown;
        frame.RocketTime=Player.rocketTime;
        frame.Direction=Player.direction;
        Move next=frame.Run(nav,this);
        route.Remember(Main.GameUpdateCount,targetId,equipment,m,nav.NextRoute);
        if (teleportTicks > 0) teleportTicks--;
        lastX = next.Direction;
        Player.controlLeft = lastX < 0;
        Player.controlRight = lastX > 0;
        if (next.Drop) {
            dropStart = feet.Y;
            dropTarget = next.Landing;
            dropping = true;
        }
        Player.controlDown = next.Drop || next.Descend;
        Player.controlUp = m.Hover && next.Jump;
        if (grounded && !next.Drop) dropping = false;
        Player.controlJump = next.Jump;
        if (next.Jump && (grounded || (m.Hold == 0 && m.ExtraJump))) Player.releaseJump = true;
        DashInput(next,m);
        UseRescue(next,grounded);
    }
}
