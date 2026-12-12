// src/Gordian.App/Capture/CaptureFrameCosts.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Gordian.App.Graphics;

namespace Gordian.App.Capture
{
    /// <summary>
    /// What the capturing viewport's frames cost over one event, logged when the event ends (<c>docs/events/capture-mode.md</c>):
    /// the present intervals, the game update, the render thread's work from the frame's start to its present, and the
    /// capture's own steps on the render thread. Comparing an event recorded and disarmed shows what recording costs.
    /// </summary>
    internal sealed class CaptureFrameCosts
    {
        private readonly Dictionary<string, List<double>> _series = new();
        private readonly List<string> _order = new();
        private int _late;

        /// <summary>Adds a sample, in milliseconds, to the named series.</summary>
        public void Add(string name, double milliseconds)
        {
            if (!_series.TryGetValue(name, out var list))
            {
                _series[name] = list = new List<double>(1024);
                _order.Add(name);
            }
            list.Add(milliseconds);
        }

        /// <summary>Counts a frame whose update stepped more than two 60 Hz frames.</summary>
        public void AddLate() => _late++;

        /// <summary>Whether anything was recorded since the last <see cref="Clear"/>.</summary>
        public bool IsEmpty => _order.Count == 0;

        /// <summary>One line: per series the mean, median, p95 and max in ms (intervals also those over 40 ms), and the late frames.</summary>
        public string Summary()
        {
            var text = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            foreach (string name in _order)
            {
                var list = _series[name];
                if (list.Count == 0) continue;
                list.Sort();
                double sum = 0;
                foreach (double value in list) sum += value;
                if (text.Length > 0) text.Append("; ");
                text.Append(name).Append(' ').Append(string.Format(inv, "mean {0:0.00} median {1:0.00} p95 {2:0.00} max {3:0.00}",
                    sum / list.Count, ViewportPerformanceStats.Percentile<double>(CollectionsMarshal.AsSpan(list), 0.5),
                    ViewportPerformanceStats.Percentile<double>(CollectionsMarshal.AsSpan(list), 0.95), list[^1]));
                if (name == "interval") text.Append(" over 40 ms ").Append(list.FindAll(v => v > 40.0).Count.ToString(inv));
            }
            text.Append("; late frames ").Append(_late.ToString(inv));
            return text.ToString();
        }

        /// <summary>Starts over.</summary>
        public void Clear()
        {
            _series.Clear();
            _order.Clear();
            _late = 0;
        }
    }
}
