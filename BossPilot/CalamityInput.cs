using System;
using System.Collections.Generic;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace BossPilot;

// Set one edge on the actual mod keybinds before Player.ProcessTriggers.
// Leave resource spending, disabled modes, buffs and sounds to Calamity.
public sealed class CalamityInput : ModSystem {
    const string Rage="CalamityMod/RageMode", Adrenaline="CalamityMod/AdrenalineMode";
    Mod calamity;
    bool sentRage,sentAdrenaline,unsupported;
    int rageWait,adrenalineWait;
    public override void PostSetupContent() => ModLoader.TryGetMod("CalamityMod",out calamity);
    public override void Unload() => calamity=null;

    internal static bool Press(Dictionary<string,bool> keys,string name,float value,float max,bool running,ref int wait) {
        if (wait>0) wait--;
        if (wait!=0 || running || max<=0 || !float.IsFinite(max) || !float.IsFinite(value) ||
            value<max || !keys.TryGetValue(name,out bool manual) || manual) return false;
        keys[name]=true;
        wait=30;
        return true;
    }
    bool Send(Player p,string mode,string key,ref int wait) {
        if (calamity.Call("Get"+mode,p) is not float value ||
            calamity.Call("Get"+mode+"Max",p) is not float max) return false;
        bool running=calamity.TryFind<ModBuff>(mode+"Mode",out var buff) && p.HasBuff(buff.Type);
        return Press(PlayerInput.Triggers.JustPressed.KeyStatus,key,value,max,running,ref wait);
    }
    public override void PreUpdatePlayers() {
        if (calamity==null || unsupported || Main.netMode!=NetmodeID.SinglePlayer || Main.gameMenu ||
            Main.playerInventory || Main.mapFullscreen || Main.drawingPlayerChat || !Main.hasFocus ||
            !string.IsNullOrEmpty(Main.npcChatText) || BossPilot.Toggle.JustPressed) return;
        Player p=Main.LocalPlayer;
        if (!p.active || p.dead || p.CCed || !p.GetModPlayer<Pilot>().UseMeters) return;
        try {
            if (p.HeldItem.ModItem?.Name!="GaelsGreatsword")
                sentRage=Send(p,"Rage",Rage,ref rageWait);
            sentAdrenaline=Send(p,"Adrenaline",Adrenaline,ref adrenalineWait);
        } catch (Exception e) {
            unsupported=true;
            Mod.Logger.Warn("Calamity meter integration unavailable: "+e.Message);
        }
    }
    public override void PostUpdatePlayers() {
        if (!sentRage && !sentAdrenaline) return;
        var keys=PlayerInput.Triggers.JustPressed.KeyStatus;
        if (sentRage) keys[Rage]=false;
        if (sentAdrenaline) keys[Adrenaline]=false;
        sentRage=sentAdrenaline=false;
    }
}
