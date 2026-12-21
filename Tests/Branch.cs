using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using BossPilot;

// The enemies and their attacks follow the recording. Only the player is integrated.
internal sealed class Branch {
    public int Steps,Changed,OriginalContacts,Contacts;
    public ulong? FirstContact;
    public Vector2 End;
    public string Stop;
    public readonly HashSet<string> Limits=new();
    public readonly List<string> Rows=new();
    readonly List<double[]> path=new();

    public void Export(string input,string output,string mode) {
        if(!output.EndsWith(".html",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected .html output");
        var template=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Viewer.html"));
        string payload=Convert.ToBase64String(File.ReadAllBytes(input));
        string note=$"Расчёт ({mode}) за {Steps} тиков. Тики с пересечением на исходном пути — {OriginalContacts}, на расчётном — {Contacts}. Атаки зафиксированы. Физика приближённая, урон не рассчитывается.";
        if(Stop!=null) note+=" Неполный повтор ("+Stop+").";
        if(OriginalContacts==0) note+=" Модель не воспроизвела контакт на исходном пути.";
        if(Limits.Count!=0) note+=" Ограничения: "+string.Join(", ",Limits)+".";
        var title=System.Text.Json.JsonSerializer.Serialize(Path.GetFileName(input));
        var points=System.Text.Json.JsonSerializer.Serialize(path);
        var summary=System.Text.Json.JsonSerializer.Serialize(note);
        string script=$"openTape(new Blob([bytes('{payload}')]),{title},{points},{summary});";
        File.WriteAllText(output,template.Replace("// EMBED",script));
    }

    internal static string Contact(Motion m,List<Hazard> hazards,Vector2 end,bool shield) {
        var step=end-m.Center;
        var half=new Vector2(m.HalfWidth>0?m.HalfWidth:10,m.HalfHeight);
        if(m.Rays!=null) foreach(var ray in m.Rays) {
            if(!m.Health.Timers.Covers(ray.Hit.Group,1) && ray.ArmedAt<=1 && ray.LastTick>=1 && ray.Tracking<=0 && ray.Clearance(end,step,half,1)<=0)
                return "beam";
        }
        if(m.Zones?.Check(end,step,half,1,false,m.Health.Timers)==2) return "zone";
        foreach(var h in hazards) {
            if(m.Health.Timers.Covers(h.Hit.Group,1) || h.Projected || h.LandingOnly || h.Wait>0 || h.Last<1) continue;
            var box=h.Expanded(1,half);
            if(shield && box.Passable && !h.Body) continue;
            var v=h.Speed;
            var model=h.Model;
            if(h.Body && m.Worm?.Follows(h.Npc)==true) v=m.Worm.Step(h.Npc,1);
            else if(h.Turn>0) v=Navigation.Pursue(h,m.Center).Speed;
            else if(model.Integrates) {
                var instant=v;
                v=model.Advance(ref instant,h.Updates);
            } else if(h.Slime && v.Y!=0) v.Y=Math.Min(14,v.Y+.3f);
            else if(!h.Slime) v+=h.Accel;
            if(Navigation.Crosses(end-h.Center-v,step-v,box.HalfBox)) return h.Body?"npc":"shot";
        }
        return "-";
    }

    // Equipment and arena remain observational. These fields belong to the new path.
    static void Carry(ref Motion m,Motion prev,ReplayFrame f) {
        m.Center=prev.Center;
        m.Velocity=prev.Velocity;
        m.Grounded=prev.Grounded;
        m.Floor=prev.Floor;
        m.HasFloor=prev.HasFloor;
        m.LastDirection=prev.LastDirection;
        m.Hold=prev.Hold;
        m.ExtraJump=prev.ExtraJump;
        m.JumpsLeft=prev.JumpsLeft;
        m.NextJump=prev.NextJump;
        m.WingTime=prev.WingTime;
        m.Dashing=prev.Dashing;
        m.DashAge=prev.DashAge;
        m.Passing=prev.Passing;
        m.PassDirection=prev.PassDirection;
        m.DashReadyIn=prev.DashReadyIn;
        m.DashSpeed=!m.Mounted && !m.Dashing && m.DashReadyIn<=24?f.EquippedDash:0;
        m.Shield=f.EquippedShield;
    }

    static bool Shield(Motion m,Move cmd,Vector2 step) =>
        cmd.Emergency.Kind==Rescue.None &&
        (cmd.Dash && m.Shield && step.X*cmd.Direction>=8 ||
         m.Dashing && m.Passing>0 && step.X*m.PassDirection>=8);

    internal static Motion Advance(Motion m,Move move,ITerrain map,bool through,bool hasExtra) {
        var v=m.Velocity;
        int x=move.Direction;
        if(move.Dash) {
            v.X=x*m.DashSpeed;
            m.DashAge=1;
            m.DashReadyIn=m.Recharge;
            m.Dashing=true;
            m.PassDirection=x;
            m.Passing=m.Shield?Motion.PassTicks:0;
        } else if(m.Dashing && m.Learned?.HasDash==true && m.DashAge>0 && m.DashAge<m.Learned.DashTicks) {
            v.X=Math.Sign(v.X)*m.Learned.DashStep(++m.DashAge);
        } else if(m.Dashing && (m.Learned?.HasDash!=true || m.DashAge==0) && Math.Abs(v.X)>m.Speed) v.X*=Math.Abs(v.X)>12?.985f:.94f;
        else {
            m.Dashing=false;
            m.DashAge=0;
            float rate=x==0?m.Brake:x*v.X<0?m.TurnBrake:m.Acceleration;
            v.X+=Math.Clamp(x*m.Speed-v.X,-rate,rate);
        }
        m.DashReadyIn=Math.Max(0,m.DashReadyIn-1);
        m.Passing=Math.Max(0,m.Passing-1);
        if(!move.Jump) m.Hold=0;
        else if(m.Grounded) m.Hold=m.JumpLength;
        else if(m.Hold==0 && m.ExtraJump) {
            m.Hold=m.AirHold;
            m.JumpsLeft=Math.Max(0,m.AirJumps-1);
            m.ExtraJump=m.JumpsLeft>0;
            m.NextJump=0;
        }
        if(m.Hover && !m.Grounded) {
            v.Y=Mobility.Hover(v.Y,m.Acceleration,move.Jump?-1:move.Descend?1:0);
            if(m.WingCapacity>0) m.WingTime=Math.Max(0,m.WingTime-1);
        }
        else if(m.Hold>0) { v.Y=-m.JumpSpeed; m.Hold--; }
        else if(move.Jump && m.WingTime>0) {
            v.Y=m.Ascend(v.Y);
            m.WingTime=Math.Max(0,m.WingTime-m.Burn);
        } else v.Y=Math.Min(m.MaxFall,v.Y+m.Gravity);
        var step=map.Clip(m.Center,v,through || move.Descend);
        if(step.Y>v.Y+.01f) m.Hold=0;
        if(Math.Abs(step.X-v.X)>.05f) { m.Dashing=false; m.Passing=0; }
        m.Grounded=v.Y>0 && step.Y<v.Y-.001f;
        m.Center+=step;
        m.Velocity=step;
        m.LastDirection=x;
        if(m.Grounded) {
            m.HasFloor=true;
            m.Floor=m.Center+new Vector2(0,m.HalfHeight);
            m.Velocity.Y=0;
            if(!m.Hover || m.WingCapacity>0) m.WingTime=m.WingCapacity;
            m.JumpsLeft=Math.Max(m.JumpCapacity,hasExtra?1:0);
            m.ExtraJump=m.JumpsLeft>0;
            m.Hold=0;
        }
        return m;
    }

    public static Branch Run(ReplayFile file,int ticks,string mode) {
        var result=new Branch();
        var nav=new Navigation();
        var list=file.Frames;
        if(list.Count==0) { result.Stop="no-frames"; return result; }
        int start=Math.Max(0,list.Count-ticks);
        Motion prev=default;
        float? dropY=null;
        bool hasExtra=list.Exists(f=>f.State.ExtraJump);
        if(file.Tick<list[^1].Tick || file.Tick-list[^1].Tick>1) result.Limits.Add("missing-hit-frame");
        for(int i=start;i<list.Count;i++) {
            var f=list[i];
            if(f.Window==null) { result.Stop="missing-map"; break; }
            if(i>start && f.Tick!=list[i-1].Tick+1) { result.Stop="gap"; break; }
            if(i+1<list.Count && list[i+1].Tick!=f.Tick+1) { result.Stop="gap"; break; }
            var m=f.Restore();
            var actual=m;
            if(i>start) {
                Carry(ref m,prev,f);
                m.Previous=prev.Previous;
            }
            if(!f.Window.Contains(m.Center,2)) { result.Stop="outside-map"; break; }
            if(m.Zones!=null) result.Limits.Add("sampled-zones");
            if(m.Ride>0 || f.Decision.Emergency.Kind!=Rescue.None) { result.Stop="rescue"; break; }
            var map=new RecordedTerrain(f.Window,m);
            var cmd=nav.Choose(map,m,f.Boss,f.Speed,f.Threats);
            if(mode=="recorded") cmd=f.Decision;
            if(i-start<6 && mode is "left" or "right" or "jump")
                cmd=new(mode=="left"?-1:mode=="right"?1:0,mode=="jump",false);
            if(cmd.Emergency.Kind!=Rescue.None) { result.Stop="rescue"; break; }
            if(cmd.Dash && (m.DashSpeed<=0 || m.DashReadyIn>0)) { result.Stop="dash-unavailable"; break; }
            if(cmd.Dash && m.Learned?.HasDash!=true) result.Limits.Add("estimated-cooldown");
            if(cmd.Drop) dropY=m.Center.Y+5;
            if(m.Center.Y>=dropY) dropY=null;
            prev=Advance(m,cmd,map,dropY.HasValue,hasExtra);
            prev.Previous=mode=="recorded" || i-start<6 && mode!="auto" || prev.Grounded && !m.Grounded
                ? null:nav.NextRoute;
            if(!f.Window.Contains(prev.Center,2)) { result.Stop="outside-map"; break; }
            if(map.ClippedByWindow) result.Limits.Add("forecast-at-map-edge");
            if(map.Partial) result.Limits.Add("partial-blocks");
            Vector2 originalEnd=i+1<list.Count?list[i+1].State.Center:file.Event?.Position??actual.Center;
            var old=Contact(actual,f.Threats,originalEnd,Shield(actual,f.Decision,originalEnd-actual.Center));
            var contact=Contact(m,f.Threats,prev.Center,Shield(m,cmd,prev.Center-m.Center));
            if(map.Lava(originalEnd)) old="lava";
            if(map.Lava(prev.Center)) contact="lava";
            if(old!="-") result.OriginalContacts++;
            if(contact!="-") { result.Contacts++; result.FirstContact??=f.Tick; }
            if(cmd!=f.Decision) result.Changed++;
            var point=i==list.Count-1?prev.Center:m.Center;
            result.path.Add(new double[]{f.Tick,point.X,point.Y});
            result.Steps++;
            result.End=prev.Center;
            result.Rows.Add(FormattableString.Invariant($"tick={f.Tick} original={originalEnd.X:F1},{originalEnd.Y:F1} branch={prev.Center.X:F1},{prev.Center.Y:F1} direction={cmd.Direction} jump={cmd.Jump} dash={cmd.Dash} wing={prev.WingTime:F0} originalContact={old} contact={contact}"));
        }
        return result;
    }
    public void Print(TextWriter output) {
        foreach(var row in Rows) output.WriteLine(row);
        output.WriteLine($"steps={Steps} changed={Changed} originalContactTicks={OriginalContacts} branchContactTicks={Contacts} firstContact={FirstContact?.ToString()??"-"} stop={Stop??"end"} limits={string.Join(",",Limits)}");
        output.WriteLine("Оценка геометрических пересечений. Атаки записаны, физика приближённая. Урон и неуязвимость не моделируются.");
        if(Stop!=null) output.WriteLine("Неполный повтор. Вывод о попадании невозможен.");
        else if(OriginalContacts==0) output.WriteLine("На исходном пути модель не обнаружила контакта. Избежание удара не подтверждено.");
    }
}
