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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Moq;
using NUnit.Framework;
using Newtonsoft.Json;
using QuantConnect.Algorithm;
using QuantConnect.Brokerages;
using QuantConnect.Brokerages.Paper;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Lean.Engine.RealTime;
using QuantConnect.Lean.Engine.Results;
using QuantConnect.Lean.Engine.Setup;
using QuantConnect.Lean.Engine.TransactionHandlers;
using QuantConnect.Orders;
using QuantConnect.Packets;
using QuantConnect.Securities;
using QuantConnect.Securities.Option.StrategyMatcher;
using QuantConnect.Securities.Option;
using QuantConnect.Tests.Engine.DataFeeds;
using QuantConnect.Util;
using Bitcoin = QuantConnect.Algorithm.CSharp.LiveTradingFeaturesAlgorithm.Bitcoin;
using System.Collections;
using QuantConnect.Configuration;
using NodaTime;
using QuantConnect.Data.Market;
using QuantConnect.Data;
using QuantConnect.Data.Custom.IconicTypes;

namespace QuantConnect.Tests.Engine.Setup
{
    [TestFixture, Parallelizable(ParallelScope.Fixtures)]
    public class BrokerageSetupHandlerTests
    {
        private IAlgorithm _algorithm;
        private ITransactionHandler _transactionHandler;
        private NonDequeuingTestResultsHandler _resultHandler;
        private IBrokerage _brokerage;
        private DataManager _dataManager;

        private TestableBrokerageSetupHandler _brokerageSetupHandler;

        [OneTimeSetUp]
        public void Setup()
        {
            _algorithm = new QCAlgorithm();
            _dataManager = new DataManagerStub(_algorithm);
            _algorithm.SubscriptionManager.SetDataManager(_dataManager);
            _transactionHandler = new BrokerageTransactionHandler();
            _resultHandler = new NonDequeuingTestResultsHandler();
            _brokerage = new TestBrokerage();

            _brokerageSetupHandler = new TestableBrokerageSetupHandler();
            _transactionHandler.Initialize(_algorithm, _brokerage, _resultHandler);
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            _dataManager.RemoveAllSubscriptions();
            _brokerage.DisposeSafely();
            _transactionHandler.Exit();
            _resultHandler.Exit();
        }

        [Test]
        public void CanGetOpenOrders()
        {
            _brokerageSetupHandler.PublicGetOpenOrders(_algorithm, _resultHandler, _transactionHandler, _brokerage);

            Assert.AreEqual(_transactionHandler.Orders.Count, 4);

            Assert.AreEqual(_transactionHandler.OrderTickets.Count, 4);

            // Check Price Currency is not null
            foreach (var order in _transactionHandler.Orders.Values)
            {
                Assert.IsFalse(string.IsNullOrEmpty(order.PriceCurrency));
                Assert.AreEqual(OrderStatus.Submitted, order.Status);
            }

            // Warn the user about each open order, plus a single warning for the two zero quantity orders
            Assert.AreEqual(_resultHandler.PersistentMessages.Count, 5);
            Assert.AreEqual(1, _resultHandler.PersistentMessages.Count(x => ((DebugPacket)x).Message.Contains("zero quantity", StringComparison.InvariantCulture)));

            // Market order
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Market).Value.Quantity, 100);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Market).Value.SubmitRequest.LimitPrice, 1.2345m);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Market).Value.SubmitRequest.StopPrice, 1.2345m);

            // Limit Order
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Limit).Value.Quantity, -100);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Limit).Value.SubmitRequest.LimitPrice, 2.2345m);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.Limit).Value.SubmitRequest.StopPrice, 0m);

            // Stop market order
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopMarket).Value.Quantity, 100);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopMarket).Value.SubmitRequest.LimitPrice, 0m);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopMarket).Value.SubmitRequest.StopPrice, 2.2345m);

            // Stop Limit order
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopLimit).Value.Quantity, 100);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopLimit).Value.SubmitRequest.LimitPrice, 0.2345m);
            Assert.AreEqual(_transactionHandler.OrderTickets.First(x => x.Value.OrderType == OrderType.StopLimit).Value.SubmitRequest.StopPrice, 2.2345m);

            // SPY security should be added to the algorithm
            Assert.Contains(Symbols.SPY, _algorithm.Securities.Select(x => x.Key).ToList());
        }

        [TestCaseSource(typeof(ExistingHoldingAndOrdersDataClass), nameof(ExistingHoldingAndOrdersDataClass.GetExistingHoldingsAndOrdersTestCaseData))]
        public void SecondExistingHoldingsAndOrdersResolution(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            ExistingHoldingsAndOrdersResolution(getHoldings, getOrders, expected, Resolution.Second);
        }

        [TestCaseSource(typeof(ExistingHoldingAndOrdersDataClass), nameof(ExistingHoldingAndOrdersDataClass.GetExistingHoldingsAndOrdersTestCaseData))]
        public void MinuteExistingHoldingsAndOrdersResolution(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            ExistingHoldingsAndOrdersResolution(getHoldings, getOrders, expected, Resolution.Minute);
        }

        [TestCaseSource(typeof(ExistingHoldingAndOrdersDataClass), nameof(ExistingHoldingAndOrdersDataClass.GetExistingHoldingsAndOrdersTestCaseData))]
        public void TickExistingHoldingsAndOrdersResolution(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            ExistingHoldingsAndOrdersResolution(getHoldings, getOrders, expected, Resolution.Tick);
        }

        public void ExistingHoldingsAndOrdersResolution(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected, Resolution resolution)
        {
            var algorithm = new TestAlgorithm { UniverseSettings = { Resolution = resolution } };
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();
            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(getHoldings);
            brokerage.Setup(x => x.GetOpenOrders()).Returns(getOrders);

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var result = setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));

            Assert.AreEqual(expected, result);

            foreach (var symbol in algorithm.Securities.Keys)
            {
                var configs = algorithm.SubscriptionManager.SubscriptionDataConfigService.GetSubscriptionDataConfigs(symbol);
                Assert.AreEqual(algorithm.UniverseSettings.Resolution, configs.First().Resolution);
            }
        }

        [TestCaseSource(typeof(ExistingHoldingAndOrdersDataClass), nameof(ExistingHoldingAndOrdersDataClass.GetExistingHoldingsAndOrdersTestCaseData))]
        public void ExistingHoldingsAndOrdersUniverseSettings(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            // Set our universe settings
            var hasCrypto = false;
            try
            {
                hasCrypto = getHoldings().Any(x => x.Symbol.Value == "BTCUSD");
            }
            catch
            {
            }
            var algorithm = new TestAlgorithm { UniverseSettings = { Resolution = Resolution.Daily, Leverage = (hasCrypto ? 1 : 20), FillForward = false, ExtendedMarketHours = true } };
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();
            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(getHoldings);
            brokerage.Setup(x => x.GetOpenOrders()).Returns(getOrders);

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var result = setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));

            if (result != expected)
            {
                Assert.Fail("SetupHandler result did not match expected value");
            }

            foreach (var symbol in algorithm.Securities.Keys)
            {
                var config = algorithm.SubscriptionManager.SubscriptionDataConfigService.GetSubscriptionDataConfigs(symbol).First();

                // Assert Resolution and FillForward settings persisted
                Assert.AreEqual(algorithm.UniverseSettings.Resolution, config.Resolution);
                Assert.AreEqual(algorithm.UniverseSettings.FillForward, config.FillDataForward);

                // Assert ExtendedHours setting persisted for equities
                if (config.SecurityType == SecurityType.Equity)
                {
                    Assert.AreEqual(algorithm.UniverseSettings.ExtendedMarketHours, config.ExtendedMarketHours);
                }

                // Assert Leverage setting persisted for non options or futures (Blocked from setting leverage in Security.SetLeverage())
                if (!symbol.SecurityType.IsOption() && symbol.SecurityType != SecurityType.Future)
                {
                    var security = algorithm.Securities[symbol];
                    Assert.AreEqual(algorithm.UniverseSettings.Leverage, security.Leverage);
                }
            }
        }

        [TestCaseSource(typeof(ExistingHoldingAndOrdersDataClass), nameof(ExistingHoldingAndOrdersDataClass.GetExistingHoldingsAndOrdersTestCaseData))]
        public void LoadsExistingHoldingsAndOrders(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            TestLoadExistingHoldingsAndOrders(algorithm, getHoldings, getOrders, expected);

            foreach (var security in algorithm.Securities.Values)
            {
                if (security.Symbol.SecurityType == SecurityType.Option)
                {
                    Assert.AreEqual(DataNormalizationMode.Raw, security.DataNormalizationMode);

                    var underlyingSecurity = algorithm.Securities[security.Symbol.Underlying];
                    Assert.AreEqual(DataNormalizationMode.Raw, underlyingSecurity.DataNormalizationMode);
                }
            }
        }

        [TestCaseSource(nameof(GetExistingHoldingsAndOrdersWithCustomDataTestCase))]
        public void LoadsExistingHoldingsAndOrdersWithCustomData(Func<List<Holding>> getHoldings, Func<List<Order>> getOrders)
        {
            var algorithm = new TestAlgorithm();
            algorithm.AddData<Bitcoin>("BTC");
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            TestLoadExistingHoldingsAndOrders(algorithm, getHoldings, getOrders, true);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EnforcesTotalPortfolioValue(bool fails)
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);

            algorithm.SetHistoryProvider(new TestHistoryProvider());
            var job = GetJob();
            job.BrokerageData[BrokerageSetupHandler.MaxAllocationLimitConfig] = fails ? "1" : "1000000000";

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount> { new CashAmount(10000, Currencies.USD), new CashAmount(11, Currencies.GBP) });
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.AreEqual(!fails, setupHandler.Setup(new SetupHandlerParameters(algorithm.DataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.AreEqual(10000, algorithm.Portfolio.CashBook[Currencies.USD].Amount);
            Assert.AreEqual(11, algorithm.Portfolio.CashBook[Currencies.GBP].Amount);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EnforcesAccountCurrency(bool enforceAccountCurrency)
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();
            if (enforceAccountCurrency)
            {
                job.BrokerageData[BrokerageSetupHandler.MaxAllocationLimitConfig] = "200000";
            }

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.EUR);

            using var setupHandler = new BrokerageSetupHandler();
            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.AreEqual(enforceAccountCurrency ? Currencies.USD : Currencies.EUR, algorithm.AccountCurrency);
        }

        [Test]
        public void HandlesErrorOnInitializeCorrectly()
        {
            var algorithm = new BacktestingSetupHandlerTests.TestAlgorithmThrowsOnInitialize();

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsFalse(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            setupHandler.DisposeSafely();
            Assert.AreEqual(1, setupHandler.Errors.Count);
            Assert.IsTrue(setupHandler.Errors[0].InnerException.Message.Equals("Some failure"));
        }

        [Test]
        public void SetsAlgorithmTimeBeforeConnectingToBrokerage()
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            var timeAtConnect = DateTime.MinValue;
            brokerage.Setup(x => x.Connect()).Callback(() => timeAtConnect = algorithm.UtcTime);
            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();
            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var beforeSetup = DateTime.UtcNow;
            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.GreaterOrEqual(timeAtConnect, beforeSetup);
            Assert.LessOrEqual(timeAtConnect, DateTime.UtcNow);
        }

        [Test]
        public void HoldingsPositionGroupResolved()
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                // covered call
                new Holding { Symbol = Symbols.SPY_C_192_Feb19_2016, Quantity = -1 },
                new Holding { Symbol = Symbols.SPY, Quantity = 100 }
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            // let's assert we detect the covered call option strategy for existing position correctly
            if (algorithm.Portfolio.Positions.Groups.Where(group => group.BuyingPowerModel is OptionStrategyPositionGroupBuyingPowerModel)
                .Count(group => ((OptionStrategyPositionGroupBuyingPowerModel)@group.BuyingPowerModel).ToString() == OptionStrategyDefinitions.CoveredCall.Name
                    && (Math.Abs(group.Quantity) == 1)) != 1)
            {
                factory.Dispose();
                throw new RegressionTestException($"Option strategy: '{OptionStrategyDefinitions.CoveredCall.Name}' was not found!");
            }
        }

        [Test]
        public void LoadsHoldingsForExpectedMarket()
        {
            var symbol = Symbol.Create("AUDUSD", SecurityType.Forex, Market.Oanda);

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                new Holding { Symbol = symbol, Quantity = 100 }
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Security security;
            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(symbol, out security));
            Assert.AreEqual(symbol, security.Symbol);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void LoadsOptionHoldingsOnTheUnderlyingsCurrentTickerWhenTheTickerIsOutdated(bool withUnderlyingHolding, bool currentTickerOwnerRequested)
        {
            // GOOGL's first ticker is GOOG, which today belongs to a different security
            var googl = Symbol.Create("GOOGL", SecurityType.Equity, Market.USA);
            var restoredUnderlying = new Symbol(googl.ID, googl.ID.Symbol);
            var restoredOption = Symbol.CreateOption(restoredUnderlying, Market.USA, OptionStyle.American, OptionRight.Call, 100m, new DateTime(2050, 1, 21));
            var currentGoog = Symbol.Create(restoredUnderlying.Value, SecurityType.Equity, Market.USA);
            Assert.AreEqual("GOOG", restoredUnderlying.Value);
            Assert.AreNotEqual(googl.ID, currentGoog.ID);

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);
            if (currentTickerOwnerRequested)
            {
                Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
            }

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            var holdings = new List<Holding> { new Holding { Symbol = restoredOption, Quantity = -1, AveragePrice = 2 } };
            if (withUnderlyingHolding)
            {
                holdings.Add(new Holding { Symbol = restoredUnderlying, Quantity = 100, AveragePrice = 10 });
            }

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(holdings);
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(restoredOption, out var option));
            Assert.AreEqual(restoredOption.ID, option.Symbol.ID);
            Assert.AreEqual(-1, option.Holdings.Quantity);
            Assert.AreEqual(googl.ID, option.Symbol.Underlying.ID);
            Assert.AreEqual("GOOGL", option.Symbol.Underlying.Value);

            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(googl, out var underlying));
            Assert.AreEqual("GOOGL", underlying.Symbol.Value);
            Assert.AreEqual(withUnderlyingHolding ? 100 : 0, underlying.Holdings.Quantity);
            Assert.AreEqual(currentTickerOwnerRequested, algorithm.Portfolio.Securities.ContainsKey(currentGoog));

            // the outdated ticker still resolves to the security trading under it today
            if (SymbolCache.TryGetSymbol("GOOG", out var cachedGoog))
            {
                Assert.AreEqual(currentGoog.ID, cachedGoog.ID);
            }
            Assert.AreEqual(googl.ID, SymbolCache.GetSymbol("GOOGL").ID);
            Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
        }

        [Test]
        public void LoadsHoldingsForTheSecurityIdentifierWhenTheTickerIsOutdated()
        {
            // GOOGL's first ticker is GOOG, which today belongs to a different security
            var googl = Symbol.Create("GOOGL", SecurityType.Equity, Market.USA);
            var holdingSymbol = new Symbol(googl.ID, googl.ID.Symbol);
            var currentGoog = Symbol.Create(holdingSymbol.Value, SecurityType.Equity, Market.USA);
            Assert.AreEqual("GOOG", holdingSymbol.Value);
            Assert.AreNotEqual(googl.ID, currentGoog.ID);

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                new Holding { Symbol = holdingSymbol, Quantity = 100, AveragePrice = 10 }
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(googl, out var security));
            Assert.AreEqual(googl.ID, security.Symbol.ID);
            Assert.AreEqual(100, security.Holdings.Quantity);
            Assert.IsFalse(algorithm.Portfolio.Securities.ContainsKey(currentGoog));

            // the restored security uses today's ticker, and the old ticker still resolves to today's security
            Assert.AreEqual("GOOGL", security.Symbol.Value);
            Assert.AreEqual(googl.ID, SymbolCache.GetSymbol("GOOGL").ID);
            Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
        }

        [TestCase(null, false)]
        // a custom alias saved with the holding still resolves to the position
        [TestCase("MY-BRENT", false)]
        // also when the algorithm already added the corrected contract, which keeps its own name
        [TestCase(null, true)]
        [TestCase("MY-BRENT", true)]
        public void PaperTradingRestartRestoresASavedBZG27PositionUnderItsCurrentIdentifier(string alias, bool correctedContractRequested)
        {
            // the cache is static: a name another case registered must not resolve here
            SymbolCache.Clear();
            // a BZG27 position saved before the February expiry fix, with the identifier of the old expiry
            var saved = Symbol.CreateFuture("BZ", Market.NYMEX, new DateTime(2026, 12, 31));
            if (alias != null)
            {
                saved = new Symbol(saved.ID, alias, null);
            }
            var current = SymbolRepresentation.ParseFutureSymbol("BZG27");
            Assert.AreEqual(new DateTime(2026, 12, 30), current.ID.Date);

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.Default);
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            if (correctedContractRequested)
            {
                algorithm.AddFutureContract(current);
            }
            var job = GetJob();
            job.BrokerageData["live-holdings"] = $"[{{\"symbol\":{JsonConvert.SerializeObject(saved)},\"q\":2,\"a\":60}}]";

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            transactionHandler.Setup(x => x.GetOpenOrders(It.IsAny<Func<Order, bool>>())).Returns(new List<Order>());
            algorithm.Transactions.SetOrderProcessor(transactionHandler.Object);
            using var brokerage = new PaperBrokerage(algorithm, job);

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            // the position is added once, under the identifier the algorithm resolves for the contract today
            var futures = algorithm.Securities.Keys.Where(x => x.SecurityType == SecurityType.Future && !x.IsCanonical()).ToList();
            CollectionAssert.AreEqual(new[] { current }, futures);
            Assert.AreEqual(2, algorithm.Portfolio[current].Quantity);
            Assert.AreEqual(correctedContractRequested ? "BZ30G27" : alias ?? "BZ30G27", algorithm.Securities[current].Symbol.Value);
            Assert.AreEqual(2, algorithm.Portfolio[alias ?? "BZ30G27"].Quantity);
        }

        [Test]
        public void RestoredEquityUsesTheCurrentTickerWhenTheAlgorithmTimeIsHistorical()
        {
            // a live algorithm warming up: its time is before GOOGL's ticker change
            var algorithm = GetAlgorithm(liveMode: true, utcTime: new DateTime(2013, 1, 2, 15, 0, 0));
            var googl = Symbol.Create("GOOGL", SecurityType.Equity, Market.USA);
            var currentGoog = algorithm.AddEquity("GOOG").Symbol;
            Assert.AreNotEqual(googl.ID, currentGoog.ID);

            Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(new Symbol(googl.ID, "GOOG"), out var security));

            Assert.AreEqual(googl.ID, security.Symbol.ID);
            Assert.AreEqual("GOOGL", security.Symbol.Value);
            Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
        }

        [Test]
        public void RestoredEquityUsesTheExchangeDateWhenTheAlgorithmTimeZoneIsBehind()
        {
            // April 3 in New York, when GOOCV became GOOG, but still April 2 in Los Angeles
            var algorithm = GetAlgorithm(liveMode: false, utcTime: new DateTime(2014, 4, 3, 5, 0, 0), timeZone: "America/Los_Angeles");
            var goog = Symbol.Create("GOOG", SecurityType.Equity, Market.USA);

            Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(new Symbol(goog.ID, "GOOG"), out var security));

            Assert.AreEqual(goog.ID, security.Symbol.ID);
            Assert.AreEqual("GOOG", security.Symbol.Value);
            Assert.AreEqual(goog.ID, SymbolCache.GetSymbol("GOOG").ID);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RestoredEquityWithAnEndedMapFileKeepsItsTickerOffTheCurrentOwner(bool tickerRequestedBefore)
        {
            var algorithm = GetAlgorithm(liveMode: true, utcTime: DateTime.UtcNow);
            var currentFb = Symbol.Create("FB", SecurityType.Equity, Market.USA);
            if (tickerRequestedBefore)
            {
                Assert.AreEqual(currentFb.ID, algorithm.AddEquity("FB").Symbol.ID);
            }
            // this FB's map file ends in 2003
            var oldFb = new Symbol(SecurityIdentifier.GenerateEquity(new DateTime(1999, 9, 29), "FB", Market.USA), "FB");
            Assert.AreNotEqual(currentFb.ID, oldFb.ID);

            Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(oldFb, out var security));

            Assert.AreEqual(oldFb.ID, security.Symbol.ID);
            Assert.AreEqual(currentFb.ID, algorithm.AddEquity("FB").Symbol.ID);
        }

        [Test]
        public void RestoredEquityResolvesByItsTicker()
        {
            var algorithm = GetAlgorithm(liveMode: true, utcTime: DateTime.UtcNow);
            var aapl = Symbol.Create("AAPL", SecurityType.Equity, Market.USA);

            Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(new Symbol(aapl.ID, "AAPL"), out var security));
            security.Holdings.SetHoldings(10, 100);

            Assert.AreEqual(aapl, SymbolCache.GetSymbol("AAPL"));
            Assert.AreEqual(100, algorithm.Portfolio["AAPL"].Quantity);
            Assert.AreEqual(aapl, algorithm.AddEquity("AAPL").Symbol);
        }

        [Test]
        public void RestoredEquityResolvesByItsTickerWhenTheTickerHasCustomData()
        {
            var algorithm = GetAlgorithm(liveMode: true, utcTime: DateTime.UtcNow);
            algorithm.AddData<UnlinkedData>("AAPL");
            var aapl = Symbol.Create("AAPL", SecurityType.Equity, Market.USA);

            Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(new Symbol(aapl.ID, "AAPL"), out var security));
            security.Holdings.SetHoldings(10, 100);

            Assert.AreEqual(aapl, SymbolCache.GetSymbol("AAPL"));
            Assert.AreEqual(100, algorithm.Portfolio["AAPL"].Quantity);
        }

        private static QCAlgorithm GetAlgorithm(bool liveMode, DateTime utcTime, string timeZone = null)
        {
            SymbolCache.Clear();
            var algorithm = new QCAlgorithm();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            algorithm.SetLiveMode(liveMode);
            if (timeZone != null)
            {
                algorithm.SetTimeZone(timeZone);
            }
            algorithm.SetDateTime(utcTime);
            return algorithm;
        }

        [Test]
        public void SeedsSecurityCorrectly()
        {
            var symbol = Symbol.Create("AUDUSD", SecurityType.Forex, Market.Oanda);

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                new Holding { Symbol = symbol, Quantity = 100, MarketPrice = 99}
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Security security;
            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(symbol, out security));
            Assert.AreEqual(symbol, security.Symbol);
            Assert.AreEqual(99, security.Price);

            var last = security.GetLastData();
            Assert.IsTrue((DateTime.UtcNow.ConvertFromUtc(security.Exchange.TimeZone) - last.Time) < TimeSpan.FromSeconds(1));
        }

        [TestCase(true, "0.0001", 0.0001)]
        [TestCase(true, "-0.0005", -0.0005)]
        [TestCase(false, "0.0001", 0.0001)]
        [TestCase(false, "-0.0005", -0.0005)]
        public void SetupDoesNotSeedCryptoFutureHoldingFromMarginInterestRate(bool hasMarketData, string rateCsv, decimal expectedRate)
        {
            var symbol = Symbol.Create("ADAUSDT", SecurityType.CryptoFuture, Market.Binance);
            var todayUtc = DateTime.UtcNow.Date;
            var yesterdayUtc = todayUtc.AddDays(-1);

            var marginInterestConfig = new SubscriptionDataConfig(
                typeof(MarginInterestRate),
                symbol,
                Resolution.Daily,
                TimeZones.Utc,
                TimeZones.Utc,
                false,
                false,
                false,
                tickType: TickType.Quote);
            using var stream = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes($"{todayUtc:yyyyMMdd} 00:00:00,{rateCsv}")));
            var marginInterestRate = (MarginInterestRate)new MarginInterestRate().Reader(marginInterestConfig, stream, todayUtc, isLiveMode: true);
            Assert.AreEqual(expectedRate, marginInterestRate.InterestRate);
            Assert.AreEqual(expectedRate, marginInterestRate.Value);

            var slices = new List<Slice>();
            if (hasMarketData)
            {
                slices.Add(new Slice(
                    yesterdayUtc,
                    new BaseData[]
                    {
                        new TradeBar(yesterdayUtc, symbol, 0.30m, 0.32m, 0.29m, 0.31m, 1000m, Time.OneDay),
                        new QuoteBar(yesterdayUtc, symbol, new Bar(0.30m, 0.32m, 0.29m, 0.309m), 10m, new Bar(0.30m, 0.32m, 0.29m, 0.311m), 10m, Time.OneDay)
                    },
                    yesterdayUtc));
            }
            slices.Add(new Slice(todayUtc, new BaseData[] { marginInterestRate }, todayUtc));

            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.BinanceFutures, AccountType.Margin);
            algorithm.AddCryptoFuture("ADAUSDT", Resolution.Daily);
            algorithm.SetHistoryProvider(new CustomSlicesHistoryProvider(symbol, slices));

            var job = GetJob();
            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                new Holding { Symbol = symbol, Quantity = 1000, AveragePrice = 0.30m }
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(algorithm.DataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(symbol, out var security));
            if (hasMarketData)
            {
                Assert.AreEqual(0.31m, security.Price);
                Assert.IsTrue(security.HasData);
            }
            else
            {
                Assert.AreEqual(0m, security.Price);
                Assert.IsFalse(security.HasData);
            }
        }

        [TestCase(true, false, false, 0)]
        [TestCase(false, false, false, 0)]
        [TestCase(true, true, false, 3)]
        [TestCase(false, true, false, 3)]
        [TestCase(true, true, true, 4)]
        [TestCase(false, true, true, 4)]
        public void SetupDoesNotSeedOptionHoldingFromOpenInterest(bool useOpenInterestSubclass, bool includeTrade, bool includeQuote, decimal expectedPrice)
        {
            var symbol = Symbol.CreateOption("AAPL", Market.USA, OptionStyle.American, OptionRight.Call, 250m, new DateTime(2050, 1, 21));
            var yesterdayUtc = DateTime.UtcNow.Date.AddDays(-1);

            Tick openInterest = useOpenInterestSubclass
                ? new OpenInterest(yesterdayUtc, symbol, 12345m)
                : new Tick(yesterdayUtc, symbol, 12345m);
            Assert.AreEqual(TickType.OpenInterest, openInterest.TickType);

            var data = new List<BaseData> { openInterest };
            if (includeTrade)
            {
                data.Add(new TradeBar(yesterdayUtc, symbol, 3m, 3m, 3m, 3m, 10m));
            }
            if (includeQuote)
            {
                data.Add(new QuoteBar(yesterdayUtc, symbol, new Bar(3.5m, 3.5m, 3.5m, 3.5m), 10m, new Bar(4.5m, 4.5m, 4.5m, 4.5m), 10m));
            }

            var slices = new List<Slice>
            {
                new Slice(yesterdayUtc, data, yesterdayUtc)
            };

            var algorithm = new TestAlgorithm();
            algorithm.AddOptionContract(symbol, Resolution.Minute);
            algorithm.SetHistoryProvider(new CustomSlicesHistoryProvider(symbol, slices));

            var job = GetJob();
            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>
            {
                new Holding { Symbol = symbol, Quantity = 1, AveragePrice = 2m, MarketPrice = 0m }
            });
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(algorithm.DataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.IsTrue(algorithm.Portfolio.Securities.TryGetValue(symbol, out var security));
            Assert.AreEqual(expectedPrice, security.Price);
            if (expectedPrice == 0)
            {
                Assert.IsNull(security.GetLastData());
                Assert.IsFalse(security.HasData);
            }
            else
            {
                Assert.IsNotNull(security.GetLastData());
                Assert.IsTrue(security.HasData);
            }
        }

        [Test]
        public void AlgorithmTimeIsSetToUtcNowBeforePostInitialize()
        {
            var time = DateTime.UtcNow;
            TestAlgorithm algorithm = null;

            algorithm = new TestAlgorithm(() =>
            {
                Assert.That(algorithm.UtcTime > time);
            });

            Assert.AreEqual(new DateTime(1998, 1, 1), algorithm.UtcTime);

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            Assert.Greater(algorithm.UtcTime, time);
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void HasErrorWithZeroTotalPortfolioValue(bool hasCashBalance, bool hasHoldings)
        {
            var algorithm = new TestAlgorithm();

            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());
            var job = GetJob();
            job.Brokerage = "TestBrokerage";

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(
                hasCashBalance
                    ? new List<CashAmount>
                    {
                        new CashAmount(1000, "USD")
                    }
                    : new List<CashAmount>()
                );
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(
                hasHoldings
                    ? new List<Holding>
                    {
                        new Holding { Symbol = Symbols.SPY, Quantity = 1, AveragePrice = 100, MarketPrice = 100 }
                    }
                    : new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var dataManager = new DataManagerStub(algorithm, new MockDataFeed(), true);

            Assert.IsTrue(setupHandler.Setup(new SetupHandlerParameters(dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider)));

            if (!hasCashBalance && !hasHoldings)
            {
                Assert.IsFalse(algorithm.DebugMessages.IsEmpty);

                Assert.That(algorithm.DebugMessages.Any(x => x.Contains("No cash balances or holdings were found in the brokerage account.")));
            }
        }

        [Test]
        public void ZeroQuantityCurrenciesAreNotAddedToCashBook()
        {
            var algorithm = new TestAlgorithm();
            algorithm.SetBrokerageModel(BrokerageName.InteractiveBrokersBrokerage);
            algorithm.SetHistoryProvider(new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.EmptyHistoryProvider());

            var job = GetJob();
            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);

            // EUR with zero quantity, should NOT be added to CashBook
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>
            {
                new CashAmount(0, "USD"),
                new CashAmount(0, "EUR"),
                new CashAmount(0, "BNFCR"),
                new CashAmount(123, "ETH")
            });

            brokerage.Setup(x => x.GetAccountHoldings()).Returns(new List<Holding>());
            brokerage.Setup(x => x.GetOpenOrders()).Returns(new List<Order>());

            using var setupHandler = new BrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var result = setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));

            Assert.IsTrue(result);
            // USD should be present even though it has zero quantity because it's the account currency
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("USD"));
            // EUR should NOT be present (zero amount)
            Assert.IsFalse(algorithm.Portfolio.CashBook.ContainsKey("EUR"));
            // ETH should be present
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("ETH"));
            // special case used in binance future fees
            Assert.IsTrue(algorithm.Portfolio.CashBook.ContainsKey("BNFCR"));
        }

        private void TestLoadExistingHoldingsAndOrders(IAlgorithm algorithm, Func<List<Holding>> getHoldings, Func<List<Order>> getOrders, bool expected)
        {
            var job = GetJob();

            var resultHandler = new Mock<IResultHandler>();
            var transactionHandler = new Mock<ITransactionHandler>();
            var realTimeHandler = new Mock<IRealTimeHandler>();
            var brokerage = new Mock<IBrokerage>();

            brokerage.Setup(x => x.IsConnected).Returns(true);
            brokerage.Setup(x => x.AccountBaseCurrency).Returns(Currencies.USD);
            brokerage.Setup(x => x.GetCashBalance()).Returns(new List<CashAmount>());
            brokerage.Setup(x => x.GetAccountHoldings()).Returns(getHoldings);
            brokerage.Setup(x => x.GetOpenOrders()).Returns(getOrders);

            using var setupHandler = new TestableBrokerageSetupHandler();

            IBrokerageFactory factory;
            setupHandler.CreateBrokerage(job, algorithm, out factory);
            factory.Dispose();

            var parameters = new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider);
            var result = setupHandler.Setup(new SetupHandlerParameters(_dataManager.UniverseSelection, algorithm, brokerage.Object, job, resultHandler.Object,
                transactionHandler.Object, realTimeHandler.Object, TestGlobals.DataCacheProvider, TestGlobals.MapFileProvider));
            Assert.AreEqual(expected, result);
        }

        private static object[] GetExistingHoldingsAndOrdersWithCustomDataTestCase =
        {
            new object[] {
                new Func<List<Holding>>(() => new List<Holding> { new Holding { Symbol = new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), Quantity = 1 }}),
                new Func<List<Order>>(() => new List<Order>())},
            new object[] {
                new Func<List<Holding>>(() => new List<Holding> { new Holding { Symbol = Symbols.SPY, Quantity = 1 }}),
                new Func<List<Order>>(() => new List<Order>())},
            new object[] {
                new Func<List<Holding>>(() => new List<Holding>()),
                new Func<List<Order>>(() => new List<Order>() { new LimitOrder(new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), 1, 1, DateTime.UtcNow)})},
            new object[] {
                new Func<List<Holding>>(() => new List<Holding> { new Holding { Symbol = new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), Quantity = 1 }}),
                new Func<List<Order>>(() => new List<Order>() { new LimitOrder(new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), 1, 1, DateTime.UtcNow)})},
            new object[] {
                new Func<List<Holding>>(() => new List<Holding> { new Holding { Symbol = new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), Quantity = 1 },
                    new Holding { Symbol = Symbols.SPY, Quantity = 1 }}),
                new Func<List<Order>>(() => new List<Order>() { new LimitOrder(new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), 1, 1, DateTime.UtcNow)})},
            new object[] {
                new Func<List<Holding>>(() => new List<Holding> { new Holding { Symbol = new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), Quantity = 1 },
                    new Holding { Symbol = Symbols.SPY, Quantity = 1 }}),
                new Func<List<Order>>(() => new List<Order>() { new LimitOrder(new Symbol(
                    SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), 1, 1, DateTime.UtcNow),
                    new LimitOrder(Symbols.SPY, 1, 1, DateTime.UtcNow)})}
        };

        private class ExistingHoldingAndOrdersDataClass
        {
            public static IEnumerable GetExistingHoldingsAndOrdersTestCaseData
            {
                get
                {
                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>()),
                        new Func<List<Order>>(() => new List<Order>()), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.SPY, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.SPY, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.SPY_C_192_Feb19_2016, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.SPY_C_192_Feb19_2016, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.SPY, Quantity = 1 },
                            new Holding { Symbol = Symbols.SPY_C_192_Feb19_2016, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.SPY, 1, 1, DateTime.UtcNow),
                            new LimitOrder(Symbols.SPY_C_192_Feb19_2016, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.SPY_C_192_Feb19_2016, Quantity = 1 },
                            new Holding { Symbol = Symbols.SPY, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.SPY_C_192_Feb19_2016, 1, 1, DateTime.UtcNow),
                            new LimitOrder(Symbols.SPY, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.SPY_C_192_Feb19_2016, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.SPY, 1, 1, DateTime.UtcNow),
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.EURUSD, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.EURUSD, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.BTCUSD, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.BTCUSD, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbols.Fut_SPY_Feb19_2016, Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(Symbols.Fut_SPY_Feb19_2016, 1, 1, DateTime.UtcNow)
                        }), true);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = Symbol.Create("XYZ", SecurityType.Base, Market.USA), Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            #pragma warning disable CS0618
                            new LimitOrder("XYZ", 1, 1, DateTime.UtcNow)
                            #pragma warning restore CS0618
                        }), false);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>
                        {
                            new Holding { Symbol = new Symbol(SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), Quantity = 1 }
                        }),
                        new Func<List<Order>>(() => new List<Order>
                        {
                            new LimitOrder(new Symbol(SecurityIdentifier.GenerateBase(typeof(Bitcoin), "BTC", Market.USA, false), "BTC"), 1, 1, DateTime.UtcNow)
                        }), false);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => { throw new RegressionTestException(); }),
                        new Func<List<Order>>(() => new List<Order>()), false);

                    yield return new TestCaseData(
                        new Func<List<Holding>>(() => new List<Holding>()),
                        new Func<List<Order>>(() => { throw new RegressionTestException(); }), false);
                }
            }
        }

        internal class TestAlgorithm : QCAlgorithm
        {
            private readonly Action _beforePostInitializeAction;

            public DataManager DataManager { get; set; }

            public TestAlgorithm(Action beforePostInitializeAction = null)
            {
                _beforePostInitializeAction = beforePostInitializeAction;
                DataManager = new DataManagerStub(this, new MockDataFeed(), liveMode: true);
                SubscriptionManager.SetDataManager(DataManager);
            }

            public override void Initialize() { }

            public override void PostInitialize()
            {
                _beforePostInitializeAction?.Invoke();
                base.PostInitialize();
            }
        }

        internal static LiveNodePacket GetJob()
        {
            var job = new LiveNodePacket
            {
                UserId = 1,
                ProjectId = 1,
                DeployId = "1",
                Brokerage = "PaperBrokerage",
                DataQueueHandler = "none"
            };
            // Increasing RAM limit, else the tests fail. This is happening in master, when running all the tests together, locally (not travis).
            job.Controls.RamAllocation = 1024 * 1024 * 1024;
            return job;
        }

        private class NonDequeuingTestResultsHandler : TestResultHandler
        {
            private readonly AlgorithmNodePacket _job = new BacktestNodePacket();
            public readonly ConcurrentQueue<Packet> PersistentMessages = new ConcurrentQueue<Packet>();

            public override void DebugMessage(string message)
            {
                PersistentMessages.Enqueue(new DebugPacket(_job.ProjectId, _job.AlgorithmId, _job.CompileId, message));
            }
        }

        private class TestableBrokerageSetupHandler : BrokerageSetupHandler
        {
            public void PublicGetOpenOrders(IAlgorithm algorithm, IResultHandler resultHandler, ITransactionHandler transactionHandler, IBrokerage brokerage)
            {
                GetOpenOrders(algorithm, resultHandler, transactionHandler, brokerage);
            }

            public bool TestLoadExistingHoldingsAndOrders(IBrokerage brokerage, IAlgorithm algorithm, SetupHandlerParameters parameters)
            {
                return LoadExistingHoldingsAndOrders(brokerage, algorithm, parameters);
            }
        }

        private class TestHistoryProvider : HistoryProviderBase
        {
            public override int DataPointCount { get; }
            public override void Initialize(HistoryProviderInitializeParameters parameters)
            {
                throw new NotImplementedException();
            }

            public override IEnumerable<Slice> GetHistory(IEnumerable<Data.HistoryRequest> requests, DateTimeZone sliceTimeZone)
            {
                var requestsList = requests.ToList();
                if (requestsList.Count == 0)
                {
                    return Enumerable.Empty<Slice>();
                }

                var request = requestsList[0];
                return new List<Slice>{ new Slice(DateTime.UtcNow,
                    new List<BaseData> {new QuoteBar(DateTime.MinValue, request.Symbol, new Bar(1, 2, 3, 4), 5, new Bar(1, 2, 3, 4), 5) }, DateTime.UtcNow)};
            }
        }

        private class CustomSlicesHistoryProvider : HistoryProviderBase
        {
            private readonly Symbol _symbol;
            private readonly List<Slice> _slices;

            public override int DataPointCount { get; }

            public CustomSlicesHistoryProvider(Symbol symbol, List<Slice> slices)
            {
                _symbol = symbol;
                _slices = slices;
            }

            public override void Initialize(HistoryProviderInitializeParameters parameters)
            {
            }

            public override IEnumerable<Slice> GetHistory(IEnumerable<Data.HistoryRequest> requests, DateTimeZone sliceTimeZone)
            {
                return requests.Any(request => request.Symbol == _symbol)
                    ? _slices
                    : Enumerable.Empty<Slice>();
            }
        }
    }

    internal class TestBrokerageFactory : BrokerageFactory
    {
        public TestBrokerageFactory() : base(typeof(TestBrokerage))
        {
        }

        public override Dictionary<string, string> BrokerageData => new Dictionary<string, string>();
        public override IBrokerageModel GetBrokerageModel(IOrderProvider orderProvider) => new BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests.TestBrokerageModel();
        public override IBrokerage CreateBrokerage(LiveNodePacket job, IAlgorithm algorithm) => new TestBrokerage();
        public override void Dispose() { }
    }

    /// <summary>
    /// Public so that mock can access it
    /// </summary>
    public class TestBrokerage : Brokerage
    {
        public override bool IsConnected { get; } = true;
        public int GetCashBalanceCallCount { get; set; }

        public TestBrokerage() : base("Test")
        {
        }

        public TestBrokerage(string name) : base(name)
        {
        }

        public override List<Order> GetOpenOrders()
        {
            const decimal delta = 1m;
            const decimal price = 1.2345m;
            const int quantity = 100;
            const decimal pricePlusDelta = price + delta;
            const decimal priceMinusDelta = price - delta;
            var tz = TimeZones.NewYork;

            var time = new DateTime(2016, 2, 4, 16, 0, 0).ConvertToUtc(tz);
            var marketOrderWithPrice = new MarketOrder(Symbols.SPY, quantity, time)
            {
                Price = price
            };

            return new List<Order>
            {
                marketOrderWithPrice,
                new LimitOrder(Symbols.SPY, -quantity, pricePlusDelta, time),
                new StopMarketOrder(Symbols.SPY, quantity, pricePlusDelta, time),
                new StopLimitOrder(Symbols.SPY, quantity, pricePlusDelta, priceMinusDelta, time),
                // orders with zero quantity should be ignored, with a single user warning
                new LimitOrder(Symbols.SPY, 0, pricePlusDelta, time) { BrokerId = new List<string> { "zero-qty-1" } },
                new MarketOrder(Symbols.SPY, 0, time) { BrokerId = new List<string> { "zero-qty-2" } }
            };
        }

        public override List<CashAmount> GetCashBalance()
        {
            GetCashBalanceCallCount++;

            return new List<CashAmount> { new CashAmount(10, Currencies.USD) };
        }

        #region UnusedMethods

        public override List<Holding> GetAccountHoldings()
        {
            throw new NotImplementedException();
        }

        public override bool PlaceOrder(Order order)
        {
            throw new NotImplementedException();
        }

        public override bool UpdateOrder(Order order)
        {
            throw new NotImplementedException();
        }

        public override bool CancelOrder(Order order)
        {
            throw new NotImplementedException();
        }

        public override void Connect()
        {
            throw new NotImplementedException();
        }

        public override void Disconnect()
        {
            throw new NotImplementedException();
        }

        #endregion
    }
}
