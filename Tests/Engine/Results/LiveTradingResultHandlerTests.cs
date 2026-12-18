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
using System.Threading;
using System.Diagnostics;
using NUnit.Framework;
using QuantConnect.Orders;
using QuantConnect.Packets;
using QuantConnect.Logging;
using QuantConnect.Securities;
using QuantConnect.Interfaces;
using QuantConnect.Data.Market;
using QuantConnect.Orders.Fees;
using QuantConnect.Configuration;
using QuantConnect.Lean.Engine.Results;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Tests.Engine.DataFeeds;
using QuantConnect.Brokerages.Backtesting;
using QuantConnect.Lean.Engine.TransactionHandlers;
using QuantConnect.Tests.Common.Data.UniverseSelection;
using QuantConnect.Data.Custom.IconicTypes;
using System.Collections.Generic;
using Moq;
using Python.Runtime;
using QuantConnect.Lean.Engine;
using QuantConnect.Lean.Engine.RealTime;
using QuantConnect.Lean.Engine.Server;
using QuantConnect.Lean.Engine.Setup;
using QuantConnect.Python;
using QuantConnect.Util;

namespace QuantConnect.Tests.Engine.Results
{
    [TestFixture]
    public class LiveTradingResultHandlerTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void CustomData(bool invested)
        {
            var algorithm = new AlgorithmStub();
            var equity = algorithm.AddEquity("SPY");
            var customData = algorithm.AddData<UnlinkedData>("SPY");
            equity.Holdings.SetHoldings(1, 10);
            var result = LiveTradingResultHandler.GetHoldings(algorithm.Securities.Values, algorithm.SubscriptionManager.SubscriptionDataConfigService, invested);

            if (invested)
            {
                Assert.AreEqual(1, result.Count);
            }
            else
            {
                Assert.AreEqual(2, result.Count);
                Assert.IsTrue(result.TryGetValue(customData.Symbol.ID.ToString(), out var holding));
                Assert.AreEqual(0, holding.Quantity);
            }

            Assert.IsTrue(result.TryGetValue(equity.Symbol.ID.ToString(), out var holding2));
            Assert.AreEqual(10, holding2.Quantity);
        }

        [Test]
        public void UninitializedAlgorithm()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var result = new LiveTradingResultHandler();
            result.Initialize(new(new LiveNodePacket(), messaging, null, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.AddEquity("SPY");
            result.SetAlgorithm(algorithm, 10);

            Assert.DoesNotThrow(() => result.Exit());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void GetHoldingsPositions(bool invested)
        {
            var algorithm = new AlgorithmStub();
            var future = algorithm.AddFuture(Futures.Indices.SP500EMini);
            var equity = algorithm.AddEquity("SPY");
            equity.Holdings.SetHoldings(1, 10);
            var result = LiveTradingResultHandler.GetHoldings(algorithm.Securities.Values, algorithm.SubscriptionManager.SubscriptionDataConfigService, invested);

            if (invested)
            {
                Assert.AreEqual(1, result.Count);
            }
            else
            {
                Assert.AreEqual(2, result.Count);
                Assert.IsTrue(result.TryGetValue(future.Symbol.ID.ToString(), out var holding));
                Assert.AreEqual(0, holding.Quantity);
            }

            Assert.IsTrue(result.TryGetValue(equity.Symbol.ID.ToString(), out var holding2));
            Assert.AreEqual(10, holding2.Quantity);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void GetHoldingsNoPosition(bool invested)
        {
            var algorithm = new AlgorithmStub();
            var future = algorithm.AddFuture(Futures.Indices.SP500EMini);
            var equity = algorithm.AddEquity("SPY");
            var result = LiveTradingResultHandler.GetHoldings(algorithm.Securities.Values, algorithm.SubscriptionManager.SubscriptionDataConfigService, invested);

            if (invested)
            {
                Assert.AreEqual(0, result.Count);
            }
            else
            {
                Assert.AreEqual(2, result.Count);
                Assert.IsTrue(result.TryGetValue(future.Symbol.ID.ToString(), out var holding));
                Assert.AreEqual(0, holding.Quantity);
                Assert.IsTrue(result.TryGetValue(equity.Symbol.ID.ToString(), out var holding2));
                Assert.AreEqual(0, holding2.Quantity);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void GetHoldingsSkipCanonicalOption(bool invested)
        {
            var algorithm = new AlgorithmStub();
            var equity = algorithm.AddEquity("SPY");
            algorithm.AddOption("SPY");
            var result = LiveTradingResultHandler.GetHoldings(algorithm.Securities.Values, algorithm.SubscriptionManager.SubscriptionDataConfigService, invested);

            if (invested)
            {
                Assert.AreEqual(0, result.Count);
            }
            else
            {
                Assert.AreEqual(1, result.Count);
                Assert.IsTrue(result.TryGetValue(equity.Symbol.ID.ToString(), out var holding));
                Assert.AreEqual(0, holding.Quantity);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DailySampleValueBasedOnMarketHour(bool extendedMarketHoursEnabled)
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var referenceDate = new DateTime(2020, 11, 25);
            var resultHandler = new LiveTradingResultHandler();
            resultHandler.Initialize(new(new LiveNodePacket(), messaging, api, new BacktestingTransactionHandler(), null));

            try
            {
                var algo = new AlgorithmStub(createDataManager: false);
                algo.SetFinishedWarmingUp();
                var dataManager = new DataManagerStub(new TestDataFeed(), algo);
                algo.SubscriptionManager.SetDataManager(dataManager);
                var aapl = algo.AddEquity("AAPL", extendedMarketHours: extendedMarketHoursEnabled);
                algo.PostInitialize();
                resultHandler.SetAlgorithm(algo, 100000);
                resultHandler.OnSecuritiesChanged(SecurityChangesTests.AddedNonInternal(aapl));

                // Add values during market hours, should always update
                algo.Portfolio.CashBook["USD"].AddAmount(1000);
                algo.Portfolio.InvalidateTotalPortfolioValue();

                resultHandler.Sample(referenceDate.AddHours(15));
                Assert.IsTrue(resultHandler.Charts.ContainsKey("Strategy Equity"));
                Assert.AreEqual(1, resultHandler.Charts["Strategy Equity"].Series["Equity"].Values.Count);

                var currentEquityValue = (Candlestick)resultHandler.Charts["Strategy Equity"].Series["Equity"].Values.Last();
                Assert.AreEqual(101000, currentEquityValue.Close);

                // Add value to portfolio, see if portfolio updates with new sample
                // will be changed to 'extendedMarketHoursEnabled' = true
                algo.Portfolio.CashBook["USD"].AddAmount(10000);
                algo.Portfolio.InvalidateTotalPortfolioValue();

                resultHandler.Sample(referenceDate.AddHours(22));
                Assert.AreEqual(2, resultHandler.Charts["Strategy Equity"].Series["Equity"].Values.Count);

                currentEquityValue = (Candlestick)resultHandler.Charts["Strategy Equity"].Series["Equity"].Values.Last();
                Assert.AreEqual(extendedMarketHoursEnabled ? 111000 : 101000, currentEquityValue.Close);
            }
            finally
            {
                resultHandler.Exit();
            }
        }

        [Test]
        public void RecapturesStartingPortfolioValueAfterWarmup()
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var resultHandler = new TestableLiveTradingResultHandler();
            resultHandler.Initialize(new(new LiveNodePacket(), messaging, api, new BacktestingTransactionHandler(), null));

            try
            {
                var algorithm = new AlgorithmStub();
                algorithm.SetCash(120000);

                // The setup-time snapshot: when the algorithm has a warm-up period, it mixes deploy-time
                // holdings prices with currency conversion rates seeded at the warm-up start
                resultHandler.SetAlgorithm(algorithm, 90000);
                Assert.AreEqual(90000, resultHandler.ExposedStartingPortfolioValue);

                algorithm.SetFinishedWarmingUp();
                resultHandler.OnWarmupFinished();

                // re-captured once warm-up finished, when the conversion rates are up to date
                Assert.AreEqual(120000, resultHandler.ExposedStartingPortfolioValue);
                Assert.AreEqual(120000, resultHandler.ExposedDailyPortfolioValue);
                Assert.AreEqual(120000, resultHandler.ExposedCumulativeMaxPortfolioValue);
            }
            finally
            {
                resultHandler.Exit();
            }
        }

        [Test]
        public void MessagesArePrefixedWithAlgorithmTime()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var result = new LiveTradingResultHandler();
            result.Initialize(new(new LiveNodePacket(), messaging, null, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.AddEquity("SPY");
            algorithm.SetDateTime(new DateTime(2026, 1, 15, 9, 30, 0));
            result.SetAlgorithm(algorithm, 10);

            var algorithmTimePrefix = algorithm.Time.ToStringInvariant(DateFormat.UI);

            result.Messages.Clear();
            result.DebugMessage("debug message");
            result.LogMessage("log message");
            result.ErrorMessage("error message");
            result.RuntimeError("runtime message");

            var messages = new List<string>()
            {
                result.Messages.OfType<DebugPacket>().Single().Message,
                result.Messages.OfType<LogPacket>().Single().Message,
                result.Messages.OfType<HandledErrorPacket>().Single().Message,
                result.Messages.OfType<RuntimeErrorPacket>().Single().Message
            };

            Assert.That(messages, Has.All.StartsWith(algorithmTimePrefix));
        }

        [Test]
        public void TrimChartsKeepsDailySampleOfStatisticsSeries()
        {
            var handler = new TestableLiveTradingResultHandler();
            var utcNow = new DateTime(2020, 11, 25, 12, 0, 0, DateTimeKind.Utc);

            var benchmarkChart = new Chart(BaseResultsHandler.BenchmarkKey);
            benchmarkChart.Series.Add(BaseResultsHandler.BenchmarkKey, new Series(BaseResultsHandler.BenchmarkKey));
            handler.Charts[BaseResultsHandler.BenchmarkKey] = benchmarkChart;

            var customChart = new Chart("MyCustomChart");
            customChart.Series.Add("MyMetric", new Series("MyMetric"));
            handler.Charts["MyCustomChart"] = customChart;

            var returnSeries = handler.Charts[BaseResultsHandler.StrategyEquityKey].Series[BaseResultsHandler.ReturnKey];
            var equitySeries = handler.Charts[BaseResultsHandler.StrategyEquityKey].Series[BaseResultsHandler.EquityKey];
            var benchmarkSeries = benchmarkChart.Series[BaseResultsHandler.BenchmarkKey];
            var customSeries = customChart.Series["MyMetric"];

            // Return and Benchmark: one point per day, going beyond 2 years
            for (var i = 800; i >= 1; i--)
            {
                var t = utcNow.AddDays(-i);
                returnSeries.Values.Add(new ChartPoint(t, i));
                benchmarkSeries.Values.Add(new ChartPoint(t, i));
            }

            // Equity: several points per day for older days, with varying OHLC so the high and low come from intraday candles
            foreach (var day in new[] { 5, 4, 3 })
            {
                var date = utcNow.AddDays(-day).Date;
                equitySeries.Values.Add(new Candlestick(date.AddHours(10), 100, 105, 98, 101));
                equitySeries.Values.Add(new Candlestick(date.AddHours(14), 101, 120, 99, 102));
                equitySeries.Values.Add(new Candlestick(date.AddHours(16), 102, 106, 85, 103));
            }
            // Two recent points within the 2 day window
            equitySeries.Values.Add(new Candlestick(utcNow.AddHours(-5), 200, 210, 195, 205));
            equitySeries.Values.Add(new Candlestick(utcNow.AddHours(-1), 205, 215, 200, 211));

            // Custom chart: not a statistics series, so no daily sample
            for (var i = 5; i >= 1; i--)
            {
                customSeries.Values.Add(new ChartPoint(utcNow.AddDays(-i), i));
            }

            handler.PublicTrimCharts(utcNow);

            // Return and Benchmark keep one point per day, up to 2 years
            var dailyStatsCutoff = utcNow.AddDays(-730);
            Assert.IsTrue(returnSeries.Values.All(v => v.Time > dailyStatsCutoff));
            Assert.IsTrue(benchmarkSeries.Values.All(v => v.Time > dailyStatsCutoff));
            Assert.AreEqual(729, returnSeries.Values.Count);
            Assert.AreEqual(729, benchmarkSeries.Values.Count);

            // Equity keeps all recent points and one aggregated candlestick per day for older ones
            Assert.AreEqual(5, equitySeries.Values.Count);
            foreach (var day in new[] { 5, 4, 3 })
            {
                var date = utcNow.AddDays(-day).Date;
                var samplesForDay = equitySeries.Values.Where(v => v.Time.Date == date).Cast<Candlestick>().ToList();
                Assert.AreEqual(1, samplesForDay.Count);
                // The whole day OHLC is aggregated, not just the last candle
                var candle = samplesForDay[0];
                Assert.AreEqual(100, candle.Open);
                Assert.AreEqual(120, candle.High);
                Assert.AreEqual(85, candle.Low);
                Assert.AreEqual(103, candle.Close);
            }

            // Recent points are kept at full resolution
            var recent = equitySeries.Values.Where(v => v.Time > utcNow.AddDays(-2)).Cast<Candlestick>().ToList();
            Assert.AreEqual(2, recent.Count);
            Assert.AreEqual(205, recent[0].Close);
            Assert.AreEqual(211, recent[1].Close);

            // Custom chart keeps only the last 2 days
            var defaultCutoff = utcNow.AddDays(-2);
            Assert.IsTrue(customSeries.Values.All(v => v.Time > defaultCutoff));
            Assert.AreEqual(1, customSeries.Values.Count);

            // Trimming runs repeatedly in production, so a second pass must leave the already trimmed series unchanged
            var equitySnapshot = equitySeries.Values.Cast<Candlestick>()
                .Select(v => (v.Time, v.Open, v.High, v.Low, v.Close)).ToList();
            handler.PublicTrimCharts(utcNow);
            Assert.AreEqual(729, returnSeries.Values.Count);
            Assert.AreEqual(729, benchmarkSeries.Values.Count);
            Assert.AreEqual(1, customSeries.Values.Count);
            CollectionAssert.AreEqual(equitySnapshot, equitySeries.Values.Cast<Candlestick>()
                .Select(v => (v.Time, v.Open, v.High, v.Low, v.Close)).ToList());
        }

        [Test]
        public void HoldingsChangeForcesResultsStoreOnceSettled()
        {
            var settleDelay = TimeSpan.FromSeconds(1);
            Config.Set("holdings-changed-store-delay", settleDelay.TotalSeconds.ToStringInvariant());
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var resultHandler = new TestableForceStoreOnSettledHoldingsResultHandler();

            try
            {
                var algorithm = new AlgorithmStub(createDataManager: false);
                var dataManager = new DataManagerStub(new TestDataFeed(), algorithm);
                algorithm.SubscriptionManager.SetDataManager(dataManager);
                // live algorithms run on wall-clock time, which the order event times the monitor tracks are in sync with
                algorithm.SetDateTime(DateTime.UtcNow);
                // normally initialized by the setup handlers, required for statistics generation
                algorithm.Settings.TradingDaysPerYear = 365;
                // crypto markets are always open, so the market orders fill right away regardless of when the test runs
                var btc = algorithm.AddCrypto("BTCUSD", Resolution.Minute, Market.Coinbase);
                btc.SetFeeModel(new ConstantFeeModel(0));
                // the price time must be fresh relative to the order submission time (algorithm utc time) for the fills to happen
                btc.SetMarketPrice(new TradeBar(algorithm.UtcTime.ConvertFromUtc(btc.Exchange.TimeZone), btc.Symbol, 100, 100, 100, 100, 100));
                algorithm.PostInitialize();

                var transactionHandler = new BacktestingTransactionHandler();
                using var brokerage = new BacktestingBrokerage(algorithm);
                transactionHandler.Initialize(algorithm, brokerage, resultHandler);
                algorithm.Transactions.SetOrderProcessor(transactionHandler);

                resultHandler.Initialize(new(new LiveNodePacket(), messaging, api, transactionHandler, null));
                resultHandler.SetAlgorithm(algorithm, 100000);
                algorithm.SetLocked();

                // places an order for the given quantity, changing the holdings when it fills
                OrderTicket Trade(decimal quantity, OrderType orderType = OrderType.Market, decimal limitPrice = 0)
                {
                    // keep the algorithm clock in sync with wall-clock time like in live trading,
                    // so the order events are stamped with current times
                    algorithm.SetDateTime(DateTime.UtcNow);
                    var ticket = algorithm.Transactions.ProcessRequest(new SubmitOrderRequest(orderType, btc.Symbol.SecurityType,
                        btc.Symbol, quantity, 0, limitPrice, algorithm.UtcTime, string.Empty));
                    brokerage.Scan();
                    return ticket;
                }

                var expectedStores = 1;
                // the first update pass always stores because the scheduled store is due right away
                Assert.IsTrue(resultHandler.WaitForStore(expectedStores, TimeSpan.FromSeconds(30)), "Initial scheduled store did not happen");

                // without holdings changes, no store is forced even after the settle delay elapses
                Assert.IsFalse(resultHandler.WaitForStore(expectedStores + 1, settleDelay + TimeSpan.FromSeconds(1)), "A store happened without holdings changes");

                // a position is opened. The stopwatch is started before trading so the elapsed time
                // is measured from no later than the order fill time
                var stopwatch = Stopwatch.StartNew();
                Trade(10);

                // no store is forced before the holdings settle
                Assert.IsFalse(resultHandler.WaitForStore(expectedStores + 1, settleDelay / 2), "A store was forced before the holdings settled");
                // but once they settle, a store is forced without waiting for the scheduled one
                Assert.IsTrue(resultHandler.WaitForStore(++expectedStores, settleDelay + TimeSpan.FromSeconds(5)), "No store was forced after the opened position settled");
                Assert.GreaterOrEqual(stopwatch.Elapsed, settleDelay);

                // the position is increased
                Trade(10);
                Assert.IsTrue(resultHandler.WaitForStore(++expectedStores, settleDelay + TimeSpan.FromSeconds(5)), "No store was forced after the increased position settled");

                // the position is reduced
                Trade(-5);
                Assert.IsTrue(resultHandler.WaitForStore(++expectedStores, settleDelay + TimeSpan.FromSeconds(5)), "No store was forced after the reduced position settled");

                // order events without fills don't force stores: a limit order far from the market price
                // is submitted and then canceled without ever changing the holdings
                var ticket = Trade(1, OrderType.Limit, limitPrice: 1);
                ticket.Cancel();
                Assert.IsFalse(resultHandler.WaitForStore(expectedStores + 1, settleDelay + TimeSpan.FromSeconds(1)), "A store was forced for order events without fills");

                // the position is liquidated
                Trade(-15);
                Assert.IsTrue(resultHandler.WaitForStore(++expectedStores, settleDelay + TimeSpan.FromSeconds(5)), "No store was forced after the liquidation settled");

                // a single settled change forces a single store
                Assert.IsFalse(resultHandler.WaitForStore(expectedStores + 1, settleDelay + TimeSpan.FromSeconds(1)), "More than one store was forced for a single holdings change");
            }
            finally
            {
                resultHandler.Exit();
                Config.Reset();
            }
        }

        [Test]
        public void NotificationSendFailureIsReportedAsAlgorithmError()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var result = new LiveTradingResultHandler();
            result.Initialize(new(new LiveNodePacket(), messaging, null, new BacktestingTransactionHandler(), null));

            try
            {
                var algorithm = new AlgorithmStub();
                result.SetAlgorithm(algorithm, 10);
                algorithm.Notify.Messages.Enqueue(new FailingNotification());

                result.ProcessSynchronousEvents(true);

                Assert.IsEmpty(algorithm.Notify.Messages);
                Assert.IsEmpty(algorithm.DebugMessages);
                Assert.That(algorithm.ErrorMessages.Single(), Does.EndWith(FailingNotification.Error));
            }
            finally
            {
                result.Exit();
            }
        }

        private class FailingNotification : Notifications.Notification
        {
            public const string Error = "The notification was rejected";

            public override void Send()
            {
                throw new InvalidOperationException(Error);
            }
        }

        [Test]
        public void RuntimeStatisticRejectionWarnsOnce()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var result = new LiveTradingResultHandler();
            result.Initialize(new(new LiveNodePacket(), messaging, null, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.SetDateTime(new DateTime(2026, 1, 15, 9, 30, 0));
            result.SetAlgorithm(algorithm, 10);
            result.Messages.Clear();

            result.RuntimeStatistic("Valid", "ok");
            result.RuntimeStatistic("Encoded", "TG9yZW0gaXBzdW0gZG9sb3Igc2l0IGFtZXQ=");
            result.RuntimeStatistic("Encoded", "48656c6c6f20576f726c6421");
            for (var i = 0; i < BaseResultsHandler.MaxRuntimeStatisticsCount + 10; i++)
            {
                result.RuntimeStatistic($"Key {i}", "1");
            }

            var debugMessages = result.Messages.OfType<DebugPacket>().ToList();
            Assert.AreEqual(1, debugMessages.Count);
            Assert.That(debugMessages[0].Message, Does.Contain("Runtime statistic"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SummaryStatisticsAreLimited(bool live)
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var packet = live ? new LiveNodePacket() : (AlgorithmNodePacket)new BacktestNodePacket();
            BaseResultsHandler handler = live ? new LiveTradingResultHandler() : new BacktestingResultHandler();
            var result = (IResultHandler)handler;
            result.Initialize(new(packet, messaging, null, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.SetDateTime(new DateTime(2026, 1, 15, 9, 30, 0));
            // set before the statistics service is available
            var longText = string.Join(" ", Enumerable.Repeat("word", 100));
            algorithm.SetSummaryStatistic("Long", longText);
            result.SetAlgorithm(algorithm, 10);
            result.Messages.Clear();

            algorithm.SetSummaryStatistic(longText, 1);
            algorithm.SetSummaryStatistic("Encoded", "TG9yZW0gaXBzdW0gZG9sb3Igc2l0IGFtZXQ=");
            for (var i = 0; i < BaseResultsHandler.MaxRuntimeStatisticsCount + 10; i++)
            {
                algorithm.SetSummaryStatistic($"Key {i}", i);
            }
            // updating an existing statistic is still allowed
            algorithm.SetSummaryStatistic("Key 0", "updated");

            var expectedText = longText.Substring(0, BaseResultsHandler.MaxRuntimeStatisticLength);
            var summary = algorithm.Statistics.Summary;
            Assert.AreEqual(expectedText, summary["Long"]);
            Assert.AreEqual("1", summary[expectedText]);
            Assert.IsFalse(summary.ContainsKey("Encoded"));
            Assert.AreEqual("updated", summary["Key 0"]);
            Assert.AreEqual(BaseResultsHandler.MaxRuntimeStatisticsCount - 2, summary.Keys.Count(key => key.StartsWith("Key ", StringComparison.Ordinal)));

            var debugMessages = result.Messages.OfType<DebugPacket>().ToList();
            Assert.AreEqual(1, debugMessages.Count);
            Assert.That(debugMessages[0].Message, Does.Contain("Summary statistic"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChartTextIsLimited(bool live)
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var packet = live ? new LiveNodePacket() : (AlgorithmNodePacket)new BacktestNodePacket();
            BaseResultsHandler handler = live ? new LiveTradingResultHandler() : new BacktestingResultHandler();
            var result = (IResultHandler)handler;
            result.Initialize(new(packet, messaging, api, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.SetFinishedWarmingUp();
            algorithm.SetDateTime(new DateTime(2026, 1, 15, 15, 0, 0));
            result.SetAlgorithm(algorithm, 10);

            var longText = new string('a', BaseResultsHandler.MaxChartTextLength + 1);
            var expectedText = longText.Substring(0, BaseResultsHandler.MaxChartTextLength);
            var series = new Series(longText, SeriesType.Scatter, longText) { IndexName = longText, Tooltip = longText };
            var chart = new Chart(longText);
            chart.AddSeries(series);
            algorithm.AddChart(chart);

            // the points keep going to the same chart and series
            for (var i = 0; i < 2; i++)
            {
                series.AddPoint(new ScatterChartPoint(algorithm.UtcTime.AddMinutes(i), i, longText));
                result.ProcessSynchronousEvents(true);
            }
            algorithm.Plot("Chart", "Series", 1);
            result.ProcessSynchronousEvents(true);

            Assert.IsFalse(handler.Charts.ContainsKey(longText));
            Assert.AreEqual(expectedText, handler.Charts[expectedText].Name);

            var storedSeries = handler.Charts[expectedText].Series.Single();
            Assert.AreEqual(expectedText, storedSeries.Key);
            Assert.AreEqual(expectedText, storedSeries.Value.Name);
            Assert.AreEqual(expectedText, storedSeries.Value.Unit);
            Assert.AreEqual(expectedText, storedSeries.Value.IndexName);
            Assert.AreEqual(expectedText, storedSeries.Value.Tooltip);
            CollectionAssert.AreEqual(new[] { expectedText, expectedText }, storedSeries.Value.GetValues<ScatterChartPoint>().Select(point => point.Tooltip));

            Assert.AreEqual(1, handler.Charts["Chart"].Series["Series"].Values.Count);
        }

        [Test]
        public void StoredResultsCarryServerStatistics()
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var deployId = "TestDeployId";
            var resultHandler = new TestableStoredResultsHandler();
            resultHandler.Initialize(new(new LiveNodePacket { DeployId = deployId }, messaging, api, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.SetFinishedWarmingUp();
            resultHandler.SetAlgorithm(algorithm, 100000);

            // the final result is stored on exit
            resultHandler.Exit();

            // the status file and the minute resolution results are the ones the API reads the statistics from
            foreach (var name in new[] { $"{deployId}.json", $"{deployId}-{DateTime.UtcNow:yyyy-MM-dd}_minute.json" })
            {
                var stored = resultHandler.StoredResults.Where(pair => pair.Key.EndsWith(name, StringComparison.InvariantCulture)).ToList();
                Assert.IsNotEmpty(stored, $"No result was stored for '{name}'");

                foreach (var result in stored)
                {
                    Assert.IsNotNull(result.Value.ServerStatistics, $"'{result.Key}' is missing the server statistics");
                    Assert.IsTrue(result.Value.ServerStatistics.ContainsKey("Hostname"));
                }
            }
        }

        [Test]
        public void StoredResultsCarryAlgorithmConfigurationFromTheStart()
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var deployId = "TestDeployId";
            var job = new LiveNodePacket { DeployId = deployId };
            var resultHandler = new TestableStoredResultsHandler();

            try
            {
                var algorithm = new AlgorithmStub();
                algorithm.SetDateTime(DateTime.UtcNow);
                // normally initialized by the setup handlers, required for statistics generation
                algorithm.Settings.TradingDaysPerYear = 365;
                algorithm.SetParameters(new Dictionary<string, string> { { "ema-fast", "10" } });
                algorithm.PostInitialize();

                var transactionHandler = new BacktestingTransactionHandler();
                using var brokerage = new BacktestingBrokerage(algorithm);
                transactionHandler.Initialize(algorithm, brokerage, resultHandler);
                algorithm.Transactions.SetOrderProcessor(transactionHandler);

                resultHandler.Initialize(new(job, messaging, api, transactionHandler, null));
                // the engine shares the view right after creating the algorithm
                algorithm.SetDeploymentDetails(resultHandler.DeploymentDetails);
                // e.g. the brokerage or data queue handler, which are created before the algorithm is set
                resultHandler.AddDeploymentDetail("some-key", "some value");
                resultHandler.SetAlgorithm(algorithm, 100000);
                algorithm.SetLocked();

                var expectedDeploymentDetails = new Dictionary<string, string> { { "some-key", "some value" } };
                CollectionAssert.AreEquivalent(expectedDeploymentDetails, algorithm.DeploymentDetails);

                // the first update pass stores the status file and the complete results right away, no final result required
                var expected = new[] { $"{deployId}.json", $"{deployId}-{DateTime.UtcNow:yyyy-MM-dd}_minute.json" };
                Assert.IsTrue(resultHandler.WaitForStoredResults(expected, TimeSpan.FromSeconds(30)), "Initial store did not happen");

                foreach (var name in expected)
                {
                    foreach (var result in resultHandler.GetStoredResults(name))
                    {
                        Assert.IsNotNull(result.AlgorithmConfiguration, $"'{name}' is missing the algorithm configuration");
                        CollectionAssert.AreEquivalent(expectedDeploymentDetails, result.AlgorithmConfiguration.DeploymentDetails);
                        Assert.AreEqual("10", result.AlgorithmConfiguration.Parameters["ema-fast"]);
                    }
                }
            }
            finally
            {
                resultHandler.Exit();
            }
        }

        [Test]
        public void DeploymentDetailsAreSharedWithTheAlgorithmAndTheResults()
        {
            using var api = new Api.Api();
            using var messaging = new QuantConnect.Messaging.Messaging();
            var deployId = "TestDeployId";
            var resultHandler = new TestableStoredResultsHandler();
            resultHandler.Initialize(new(new LiveNodePacket { DeployId = deployId }, messaging, api, new BacktestingTransactionHandler(), null));

            var algorithm = new AlgorithmStub();
            algorithm.SetFinishedWarmingUp();
            Assert.IsEmpty(algorithm.DeploymentDetails);
            Assert.IsEmpty(resultHandler.DeploymentDetails);

            // the engine shares the view right after creating the algorithm, so it's available during initialization
            algorithm.SetDeploymentDetails(resultHandler.DeploymentDetails);
            resultHandler.AddDeploymentDetail("account", "123");
            Assert.AreEqual("123", algorithm.DeploymentDetails["account"]);
            Assert.AreEqual("123", resultHandler.DeploymentDetails["account"]);

            resultHandler.SetAlgorithm(algorithm, 100000);
            Assert.AreSame(resultHandler.DeploymentDetails, algorithm.DeploymentDetails);

            // it's only set once by the engine: the same instance is fine, a different one is not
            Assert.DoesNotThrow(() => algorithm.SetDeploymentDetails(resultHandler.DeploymentDetails));
            Assert.Throws<InvalidOperationException>(() => algorithm.SetDeploymentDetails(new ReadOnlyExtendedDictionary<string, string>()));
            Assert.AreSame(resultHandler.DeploymentDetails, algorithm.DeploymentDetails);

            resultHandler.AddDeploymentDetail("environment", "paper");
            Assert.AreEqual("paper", algorithm.DeploymentDetails["environment"]);

            // entries are updated in place, empty keys are ignored and null values are stored as empty
            resultHandler.AddDeploymentDetail("account", "456");
            resultHandler.AddDeploymentDetail("", "ignored");
            resultHandler.AddDeploymentDetail(null, "ignored");
            resultHandler.AddDeploymentDetail("empty", null);
            CollectionAssert.AreEquivalent(new Dictionary<string, string> { { "account", "456" }, { "environment", "paper" }, { "empty", "" } }, algorithm.DeploymentDetails);

            // read only for the algorithm
            Assert.Throws<InvalidOperationException>(() => algorithm.DeploymentDetails.Add("new-key", "new value"));
            Assert.Throws<InvalidOperationException>(() => algorithm.DeploymentDetails.Remove("account"));
            Assert.Throws<InvalidOperationException>(() => algorithm.DeploymentDetails["account"] = "new value");

            // the final result is stored on exit
            resultHandler.Exit();
            var stored = resultHandler.GetStoredResults($"{deployId}.json");
            Assert.IsNotEmpty(stored);
            foreach (var result in stored)
            {
                CollectionAssert.AreEquivalent(algorithm.DeploymentDetails, result.AlgorithmConfiguration.DeploymentDetails);
            }
        }

        private class TestableStoredResultsHandler : LiveTradingResultHandler
        {
            public List<KeyValuePair<string, Result>> StoredResults { get; } = new();

            // speed up the update loop
            protected override TimeSpan MainUpdateInterval => TimeSpan.FromMilliseconds(100);

            public override void SaveResults(string name, Result result)
            {
                lock (StoredResults)
                {
                    StoredResults.Add(new(name, result));
                }
            }

            public List<Result> GetStoredResults(string name)
            {
                lock (StoredResults)
                {
                    return StoredResults.Where(pair => pair.Key.EndsWith(name, StringComparison.InvariantCulture)).Select(pair => pair.Value).ToList();
                }
            }

            public bool WaitForStoredResults(IEnumerable<string> names, TimeSpan timeout)
            {
                var start = DateTime.UtcNow;
                while (DateTime.UtcNow - start < timeout)
                {
                    if (names.All(name => GetStoredResults(name).Count > 0))
                    {
                        return true;
                    }
                    Thread.Sleep(50);
                }
                return names.All(name => GetStoredResults(name).Count > 0);
            }

            public override string SaveLogs(string id, List<LogEntry> logs)
            {
                return string.Empty;
            }
        }

        private class TestableLiveTradingResultHandler : LiveTradingResultHandler
        {
            public decimal ExposedStartingPortfolioValue => StartingPortfolioValue;

            public decimal ExposedDailyPortfolioValue => DailyPortfolioValue;

            public decimal ExposedCumulativeMaxPortfolioValue => CumulativeMaxPortfolioValue;

            public void PublicTrimCharts(DateTime utcNow) => TrimCharts(utcNow);
        }

        private class TestableForceStoreOnSettledHoldingsResultHandler : LiveTradingResultHandler
        {
            private int _storeCount;

            // speed up the update loop so the test can use short settle delays
            protected override TimeSpan MainUpdateInterval => TimeSpan.FromMilliseconds(100);

            public TestableForceStoreOnSettledHoldingsResultHandler()
            {
                // keep the scheduled store out of the way so only forced stores happen after the initial one
                ChartUpdateInterval = TimeSpan.FromMinutes(10);
            }

            public bool WaitForStore(int count, TimeSpan timeout)
            {
                var start = DateTime.UtcNow;
                while (DateTime.UtcNow - start < timeout)
                {
                    if (Interlocked.CompareExchange(ref _storeCount, 0, 0) >= count)
                    {
                        return true;
                    }
                    Thread.Sleep(50);
                }
                return Interlocked.CompareExchange(ref _storeCount, 0, 0) >= count;
            }

            protected override void StoreResult(Packet packet)
            {
                Interlocked.Increment(ref _storeCount);
            }

            public override string SaveLogs(string id, List<LogEntry> logs)
            {
                return string.Empty;
            }
        }

        [Test]
        public void RepeatedExitWithStalledWorkerHoldingPortfolioLockFlushesLogsWithoutHanging()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var transactionHandler = new BacktestingTransactionHandler();
            var resultHandler = new TestableStalledExitResultHandler();
            resultHandler.Initialize(new(new LiveNodePacket(), messaging, null, transactionHandler, null));

            var algorithm = new AlgorithmStub();
            var utcNow = new DateTime(2025, 1, 2, 15, 0, 0);
            algorithm.SetDateTime(utcNow);
            algorithm.SetLiveMode(true);
            var cfd = algorithm.AddCfd("SPX500USD", Resolution.Minute, Market.Oanda);
            cfd.SetMarketPrice(new Tick(utcNow, cfd.Symbol, 110m, 110m, 110m));
            cfd.Holdings.SetHoldings(100m, 1m);
            algorithm.Portfolio.InvalidateTotalPortfolioValue();

            resultHandler.SetAlgorithm(algorithm, 100000m);

            using var workerHoldingMonitor = new ManualResetEventSlim(false);
            using var releaseWorker = new ManualResetEventSlim(false);

            cfd.PortfolioModel = new BlockingPortfolioModel(workerHoldingMonitor, releaseWorker);

            var stalledWorker = new Thread(() =>
            {
                algorithm.Portfolio.ProcessFills(new List<OrderEvent>
                {
                    new(1, cfd.Symbol, utcNow, OrderStatus.Filled, OrderDirection.Buy, 100m, 0m, OrderFee.Zero)
                });
            })
            {
                IsBackground = true
            };

            try
            {
                stalledWorker.Start();
                Assert.IsTrue(workerHoldingMonitor.Wait(TimeSpan.FromSeconds(5)), "Worker did not acquire portfolio lock");

                algorithm.Log("buffered algorithm log");
                resultHandler.LogMessage("runtime timeout");
                resultHandler.SkipFinalResultOnExit = true;

                // Simulate Engine.Run calling Exit() normally and again in finally while the worker still holds the monitor
                var exitCompleted = System.Threading.Tasks.Task.Run(() =>
                {
                    resultHandler.Exit();
                    resultHandler.Exit();
                }).Wait(TimeSpan.FromSeconds(5));

                Assert.IsTrue(exitCompleted, "Repeated LiveTradingResultHandler.Exit() hung while worker held portfolio lock");
                Assert.AreEqual(0, resultHandler.ProcessSynchronousEventsCount);
                Assert.AreEqual(0, resultHandler.StoreResultCount);
                Assert.IsFalse(resultHandler.IsActive);
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("buffered algorithm log")));
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("runtime timeout")));
            }
            finally
            {
                releaseWorker.Set();
                stalledWorker.Join(TimeSpan.FromSeconds(5));
                transactionHandler.Exit();
            }
        }

        [Test]
        public void NormalExitWithoutStalledWorkerPreservesFinalSamplingAndResult()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var transactionHandler = new BacktestingTransactionHandler();
            var resultHandler = new TestableStalledExitResultHandler();
            resultHandler.Initialize(new(new LiveNodePacket(), messaging, null, transactionHandler, null));

            var algorithm = new AlgorithmStub();
            algorithm.SetDateTime(new DateTime(2025, 1, 2, 15, 0, 0));
            algorithm.AddEquity("SPY");
            resultHandler.SetAlgorithm(algorithm, 100000m);

            resultHandler.LogMessage("normal shutdown");
            resultHandler.Exit();
            resultHandler.Exit();

            Assert.AreEqual(1, resultHandler.ProcessSynchronousEventsCount);
            Assert.AreEqual(1, resultHandler.StoreResultCount);
            Assert.IsFalse(resultHandler.IsActive);
            Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("normal shutdown")));

            transactionHandler.Exit();
        }

        [TestCase(true, true, false, false, true)]
        [TestCase(true, false, true, false, true)]
        [TestCase(true, false, false, true, true)]
        [TestCase(true, false, false, false, false)]
        [TestCase(false, true, true, true, false)]
        public void EngineFlagsStalledWorkersInLiveModeOnly(
            bool liveMode,
            bool realTimeActive,
            bool workerThreadAlive,
            bool algorithmLoopRunning,
            bool expectedFlagged)
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            var resultHandler = new TestableStalledExitResultHandler();
            var realTimeHandler = new StubRealTimeHandler(realTimeActive);
            var systemHandlers = new LeanEngineSystemHandlers(
                Mock.Of<IJobQueueHandler>(),
                Mock.Of<IApi>(),
                messaging,
                Mock.Of<ILeanManager>());
            var algorithmHandlers = new LeanEngineAlgorithmHandlers(
                resultHandler,
                Mock.Of<ISetupHandler>(),
                Mock.Of<IDataFeed>(),
                Mock.Of<ITransactionHandler>(),
                realTimeHandler,
                Mock.Of<IMapFileProvider>(),
                Mock.Of<IFactorFileProvider>(),
                Mock.Of<IDataProvider>(),
                Mock.Of<IObjectStore>(),
                Mock.Of<IDataPermissionManager>(),
                liveMode);

            var engine = new QuantConnect.Lean.Engine.Engine(systemHandlers, algorithmHandlers, liveMode);

            using var workerStarted = new ManualResetEventSlim(false);
            using var releaseWorker = new ManualResetEventSlim(false);
            StubWorkerThread workerThread = null;

            try
            {
                if (workerThreadAlive)
                {
                    workerThread = new StubWorkerThread();
                    workerThread.Add(() =>
                    {
                        workerStarted.Set();
                        releaseWorker.Wait(TimeSpan.FromSeconds(10));
                    });
                    Assert.IsTrue(workerStarted.Wait(TimeSpan.FromSeconds(5)));
                    workerThread.Dispose();
                    Assert.IsTrue(workerThread.IsAlive);
                }
                else if (!algorithmLoopRunning)
                {
                    workerThread = new StubWorkerThread();
                    workerThread.Dispose();
                    Assert.IsFalse(workerThread.IsAlive);
                }

                var flagged = engine.FlagStalledWorkersIfActive(workerThread, algorithmLoopRunning);

                Assert.AreEqual(expectedFlagged, flagged);
                Assert.AreEqual(expectedFlagged, engine.HasStalledWorker);
                Assert.AreEqual(expectedFlagged, resultHandler.SkipFinalResultOnExit);
            }
            finally
            {
                releaseWorker.Set();
                workerThread?.Dispose();
            }
        }

        [Test]
        public void TimedOutSetupInitializationTaskFlagsStalledWorkerAndAvoidsExitHang()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            using var feeModelEntered = new ManualResetEventSlim(false);
            using var releaseFeeModel = new ManualResetEventSlim(false);

            var utcNow = new DateTime(2025, 1, 2, 15, 0, 0);
            var blockingAlgorithm = new SetupBlockingAlgorithm(utcNow, new UninterruptibleBlockingFeeModel(feeModelEntered, releaseFeeModel));
            var setupHandler = new BrokerageSetupHandler
            {
                InitializationTimeout = TimeSpan.FromMilliseconds(200)
            };
            var resultHandler = new TestableStalledExitResultHandler();
            var transactionHandler = new BacktestingTransactionHandler();
            var realTimeHandler = new StubRealTimeHandler(isActive: false);
            var liveJob = new LiveNodePacket { Brokerage = "PaperBrokerage", Controls = new Controls { RamAllocation = 1024 } };
            resultHandler.Initialize(new(liveJob, messaging, null, transactionHandler, null));
            resultHandler.SetAlgorithm(blockingAlgorithm, 100000m);

            var brokerage = setupHandler.CreateBrokerage(liveJob, blockingAlgorithm, out _);
            var systemHandlers = new LeanEngineSystemHandlers(
                Mock.Of<IJobQueueHandler>(),
                Mock.Of<IApi>(),
                messaging,
                Mock.Of<ILeanManager>());
            var algorithmHandlers = new LeanEngineAlgorithmHandlers(
                resultHandler,
                setupHandler,
                Mock.Of<IDataFeed>(),
                transactionHandler,
                realTimeHandler,
                Mock.Of<IMapFileProvider>(),
                Mock.Of<IFactorFileProvider>(),
                Mock.Of<IDataProvider>(),
                Mock.Of<IObjectStore>(),
                Mock.Of<IDataPermissionManager>(),
                liveMode: true);
            var engine = new QuantConnect.Lean.Engine.Engine(systemHandlers, algorithmHandlers, liveMode: true);

            using var disposedWorker = new StubWorkerThread();
            disposedWorker.Dispose();
            Assert.IsFalse(disposedWorker.IsAlive);

            try
            {
                var setupResult = setupHandler.Setup(new SetupHandlerParameters(
                    blockingAlgorithm.DataManager.UniverseSelection, blockingAlgorithm, brokerage, liveJob, resultHandler, transactionHandler,
                    realTimeHandler, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));

                Assert.IsFalse(setupResult);
                Assert.IsTrue(feeModelEntered.Wait(TimeSpan.FromSeconds(5)), "Setup task did not enter blocking fee model");
                Assert.IsTrue(setupHandler.HasActiveWork);

                Assert.IsTrue(engine.FlagStalledWorkersIfActive(disposedWorker, algorithmLoopRunning: false));
                Assert.IsTrue(engine.HasStalledWorker);
                Assert.IsTrue(resultHandler.SkipFinalResultOnExit);

                blockingAlgorithm.Log("buffered setup timeout log");
                resultHandler.LogMessage("setup timed out");

                var exitCompleted = System.Threading.Tasks.Task.Run(() =>
                {
                    resultHandler.Exit();
                    resultHandler.Exit();
                }).Wait(TimeSpan.FromSeconds(5));

                Assert.IsTrue(exitCompleted, "LiveTradingResultHandler.Exit() hung while timed-out setup task held portfolio lock");
                Assert.AreEqual(0, resultHandler.ProcessSynchronousEventsCount);
                Assert.AreEqual(0, resultHandler.StoreResultCount);
                Assert.IsFalse(resultHandler.IsActive);
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("buffered setup timeout log")));
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("setup timed out")));
            }
            finally
            {
                releaseFeeModel.Set();
                SpinWait.SpinUntil(() => !setupHandler.HasActiveWork, TimeSpan.FromSeconds(5));
                brokerage?.Dispose();
                setupHandler.Dispose();
                transactionHandler.Exit();
            }

            Assert.IsFalse(setupHandler.HasActiveWork);

            // Clean setup stop must NOT skip final results
            var cleanResultHandler = new TestableStalledExitResultHandler();
            var cleanSetupHandler = new BrokerageSetupHandler();
            var cleanTransactionHandler = new BacktestingTransactionHandler();
            var cleanAlgorithm = new SetupBlockingAlgorithm(utcNow, new ConstantFeeModel(0m));
            cleanResultHandler.Initialize(new(liveJob, messaging, null, cleanTransactionHandler, null));
            cleanResultHandler.SetAlgorithm(cleanAlgorithm, 100000m);

            var cleanBrokerage = cleanSetupHandler.CreateBrokerage(liveJob, cleanAlgorithm, out _);
            try
            {
                var cleanHandlers = new LeanEngineAlgorithmHandlers(
                    cleanResultHandler,
                    cleanSetupHandler,
                    Mock.Of<IDataFeed>(),
                    cleanTransactionHandler,
                    new StubRealTimeHandler(isActive: false),
                    Mock.Of<IMapFileProvider>(),
                    Mock.Of<IFactorFileProvider>(),
                    Mock.Of<IDataProvider>(),
                    Mock.Of<IObjectStore>(),
                    Mock.Of<IDataPermissionManager>(),
                    liveMode: true);
                var cleanEngine = new QuantConnect.Lean.Engine.Engine(systemHandlers, cleanHandlers, liveMode: true);

                var cleanSetupResult = cleanSetupHandler.Setup(new SetupHandlerParameters(
                    cleanAlgorithm.DataManager.UniverseSelection, cleanAlgorithm, cleanBrokerage, liveJob, cleanResultHandler, cleanTransactionHandler,
                    new StubRealTimeHandler(isActive: false), TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));
                Assert.IsTrue(cleanSetupResult, string.Join("; ", cleanSetupHandler.Errors));
                Assert.IsFalse(cleanSetupHandler.HasActiveWork);
                Assert.IsFalse(cleanEngine.FlagStalledWorkersIfActive(disposedWorker, algorithmLoopRunning: false));
                Assert.IsFalse(cleanResultHandler.SkipFinalResultOnExit);

                cleanResultHandler.Exit();
                Assert.AreEqual(1, cleanResultHandler.ProcessSynchronousEventsCount);
                Assert.AreEqual(1, cleanResultHandler.StoreResultCount);
            }
            finally
            {
                cleanBrokerage?.Dispose();
                cleanSetupHandler.Dispose();
                cleanTransactionHandler.Exit();
            }
        }

        [Test]
        public void OrderRequestProcessingPoolWorkerSurvivingInterruptFlagsStalledWorkerAndAvoidsExitHang()
        {
            using var messaging = new QuantConnect.Messaging.Messaging();
            using var feeModelEntered = new ManualResetEventSlim(false);
            using var releaseFeeModel = new ManualResetEventSlim(false);

            var utcNow = new DateTime(2025, 1, 2, 15, 0, 0);
            var algorithm = new AlgorithmStub();
            algorithm.SetDateTime(utcNow);
            algorithm.SetLiveMode(true);
            var cfd = algorithm.AddCfd("SPX500USD", Resolution.Minute, Market.Oanda);
            cfd.SetMarketPrice(new Tick(utcNow, cfd.Symbol, 110m, 110m, 110m));
            cfd.Holdings.SetHoldings(100m, 1m);
            cfd.SetFeeModel(new UninterruptibleBlockingFeeModel(feeModelEntered, releaseFeeModel));
            algorithm.Portfolio.InvalidateTotalPortfolioValue();

            var resultHandler = new TestableStalledExitResultHandler();
            var transactionHandler = new MarginReadingBrokerageTransactionHandler(algorithm);
            var realTimeHandler = new StubRealTimeHandler(isActive: false);
            var liveJob = new LiveNodePacket();
            resultHandler.Initialize(new(liveJob, messaging, null, transactionHandler, null));
            resultHandler.SetAlgorithm(algorithm, 100000m);

            using var brokerage = new BacktestingBrokerage(algorithm);
            transactionHandler.Initialize(algorithm, brokerage, resultHandler);
            transactionHandler.ProcessingPool.ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            transactionHandler.ProcessingPool.InterruptTimeout = TimeSpan.FromMilliseconds(100);

            var systemHandlers = new LeanEngineSystemHandlers(
                Mock.Of<IJobQueueHandler>(),
                Mock.Of<IApi>(),
                messaging,
                Mock.Of<ILeanManager>());
            var algorithmHandlers = new LeanEngineAlgorithmHandlers(
                resultHandler,
                Mock.Of<ISetupHandler>(),
                Mock.Of<IDataFeed>(),
                transactionHandler,
                realTimeHandler,
                Mock.Of<IMapFileProvider>(),
                Mock.Of<IFactorFileProvider>(),
                Mock.Of<IDataProvider>(),
                Mock.Of<IObjectStore>(),
                Mock.Of<IDataPermissionManager>(),
                liveMode: true);
            var engine = new QuantConnect.Lean.Engine.Engine(systemHandlers, algorithmHandlers, liveMode: true);

            using var disposedWorker = new StubWorkerThread();
            disposedWorker.Dispose();
            Assert.IsFalse(disposedWorker.IsAlive);

            try
            {
                var orderRequest = new SubmitOrderRequest(OrderType.Market, cfd.Symbol.SecurityType, cfd.Symbol, 1m, 0m, 0m, utcNow, string.Empty);
                orderRequest.SetOrderId(1);
                var order = Order.CreateOrder(orderRequest);
                transactionHandler.ProcessingPool.Dispatch(orderRequest, order);

                Assert.IsTrue(feeModelEntered.Wait(TimeSpan.FromSeconds(5)), "Transaction worker did not enter MarginRemaining fee model");

                // Pool shuts down past ShutdownTimeout + InterruptTimeout and marks IsActive = false even though the worker survived
                transactionHandler.Exit();
                Assert.IsFalse(transactionHandler.IsActive);
                Assert.IsTrue(transactionHandler.HasAliveWorkers);

                Assert.IsTrue(engine.FlagStalledWorkersIfActive(disposedWorker, algorithmLoopRunning: false));
                Assert.IsTrue(engine.HasStalledWorker);
                Assert.IsTrue(resultHandler.SkipFinalResultOnExit);

                algorithm.Log("buffered transaction timeout log");
                resultHandler.LogMessage("transaction worker survived interrupt");

                var exitCompleted = System.Threading.Tasks.Task.Run(() =>
                {
                    resultHandler.Exit();
                    resultHandler.Exit();
                }).Wait(TimeSpan.FromSeconds(5));

                Assert.IsTrue(exitCompleted, "LiveTradingResultHandler.Exit() hung while surviving transaction worker held portfolio lock");
                Assert.AreEqual(0, resultHandler.ProcessSynchronousEventsCount);
                Assert.AreEqual(0, resultHandler.StoreResultCount);
                Assert.IsFalse(resultHandler.IsActive);
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("buffered transaction timeout log")));
                Assert.IsTrue(resultHandler.SavedLogs.Any(line => line.Contains("transaction worker survived interrupt")));
            }
            finally
            {
                releaseFeeModel.Set();
                SpinWait.SpinUntil(() => !transactionHandler.HasAliveWorkers, TimeSpan.FromSeconds(5));
            }

            Assert.IsFalse(transactionHandler.HasAliveWorkers);

            // Clean transaction pool stop must NOT skip final results
            var cleanResultHandler = new TestableStalledExitResultHandler();
            var cleanTransactionHandler = new MarginReadingBrokerageTransactionHandler(algorithm);
            cleanResultHandler.Initialize(new(liveJob, messaging, null, cleanTransactionHandler, null));
            cleanResultHandler.SetAlgorithm(algorithm, 100000m);
            cleanTransactionHandler.Initialize(algorithm, brokerage, cleanResultHandler);
            cleanTransactionHandler.Exit();

            var cleanHandlers = new LeanEngineAlgorithmHandlers(
                cleanResultHandler,
                Mock.Of<ISetupHandler>(),
                Mock.Of<IDataFeed>(),
                cleanTransactionHandler,
                new StubRealTimeHandler(isActive: false),
                Mock.Of<IMapFileProvider>(),
                Mock.Of<IFactorFileProvider>(),
                Mock.Of<IDataProvider>(),
                Mock.Of<IObjectStore>(),
                Mock.Of<IDataPermissionManager>(),
                liveMode: true);
            var cleanEngine = new QuantConnect.Lean.Engine.Engine(systemHandlers, cleanHandlers, liveMode: true);

            Assert.IsFalse(cleanTransactionHandler.HasAliveWorkers);
            Assert.IsFalse(cleanEngine.FlagStalledWorkersIfActive(disposedWorker, algorithmLoopRunning: false));
            Assert.IsFalse(cleanResultHandler.SkipFinalResultOnExit);

            cleanResultHandler.Exit();
            Assert.AreEqual(1, cleanResultHandler.ProcessSynchronousEventsCount);
            Assert.AreEqual(1, cleanResultHandler.StoreResultCount);
        }

        [TestCase(false, 0)]
        [TestCase(true, 1)]
        public void ProgramExitTerminatesWithinTimeoutWhenStalledWorkerHoldsGil(bool hasStalledWorkerFlag, int exitCode)
        {
            var timeout = hasStalledWorkerFlag ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(20);
            var (stdout, stderr) = IsolatedTestRunner.RunInChildProcess(
                "launcher-exit-stalled-gil",
                timeout,
                expectedExitCode: exitCode,
                hasStalledWorkerFlag.ToString(),
                exitCode.ToStringInvariant());

            StringAssert.DoesNotContain("PYTHON_SHUTDOWN_HANDLER_CALLED", stdout);
            StringAssert.DoesNotContain("PYTHON_SHUTDOWN_HANDLER_CALLED", stderr);
        }

        internal static void RunProgramExitStalledGilChild(bool hasStalledWorkerFlag, int exitCode)
        {
            PythonInitializer.Initialize();

            PythonEngine.AddShutdownHandler(() =>
            {
                Console.Error.WriteLine("PYTHON_SHUTDOWN_HANDLER_CALLED");
            });

            using var workerEnteredGil = new ManualResetEventSlim(false);
            WorkerThread.Instance.Add(() =>
            {
                using (Py.GIL())
                {
                    workerEnteredGil.Set();
                    Thread.Sleep(Timeout.Infinite);
                }
            });

            Assert.IsTrue(workerEnteredGil.Wait(TimeSpan.FromSeconds(5)), "WorkerThread did not acquire GIL");
            WorkerThread.Instance.Dispose();
            Assert.IsTrue(WorkerThread.Instance.IsAlive);

            QuantConnect.Lean.Launcher.Program.HasStalledWorker = hasStalledWorkerFlag;
            QuantConnect.Lean.Launcher.Program.Exit(exitCode);
        }

        private sealed class SetupBlockingAlgorithm : AlgorithmStub
        {
            private readonly DateTime _utcNow;
            private readonly IFeeModel _feeModel;

            public SetupBlockingAlgorithm(DateTime utcNow, IFeeModel feeModel)
                : base(createDataManager: false)
            {
                _utcNow = utcNow;
                _feeModel = feeModel;
                DataManager = new DataManagerStub(new TestDataFeed(), this);
                SubscriptionManager.SetDataManager(DataManager);
            }

            public override void Initialize()
            {
                SetDateTime(_utcNow);
                var cfd = AddCfd("SPX500USD", Resolution.Minute, Market.Oanda);
                cfd.SetMarketPrice(new Tick(_utcNow, cfd.Symbol, 110m, 110m, 110m));
                cfd.Holdings.SetHoldings(100m, 1m);
                cfd.SetFeeModel(_feeModel);
                Portfolio.InvalidateTotalPortfolioValue();
                _ = Portfolio.TotalPortfolioValue;
            }
        }

        private sealed class UninterruptibleBlockingFeeModel : FeeModel
        {
            private readonly ManualResetEventSlim _entered;
            private readonly ManualResetEventSlim _release;

            public UninterruptibleBlockingFeeModel(ManualResetEventSlim entered, ManualResetEventSlim release)
            {
                _entered = entered;
                _release = release;
            }

            public override OrderFee GetOrderFee(OrderFeeParameters parameters)
            {
                _entered.Set();
                while (!_release.IsSet)
                {
                    try
                    {
                        _release.Wait(TimeSpan.FromSeconds(10));
                    }
                    catch (ThreadInterruptedException)
                    {
                        // Simulate a worker that survives interruption (for example blocked in native code)
                    }
                }
                return OrderFee.Zero;
            }
        }

        private sealed class MarginReadingBrokerageTransactionHandler : BrokerageTransactionHandler
        {
            private readonly IAlgorithm _algorithm;

            public MarginReadingBrokerageTransactionHandler(IAlgorithm algorithm)
            {
                _algorithm = algorithm;
            }

            protected override bool SynchronousProcessing => false;

            protected override bool ConcurrencyEnabled => false;

            public override void HandleOrderRequest(OrderRequest request)
            {
                _ = _algorithm.Portfolio.MarginRemaining;
            }
        }

        private sealed class BlockingPortfolioModel : SecurityPortfolioModel
        {
            private readonly ManualResetEventSlim _entered;
            private readonly ManualResetEventSlim _release;

            public BlockingPortfolioModel(ManualResetEventSlim entered, ManualResetEventSlim release)
            {
                _entered = entered;
                _release = release;
            }

            public override void ProcessFill(SecurityPortfolioManager portfolio, Security security, OrderEvent fill)
            {
                _entered.Set();
                _release.Wait(TimeSpan.FromSeconds(10));
            }
        }

        private sealed class TestableStalledExitResultHandler : LiveTradingResultHandler
        {
            private int _processSynchronousEventsCount;
            private int _storeResultCount;
            private readonly List<string> _savedLogs = new();

            public int ProcessSynchronousEventsCount => Volatile.Read(ref _processSynchronousEventsCount);
            public int StoreResultCount => Volatile.Read(ref _storeResultCount);
            public IReadOnlyList<string> SavedLogs => _savedLogs;

            internal override TimeSpan StalledWorkerExitTimeout => TimeSpan.FromMilliseconds(300);

            public override void ProcessSynchronousEvents(bool forceProcess = false)
            {
                Interlocked.Increment(ref _processSynchronousEventsCount);
                base.ProcessSynchronousEvents(forceProcess);
            }

            protected override void StoreResult(Packet packet)
            {
                Interlocked.Increment(ref _storeResultCount);
            }

            public override string SaveLogs(string id, List<LogEntry> logs)
            {
                lock (_savedLogs)
                {
                    _savedLogs.AddRange(logs.Select(entry => entry.Message));
                }
                return string.Empty;
            }
        }

        private sealed class StubRealTimeHandler : BacktestingRealTimeHandler
        {
            public StubRealTimeHandler(bool isActive)
            {
                IsActive = isActive;
            }
        }

        private sealed class StubWorkerThread : WorkerThread
        {
        }

        private class TestDataFeed : IDataFeed
        {
            public bool IsActive { get; }

            public void Initialize(
                IAlgorithm algorithm,
                AlgorithmNodePacket job,
                IResultHandler resultHandler,
                IMapFileProvider mapFileProvider,
                IFactorFileProvider factorFileProvider,
                IDataProvider dataProvider,
                IDataFeedSubscriptionManager subscriptionManager,
                IDataFeedTimeProvider dataFeedTimeProvider,
                IDataChannelProvider dataChannelProvider
                )
            {
            }
            public Subscription CreateSubscription(SubscriptionRequest request)
            {
                return null;
            }
            public void RemoveSubscription(Subscription subscription)
            {
            }
            public void Exit()
            {
            }
        }
    }
}
