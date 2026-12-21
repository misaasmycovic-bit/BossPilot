using System;
using System.Reflection;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

// Capture functional accessory effects (including hidden and modded slots).
// Vanity shields and unrelated shields paired with a Tabi do not grant passage.
public sealed class DashEquipment : GlobalItem {
    public override void UpdateAccessory(Item item,Player player,bool hideVisual) {
        if (Main.netMode==NetmodeID.SinglePlayer && player.whoAmI==Main.myPlayer)
            player.GetModPlayer<Pilot>().ObserveDash(item);
    }
}

public partial class Pilot {
    int lastEffect,shieldEffect;
    public override void ResetEffects() {
        accessoryKey=0;
        lastEffect=shieldEffect=0;
    }
    internal void ObserveDash(Item item) {
        accessoryKey=HashCode.Combine(accessoryKey,ItemKey(item));
        if (Player.dashType==lastEffect) return;
        lastEffect=Player.dashType;
        shieldEffect=item.shieldSlot>0 ? lastEffect : 0;
    }

    // Use the equipped effect, including shields in modded accessory slots. Calamity
    // implements its own double tap even when vanilla dashType is zero.
    const string DashKey="CalamityMod/DashDoubleTapOverride";
    ModPlayer calamityPlayer;
    PropertyInfo usedDash;
    FieldInfo tapTimer;
    bool checkedDash, sentDashKey;
    int shieldTicks, shieldDirection;
    string dashName="none";


    void ReadDash(out float rate,out bool shield) {
        rate=Player.dashType switch {
            DashID.None => 0,
            DashID.ShieldOfCthulhu => 14.5f,
            DashID.SolarFlare => 21.9f,
            _ => 16.9f
        };
        shield=Player.dashType>0 && (Player.dashType==shieldEffect || Player.dashType==DashID.ShieldOfCthulhu);
        dashName=rate>0 ? $"dashType={Player.dashType}" : "none";
        if (!checkedDash) {
            checkedDash=true;
            foreach (var component in Player.ModPlayers) {
                if (component.Mod.Name!="CalamityMod" || component.Name!="CalamityPlayer") continue;
                calamityPlayer=component;
                usedDash=component.GetType().GetProperty("UsedDash");
                tapTimer=component.GetType().GetField("dashTimeMod");
                break;
            }
        }
        if (usedDash==null) return;
        try {
            object effect=usedDash.GetValue(calamityPlayer);
            if (effect==null) return;
            Type type=effect.GetType();
            if (type.GetProperty("IsOmnidirectional")?.GetValue(effect) is true ||
                type.GetProperty("dashStartup")?.GetValue(effect) is int startup && startup>0) return;
            if (type.GetMethod("CalculateDashSpeed",new[]{typeof(Player)})?.Invoke(effect,new object[]{Player})
                is not float speed || !float.IsFinite(speed) || speed<=0) return;
            rate=speed;
            dashName=type.Name;
            shield=type.GetProperty("CollisionType")?.GetValue(effect)?.ToString() is "ShieldSlam" or "ShieldBonk";
        } catch (Exception e) {
            usedDash=null;
            Mod.Logger.Warn("Calamity dash unavailable: "+e.Message);
        }
    }

    void DashInput(Move move,Motion m) {
        if (Player.dashDelay!=0) return;
        int tap=move.Dash ? move.Direction*12 : 0;
        if (Player.dashType>0) Player.dashTime=tap;
        if (tapTimer?.FieldType==typeof(int)) tapTimer.SetValue(calamityPlayer,tap);
        if (!move.Dash) return;
        Player.releaseLeft=Player.releaseRight=true;
        if (calamityPlayer!=null) {
            var keys=PlayerInput.Triggers.JustPressed.KeyStatus;
            if (keys.TryGetValue(DashKey,out bool manual) && !manual) {
                keys[DashKey]=true;
                sentDashKey=true;
            }
        }
        // A failed input must not lock out a retry for the full equipment cooldown.
        dash=3;
        shieldTicks=m.Shield ? Motion.PassTicks : 0;
        shieldDirection=move.Direction;
    }

    public override void PostUpdate() {
        LearnMovement();
        if (!sentDashKey) return;
        PlayerInput.Triggers.JustPressed.KeyStatus[DashKey]=false;
        sentDashKey=false;
    }

    bool ShieldMoving => Player.dashDelay<0 && Player.velocity.X*shieldDirection>=8 &&
        !Player.mount.Active && Player.grappling[0]<0;
    public override bool CanBeHitByProjectile(Projectile proj) {
        if (Main.netMode!=NetmodeID.SinglePlayer || Player.whoAmI!=Main.myPlayer) return true;
        return !PassesShot(proj);
    }

    bool PassesShot(Projectile proj) {
        // Main increments GameUpdateCount between player input and projectile AI.
        // Recheck the live instance, including shots born after SetControls. No
        // stale slot or earlier geometry may authorize passage.
        if (!active || !fighting || shieldTicks<=0 || !ShieldMoving ||
            !proj.active || !proj.hostile || proj.damage<=0 || ignoredShape.Contains(proj.type)) return false;
        try {
            var hitbox=DamageBox(proj);
            return Ordinary(proj,hitbox,ProjectileLoader.ShouldUpdatePosition(proj)) &&
                hitbox.Intersects(Player.Hitbox) && !ExtendsOutside(proj,hitbox,proj.velocity*proj.MaxUpdates);
        } catch (Exception e) {
            IgnoreGeometry(proj,e);
            return false;
        }
    }
}
