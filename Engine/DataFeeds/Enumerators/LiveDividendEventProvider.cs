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
using System.Linq;
using QuantConnect.Data;
using QuantConnect.Logging;
using QuantConnect.Data.Market;
using System.Collections.Generic;

namespace QuantConnect.Lean.Engine.DataFeeds.Enumerators
{
    /// <summary>
    /// Event provider who will emit <see cref="SymbolChangedEvent"/> events
    /// </summary>
    /// <remarks>Only special behavior is that it will refresh factor file on each new tradable date event</remarks>
    public class LiveDividendEventProvider : DividendEventProvider
    {
        // the reported late rows reach the factor file one or two trading days after their date
        private static readonly TimeSpan LateDividendRowMaxAge = TimeSpan.FromDays(7);
        // shorter than the monthly dividends that repeat the same distribution
        private static readonly TimeSpan RepeatedDividendWindow = TimeSpan.FromDays(14);

        private bool _initialRowsHandled;
        private readonly HashSet<DateTime> _handledDividendRowDates = new();
        private readonly SortedSet<DateTime> _pendingLateRowDates = new();
        private readonly List<(DateTime RowDate, decimal Distribution, bool Late)> _emittedDividends = new();

        /// <summary>
        /// Check for dividends and returns them
        /// </summary>
        /// <param name="eventArgs">The new tradable day event arguments</param>
        /// <returns>New Dividend event if any</returns>
        public override IEnumerable<BaseData> GetEvents(NewTradableDateEventArgs eventArgs)
        {
            var currentInstance = FactorFile;
            // refresh factor file instance
            InitializeFactorFile();
            var newInstance = FactorFile;

            if (currentInstance?.Count() != newInstance?.Count())
            {
                // All future and option contracts sharing the same canonical symbol, share the same configuration too. Thus, in
                // order to reduce logs, we log the configuration using the canonical symbol. See the optional parameter
                // "overrideMessageFloodProtection" in Log.Trace() method for more information
                var symbol = Config.Symbol.HasCanonical() ? Config.Symbol.Canonical.Value : Config.Symbol.Value;
                Log.Trace($"LiveDividendEventProvider({Config.ToString(symbol)}): new tradable date {eventArgs.Date:yyyyMMdd}. " +
                    $"New FactorFile: {!ReferenceEquals(currentInstance, newInstance)}. " +
                    $"FactorFile.Count Old: {currentInstance?.Count()} New: {newInstance?.Count()}");
            }

            return base.GetEvents(eventArgs);
        }

        /// <summary>
        /// Determines whether the dividend of the factor file row of the given tradable date is a new one, it isn't
        /// when a revision moved there the row of a dividend that was emitted late
        /// </summary>
        /// <param name="tradableDate">The new tradable date, the date of the factor file row</param>
        /// <param name="referencePrice">The reference price of the dividend</param>
        /// <param name="priceFactorRatio">The price factor ratio of the dividend</param>
        /// <returns>True if the dividend is emitted on the next tradable date</returns>
        protected override bool IsNewDividend(DateTime tradableDate, decimal referencePrice, decimal priceFactorRatio)
        {
            _handledDividendRowDates.Add(tradableDate);
            var distribution = Dividend.ComputeDistribution(referencePrice, priceFactorRatio, 2);
            // a revision that moves a late dividend's row forward removes it from its date, unlike another dividend
            if (_emittedDividends.Any(dividend => dividend.Late && dividend.Distribution == distribution
                && dividend.RowDate < tradableDate && tradableDate - dividend.RowDate <= RepeatedDividendWindow
                && !_pendingLateRowDates.Contains(dividend.RowDate) && !HasDividend(dividend.RowDate, distribution)))
            {
                return false;
            }
            _emittedDividends.Add((tradableDate, distribution, false));
            return true;
        }

        /// <summary>
        /// Gets the date, before the given tradable date, of a factor file row whose dividend reached the refreshed
        /// factor file after its date was checked, so it's emitted late rather than never
        /// </summary>
        /// <param name="tradableDate">The new tradable date</param>
        /// <param name="dividendEmitted">True if a dividend was already emitted on the given tradable date, the late
        /// dividend then waits for the next one</param>
        /// <returns>The date of the factor file row of the dividend to emit late, null if none</returns>
        protected override DateTime? GetLateDividendRowDate(DateTime tradableDate, bool dividendEmitted)
        {
            if (!_initialRowsHandled)
            {
                // rows already in the factor file on the first tradable date aren't caught up, they could have been
                // emitted before a restart
                _handledDividendRowDates.UnionWith(FactorFile.SortedFactorFileData.Keys.Where(date => date < tradableDate));
                _initialRowsHandled = true;
            }

            var earliestRowDate = tradableDate - LateDividendRowMaxAge;
            foreach (var rowDate in FactorFile.SortedFactorFileData.Keys.Where(date => date >= earliestRowDate
                && date < tradableDate && !_handledDividendRowDates.Contains(date)).ToList())
            {
                // without a reference price the dividend can't be emitted, so it's skipped as it was before
                if (!FactorFile.HasDividendEventOnNextTradingDay(rowDate, out var priceFactorRatio, out var referencePrice)
                    || referencePrice == 0)
                {
                    continue;
                }

                _handledDividendRowDates.Add(rowDate);
                var distribution = Dividend.ComputeDistribution(referencePrice, priceFactorRatio, 2);
                // a revision that moves or repeats a dividend already emitted isn't a new dividend
                if (!_emittedDividends.Any(dividend => dividend.Distribution == distribution
                    && (dividend.RowDate - rowDate).Duration() <= RepeatedDividendWindow))
                {
                    // the row waits until no other dividend is emitted on the tradable date, however old it is by then
                    _emittedDividends.Add((rowDate, distribution, true));
                    _pendingLateRowDates.Add(rowDate);
                }
            }

            while (!dividendEmitted && _pendingLateRowDates.Count > 0)
            {
                var rowDate = _pendingLateRowDates.Min;
                _pendingLateRowDates.Remove(rowDate);
                var emittedDividend = _emittedDividends.Single(dividend => dividend.Late && dividend.RowDate == rowDate);
                // a revision may have removed the row while it waited
                if (HasDividend(rowDate, emittedDividend.Distribution))
                {
                    return rowDate;
                }
                _emittedDividends.Remove(emittedDividend);
            }
            return null;
        }

        private bool HasDividend(DateTime rowDate, decimal distribution)
        {
            return FactorFile.HasDividendEventOnNextTradingDay(rowDate, out var priceFactorRatio, out var referencePrice)
                && referencePrice != 0 && Dividend.ComputeDistribution(referencePrice, priceFactorRatio, 2) == distribution;
        }
    }
}
