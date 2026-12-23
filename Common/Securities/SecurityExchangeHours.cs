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
using System.Runtime.CompilerServices;
using NodaTime;
using QuantConnect.Util;

namespace QuantConnect.Securities
{
    /// <summary>
    /// Represents the schedule of a security exchange. This includes daily regular and extended market hours
    /// as well as holidays, early closes and late opens.
    /// </summary>
    /// <remarks>
    /// This type assumes that IsOpen will be called with increasingly future times, that is, the calls should never back
    /// track in time. This assumption is required to prevent time zone conversions on every call.
    /// </remarks>
    public class SecurityExchangeHours
    {
        private CachedLocalMarketHours _cachedMarketHours;

        private HashSet<long> _holidays;
        private HashSet<long> _bankHolidays;
        private IReadOnlyDictionary<DateTime, TimeSpan> _earlyCloses;
        private IReadOnlyDictionary<DateTime, TimeSpan> _lateOpens;

        // the schedules sorted by start date, the last one is the current one
        private MarketHoursSchedule[] _schedules;
        // the dates whose session is given explicitly or is the one of a named kind of day
        private Dictionary<long, IReadOnlyList<MarketHoursSegment>> _dateSessions;
        // the days whose hours aren't the regular ones of their day of the week.
        // Null if every session stays within its own date, those days are the dates of the collections above then
        private HashSet<long> _irregularDates;
        // the number of days a session can start before, and end after, its own date
        private int _daysBefore;
        private int _daysAfter;
        private Dictionary<DayOfWeek, LocalMarketHours> _openHoursByDay;
        private static List<DayOfWeek> daysOfWeek = new List<DayOfWeek>() {
                DayOfWeek.Sunday,
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday,
                DayOfWeek.Friday,
                DayOfWeek.Saturday
        };

        /// <summary>
        /// Gets the time zone this exchange resides in
        /// </summary>
        public DateTimeZone TimeZone { get; private set; }

        /// <summary>
        /// Gets the holidays for the exchange
        /// </summary>
        public HashSet<DateTime> Holidays
        {
            get { return _holidays.ToHashSet(x => new DateTime(x)); }
        }

        /// <summary>
        /// Gets the bank holidays for the exchange
        /// </summary>
        /// <remarks>In some markets and assets, like CME futures, there are tradable dates (market open) which
        /// should not be considered for expiration rules due to banks being closed</remarks>
        public HashSet<DateTime> BankHolidays
        {
            get { return _bankHolidays.ToHashSet(x => new DateTime(x)); }
        }

        /// <summary>
        /// Gets the market hours for this exchange
        /// </summary>
        /// <remarks>
        /// This returns the regular schedule for each day, without taking into account special cases
        /// such as holidays, early closes, or late opens. If the schedule changed through time this is the current one.
        /// In order to get the actual market hours for a specific date, use <see cref="GetMarketHours(DateTime)"/>
        /// </remarks>
        public IReadOnlyDictionary<DayOfWeek, LocalMarketHours> MarketHours => _openHoursByDay;

        /// <summary>
        /// Gets the schedules of this exchange sorted by the date they start to apply, the last one is the current one
        /// </summary>
        internal IReadOnlyList<MarketHoursSchedule> Schedules => _schedules;

        /// <summary>
        /// Gets the early closes for this exchange
        /// </summary>
        public IReadOnlyDictionary<DateTime, TimeSpan> EarlyCloses => _earlyCloses;

        /// <summary>
        /// Gets the late opens for this exchange
        /// </summary>
        public IReadOnlyDictionary<DateTime, TimeSpan> LateOpens => _lateOpens;

        /// <summary>
        /// Gets the most common tradable time during the market week.
        /// For a normal US equity trading day this is 6.5 hours.
        /// This does NOT account for extended market hours and only
        /// considers <see cref="MarketHoursState.Market"/>
        /// </summary>
        public TimeSpan RegularMarketDuration { get; private set; }

        /// <summary>
        /// Checks whether the market is always open or not
        /// </summary>
        public bool IsMarketAlwaysOpen { private set; get; }

        /// <summary>
        /// Gets a <see cref="SecurityExchangeHours"/> instance that is always open
        /// </summary>
        public static SecurityExchangeHours AlwaysOpen(DateTimeZone timeZone)
        {
            var dayOfWeeks = Enum.GetValues(typeof(DayOfWeek)).OfType<DayOfWeek>();
            return new SecurityExchangeHours(timeZone,
                Enumerable.Empty<DateTime>(),
                dayOfWeeks.Select(LocalMarketHours.OpenAllDay).ToDictionary(x => x.DayOfWeek),
                new Dictionary<DateTime, TimeSpan>(),
                new Dictionary<DateTime, TimeSpan>()
                );
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SecurityExchangeHours"/> class
        /// </summary>
        /// <param name="timeZone">The time zone the dates and hours are represented in</param>
        /// <param name="holidayDates">The dates this exchange is closed for holiday</param>
        /// <param name="marketHoursForEachDayOfWeek">The exchange's schedule for each day of the week</param>
        /// <param name="earlyCloses">The dates this exchange has an early close</param>
        /// <param name="lateOpens">The dates this exchange has a late open</param>
        public SecurityExchangeHours(
            DateTimeZone timeZone,
            IEnumerable<DateTime> holidayDates,
            Dictionary<DayOfWeek, LocalMarketHours> marketHoursForEachDayOfWeek,
            IReadOnlyDictionary<DateTime, TimeSpan> earlyCloses,
            IReadOnlyDictionary<DateTime, TimeSpan> lateOpens,
            IEnumerable<DateTime> bankHolidayDates = null)
        {
            TimeZone = timeZone;
            _holidays = holidayDates.Select(x => x.Date.Ticks).ToHashSet();
            _bankHolidays = (bankHolidayDates ?? Enumerable.Empty<DateTime>()).Select(x => x.Date.Ticks).ToHashSet();
            _earlyCloses = earlyCloses;
            _lateOpens = lateOpens;
            _openHoursByDay = marketHoursForEachDayOfWeek;

            for (var i = 0; i < daysOfWeek.Count; i++)
            {
                if (!_openHoursByDay.ContainsKey(daysOfWeek[i]))
                {
                    // assign to our dictionary that we're closed this day
                    _openHoursByDay[daysOfWeek[i]] = LocalMarketHours.ClosedAllDay(daysOfWeek[i]);
                }
            }

            // each day of the week is its own session, the same for every date
            _schedules = new[] { new MarketHoursSchedule(_openHoursByDay) };

            Initialize();
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SecurityExchangeHours"/> class
        /// </summary>
        /// <param name="timeZone">The time zone the dates and hours are represented in</param>
        /// <param name="schedules">The schedules of the exchange, each one applies from its start date until the next one starts</param>
        /// <param name="dateOverrides">The dates whose session is not the regular one of their day of the week</param>
        /// <param name="bankHolidayDates">The dates the exchange trades but which are not business days</param>
        internal SecurityExchangeHours(
            DateTimeZone timeZone,
            IEnumerable<MarketHoursSchedule> schedules,
            IReadOnlyDictionary<DateTime, MarketHoursDateOverride> dateOverrides = null,
            IEnumerable<DateTime> bankHolidayDates = null)
        {
            TimeZone = timeZone;
            _schedules = (schedules ?? Enumerable.Empty<MarketHoursSchedule>()).OrderBy(x => x.StartDate).ToArray();
            if (_schedules.Length == 0)
            {
                throw new ArgumentException(Messages.SecurityExchangeHours.ScheduleRequired, nameof(schedules));
            }
            for (var i = 1; i < _schedules.Length; i++)
            {
                if (_schedules[i].StartDate == _schedules[i - 1].StartDate)
                {
                    throw new ArgumentException(Messages.SecurityExchangeHours.DuplicateScheduleStartDate(_schedules[i].StartDate), nameof(schedules));
                }
            }

            _holidays = new HashSet<long>();
            _bankHolidays = (bankHolidayDates ?? Enumerable.Empty<DateTime>()).Select(x => x.Date.Ticks).ToHashSet();
            var earlyCloses = new Dictionary<DateTime, TimeSpan>();
            var lateOpens = new Dictionary<DateTime, TimeSpan>();
            if (dateOverrides != null)
            {
                foreach (var kvp in dateOverrides)
                {
                    var date = kvp.Key.Date;
                    var dateOverride = kvp.Value;
                    if (dateOverride.IsClosed)
                    {
                        _holidays.Add(date.Ticks);
                    }
                    else if (dateOverride.SessionName == null && dateOverride.Session == null)
                    {
                        // the regular session, opening later and/or closing earlier
                        if (dateOverride.Close.HasValue)
                        {
                            earlyCloses[date] = dateOverride.Close.Value;
                        }
                        if (dateOverride.Open.HasValue)
                        {
                            lateOpens[date] = dateOverride.Open.Value;
                        }
                    }
                    else
                    {
                        var schedule = GetSchedule(date);
                        var session = dateOverride.Session;
                        if (session == null && !schedule.TryGetSession(dateOverride.SessionName, out session))
                        {
                            throw new ArgumentException(Messages.SecurityExchangeHours.SessionNotFound(dateOverride.SessionName, date), nameof(dateOverrides));
                        }

                        _dateSessions ??= new Dictionary<long, IReadOnlyList<MarketHoursSegment>>();
                        _dateSessions[date.Ticks] = session;

                        // these don't change the session, they let consumers know the regular hours are shorter that date
                        var regularSession = schedule.GetSession(date.DayOfWeek);
                        var regularOpen = GetFirstSegmentStart(regularSession);
                        var regularClose = GetLastSegmentEnd(regularSession);
                        var open = GetFirstSegmentStart(session);
                        var close = GetLastSegmentEnd(session);
                        if (regularClose.HasValue && close.HasValue && close.Value < regularClose.Value)
                        {
                            earlyCloses[date] = close.Value;
                        }
                        if (regularOpen.HasValue && open.HasValue && open.Value > regularOpen.Value)
                        {
                            lateOpens[date] = open.Value;
                        }
                    }
                }
            }
            _earlyCloses = earlyCloses;
            _lateOpens = lateOpens;

            // what doesn't take a date reflects the current schedule
            var currentSchedule = _schedules[_schedules.Length - 1];
            _openHoursByDay = daysOfWeek.ToDictionary(day => day, day => currentSchedule.GetMarketHours(day));

            Initialize();
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SecurityExchangeHours"/> class with the schedules, holidays, early closes
        /// and late opens of the given exchange hours, in another time zone. The local dates and times are kept as they are.
        /// </summary>
        /// <remarks>Unlike creating new exchange hours from <see cref="MarketHours"/>, which is the current schedule only,
        /// this keeps the schedules that applied in the past</remarks>
        /// <param name="timeZone">The time zone the dates and hours are represented in</param>
        /// <param name="exchangeHours">The exchange hours to copy</param>
        internal SecurityExchangeHours(DateTimeZone timeZone, SecurityExchangeHours exchangeHours)
        {
            if (exchangeHours == null)
            {
                throw new ArgumentNullException(nameof(exchangeHours));
            }

            // none of these change once created, so they can be shared
            Update(exchangeHours);
            TimeZone = timeZone;
        }

        /// <summary>
        /// Gets the dates whose session is not the regular one of their day of the week, and what replaces it:
        /// the holidays, the early closes and late opens, and the dates with a session of their own
        /// </summary>
        /// <returns>What replaces the regular session, keyed by date</returns>
        internal Dictionary<DateTime, MarketHoursDateOverride> GetDateOverrides()
        {
            var result = new Dictionary<DateTime, MarketHoursDateOverride>();
            foreach (var kvp in _earlyCloses)
            {
                result[kvp.Key.Date] = MarketHoursDateOverride.Times(_lateOpens.TryGetValue(kvp.Key, out var lateOpen) ? lateOpen : null, kvp.Value);
            }
            foreach (var kvp in _lateOpens)
            {
                if (!_earlyCloses.ContainsKey(kvp.Key))
                {
                    result[kvp.Key.Date] = MarketHoursDateOverride.Times(kvp.Value, null);
                }
            }

            if (_dateSessions != null)
            {
                // a session of its own is what applies that date, its early close and late open are only informative
                foreach (var kvp in _dateSessions)
                {
                    var date = new DateTime(kvp.Key);
                    result[date] = GetSchedule(date).TryGetSessionName(kvp.Value, out var sessionName)
                        ? MarketHoursDateOverride.Named(sessionName)
                        : MarketHoursDateOverride.WithSession(kvp.Value);
                }
            }

            // a holiday prevails over anything else
            foreach (var holiday in _holidays)
            {
                result[new DateTime(holiday)] = MarketHoursDateOverride.Closed;
            }
            return result;
        }

        /// <summary>
        /// Creates new exchange hours like these ones, where the regular session of the given days of the week is the given one.
        /// </summary>
        /// <remarks>The schedules that applied in the past, the holidays and the bank holidays are kept. On an early close or
        /// late open date the given session closes earlier or opens later, also if that date had a session of its own</remarks>
        /// <param name="marketHoursSegments">The segments of the session, such as premarket/market/postmarket</param>
        /// <param name="days">The days of the week to set the session for</param>
        /// <returns>The new exchange hours</returns>
        internal SecurityExchangeHours WithMarketHours(IEnumerable<MarketHoursSegment> marketHoursSegments, IReadOnlyCollection<DayOfWeek> days)
        {
            var session = (marketHoursSegments ?? Enumerable.Empty<MarketHoursSegment>()).ToList();
            var schedules = new List<MarketHoursSchedule>(_schedules.Length);
            for (var i = 0; i < _schedules.Length; i++)
            {
                schedules.Add(_schedules[i].WithSession(session, days));
            }

            var dateOverrides = GetDateOverrides();
            if (_dateSessions != null)
            {
                foreach (var ticks in _dateSessions.Keys)
                {
                    var date = new DateTime(ticks);
                    if (_holidays.Contains(ticks) || !days.Contains(date.DayOfWeek))
                    {
                        continue;
                    }

                    // the session of this date replaced the regular one, which is being set, so we keep what it meant for the regular hours
                    var hasLateOpen = _lateOpens.TryGetValue(date, out var lateOpen);
                    var hasEarlyClose = _earlyCloses.TryGetValue(date, out var earlyClose);
                    if (hasLateOpen || hasEarlyClose)
                    {
                        dateOverrides[date] = MarketHoursDateOverride.Times(hasLateOpen ? lateOpen : null, hasEarlyClose ? earlyClose : null);
                    }
                    else
                    {
                        dateOverrides.Remove(date);
                    }
                }
            }

            return new SecurityExchangeHours(TimeZone, schedules, dateOverrides, _bankHolidays.Select(ticks => new DateTime(ticks)));
        }

        /// <summary>
        /// Determines if the exchange is open at the specified local date time.
        /// </summary>
        /// <param name="localDateTime">The time to check represented as a local time</param>
        /// <param name="extendedMarketHours">True to use the extended market hours, false for just regular market hours</param>
        /// <returns>True if the exchange is considered open at the specified time, false otherwise</returns>
        public bool IsOpen(DateTime localDateTime, bool extendedMarketHours)
        {
            return GetMarketHours(localDateTime).IsOpen(localDateTime.TimeOfDay, extendedMarketHours);
        }

        /// <summary>
        /// Determines if the exchange is open at any point in time over the specified interval.
        /// </summary>
        /// <param name="startLocalDateTime">The start of the interval in local time</param>
        /// <param name="endLocalDateTime">The end of the interval in local time</param>
        /// <param name="extendedMarketHours">True to use the extended market hours, false for just regular market hours</param>
        /// <returns>True if the exchange is considered open at the specified time, false otherwise</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsOpen(DateTime startLocalDateTime, DateTime endLocalDateTime, bool extendedMarketHours)
        {
            if (startLocalDateTime == endLocalDateTime)
            {
                // if we're testing an instantaneous moment, use the other function
                return IsOpen(startLocalDateTime, extendedMarketHours);
            }

            // we must make intra-day requests to LocalMarketHours, so check for a day gap
            var start = startLocalDateTime;
            var end = new DateTime(Math.Min(endLocalDateTime.Ticks, start.Date.Ticks + Time.OneDay.Ticks - 1));
            do
            {
                // check to see if the market is open
                var marketHours = GetMarketHours(start);
                if (marketHours.IsOpen(start.TimeOfDay, end.TimeOfDay, extendedMarketHours))
                {
                    return true;
                }

                start = start.Date.AddDays(1);
                end = new DateTime(Math.Min(endLocalDateTime.Ticks, end.Ticks + Time.OneDay.Ticks));
            }
            while (end > start);

            return false;
        }

        /// <summary>
        /// Determines if the exchange will be open on the date specified by the local date time
        /// </summary>
        /// <param name="localDateTime">The date time to check if the day is open</param>
        /// <param name="extendedMarketHours">True to consider days with extended market hours only as open</param>
        /// <returns>True if the exchange will be open on the specified date, false otherwise</returns>
        public bool IsDateOpen(DateTime localDateTime, bool extendedMarketHours = false)
        {
            var marketHours = GetMarketHours(localDateTime);
            if (marketHours.IsClosedAllDay)
            {
                // if we don't have hours for this day then we're not open
                return false;
            }

            if (marketHours.MarketDuration == TimeSpan.Zero)
            {
                // this date only has extended market hours, like sunday for futures, so we only return true if 'extendedMarketHours'
                return extendedMarketHours;
            }
            return true;
        }

        /// <summary>
        /// Determines if the given date is a trading day, that is, if it has a session of its own.
        /// </summary>
        /// <remarks>Unlike <see cref="IsDateOpen"/> this is not about the hours of the calendar day: a session that starts
        /// the evening before makes that evening open, but the trading day is the one the session belongs to. So for a
        /// session that runs from Sunday 21:00 to Monday 20:00, Monday is the trading day and Sunday is not</remarks>
        /// <param name="localDate">The date to check</param>
        /// <param name="extendedMarketHours">True to consider days with extended market hours only as trading days</param>
        /// <returns>True if the date has a session, false otherwise</returns>
        internal bool IsTradingDay(DateTime localDate, bool extendedMarketHours = false)
        {
            var session = GetSession(localDate.Date);
            for (var i = 0; i < session.Count; i++)
            {
                if (session[i].State == MarketHoursState.Market)
                {
                    return true;
                }
            }
            // a session that only has extended market hours, like sunday for futures
            return extendedMarketHours && session.Count > 0;
        }

        /// <summary>
        /// Gets the local date time corresponding to the first market open to the specified previous date
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for the last market open (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The previous market opening date time to the specified local date time</returns>
        public DateTime GetFirstDailyMarketOpen(DateTime localDateTime, bool extendedMarketHours)
        {
            return GetPreviousMarketOpen(localDateTime, extendedMarketHours, firstOpen: true);
        }

        /// <summary>
        /// Gets the local date time corresponding to the previous market open to the specified time
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for the last market open (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The previous market opening date time to the specified local date time</returns>
        public DateTime GetPreviousMarketOpen(DateTime localDateTime, bool extendedMarketHours)
        {
            return GetPreviousMarketOpen(localDateTime, extendedMarketHours, firstOpen: false);
        }

        /// <summary>
        /// Gets the local date time corresponding to the previous market open to the specified time
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for the last market open (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The previous market opening date time to the specified local date time</returns>
        public DateTime GetPreviousMarketOpen(DateTime localDateTime, bool extendedMarketHours, bool firstOpen)
        {
            var time = localDateTime;
            var marketHours = GetMarketHours(time);
            var nextMarketOpen = GetNextMarketOpen(time, extendedMarketHours);

            if (localDateTime == nextMarketOpen)
            {
                return localDateTime;
            }

            // let's loop for a week
            for (int i = 0; i < 9; i++)
            {
                DateTime? potentialResult = null;
                foreach (var segment in marketHours.Segments.Reverse())
                {
                    if ((time.Date + segment.Start <= localDateTime) &&
                        (segment.State == MarketHoursState.Market || extendedMarketHours))
                    {
                        var timeOfDay = time.Date + segment.Start;
                        if (firstOpen)
                        {
                            potentialResult = timeOfDay;
                        }
                        // Check the current segment is not part of another segment before
                        else if (GetNextMarketOpen(timeOfDay.AddTicks(-1), extendedMarketHours) == timeOfDay)
                        {
                            return timeOfDay;
                        }
                    }
                }

                if (potentialResult.HasValue)
                {
                    return potentialResult.Value;
                }

                time = time.AddDays(-1);
                marketHours = GetMarketHours(time);
            }

            throw new InvalidOperationException(Messages.SecurityExchangeHours.LastMarketOpenNotFound(localDateTime, IsMarketAlwaysOpen));
        }

        /// <summary>
        /// Gets the local date time corresponding to the next market open following the specified time
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for market open (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The next market opening date time following the specified local date time</returns>
        public DateTime GetNextMarketOpen(DateTime localDateTime, bool extendedMarketHours)
        {
            var time = localDateTime;
            var oneWeekLater = localDateTime.Date.AddDays(15);

            var lastDay = time.Date.AddDays(-1);
            var lastDayMarketHours = GetMarketHours(lastDay);
            var lastDaySegment = GetLastEligibleSegment(lastDayMarketHours);
            do
            {
                var marketHours = GetMarketHours(time);
                if (!marketHours.IsClosedAllDay)
                {
                    var marketOpenTimeOfDay = marketHours.GetMarketOpen(time.TimeOfDay, extendedMarketHours, lastDaySegment?.End);
                    // the open found can be the start of the session holding the reference time, so keep searching after that session ends
                    if (marketOpenTimeOfDay.HasValue && time.Date + marketOpenTimeOfDay.Value <= localDateTime)
                    {
                        for (var i = 0; i < marketHours.Segments.Count; i++)
                        {
                            var segment = marketHours.Segments[i];
                            if (segment.Start == marketOpenTimeOfDay.Value)
                            {
                                marketOpenTimeOfDay = marketHours.GetMarketOpen(segment.End, extendedMarketHours, lastDaySegment?.End);
                                break;
                            }
                        }
                    }

                    if (marketOpenTimeOfDay.HasValue)
                    {
                        return time.Date + marketOpenTimeOfDay.Value;
                    }

                    lastDaySegment = GetLastEligibleSegment(marketHours);
                }
                else
                {
                    lastDaySegment = null;
                }

                time = time.Date + Time.OneDay;
            }
            while (time < oneWeekLater);

            throw new ArgumentException(Messages.SecurityExchangeHours.UnableToLocateNextMarketOpenInTwoWeeks(IsMarketAlwaysOpen));

            // an excluded extended hours segment can't make the next day's opening a continuation
            MarketHoursSegment GetLastEligibleSegment(LocalMarketHours marketHours)
            {
                return extendedMarketHours
                    ? marketHours.Segments.LastOrDefault()
                    : marketHours.Segments.LastOrDefault(segment => segment.State == MarketHoursState.Market);
            }
        }

        /// <summary>
        /// Gets the local date time corresponding to the last market close following the specified date
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for market close (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The next market closing date time following the specified local date time</returns>
        public DateTime GetLastDailyMarketClose(DateTime localDateTime, bool extendedMarketHours)
        {
            return GetNextMarketClose(localDateTime, extendedMarketHours, lastClose: true);
        }

        /// <summary>
        /// Gets the local date time corresponding to the next market close following the specified time
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for market close (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <returns>The next market closing date time following the specified local date time</returns>
        public DateTime GetNextMarketClose(DateTime localDateTime, bool extendedMarketHours)
        {
            return GetNextMarketClose(localDateTime, extendedMarketHours, lastClose: false);
        }

        /// <summary>
        /// Gets the local date time corresponding to the next market close following the specified time
        /// </summary>
        /// <param name="localDateTime">The time to begin searching for market close (non-inclusive)</param>
        /// <param name="extendedMarketHours">True to include extended market hours in the search</param>
        /// <param name="lastClose">True if the last available close of the date should be returned, else the first will be used</param>
        /// <returns>The next market closing date time following the specified local date time</returns>
        public DateTime GetNextMarketClose(DateTime localDateTime, bool extendedMarketHours, bool lastClose)
        {
            var time = localDateTime;
            var oneWeekLater = localDateTime.Date.AddDays(15);
            do
            {
                var marketHours = GetMarketHours(time);
                if (!marketHours.IsClosedAllDay)
                {
                    // Get next day first segment. This is made because we need to check the segment returned
                    // by GetMarketClose() ends at segment.End and does not continue in the next segment. We get
                    // the next day's first segment for the case in which the next market close is the last segment
                    // of the current day
                    var nextSegment = GetNextOrPreviousSegment(time, isNextDay: true);
                    // an excluded extended hours segment can't make the current day's close a continuation
                    if (!extendedMarketHours && nextSegment?.State != MarketHoursState.Market)
                    {
                        nextSegment = null;
                    }
                    var marketCloseTimeOfDay = marketHours.GetMarketClose(time.TimeOfDay, extendedMarketHours, lastClose, nextSegment?.Start);
                    if (marketCloseTimeOfDay.HasValue)
                    {
                        var marketClose = time.Date + marketCloseTimeOfDay.Value;
                        if (localDateTime < marketClose)
                        {
                            return marketClose;
                        }
                    }
                }

                time = time.Date + Time.OneDay;
            }
            while (time < oneWeekLater);

            throw new ArgumentException(Messages.SecurityExchangeHours.UnableToLocateNextMarketCloseInTwoWeeks(IsMarketAlwaysOpen));
        }

        /// <summary>
        /// Returns next day first segment or previous day last segment
        /// </summary>
        /// <param name="time">Time of reference</param>
        /// <param name="isNextDay">True to get next day first segment. False to get previous day last segment</param>
        /// <returns>Next day first segment or previous day last segment</returns>
        private MarketHoursSegment GetNextOrPreviousSegment(DateTime time, bool isNextDay)
        {
            var nextOrPrevious = isNextDay ? 1 : -1;
            var nextOrPreviousDay = time.Date.AddDays(nextOrPrevious);
            var segments = GetMarketHours(nextOrPreviousDay).Segments;
            return isNextDay ? segments.FirstOrDefault() : segments.LastOrDefault();
        }

        /// <summary>
        /// Sets what is derived from the schedules and from the dates whose session is not the regular one
        /// </summary>
        private void Initialize()
        {
            // pick the most common market hours duration, if there's a tie, pick the larger duration
            RegularMarketDuration = _openHoursByDay.Values.GroupBy(lmh => lmh.MarketDuration)
                .OrderByDescending(grp => grp.Count())
                .ThenByDescending(grp => grp.Key)
                .First().Key;

            IsMarketAlwaysOpen = CheckIsMarketAlwaysOpen();

            _daysBefore = _schedules.Max(schedule => schedule.DaysBefore);
            _daysAfter = _schedules.Max(schedule => schedule.DaysAfter);
            if (_dateSessions != null)
            {
                _daysBefore = Math.Max(_daysBefore, _dateSessions.Values.Max(MarketHoursSchedule.GetDaysBefore));
                _daysAfter = Math.Max(_daysAfter, _dateSessions.Values.Max(MarketHoursSchedule.GetDaysAfter));
            }

            _irregularDates = null;
            if (_daysBefore > 0 || _daysAfter > 0)
            {
                // a session reaches days other than its own date, so a date without its regular session changes the hours of those days too
                _irregularDates = new HashSet<long>();
                foreach (var holiday in _holidays)
                {
                    AddIrregularDates(holiday);
                }
                foreach (var earlyClose in _earlyCloses.Keys)
                {
                    AddIrregularDates(earlyClose.Date.Ticks);
                }
                foreach (var lateOpen in _lateOpens.Keys)
                {
                    AddIrregularDates(lateOpen.Date.Ticks);
                }
                if (_dateSessions != null)
                {
                    foreach (var date in _dateSessions.Keys)
                    {
                        AddIrregularDates(date);
                    }
                }
                for (var i = 1; i < _schedules.Length; i++)
                {
                    // around the date a schedule starts a day can hold parts of sessions from both schedules
                    AddIrregularDates(_schedules[i].StartDate.Ticks);
                }
            }
        }

        private void AddIrregularDates(long sessionDate)
        {
            for (var day = -_daysBefore; day <= _daysAfter; day++)
            {
                _irregularDates.Add(sessionDate + day * Time.OneDay.Ticks);
            }
        }

        /// <summary>
        /// Check whether the market is always open or not
        /// </summary>
        /// <returns>True if the market is always open, false otherwise</returns>
        private bool CheckIsMarketAlwaysOpen()
        {
            for (var i = 0; i < daysOfWeek.Count; i++)
            {
                if (!_openHoursByDay[daysOfWeek[i]].IsOpenAllDay)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Gets the schedule that defines the session of the given date
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private MarketHoursSchedule GetSchedule(DateTime date)
        {
            var schedules = _schedules;
            for (var i = schedules.Length - 1; i > 0; i--)
            {
                if (date >= schedules[i].StartDate)
                {
                    return schedules[i];
                }
            }
            return schedules[0];
        }

        /// <summary>
        /// Determines whether the hours of the given day are not the regular ones of its day of the week
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsIrregularDate(DateTime date)
        {
            if (_irregularDates != null)
            {
                return _irregularDates.Contains(date.Ticks);
            }

            return _holidays.Contains(date.Ticks)
                || _earlyCloses.ContainsKey(date)
                || _lateOpens.ContainsKey(date)
                || _dateSessions != null && _dateSessions.ContainsKey(date.Ticks);
        }

        /// <summary>
        /// Gets the session of the given date. The segment times are offsets from the date's midnight,
        /// so the session can start before the date or end after it.
        /// </summary>
        private IReadOnlyList<MarketHoursSegment> GetSession(DateTime date)
        {
            if (_holidays.Contains(date.Ticks))
            {
                return Array.Empty<MarketHoursSegment>();
            }

            if (_dateSessions != null && _dateSessions.TryGetValue(date.Ticks, out var dateSession))
            {
                return dateSession;
            }

            var session = GetSchedule(date).GetSession(date.DayOfWeek);
            var hasEarlyClose = _earlyCloses.TryGetValue(date, out var earlyCloseTime);
            var hasLateOpen = _lateOpens.TryGetValue(date, out var lateOpenTime);
            if (!hasEarlyClose && !hasLateOpen)
            {
                return session;
            }

            return ApplyEarlyCloseAndLateOpen(session, hasEarlyClose, earlyCloseTime, hasLateOpen, lateOpenTime);
        }

        /// <summary>
        /// Helper to access the market hours field based on the day of week
        /// </summary>
        /// <param name="localDateTime">The local date time to retrieve market hours for</param>
        /// <remarks>
        /// This method will return an adjusted instance of <see cref="LocalMarketHours"/> for the specified date,
        /// that is, it will account for holidays, early closes, and late opens (e.g. if the security trades regularly on Mondays,
        /// but a specific Monday is a holiday, this method will return a <see cref="LocalMarketHours"/> that is closed all day).
        /// In order to get the regular schedule, use the <see cref="MarketHours"/> property.
        /// </remarks>
        public LocalMarketHours GetMarketHours(DateTime localDateTime)
        {
            var cachedMarketHours = _cachedMarketHours;
            var date = localDateTime.Date;
            if (cachedMarketHours?.Date == date)
            {
                return cachedMarketHours.LocalMarketHours;
            }

            LocalMarketHours marketHours;
            if (!IsIrregularDate(date))
            {
                marketHours = GetSchedule(date).GetMarketHours(date.DayOfWeek);
            }
            else if (_irregularDates == null)
            {
                // every session stays within its own date, so the hours of the day are the session of the date
                marketHours = _holidays.Contains(date.Ticks)
                    ? LocalMarketHours.ClosedAllDay(date.DayOfWeek)
                    : new LocalMarketHours(date.DayOfWeek, GetSession(date));
            }
            else
            {
                // the hours of the day are the parts of the sessions of the surrounding dates that fall into it
                List<MarketHoursSegment> segments = null;
                for (var dayShift = -_daysAfter; dayShift <= _daysBefore; dayShift++)
                {
                    MarketHoursSchedule.AddSessionParts(GetSession(date.AddDays(dayShift)), dayShift, ref segments);
                }
                marketHours = MarketHoursSchedule.CreateMarketHours(date.DayOfWeek, segments);
            }

            _cachedMarketHours = new(marketHours, date);
            return marketHours;
        }

        /// <summary>
        /// Applies an early close and/or a late open to the given session
        /// </summary>
        private static IReadOnlyList<MarketHoursSegment> ApplyEarlyCloseAndLateOpen(IReadOnlyList<MarketHoursSegment> marketHoursSegments,
            bool hasEarlyClose, TimeSpan earlyCloseTime, bool hasLateOpen, TimeSpan lateOpenTime)
        {
            // If the earlyCloseTime is within a segment, change the close time with it
            // and add it after the segments prior to the earlyCloseTime
            // Otherwise, just take the segments prior to the earlyCloseTime
            List<MarketHoursSegment> segmentsEarlyClose = null;
            if (hasEarlyClose)
            {
                var index = marketHoursSegments.Count;
                MarketHoursSegment newSegment = null;
                for (var i = 0; i < marketHoursSegments.Count; i++)
                {
                    var segment = marketHoursSegments[i];
                    if (segment.Start < earlyCloseTime && earlyCloseTime <= segment.End)
                    {
                        newSegment = new MarketHoursSegment(segment.State, segment.Start, earlyCloseTime);
                        index = i;
                        break;
                    }
                    else if (earlyCloseTime <= segment.Start)
                    {
                        // we will drop any remaining segment starting with this one, keeping the ones that ended before the early close
                        index = i;
                        break;
                    }
                }

                segmentsEarlyClose = new List<MarketHoursSegment>(marketHoursSegments.Take(index));
                if (newSegment != null)
                {
                    segmentsEarlyClose.Add(newSegment);
                }
            }

            // It could be the case we have a late open after an early close (the market resumes after the early close), in that case, we should take
            // the segments before the early close and the segments after the late open and append them. Therefore, if that's not the case, that is,
            // if there was an early close but there is not a late open or it's before the early close, we need to update the variable marketHours with
            // the value of newMarketHours, so that it contains the segments before the early close
            if (segmentsEarlyClose != null && (!hasLateOpen || earlyCloseTime > lateOpenTime))
            {
                marketHoursSegments = segmentsEarlyClose;
            }

            // If the lateOpenTime is within a segment, change the start time with it
            // and add it before the segments after the lateOpenTime
            // Otherwise, just take the segments after the lateOpenTime
            List<MarketHoursSegment> segmentsLateOpen = null;
            if (hasLateOpen)
            {
                var index = marketHoursSegments.Count;
                segmentsLateOpen = new List<MarketHoursSegment>();
                for (var i = 0; i < marketHoursSegments.Count; i++)
                {
                    var segment = marketHoursSegments[i];
                    if (segment.Start <= lateOpenTime && lateOpenTime < segment.End)
                    {
                        segmentsLateOpen.Add(new(segment.State, lateOpenTime, segment.End));
                        index = i + 1;
                        break;
                    }
                    else if (lateOpenTime < segment.Start)
                    {
                        index = i;
                        break;
                    }
                }

                segmentsLateOpen.AddRange(marketHoursSegments.TakeLast(marketHoursSegments.Count - index));
                marketHoursSegments = segmentsLateOpen;
            }

            // Since it could be the case we have a late open after an early close (the market resumes after the early close), we need to take
            // the segments before the early close and the segments after the late open and append them to obtain the expected market hours
            if (segmentsEarlyClose != null && hasLateOpen && earlyCloseTime <= lateOpenTime)
            {
                segmentsEarlyClose.AddRange(segmentsLateOpen);
                marketHoursSegments = segmentsEarlyClose;
            }

            return marketHoursSegments;
        }

        /// <summary>
        /// Gets the start of the first regular market segment of the session, or of its first segment if it has no regular market hours
        /// </summary>
        private static TimeSpan? GetFirstSegmentStart(IReadOnlyList<MarketHoursSegment> session)
        {
            for (var i = 0; i < session.Count; i++)
            {
                if (session[i].State == MarketHoursState.Market)
                {
                    return session[i].Start;
                }
            }
            return session.Count == 0 ? null : session[0].Start;
        }

        /// <summary>
        /// Gets the end of the last regular market segment of the session, or of its last segment if it has no regular market hours
        /// </summary>
        private static TimeSpan? GetLastSegmentEnd(IReadOnlyList<MarketHoursSegment> session)
        {
            for (var i = session.Count - 1; i >= 0; i--)
            {
                if (session[i].State == MarketHoursState.Market)
                {
                    return session[i].End;
                }
            }
            return session.Count == 0 ? null : session[session.Count - 1].End;
        }

        /// <summary>
        /// Gets the previous trading day
        /// </summary>
        /// <param name="localDate">The date to start searching at in this exchange's time zone</param>
        /// <returns>The previous trading day</returns>
        public DateTime GetPreviousTradingDay(DateTime localDate)
        {
            localDate = localDate.AddDays(-1);
            while (!IsDateOpen(localDate))
            {
                localDate = localDate.AddDays(-1);
            }

            return localDate;
        }

        /// <summary>
        /// Gets the next trading day
        /// </summary>
        /// <param name="date">The date to start searching at</param>
        /// <returns>The next trading day</returns>
        public DateTime GetNextTradingDay(DateTime date)
        {
            date = date.AddDays(1);
            while (!IsDateOpen(date))
            {
                date = date.AddDays(1);
            }

            return date;
        }

        /// <summary>
        /// Sets the exchange hours to be the same as the given exchange hours without changing the reference
        /// </summary>
        /// <param name="other">The hours to set</param>
        internal void Update(SecurityExchangeHours other)
        {
            if (other == null)
            {
                return;
            }

            _cachedMarketHours = null;
            _holidays = other._holidays;
            _bankHolidays = other._bankHolidays;
            _earlyCloses = other._earlyCloses;
            _lateOpens = other._lateOpens;
            _schedules = other._schedules;
            _dateSessions = other._dateSessions;
            _irregularDates = other._irregularDates;
            _daysBefore = other._daysBefore;
            _daysAfter = other._daysAfter;
            _openHoursByDay = other._openHoursByDay;
            TimeZone = other.TimeZone;
            RegularMarketDuration = other.RegularMarketDuration;
            IsMarketAlwaysOpen = other.IsMarketAlwaysOpen;
        }

        private class CachedLocalMarketHours
        {
            public LocalMarketHours LocalMarketHours { get; }
            public DateTime Date { get; }
            public CachedLocalMarketHours(LocalMarketHours localMarketHours, DateTime date)
            {
                LocalMarketHours = localMarketHours;
                Date = date.Date;
            }
        }
    }
}
