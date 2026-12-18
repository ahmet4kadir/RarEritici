using System;
using System.Collections.Generic;

namespace RarEritici
{
    /// <summary>Son birkaç saniyenin ortalama hızını ölçer; ani iniş çıkışlar göstergeyi zıplatmaz.</summary>
    internal sealed class Pace
    {
        const double Window = 10, Warmup = 1.5; // sn

        struct Sample { public double Time; public long Value; }
        readonly Queue<Sample> samples = new Queue<Sample>();
        Sample last;

        public void Reset() => samples.Clear();

        public void Add(double time, long value)
        {
            if (samples.Count > 0 && value < last.Value) samples.Clear(); // Yeni aşama baştan sayar
            last = new Sample { Time = time, Value = value };
            samples.Enqueue(last);
            while (samples.Count > 2 && time - samples.Peek().Time > Window) samples.Dequeue();
        }

        /// <summary>Bayt/sn; ölçüm için henüz erkense null.</summary>
        public double? Rate
        {
            get
            {
                if (samples.Count < 2) return null;
                var first = samples.Peek();
                double span = last.Time - first.Time;
                return span < Warmup ? (double?)null : (last.Value - first.Value) / span;
            }
        }

        /// <summary>Hedefe kalan saniye; hız bilinmiyorsa ya da sıfırsa null.</summary>
        public double? SecondsTo(long target)
        {
            double? rate = Rate;
            return rate > 0 ? Math.Max(0, target - last.Value) / rate : null;
        }

        /// <summary>Tahmin kesin olmadığından yuvarlanır: "45 sn", "3 dk 20 sn", "25 dk", "1 sa 5 dk".</summary>
        public static string Describe(double seconds)
        {
            if (seconds < 10) return Lang.T("Birkaç saniye", "A few seconds");
            if (seconds > 99 * 3600) return Lang.T("99 saatten fazla", "More than 99 hours");
            string h = Lang.T(" sa", " h"), m = Lang.T(" dk", " min"), s = Lang.T(" sn", " s");
            int total = seconds < 55 ? Round(seconds, 5) : seconds < 595 ? Round(seconds, 10) : Round(seconds, 60);
            int hours = total / 3600, minutes = total / 60 % 60, rest = total % 60;
            if (hours > 0) return hours + h + (minutes > 0 ? " " + minutes + m : "");
            if (minutes > 0) return minutes + m + (rest > 0 ? " " + rest + s : "");
            return rest + s;
        }

        static int Round(double value, int step) => (int)Math.Round(value / step) * step;
    }
}
