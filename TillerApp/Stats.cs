using System;
using System.Collections.Generic;
using System.Linq;

namespace TillerApp
{
    /// <summary>A piece of a time entry that falls on a single calendar day.</summary>
    public struct DayChunk
    {
        public DateTime Day;
        public string ProjectId;
        public double Seconds;
    }

    public static class Stats
    {
        /// <summary>Cuts entries (running ones up to now) at midnight and clips them to [from, to).</summary>
        public static List<DayChunk> Split(IEnumerable<TimeEntry> entries, DateTime from, DateTime to, DateTime now)
        {
            var result = new List<DayChunk>();
            foreach (var e in entries)
            {
                var start = e.Start > from ? e.Start : from;
                var end = e.End ?? now;
                if (end > to) end = to;
                while (start < end)
                {
                    var chunkEnd = start.Date.AddDays(1);
                    if (chunkEnd > end) chunkEnd = end;
                    result.Add(new DayChunk { Day = start.Date, ProjectId = e.ProjectId, Seconds = (chunkEnd - start).TotalSeconds });
                    start = chunkEnd;
                }
            }
            return result;
        }

        public static double Total(IEnumerable<TimeEntry> entries, DateTime from, DateTime to, DateTime now) =>
            Split(entries, from, to, now).Sum(c => c.Seconds);

        /// <summary>Monday of the week containing d.</summary>
        public static DateTime StartOfWeek(DateTime d) => d.Date.AddDays(-WeekdayIndex(d));

        /// <summary>0 = Monday … 6 = Sunday.</summary>
        public static int WeekdayIndex(DateTime d) => ((int)d.DayOfWeek + 6) % 7;

        public static DateTime StartOfMonth(DateTime d) => new DateTime(d.Year, d.Month, 1);
    }
}
