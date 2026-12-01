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
using System.Threading;
using NUnit.Framework;
using QuantConnect.Brokerages;
using QuantConnect.Packets;
using QuantConnect.Securities;
using QuantConnect.Tests.Engine.DataFeeds;

namespace QuantConnect.Tests.Engine
{
    [TestFixture, Parallelizable(ParallelScope.Fixtures)]
    public class DefaultBrokerageMessageHandlerTests
    {
        [Test]
        public void DoesNotSetAlgorithmRunTimeErrorOnDisconnectIfAllSecuritiesClosed()
        {
            var referenceTime = DateTime.UtcNow;
            var algorithm = new AlgorithmStub();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.SetDateTime(referenceTime);
            algorithm.Securities[Symbols.SPY].Exchange.SetMarketHours(Enumerable.Empty<MarketHoursSegment>(), referenceTime.ConvertFromUtc(TimeZones.NewYork).DayOfWeek);
            var job = new LiveNodePacket();
            var results = new TestResultHandler();//packet => Console.WriteLine(FieldsToString(packet)));
            using var api = new Api.Api();
            var handler = new DefaultBrokerageMessageHandler(algorithm, job, api, TimeSpan.FromSeconds(2));

            Assert.IsNull(algorithm.RunTimeError);

            handler.HandleMessage(BrokerageMessageEvent.Disconnected("Disconnection!"));

            Assert.IsNull(algorithm.RunTimeError);

            results.Exit();
        }

        [Test]
        public void DoesNotSetRunTimeErrorWhenReconnectMessageComesThrough()
        {
            var algorithm = new AlgorithmStub();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            var referenceTime = DateTime.UtcNow;
            algorithm.SetDateTime(referenceTime);
            var localReferenceTime = referenceTime.ConvertFromUtc(TimeZones.NewYork);
            var open = localReferenceTime.AddSeconds(1).TimeOfDay;
            var closed = TimeSpan.FromDays(1);
            var marketHours = new MarketHoursSegment(MarketHoursState.Market, open, closed);
            algorithm.Securities[Symbols.SPY].Exchange.SetMarketHours(new [] {marketHours}, localReferenceTime.DayOfWeek);
            var job = new LiveNodePacket();
            var results = new TestResultHandler();//packet => Console.WriteLine(FieldsToString(packet)));
            using var api = new Api.Api();
            var handler = new DefaultBrokerageMessageHandler(algorithm, job, api, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(.25));

            Assert.IsNull(algorithm.RunTimeError);

            handler.HandleMessage(BrokerageMessageEvent.Disconnected("Disconnection!"));

            Thread.Sleep(100);

            handler.HandleMessage(BrokerageMessageEvent.Reconnected("Reconnected!"));

            Thread.Sleep(500);

            Assert.IsNull(algorithm.RunTimeError);

            results.Exit();
        }

        [Test]
        public void DoesNotThrowOnDisconnectDuringWarmUpWhenAlgorithmTimeIsInThePast()
        {
            // during a live warm up the algorithm time lags the wall time by the warm up period
            var algorithm = new AlgorithmStub();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.SetWarmUp(TimeSpan.FromDays(400));
            var referenceTime = DateTime.UtcNow.AddDays(-400);
            algorithm.SetDateTime(referenceTime);
            algorithm.Securities[Symbols.SPY].Exchange.SetMarketHours(Enumerable.Empty<MarketHoursSegment>(), referenceTime.ConvertFromUtc(TimeZones.NewYork).DayOfWeek);
            using var api = new Api.Api();
            var handler = new DefaultBrokerageMessageHandler(algorithm, new LiveNodePacket(), api, TimeSpan.FromSeconds(2));

            Assert.IsTrue(algorithm.IsWarmingUp);
            Assert.DoesNotThrow(() => handler.HandleMessage(BrokerageMessageEvent.Disconnected("Disconnection!")));
            Assert.IsNull(algorithm.RunTimeError);

            handler.HandleMessage(BrokerageMessageEvent.Reconnected("Reconnected!"));
        }

        [Test]
        public void DoesNotThrowOnDisconnectWhenTheAlgorithmTimeLagsBehindThePreOpenCutoff()
        {
            // the algorithm time is two seconds before the pre open cutoff, the wall time is two seconds after it
            var openThreshold = TimeSpan.FromMinutes(5);
            var wallTime = DateTime.UtcNow;
            var algorithm = new AlgorithmStub();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            algorithm.AddSecurities(equities: new List<string> { "SPY" });
            algorithm.SetDateTime(wallTime.AddSeconds(-4));
            var localWallTime = wallTime.ConvertFromUtc(TimeZones.NewYork);
            var open = (localWallTime + openThreshold).AddSeconds(-2);
            Assume.That(open.Date, Is.EqualTo(localWallTime.Date), "The test needs the market open on the same day");
            var marketHours = new MarketHoursSegment(MarketHoursState.Market, open.TimeOfDay, TimeSpan.FromDays(1));
            algorithm.Securities[Symbols.SPY].Exchange.SetMarketHours(new[] { marketHours }, localWallTime.DayOfWeek);
            using var api = new Api.Api();
            var handler = new DefaultBrokerageMessageHandler(algorithm, new LiveNodePacket(), api, TimeSpan.FromSeconds(2), openThreshold);

            Assert.DoesNotThrow(() => handler.HandleMessage(BrokerageMessageEvent.Disconnected("Disconnection!")));
            Assert.IsNull(algorithm.RunTimeError);

            handler.HandleMessage(BrokerageMessageEvent.Reconnected("Reconnected!"));
        }
    }
}
