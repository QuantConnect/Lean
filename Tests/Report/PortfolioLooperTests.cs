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

using Deedle;
using NUnit.Framework;
using QuantConnect.Orders;
using QuantConnect.Report;
using QuantConnect.Brokerages;
using QuantConnect.Configuration;
using QuantConnect.Data.Auxiliary;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine.Results;
using QuantConnect.Packets;
using QuantConnect.Util;
using System;
using System.Collections.Generic;
using System.Linq;

namespace QuantConnect.Tests.Report
{
    [TestFixture]
    public class PortfolioLooperTests
    {
        [Test]
        public void EmptyEquitySeriesDoesNotCrash()
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { new DateTime(2019, 1, 3, 5, 0, 5), 100000 }
            };
            var series = new Series<DateTime, double>(equityPoints);
            var order = new MarketOrder(Symbols.SPY, 1m, new DateTime(2019, 1, 3, 5, 0, 0));

            // Force an order ID >= 1 on the order, otherwise the test will fail
            // because the order will be filtered out.
            order.GetType().GetProperty("Id").SetValue(order, 1);

            var orders = new List<Order>
            {
                order
            };

            Assert.DoesNotThrow(() => PortfolioLooper.FromOrders(series, orders).ToList());
        }

        [TestCase(OrderType.Market, 0, 0)]
        [TestCase(OrderType.Limit, 0, 80000)]
        [TestCase(OrderType.StopLimit, 80000, 80000)]
        [TestCase(OrderType.StopMarket, 80000, 0)]
        [TestCase(OrderType.MarketOnOpen, 0, 0, true)]
        [TestCase(OrderType.MarketOnClose, 0, 0, true)]
        public void OrderProcessedInLooper(OrderType orderType, double stopPrice, double limitPrice, bool hasNullLastFillTime = false)
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { new DateTime(2019, 1, 3, 5, 0, 5), 100000 },
                { new DateTime(2019, 1, 4, 5, 0, 5), 90000 },
            };

            var series = new Series<DateTime, double>(equityPoints);
            var entryOrder = Order.CreateOrder(new SubmitOrderRequest(
                orderType,
                SecurityType.Equity,
                Symbols.SPY,
                1,
                (decimal)stopPrice,
                (decimal)limitPrice,
                new DateTime(2019, 1, 3, 5, 0, 5),
                string.Empty
            ));
            var exitOrder = Order.CreateOrder(new SubmitOrderRequest(
                orderType,
                SecurityType.Equity,
                Symbols.SPY,
                -1,
                (decimal)stopPrice,
                (decimal)limitPrice,
                new DateTime(2019, 1, 4, 5, 0, 5),
                string.Empty
            ));

            if (!hasNullLastFillTime)
            {
                entryOrder.LastFillTime = new DateTime(2019, 1, 3, 5, 0, 5);
                exitOrder.LastFillTime = new DateTime(2019, 1, 4, 5, 0, 5);
            }

            entryOrder.GetType().GetProperty("Id").SetValue(entryOrder, 1);
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 100000m);
            Order marketOnFillOrder = null;
            if (hasNullLastFillTime)
            {
                marketOnFillOrder = entryOrder.Clone();
                marketOnFillOrder.GetType().GetProperty("Status").SetValue(marketOnFillOrder, OrderStatus.Filled);
                marketOnFillOrder.GetType().GetProperty("Time").SetValue(marketOnFillOrder, new DateTime(2019, 1, 3, 6, 0 ,5));
            }
            exitOrder.GetType().GetProperty("Id").SetValue(exitOrder, 2);
            exitOrder.GetType().GetProperty("Price").SetValue(exitOrder, 80000m);
            exitOrder.GetType().GetProperty("Status").SetValue(exitOrder, OrderStatus.Filled);

            var orders = new[] { entryOrder, marketOnFillOrder, exitOrder }.Where(x => x != null);

            var looper = PortfolioLooper.FromOrders(series, orders);
            var pointInTimePortfolio = looper.ToList();

            Assert.AreEqual(3, pointInTimePortfolio.Count);
            Assert.AreEqual(100000, pointInTimePortfolio[0].TotalPortfolioValue);
            Assert.AreEqual(80000, pointInTimePortfolio[1].TotalPortfolioValue);
            Assert.AreEqual(80000, pointInTimePortfolio[2].TotalPortfolioValue);
        }

        [Test]
        public void OptionOrderDoesNotThrow()
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { new DateTime(2019, 1, 3, 5, 0, 5), 100000 },
                { new DateTime(2019, 1, 4, 5, 0, 5), 90000 },
            };

            var series = new Series<DateTime, double>(equityPoints);
            var equity = Symbol.Create("SPY", SecurityType.Equity, Market.USA);
            var optionSid = SecurityIdentifier.GenerateOption(
                equity.ID.Date,
                equity.ID,
                equity.ID.Market,
                200m,
                OptionRight.Call,
                OptionStyle.American);
            var option = new Symbol(optionSid, optionSid.Symbol);

            var entryOrder = Order.CreateOrder(new SubmitOrderRequest(
                OrderType.Market,
                SecurityType.Option,
                option,
                1,
                0m,
                0m,
                new DateTime(2019, 1, 3, 5, 0, 5),
                string.Empty
            ));
            var exitOrder = Order.CreateOrder(new SubmitOrderRequest(
                OrderType.Market,
                SecurityType.Option,
                option,
                -1,
                0m,
                0m,
                new DateTime(2019, 1, 4, 5, 0, 5),
                string.Empty
            ));

            entryOrder.LastFillTime = new DateTime(2019, 1, 3, 5, 0, 5);
            exitOrder.LastFillTime = new DateTime(2019, 1, 4, 5, 0, 5);

            entryOrder.GetType().GetProperty("Id").SetValue(entryOrder, 1);
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 100000m);

            Order marketOnFillOrder = null;
            exitOrder.GetType().GetProperty("Id").SetValue(exitOrder, 2);
            exitOrder.GetType().GetProperty("Price").SetValue(exitOrder, 80000m);
            exitOrder.GetType().GetProperty("Status").SetValue(exitOrder, OrderStatus.Filled);

            var orders = new[] { entryOrder, marketOnFillOrder, exitOrder }.Where(x => x != null);

            var looper = PortfolioLooper.FromOrders(series, orders);
            Assert.DoesNotThrow(() =>
            {
                foreach (var pointInTimePortfolio in looper)
                {
                    Assert.AreEqual(option, pointInTimePortfolio.Order.Symbol);
                    Assert.AreEqual(option.Underlying, pointInTimePortfolio.Order.Symbol.Underlying);
                }
            });
        }

        [TestCase("BNTUSDT", "USDT")]
        [TestCase("AUDBUSD", "BUSD")]
        public void OrderProcessedInLooper_WithNonDefaultAlgorithmSettings(string symbol, string currency)
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { new DateTime(2020, 2, 12, 20, 0, 0), 100000 },
                { new DateTime(2020, 2, 13, 20, 0, 0), 900000 },
            };
            var series = new Series<DateTime, double>(equityPoints);
            var orderPrice = 0.35m;
            var orderQuantity = 30000m;
            var order = Order.CreateOrder(new SubmitOrderRequest(
                OrderType.Market,
                SecurityType.Crypto,
                Symbol.Create(symbol, SecurityType.Crypto, Market.Binance),
                orderQuantity,
                0m,
                0m,
                new DateTime(2020, 2, 12, 20, 0, 0),
                string.Empty
            ));
            order.LastFillTime = new DateTime(2020, 2, 12, 20, 0, 0);
            order.GetType().GetProperty("Id").SetValue(order, 1);
            order.GetType().GetProperty("Status").SetValue(order, OrderStatus.Filled);
            order.GetType().GetProperty("Price").SetValue(order, orderPrice);
            var orders = new[] { order };

            var looper = PortfolioLooper.FromOrders(series, orders,
                new AlgorithmConfiguration("AlgorightmName", new HashSet<string>(), currency, BrokerageName.Binance, AccountType.Cash,
                    new Dictionary<string, string>(), DateTime.MinValue, DateTime.MinValue, null, 0));
            var pointInTimePortfolio = looper.ToList();

            Assert.AreEqual(2, pointInTimePortfolio.Count);
            Assert.AreEqual(100000m, pointInTimePortfolio[0].TotalPortfolioValue);

            var holdings = pointInTimePortfolio[0].Holdings;
            Assert.AreEqual(1, holdings.Count);
            Assert.AreEqual(orderQuantity, holdings[0].Quantity);
            Assert.AreEqual(orderQuantity * orderPrice, holdings[0].HoldingsValue);
        }

        [Test]
        public void PointInTimePortfolioOnlyKeepsOpenHoldingsAndOrderSymbol()
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { new DateTime(2019, 1, 3, 5, 0, 0), 100000 },
                { new DateTime(2019, 1, 6, 5, 0, 0), 100000 },
            };
            var series = new Series<DateTime, double>(equityPoints);
            var orders = new List<Order>
            {
                CreateFilledOrder(1, Symbols.SPY, 10, new DateTime(2019, 1, 3, 15, 0, 0)),
                CreateFilledOrder(2, Symbols.AAPL, 10, new DateTime(2019, 1, 3, 16, 0, 0)),
                CreateFilledOrder(3, Symbols.SPY, -10, new DateTime(2019, 1, 4, 15, 0, 0)),
                CreateFilledOrder(4, Symbols.AAPL, 5, new DateTime(2019, 1, 5, 15, 0, 0))
            };

            var pointInTimePortfolio = PortfolioLooper.FromOrders(series, orders).ToList();

            Assert.AreEqual(5, pointInTimePortfolio.Count);
            CollectionAssert.AreEquivalent(new[] { Symbols.SPY }, pointInTimePortfolio[0].Holdings.Select(x => x.Symbol));
            CollectionAssert.AreEquivalent(new[] { Symbols.SPY, Symbols.AAPL }, pointInTimePortfolio[1].Holdings.Select(x => x.Symbol));

            // the closing order keeps its symbol, so its asset class is still represented
            CollectionAssert.AreEquivalent(new[] { Symbols.SPY, Symbols.AAPL }, pointInTimePortfolio[2].Holdings.Select(x => x.Symbol));
            Assert.AreEqual(0, pointInTimePortfolio[2].Holdings.Single(x => x.Symbol == Symbols.SPY).Quantity);

            // once closed, a position is no longer part of the snapshot
            foreach (var portfolio in pointInTimePortfolio.Skip(3))
            {
                var holding = portfolio.Holdings.Single();
                Assert.AreEqual(Symbols.AAPL, holding.Symbol);
                Assert.AreEqual(15, holding.Quantity);
            }
        }

        // SPX closed at 3795.54 on 2021-01-14, the last data before the exercise
        [TestCase(OptionRight.Call, 3200, 620.4, true, 97514)]
        [TestCase(OptionRight.Put, 4200, 384.5, true, 101996)]
        [TestCase(OptionRight.Call, 4000, 10, false, 99000)]
        public void CashSettledOptionExerciseClosesThePositionAndPaysTheIntrinsicValue(OptionRight right, decimal strike, decimal premium,
            bool inTheMoney, decimal expectedCash)
        {
            var contract = Symbol.CreateOption(Symbols.SPX, Market.USA, OptionStyle.European, right, strike, new DateTime(2021, 1, 15));

            var pointInTimePortfolio = ReplayOptionExercise(contract, 1, premium, new DateTime(2021, 1, 14, 14, 31, 0),
                -1, inTheMoney ? strike : 0m, new DateTime(2021, 1, 16, 6, 0, 0));

            Assert.AreEqual(3, pointInTimePortfolio.Count);
            Assert.AreEqual(100000 - premium * 100, pointInTimePortfolio[0].Cash);
            Assert.AreEqual(1, pointInTimePortfolio[0].Holdings.Single().Quantity);

            var afterExercise = pointInTimePortfolio[1];
            Assert.AreEqual(0, afterExercise.Holdings.Single(x => x.Symbol == contract).Quantity);
            Assert.AreEqual(expectedCash, afterExercise.Cash);
            Assert.AreEqual(expectedCash, afterExercise.TotalPortfolioValue);
        }

        [Test]
        public void IntradayCashSettledOptionExerciseSettlesAtTheUnderlyingPriceAtTheFillTime()
        {
            // exercised at 10:10 ET, SPX's minute close was 3818.35, its hourly close at 10:00 ET was 3821.04
            var contract = Symbol.CreateOption(Symbols.SPX, "SPXW", Market.USA, OptionStyle.European, OptionRight.Put, 3830m, new DateTime(2021, 1, 15));

            var pointInTimePortfolio = ReplayOptionExercise(contract, 1, 15m, new DateTime(2021, 1, 14, 14, 31, 0),
                -1, 3830m, new DateTime(2021, 1, 14, 15, 10, 0));

            Assert.AreEqual(100000 - 1500 + 1165, pointInTimePortfolio[1].Cash);
        }

        [Test]
        public void OutOfTheMoneyCashSettledOptionExerciseClosesWithNoPayout()
        {
            var contract = Symbol.CreateOption(Symbol.Create("NDX", SecurityType.Index, Market.USA), "NQX", Market.USA, OptionStyle.European, OptionRight.Put, 1900m, new DateTime(2021, 3, 19));

            var pointInTimePortfolio = ReplayOptionExercise(contract, 1, 0.5m, new DateTime(2021, 3, 18, 15, 0, 0),
                -1, 0m, new DateTime(2021, 3, 20, 4, 0, 0));

            Assert.AreEqual(0, pointInTimePortfolio[1].Holdings.Single(x => x.Symbol == contract).Quantity);
            Assert.AreEqual(100000 - 50, pointInTimePortfolio[1].Cash);
        }

        [Test]
        public void CashSettledOptionExerciseSettlesAtTheFillTimeOfAnEarlierSubmission()
        {
            // submitted at 10:00 ET and exercised at 10:10 ET, when SPX's minute close was 3818.35
            var contract = Symbol.CreateOption(Symbols.SPX, "SPXW", Market.USA, OptionStyle.European, OptionRight.Put, 3830m, new DateTime(2021, 1, 15));
            var entryOrder = CreateFilledOrder(1, contract, 1, new DateTime(2021, 1, 14, 14, 31, 0));
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 15m);
            var exerciseOrder = CreateExerciseOrder(2, contract, -1, 3830m, new DateTime(2021, 1, 14, 15, 0, 0));
            exerciseOrder.LastFillTime = new DateTime(2021, 1, 14, 15, 10, 0);
            var equityPoints = new SortedList<DateTime, double> { { entryOrder.Time, 100000 }, { new DateTime(2021, 1, 25), 100000 } };

            var pointInTimePortfolio = PortfolioLooper.FromOrders(new Series<DateTime, double>(equityPoints),
                new List<Order> { entryOrder, exerciseOrder }).ToList();

            Assert.AreEqual(100000 - 1500 + 1165, pointInTimePortfolio[1].Cash);
        }

        [Test]
        public void WorthlessCashSettledOptionExerciseKeepsTheUnderlyingHoldingsValue()
        {
            var contract = Symbol.CreateOption(Symbols.SPX, "SPXW", Market.USA, OptionStyle.European, OptionRight.Put, 3700m, new DateTime(2021, 1, 15));
            var underlyingOrder = CreateFilledOrder(1, Symbols.SPX, 1, new DateTime(2021, 1, 14, 14, 31, 0));
            underlyingOrder.GetType().GetProperty("Price").SetValue(underlyingOrder, 3784.40m);
            var entryOrder = CreateFilledOrder(2, contract, 1, new DateTime(2021, 1, 14, 14, 32, 0));
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 5.1m);
            var exerciseOrder = CreateExerciseOrder(3, contract, -1, 0m, new DateTime(2021, 1, 16, 6, 0, 0));
            var equityPoints = new SortedList<DateTime, double> { { underlyingOrder.Time, 100000 }, { new DateTime(2021, 1, 25), 100000 } };

            var pointInTimePortfolio = PortfolioLooper.FromOrders(new Series<DateTime, double>(equityPoints),
                new List<Order> { underlyingOrder, entryOrder, exerciseOrder }).ToList();

            var afterExercise = pointInTimePortfolio[2];
            Assert.AreEqual(100000 - 3784.40m - 510, afterExercise.Cash);
            Assert.AreEqual(3784.40m, afterExercise.Holdings.Single(x => x.Symbol == Symbols.SPX).HoldingsValue);
        }

        [Test]
        public void IntradayCashSettledOptionExerciseWithAHeldIndexSettlesAtTheUnderlyingPriceAtTheFillTime()
        {
            // exercised at 10:10 ET, SPX's minute close was 3818.35, the index order keeps its own price
            var contract = Symbol.CreateOption(Symbols.SPX, "SPXW", Market.USA, OptionStyle.European, OptionRight.Put, 3830m, new DateTime(2021, 1, 15));
            var underlyingOrder = CreateFilledOrder(1, Symbols.SPX, 1, new DateTime(2021, 1, 14, 14, 31, 0));
            underlyingOrder.GetType().GetProperty("Price").SetValue(underlyingOrder, 3784.40m);
            var entryOrder = CreateFilledOrder(2, contract, 1, new DateTime(2021, 1, 14, 14, 32, 0));
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 15m);
            var exerciseOrder = CreateExerciseOrder(3, contract, -1, 3830m, new DateTime(2021, 1, 14, 15, 10, 0));
            var equityPoints = new SortedList<DateTime, double> { { underlyingOrder.Time, 100000 }, { new DateTime(2021, 1, 25), 100000 } };

            var pointInTimePortfolio = PortfolioLooper.FromOrders(new Series<DateTime, double>(equityPoints),
                new List<Order> { underlyingOrder, entryOrder, exerciseOrder }).ToList();

            var afterExercise = pointInTimePortfolio[2];
            Assert.AreEqual(100000 - 3784.40m - 1500 + 1165, afterExercise.Cash);
            Assert.AreEqual(3784.40m, afterExercise.Holdings.Single(x => x.Symbol == Symbols.SPX).HoldingsValue);
        }

        [Test]
        public void PartialOptionExerciseKeepsTheRemainingContractsMarketPrice()
        {
            var contract = Symbol.CreateOption(Symbols.SPX, Market.USA, OptionStyle.European, OptionRight.Call, 3200m, new DateTime(2021, 1, 15));

            var pointInTimePortfolio = ReplayOptionExercise(contract, 2, 620.4m, new DateTime(2021, 1, 14, 14, 31, 0),
                -1, 3200m, new DateTime(2021, 1, 16, 6, 0, 0));

            var remaining = pointInTimePortfolio[1].Holdings.Single(x => x.Symbol == contract);
            Assert.AreEqual(1, remaining.Quantity);
            Assert.AreEqual(62040, remaining.HoldingsValue);
            Assert.AreEqual(100000 - 2 * 62040 + 59554, pointInTimePortfolio[1].Cash);
        }

        [Test]
        public void ReportCompletesWhenAWorthlessExpiryLeavesNoEquity()
        {
            var contract = Symbol.CreateOption(Symbols.SPX, Market.USA, OptionStyle.European, OptionRight.Put, 3700m, new DateTime(2021, 1, 15));
            var entryOrder = CreateFilledOrder(1, contract, 1, new DateTime(2021, 1, 14, 14, 31, 0));
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, 5.1m);
            var exerciseOrder = CreateExerciseOrder(2, contract, -1, 0m, new DateTime(2021, 1, 16, 6, 0, 0));

            var equity = new CandlestickSeries(BaseResultsHandler.EquityKey);
            // the backtest ends with the expiry
            for (var date = new DateTime(2020, 12, 1); date <= new DateTime(2021, 1, 16); date = date.AddDays(1))
            {
                var value = date < new DateTime(2021, 1, 16) ? 510m : 0m;
                equity.AddPoint(new Candlestick(date, value, value, value, value));
            }
            var chart = new Chart(BaseResultsHandler.StrategyEquityKey);
            chart.AddSeries(equity);
            var backtest = new BacktestResult
            {
                Charts = new Dictionary<string, Chart> { { chart.Name, chart } },
                Orders = new Dictionary<int, Order> { { 1, entryOrder }, { 2, exerciseOrder } }
            };

            QuantConnect.Report.Report report = null;
            Assert.DoesNotThrow(() => report = new QuantConnect.Report.Report("Report", "Report", "v1.0.0", backtest, (LiveResult)null));
            string html = null;
            Assert.DoesNotThrow(() => report.Compile(out html, out _));
            Assert.IsNotEmpty(html);
        }

        [Test]
        public void UsesConfiguredAuxiliaryDataProviders()
        {
            Config.Set("map-file-provider", nameof(TestMapFileProvider));
            Config.Set("factor-file-provider", nameof(TestFactorFileProvider));
            Composer.Instance.Reset();
            var mapFileProvider = new TestMapFileProvider();
            var factorFileProvider = new TestFactorFileProvider();
            Composer.Instance.AddPart<IMapFileProvider>(mapFileProvider);
            Composer.Instance.AddPart<IFactorFileProvider>(factorFileProvider);
            try
            {
                var time = new DateTime(2019, 1, 3, 5, 0, 5);
                var series = new Series<DateTime, double>(new SortedList<DateTime, double> { { time, 100000 } });

                PortfolioLooper.FromOrders(series, new List<Order> { CreateFilledOrder(1, Symbols.SPY, 1, time) }).ToList();

                Assert.IsNotNull(mapFileProvider.DataProvider);
                Assert.IsNotNull(factorFileProvider.DataProvider);
                Assert.AreSame(mapFileProvider, factorFileProvider.MapFileProvider);
            }
            finally
            {
                Config.Reset();
                Composer.Instance.Reset();
            }
        }

        private static List<PointInTimePortfolio> ReplayOptionExercise(Symbol contract, decimal quantity, decimal premium, DateTime entryTime,
            decimal exerciseQuantity, decimal exercisePrice, DateTime exerciseTime)
        {
            var equityPoints = new SortedList<DateTime, double>
            {
                { entryTime, 100000 },
                { exerciseTime.AddDays(10), 100000 }
            };
            var entryOrder = CreateFilledOrder(1, contract, quantity, entryTime);
            entryOrder.GetType().GetProperty("Price").SetValue(entryOrder, premium);
            var exerciseOrder = CreateExerciseOrder(2, contract, exerciseQuantity, exercisePrice, exerciseTime);

            return PortfolioLooper.FromOrders(new Series<DateTime, double>(equityPoints), new List<Order> { entryOrder, exerciseOrder }).ToList();
        }

        // the exercise order's price is the strike when it was in the money, zero otherwise
        private static Order CreateExerciseOrder(int id, Symbol contract, decimal quantity, decimal price, DateTime time)
        {
            var order = new OptionExerciseOrder(contract, quantity, time) { LastFillTime = time };
            order.GetType().GetProperty("Id").SetValue(order, id);
            order.GetType().GetProperty("Price").SetValue(order, price);
            order.GetType().GetProperty("Status").SetValue(order, OrderStatus.Filled);
            return order;
        }

        private static Order CreateFilledOrder(int id, Symbol symbol, decimal quantity, DateTime time)
        {
            var order = Order.CreateOrder(new SubmitOrderRequest(OrderType.Market, SecurityType.Equity, symbol, quantity, 0m, 0m, time, string.Empty));
            order.LastFillTime = time;
            order.GetType().GetProperty("Id").SetValue(order, id);
            order.GetType().GetProperty("Price").SetValue(order, 100m);
            order.GetType().GetProperty("Status").SetValue(order, OrderStatus.Filled);
            return order;
        }

        private class TestMapFileProvider : IMapFileProvider
        {
            public IDataProvider DataProvider { get; private set; }
            public void Initialize(IDataProvider dataProvider) => DataProvider = dataProvider;
            public MapFileResolver Get(AuxiliaryDataKey auxiliaryDataKey) => MapFileResolver.Empty;
        }

        private class TestFactorFileProvider : IFactorFileProvider
        {
            public IMapFileProvider MapFileProvider { get; private set; }
            public IDataProvider DataProvider { get; private set; }
            public void Initialize(IMapFileProvider mapFileProvider, IDataProvider dataProvider)
            {
                MapFileProvider = mapFileProvider;
                DataProvider = dataProvider;
            }
            public IFactorProvider Get(Symbol symbol) => symbol.GetEmptyFactorFile();
        }
    }
}
