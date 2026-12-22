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
using NUnit.Framework;
using QuantConnect.Data.Market;
using QuantConnect.Orders;
using QuantConnect.Orders.Fees;
using QuantConnect.Securities;
using QuantConnect.Tests.Brokerages;

namespace QuantConnect.Tests.Common.Orders.Fees
{
    [TestFixture]
    public class ClearStreetFeeModelTests
    {
        private readonly ClearStreetFeeModel _feeModel = new();

        [TestCase(100, 1000, 3, Description = "0.003 USD per share")]
        [TestCase(100, -1000, 3, Description = "a sell pays the same as a buy")]
        [TestCase(100, 10, 0.25, Description = "0.03 USD per share is below the 0.25 USD minimum")]
        [TestCase(0.05, 10000, 5, Description = "30 USD per share is above 1% of the 500 USD trade value")]
        [TestCase(10, 1, 0.1, Description = "the 0.25 USD minimum is above 1% of the 10 USD trade value")]
        public void GetOrderFeeEquityReturnsPerShareFeeWithMinimumAndCap(decimal price, decimal quantity, decimal expectedFee)
        {
            var security = CreateSecurity(SecurityType.Equity, "AAPL", price);
            var order = new MarketOrder(security.Symbol, quantity, DateTime.UtcNow);

            var fee = _feeModel.GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(expectedFee));
            Assert.That(fee.Value.Currency, Is.EqualTo(Currencies.USD));
        }

        [Test]
        public void GetOrderFeeEquityCapsAtTheFillPriceOfAFilledOrder()
        {
            var security = CreateSecurity(SecurityType.Equity, "AAPL", 0.05m);
            var order = new MarketOrder(security.Symbol, 10000m, DateTime.UtcNow);

            var fee = _feeModel.GetOrderFee(new OrderFeeParameters(security, order, 0.04m));

            Assert.That(fee.Value.Amount, Is.EqualTo(4m));
        }

        [TestCase(OrderType.Limit)]
        [TestCase(OrderType.StopLimit)]
        public void GetOrderFeeEquityCapsAtTheLimitPriceOfAnUnfilledOrder(OrderType orderType)
        {
            var security = CreateSecurity(SecurityType.Equity, "AAPL", 0.05m);
            Order order = orderType == OrderType.Limit
                ? new LimitOrder(security.Symbol, 10000m, 0.04m, DateTime.UtcNow)
                : new StopLimitOrder(security.Symbol, 10000m, 0.06m, 0.04m, DateTime.UtcNow);

            var fee = _feeModel.GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(4m));
        }

        [TestCase(SecurityType.Option, "AAPL")]
        [TestCase(SecurityType.IndexOption, "SPX")]
        public void GetOrderFeeOptionReturnsZero(SecurityType securityType, string ticker)
        {
            var security = CreateSecurity(securityType, ticker, 5m);
            var order = new MarketOrder(security.Symbol, 3m, DateTime.UtcNow);

            var fee = _feeModel.GetOrderFee(new OrderFeeParameters(security, order));

            Assert.That(fee.Value.Amount, Is.EqualTo(0m));
        }

        private static Security CreateSecurity(SecurityType securityType, string ticker, decimal price)
        {
            var security = TestsHelpers.GetSecurity(securityType: securityType, symbol: ticker, market: Market.USA);
            security.SetMarketPrice(new Tick(DateTime.UtcNow, security.Symbol, price, price));
            return security;
        }
    }
}
