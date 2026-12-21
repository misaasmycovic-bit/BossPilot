using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using BossPilot;

// Identical input frame by frame, followed by a closed-loop branch. Keep
// parsing, tile reconstruction and report generation outside the timer.
internal static class LogComparison {
    public static void Run(string[] args) {
        var nav=new Navigation();
        var times=new List<long>();
        int total=0,unsafeFrames=0,changed=0,finished=0,contacts=0,affected=0;
        Console.WriteLine("record frames changed unsafe original60 branch60 first stop limitations");
        for(int i=1;i<args.Length;i++) {
            using var stream=File.OpenRead(args[i]);
            var file=ReplayFile.Load(stream);
            int misses=0,different=0;
            foreach(var f in file.Frames) {
                if(f.Window==null) throw new InvalidDataException("Missing tile window");
                var m=f.Restore();
                var terrain=new RecordedTerrain(f.Window,m);
                long start=Stopwatch.GetTimestamp();
                var move=nav.Choose(terrain,m,f.Boss,f.Speed,f.Threats);
                long elapsed=Stopwatch.GetTimestamp()-start;
                if(total++>=60) times.Add(elapsed);
                if(!nav.CollisionFree) misses++;
                if(move!=f.Decision) different++;
            }
            var result=Branch.Run(file,60,"auto");
            if(result.Steps==60 && result.Stop==null) {
                finished++;
                contacts+=result.Contacts;
                if(result.Contacts>0) affected++;
            }
            Console.WriteLine($"{Path.GetFileNameWithoutExtension(args[i])} {file.Frames.Count} {different} {misses} "+
                $"{result.OriginalContacts} {result.Contacts} {result.FirstContact?.ToString()??"-"} {result.Stop??"end"} {string.Join(",",result.Limits)}");
            changed+=different;
            unsafeFrames+=misses;
        }
        Console.WriteLine($"frames={total} changed={changed} unsafe={unsafeFrames} complete={finished} with_contact={affected} contact_ticks={contacts}");
        if(times.Count==0) return;
        times.Sort();
        double Us(int pct)=>times[(times.Count-1)*pct/100]*1e6/Stopwatch.Frequency;
        Console.WriteLine(FormattableString.Invariant($"Choose n={times.Count} median_us={Us(50):F1} p95_us={Us(95):F1} p99_us={Us(99):F1}"));
    }
}
