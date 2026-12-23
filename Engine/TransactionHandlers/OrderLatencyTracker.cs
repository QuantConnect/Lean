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
using QuantConnect.Logging;
using QuantConnect.Orders;

namespace QuantConnect.Lean.Engine.TransactionHandlers
{
    /// <summary>
    /// Measures how long the brokerage takes to confirm and to first fill each order since it was placed,
    /// reporting them aggregated by order type at most once a minute
    /// </summary>
    internal class OrderLatencyTracker
    {
        private readonly object _lock = new();
        private readonly Dictionary<int, PlacedOrder> _placedOrders = new();
        private Dictionary<OrderType, (Latency Confirmation, Latency Fill)> _latencies = new();
        private DateTime _nextReportTimeUtc;

        /// <summary>
        /// Starts timing an order, should be called right before handing it to the brokerage
        /// </summary>
        public void OnOrderPlaced(Order order, DateTime utcTime)
        {
            lock (_lock)
            {
                _placedOrders[order.Id] = new PlacedOrder { Type = order.Type, UtcTime = utcTime };
            }
        }

        /// <summary>
        /// Measures the latency of the orders the events confirm or fill, orders which weren't placed by us are ignored
        /// </summary>
        public void OnOrderEvents(List<OrderEvent> orderEvents, DateTime utcTime)
        {
            lock (_lock)
            {
                foreach (var orderEvent in orderEvents)
                {
                    if (!_placedOrders.TryGetValue(orderEvent.OrderId, out var order))
                    {
                        continue;
                    }

                    switch (orderEvent.Status)
                    {
                        case OrderStatus.Submitted when !order.Confirmed:
                            order.Confirmed = true;
                            GetLatencies(order.Type, utcTime).Confirmation.Add(utcTime - order.UtcTime);
                            break;

                        case OrderStatus.PartiallyFilled:
                        case OrderStatus.Filled:
                            // later fills measure the market's liquidity, not the brokerage
                            _placedOrders.Remove(orderEvent.OrderId);
                            GetLatencies(order.Type, utcTime).Fill.Add(utcTime - order.UtcTime);
                            break;

                        case OrderStatus.Canceled:
                        case OrderStatus.Invalid:
                            _placedOrders.Remove(orderEvent.OrderId);
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Logs the latencies measured, if any, once a minute went by since the first of them:
        /// 'order_latency,{orderType},{confirmations},{average ms},{max ms},{fills},{average ms},{max ms}'
        /// </summary>
        public void Report(DateTime utcTime)
        {
            Dictionary<OrderType, (Latency Confirmation, Latency Fill)> latencies;
            lock (_lock)
            {
                if (_latencies.Count == 0 || utcTime < _nextReportTimeUtc)
                {
                    return;
                }
                latencies = _latencies;
                _latencies = new();
            }

            foreach (var (orderType, (confirmation, fill)) in latencies)
            {
                Log.Report("order_latency", orderType,
                    confirmation.Count, confirmation.AverageMilliseconds, confirmation.MaxMilliseconds,
                    fill.Count, fill.AverageMilliseconds, fill.MaxMilliseconds);
            }
        }

        private (Latency Confirmation, Latency Fill) GetLatencies(OrderType orderType, DateTime utcTime)
        {
            if (_latencies.Count == 0)
            {
                _nextReportTimeUtc = utcTime + Time.OneMinute;
            }
            if (!_latencies.TryGetValue(orderType, out var latencies))
            {
                _latencies[orderType] = latencies = (new Latency(), new Latency());
            }
            return latencies;
        }

        private class PlacedOrder
        {
            public OrderType Type { get; init; }
            public DateTime UtcTime { get; init; }
            public bool Confirmed { get; set; }
        }

        private class Latency
        {
            private TimeSpan _total;
            private TimeSpan _max;

            public int Count { get; private set; }
            public long AverageMilliseconds => Count == 0 ? 0 : (long)(_total / Count).TotalMilliseconds;
            public long MaxMilliseconds => (long)_max.TotalMilliseconds;

            public void Add(TimeSpan latency)
            {
                Count++;
                _total += latency;
                if (latency > _max)
                {
                    _max = latency;
                }
            }
        }
    }
}
