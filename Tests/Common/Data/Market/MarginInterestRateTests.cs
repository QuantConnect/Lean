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
using System.IO;
using System.Text;
using System.Globalization;
using NUnit.Framework;
using QuantConnect.Data;
using QuantConnect.Data.Market;

namespace QuantConnect.Tests.Common.Data.Market
{
    [TestFixture]
    public class MarginInterestRateTests
    {
        [TestCase("20261215 00:00:00,-0.0005", "2026-12-15 00:00:00", "-0.0005")]
        [TestCase("20261215 08:00:00,0.0001", "2026-12-15 08:00:00", "0.0001")]
        [TestCase("20261215 16:00:00,0", "2026-12-15 16:00:00", "0")]
        public void ReaderSetsInterestRateAndValueWithoutMutatingFactory(string line, string expectedTimeString, string expectedRateString)
        {
            var symbol = Symbol.Create("BTCUSD", SecurityType.CryptoFuture, QuantConnect.Market.Binance);
            var config = new SubscriptionDataConfig(
                typeof(MarginInterestRate),
                symbol,
                Resolution.Hour,
                TimeZones.Utc,
                TimeZones.Utc,
                false,
                false,
                false);

            var expectedTime = DateTime.Parse(expectedTimeString, CultureInfo.InvariantCulture);
            var expectedRate = decimal.Parse(expectedRateString, CultureInfo.InvariantCulture);

            var factory = new MarginInterestRate();
            using var memoryStream = new MemoryStream(Encoding.UTF8.GetBytes(line));
            using var stream = new StreamReader(memoryStream);

            var result = factory.Reader(config, stream, expectedTime.Date, false) as MarginInterestRate;

            Assert.IsNotNull(result);
            Assert.AreEqual(symbol, result.Symbol);
            Assert.AreEqual(expectedTime, result.Time);
            Assert.AreEqual(expectedTime, result.EndTime);
            Assert.AreEqual(MarketDataType.Auxiliary, result.DataType);
            Assert.AreEqual(expectedRate, result.InterestRate);
            Assert.AreEqual(expectedRate, result.Value);
            Assert.AreEqual(expectedRate, result.Price);

            Assert.AreEqual(0m, factory.InterestRate);
            Assert.AreEqual(0m, factory.Value);

            var clone = result.Clone() as MarginInterestRate;
            Assert.IsNotNull(clone);
            Assert.AreEqual(result.Symbol, clone.Symbol);
            Assert.AreEqual(result.Time, clone.Time);
            Assert.AreEqual(result.InterestRate, clone.InterestRate);
            Assert.AreEqual(result.Value, clone.Value);
            Assert.AreEqual(result.DataType, clone.DataType);
        }

        [Test]
        public void ReaderReadsMultipleRowsWithoutMutatingFactory()
        {
            var symbol = Symbol.Create("BTCUSD", SecurityType.CryptoFuture, QuantConnect.Market.Binance);
            var config = new SubscriptionDataConfig(
                typeof(MarginInterestRate),
                symbol,
                Resolution.Hour,
                TimeZones.Utc,
                TimeZones.Utc,
                false,
                false,
                false);

            var csv = "20261215 00:00:00,-0.0005\n20261215 08:00:00,0.00025\n";
            var factory = new MarginInterestRate { Value = 1m };

            using var memoryStream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            using var stream = new StreamReader(memoryStream);

            var first = factory.Reader(config, stream, new DateTime(2026, 12, 15), false) as MarginInterestRate;
            var second = factory.Reader(config, stream, new DateTime(2026, 12, 15), false) as MarginInterestRate;

            Assert.IsTrue(stream.EndOfStream);

            Assert.IsNotNull(first);
            Assert.AreEqual(new DateTime(2026, 12, 15, 0, 0, 0), first.Time);
            Assert.AreEqual(-0.0005m, first.InterestRate);
            Assert.AreEqual(-0.0005m, first.Value);

            Assert.IsNotNull(second);
            Assert.AreEqual(new DateTime(2026, 12, 15, 8, 0, 0), second.Time);
            Assert.AreEqual(0.00025m, second.InterestRate);
            Assert.AreEqual(0.00025m, second.Value);

            Assert.AreEqual(1m, factory.Value);
            Assert.AreEqual(0m, factory.InterestRate);
        }
    }
}
