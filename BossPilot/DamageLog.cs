using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

public partial class Pilot {
    const string DamageFile="BossPilot-Damage.txt";
    bool logWarning;
    static string XY(Vector2 v) => FormattableString.Invariant($"({v.X:0.0},{v.Y:0.0})");
    static string BodyInfo(NPC n) => $"{n.FullName} #{n.type}[{n.whoAmI}] pos={XY(n.Center)} v={XY(n.velocity)}";

    static string SourceInfo(PlayerDeathReason source) {
        if (source==null) return "unknown";
        int type=source.SourceProjectileType, index=source.SourceProjectileLocalIndex;
        if (type>0) {
            string name=ProjectileLoader.GetProjectile(type)?.FullName ??
                (type<ProjectileID.Count ? Lang.GetProjectileName(type).Value : "unknown");
            string result=$"projectile {name} #{type}[{index}]";
            if ((uint)index<Main.maxProjectiles && Main.projectile[index] is { } p && p.type==type)
                result+=$" pos={XY(p.Center)} v={XY(p.velocity*p.MaxUpdates)}";
            return result;
        }
        int npc=source.SourceNPCIndex;
        if ((uint)npc<Main.maxNPCs && Main.npc[npc] is { } n) return "NPC "+BodyInfo(n);
        if (source.SourceItem is { IsAir:false } item) return $"item {item.Name} #{item.type} player={source.SourcePlayerIndex}";
        string custom=source.CustomReason?.ToString();
        if (!string.IsNullOrEmpty(custom)) return custom;
        string other=source.SourceOtherIndex switch {0=>"fall",1=>"drowning",2=>"lava",_=>"other"};
        return $"{other} #{source.SourceOtherIndex} player={source.SourcePlayerIndex}";
    }

    string DamageLine(Player.HurtInfo info) {
        string boss=damageBoss is { active:true } && Boss(damageBoss) ? BodyInfo(damageBoss) : "none";
        string landing=nav.Landing.HasValue ? XY(nav.Landing.Value) : "-";
        string source=SourceInfo(info.DamageSource);
        string line=$"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} | BossPilot {Mod.Version} tick={Main.GameUpdateCount} hit={hits} damage={info.Damage} source={source} | "+
            $"player pos={XY(Player.Center)} v={XY(Player.velocity)} | boss={boss} | "+
            $"flight={Player.wingTime:0.##}/{Player.wingTimeMax} rocket={Player.rocketTime}/{Player.rocketTimeMax} landing={landing} | "+
            $"dash={dashName} dashDelay={Player.dashDelay} dashCooldown={Math.Max(dash,Math.Max(0,Player.dashDelay))} pass={shieldTicks} | "+
            $"hook={Player.miscEquips[4].type} hookCooldown={gearCooldown} hookTicks={hookTicks} grapple={Player.grappling[0]} | "+
            $"move={lastX} jump={Player.controlJump} down={Player.controlDown} weapon={Player.HeldItem.type} animation={Player.itemAnimation}";
        return line.Replace('\n',' ').Replace('\r',' ');
    }

    static void AppendDamage(string folder,string line) {
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder,DamageFile),line+Environment.NewLine,Encoding.UTF8);
    }

    public override void OnHurt(Player.HurtInfo info) {
        if(Main.netMode==NetmodeID.SinglePlayer && Player.whoAmI==Main.myPlayer) {
            ignoreUntil=Main.GameUpdateCount+24;
            mobilityProfile.Model.Interrupt();
            route.Clear();
        }
        if (!active || !fighting || Main.netMode!=NetmodeID.SinglePlayer || Player.whoAmI!=Main.myPlayer) return;
        hits++;
        string line;
        try { line=DamageLine(info); }
        catch (Exception e) {
            line=$"tick={Main.GameUpdateCount} hit={hits} damage={info.Damage} formatError={e.Message}";
        }
        Mod.Logger.Info("Pilot hit "+line);
        try {
            var replay=history.Capture(Main.GameUpdateCount,line);
            var source=info.DamageSource;
            replay.Event=new HitEvent(info.Damage,Player.Center,Player.velocity,
                source?.SourceProjectileType??0,source?.SourceProjectileLocalIndex??-1,
                source?.SourceNPCIndex??-1,source?.SourceOtherIndex??-1);
            string folder=Path.Combine(Main.SavePath,"Logs","BossPilot-Replays");
            string path=Path.Combine(folder,$"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{hits}.bpr");
            var logger=Mod.Logger;
            _=System.Threading.Tasks.Task.Run(() => {
                try {
                    Directory.CreateDirectory(folder);
                    using(var output=File.Create(path+".tmp")) replay.Save(output);
                    File.Move(path+".tmp",path);
                } catch(Exception error) { logger.Warn("Replay: "+error.Message); }
            });
        } catch(Exception error) { Mod.Logger.Warn("Replay: "+error.Message); }
        try {
            AppendDamage(Path.Combine(Main.SavePath,"Logs"),line);
        } catch (Exception e) {
            try {
                string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop)) {
                    AppendDamage(desktop,line);
                    return;
                }
            } catch (Exception) { /* A read-only save directory must not interrupt combat. */ }
            if (!logWarning) Mod.Logger.Warn("Damage details remain in client.log: "+e.Message);
            logWarning=true;
        }
    }
}
