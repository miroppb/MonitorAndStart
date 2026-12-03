using MonitorAndStart.v3.Enums;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MonitorAndStart.v3.Models
{
    public sealed class WorkflowSchedule
    {
        public ScheduleKind Kind { get; set; } = ScheduleKind.ManualOnly;
        public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);

        // Json.NET reuses the pre-populated collection instance and *adds* deserialized
        // values to it unless creation handling is explicitly replaced. Without this,
        // loading a weekly schedule that only contains Friday leaves all seven default
        // days in the list (and each open/save cycle appends another week).
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<TimeSpan> TimesOfDay { get; set; } = new();

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<DayOfWeek> DaysOfWeek { get; set; } = new() { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

        public DateTime? StartAt { get; set; }
        public DateTime? EndAt { get; set; }
        public MisfirePolicy Misfire { get; set; } = MisfirePolicy.Skip;
        public int JitterSeconds { get; set; }
        public bool RunOnStartup { get; set; }

        // Failure retry behavior. V2 retried linearly; v3 retries with bounded backoff.
        public int MaxRetryAttempts { get; set; } = 3;
        public TimeSpan RetryInitialDelay { get; set; }
        public double RetryBackoffMultiplier { get; set; } = 2.0;
        public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromHours(1);
        public bool AutoDisableAfterMaxRetries { get; set; } = true;
        public int ConsecutiveFailures { get; set; }
        public DateTime LastFailureUtc { get; set; }
        public bool TerminalFailureNotified { get; set; }

        /// <summary>
        /// Repairs legacy schedule data: removes duplicate/out-of-range weekdays and
        /// duplicate times. Older builds could persist a DaysOfWeek list containing
        /// many repeated entries because Json.NET appended the seven defaults to the
        /// stored value on every load. Those lists always end with the originally
        /// selected days, so the trailing run is the part worth keeping.
        /// Returns true when anything was actually changed.
        /// </summary>
        public bool Normalize()
        {
            var originalTimes = TimesOfDay?.ToList() ?? new List<TimeSpan>();
            var normalizedTimes = originalTimes
                .Where(time => time >= TimeSpan.Zero && time < TimeSpan.FromDays(1))
                .Distinct()
                .OrderBy(time => time)
                .ToList();
            TimesOfDay = normalizedTimes;

            var rawDays = DaysOfWeek ?? new List<DayOfWeek>();
            if (rawDays.Count > 7)
            {
                // A valid weekday selection has at most seven entries, so anything
                // longer is the Json.NET append corruption. It grew as
                // [Mon..Sun] + [Mon..Sun] + ... + originalSelection, which means the
                // original selection is the final (count % 7) entries (or the final
                // seven when the count is an exact multiple of seven).
                int tailLength = rawDays.Count % 7;
                if (tailLength == 0) tailLength = 7;
                rawDays = rawDays.Skip(rawDays.Count - tailLength).ToList();
            }

            var days = rawDays
                .Where(day => Enum.IsDefined(typeof(DayOfWeek), day))
                .Distinct()
                .OrderBy(day => ((int)day + 6) % 7)
                .ToList();
            if (days.Count == 0)
                days = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

            bool changed = !originalTimes.SequenceEqual(normalizedTimes)
                || !(DaysOfWeek ?? new List<DayOfWeek>()).SequenceEqual(days);
            DaysOfWeek = days;
            return changed;
        }

        public DateTime? ComputeNext(DateTime now, DateTime? lastRun)
        {
            if (EndAt.HasValue && now > EndAt.Value) return null;

            DateTime candidate = now;
            if (StartAt.HasValue && now < StartAt.Value) candidate = StartAt.Value;

            switch (Kind)
            {
                case ScheduleKind.ManualOnly:
                    return null;
                case ScheduleKind.OneTime:
                    if (StartAt.HasValue && (!lastRun.HasValue || lastRun.Value < StartAt.Value) && StartAt.Value >= now)
                        return StartAt.Value;
                    return null;
                case ScheduleKind.Interval:
                    if (lastRun.HasValue)
                    {
                        var next = lastRun.Value + Interval;
                        while (next <= now) next = next + Interval;
                        return ApplyBounds(next);
                    }
                    return ApplyBounds(candidate);
                case ScheduleKind.Daily:
                case ScheduleKind.Weekly:
                    return NextTimeOfDay(candidate, lastRun);
                case ScheduleKind.EveryNDaysAtTime:
                    return NextEveryNDaysAtTime(now, lastRun);
                case ScheduleKind.CronLike:
                    // Fallback to interval semantics for the simplified subset.
                    return (lastRun.HasValue ? lastRun.Value + Interval : candidate);
                default:
                    return null;
            }
        }

        private DateTime NextEveryNDaysAtTime(DateTime now, DateTime? lastRun)
        {
            int intervalDays = Math.Max(1, (int)Math.Ceiling(Interval.TotalDays));
            TimeSpan time = TimesOfDay.Count == 0 ? TimeSpan.Zero : TimesOfDay.Min();
            DateTime anchor = StartAt.HasValue
                ? StartAt.Value.Date + time
                : now.Date + time;
            DateTime? previousRun = lastRun.HasValue && lastRun.Value != default ? lastRun : null;

            if (!previousRun.HasValue)
            {
                while (anchor < now)
                    anchor = anchor.AddDays(intervalDays);
                return ApplyBounds(anchor);
            }

            if (previousRun.Value < anchor)
                return ApplyBounds(anchor);

            int elapsedDays = (previousRun.Value.Date - anchor.Date).Days;
            int periods = elapsedDays / intervalDays + 1;
            DateTime next = anchor.AddDays((long)periods * intervalDays);
            while (next <= now)
                next = next.AddDays(intervalDays);
            return ApplyBounds(next);
        }

        private DateTime NextTimeOfDay(DateTime candidate, DateTime? lastRun)
        {
            var times = TimesOfDay.Count == 0 ? new List<TimeSpan> { TimeSpan.Zero } : TimesOfDay.OrderBy(t => t).ToList();
            // Search up to 14 days ahead.
            for (int offset = 0; offset <= 14; offset++)
            {
                var date = candidate.Date.AddDays(offset);
                if (!DaysOfWeek.Contains(date.DayOfWeek)) continue;
                foreach (var t in times)
                {
                    var dt = date + t;
                    if (dt >= candidate && (!lastRun.HasValue || dt > lastRun.Value))
                        return ApplyBounds(dt);
                }
            }
            return ApplyBounds(candidate + TimeSpan.FromDays(1));
        }

        private DateTime ApplyBounds(DateTime dt)
        {
            if (StartAt.HasValue && dt < StartAt.Value) dt = StartAt.Value;
            if (EndAt.HasValue && dt > EndAt.Value) return EndAt.Value;
            if (JitterSeconds > 0)
            {
                // Deterministic-ish jitter based on ticks to avoid thundering herd.
                var jitter = new Random((int)(dt.Ticks % int.MaxValue)).Next(0, JitterSeconds + 1);
                dt = dt.AddSeconds(jitter);
            }
            return dt;
        }
    }
}