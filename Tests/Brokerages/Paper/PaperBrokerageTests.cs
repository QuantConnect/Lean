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
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using QuantConnect.Orders;
using QuantConnect.Brokerages;
using QuantConnect.Orders.Fees;
using QuantConnect.Tests.Brokerages.Models;
using QuantConnect.Brokerages.Paper;
using QuantConnect.Data;
using QuantConnect.Data.Market;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Lean.Engine.RealTime;
using QuantConnect.Lean.Engine.Results;
using QuantConnect.Lean.Engine.TransactionHandlers;
using QuantConnect.Messaging;
using QuantConnect.Packets;
using QuantConnect.Securities;
using QuantConnect.Tests.Engine;
using QuantConnect.Tests.Engine.DataFeeds;
using QuantConnect.Util;
using QuantConnect.Brokerages.Backtesting;

namespace QuantConnect.Tests.Brokerages.Paper
{
    [TestFixture]
    public class PaperBrokerageTests
    {
        [Test]
        public void AppliesDividendDistributionDirectlyToPortfolioCashBook()
        {
            // init algorithm
            var algorithm = new AlgorithmStub(new MockDataFeed());
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.PostInitialize();

            // init holdings
            var SPY = algorithm.Securities[Symbols.SPY];
            SPY.SetMarketPrice(new Tick { Value = 100m });
            SPY.Holdings.SetHoldings(100m, 1000);

            // resolve expected outcome
            var USD = algorithm.Portfolio.CashBook[Currencies.USD];
            var preDistributionCash = USD.Amount;
            var distributionPerShare = 10m;
            var expectedTotalDistribution = distributionPerShare * SPY.Holdings.Quantity;

            // create slice w/ dividend
            var slice = new Slice(algorithm.Time, new List<BaseData>(), algorithm.Time);
            slice.Dividends.Add(new Dividend(Symbols.SPY, algorithm.Time, distributionPerShare, 100m));
            algorithm.SetCurrentSlice(slice);
            algorithm.SetFinishedWarmingUp();

            // invoke brokerage
            using var brokerage = new PaperBrokerage(algorithm, null);
            brokerage.Scan();

            // verify results
            var postDistributionCash = USD.Amount;
            Assert.AreEqual(preDistributionCash + expectedTotalDistribution, postDistributionCash);
        }

        [Test]
        public void DoesNotApplyDividendDistributionDuringWarmup()
        {
            // init algorithm
            var algorithm = new AlgorithmStub(new MockDataFeed());
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.SetWarmup(TimeSpan.FromDays(1));
            algorithm.PostInitialize();

            // init holdings
            var SPY = algorithm.Securities[Symbols.SPY];
            SPY.SetMarketPrice(new Tick { Value = 100m });
            SPY.Holdings.SetHoldings(100m, 1000);

            // resolve expected outcome
            var USD = algorithm.Portfolio.CashBook[Currencies.USD];
            var preDistributionCash = USD.Amount;
            var distributionPerShare = 10m;

            // create slice w/ dividend during warmup
            var slice = new Slice(algorithm.Time, new List<BaseData>(), algorithm.Time);
            slice.Dividends.Add(new Dividend(Symbols.SPY, algorithm.Time, distributionPerShare, 100m));
            algorithm.SetCurrentSlice(slice);

            // invoke brokerage
            using var brokerage = new PaperBrokerage(algorithm, null);
            brokerage.Scan();

            // verify results
            Assert.AreEqual(preDistributionCash, USD.Amount);
        }

        [Test]
        public void AppliesDividendsOnce()
        {
            // init algorithm
            var algorithm = new AlgorithmStub(new MockDataFeed());
            algorithm.SetLiveMode(true);
            var dividend = new Dividend(Symbols.SPY, DateTime.UtcNow, 10m, 100m);

            var feed = new MockDataFeed();

            var marketHoursDatabase = MarketHoursDatabase.FromDataFolder();
            var symbolPropertiesDataBase = SymbolPropertiesDatabase.FromDataFolder();
            var dataPermissionManager = new DataPermissionManager();
            var dataManager = new DataManager(feed,
                new UniverseSelection(
                    algorithm,
                    new SecurityService(algorithm.Portfolio.CashBook, marketHoursDatabase, symbolPropertiesDataBase, algorithm, RegisteredSecurityDataTypesProvider.Null, new SecurityCacheProvider(algorithm.Portfolio), algorithm: algorithm),
                    dataPermissionManager,
                    TestGlobals.DataProvider),
                algorithm,
                algorithm.TimeKeeper,
                marketHoursDatabase,
                true,
                RegisteredSecurityDataTypesProvider.Null,
                dataPermissionManager);
            var synchronizer = new NullSynchronizer(algorithm, dividend);

            algorithm.SubscriptionManager.SetDataManager(dataManager);
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.Securities[Symbols.SPY].Holdings.SetHoldings(100m, 1);
            algorithm.PostInitialize();

            var initializedCash = algorithm.Portfolio.CashBook[Currencies.USD].Amount;

            // init algorithm manager
            var manager = new AlgorithmManager(true);
            var job = new LiveNodePacket
            {
                UserId = 1,
                ProjectId = 2,
                DeployId = $"{nameof(PaperBrokerageTests)}.{nameof(AppliesDividendsOnce)}"
            };
            var results = new LiveTradingResultHandler();
            var transactions = new BacktestingTransactionHandler();
            using var brokerage = new PaperBrokerage(algorithm, job);

            // initialize results and transactions
            using var eventMessagingHandler = new EventMessagingHandler();
            using var api = new Api.Api();
            results.Initialize(new(job, eventMessagingHandler, api, transactions, null));
            results.SetAlgorithm(algorithm, algorithm.Portfolio.TotalPortfolioValue);
            transactions.Initialize(algorithm, brokerage, results);
            var realTime = new BacktestingRealTimeHandler();

            try
            {
                using var nullLeanManager = new AlgorithmManagerTests.NullLeanManager();

                using var tokenSource = new CancellationTokenSource();
                // run algorithm manager
                manager.Run(job,
                    algorithm,
                    synchronizer,
                    transactions,
                    results,
                    realTime,
                    nullLeanManager,
                    tokenSource,
                    new()
                );

                var postDividendCash = algorithm.Portfolio.CashBook[Currencies.USD].Amount;

                Assert.AreEqual(initializedCash + dividend.Distribution, postDividendCash);
            }
            finally
            {
                realTime.Exit();
                results.Exit();
                transactions.Exit();
            }
        }

        [Test]
        public void SettlesFundsOfSecurityDelistedBeforeSettlement()
        {
            // init algorithm
            var algorithm = new AlgorithmStub(new MockDataFeed());
            algorithm.SetLiveMode(true);
            algorithm.SetBrokerageModel(BrokerageName.Default, AccountType.Cash);

            var marketHoursDatabase = MarketHoursDatabase.FromDataFolder();
            var symbolPropertiesDataBase = SymbolPropertiesDatabase.FromDataFolder();
            var dataPermissionManager = new DataPermissionManager();
            var universeSelection = new UniverseSelection(
                algorithm,
                new SecurityService(algorithm.Portfolio.CashBook, marketHoursDatabase, symbolPropertiesDataBase, algorithm, RegisteredSecurityDataTypesProvider.Null, new SecurityCacheProvider(algorithm.Portfolio), algorithm: algorithm),
                dataPermissionManager,
                TestGlobals.DataProvider);
            var dataManager = new DataManager(new MockDataFeed(),
                universeSelection,
                algorithm,
                algorithm.TimeKeeper,
                marketHoursDatabase,
                true,
                RegisteredSecurityDataTypesProvider.Null,
                dataPermissionManager);

            algorithm.SubscriptionManager.SetDataManager(dataManager);
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.PostInitialize();

            var security = algorithm.Securities[Symbols.SPY];
            Assert.IsInstanceOf<DelayedSettlementModel>(security.SettlementModel);

            // add the security to its user defined universe like the universe selection would
            algorithm.OnEndOfTimeStep();
            var universe = algorithm.UniverseManager[UserDefinedUniverse.CreateSymbol(SecurityType.Equity, Market.USA)];
            Assert.IsTrue(universe.AddMember(algorithm.UtcTime, security, false));

            // sale on the last trading day, its proceeds settle T+1 at 6AM, after the security is delisted at midnight
            var saleTimeUtc = new DateTime(2025, 4, 1, 19, 0, 0);
            var delistingTimeUtc = new DateTime(2025, 4, 2, 4, 0, 0);
            var afterSettlementTimeUtc = new DateTime(2025, 4, 2, 12, 0, 0);
            var proceeds = 1000m;
            var initialCash = algorithm.Portfolio.CashBook[Currencies.USD].Amount;
            security.SettlementModel.ApplyFunds(new ApplyFundsSettlementModelParameters(algorithm.Portfolio, security, saleTimeUtc,
                new CashAmount(proceeds, Currencies.USD), null));
            Assert.AreEqual(proceeds, algorithm.Portfolio.UnsettledCash);

            var synchronizer = new DelistingSynchronizer(algorithm, universeSelection, Symbols.SPY, delistingTimeUtc, afterSettlementTimeUtc);

            // init algorithm manager
            var manager = new AlgorithmManager(true);
            var job = new LiveNodePacket
            {
                UserId = 1,
                ProjectId = 2,
                DeployId = $"{nameof(PaperBrokerageTests)}.{nameof(SettlesFundsOfSecurityDelistedBeforeSettlement)}"
            };
            var results = new LiveTradingResultHandler();
            var transactions = new BacktestingTransactionHandler();
            using var brokerage = new PaperBrokerage(algorithm, job);

            // initialize results and transactions
            using var eventMessagingHandler = new EventMessagingHandler();
            using var api = new Api.Api();
            results.Initialize(new(job, eventMessagingHandler, api, transactions, null));
            results.SetAlgorithm(algorithm, algorithm.Portfolio.TotalPortfolioValue);
            transactions.Initialize(algorithm, brokerage, results);
            var realTime = new BacktestingRealTimeHandler();

            try
            {
                using var nullLeanManager = new AlgorithmManagerTests.NullLeanManager();

                using var tokenSource = new CancellationTokenSource();
                // run algorithm manager
                manager.Run(job,
                    algorithm,
                    synchronizer,
                    transactions,
                    results,
                    realTime,
                    nullLeanManager,
                    tokenSource,
                    new()
                );

                Assert.IsTrue(security.IsDelisted);
                Assert.IsFalse(algorithm.Securities.Values.Contains(security));
                Assert.IsFalse(universe.ContainsMember(Symbols.SPY));
                Assert.IsFalse(security.IsTradable);
                Assert.AreEqual(0m, algorithm.Portfolio.UnsettledCash);
                Assert.AreEqual(initialCash + proceeds, algorithm.Portfolio.CashBook[Currencies.USD].Amount);
            }
            finally
            {
                realTime.Exit();
                results.Exit();
                transactions.Exit();
            }
        }

        [Test]
        public void PredictableCashSettlement()
        {
            var symbol = Symbols.SPY;
            var securityPrice = 550m;
            var initialCashBalance = 100_000m;
            var defaultSettlementTime = Securities.Equity.Equity.DefaultSettlementTime;
            // Time at which cash sync is typically performed, based on system log (TRACE:: Brokerage.PerformCashSync())
            var performCashSyncTimeSpan = new TimeSpan(11, 45, 0);

            var feed = new MockDataFeed();
            var algorithm = new AlgorithmStub(feed);
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm, new MockDataFeed()));

            // Initialize()
            algorithm.SetStartDate(2025, 03, 30);
            algorithm.SetEndDate(2025, 04, 02);
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage, AccountType.Cash);
            var security = algorithm.AddSecurity(symbol.ID.SecurityType, symbol.ID.Symbol);
            algorithm.PostInitialize();

            // Update Security Price like AlgorithmManager
            security.Update([new Tick(algorithm.Time, symbol, string.Empty, string.Empty, 10m, securityPrice)], typeof(TradeBar));

            var portfolio = algorithm.Portfolio;
            using var brokerage = new PaperBrokerageWithManualCashBalance(algorithm, new LiveNodePacket(), initialCashBalance: initialCashBalance);

            // Sync initial cash state with the brokerage
            brokerage.PerformCashSync(algorithm, algorithm.Time, () => TimeSpan.Zero);

            // Market SPY 10
            var buyQuantity = 10;
            portfolio.ProcessFills([new OrderEvent(new MarketOrder(symbol, buyQuantity, algorithm.Time), algorithm.Time, OrderFee.Zero)
            { FillPrice = security.Price, FillQuantity = buyQuantity }]);

            var totalMarginUserAfterBuy = portfolio.TotalMarginUsed;
            var marginRemainingAfterBuy = portfolio.MarginRemaining;

            // Manually decrease the brokerage cash balance to simulate the cash outflow
            brokerage.DecreaseCashBalance(buyQuantity * security.Price);
            brokerage.PerformCashSync(algorithm, algorithm.Time, () => TimeSpan.Zero);

            // Advance to the next day to simulate settlement
            var timeUtc = algorithm.Time.AddDays(1).ConvertToUtc(algorithm.TimeZone);
            algorithm.SetDateTime(timeUtc);
            portfolio.Securities[symbol].SettlementModel.Scan(new ScanSettlementModelParameters(portfolio, security, timeUtc));
            brokerage.PerformCashSync(algorithm, timeUtc, () => TimeSpan.Zero);

            // Validate: After syncing cash and waiting for settlement, portfolio state should be correct
            Assert.AreEqual(portfolio.TotalMarginUsed, totalMarginUserAfterBuy);
            Assert.AreEqual(portfolio.MarginRemaining, marginRemainingAfterBuy);
            Assert.AreEqual(portfolio.UnsettledCash, 0m);

            // Market SPY -10
            var sellQuantity = -10;
            portfolio.ProcessFills([new OrderEvent(new MarketOrder(symbol, sellQuantity, algorithm.Time), algorithm.Time, OrderFee.Zero)
            { FillPrice = security.Price, FillQuantity = sellQuantity }]);

            // Simulate brokerage immediately crediting the cash from the sell, before Lean's internal settlement
            brokerage.IncreaseCashBalance(Math.Abs(sellQuantity) * security.Price);

            // Move to just before the settlement time (T+1 - 1 minute)
            timeUtc = algorithm.Time.Add(defaultSettlementTime.Subtract(Time.OneMinute)).ConvertToUtc(algorithm.TimeZone);
            algorithm.SetDateTime(timeUtc);

            // At this point, brokerage has credited the cash, but Lean still considers it unsettled
            Assert.Greater(portfolio.UnsettledCash, 0m);

            // Advance 1 minute to reach full settlement time (T+1)
            timeUtc = algorithm.Time.Add(Time.OneMinute).ConvertToUtc(algorithm.TimeZone);
            algorithm.SetDateTime(timeUtc);

            if (algorithm.Time.ConvertToUtc(algorithm.TimeZone).TimeOfDay < performCashSyncTimeSpan)
            {
                // Lean clears the unsettled cash to available balance
                portfolio.Securities[symbol].SettlementModel.Scan(new ScanSettlementModelParameters(portfolio, security, timeUtc));
            }

            brokerage.PerformCashSync(algorithm, timeUtc, () => TimeSpan.Zero);

            Assert.AreEqual(0m, portfolio.UnsettledCash);

            // Brokerage UnsettledCash + Lean UnsettledCash
            Assert.AreEqual(portfolio.TotalPortfolioValue, initialCashBalance);
            var orderRequestMarginRemaining = portfolio.TotalMarginUsed * 2 + portfolio.MarginRemaining;
            Assert.AreEqual(portfolio.TotalPortfolioValue, orderRequestMarginRemaining);
        }

        [Test]
        public void PerformCashSyncDoesNotThrowWithKnownOrUnknownCurrencies()
        {
            var algorithm = new AlgorithmStub(new MockDataFeed());
            var dataManager = new DataManagerStub(algorithm, new MockDataFeed());
            algorithm.SubscriptionManager.SetDataManager(dataManager);
            algorithm.AddCryptoEntry("BNFCRUSD", Market.Binance);
            algorithm.SetStartDate(2025, 03, 30);
            algorithm.SetEndDate(2025, 04, 02);

            // Set the initial cash for the custom stablecoin "BNFCR"
            algorithm.SetCash("BNFCR", 2000);
            // Unknown currency without conversion
            algorithm.SetCash("TEST", 5000);
            algorithm.SetBrokerageModel(BrokerageName.Binance, AccountType.Cash);
            algorithm.AddSecurity(SecurityType.Crypto, "BNFCRUSD", Resolution.Minute, Market.Binance, false, 1, false);
            algorithm.PostInitialize();

            // Ensure the cash book creates required data feeds (e.g., conversion rates)
            algorithm.Portfolio.CashBook.EnsureCurrencyDataFeeds(algorithm.Securities, algorithm.SubscriptionManager, algorithm.BrokerageModel.DefaultMarkets, SecurityChanges.None, dataManager.SecurityService);

            // Assert conversion rate is set to 1 for known stablecoin
            Assert.AreEqual(1, algorithm.Portfolio.CashBook["BNFCR"].ConversionRate);

            // Assert conversion rate is zero for unknown currency
            Assert.AreEqual(0, algorithm.Portfolio.CashBook["TEST"].ConversionRate);

            using var brokerage = new TestBrokerage(algorithm);

            // Should not throw even if some currencies have no conversion pairs
            Assert.DoesNotThrow(() => brokerage.PerformCashSync(algorithm, algorithm.Time, () => TimeSpan.Zero));
        }

        [Test]
        public void PerformCashSyncDoesNotAddZeroQuantityCurrenciesExceptAccountCurrency()
        {
            var algorithm = new AlgorithmStub(new MockDataFeed());
            algorithm.SetAccountCurrency("USD");
            algorithm.SetCash(10000);

            using var brokerage = new TestBrokerage(algorithm);
            var currentTime = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var syncPerformed = brokerage.PerformCashSync(algorithm, currentTime, () => TimeSpan.FromMinutes(5));

            Assert.IsTrue(syncPerformed);
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("USD"));
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("BNFCR"));
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("TEST"));
            Assert.IsFalse(algorithm.Portfolio.CashBook.ContainsKey("EUR"));
        }

        // BZN27 expired on May 31 2027 until the May 31 bank holiday was added to the calendar, it expires on May 28 since
        [TestCase("2027-05-31", "2027-05-28", TestName = "MovesAHoldingSavedOnAnExpiryTheCalendarNowCloses")]
        [TestCase("2027-05-28", "2027-05-28", TestName = "KeepsAHoldingSavedOnTheCurrentExpiry")]
        [TestCase("2027-05-27", "2027-05-27", TestName = "KeepsAHoldingSavedOnAnExpiryTheCalendarKeepsOpen")]
        // July 5 2027 is a bank holiday too, but no BZ contract was saved there under the former calendar
        [TestCase("2027-07-05", "2027-07-05", TestName = "KeepsAHoldingSavedOnAnotherClosedExpiry")]
        public void RestoresSavedFutureHoldingsOnTheCurrentCalendarsExpiry(string savedExpiry, string expectedExpiry)
        {
            var resolved = SymbolRepresentation.ParseFutureSymbol("BZN27");
            Assert.AreEqual(new DateTime(2027, 5, 28), resolved.ID.Date);

            var saved = Symbol.CreateFuture("BZ", Market.NYMEX, Parse.DateTimeExact(savedExpiry, "yyyy-MM-dd"));
            var holdings = GetSavedAccountHoldings(new Holding { Symbol = saved, Quantity = 2, AveragePrice = 70 });

            var holding = holdings.Single();
            Assert.AreEqual(Symbol.CreateFuture("BZ", Market.NYMEX, Parse.DateTimeExact(expectedExpiry, "yyyy-MM-dd")), holding.Symbol);
            Assert.AreEqual(2, holding.Quantity);
            Assert.AreEqual(70, holding.AveragePrice);
        }

        [Test]
        public void MovesEveryHoldingRowSavedOnTheFormerExpiryToOnePosition()
        {
            var resolved = SymbolRepresentation.ParseFutureSymbol("BZN27");
            var saved = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2027, 5, 31));

            var holdings = GetSavedAccountHoldings(
                new Holding { Symbol = saved, Quantity = 2, AveragePrice = 70 },
                new Holding { Symbol = saved, Quantity = 2, AveragePrice = 70 });

            Assert.AreEqual(2, holdings.Count);
            Assert.IsTrue(holdings.All(holding => holding.Symbol == resolved && holding.Quantity == 2));
        }

        [Test]
        public void KeepsOtherFutureHoldingsSavedOnAClosedExpiry()
        {
            // June 18 2027 is a bank holiday for ES, the expiry of its June 2027 contract, which a saved option can deliver
            var saved = Symbol.CreateFuture(Futures.Indices.SP500EMini, Market.CME, new DateTime(2027, 6, 18));
            var option = Symbol.CreateOption(saved, Market.CME, OptionStyle.American, OptionRight.Put, 5000, new DateTime(2027, 6, 18));

            var holdings = GetSavedAccountHoldings(
                new Holding { Symbol = saved, Quantity = 1, AveragePrice = 5000 },
                new Holding { Symbol = option, Quantity = 1, AveragePrice = 10 });

            Assert.AreEqual(saved, holdings[0].Symbol);
            Assert.AreEqual(option, holdings[1].Symbol);
            Assert.AreEqual(saved, holdings[1].Symbol.Underlying);
        }

        [Test]
        public void KeepsAHoldingSavedOnAnExpiryTheCalendarNowClosesWhenTheCurrentExpiryHasItsOwn()
        {
            var resolved = SymbolRepresentation.ParseFutureSymbol("BZN27");
            var saved = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2027, 5, 31));

            var holdings = GetSavedAccountHoldings(
                new Holding { Symbol = saved, Quantity = 2, AveragePrice = 70 },
                new Holding { Symbol = resolved, Quantity = -1, AveragePrice = 72 });

            Assert.AreEqual(2, holdings.Count);
            Assert.AreEqual(2, holdings.Single(holding => holding.Symbol == saved).Quantity);
            Assert.AreEqual(-1, holdings.Single(holding => holding.Symbol == resolved).Quantity);
        }

        [Test]
        public void KeepsAHoldingSavedOnTheFormerExpiryWhenASavedOptionDeliversAgainstIt()
        {
            var saved = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2027, 5, 31));
            var option = Symbol.CreateOption(saved, Market.NYMEX, OptionStyle.American, OptionRight.Put, 75, new DateTime(2027, 5, 26));

            var holdings = GetSavedAccountHoldings(
                new Holding { Symbol = saved, Quantity = 1, AveragePrice = 70 },
                new Holding { Symbol = option, Quantity = 1, AveragePrice = 5 });

            Assert.AreEqual(saved, holdings[0].Symbol);
            Assert.AreEqual(option, holdings[1].Symbol);
            Assert.AreEqual(saved, holdings[1].Symbol.Underlying);
        }

        [TestCase(false, TestName = "RestoresOtherHoldingsWithoutBrentSymbolProperties")]
        [TestCase(true, TestName = "MovesAHoldingSavedOnTheFormerExpiryWithoutBrentSymbolProperties")]
        public void RestoresSavedHoldingsWithoutBrentSymbolProperties(bool saveBrent)
        {
            RestoresSavedHoldingsWithSymbolProperties(
                lines => lines.Where(line => !line.StartsWith("nymex,BZ,future,", StringComparison.OrdinalIgnoreCase)),
                () => Assert.IsNull(SymbolRepresentation.ParseFutureSymbol("BZN27")),
                saveBrent);
        }

        [TestCase(false, TestName = "RestoresOtherHoldingsWhenAnotherMarketListsBrentFirst")]
        [TestCase(true, TestName = "MovesAHoldingSavedOnTheFormerExpiryWithinNymexWhenAnotherMarketListsBrentFirst")]
        public void RestoresSavedHoldingsWhenAnotherMarketListsBrentFirst(bool saveBrent)
        {
            RestoresSavedHoldingsWithSymbolProperties(
                lines => lines.SelectMany(line => line.StartsWith("nymex,BZ,future,", StringComparison.OrdinalIgnoreCase)
                    ? new[] { Market.ICE + line.Substring(Market.NYMEX.Length), line }
                    : new[] { line }),
                () =>
                {
                    Assert.IsTrue(SymbolPropertiesDatabase.FromDataFolder().TryGetMarket("BZ", SecurityType.Future, out var market));
                    Assert.AreEqual(Market.ICE, market);
                },
                saveBrent);
        }

        private static void RestoresSavedHoldingsWithSymbolProperties(Func<IEnumerable<string>, IEnumerable<string>> editDatabase,
            Action assertDatabase, bool saveBrent)
        {
            var spy = Symbols.SPY;
            var savedBrent = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2027, 5, 31));
            var currentBrent = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2027, 5, 28));
            var savedHoldings = new List<Holding> { new Holding { Symbol = spy, Quantity = 10, AveragePrice = 500 } };
            if (saveBrent)
            {
                savedHoldings.Add(new Holding { Symbol = savedBrent, Quantity = 2, AveragePrice = 70 });
            }

            var file = Path.GetTempFileName();
            try
            {
                var path = Path.Combine(Globals.GetDataFolderPath("symbol-properties"), "symbol-properties-database.csv");
                File.WriteAllLines(file, editDatabase(File.ReadLines(path)));
                CustomSymbolPropertiesDatabase.UseAsDataFolderDatabase(file);
                assertDatabase();

                var holdings = GetSavedAccountHoldings(savedHoldings.ToArray());

                Assert.AreEqual(savedHoldings.Count, holdings.Count);
                Assert.AreEqual(10, holdings.Single(holding => holding.Symbol == spy).Quantity);
                if (saveBrent)
                {
                    var brent = holdings.Single(holding => holding.Symbol != spy);
                    Assert.AreEqual(currentBrent, brent.Symbol);
                    Assert.AreEqual(2, brent.Quantity);
                    Assert.AreEqual(70, brent.AveragePrice);
                }
            }
            finally
            {
                SymbolPropertiesDatabase.Reset();
                File.Delete(file);
            }
        }

        private static List<Holding> GetSavedAccountHoldings(params Holding[] savedHoldings)
        {
            var algorithm = new AlgorithmStub(new MockDataFeed());
            var job = new LiveNodePacket();
            job.BrokerageData["live-holdings"] = SerializeSavedHoldings(savedHoldings);
            using var brokerage = new PaperBrokerage(algorithm, job);
            return brokerage.GetAccountHoldings();
        }

        /// <summary>
        /// Serializes holdings the way a live deployment saves them, symbol included
        /// </summary>
        internal static string SerializeSavedHoldings(params Holding[] holdings)
        {
            return new JArray(holdings.Select(holding => new JObject
            {
                ["symbol"] = JToken.FromObject(holding.Symbol),
                ["quantity"] = holding.Quantity,
                ["averagePrice"] = holding.AveragePrice
            })).ToString();
        }

        private class CustomSymbolPropertiesDatabase : SymbolPropertiesDatabase
        {
            private CustomSymbolPropertiesDatabase(string file) : base(file)
            {
            }

            public static void UseAsDataFolderDatabase(string file)
            {
                lock (DataFolderDatabaseLock)
                {
                    DataFolderDatabase = new CustomSymbolPropertiesDatabase(file);
                }
            }
        }

        internal class TestBrokerage : BacktestingBrokerage
        {
            public TestBrokerage(IAlgorithm algorithm) : base(algorithm, "Test")
            {
            }

            public override List<CashAmount> GetCashBalance()
            {
                return new List<CashAmount> { new CashAmount(0, Currencies.USD), new CashAmount(200, "BNFCR"), new CashAmount(300, "TEST"), new CashAmount(0, "EUR") };
            }
        }

        class NullSynchronizer : ISynchronizer
        {
            private readonly IAlgorithm _algorithm;
            private readonly Dividend _dividend;
            private readonly Symbol _symbol;
            private readonly TimeSliceFactory _timeSliceFactory;

            public NullSynchronizer(IAlgorithm algorithm, Dividend dividend)
            {
                _algorithm = algorithm;
                _dividend = dividend;
                _symbol = dividend.Symbol;
                _timeSliceFactory = new TimeSliceFactory(TimeZones.NewYork);
            }

            public IEnumerable<TimeSlice> StreamData(CancellationToken cancellationToken)
            {
                var dataFeedPacket = new DataFeedPacket(_algorithm.Securities[_symbol],
                    _algorithm.SubscriptionManager.Subscriptions.First(s => s.Symbol == _symbol),
                    new List<BaseData> { _dividend }, Ref.CreateReadOnly(() => false));

                yield return _timeSliceFactory.Create(DateTime.UtcNow,
                    new List<DataFeedPacket> { dataFeedPacket },
                    SecurityChanges.None,
                    new Dictionary<Universe, BaseDataCollection>()
                );
            }
        }

        class DelistingSynchronizer : ISynchronizer
        {
            private readonly IAlgorithm _algorithm;
            private readonly UniverseSelection _universeSelection;
            private readonly Symbol _symbol;
            private readonly DateTime _delistingTimeUtc;
            private readonly DateTime _afterDelistingTimeUtc;
            private readonly TimeSliceFactory _timeSliceFactory;

            public DelistingSynchronizer(IAlgorithm algorithm, UniverseSelection universeSelection, Symbol symbol,
                DateTime delistingTimeUtc, DateTime afterDelistingTimeUtc)
            {
                _algorithm = algorithm;
                _universeSelection = universeSelection;
                _symbol = symbol;
                _delistingTimeUtc = delistingTimeUtc;
                _afterDelistingTimeUtc = afterDelistingTimeUtc;
                _timeSliceFactory = new TimeSliceFactory(TimeZones.NewYork);
            }

            public IEnumerable<TimeSlice> StreamData(CancellationToken cancellationToken)
            {
                var delisting = new Delisting(_symbol, _delistingTimeUtc.ConvertFromUtc(TimeZones.NewYork), 0, DelistingType.Delisted);
                var dataFeedPacket = new DataFeedPacket(_algorithm.Securities[_symbol],
                    _algorithm.SubscriptionManager.Subscriptions.First(s => s.Symbol == _symbol),
                    new List<BaseData> { delisting }, Ref.CreateReadOnly(() => false));

                // like the subscription synchronizer, handle the delisting before emitting it
                _universeSelection.CheckPendingDelistedRemovals(_delistingTimeUtc);
                _universeSelection.HandleDelisting(delisting, false);

                yield return _timeSliceFactory.Create(_delistingTimeUtc,
                    new List<DataFeedPacket> { dataFeedPacket },
                    SecurityChanges.None,
                    new Dictionary<Universe, BaseDataCollection>()
                );

                // the funds settle in this time step
                _universeSelection.CheckPendingDelistedRemovals(_afterDelistingTimeUtc);
                yield return _timeSliceFactory.Create(_afterDelistingTimeUtc,
                    new List<DataFeedPacket>(),
                    SecurityChanges.None,
                    new Dictionary<Universe, BaseDataCollection>()
                );

                // the security is removed on the next hourly check
                var nextCheckTimeUtc = _afterDelistingTimeUtc.AddHours(1);
                _universeSelection.CheckPendingDelistedRemovals(nextCheckTimeUtc);
                yield return _timeSliceFactory.Create(nextCheckTimeUtc,
                    new List<DataFeedPacket>(),
                    SecurityChanges.None,
                    new Dictionary<Universe, BaseDataCollection>()
                );
            }
        }
    }
}
