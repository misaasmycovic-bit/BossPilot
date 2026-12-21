using System;
using System.Reflection;
using System.Linq;
using Terraria;
using Terraria.ModLoader;
using Terraria.ID;

namespace ProbePilot;

// Optional test mod. Works on a new throwaway Player, never on a game save.
public sealed class Check : ModSystem {
    public override void PostSetupContent() {
        Player player=new();
        var pilot=player.GetModPlayer<BossPilot.Pilot>();
        var flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object Invoke(string name,params object[] args) => pilot.GetType().GetMethod(name,flags).Invoke(pilot,args);
        void Expect(bool valid,string name) {
            if (!valid) throw new InvalidOperationException("Unexpected BossPilot behaviour: "+name);
            Console.WriteLine("CHECK "+name);
        }
        {
            var learner=pilot.GetType().GetField("mobilityProfile",flags).GetValue(pilot);
            object Profile() => learner.GetType().GetMethod("Select").Invoke(learner,new[]{Invoke("GearKey")});
            var before=Profile();
            player.wingTime=3;
            player.dashDelay=12;
            Expect(ReferenceEquals(before,Profile()),"consumption does not erase learned movement");
            player.dashDelay=0;
            player.wingTime=0;
            player.armor[3].SetDefaults(ItemID.HermesBoots);
            var equipped=Profile();
            Expect(!ReferenceEquals(before,equipped),"accessory replacement resets observations");
            player.armor[3].prefix=1;
            Expect(!ReferenceEquals(equipped,Profile()),"accessory prefix invalidates calibration");
            player.armor[3].TurnToAir();
            var clean=Profile();
            player.moveSpeed+=.25f;
            Expect(!ReferenceEquals(clean,Profile()),"movement effects invalidate calibration");
            player.moveSpeed-=.25f;
            var activeModel=Profile();
            var hook=activeModel.GetType().GetMethod("Hook");
            for(int i=0;i<2;i++) hook.Invoke(activeModel,new object[]{17f,324f});
            var motionClass=pilot.GetType().Assembly.GetType("BossPilot.Motion",true);
            object[] args={Activator.CreateInstance(motionClass)};
            player.grappling[0]=-1;
            player.gravDir=1;
            Invoke("ApplyLearning",args);
            Expect((float)motionClass.GetProperty("HookReach").GetValue(args[0])==316,
                "calibrated reach reaches the planner");
        }
        {
            var unit=new Player {statLife=95,immune=false,immuneTime=24,lifeRegen=-24};
            var readVitals=pilot.GetType().GetMethod("ReadVitals",BindingFlags.NonPublic|BindingFlags.Static);
            object Health()=>readVitals.Invoke(null,new object[]{unit});
            object Field(object x,string key)=>x.GetType().GetProperty(key).GetValue(x);
            object Timers()=>Field(Health(),"Timers");
            unit.hurtCooldowns[ImmunityCooldownID.Bosses]=9;
            Expect((int)Field(Timers(),"General")==0 && (int)Field(Timers(),"Boss")==9,
                "inactive general timer and independent boss timer");
            unit.immune=true;
            Expect((int)Field(Timers(),"General")==24 && (float)Field(Health(),"Drain")==.2f,
                "live immunity and negative life regeneration");
            object Shot(int type) {
                var p=new Projectile();
                p.SetDefaults(type);
                p.hostile=true;
                p.damage=45;
                return Invoke("ProjectileHarm",p);
            }
            var eyeLaser=Shot(ProjectileID.EyeLaser);
            Expect(Field(eyeLaser,"Group").ToString()=="General" && (int)Field(eyeLaser,"Damage")==90,
                "ordinary hostile projectile damage and timer");
            Expect(Field(Shot(ProjectileID.PhantasmalBolt),"Group").ToString()=="Boss",
                "phantasmal bolt uses boss timer");
            bool before=player.buffImmune[BuffID.CursedInferno];
            player.buffImmune[BuffID.CursedInferno]=false;
            int burn=(int)Field(Shot(ProjectileID.CursedFlameHostile),"Debuff");
            player.buffImmune[BuffID.CursedInferno]=true;
            Expect(burn>0 && (int)Field(Shot(ProjectileID.CursedFlameHostile),"Debuff")==0,
                "buff immunity suppresses expected cursed fire");
            player.buffImmune[BuffID.CursedInferno]=before;
        }
        // Test the same equipment adapter used by SetControls, on a fresh player.
        {
            var unit=new Player();
            unit.gravDir=1;
            unit.grappling[0]=-1;
            var mobilityType=pilot.GetType().Assembly.GetType("BossPilot.Motion",true);
            var readEquipment=pilot.GetType().GetMethod("ReadMobility",BindingFlags.Static|BindingFlags.NonPublic);
            object Sample(bool locked=false) {
                var state=Activator.CreateInstance(mobilityType);
                mobilityType.GetField("JumpLength").SetValue(state,16);
                object[] input={unit,state,locked};
                readEquipment.Invoke(null,input);
                return input[1];
            }
            T Value<T>(object state,string name)=>(T)mobilityType.GetField(name).GetValue(state);
            unit.rocketBoots=1;
            unit.rocketTime=4;
            unit.rocketTimeMax=7;
            var boots=Sample();
            Expect(Value<float>(boots,"WingTime")==4 && Value<float>(boots,"WingCapacity")==7 &&
                Value<object>(boots,"Lift").ToString()=="Boots","rocket boots without wings");
            unit.wingsLogic=1;
            unit.wingTime=37;
            unit.wingTimeMax=100;
            var wings=Sample();
            Expect(Value<float>(wings,"WingTime")==37 && Value<float>(wings,"WingCapacity")==100 &&
                Value<object>(wings,"Lift").ToString()=="Wings","no duplicate boot bonus with wings");
            Expect(Value<float>(Sample(true),"WingTime")==0,"no wing credit during hook pull");
            unit.GetJumpState(ExtraJump.CloudInABottle).Enable();
            unit.GetJumpState(ExtraJump.BlizzardInABottle).Enable();
            unit.RefreshExtraJumps();
            var jumps=Sample();
            Expect(Value<int>(jumps,"JumpsLeft")==2 && Value<int>(jumps,"NextJump")==24,
                "two equipped jumps and Blizzard duration");
            unit.GetJumpState(ExtraJump.BlizzardInABottle).Available=false;
            var single=Sample();
            Expect(Value<int>(single,"JumpsLeft")==1 && Value<int>(single,"JumpCapacity")==2 &&
                Value<int>(single,"NextJump")==12,"one charge spent, Cloud next");
            unit.blockExtraJumps=true;
            Expect(Value<int>(Sample(),"JumpsLeft")==0,"respect blocked extra jumps");
        }
        player.inventory[54].SetDefaults(ItemID.MusketBall);
        player.inventory[54].stack=999;
        player.statMana=200;
        player.whipRangeMultiplier=1f;
        (int,string)[] expected={
            (ItemID.CopperBroadsword,"Blade"), (ItemID.CopperShortsword,"Thrust"),
            (ItemID.BreakerBlade,"Blade"), (ItemID.Muramasa,"Blade"), (ItemID.NightsEdge,"Swing"),
            (ItemID.TerraBlade,"Shot"), (ItemID.Excalibur,"Swing"), (ItemID.Spear,"Thrust"),
            (ItemID.WoodYoyo,"Yoyo"), (ItemID.Sunfury,"Flail"), (ItemID.Minishark,"Shot"),
            (ItemID.WaterBolt,"Magic"), (ItemID.Starfury,"Shot"), (ItemID.FlinxStaff,"Minion"),
            (ItemID.BabyBirdStaff,"Minion"), (ItemID.BlandWhip,"Whip"), (ItemID.ThornWhip,"Whip"),
            (ItemID.ThrowingKnife,"Shot"), (ItemID.EnchantedSword,"Shot"), (ItemID.Zenith,"Shot"),
            (ItemID.Boomstick,"Shot")
        };
        foreach (var (id,kind) in expected) {
            player.inventory[0].SetDefaults(id);
            Item w=player.HeldItem;
            var tool=Invoke("Describe",w);
            string detected=tool.GetType().GetProperty("Kind").GetValue(tool).ToString();
            Expect((bool)Invoke("Eligible",w,0) && detected==kind,w.Name+" "+detected);
        }
        Expect(player.inventory[54].stack==999,"testing weapons consumed no bullets");
        player.inventory[0].SetDefaults(ItemID.CopperBroadsword);
        player.inventory[1].SetDefaults(ItemID.Minishark);
        Invoke("BeginCombat");
        Invoke("SelectWeapon");
        Expect(player.selectedItem==0,"respect the selected sword");
        player.selectedItem=1;
        Invoke("SelectWeapon");
        Expect(player.selectedItem==1,"switch to the selected gun");
        player.inventory[54].TurnToAir();
        Invoke("SelectWeapon");
        Expect(player.selectedItem==0,"return to the blade when out of ammo");
        player.inventory[54].SetDefaults(ItemID.MusketBall);
        Invoke("SelectWeapon");
        Expect(player.selectedItem==1,"return to the preferred gun on resupply");
        player.inventory[2].SetDefaults(ItemID.BabyBirdStaff);
        player.maxMinions=1;
        player.slotsMinions=0;
        Invoke("SelectWeapon");
        Expect(player.selectedItem==2,"use staff with spare capacity");
        player.slotsMinions=1;
        Invoke("SelectWeapon");
        Expect(player.selectedItem==1,"leave the staff when the minion slot is full");
        // Use real tML item defaults in empty equipment slots.
        var configure=pilot.GetType().GetMethod("ConfigureFight",flags);
        var motion=configure.GetParameters()[0].ParameterType.GetElementType();
        player.grappling[0]=-1;
        player.gravDir=1;
        object ReadGear(string field) {
            var args=new object[]{Activator.CreateInstance(motion),null};
            configure.Invoke(pilot,args);
            return motion.GetField(field).GetValue(args[0]);
        }
        Expect(!(bool)ReadGear("SlimeReady") && (float)ReadGear("HookSpeed")==0,"no emergency gear by default");
        foreach(var mount in new int[]{MountID.Slime,MountID.QueenSlime}) {
            int type=ContentSamples.ItemsByType.Values.First(x=>x.mountType==mount).type;
            player.miscEquips[3].SetDefaults(type);
            Expect((bool)ReadGear("SlimeReady"),player.miscEquips[3].Name+" mount detected");
        }
        player.wet=true;
        Expect(!(bool)ReadGear("SlimeReady"),"no fast fall in water");
        player.wet=false;
        player.miscEquips[4].SetDefaults(ItemID.GrapplingHook);
        Expect((float)ReadGear("HookSpeed")>0,"equipped hook recognized");
        player.grappling[0]=3;
        Expect((float)ReadGear("HookSpeed")==0 && !(bool)ReadGear("SlimeReady"),"no intervention while grappled");

        // Simulate the key edges without writing any player resource.
        var press=typeof(BossPilot.CalamityInput).GetMethod("Press",BindingFlags.Static|BindingFlags.NonPublic);
        foreach (string key in new[]{"CalamityMod/RageMode","CalamityMod/AdrenalineMode"}) {
            var keys=new System.Collections.Generic.Dictionary<string,bool>{{key,false}};
            object[] args={keys,key,99f,100f,false,0};
            bool Trigger()=>(bool)press.Invoke(null,args);
            Expect(!Trigger() && !keys[key],key+" waits until full");
            args[2]=100f;
            args[4]=true;
            Expect(!Trigger(),key+" skips active buff");
            args[4]=false;
            Expect(Trigger() && keys[key],key+" presses at full meter");
            keys[key]=false;
            Expect(!Trigger() && !keys[key],key+" no repeated input");
            args[5]=0;
            keys.Clear();
            Expect(!Trigger(),key+" absent key is ignored");
        }
        var laser=new Projectile();
        laser.SetDefaults(ModContent.ProjectileType<OffsetArea>());
        laser.hostile=true;
        laser.damage=75;
        laser.Center=player.Center+new Microsoft.Xna.Framework.Vector2(1600,0);
        Expect((bool)Invoke("Scan",laser) && ReadGear("Zones")!=null,
            "engine collision hook registers an offscreen custom area");
        // Exercise the input boundary with a real non-channelled sword.
        player.inventory[0].SetDefaults(ItemID.CopperBroadsword);
        player.selectedItem=0;
        player.itemAnimation=2;
        player.releaseUseItem=false;
        Invoke("QueueAttack",player.HeldItem);
        Expect(!player.controlUseItem,"no early press during backswing");
        player.itemAnimation=1;
        player.itemTime=1;
        Invoke("QueueAttack",player.HeldItem);
        Expect(player.controlUseItem && player.releaseUseItem && player.itemAnimation==1 && player.itemTime==1,
            "queue next sword attack at animation=1 without editing timers");
        player.itemAnimation=0;
        player.reuseDelay=9;
        Invoke("QueueAttack",player.HeldItem);
        Expect(player.reuseDelay==9,"preserve weapon reuse delay");

        object[] read={0f,false};
        player.dashType=DashID.TabiAndMasterNinjaGear;
        Invoke("ReadDash",read);
        Expect((float)read[0]>0 && !(bool)read[1],"tabi dash without projectile passage");
        player.dashType=DashID.ShieldOfCthulhu;
        Invoke("ReadDash",read);
        Expect((float)read[0]==14.5f && (bool)read[1],"native shield dash");
        player.dashType=DashID.CrystalAssassin;
        var shield=new Item(ItemID.CobaltShield);
        Invoke("ObserveDash",shield);
        Invoke("ReadDash",read);
        Expect((bool)read[1] && (float)read[0]>0,"shield granting a different dash effect");
        pilot.ResetEffects();
        Invoke("ReadDash",read);
        Expect(!(bool)read[1],"shield removed on equipment reset");
        player.dashType=0;
        Invoke("ReadDash",read);
        Expect((float)read[0]==0 && !(bool)read[1],"no dash without gear");

        void Set(string field,object value)=>pilot.GetType().GetField(field,flags).SetValue(pilot,value);
        // Stand-in for the optional API, no Calamity assets or client required.
        var provider=player.GetModPlayer<ProbeShield>();
        Set("calamityPlayer",provider);
        Set("usedDash",typeof(ProbeShield).GetProperty("UsedDash"));
        foreach (string profile in new[]{"ShieldSlam","ShieldBonk","NoCollision"}) {
            provider.CollisionType=profile;
            Invoke("ReadDash",read);
            Expect((float)read[0]==23.3f && (bool)read[1]==(profile!="NoCollision"),
                "optional dash API with vanilla dashType=0, "+profile);
        }
        Set("usedDash",null);
        Set("calamityPlayer",null);
        Set("active",true);
        Set("fighting",true);
        Set("shieldTicks",6);
        Set("shieldDirection",1);
        player.grappling[0]=-1;
        player.Center=new(1200,800);
        var shot=new Projectile();
        shot.SetDefaults(ProjectileID.EyeLaser);
        shot.active=shot.hostile=true;
        shot.damage=60;
        shot.whoAmI=3;
        shot.identity=29;
        shot.owner=255;
        shot.Center=player.Center;
        shot.velocity.X=-15;
        bool Pass()=>(bool)Invoke("PassesShot",shot);
        player.velocity.X=17;
        player.dashDelay=0;
        Expect(!Pass(),"no protection when dash input fails");
        player.dashDelay=-1;
        Expect(Pass(),"confirmed dash passes an eye laser born after the scan");
        if (Main.dedServ) {
            // Reproduce DoUpdateInWorld's counter change in an isolated server
            // process. Restore all globals even if an assertion fails.
            var counter=typeof(Main).GetField("_gameUpdateCount",BindingFlags.Static|BindingFlags.NonPublic);
            uint frame=Main.GameUpdateCount;
            int mode=Main.netMode, who=player.whoAmI;
            try {
                player.whoAmI=Main.myPlayer;
                Main.netMode=NetmodeID.SinglePlayer;
                Expect(!(bool)Invoke("Scan",shot),"scan a real eye laser at player update");
                counter.SetValue(null,unchecked(frame+1));
                Expect(!CombinedHooks.CanBeHitByProjectile(player,shot),"tML dispatch blocks laser after GameUpdateCount increments");
                shot.identity++;
                shot.velocity.X=0;
                Expect(CombinedHooks.CanBeHitByProjectile(player,shot),"stationary hazard in reused slot is not protected");
                shot.velocity.X=-15;
                player.velocity.X=-14;
                Expect(CombinedHooks.CanBeHitByProjectile(player,shot),"no protection on rebound");
                player.velocity.X=17;
                // Relative positions, velocities and remaining passage ticks from
                // the eight 0.9.0 hits. The modded lasers use the equivalent 4x4
                // vanilla shape. Flame age was not logged, so use a 54x54 box.
                foreach (var (when,kind,dx,dy,vx,vy,px,py,left) in new[] {
                    (1388,1081,-1.7f,5.3f,-11.2f,12.1f,13.2f,0f,4),
                    (1476,1082,-10.7f,22.9f,17.6f,5.8f,-12.6f,0f,3),
                    (1691,100,2.4f,-1f,19.3f,-3.3f,-10.8f,4.9f,1),
                    (1782,100,-10.6f,20.9f,19.9f,-2.8f,-14.5f,-6.7f,6),
                    (2711,1081,-5.1f,7.8f,-15.4f,-3.8f,14.5f,-.6f,6),
                    (6510,83,-4.8f,-16.4f,29.9f,15.7f,-13.5f,-2.4f,4),
                    (2155,1181,6.7f,-45.5f,28.1f,10.2f,12.3f,-7.1f,2),
                    (4379,1181,-.9f,-38.2f,9.9f,25.7f,13.7f,-7.1f,5) }) {
                    var test=new Projectile();
                    test.SetDefaults(kind==1181 ? ModContent.ProjectileType<GrowingBolt>() :
                        kind==83 ? ProjectileID.EyeLaser : ProjectileID.DeathLaser);
                    test.active=true;
                    test.damage=70;
                    if(kind==1181) test.ai[0]=22;
                    test.Center=player.Center+new Microsoft.Xna.Framework.Vector2(dx,dy);
                    test.velocity=new Microsoft.Xna.Framework.Vector2(vx,vy)/test.MaxUpdates;
                    player.velocity=new(px,py);
                    Set("shieldDirection",Math.Sign(px));
                    Set("shieldTicks",left);
                    counter.SetValue(null,(uint)(when-1));
                    Invoke("Scan",test);
                    counter.SetValue(null,(uint)when);
                    Expect(!CombinedHooks.CanBeHitByProjectile(player,test),"shield regression at recorded tick "+when);
                }
                // Drive the real observer, scanner and predictor with three
                // growing projectiles using the same slot and identity.
                Invoke("InitializeTracking");
                object Get(string field)=>pilot.GetType().GetField(field,flags).GetValue(pilot);
                object tracker=Get("streams");
                var risks=(System.Collections.IList)Get("threats");
                var volley=new Projectile();
                volley.SetDefaults(ModContent.ProjectileType<GrowingBolt>());
                volley.active=true;
                volley.whoAmI=9;
                volley.velocity.X=7;
                volley.damage=55;
                for(uint t=1;t<=7;t++) {
                    counter.SetValue(null,t);
                    tracker.GetType().GetMethod("Begin").Invoke(tracker,new object[]{t});
                    risks.Clear();
                    if(t%3!=1) continue;
                    volley.Center=player.Center-new Microsoft.Xna.Framework.Vector2(210,0);
                    Invoke("Spawned",volley,42);
                    volley.position.X+=21;
                    volley.ai[0]=9;
                    Invoke("Scan",volley);
                    Invoke("TrackHazard",volley,player.Center,52);
                }
                tracker.GetType().GetMethod("Predict").Invoke(tracker,new object[]{risks,player.Center,player.velocity});
                Expect(risks.Count==7,"one measured shot and six predictions after three launches in the same slot");
                object Property(object item,string key)=>item.GetType().GetProperty(key).GetValue(item);
                for(uint t=8;t<=12;t++) {
                    counter.SetValue(null,t);
                    volley.velocity.Y+=.15f;
                    volley.Center+=volley.velocity*volley.MaxUpdates;
                    risks.Clear();
                    Invoke("Scan",volley);
                    Invoke("TrackHazard",volley,player.Center,60);
                }
                object model=Property(risks[0],"Model");
                Expect(model.GetType().GetField("Path").GetValue(model).ToString()=="Gravity" &&
                    (int)Property(risks[0],"Updates")==3,"measured gravity with three updates");
                // Two children from one parent. The second launch of that
                // parent should inherit both measured child damage boxes.
                counter.SetValue(null,17u);
                for(int side=-1;side<=1;side+=2) {
                    shot.whoAmI=4+side;
                    shot.Center=volley.Center;
                    shot.velocity=new(6,side*4);
                    Invoke("Spawned",shot,-1);
                    Invoke("LinkSplit",shot,volley);
                    Invoke("Scan",shot);
                    Invoke("TrackHazard",shot,player.Center,60);
                }
                counter.SetValue(null,30u);
                risks.Clear();
                Invoke("Spawned",volley,42);
                Invoke("Scan",volley);
                Invoke("TrackHazard",volley,player.Center,60);
                Expect(risks.Count==3 && (bool)Property(risks[1],"Projected") &&
                    (int)Property(risks[2],"Wait")==10,"two split previews after a measured parent launch");
                shot.whoAmI=3;
                shot.velocity=new(-15,0);
                shot.Center=player.Center;
                player.velocity=new(17,0);
                Set("shieldDirection",1);
                Set("shieldTicks",6);
                Main.netMode=mode;
                Expect(CombinedHooks.CanBeHitByProjectile(player,shot),"no passage on server");
            } finally {
                counter.SetValue(null,frame);
                Main.netMode=mode;
                player.whoAmI=who;
            }
        }
        shot.SetDefaults(ProjectileID.DeathLaser);
        shot.active=shot.hostile=true;
        shot.damage=70;
        shot.velocity.X=19;
        shot.Center=player.Center;
        Expect(Pass(),"death laser from logged fight");
        shot.SetDefaults(ModContent.ProjectileType<GrowingBolt>());
        shot.active=true;
        shot.damage=81;
        shot.velocity=new(3.3f,8.57f);
        shot.Center=player.Center-new Microsoft.Xna.Framework.Vector2(.9f,38.2f);
        shot.ai[0]=20;
        Expect(!shot.Hitbox.Intersects(player.Hitbox) && Pass(),"lethal flame offset from log passes during dash");
        Expect(!(bool)Invoke("Scan",shot),"growing bolt remains a moving projectile");
        var box=(Microsoft.Xna.Framework.Rectangle)pilot.GetType().GetField("damageBox",flags).GetValue(pilot);
        Expect(box.Width==50 && box.Height==50 && box.Intersects(player.Hitbox),"tML damage box expanded exactly once");
        shot.ai[0]=45;
        Expect(!Pass(),"a shot expanding past 96 loses passage immediately");
        shot.ai[0]=10;
        shot.ai[1]=28;
        shot.Center=player.Center-new Microsoft.Xna.Framework.Vector2(28,0);
        Invoke("Scan",shot);
        box=(Microsoft.Xna.Framework.Rectangle)pilot.GetType().GetField("damageBox",flags).GetValue(pilot);
        Expect(box.Center.X==(int)player.Center.X && Pass(),"offset hitbox follows damage center");
        laser.active=true;
        laser.Center=player.Center+new Microsoft.Xna.Framework.Vector2(1600,0);
        laser.velocity.X=-12;
        Expect(!(bool)Invoke("PassesShot",laser),"moving custom area excluded from shield passage");
        player.grappling[0]=1;
        Expect(!Pass(),"no passage during grapple");
        player.grappling[0]=-1;
        player.velocity.X=2;
        Expect(!Pass(),"blocked dash ends protection");
        player.velocity.X=17;
        Set("shieldTicks",0);
        Expect(!Pass(),"shield window expires");
        Set("active",false);
        Set("fighting",false);

        if (Main.dedServ) {
            player.Center=new(1200,800);
            player.grappling[0]=-1;
            player.reuseDelay=0;
            player.itemTime=0;
            player.HeldItem.useTurnOnAnimationStart=true;
            player.controlLeft=true;
            player.controlRight=false;
            Set("active",true);
            Set("fighting",true);
            Set("face",1);
            Set("selected",0);
            foreach (float speed in new[]{1f,1.5f}) {
                player.GetAttackSpeed(DamageClass.Melee)=speed;
                int period=CombinedHooks.TotalAnimationTime(player.HeldItem.useAnimation,player,player.HeldItem);
                player.itemAnimation=player.itemTime=0;
                bool success=true;
                for(int tick=0;tick<period*3;tick++) {
                    Invoke("QueueAttack",player.HeldItem);
                    player.ItemCheck();
                    success &= player.itemAnimation==period-tick%period && player.direction==1 && player.controlLeft;
                }
                Expect(success,"three consecutive sword attacks every "+period+" ticks while retreating");
            }
            Set("active",false);
            Set("fighting",false);
        }

        var boss=new NPC { active=true,boss=true,type=NPCID.EyeofCthulhu };
        boss.Center=new(1234,567);
        Set("selected",0);
        Set("tool",Invoke("Describe",player.HeldItem));
        player.HeldItem.autoReuse=true;
        player.itemAnimation=6;
        Invoke("Fight",boss,Microsoft.Xna.Framework.Vector2.Zero,boss);
        Expect(player.controlUseItem,"auto reuse held during swing outside safe attack window");
        player.controlUseItem=false;
        Invoke("Fight",null,Microsoft.Xna.Framework.Vector2.Zero,boss);
        Expect(player.controlUseItem,"auto reuse held during invulnerable boss phase");
        player.HeldItem.autoReuse=false;
        player.autoReuseGlove=true;
        Expect((bool)Invoke("ContinuousAttack"),"glove grants continuous melee attack");
        player.autoReuseGlove=false;
        Set("tool",Invoke("Describe",new Item(ItemID.BabyBirdStaff)));
        player.HeldItem.autoReuse=true;
        Expect(!(bool)Invoke("ContinuousAttack"),"summons retain capacity checks");
        Set("damageBoss",boss);
        player.Center=new(950,615);
        player.wingTimeMax=120;
        player.wingTime=14;
        player.dashDelay=8;
        Set("gearCooldown",13);
        var reason=Terraria.DataStructures.PlayerDeathReason.ByOther(2);
        var hit=new Player.HurtInfo {Damage=51,DamageSource=reason};
        string line=(string)Invoke("DamageLine",hit);
        Expect(line.Contains("damage=51 source=lava") && line.Contains("flight=14/120") &&
            line.Contains("dashCooldown=8") && line.Contains("hookCooldown=13") &&
            line.Contains("player pos=(950.0,615.0)") && line.Contains("pos=(1234.0,567.0)"),
            "damage log records coordinates, flight, cooldowns and source");
        reason.SourceProjectileType=ProjectileID.EyeLaser;
        line=(string)Invoke("DamageLine",hit);
        Expect(line.Contains("source=projectile") && line.Contains("#"+ProjectileID.EyeLaser+"["),
            "identify projectile in damage report");
        var append=pilot.GetType().GetMethod("AppendDamage",BindingFlags.NonPublic|BindingFlags.Static);
        var folder=System.IO.Directory.CreateTempSubdirectory("ProbePilot-");
        try {
            // Verify serialization under tModLoader's assembly loader, including the
            // fields that only exist while the mod is loaded in the game.
            var asm=pilot.GetType().Assembly;
            var replayType=asm.GetType("BossPilot.ReplayFile",true);
            var record=Activator.CreateInstance(replayType);
            replayType.GetField("Hit").SetValue(record,line);
            var frames=(System.Collections.IList)replayType.GetField("Frames").GetValue(record);
            frames.Add(Activator.CreateInstance(asm.GetType("BossPilot.ReplayFrame",true)));
            using(var buffer=new System.IO.MemoryStream()) {
                replayType.GetMethod("Save").Invoke(record,new object[]{buffer});
                buffer.Position=0;
                var restored=replayType.GetMethod("Load").Invoke(null,new object[]{buffer});
                Expect((string)replayType.GetField("Hit").GetValue(restored)==line &&
                    ((System.Collections.IList)replayType.GetField("Frames").GetValue(restored)).Count==1,
                    "BPR serialization in tModLoader");
            }
            append.Invoke(null,new object[]{folder.FullName,line});
            append.Invoke(null,new object[]{folder.FullName,line});
            string[] lines=System.IO.File.ReadAllLines(System.IO.Path.Combine(folder.FullName,"BossPilot-Damage.txt"));
            Expect(lines.Length==2 && lines[0]==line && lines[1]==line,"append two hits without overwriting or corrupting UTF-8");
        } finally { folder.Delete(true); }


    }
}

public sealed class OffsetArea : ModProjectile {
    public override string Texture=>"Terraria/Images/Projectile_1";
    public override void SetDefaults() {
        Projectile.width=Projectile.height=4;
        Projectile.timeLeft=100;
        Projectile.hostile=true;
    }
    public override bool? Colliding(Microsoft.Xna.Framework.Rectangle source, Microsoft.Xna.Framework.Rectangle target) {
        var real=new Microsoft.Xna.Framework.Rectangle(source.X-1616,source.Y-180,32,360);
        return real.Intersects(target);
    }
}

public sealed class ProbeShield : ModPlayer {
    public ProbeShield UsedDash=>this;
    public string CollisionType { get; set; }
    public float CalculateDashSpeed(Player player)=>23.3f;
}

public sealed class GrowingBolt : ModProjectile {
    public override string Texture=>"Terraria/Images/Projectile_1";
    public override void SetDefaults() {
        Projectile.width=Projectile.height=10;
        Projectile.hostile=true;
        Projectile.MaxUpdates=3;
        Projectile.timeLeft=70;
    }
    public override void ModifyDamageHitbox(ref Microsoft.Xna.Framework.Rectangle box) {
        box.Inflate((int)Projectile.ai[0],(int)Projectile.ai[0]);
        box.X+=(int)Projectile.ai[1];
    }
}
