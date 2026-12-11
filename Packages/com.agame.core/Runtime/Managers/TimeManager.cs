using System;
using System.Globalization;

namespace AGame.Core
{
    /// <summary>
    ///     Central, trustworthy clock and time-math helper.
    ///
    ///     Prefer <see cref="ServerTime" /> for anything a player could cheat by changing their
    ///     device clock (cooldowns, daily rewards, energy refill). Call <see cref="SyncServerTime" />
    ///     once after fetching authoritative time from your backend; until then everything falls
    ///     back to device UTC.
    ///
    ///     The persistent timer helpers (StartTimer/GetRemaining/IsReady) store their end time via
    ///     <see cref="SaveManager" />, so they survive app restarts — that's what makes them usable
    ///     for offline progress, buff durations, and refill timers.
    /// </summary>
    public static class TimeManager
    {
        #region Fields

        // Difference between authoritative server UTC and this device's UTC, captured at sync time.
        // ServerTime = device UtcNow + this offset.
        private static TimeSpan _serverOffset = TimeSpan.Zero;

        private const string TimerKeyPrefix = "AGameCore_Time_";

        #endregion

        #region Time sources

        /// <summary>Device local wall-clock time. For display only — do not gate rewards on it.</summary>
        public static DateTime Now => DateTime.Now;

        /// <summary>Device UTC time.</summary>
        public static DateTime UtcNow => DateTime.UtcNow;

        /// <summary>
        ///     Server-corrected UTC time. Equals <see cref="UtcNow" /> until <see cref="SyncServerTime" />
        ///     is called. Use this as the single source of truth for all gameplay timing.
        /// </summary>
        public static DateTime ServerTime => DateTime.UtcNow + _serverOffset;

        /// <summary>True once <see cref="SyncServerTime" /> has been called this session.</summary>
        public static bool IsServerTimeSynced { get; private set; }

        #endregion

        #region Server sync

        /// <summary>
        ///     Aligns <see cref="ServerTime" /> to authoritative time fetched from your backend.
        ///     Pass the server's current UTC. The offset is kept in memory only (re-sync each launch).
        /// </summary>
        public static void SyncServerTime(DateTime serverUtc)
        {
            _serverOffset = serverUtc.ToUniversalTime() - DateTime.UtcNow;
            IsServerTimeSynced = true;
        }

        /// <summary>
        ///     Same as <see cref="SyncServerTime(DateTime)" /> but takes an ISO-8601 / RFC-3339 string
        ///     as returned by most backends, e.g. "2026-07-22T10:30:00Z" or "2026-07-22T10:30:00+00:00".
        ///     Returns false (and leaves the clock unsynced) if the string can't be parsed.
        /// </summary>
        public static bool SyncServerTime(string serverUtcIso)
        {
            if (!TryParseUtc(serverUtcIso, out var parsed))
            {
                GameLog.LogError($"[TimeManager] Could not parse server time string '{serverUtcIso}'. " +
                                "Expected ISO-8601, e.g. \"2026-07-22T10:30:00Z\". Clock left unsynced.");
                return false;
            }

            SyncServerTime(parsed);
            return true;
        }

        /// <summary>
        ///     Syncs the clock from a Unix timestamp in <b>seconds</b> since 1970 UTC — the common
        ///     numeric server format. The <see cref="double" /> overload also accepts a float and
        ///     keeps fractional seconds; the <see cref="long" /> overload is for whole seconds.
        /// </summary>
        public static void SyncServerTimeUnix(long unixSeconds)
        {
            SyncServerTime(FromUnix(unixSeconds));
        }

        /// <inheritdoc cref="SyncServerTimeUnix(long)" />
        public static void SyncServerTimeUnix(double unixSeconds)
        {
            SyncServerTime(FromUnix(unixSeconds));
        }

        /// <summary>
        ///     Syncs from a Unix-<b>seconds</b> value the server sent as a numeric string
        ///     (e.g. "1753178400"). Returns false and leaves the clock unsynced if it isn't numeric.
        /// </summary>
        public static bool SyncServerTimeUnix(string unixSeconds)
        {
            if (!TryParseUnix(unixSeconds, out var seconds))
            {
                GameLog.LogError($"[TimeManager] Could not parse Unix-seconds string '{unixSeconds}'. " +
                                "Clock left unsynced.");
                return false;
            }

            SyncServerTimeUnix(seconds);
            return true;
        }

        #endregion

        #region Unix & parsing helpers

        /// <summary>Current server time as Unix seconds.</summary>
        public static long NowUnix => ToUnix(ServerTime);

        public static long ToUnix(DateTime utc)
        {
            return new DateTimeOffset(utc.ToUniversalTime()).ToUnixTimeSeconds();
        }

        public static DateTime FromUnix(long unixSeconds)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        }

        /// <summary>
        ///     Unix <b>seconds</b> → UTC, keeping fractional seconds. Also serves float callers
        ///     (float promotes to double). Goes through milliseconds so the fraction isn't lost.
        /// </summary>
        public static DateTime FromUnix(double unixSeconds)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(unixSeconds * 1000d)).UtcDateTime;
        }

        /// <summary>
        ///     Parses a numeric Unix-<b>seconds</b> string (e.g. "1753178400" or "1753178400.5"
        ///     when the server sends the number as a JSON string). Culture-invariant so a '.'
        ///     decimal is always understood. Returns false without throwing on non-numeric input.
        /// </summary>
        public static bool TryParseUnix(string unixSeconds, out double seconds)
        {
            return double.TryParse(unixSeconds, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
        }

        /// <summary>
        ///     Parses an ISO-8601 / RFC-3339 date string (e.g. a buff-expiry or sale-end time the
        ///     server sent) into UTC. A bare "Z", an explicit offset, or no offset all normalize
        ///     to UTC. Returns false without throwing if the string can't be parsed.
        ///     Pair with the calculators: <c>GetRemaining(ParseUtc(endIso))</c>.
        /// </summary>
        public static bool TryParseUtc(string iso, out DateTime utc)
        {
            if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                utc = parsed.UtcDateTime;
                return true;
            }

            utc = default;
            return false;
        }

        /// <summary>
        ///     Convenience form of <see cref="TryParseUtc" /> for direct use in the calculators.
        ///     On a parse failure it logs and returns <see cref="ServerTime" />, so downstream
        ///     GetRemaining returns ~0 / IsExpired returns true (treated as already elapsed)
        ///     rather than a wildly wrong time.
        /// </summary>
        public static DateTime ParseUtc(string iso)
        {
            if (TryParseUtc(iso, out var utc)) return utc;

            GameLog.LogError($"[TimeManager] Could not parse date string '{iso}'. " +
                            "Expected ISO-8601, e.g. \"2026-07-22T10:30:00Z\". Treating as already elapsed.");
            return ServerTime;
        }

        #endregion

        #region Calculators (difference / remaining / elapsed / expired)

        /// <summary>
        ///     Signed gap between two instants: <paramref name="to" /> − <paramref name="from" />.
        ///     Positive when <paramref name="to" /> is later. Call <c>.Duration()</c> on the result
        ///     for the absolute (always-positive) span, or <c>.TotalSeconds</c>/<c>.TotalHours</c> etc.
        ///     Neither argument has to be "now", so use this to compare any two dates.
        /// </summary>
        public static TimeSpan GetDifference(DateTime from, DateTime to)
        {
            return to.ToUniversalTime() - from.ToUniversalTime();
        }

        /// <summary>Signed gap (to − from) between two Unix-<b>seconds</b> instants.</summary>
        public static TimeSpan GetDifferenceUnix(double fromUnixSeconds, double toUnixSeconds)
        {
            return GetDifference(FromUnix(fromUnixSeconds), FromUnix(toUnixSeconds));
        }

        /// <summary>
        ///     Signed gap (to − from) between two Unix-<b>seconds</b> instants the server sent as
        ///     numeric strings. Returns Zero if either string isn't numeric.
        /// </summary>
        public static TimeSpan GetDifferenceUnix(string fromUnixSeconds, string toUnixSeconds)
        {
            if (!TryParseUnix(fromUnixSeconds, out var from) || !TryParseUnix(toUnixSeconds, out var to))
                return TimeSpan.Zero;

            return GetDifferenceUnix(from, to);
        }

        /// <summary>Time left until <paramref name="endUtc" />. Never negative (clamped to zero once past).</summary>
        public static TimeSpan GetRemaining(DateTime endUtc)
        {
            var remaining = endUtc.ToUniversalTime() - ServerTime;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        /// <summary>Time left in a window that started at <paramref name="startUtc" /> and lasts <paramref name="duration" />.</summary>
        public static TimeSpan GetRemaining(DateTime startUtc, TimeSpan duration)
        {
            return GetRemaining(startUtc.ToUniversalTime() + duration);
        }

        /// <summary>Time left until a Unix-<b>seconds</b> end time sent by the server. Never negative.</summary>
        public static TimeSpan GetRemainingUnix(double endUnixSeconds)
        {
            return GetRemaining(FromUnix(endUnixSeconds));
        }

        /// <summary>
        ///     Time left until a Unix-<b>seconds</b> end time the server sent as a numeric string.
        ///     Returns Zero if the string isn't numeric (treated as already elapsed).
        /// </summary>
        public static TimeSpan GetRemainingUnix(string endUnixSeconds)
        {
            return TryParseUnix(endUnixSeconds, out var seconds) ? GetRemainingUnix(seconds) : TimeSpan.Zero;
        }

        /// <summary>How long has elapsed since <paramref name="startUtc" />. Never negative.</summary>
        public static TimeSpan GetElapsed(DateTime startUtc)
        {
            var elapsed = ServerTime - startUtc.ToUniversalTime();
            return elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        }

        /// <summary>How long has elapsed since a Unix-<b>seconds</b> start time sent by the server. Never negative.</summary>
        public static TimeSpan GetElapsedUnix(double startUnixSeconds)
        {
            return GetElapsed(FromUnix(startUnixSeconds));
        }

        /// <summary>
        ///     How long has elapsed since a Unix-<b>seconds</b> start time the server sent as a
        ///     numeric string. Returns Zero if the string isn't numeric.
        /// </summary>
        public static TimeSpan GetElapsedUnix(string startUnixSeconds)
        {
            return TryParseUnix(startUnixSeconds, out var seconds) ? GetElapsedUnix(seconds) : TimeSpan.Zero;
        }

        /// <summary>True once the current time has passed <paramref name="endUtc" />.</summary>
        public static bool IsExpired(DateTime endUtc)
        {
            return ServerTime >= endUtc.ToUniversalTime();
        }

        /// <summary>True once the current time has passed a Unix-<b>seconds</b> end time sent by the server.</summary>
        public static bool IsExpiredUnix(double endUnixSeconds)
        {
            return IsExpired(FromUnix(endUnixSeconds));
        }

        /// <summary>
        ///     True once the current time has passed a Unix-<b>seconds</b> end time the server sent
        ///     as a numeric string. A non-numeric string is treated as already expired (returns true).
        /// </summary>
        public static bool IsExpiredUnix(string endUnixSeconds)
        {
            return !TryParseUnix(endUnixSeconds, out var seconds) || IsExpiredUnix(seconds);
        }

        #endregion

        #region Persistent timers (cooldowns, refills, buffs)

        // These survive app restarts, so they cover offline progress too.

        /// <summary>
        ///     Starts (or restarts) a named timer that finishes <paramref name="duration" /> from now.
        ///     Use for ability cooldowns, energy refill, buff durations, countdowns.
        /// </summary>
        public static void StartTimer(string key, TimeSpan duration)
        {
            SaveManager.SetString(TimerKeyPrefix + key, ToUnix(ServerTime + duration).ToString());
        }

        /// <summary>Time left on a timer started with <see cref="StartTimer" />. Zero if unknown or finished.</summary>
        public static TimeSpan GetRemaining(string key)
        {
            var raw = SaveManager.GetString(TimerKeyPrefix + key);
            if (!long.TryParse(raw, out var endUnix)) return TimeSpan.Zero;

            return GetRemaining(FromUnix(endUnix));
        }

        /// <summary>True when a named timer has finished (or was never started).</summary>
        public static bool IsReady(string key)
        {
            return GetRemaining(key) <= TimeSpan.Zero;
        }

        /// <summary>Forgets a named timer.</summary>
        public static void ClearTimer(string key)
        {
            SaveManager.Delete(TimerKeyPrefix + key);
        }

        #endregion

        #region Offline progress

        /// <summary>Stamps "now" under a key. Call when the game loses focus / quits.</summary>
        public static void MarkTimestamp(string key)
        {
            SaveManager.SetString(TimerKeyPrefix + key, ToUnix(ServerTime).ToString());
        }

        /// <summary>
        ///     How much real time passed since the last <see cref="MarkTimestamp" /> for this key.
        ///     Zero if there is no stored timestamp (e.g. first launch).
        /// </summary>
        public static TimeSpan GetElapsedSince(string key)
        {
            var raw = SaveManager.GetString(TimerKeyPrefix + key);
            if (!long.TryParse(raw, out var stampUnix)) return TimeSpan.Zero;

            return GetElapsed(FromUnix(stampUnix));
        }

        #endregion

        #region Daily reward

        /// <summary>
        ///     True if the server-time calendar day has rolled over since the last
        ///     <see cref="MarkClaimedToday" /> for this key (i.e. a new daily reward is available).
        /// </summary>
        public static bool IsNewDay(string key)
        {
            var stored = SaveManager.GetString(TimerKeyPrefix + "Day_" + key);
            return stored != ServerTime.ToString("yyyy-MM-dd");
        }

        /// <summary>Records that the daily reward for this key was claimed today (server time).</summary>
        public static void MarkClaimedToday(string key)
        {
            SaveManager.SetString(TimerKeyPrefix + "Day_" + key, ServerTime.ToString("yyyy-MM-dd"));
        }

        /// <summary>
        ///     Forgets the daily-claim record for this key, so <see cref="IsNewDay" /> reports true
        ///     again (reward available). Use for reset progress / logout, not to grant a normal daily.
        /// </summary>
        public static void ClearDaily(string key)
        {
            SaveManager.Delete(TimerKeyPrefix + "Day_" + key);
        }

        #endregion

        #region Formatting (display strings)

        /// <summary>
        ///     Clock-style countdown: "H:MM:SS" when an hour or more remains, otherwise "M:SS".
        ///     Hours roll past 24 (e.g. "30:05:00") rather than switching to days. Negative clamps to zero.
        ///     Pair with the calculators: <c>ToCountdown(GetRemaining(endUtc))</c>.
        /// </summary>
        public static string ToCountdown(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes}:{span.Seconds:00}";
        }

        /// <summary>
        ///     Compact human-readable duration using the two largest non-zero units:
        ///     "2d 5h", "5h 12m", "5m 30s", or "45s". Negative clamps to "0s".
        /// </summary>
        public static string ToCompact(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
            if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
            if (span.TotalMinutes >= 1) return $"{span.Minutes}m {span.Seconds}s";
            return $"{span.Seconds}s";
        }

        /// <summary>
        ///     Relative phrasing of an instant versus <see cref="ServerTime" />: "just now",
        ///     "5m ago", "in 2h", "3d ago". Uses the single largest unit for the gap.
        /// </summary>
        public static string ToRelative(DateTime utc)
        {
            var diff = GetDifference(ServerTime, utc); // positive when utc is in the future
            var abs = diff.Duration();

            if (abs.TotalMinutes < 1) return "just now";

            string unit;
            if (abs.TotalDays >= 1) unit = $"{(int)abs.TotalDays}d";
            else if (abs.TotalHours >= 1) unit = $"{(int)abs.TotalHours}h";
            else unit = $"{(int)abs.TotalMinutes}m";

            return diff > TimeSpan.Zero ? $"in {unit}" : $"{unit} ago";
        }

        /// <summary>
        ///     Days-aware clock countdown for multi-day timers: "2d 05:30:00" when a day or more
        ///     remains, otherwise falls back to <see cref="ToCountdown" /> ("H:MM:SS" / "M:SS").
        ///     Negative clamps to zero.
        /// </summary>
        public static string ToCountdownFull(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            return span.TotalDays >= 1
                ? $"{(int)span.TotalDays}d {span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}"
                : ToCountdown(span);
        }

        /// <summary>
        ///     Spelled-out duration using the two largest non-zero units, with correct singular/plural:
        ///     "2 days 5 hours", "5 minutes 30 seconds", "45 seconds". Zero → "0 seconds".
        ///     Good for tooltips/descriptions. Negative clamps to zero.
        /// </summary>
        public static string ToVerbose(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            if (span.TotalDays >= 1)
                return Join(Plural((int)span.TotalDays, "day"), Plural(span.Hours, "hour"));
            if (span.TotalHours >= 1)
                return Join(Plural((int)span.TotalHours, "hour"), Plural(span.Minutes, "minute"));
            if (span.TotalMinutes >= 1)
                return Join(Plural(span.Minutes, "minute"), Plural(span.Seconds, "second"));
            return Plural(span.Seconds, "second");
        }

        /// <summary>
        ///     Stopwatch time with hundredths of a second: "12.30s", "1:23.45", or "1:02:03.45"
        ///     once past an hour. For precision/reaction timers. Negative clamps to zero.
        /// </summary>
        public static string ToStopwatch(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            var cs = span.Milliseconds / 10; // hundredths of a second

            if (span.TotalHours >= 1)
                return $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}.{cs:00}";
            if (span.TotalMinutes >= 1)
                return $"{span.Minutes}:{span.Seconds:00}.{cs:00}";
            return $"{span.Seconds}.{cs:00}s";
        }

        // Builds "5 second" / "5 seconds" with the right suffix.
        private static string Plural(int value, string unit) => $"{value} {unit}{(value == 1 ? "" : "s")}";

        // Joins two unit strings, dropping a zero-valued second unit (e.g. "2 days" not "2 days 0 hours").
        private static string Join(string first, string second) =>
            second.StartsWith("0 ") ? first : $"{first} {second}";

        #endregion
    }
}
