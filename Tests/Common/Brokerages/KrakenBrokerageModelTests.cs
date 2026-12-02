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
using Moq;
using NUnit.Framework;
using QuantConnect.Brokerages;
using QuantConnect.Tests.Brokerages;
using QuantConnect.Orders;

namespace QuantConnect.Tests.Common.Brokerages
{
    [TestFixture, Parallelizable(ParallelScope.All)]
    class KrakenBrokerageModelTests
    {
        private readonly KrakenBrokerageModel _krakenBrokerageModel = new KrakenBrokerageModel();

        [TestCase(0.01, true)]
        [TestCase(0.00004, false)]
        public void CanSubmitOrder_WhenQuantityIsLargeEnough(decimal orderQuantity, bool isValidOrderQuantity)
        {
            var order = new Mock<Order>();
            order.Setup(x => x.Quantity).Returns(orderQuantity);
            Assert.AreEqual(isValidOrderQuantity, _krakenBrokerageModel.CanSubmitOrder(TestsHelpers.GetSecurity(market: Market.Kraken), order.Object, out _));
        }

        private static TestCaseData[] ConditionalOrders
        {
            get
            {
                var symbol = Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Kraken);
                var time = new DateTime(2026, 12, 2);
                return new[]
                {
                    new TestCaseData(new MarketOrder(symbol, -0.01m, time), false).SetArgDisplayNames("Market"),
                    new TestCaseData(new LimitOrder(symbol, -0.01m, 70000m, time), true).SetArgDisplayNames("Limit"),
                    new TestCaseData(new StopMarketOrder(symbol, -0.01m, 20000m, time), true).SetArgDisplayNames("StopMarket"),
                    new TestCaseData(new StopLimitOrder(symbol, -0.01m, 20000m, 19900m, time), true).SetArgDisplayNames("StopLimit"),
                    new TestCaseData(new LimitIfTouchedOrder(symbol, -0.01m, 70000m, 70100m, time), true).SetArgDisplayNames("LimitIfTouched")
                };
            }
        }

        [TestCaseSource(nameof(ConditionalOrders))]
        public void CanSubmitOrder_WhenConditionalOrderIsNotMarket(Order conditionalOrder, bool isValidConditionalOrder)
        {
            var security = TestsHelpers.GetSecurity(market: Market.Kraken);
            var properties = new KrakenOrderProperties { ConditionalOrder = conditionalOrder };
            var order = new LimitOrder(security.Symbol, 0.01m, 30000m, new DateTime(2026, 12, 2), properties: properties);

            Assert.AreEqual(isValidConditionalOrder, _krakenBrokerageModel.CanSubmitOrder(security, order, out _));
        }
    }
}
