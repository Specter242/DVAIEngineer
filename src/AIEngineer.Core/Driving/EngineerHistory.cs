using System;
using System.Globalization;
using System.Text;

namespace AIEngineer.Core.Driving
{
    /// <summary>A single crew's recent activity. Only event transitions format text.
    /// The clock is elapsed game time, independent of the date or player's identity.</summary>
    public sealed class EngineerHistory
    {
        public const int Capacity = 32;
        private const int MaxText = 240;
        private readonly string[] lines = new string[Capacity];
        private int next;
        private EngineerReason reason;

        public int Count { get; private set; }

        /// <summary>Use stable codes so changing pressure and distance readouts do not fill the history.</summary>
        public void Observe(double seconds, EngineerReason current, string status)
        {
            if (current == reason)
                return;
            reason = current;
            if (current != EngineerReason.None)
                Record(seconds, string.IsNullOrEmpty(status) ? current.ToString() : status);
        }

        // Do not suppress the next crew's first warning if it matches the last crew's.
        public void ResetReason() => reason = EngineerReason.None;

        public void Record(double seconds, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var time = Math.Max(0L, (long)seconds);
            lines[next] = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}  {3}",
                time / 3600, time / 60 % 60, time % 60, SingleLine(text));
            next = (next + 1) % Capacity;
            if (Count < Capacity)
                Count++;
        }

        private static string SingleLine(string value)
        {
            if (value.Length > MaxText)
            {
                var end = MaxText - 1;
                if (char.IsHighSurrogate(value[end - 1]))
                    end--;
                value = value.Substring(0, end) + "…";
            }
            return value.Replace('\r', ' ').Replace('\n', ' ').Replace('<', '‹').Replace('>', '›');
        }

        /// <summary>Cached display row, newest first. A missing row yields an empty string.</summary>
        public string Line(int index) => index < 0 || index >= Count ? string.Empty
            : lines[(next + Capacity - 1 - index) % Capacity];

        /// <summary>Built on request, oldest event first for reading in a support ticket.</summary>
        public string Report(string header)
        {
            var result = new StringBuilder(SingleLine(header ?? string.Empty));
            for (var i = Count - 1; i >= 0; i--)
                result.AppendLine().Append(Line(i));
            return result.ToString();
        }
    }
}
