/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
*/

using System;
using System.Collections.Generic;
using System.Linq;

namespace QuantConnect.Securities
{
    /// <summary>
    /// Defines the trading sessions of an exchange from a given date on: one session per day of the week,
    /// plus the sessions of named kinds of day, such as an early close day.
    /// </summary>
    /// <remarks>
    /// A session is the list of segments that belong to one date. The segment times are offsets from that date's midnight
    /// in the exchange time zone, so a session can start the evening before (negative start) or end after midnight (end above 24 hours).
    /// </remarks>
    internal class MarketHoursSchedule
    {
        private static readonly MarketHoursSegment[] _noSession = Array.Empty<MarketHoursSegment>();

        private readonly IReadOnlyList<MarketHoursSegment>[] _sessions = new IReadOnlyList<MarketHoursSegment>[7];
        private readonly Dictionary<string, MarketHoursSegment[]> _namedSessions;
        private readonly LocalMarketHours[] _marketHours = new LocalMarketHours[7];

        /// <summary>
        /// The first date whose session is defined by this schedule
        /// </summary>
        public DateTime StartDate { get; }

        /// <summary>
        /// The names of the kinds of day this schedule defines a session for
        /// </summary>
        public IEnumerable<string> SessionNames => _namedSessions.Keys;

        /// <summary>
        /// The number of days a session of this schedule can start before its own date
        /// </summary>
        internal int DaysBefore { get; }

        /// <summary>
        /// The number of days a session of this schedule can end after its own date
        /// </summary>
        internal int DaysAfter { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="MarketHoursSchedule"/> class
        /// </summary>
        /// <param name="startDate">The first date whose session is defined by this schedule</param>
        /// <param name="sessions">The session of each day of the week, a missing day has no session</param>
        /// <param name="namedSessions">The session of each named kind of day, if any</param>
        public MarketHoursSchedule(DateTime startDate,
            IReadOnlyDictionary<DayOfWeek, IEnumerable<MarketHoursSegment>> sessions,
            IReadOnlyDictionary<string, IEnumerable<MarketHoursSegment>> namedSessions = null)
        {
            StartDate = startDate.Date;
            _namedSessions = new Dictionary<string, MarketHoursSegment[]>(StringComparer.OrdinalIgnoreCase);

            for (var day = 0; day < 7; day++)
            {
                _sessions[day] = sessions != null && sessions.TryGetValue((DayOfWeek)day, out var session)
                    ? CreateSession(session, ((DayOfWeek)day).ToString())
                    : _noSession;
            }
            if (namedSessions != null)
            {
                foreach (var kvp in namedSessions)
                {
                    var session = CreateSession(kvp.Value, kvp.Key);
                    // each kind of day gets its own instance, so that the name of a session can be found, see 'TryGetSessionName'
                    _namedSessions[kvp.Key] = session.Length == 0 ? new MarketHoursSegment[0] : session;
                }
            }

            var allSessions = _sessions.Concat<IReadOnlyList<MarketHoursSegment>>(_namedSessions.Values).ToList();
            DaysBefore = allSessions.Max(GetDaysBefore);
            DaysAfter = allSessions.Max(GetDaysAfter);

            for (var day = 0; day < 7; day++)
            {
                List<MarketHoursSegment> segments = null;
                for (var dayShift = -DaysAfter; dayShift <= DaysBefore; dayShift++)
                {
                    AddSessionParts(_sessions[(day + dayShift % 7 + 7) % 7], dayShift, ref segments);
                }
                _marketHours[day] = CreateMarketHours((DayOfWeek)day, segments);
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="MarketHoursSchedule"/> class that applies to every date,
        /// using the given hours of each day of the week as that day's session
        /// </summary>
        /// <param name="marketHours">The hours of each day of the week</param>
        internal MarketHoursSchedule(IReadOnlyDictionary<DayOfWeek, LocalMarketHours> marketHours)
        {
            StartDate = DateTime.MinValue;
            _namedSessions = new Dictionary<string, MarketHoursSegment[]>(StringComparer.OrdinalIgnoreCase);
            for (var day = 0; day < 7; day++)
            {
                // each day's session is that day's hours, so we use the given instances as they are
                _marketHours[day] = marketHours[(DayOfWeek)day];
                _sessions[day] = _marketHours[day].Segments;
            }
        }

        /// <summary>
        /// Gets the session of the given day of the week
        /// </summary>
        /// <param name="dayOfWeek">The day of the week</param>
        /// <returns>The segments of the session, empty if there is no session that day</returns>
        public IReadOnlyList<MarketHoursSegment> GetSession(DayOfWeek dayOfWeek)
        {
            return _sessions[(int)dayOfWeek];
        }

        /// <summary>
        /// Gets the session of the given kind of day
        /// </summary>
        /// <param name="name">The name of the kind of day</param>
        /// <param name="session">The segments of the session</param>
        /// <returns>True if this schedule defines a session for the given kind of day</returns>
        public bool TryGetSession(string name, out IReadOnlyList<MarketHoursSegment> session)
        {
            var result = _namedSessions.TryGetValue(name, out var segments);
            session = segments;
            return result;
        }

        /// <summary>
        /// Gets the name of the kind of day the given session is defined for
        /// </summary>
        /// <param name="session">A session returned by <see cref="TryGetSession"/></param>
        /// <param name="name">The name of the kind of day</param>
        /// <returns>True if the given session is the one this schedule defines for a kind of day</returns>
        internal bool TryGetSessionName(IReadOnlyList<MarketHoursSegment> session, out string name)
        {
            foreach (var kvp in _namedSessions)
            {
                if (ReferenceEquals(kvp.Value, session))
                {
                    name = kvp.Key;
                    return true;
                }
            }
            name = null;
            return false;
        }

        /// <summary>
        /// Creates a schedule like this one, where the session of the given days of the week is the given one
        /// </summary>
        /// <param name="session">The segments of the session</param>
        /// <param name="daysOfWeek">The days of the week to set the session for</param>
        /// <returns>The new schedule, which starts the same date and keeps the sessions of the named kinds of day</returns>
        internal MarketHoursSchedule WithSession(IEnumerable<MarketHoursSegment> session, IEnumerable<DayOfWeek> daysOfWeek)
        {
            var sessions = new Dictionary<DayOfWeek, IEnumerable<MarketHoursSegment>>(7);
            for (var day = 0; day < 7; day++)
            {
                sessions[(DayOfWeek)day] = _sessions[day];
            }
            // the segments of a session have to be sorted
            session = (session ?? Enumerable.Empty<MarketHoursSegment>()).OrderBy(segment => segment.Start).ToList();
            foreach (var dayOfWeek in daysOfWeek)
            {
                sessions[dayOfWeek] = session;
            }

            return new MarketHoursSchedule(StartDate, sessions,
                _namedSessions.ToDictionary(kvp => kvp.Key, kvp => (IEnumerable<MarketHoursSegment>)kvp.Value, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Gets the hours of the given day of the week, from midnight to midnight, when every day's session is its regular one
        /// </summary>
        /// <param name="dayOfWeek">The day of the week</param>
        /// <returns>The hours of that day of the week</returns>
        public LocalMarketHours GetMarketHours(DayOfWeek dayOfWeek)
        {
            return _marketHours[(int)dayOfWeek];
        }

        /// <summary>
        /// Adds to the given list the parts of a session that fall into a day
        /// </summary>
        /// <param name="session">The session</param>
        /// <param name="dayShift">The number of days from the day being built to the date of the session</param>
        /// <param name="segments">The list to add the parts to, created if required</param>
        internal static void AddSessionParts(IReadOnlyList<MarketHoursSegment> session, int dayShift, ref List<MarketHoursSegment> segments)
        {
            var shift = TimeSpan.FromDays(dayShift);
            for (var i = 0; i < session.Count; i++)
            {
                var segment = session[i];
                var start = segment.Start + shift;
                var end = segment.End + shift;
                if (end <= TimeSpan.Zero || start >= Time.OneDay)
                {
                    continue;
                }

                if (start < TimeSpan.Zero)
                {
                    start = TimeSpan.Zero;
                }
                if (end > Time.OneDay)
                {
                    end = Time.OneDay;
                }

                segments ??= new List<MarketHoursSegment>();
                segments.Add(start == segment.Start && end == segment.End ? segment : new MarketHoursSegment(segment.State, start, end));
            }
        }

        /// <summary>
        /// Creates the hours of a day out of the session parts that fall into it
        /// </summary>
        internal static LocalMarketHours CreateMarketHours(DayOfWeek dayOfWeek, List<MarketHoursSegment> segments)
        {
            if (segments == null || segments.Count == 0)
            {
                return LocalMarketHours.ClosedAllDay(dayOfWeek);
            }

            if (segments.Count > 1)
            {
                // the parts come from more than one session, so they aren't sorted yet. It's a stable sort
                var sorted = segments.OrderBy(segment => segment.Start).ToList();
                for (var i = sorted.Count - 2; i >= 0; i--)
                {
                    // two sessions shouldn't overlap, if they do the later one prevails from its start
                    if (sorted[i].End > sorted[i + 1].Start)
                    {
                        if (sorted[i].Start >= sorted[i + 1].Start)
                        {
                            sorted.RemoveAt(i);
                        }
                        else
                        {
                            sorted[i] = new MarketHoursSegment(sorted[i].State, sorted[i].Start, sorted[i + 1].Start);
                        }
                    }
                }
                segments = sorted;
            }

            return new LocalMarketHours(dayOfWeek, segments);
        }

        /// <summary>
        /// Gets the number of days the given session starts before its own date
        /// </summary>
        internal static int GetDaysBefore(IReadOnlyList<MarketHoursSegment> session)
        {
            if (session.Count == 0 || session[0].Start >= TimeSpan.Zero)
            {
                return 0;
            }
            return (int)Math.Ceiling(-session[0].Start.TotalDays);
        }

        /// <summary>
        /// Gets the number of days the given session ends after its own date
        /// </summary>
        internal static int GetDaysAfter(IReadOnlyList<MarketHoursSegment> session)
        {
            if (session.Count == 0 || session[session.Count - 1].End <= Time.OneDay)
            {
                return 0;
            }
            return (int)Math.Ceiling(session[session.Count - 1].End.TotalDays) - 1;
        }

        /// <summary>
        /// Creates a session out of the given segments, making sure they are valid
        /// </summary>
        internal static MarketHoursSegment[] CreateSession(IEnumerable<MarketHoursSegment> segments, string name)
        {
            // same as the hours of a day, we assume closed if no segment exists
            var session = (segments ?? Enumerable.Empty<MarketHoursSegment>()).Where(segment => segment.State != MarketHoursState.Closed).ToArray();
            for (var i = 0; i < session.Length; i++)
            {
                if (session[i].End <= session[i].Start)
                {
                    throw new ArgumentException($"Invalid '{name}' session: the segment starting at {session[i].Start} doesn't end after it starts");
                }
                if (i > 0 && session[i].Start < session[i - 1].End)
                {
                    throw new ArgumentException($"Invalid '{name}' session: the segment starting at {session[i].Start} starts before the previous one ends");
                }
            }
            return session.Length == 0 ? _noSession : session;
        }
    }
}
