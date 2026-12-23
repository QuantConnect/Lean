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
using QuantConnect.Securities;

namespace QuantConnect.Orders.Fees
{
    /// <summary>
    /// Represents a fee model specific to Clear Street.
    /// </summary>
    /// <see href="https://www.clearstreet.com/pricing"/>
    /// <remarks>
    /// Stock and ETF trades pay a commission per share, with a minimum per order and a cap as a rate of the trade value.
    /// The cap is applied after the minimum.
    /// The rate per share gets lower with the monthly volume; the model uses the first tier, up to 300,000 shares a month.
    /// Option contracts are commission free.
    /// Regulatory and exchange fees, which Clear Street passes through at cost, are not modeled.
    /// </remarks>
    public class ClearStreetFeeModel : FeeModel
    {
        /// <summary>
        /// Commission per share of a stock or ETF, the rate of the first monthly volume tier.
        /// </summary>
        private const decimal _equityFeePerShare = 0.003m;

        /// <summary>
        /// Minimum commission of a stock or ETF order.
        /// </summary>
        private const decimal _equityMinimumFee = 0.25m;

        /// <summary>
        /// Maximum commission of a stock or ETF order, as a rate of the trade value.
        /// </summary>
        private const decimal _equityMaximumFeeRate = 0.01m;

        /// <summary>
        /// Gets the order fee for a given security and order.
        /// </summary>
        /// <param name="parameters">The parameters including the security and order details.</param>
        /// <returns>A <see cref="OrderFee"/> in USD for the order.</returns>
        public override OrderFee GetOrderFee(OrderFeeParameters parameters)
        {
            var order = parameters.Order;
            var security = parameters.Security;

            if (security.Type != SecurityType.Equity)
            {
                return OrderFee.Zero;
            }

            var fee = Math.Max(order.AbsoluteQuantity * _equityFeePerShare, _equityMinimumFee);
            return new OrderFee(new CashAmount(Math.Min(fee, GetTradeValue(parameters) * _equityMaximumFeeRate), Currencies.USD));
        }

        /// <summary>
        /// Gets the trade value the maximum commission is taken from.
        /// A filled order is valued at its fill price. Before the fill, a limit or stop limit order is valued
        /// with its limit price and any other order at the market price.
        /// </summary>
        /// <param name="parameters">The parameters including the security and order details.</param>
        /// <returns>The trade value in USD.</returns>
        private static decimal GetTradeValue(OrderFeeParameters parameters)
        {
            var order = parameters.Order;
            var security = parameters.Security;

            if (parameters.FillPrice.HasValue)
            {
                return order.AbsoluteQuantity * parameters.FillPrice.Value;
            }

            if (order.Type is OrderType.Limit or OrderType.StopLimit)
            {
                return Math.Abs(GetOrderValue(order, security, security.QuoteCurrency.Symbol));
            }

            return order.AbsoluteQuantity * security.Price;
        }
    }
}
