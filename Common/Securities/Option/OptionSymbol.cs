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
using System.Runtime.CompilerServices;
using QuantConnect.Securities.Future;
using QuantConnect.Securities.IndexOption;

namespace QuantConnect.Securities.Option
{
    /// <summary>
    /// Static class contains common utility methods specific to symbols representing the option contracts
    /// </summary>
    public static class OptionSymbol
    {
        private static readonly Dictionary<string, byte> _optionExpirationErrorLog = new();
        private static readonly TimeSpan _pmSettledIndexOptionsEasternExpiryTime = TimeSpan.FromHours(16);

        /// <summary>
        /// Returns true if the option is a standard contract that expires 3rd Friday of the month
        /// </summary>
        /// <param name="symbol">Option symbol</param>
        /// <returns></returns>
        public static bool IsStandardContract(Symbol symbol)
        {
            return IsStandard(symbol);
        }

        /// <summary>
        /// Returns true if the option is a standard contract that expires 3rd Friday of the month
        /// </summary>
        /// <param name="symbol">Option symbol</param>
        /// <returns></returns>
        public static bool IsStandard(Symbol symbol)
        {
            var date = symbol.ID.Date;

            // first we find out the day of week of the first day in the month
            var firstDayOfMonth = new DateTime(date.Year, date.Month, 1).DayOfWeek;

            // find out the day of first Friday in this month
            var firstFriday = firstDayOfMonth == DayOfWeek.Saturday ? 7 : 6 - (int)firstDayOfMonth;

            // check if the expiration date is within the week containing 3rd Friday
            // we exclude monday, wednesday, and friday weeklies
            return firstFriday + 7 + 5 /*sat -> wed */ < date.Day && date.Day < firstFriday + 2 * 7 + 2 /* sat, sun*/;
        }

        /// <summary>
        /// Returns true if the option is a weekly contract that expires on Friday , except 3rd Friday of the month
        /// </summary>
        /// <param name="symbol">Option symbol</param>
        /// <returns></returns>
        public static bool IsWeekly(Symbol symbol)
        {
            return !IsStandard(symbol) && symbol.ID.Date.DayOfWeek == DayOfWeek.Friday;
        }

        /// <summary>
        /// Maps the option ticker to its underlying
        /// </summary>
        /// <param name="optionTicker">The option ticker to map</param>
        /// <param name="securityType">The security type of the option or underlying</param>
        /// <returns>The underlying ticker</returns>
        public static string MapToUnderlying(string optionTicker, SecurityType securityType)
        {
            if (securityType == SecurityType.FutureOption || securityType == SecurityType.Future)
            {
                return FuturesOptionsSymbolMappings.MapFromOption(optionTicker);
            }
            else if (securityType == SecurityType.IndexOption || securityType == SecurityType.Index)
            {
                return IndexOptionSymbol.MapToUnderlying(optionTicker);
            }

            return optionTicker;
        }

        /// <summary>
        /// Returns the last trading date for the option contract
        /// </summary>
        /// <param name="symbol">Option symbol</param>
        /// <returns></returns>
        public static DateTime GetLastDayOfTrading(Symbol symbol)
        {
            var exchangeHours = MarketHoursDatabase.FromDataFolder()
                .GetEntry(symbol.ID.Market, symbol, symbol.SecurityType)
                .ExchangeHours;
            return GetLastDayOfTrading(symbol, exchangeHours);
        }

        /// <summary>
        /// Returns the last trading date for the option contract, using the given exchange hours instead of looking them up
        /// </summary>
        /// <param name="symbol">Option symbol</param>
        /// <param name="exchangeHours">The exchange hours of the option</param>
        /// <returns></returns>
        public static DateTime GetLastDayOfTrading(Symbol symbol, SecurityExchangeHours exchangeHours)
        {
            // The OCC proposed rule change: starting from 1 Feb 2015 standard monthly contracts
            // expire on 3rd Friday, not Saturday following 3rd Friday as it was before.
            // More details: https://www.sec.gov/rules/sro/occ/2013/34-69480.pdf

            int daysBefore = 0;
            var symbolDateTime = symbol.ID.Date;

            if (IsStandard(symbol) &&
                symbolDateTime.DayOfWeek == DayOfWeek.Saturday &&
                symbolDateTime < new DateTime(2015, 2, 1))
            {
                daysBefore--;
            }

            while (!exchangeHours.IsDateOpen(symbolDateTime.AddDays(daysBefore)))
            {
                daysBefore--;
            }

            return symbolDateTime.AddDays(daysBefore).Date;
        }

        /// <summary>
        /// Returns the settlement date time of the option contract.
        /// </summary>
        /// <param name="symbol">The option contract symbol</param>
        /// <returns>The settlement date time</returns>
        public static DateTime GetSettlementDateTime(Symbol symbol)
        {
            if (!TryGetExpirationDateTime(symbol, out var expiryTime, out var exchangeHours))
            {
                throw new ArgumentException($"The symbol {symbol} is not an option type");
            }

            // AM-settled index options settle on the market open of their expiration date, or of the previous trading day
            // when it isn't one, as for legacy Saturday expirations. For the known AM-settled tickers that date isn't always
            // a 3rd Friday, as for VIX and VIXW (Wednesday). Other tickers not known to be PM-settled are taken as AM-settled
            // on 3rd Fridays only.
            // Non-standard tickers (e.g. SPXW, RUTW) are always PM-settled, even when expiring on the 3rd Friday.
            if (symbol.SecurityType == SecurityType.IndexOption
                && (expiryTime.Date <= symbol.ID.Date.Date
                        && IndexOptionSymbol.KnownAMSettledIndexOptionTickers.Contains(symbol.ID.Symbol.LazyToUpper())
                    || expiryTime.Date == symbol.ID.Date.Date
                        && IsStandard(symbol)
                        && IndexOptionSymbol.IsAMSettled(symbol)))
            {
                expiryTime = exchangeHours.GetNextMarketOpen(expiryTime.Date, false);
            }
            // 0DTE PM-settled index options expire at 4:00 PM ET, not the regular 4:15 PM ET (CBOE spec),
            // unless the session closes earlier, as on an early close
            else if (expiryTime.Date == symbol.ID.Date.Date
                && symbol.SecurityType == SecurityType.IndexOption
                && !IndexOptionSymbol.IsAMSettled(symbol))
            {
                var pmSettlementTime = expiryTime.Date.Add(_pmSettledIndexOptionsEasternExpiryTime)
                    .ConvertTo(TimeZones.NewYork, exchangeHours.TimeZone);
                if (expiryTime > pmSettlementTime)
                {
                    expiryTime = pmSettlementTime;
                }
            }

            return expiryTime;
        }

        /// <summary>
        /// Returns true if the option contract is expired at the specified time
        /// </summary>
        /// <param name="symbol">The option contract symbol</param>
        /// <param name="currentTimeUtc">The current time (UTC)</param>
        /// <returns>True if the option contract is expired at the specified time, false otherwise</returns>
        public static bool IsOptionContractExpired(Symbol symbol, DateTime currentTimeUtc)
        {
            if (TryGetExpirationDateTime(symbol, out var expiryTime, out var exchangeHours))
            {
                var currentTime = currentTimeUtc.ConvertFromUtc(exchangeHours.TimeZone);
                return currentTime >= expiryTime;
            }

            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool TryGetExpirationDateTime(Symbol symbol, out DateTime expiryTime, out SecurityExchangeHours exchangeHours)
        {
            if (!symbol.SecurityType.IsOption())
            {
                expiryTime = default;
                exchangeHours = null;
                return false;
            }

            exchangeHours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(symbol.ID.Market, symbol, symbol.SecurityType);

            // Ideally we can calculate expiry on the date of the symbol ID, but if that exchange is not open on that day we
            // will consider it expired on the last trading day close before this; Example in AddOptionContractExpiresRegressionAlgorithm
            var lastTradingDay = exchangeHours.IsDateOpen(symbol.ID.Date)
                ? symbol.ID.Date
                : exchangeHours.GetPreviousTradingDay(symbol.ID.Date);

            expiryTime = exchangeHours.GetLastDailyMarketClose(lastTradingDay, false);

            // Once bug 6189 was solved in ´GetNextMarketClose()´ there were found possible bugs on some futures symbol.ID.Date or delisting/liquidation handle event.
            // Specifically see 'DelistingFutureOptionRegressionAlgorithm' where Symbol.ID.Date: 4/1/2012 00:00 ExpiryTime: 4/2/2012 16:00 for Milk 3 futures options.
            // See 'bug-milk-class-3-future-options-expiration' branch. So let's limit the expiry time to up to end of day of expiration
            if (expiryTime >= symbol.ID.Date.AddDays(1).Date)
            {
                lock (_optionExpirationErrorLog)
                {
                    if (symbol.ID.Underlying != null
                        // let's log this once per underlying and expiration date: avoiding the same log for multiple option contracts with different strikes/rights
                        && _optionExpirationErrorLog.TryAdd($"{symbol.ID.Underlying}-{symbol.ID.Date}", 1))
                    {
                        Logging.Log.Error($"OptionSymbol.IsOptionContractExpired(): limiting unexpected option expiration time for symbol {symbol.ID}. Symbol.ID.Date {symbol.ID.Date}. ExpiryTime: {expiryTime}");
                    }
                }
                expiryTime = symbol.ID.Date.AddDays(1).Date;
            }

            return true;
        }
    }
}
