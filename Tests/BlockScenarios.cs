using System;
using System.Collections.Generic;
using System.Diagnostics;
using BossPilot;
using Microsoft.Xna.Framework;

// Copy this file unchanged to the baseline simulator. Define BASELINE to omit
// the new sensor only. The physical attacks and the player's physics are fixed.
internal static class BlockScenarios {
    public static void Run(Motion initial,Action<bool,string> check,int passes) {
        var nav=new Navigation();
        var terrain=new Terrain();
        var hazards=new List<Hazard>();
        string[] names={"dash-only","two attacks","false windup","closing exit"};
        for(int scenario=0;scenario<names.Length;scenario++) {
            var times=new List<double>();
            int length=scenario==3 ? 100 : 48;
            int affected=0,hits=0,ready=0,dashes=0,first=0,open=0;
            const int count=12;
            for(int pass=0;pass<=passes;pass++) {
                long elapsed=0;
                affected=hits=ready=dashes=first=open=0;
                for(int i=0;i<count;i++) {
                    int before=hits;
                    int sign=i%2==0 ? 1 : -1;
                    float speed=20+i/2;
                    Motion m=initial with {NoBoss=true};
                    Vector2 aim=default;
                    Vector2 boss=new(410*sign,-21);
#if !BASELINE
                    Windup track=new();
#endif
                    for(int tick=0;tick<length;tick++) {
                        hazards.Clear();
                        m.DashSpeed=m.Dashing || m.DashReadyIn>24 ? 0 : initial.DashSpeed;
                        if(scenario==0 || scenario==3) {
                            // Five ticks to impact. Even full horizontal acceleration
                            // cannot take a standing player outside the column.
                            if(tick<10) hazards.Add(new(new(0,-21+(tick-5)*speed),new(0,speed),new(30,28),Last:10-tick));
                            if(scenario==3 && tick<98) {
                                // This lane closes after the one-second path ends.
                                // Compare the initial side as well as actual contacts.
                                hazards.Add(new(new(sign*485,-21),default,new(310,230),
                                    Wait:Math.Max(0,65-tick),Last:98-tick));
                            }
                        }
                        if(scenario==1) {
                            if(tick<19) hazards.Add(new(new(sign*(9-tick)*speed,-21),new(-sign*speed,0),i<6 ? new(15,27) : new(35,30),Contact:i>=6,Last:19-tick));
                            if(tick==22) {
                                if(m.DashReadyIn==0 && !m.Dashing) ready++;
                                aim=m.Center+m.Velocity*4;
                            }
                            if(tick>=22 && tick<34)
                                hazards.Add(new(aim+new Vector2(0,(tick-26)*32),new(0,32),new(26,29),Last:34-tick));
                        }
                        long start=Stopwatch.GetTimestamp();
                        if(scenario==2) {
                            var v=new Vector2(-sign*Math.Max(0,12-tick),0);
                            boss+=v;
                            hazards.Add(new(boss,v,new(42,56),Boss:true,Npc:1));
#if !BASELINE
                            var preview=track.Observe((uint)tick,1,1,boss,v,new(tick>=4?1:0,0),
                                m.Center,m.Velocity,new(42,56));
                            if(preview.HasValue) hazards.Add(preview.Value);
#endif
                        }
                        Move move=nav.Choose(terrain,m,default,default,hazards);
                        elapsed+=Stopwatch.GetTimestamp()-start;
                        if(move.Dash) {
                            dashes++;
                            if(tick==0) {
                                first++;
                                if(move.Direction==-sign) open++;
                            }
                        }
                        Motion next=Branch.Advance(m,move,terrain,false,false);
                        if(Branch.Contact(m,hazards,next.Center,false)!="-") hits++;
                        next.Previous=nav.NextRoute;
                        m=next;
                    }
                    if(hits>before) affected++;
                }
                if(pass>0) times.Add(1e6*elapsed/Stopwatch.Frequency/(count*length));
            }
            times.Sort();
            Console.WriteLine($"{names[scenario]}: with_contact={affected}/{count} contact_ticks={hits} dashes={dashes} first={first}"+
                (scenario==1?$" ready_before_second={ready}/{count}":"")+
                (scenario==3?$" chose_open_side={open}/{count}":"")+
                $" median_us/tick={times[times.Count/2]:F2}");
#if !BASELINE
            check(hits==0 && (scenario switch {
                0 => first==count,
                1 => ready==count,
                2 => dashes==0,
                _ => open==count
            }),names[scenario]);
#endif
        }
    }
}
