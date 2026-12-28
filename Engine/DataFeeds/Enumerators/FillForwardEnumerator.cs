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
 *
*/

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using NodaTime;
using QuantConnect.Data;
using QuantConnect.Data.Consolidators;
using QuantConnect.Data.Market;
using QuantConnect.Logging;
using QuantConnect.Securities;
using QuantConnect.Util;

namespace QuantConnect.Lean.Engine.DataFeeds.Enumerators
{
    /// <summary>
    /// The FillForwardEnumerator wraps an existing base data enumerator and inserts extra 'base data' instances
    /// on a specified fill forward resolution
    /// </summary>
    public class FillForwardEnumerator : IEnumerator<BaseData>
    {
        private DateTime? _delistedTime;
        private BaseData _previous;
        private bool _ended;
        private bool _isFillingForward;
        private bool _initialized;

        /// <summary>
        /// Whether to use strict daily end times
        /// </summary>
        protected bool UseStrictEndTime { get; }

        private readonly TimeSpan _dataResolution;
        private readonly DateTimeZone _dataTimeZone;
        private readonly bool _isExtendedMarketHours;
        private readonly DateTime _subscriptionStartTime;
        private readonly DateTime _subscriptionEndTime;
        private readonly CalendarInfo _subscriptionEndDataCalendar;
        private readonly IEnumerator<BaseData> _enumerator;
        private readonly IReadOnlyRef<TimeSpan> _fillForwardResolution;
        private readonly bool _strictEndTimeIntraDayFillForward;

        /// <summary>
        /// The exchange used to determine when to insert fill forward data
        /// </summary>
        protected SecurityExchange Exchange { get; init; }

        /// <summary>
        /// A reference to the last point emitted for the subscription.
        /// This is used to feed the last point of a previous enumerator in cases like concatenated enumerators.
        /// For instance, if this enumerator is concatenated to a warm up one, we can use this to feed
        /// the last point of the warm up enumerator to this one, so that it can use it to fill forward if
        /// the first actual point of this enumerator is ahead of the subscription start time or the first market open after it.
        /// </summary>
        private LastPointTracker _lastPointTracker;

        /// <summary>
        /// Initializes a new instance of the <see cref="FillForwardEnumerator"/> class that accepts
        /// a reference to the fill forward resolution, useful if the fill forward resolution is dynamic
        /// and changing as the enumeration progresses
        /// </summary>
        /// <param name="enumerator">The source enumerator to be filled forward</param>
        /// <param name="exchange">The exchange used to determine when to insert fill forward data</param>
        /// <param name="fillForwardResolution">The resolution we'd like to receive data on</param>
        /// <param name="isExtendedMarketHours">True to use the exchange's extended market hours, false to use the regular market hours</param>
        /// <param name="subscriptionStartTime">The start time of the subscription</param>
        /// <param name="subscriptionEndTime">The end time of the subscription, once passing this date the enumerator will stop</param>
        /// <param name="dataResolution">The source enumerator's data resolution</param>
        /// <param name="dataTimeZone">The time zone of the underlying source data. This is used for rounding calculations and
        /// is NOT the time zone on the BaseData instances (unless of course data time zone equals the exchange time zone)</param>
        /// <param name="dailyStrictEndTimeEnabled">True if daily strict end times are enabled</param>
        /// <param name="dataType">The configuration data type this enumerator is for</param>
        /// <param name="lastPointTracker">A reference to the last point emitted before this enumerator is first enumerated</param>
        public FillForwardEnumerator(IEnumerator<BaseData> enumerator,
            SecurityExchange exchange,
            IReadOnlyRef<TimeSpan> fillForwardResolution,
            bool isExtendedMarketHours,
            DateTime subscriptionStartTime,
            DateTime subscriptionEndTime,
            TimeSpan dataResolution,
            DateTimeZone dataTimeZone,
            bool dailyStrictEndTimeEnabled,
            Type dataType = null,
            LastPointTracker lastPointTracker = null
            )
        {
            _subscriptionStartTime = subscriptionStartTime;
            _subscriptionEndTime = subscriptionEndTime;
            Exchange = exchange;
            _enumerator = enumerator;
            _dataResolution = dataResolution;
            _dataTimeZone = dataTimeZone;
            _fillForwardResolution = fillForwardResolution;
            _isExtendedMarketHours = isExtendedMarketHours;
            _lastPointTracker = lastPointTracker;
            UseStrictEndTime = dailyStrictEndTimeEnabled;
            // OI data is fill-forwarded to the market close time when strict end times is enabled.
            // Open interest data can arrive at any time and this would allow synchronizing it with trades and quotes when daily
            // strict end times is enabled
            _strictEndTimeIntraDayFillForward = dailyStrictEndTimeEnabled && dataType != null && dataType == typeof(OpenInterest);

            // '_dataResolution' and '_subscriptionEndTime' are readonly they won't change, so let's calculate this once here since it's expensive.
            // if UseStrictEndTime and also _strictEndTimeIntraDayFillForward, this is a subscription with data that is not adjusted
            // for the strict end time (like open interest) but requires fill forward to synchronize with other data.
            // Use the non strict end time calendar for the last day of data so that all data for that date is emitted.
            if (UseStrictEndTime && !_strictEndTimeIntraDayFillForward)
            {
                var lastDayCalendar = GetDailyCalendar(_subscriptionEndTime);
                while (lastDayCalendar.End > _subscriptionEndTime)
                {
                    lastDayCalendar = GetDailyCalendar(lastDayCalendar.Start.AddDays(-1));
                }
                _subscriptionEndDataCalendar = lastDayCalendar;
            }
            else
            {
                _subscriptionEndDataCalendar = new (RoundDown(_subscriptionEndTime, _dataResolution), _dataResolution);
            }
        }

        /// <summary>
        /// Gets the element in the collection at the current position of the enumerator.
        /// </summary>
        /// <returns>
        /// The element in the collection at the current position of the enumerator.
        /// </returns>
        public BaseData Current
        {
            get;
            private set;
        }

        /// <summary>
        /// Gets the current element in the collection.
        /// </summary>
        /// <returns>
        /// The current element in the collection.
        /// </returns>
        /// <filterpriority>2</filterpriority>
        object IEnumerator.Current => Current;

        private void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            if (_lastPointTracker?.LastDataPoint != null)
            {
                // adjust the previous data point to the subscription start time to
                // avoid emitting fill forward data before that
                _previous = _lastPointTracker.LastDataPoint.Clone();
                _previous.Time = _subscriptionStartTime - _dataResolution;
            }

            _initialized = true;
        }

        /// <summary>
        /// Advances the enumerator to the next element of the collection.
        /// </summary>
        /// <returns>
        /// true if the enumerator was successfully advanced to the next element; false if the enumerator has passed the end of the collection.
        /// </returns>
        /// <exception cref="T:System.InvalidOperationException">The collection was modified after the enumerator was created. </exception><filterpriority>2</filterpriority>
        public bool MoveNext()
        {
            Initialize();

            if (_delistedTime.HasValue)
            {
                // don't fill forward data after the delisted date
                if (_previous == null || _previous.EndTime >= _delistedTime.Value)
                {
                    return false;
                }
            }

            if (Current != null && Current.DataType != MarketDataType.Auxiliary)
            {
                // only set the _previous if the last item we emitted was NOT auxiliary data,
                // since _previous is used for fill forward behavior
                _previous = Current;
            }

            BaseData fillForward;

            if (!_isFillingForward)
            {
                // if we're filling forward we don't need to move next since we haven't emitted _enumerator.Current yet
                if (!_enumerator.MoveNext())
                {
                    _ended = true;
                    if (_delistedTime.HasValue)
                    {
                        // don't fill forward delisted data
                        return false;
                    }

                    // check to see if we ran out of data before the end of the subscription
                    if (_previous == null || _previous.EndTime >= _subscriptionEndTime)
                    {
                        // we passed the end of subscription, we're finished
                        return false;
                    }

                    // we can fill forward the rest of this subscription if required
                    var endOfSubscription = (Current ?? _previous).Clone(true);
                    endOfSubscription.Time = _subscriptionEndDataCalendar.Start;
                    endOfSubscription.EndTime = endOfSubscription.Time + _subscriptionEndDataCalendar.Period;
                    if (RequiresFillForwardData(_fillForwardResolution.Value, _previous, endOfSubscription, out fillForward))
                    {
                        // don't mark as filling forward so we come back into this block, subscription is done
                        //_isFillingForward = true;
                        Current = fillForward;
                        return true;
                    }

                    // don't emit the last bar if the market isn't considered open!
                    if (!Exchange.IsOpenDuringBar(endOfSubscription.Time, endOfSubscription.EndTime, _isExtendedMarketHours))
                    {
                        return false;
                    }

                    if (Current != null && Current.EndTime == endOfSubscription.EndTime
                        // TODO this changes stats, why would the FF enumerator emit a data point beyond the end time it was requested
                        //|| endOfSubscription.EndTime > _subscriptionEndTime
                        )
                    {
                        return false;
                    }
                    Current = endOfSubscription;
                    return true;
                }
            }
            // If we are filling forward and the underlying is null, let's MoveNext() as long as it didn't end.
            // This only applies for live trading, so that the LiveFillForwardEnumerator does not stall whenever
            // we generate a fill-forward bar. The underlying enumerator is advanced so that we don't get stuck
            // in a cycle of generating infinite fill-forward bars.
            else if (_enumerator.Current == null && !_ended)
            {
                _ended = _enumerator.MoveNext();
            }

            var underlyingCurrent = _enumerator.Current;
            if (underlyingCurrent != null && underlyingCurrent.DataType == MarketDataType.Auxiliary)
            {
                var delisting = underlyingCurrent as Delisting;
                if (delisting?.Type == DelistingType.Delisted)
                {
                    _delistedTime = delisting.EndTime;
                }
            }

            if (_previous == null)
            {
                // first data point we dutifully emit without modification
                Current = underlyingCurrent;
                return true;
            }

            if (RequiresFillForwardData(_fillForwardResolution.Value, _previous, underlyingCurrent, out fillForward))
            {
                if (_previous.EndTime >= _subscriptionEndTime)
                {
                    // we passed the end of subscription, we're finished
                    return false;
                }
                // we require fill forward data because the _enumerator.Current is too far in future
                _isFillingForward = true;
                Current = fillForward;
                return true;
            }

            _isFillingForward = false;
            Current = underlyingCurrent;
            return true;
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        /// <filterpriority>2</filterpriority>
        public void Dispose()
        {
            _enumerator.Dispose();
        }

        /// <summary>
        /// Sets the enumerator to its initial position, which is before the first element in the collection.
        /// </summary>
        /// <exception cref="T:System.InvalidOperationException">The collection was modified after the enumerator was created. </exception><filterpriority>2</filterpriority>
        public void Reset()
        {
            _enumerator.Reset();
        }

        /// <summary>
        /// Determines whether or not fill forward is required, and if true, will produce the new fill forward data
        /// </summary>
        /// <param name="fillForwardResolution"></param>
        /// <param name="previous">The last piece of data emitted by this enumerator</param>
        /// <param name="next">The next piece of data on the source enumerator</param>
        /// <param name="fillForward">When this function returns true, this will have a non-null value, null when the function returns false</param>
        /// <returns>True when a new fill forward piece of data was produced and should be emitted by this enumerator</returns>
        protected virtual bool RequiresFillForwardData(TimeSpan fillForwardResolution, BaseData previous, BaseData next, out BaseData fillForward)
        {
            // in live trading next can be null, in which case we create a potential FF bar and the live FF enumerator will decide what to do
            var nextCalculatedEndTimeUtc = DateTime.MaxValue;
            if (next != null)
            {
                // convert times to UTC for accurate comparisons and differences across DST changes
                var previousTimeUtc = previous.Time.ConvertToUtc(Exchange.TimeZone);
                var nextTimeUtc = next.Time.ConvertToUtc(Exchange.TimeZone);
                var nextEndTimeUtc = next.EndTime.ConvertToUtc(Exchange.TimeZone);

                if (nextEndTimeUtc < previousTimeUtc)
                {
                    if (_lastPointTracker == null || next.EndTime > _subscriptionStartTime)
                    {
                        // in some cases we might emit auxiliary data even before our actual start time, which can happen in some cases during warmup
                        // where previous was initialized through the last point tracker, this point will be filtered out
                        // but in any other case though let's log it, shouldn't happen
                        Log.Error("FillForwardEnumerator received data out of order. Symbol: " + previous.Symbol.ID);
                    }
                    fillForward = null;
                    return false;
                }

                // check to see if the gap between previous and next warrants fill forward behavior
                if (!ShouldFillForward(previousTimeUtc, nextTimeUtc, fillForwardResolution))
                {
                    fillForward = null;
                    return false;
                }

                // Double check!
                // This might be the last FF bar before the next data point, and it might not need to be
                // emitted because it will overlap with the next point.
                // If the previous point was fill forwarded, its time might have been rounded down,
                // we need to compare apples to apples.
                // (e.g. daily bars with times != midnight and without strict end times)
                var nextPeriod = nextEndTimeUtc - nextTimeUtc;
                if (previous.IsFillForward && (!UseStrictEndTime || nextPeriod <= Time.OneHour))
                {
                    var roundedNextTimeUtc = RoundDown(next.Time, nextPeriod).ConvertToUtc(Exchange.TimeZone);
                    if (!ShouldFillForward(previousTimeUtc, roundedNextTimeUtc, fillForwardResolution))
                    {
                        fillForward = null;
                        return false;
                    }
                }

                var period = _dataResolution;
                if (UseStrictEndTime)
                {
                    // the period is not the data resolution (1 day) and can actually change dynamically, for example early close/late open
                    period = next.EndTime - next.Time;
                }
                else if (next.Time == next.EndTime)
                {
                    // we merge corporate event data points (mapping, delisting, splits, dividend) which do not have
                    // a period or resolution
                    period = TimeSpan.Zero;
                }
                nextCalculatedEndTimeUtc = AddPeriod(nextTimeUtc, period);
            }

            // every bar emitted MUST be of the data resolution.

            // compute end times of the four potential fill forward scenarios
            // 1. the next fill forward bar. 09:00-10:00 followed by 10:00-11:00 where 01:00 is the fill forward resolution
            // 2. the next data resolution bar, same as above but with the data resolution instead
            // 3. the next fill forward bar following the next market open, 15:00-16:00 followed by 09:00-10:00 the following open market day
            // 4. the next data resolution bar following the next market open, same as above but with the data resolution instead

            // the precedence for validation is based on the order of the end times, obviously if a potential match
            // is before a later match, the earliest match should win.

            foreach (var item in GetSortedReferenceDateIntervals(previous, fillForwardResolution, _dataResolution))
            {
                // issue GH 4925 , more description https://github.com/QuantConnect/Lean/pull/4941
                // To build Time/EndTime we always use '+'/'-' dataResolution
                // DataTime TZ = UTC -5; Exchange TZ = America/New York (-5/-4)
                // Standard TimeZone    00:00:00 + 1 day = 1.00:00:00
                // Daylight Time        01:00:00 + 1 day = 1.01:00:00

                // daylight saving time starts/ends at 2 a.m. on Sunday
                // Having this information we find that the specific bar of Sunday
                // Starts in one TZ (Standard TZ), but finishes in another (Daylight TZ) (consider winter => summer)
                // During simple arithmetic operations like +/- we shift the time, but not the time zone
                // which is sensitive for specific dates (daylight movement) if we are  in Exchange TimeZone, for example
                // We have 00:00:00 + 1 day = 1.00:00:00, so both are in Standard TZ, but we expect endTime in Daylight, i.e. 1.01:00:00

                // further down double Convert (Exchange TZ => data TZ => Exchange TZ)
                // allows us to calculate Time using its own TZ (aka reapply)
                // and not rely on TZ of bar start/end time
                // i.e. 00:00:00 + 1 day = 1.01:00:00, both start and end are in their own TZ
                // it's interesting that NodaTime  considers next
                // if time is greater than or equal to 01:00 AM it's considered as "moved" (Standard, not Daylight)
                // when time is less than 01:00 AM it's considered as previous TZ (Standard, not Daylight)
                // it's easy to fix this behavior by subtracting 1 tick  before first convert, and then return it back.
                // so we work with 0:59:59.. AM instead.
                // but now follow native behavior

                // all above means, that all Time values, calculated using simple +/- operations
                // stick to original Time Zone, swallowing their own TZ and movement i.e.
                // EndTime = Time + resolution, both Time and EndTime in the TZ of Time (Standard/Daylight)
                // Time = EndTime - resolution, both Time and EndTime in the TZ of EndTime (Standard/Daylight)

                // next.EndTime sticks to Time TZ,
                // potentialBarEndTime should be calculated in the same way as bar.EndTime, i.e. Time + resolution
                // round down doesn't make sense for daily data using strict times
                var startTime = (UseStrictEndTime && item.Period > Time.OneHour) ? item.Start : RoundDown(item.Start, item.Period);
                var potentialBarEndTime = AddPeriod(startTime.ConvertToUtc(Exchange.TimeZone), item.Period);

                // to avoid duality it's necessary to compare potentialBarEndTime with
                // next.EndTime calculated as Time + resolution,
                // and both should be based on the same TZ (for example UTC)
                if (potentialBarEndTime < nextCalculatedEndTimeUtc
                    // let's fill forward based on previous (which isn't auxiliary) if next is auxiliary and they share the end time
                    // we do allow emitting both an auxiliary data point and Filled Forward data for the same end time
                    || next != null && next.DataType == MarketDataType.Auxiliary && potentialBarEndTime == nextCalculatedEndTimeUtc)
                {
                    // to check open hours we need to convert potential
                    // bar EndTime into exchange time zone
                    var potentialBarEndTimeInExchangeTZ =
                        potentialBarEndTime.ConvertFromUtc(Exchange.TimeZone);
                    var nextFillForwardBarStartTime = potentialBarEndTimeInExchangeTZ - item.Period;

                    if (Exchange.IsOpenDuringBar(nextFillForwardBarStartTime, potentialBarEndTimeInExchangeTZ, _isExtendedMarketHours))
                    {
                        fillForward = previous.Clone(true);

                        // bars are ALWAYS of the data resolution
                        var expectedPeriod = _dataResolution;
                        if (UseStrictEndTime)
                        {
                            // TODO: what about extended market hours
                            // NOTE: Not using Exchange.Hours.RegularMarketDuration so we can handle things like early closes.

                            // The earliest start time would be endTime - regularMarketDuration,
                            // we use that as the potential time to get the exchange hours.
                            // We don't use directly nextFillForwardBarStartTime because there might be cases where there are
                            // adjacent extended and regular market hours segments that might cause the calendar start to be
                            // in the previous date, and if it's an extended hours-only date like a Sunday for futures,
                            // the market duration would be zero.
                            var marketHoursDateTime = potentialBarEndTimeInExchangeTZ - Exchange.Hours.RegularMarketDuration;
                            // That potential start is even before the calendar start, so we use the calendar start
                            if (marketHoursDateTime < item.Start)
                            {
                                marketHoursDateTime = item.Start;
                            }
                            var marketHours = Exchange.Hours.GetMarketHours(marketHoursDateTime);
                            expectedPeriod = marketHours.MarketDuration;
                        }
                        fillForward.Time = AddPeriod(potentialBarEndTime, -expectedPeriod).ConvertFromUtc(Exchange.TimeZone);
                        fillForward.EndTime = potentialBarEndTimeInExchangeTZ;
                        return true;
                    }
                }
                else
                {
                    break;
                }
            }

            // the next is before the next fill forward time, so do nothing
            fillForward = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool ShouldFillForward(DateTime previousTimeUtc, DateTime nextTimeUtc, TimeSpan fillForwardResolution)
        {
            var nextPreviousTimeUtcDelta = nextTimeUtc - previousTimeUtc;
            return nextPreviousTimeUtcDelta > fillForwardResolution ||
                nextPreviousTimeUtcDelta > _dataResolution ||
                // even if there is no gap between the two data points, we still fill forward to ensure a FF bar is emitted at strict end time
                _strictEndTimeIntraDayFillForward;
        }

        private IEnumerable<CalendarInfo> GetSortedReferenceDateIntervals(BaseData previous, TimeSpan fillForwardResolution, TimeSpan dataResolution)
        {
            if (fillForwardResolution < dataResolution)
            {
                return GetReferenceDateIntervals(previous.EndTime, fillForwardResolution, dataResolution);
            }

            if (fillForwardResolution > dataResolution)
            {
                return GetReferenceDateIntervals(previous.EndTime, dataResolution, fillForwardResolution);
            }

            return GetReferenceDateIntervals(previous.EndTime, fillForwardResolution);
        }

        /// <summary>
        /// Get potential next fill forward bars.
        /// </summary>
        /// <remarks>Special case where fill forward resolution and data resolution are equal</remarks>
        private IEnumerable<CalendarInfo> GetReferenceDateIntervals(DateTime previousEndTime, TimeSpan resolution)
        {
            // say daily bar goes from 9:30 to 16:00, if resolution is 1 day, IsOpenDuringBar can return true but it's not what we want
            if (!UseStrictEndTime && Exchange.IsOpenDuringBar(previousEndTime, previousEndTime + resolution, _isExtendedMarketHours))
            {
                // if next in market use it
                yield return new (previousEndTime, resolution);
            }

            if (UseStrictEndTime)
            {
                // If we're using strict end times for open interest data, for instance, the actual data comes at any time
                // but we want to emit a ff point at market close. If extended market hours are enabled, and previousEndTime
                // is Thursday after last segment open time, the daily calendar will be for Monday, because a next market open
                // won't be found for Friday. So we use the Date of the previousEndTime to get calendar starting that day (Thursday)
                // and ending the next one (Friday).
                if (_strictEndTimeIntraDayFillForward)
                {
                    var firstMarketOpen = Exchange.Hours.GetNextMarketOpen(previousEndTime.Date, _isExtendedMarketHours);
                    var firstCalendar = LeanData.GetDailyCalendar(firstMarketOpen, Exchange.Hours, false);

                    if (firstCalendar.End > previousEndTime)
                    {
                        yield return firstCalendar;
                    }
                }

                // now we can try the bar after next market open
                var marketOpen = Exchange.Hours.GetNextMarketOpen(previousEndTime, false);
                yield return GetDailyCalendar(marketOpen);
            }
            else
            {
                // now we can try the bar after next market open
                var marketOpen = Exchange.Hours.GetNextMarketOpen(previousEndTime, _isExtendedMarketHours);
                yield return new(marketOpen, resolution);
            }
        }

        /// <summary>
        /// Get potential next fill forward bars.
        /// </summary>
        private IEnumerable<CalendarInfo> GetReferenceDateIntervals(DateTime previousEndTime, TimeSpan smallerResolution, TimeSpan largerResolution)
        {
            List<CalendarInfo> result = null;
            if (Exchange.IsOpenDuringBar(previousEndTime, previousEndTime + smallerResolution, _isExtendedMarketHours))
            {
                if (UseStrictEndTime)
                {
                    // case A
                    result = new()
                    {
                        new(previousEndTime, smallerResolution)
                    };
                }
                else
                {
                    // at the end of this method we perform an OrderBy which does not apply for this case because the consumer of this method
                    // will perform a round down that will end up using an unexpected FF bar. This behavior is covered by tests
                    yield return new (previousEndTime, smallerResolution);
                }
            }
            result ??= new List<CalendarInfo>(4);

            // we need to round down because previous end time could be of the smaller resolution, in data TZ!
            if (UseStrictEndTime)
            {
                // case B: say smaller resolution (FF res) is 1 hour, larger resolution (daily data resolution) is 1 day
                // For example for SPX we need to emit the daily FF bar from 8:30->15:15, even before the 'A' case above which would be 15->16 bar
                var dailyCalendar = GetDailyCalendar(previousEndTime);
                if (previousEndTime < (dailyCalendar.Start + dailyCalendar.Period))
                {
                    result.Add(new(dailyCalendar.Start, dailyCalendar.Period));
                }
            }
            else
            {
                var start = RoundDown(previousEndTime, largerResolution);
                if (Exchange.IsOpenDuringBar(start, start + largerResolution, _isExtendedMarketHours))
                {
                    result.Add(new(start, largerResolution));
                }
            }

            // this is typically daily data being filled forward on a higher resolution
            // since the previous bar was not in market hours then we can just fast forward
            // to the next market open
            var marketOpen = Exchange.Hours.GetNextMarketOpen(previousEndTime, _isExtendedMarketHours);
            result.Add(new (marketOpen, smallerResolution));
            if (UseStrictEndTime)
            {
                result.Add(GetDailyCalendar(Exchange.Hours.GetNextMarketOpen(previousEndTime, false)));
            }

            // we need to order them because they might not be in an incremental order and consumer expects them to be
            foreach (var referenceDateInterval in result.OrderBy(interval => interval.Start + interval.Period))
            {
                yield return referenceDateInterval;
            }
        }

        /// <summary>
        /// We need to round down in data timezone.
        /// For example GH issue 4392: Forex daily data, exchange tz time is 8PM, but time in data tz is 12AM
        /// so rounding down on exchange tz will crop it, while rounding on data tz will return the same data point time.
        /// Why are we even doing this? being able to determine the next valid data point for a resolution from a data point that might be in another resolution
        /// </summary>
        private DateTime RoundDown(DateTime value, TimeSpan interval)
        {
            return value.RoundDownInTimeZone(interval, Exchange.TimeZone, _dataTimeZone);
        }

        /// <summary>
        /// Adds a period, which can be negative, to a UTC time.
        /// Days are added in the data time zone, where <see cref="RoundDown"/> rounds, because they last 23 or 25 hours when the clocks change.
        /// GH issue 10432: 24 hours after the start of a 25 hour day is 11PM of the same day, which rounded down to its start again, forever.
        /// </summary>
        private DateTime AddPeriod(DateTime utcTime, TimeSpan period)
        {
            if (period.Duration() <= Time.OneHour)
            {
                // elapsed time, a local time would be ambiguous in the hour that repeats
                return utcTime + period;
            }
            return (utcTime.ConvertFromUtc(_dataTimeZone) + period).ConvertToUtc(_dataTimeZone);
        }

        private CalendarInfo GetDailyCalendar(DateTime localReferenceTime)
        {
            // daily data does not have extended market hours, even if requested
            // and its times are always market hours if using strict end times see 'SetStrictEndTimes'
            return LeanData.GetDailyCalendar(localReferenceTime, Exchange.Hours, extendedMarketHours: false);
        }
    }
}
