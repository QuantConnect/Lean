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
using NUnit.Framework;
using QuantConnect.Brokerages;
using QuantConnect.Lean.Engine.Results;
using QuantConnect.Logging;
using QuantConnect.Orders;
using QuantConnect.Orders.Fees;
using static QuantConnect.Tests.Engine.BrokerageTransactionHandlerTests.BrokerageTransactionHandlerTests;

namespace QuantConnect.Tests.Engine.BrokerageTransactionHandlerTests
{
    // replaces the global log handler
    [TestFixture, NonParallelizable]
    public class OrderLatencyTests
    {
        private TestAlgorithm _algorithm;
        private Symbol _symbol;
        private NoSubmitTestBrokerage _brokerage;
        private TestBrokerageTransactionHandler _transactionHandler;
        private QueueLogHandler _logHandler;
        private ILogHandler _previousLogHandler;

        [SetUp]
        public void SetUp()
        {
            _algorithm = new TestAlgorithm { HistoryProvider = new EmptyHistoryProvider() };
            _algorithm.SetBrokerageModel(BrokerageName.FxcmBrokerage);
            _algorithm.SetCash(100000);
            var security = _algorithm.AddForex("EURUSD");
            security.SetMarketPrice(new Data.Market.Tick(DateTime.UtcNow, security.Symbol, 1.1m, 1.1m));
            _symbol = security.Symbol;
            _algorithm.SetLiveMode(true);

            _brokerage = new NoSubmitTestBrokerage(_algorithm);
            // a recent fill keeps the cash sync out of these tests
            _transactionHandler = new TestBrokerageTransactionHandler { TestTimeSinceLastFill = TimeSpan.Zero };
            _transactionHandler.Initialize(_algorithm, _brokerage, new BacktestingResultHandler());
            _algorithm.Transactions.SetOrderProcessor(_transactionHandler);

            _previousLogHandler = Log.LogHandler;
            Log.LogHandler = _logHandler = new QueueLogHandler();
        }

        [TearDown]
        public void TearDown()
        {
            _transactionHandler.Exit();
            Log.LogHandler = _previousLogHandler;
            _brokerage.Dispose();
        }

        [Test]
        public void ReportsLatenciesOnceTheMinuteIsOver()
        {
            var orderId = PlaceOrder(OrderType.Market);
            Advance(milliseconds: 50);
            Publish(orderId, OrderStatus.Submitted);
            Advance(milliseconds: 150);
            Publish(orderId, OrderStatus.PartiallyFilled, 400);
            Advance(milliseconds: 1000);
            Publish(orderId, OrderStatus.Filled, 600);

            Assert.IsEmpty(ProcessAndGetReports());

            Advance(milliseconds: 60000);
            CollectionAssert.AreEqual(new[] { "order_latency,Market,1,50,50,1,200,200" }, ProcessAndGetReports());

            Advance(milliseconds: 60000);
            Assert.IsEmpty(ProcessAndGetReports());
        }

        [Test]
        public void AggregatesByOrderType()
        {
            var first = PlaceOrder(OrderType.Market);
            var second = PlaceOrder(OrderType.Market);
            var limit = PlaceOrder(OrderType.Limit);
            Advance(milliseconds: 100);
            Publish(first, OrderStatus.Submitted);
            Publish(limit, OrderStatus.Submitted);
            Advance(milliseconds: 200);
            Publish(second, OrderStatus.Submitted);
            Publish(first, OrderStatus.Filled, 1000);

            Advance(milliseconds: 60000);
            CollectionAssert.AreEquivalent(new[] { "order_latency,Market,2,200,300,1,300,300", "order_latency,Limit,1,100,100,0,0,0" },
                ProcessAndGetReports());

            // the limit order fills minutes later, its confirmation was reported already
            Publish(limit, OrderStatus.Filled, 1000);
            Advance(milliseconds: 60000);
            CollectionAssert.AreEqual(new[] { "order_latency,Limit,0,0,0,1,60300,60300" }, ProcessAndGetReports());
        }

        [Test]
        public void ConfirmationIsCountedOnce()
        {
            var orderId = PlaceOrder(OrderType.Limit);
            Advance(milliseconds: 50);
            Publish(orderId, OrderStatus.Submitted);
            Advance(milliseconds: 500);
            Publish(orderId, OrderStatus.Submitted);

            Advance(milliseconds: 60000);
            CollectionAssert.AreEqual(new[] { "order_latency,Limit,1,50,50,0,0,0" }, ProcessAndGetReports());
        }

        [TestCase(OrderStatus.Canceled)]
        [TestCase(OrderStatus.Invalid)]
        public void ClosedOrdersAreNotTimed(OrderStatus status)
        {
            var orderId = PlaceOrder(OrderType.Limit);
            Publish(orderId, status);
            Publish(orderId, OrderStatus.Filled, 1000);

            Advance(milliseconds: 60000);
            Assert.IsEmpty(ProcessAndGetReports());
        }

        [Test]
        public void OrdersPlacedElsewhereAreNotTimed()
        {
            var order = new LimitOrder(_symbol, 1000, 1.1m, DateTime.UtcNow);
            _transactionHandler.AddOpenOrder(order, _algorithm);
            Publish(order.Id, OrderStatus.Submitted);
            Publish(order.Id, OrderStatus.Filled, 1000);

            Advance(milliseconds: 60000);
            Assert.IsEmpty(ProcessAndGetReports());
        }

        [Test]
        public void ExitReportsWhatIsLeft()
        {
            var orderId = PlaceOrder(OrderType.Market);
            Advance(milliseconds: 50);
            Publish(orderId, OrderStatus.Submitted);
            Assert.IsEmpty(ProcessAndGetReports());

            _transactionHandler.Exit();

            CollectionAssert.AreEqual(new[] { "order_latency,Market,1,50,50,0,0,0" }, GetReports());
        }

        [Test]
        public void BacktestsReportNothing()
        {
            _algorithm.SetLiveMode(false);
            var orderId = PlaceOrder(OrderType.Market);
            Publish(orderId, OrderStatus.Submitted);
            Publish(orderId, OrderStatus.Filled, 1000);

            Advance(milliseconds: 60000);
            _transactionHandler.PumpPendingRequests();
            Assert.IsEmpty(ProcessAndGetReports());
            _transactionHandler.Exit();
            Assert.IsEmpty(GetReports());
        }

        private int PlaceOrder(OrderType orderType)
        {
            var request = new SubmitOrderRequest(orderType, _symbol.SecurityType, _symbol, 1000, 0, 1.1m, DateTime.UtcNow, "");
            request.SetOrderId(_algorithm.Transactions.GetIncrementOrderId());
            _transactionHandler.Process(request);
            _transactionHandler.PumpPendingRequests();
            Assert.IsTrue(request.Response.IsSuccess, request.Response.ErrorMessage);
            return request.OrderId;
        }

        private void Publish(int orderId, OrderStatus status, decimal fillQuantity = 0)
        {
            _brokerage.PublishOrderEvent(new OrderEvent(orderId, _symbol, DateTime.UtcNow, status, OrderDirection.Buy, 1.1m, fillQuantity, OrderFee.Zero));
        }

        private void Advance(int milliseconds)
        {
            _transactionHandler.TestCurrentTimeUtc = _transactionHandler.TestCurrentTimeUtc.AddMilliseconds(milliseconds);
        }

        private List<string> ProcessAndGetReports()
        {
            _transactionHandler.ProcessSynchronousEvents();
            return GetReports();
        }

        /// <summary>
        /// Takes the reports logged since the last call, without the user, project and job ids they start with
        /// </summary>
        private List<string> GetReports()
        {
            var reports = _logHandler.Logs
                .Where(x => x.MessageType == LogType.Report)
                .Select(x => x.Message.Substring(x.Message.IndexOf("order_latency", StringComparison.InvariantCulture)))
                .ToList();
            _logHandler.Logs.Clear();
            return reports;
        }
    }
}
