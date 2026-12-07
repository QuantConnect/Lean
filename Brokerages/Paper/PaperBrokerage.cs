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
using System.Collections.Generic;
using System.Linq;
using QuantConnect.Brokerages.Backtesting;
using QuantConnect.Interfaces;
using QuantConnect.Logging;
using QuantConnect.Packets;
using QuantConnect.Securities;
using QuantConnect.Securities.Future;

namespace QuantConnect.Brokerages.Paper
{
    /// <summary>
    /// Paper Trading Brokerage
    /// </summary>
    public class PaperBrokerage : BacktestingBrokerage
    {
        // BZN27 expired on May 31 2027 until the May 31 bank holiday was added to the calendar, it expires on May 28 since
        private static readonly Symbol _legacyBrentJuly2027 = Symbol.CreateFuture(Futures.Energy.BrentLastDayFinancial, Market.NYMEX, new DateTime(2027, 5, 31));
        private static readonly DateTime _brentJuly2027Expiry = new DateTime(2027, 5, 28);

        private DateTime _lastScanTime;
        private readonly LiveNodePacket _job;

        /// <summary>
        /// Enables or disables concurrent processing of messages to and from the brokerage.
        /// </summary>
        public override bool ConcurrencyEnabled { get; set; } = true;

        /// <summary>
        /// Creates a new PaperBrokerage
        /// </summary>
        /// <param name="algorithm">The algorithm under analysis</param>
        /// <param name="job">The job packet</param>
        public PaperBrokerage(IAlgorithm algorithm, LiveNodePacket job)
            : base(algorithm, "Paper Brokerage")
        {
            _job = job;
        }

        /// <summary>
        /// Gets the current cash balance for each currency held in the brokerage account
        /// </summary>
        /// <returns>The current cash balance for each currency available for trading</returns>
        public override List<CashAmount> GetCashBalance()
        {
            return GetCashBalance(_job.BrokerageData, Algorithm.Portfolio.CashBook);
        }

        /// <summary>
        /// Gets all holdings for the account
        /// </summary>
        /// <returns>The current holdings from the account</returns>
        public override List<Holding> GetAccountHoldings()
        {
            var holdings = base.GetAccountHoldings(_job.BrokerageData, Algorithm.Securities.Values);
            MoveLegacyBrentJuly2027Holdings(holdings);
            return holdings;
        }

        /// <summary>
        /// Moves the holdings saved on the July 2027 Brent contract's former expiry to the contract the current calendar resolves,
        /// unless that contract has a saved holding of its own or a saved option still delivers against the former one
        /// </summary>
        private static void MoveLegacyBrentJuly2027Holdings(List<Holding> holdings)
        {
            if (!holdings.Any(holding => holding.Symbol == _legacyBrentJuly2027)
                || holdings.Any(holding => holding.Symbol.HasUnderlying && holding.Symbol.Underlying == _legacyBrentJuly2027))
            {
                return;
            }

            // Resolved from the saved identifier's own market and expiry rule: a ticker lookup could pick another market listing BZ
            var expiry = FuturesExpiryFunctions.FuturesExpiryFunction(_legacyBrentJuly2027)(new DateTime(2027, 7, 1));
            var current = Symbol.CreateFuture(_legacyBrentJuly2027.ID.Symbol, _legacyBrentJuly2027.ID.Market, expiry);
            if (expiry.Date != _brentJuly2027Expiry || holdings.Any(holding => holding.Symbol == current))
            {
                return;
            }

            foreach (var holding in holdings.Where(holding => holding.Symbol == _legacyBrentJuly2027))
            {
                Log.Trace($"PaperBrokerage.GetAccountHoldings(): moving the saved {_legacyBrentJuly2027.ID} holding to {current.ID}, the July 2027 contract under the current calendar");
                holding.Symbol = current;
            }
        }

        /// <summary>
        /// Scans all the outstanding orders and applies the algorithm model fills to generate the order events.
        /// This override adds dividend detection and application
        /// </summary>
        public override void Scan()
        {
            // Scan is called twice per time loop, this check enforces that we only check
            // on the first call for each time loop
            if (Algorithm.UtcTime != _lastScanTime && Algorithm.CurrentSlice != null)
            {
                _lastScanTime = Algorithm.UtcTime;

                // apply each dividend directly to the quote cash holdings of the security
                // this assumes dividends are paid out in a security's quote cash (reasonable assumption)
                if (!Algorithm.IsWarmingUp)
                {
                    foreach (var dividend in Algorithm.CurrentSlice.Dividends.Values)
                    {
                        Security security;
                        if (Algorithm.Securities.TryGetValue(dividend.Symbol, out security))
                        {
                            // compute the total distribution and apply as security's quote currency
                            var distribution = security.Holdings.Quantity * dividend.Distribution;
                            security.QuoteCurrency.AddAmount(distribution);
                        }
                    }
                }
            }

            base.Scan();
        }
    }
}
